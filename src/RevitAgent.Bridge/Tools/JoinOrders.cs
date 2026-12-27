namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Who keeps the volume that two joined elements share. Revit joins walls, slabs, beams and columns by itself, and the one that is cut can be left
    /// without a body: the read-back measures that, also for what stood there before, and 'beams_cut' turns the order round. <see cref="JoinOrder"/> decides.
    /// </summary>
    internal static class JoinOrders
    {
        /// <summary>The property of a wall or beam item: where they are joined, the beam cuts the wall.</summary>
        public const string Option = "beams_cut";

        private const string Step = "join order";
        public const int MaxMs = 10000; // for volumes that nobody asked for

        private static readonly BuiltInCategory[] Bodies =
        {
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_StructuralFoundation,
        };

        public static List<long> JoinedTo(Document doc, long id) =>
            doc.GetElement(Ids.Make(id)) is { } e ? JoinGeometryUtils.GetJoinedElements(doc, e).Where(o => doc.GetElement(o) != null).Select(Ids.Of).ToList() : new List<long>();

        /// <summary>Whether the first of two joined elements cuts the second.</summary>
        public static bool Cuts(Document doc, long by, long of) => JoinGeometryUtils.IsCuttingElementInJoin(doc, doc.GetElement(Ids.Make(by)), doc.GetElement(Ids.Make(of)));

        /// <summary>The volume of the solids an element has now, in cubic feet; null when Revit cannot read them.</summary>
        public static double? Volume(Element e) => Sum(e, null);

        /// <summary>Joins, unjoins or turns round one pair; an error of Revit names both.</summary>
        public static void Do(Document doc, string action, (long By, long Of) pair)
        {
            var (by, of) = (doc.GetElement(Ids.Make(pair.By)), doc.GetElement(Ids.Make(pair.Of)));
            try
            {
                switch (action)
                {
                    case JoinOrder.Join:
                        JoinGeometryUtils.JoinGeometry(doc, by, of);
                        break;
                    case JoinOrder.Unjoin:
                        JoinGeometryUtils.UnjoinGeometry(doc, by, of);
                        break;
                    default:
                        JoinGeometryUtils.SwitchJoinOrder(doc, by, of);
                        break;
                }
            }
            catch (RevitException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, pair.By + " with " + pair.Of + ": " + ModelEdit.Reason(ex));
            }
        }

        // ---- the option of new walls and beams ----

        /// <summary>Takes the option of a wall or beam. Of another family it is told as not used, and so is it for the other kinds, which never read it.</summary>
        public static void Read(string kind, CreateItem item, IReadOnlyCollection<Element> made)
        {
            if (!(kind is "wall" or "family_instance") || !item.Has(Option) || !item.Flag(Option))
            {
                return;
            }

            if (made.All(e => e is Wall || IsBeam(e)))
            {
                item.Place.BeamsCut = true;
            }
            else
            {
                item.Leave(Option, "it is for walls and structural framing. For another element use model_transform_elements, action " + JoinOrder.Cut + ".");
            }
        }

        /// <summary>
        /// Turns the joins of the walls and beams that ask for it. Runs after the commit of everything else, when all automatic joins of Revit are there;
        /// an error undoes the whole call.
        /// </summary>
        public static void Apply(Document doc, IEnumerable<CreateTools.Made> made, ModelEdit.FailureCollector failures)
        {
            var asked = made.Where(m => m.Asked.Place.BeamsCut).SelectMany(m => m.Ids.Where(id => doc.GetElement(id) != null).Select(id => (m.Asked, Id: Ids.Of(id)))).ToList();
            if (asked.Count == 0)
            {
                return;
            }

            var bodies = new BeamsInWalls(doc);
            var plan = JoinOrder.BeamsOverWalls(
                asked.Select(a => a.Id),
                id => JoinedTo(doc, id),
                id =>
                {
                    var (found, isAll) = bodies.Around(doc.GetElement(Ids.Make(id)));
                    return (found.Select(o => o.Id).ToList(), isAll);
                },
                id => IsBeam(doc.GetElement(Ids.Make(id))),
                id => doc.GetElement(Ids.Make(id)) is Wall,
                (by, of) => Cuts(doc, by, of));
            foreach (var (item, id) in asked.GroupBy(a => a.Asked).Where(g => g.All(a => plan.Alone.Contains(a.Id))).Select(g => g.First())) // of a route with several walls one is enough
            {
                if (IsBeam(doc.GetElement(Ids.Make(id))))
                {
                    item.Leave(Option, "no wall is joined to this beam and it lies in none. A wall made later can take its volume all the same: give " + Option + " on that wall too, or use model_transform_elements, action " + JoinOrder.Cut + " with the wall as target, afterwards.");
                }
                else
                {
                    item.Notes.Add("no beam lies in this wall yet, so " + Option + " turned nothing. Give it on the beams that are made in it later.");
                }
            }

            foreach (var item in asked.Where(a => plan.Unseen.Contains(a.Id)).Select(a => a.Asked).Distinct())
            {
                item.Leave(Option, "no time was left to look at all beams and walls around it. What Revit had joined and what was found is done; a beam that only lies in its wall may be left. "
                    + "Join it with model_transform_elements, action " + JoinOrder.Join + ", then " + JoinOrder.Cut + ", both with the wall as target, or pass fewer items per call.");
            }

            if (bodies.Unread is { } unread)
            {
                failures.Notes.Add(unread);
            }

            if (plan.Pairs.Count + plan.Loose.Count == 0)
            {
                return;
            }

            var refused = new List<((long By, long Of) Pair, string Why)>();
            bool IsJoined((long By, long Of) pair) => JoinedTo(doc, pair.By).Contains(pair.Of);
            try
            {
                ModelEdit.InTransaction(
                    doc,
                    Step,
                    () =>
                    {
                        foreach (var pair in plan.Loose)
                        {
                            try
                            {
                                Do(doc, JoinOrder.Join, pair);
                            }
                            catch (BridgeToolException ex)
                            {
                                refused.Add((pair, ModelEdit.Reason(ex))); // such as a beam of steel: nothing is changed for this pair, and its item tells it
                            }
                        }

                        if (refused.Count < plan.Loose.Count)
                        {
                            doc.Regenerate(); // Revit chooses who cuts
                        }

                        foreach (var pair in plan.Pairs.Concat(plan.Loose.Where(p => IsJoined(p) && !Cuts(doc, p.By, p.Of))))
                        {
                            Do(doc, JoinOrder.Cut, pair);
                        }
                    },
                    failures);
                refused.AddRange(plan.Loose.Where(p => refused.All(r => r.Pair != p) && !IsJoined(p)).Select(p => (p, p.By + " with " + p.Of + ": Revit gave no error but did not join them")).ToList());
            }
            catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
            {
                var known = ex as BridgeToolException;
                throw new BridgeToolException(
                    known?.Code ?? GatewayErrorCodes.Conflict,
                    "Nothing was created, the other items were rolled back too: Revit does not let the beams cut the walls (" + Option + "): " + ModelEdit.Reason(ex),
                    known?.Details);
            }

            foreach (var item in asked.GroupBy(a => a.Asked))
            {
                var why = refused.Where(r => item.Any(a => a.Id == r.Pair.By || a.Id == r.Pair.Of)).Select(r => r.Why).ToList();
                if (why.Count > 0)
                {
                    item.Key.Leave(Option, "Revit did not join the beam to the wall it lies in, so both hold the same volume: " + string.Join("; ", why.Take(5)) + (why.Count > 5 ? " (+" + (why.Count - 5) + " more)" : string.Empty));
                }
            }
        }

        // ---- reading back ----

        /// <summary>Whether each new element has a body of its own, and 'beams_cut' where it was asked.</summary>
        public static void Compare(ReadBack.Case c)
        {
            foreach (var e in c.Elements.Where(e => e != null && HasBody(e)))
            {
                if (c.Place.BeamsCut)
                {
                    var wrong = JoinedTo(c.Doc, Ids.Of(e.Id)).Where(o => e is Wall
                        ? IsBeam(c.Doc.GetElement(Ids.Make(o))) && !Cuts(c.Doc, o, Ids.Of(e.Id))
                        : c.Doc.GetElement(Ids.Make(o)) is Wall && !Cuts(c.Doc, Ids.Of(e.Id), o)).Select(Ids.Make).ToList();
                    c.Check(e).Value(Option, wrong.Count == 0, true, wrong.Count == 0);
                    if (wrong.Count > 0)
                    {
                        c.Check(e).Because("Revit gave no error but did not turn the join with " + c.Names(wrong));
                    }
                }

                Compare(c.Check(e), e, Holders(e), Drawn(c, e), o => Named(o, id => c.Names(new List<ElementId> { id })));
            }
        }

        /// <summary>
        /// The elements that stood there and lost their volume to the new ones: a wall takes the lintels it is drawn over. Only what is joined to a new
        /// element is looked at.
        /// </summary>
        public static List<WireObject> Taken(Document doc, IReadOnlyList<CreateTools.Made> made, string? unit, List<string> notes)
        {
            var itemOf = made.SelectMany(m => m.Ids.Select(id => (Id: id, m.Item))).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Item);
            var seen = new HashSet<ElementId>(itemOf.Keys);
            var rows = new List<WireObject>();
            var clock = Stopwatch.StartNew();
            var left = 0;
            foreach (var e in itemOf.Keys.Select(id => doc.GetElement(id)).Where(e => e != null && Is(e, Bodies)))
            {
                foreach (var id in JoinGeometryUtils.GetJoinedElements(doc, e).Where(id => !seen.Contains(id)))
                {
                    if (!(doc.GetElement(id) is { } other) || !HasBody(other) || !JoinGeometryUtils.IsCuttingElementInJoin(doc, e, other))
                    {
                        continue;
                    }

                    seen.Add(id);
                    if (clock.ElapsedMilliseconds > MaxMs)
                    {
                        left++;
                        continue;
                    }

                    var check = new Comparison(unit);
                    var holders = Holders(other);
                    string Name(Element o) => Named(o, h => Ids.Of(h) + (itemOf.TryGetValue(h, out var item) ? " (items[" + item + "])" : string.Empty));
                    Compare(check, other, holders, null, Name);
                    if (check.Differs.Count > 0)
                    {
                        var older = holders.Where(h => !itemOf.ContainsKey(h.Id)).Select(Name).ToList();
                        rows.Add(new WireObject { { "id", Ids.Of(id) }, { "name", Describe.SafeName(other) }, { ReadBackReport.Changes, JoinOrder.Changes(check, older) } });
                    }
                }
            }

            if (left > 0)
            {
                notes.Add("Not measured, to save time: whether " + left + " more elements that the new ones cut have a body left. model_check 'lod' tells it for beams and columns (without_own_solid).");
            }

            return rows;
        }

        /// <summary>
        /// The new beams that lie in a wall without a join, and the beams that lie in a new wall so. Both have a body there, which no comparison of one
        /// element tells. Who asked for 'beams_cut' has his answer already.
        /// </summary>
        public static void InTwo(Document doc, IReadOnlyList<CreateTools.Made> made, string? unit, List<string> notes)
        {
            var asked = new HashSet<ElementId>(made.Where(m => m.Asked.Place.BeamsCut).SelectMany(m => m.Ids));
            var mine = made.SelectMany(m => m.Ids).Where(id => !asked.Contains(id)).Distinct().Select(id => doc.GetElement(id)).Where(e => (e is Wall || IsBeam(e)) && HasBody(e)).ToList();
            var bodies = new BeamsInWalls(doc);
            var pairs = new Dictionary<(long Beam, long Wall), double>();
            var left = 0;
            foreach (var e in mine)
            {
                var (found, isAll) = bodies.Around(e);
                left += isAll ? 0 : 1;
                var joined = found.Count == 0 ? new List<long>() : JoinedTo(doc, Ids.Of(e.Id));
                foreach (var (id, volume) in found.Where(o => !asked.Contains(Ids.Make(o.Id)) && !joined.Contains(o.Id)))
                {
                    pairs[e is Wall ? (id, Ids.Of(e.Id)) : (Ids.Of(e.Id), id)] = volume;
                }
            }

            notes.AddRange(new[]
            {
                JoinOrder.InTwo(pairs.Select(p => (p.Key.Beam, p.Key.Wall, p.Value)).ToList(), unit),
                bodies.Unread,
                left == 0 ? null : "Not looked at in full, to save time: whether " + left + " of the new walls and beams hold the same volume as a beam or wall that they are not joined to. With fewer of them in one call all are looked at.",
            }.OfType<string>());
        }

        private static List<Element> Holders(Element e) =>
            JoinGeometryUtils.GetJoinedElements(e.Document, e).Select(id => e.Document.GetElement(id)).Where(o => o != null && JoinGeometryUtils.IsCuttingElementInJoin(e.Document, o, e)).ToList();

        private static string Named(Element e, Func<ElementId, string> id) =>
            (DesignKinds.Word(Ids.BuiltInCategoryName(e.Category?.Id ?? ElementId.InvalidElementId) ?? "element")) + " " + id(e.Id);

        private static void Compare(Comparison check, Element e, List<Element> holders, double? drawn, Func<Element, string> name)
        {
            if (holders.Count == 0 || !(Volume(e) is { } own))
            {
                return; // nothing was taken in a join: what openings and slopes cut off is no loss
            }

            var isUsual = IsBeam(e) && holders.All(o => Is(o, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns)); // a short beam between thick columns
            JoinOrder.Compare(check, Ids.Of(e.Id), own, isUsual ? null : drawn ?? Whole(e), holders.Select(o => (Ids.Of(o.Id), name(o))).ToList());
        }

        /// <summary>The volume of a new floor from its outline; null for one with an opening of its own, and for everything else.</summary>
        private static double? Drawn(ReadBack.Case c, Element e) =>
            e is Floor floor && c.Kind == "floor" && c.Place.Loops is { } loops && !HasInserts(floor) && ReadBack.Number(floor, BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM) is { } thickness
                ? PlanGeometry.Area(loops.Select(l => (IReadOnlyList<double[]>)l.Select(ReadBack.Flat).ToList()).ToList()) * thickness : (double?)null;

        /// <summary>
        /// The volume before joins: Revit keeps the shape of a family, and a straight wall has a length, a height and a thickness. Null when that does not
        /// tell it, as for a wall with openings or an outline of its own, or attached to a roof, and for everything that a void cuts.
        /// </summary>
        private static double? Whole(Element e)
        {
            switch (e)
            {
                case FamilyInstance f:
                    return IsCut(f) ? null : Sum(f, () => f.GetOriginalGeometry(new Options { DetailLevel = ViewDetailLevel.Fine })) is { } before && !JoinOrder.IsNothing(before) ? before : (double?)null;
                case Wall { Location: LocationCurve line } wall:
                    var isShaped = wall.SketchId != ElementId.InvalidElementId || HasInserts(wall) || IsAttached(wall, BuiltInParameter.WALL_TOP_IS_ATTACHED) || IsAttached(wall, BuiltInParameter.WALL_BOTTOM_IS_ATTACHED) || IsCut(wall);
                    return JoinOrder.OfWall(line.Curve.Length, wall.Width, ReadBack.Number(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM), isShaped);
                default:
                    return null;
            }
        }

        private static double? Sum(Element e, Func<GeometryElement?>? read)
        {
            var source = ModelSource.Own(e.Document);
            var volume = HostSolids.Parts(source, e, read).Sum(p => p.Solid.Volume);
            return source.Unread.Notes().Count == 0 ? volume : (double?)null;
        }

        private static bool HasInserts(HostObject host) => host.FindInserts(true, true, true, true).Count > 0;

        private static bool IsAttached(Wall wall, BuiltInParameter end) => wall.get_Parameter(end)?.AsInteger() == 1;

        /// <summary>Whether a void or another solid cuts it, which is no join.</summary>
        private static bool IsCut(Element e) =>
            (InstanceVoidCutUtils.CanBeCutWithVoid(e) && InstanceVoidCutUtils.GetCuttingVoidInstances(e).Count > 0) || (SolidSolidCutUtils.IsAllowedForSolidCut(e) && SolidSolidCutUtils.GetCuttingSolids(e).Count > 0);

        /// <summary>An element that is made of something: a curtain or stacked wall has its body in other elements.</summary>
        public static bool HasBody(Element e) => Is(e, Bodies) && !(e is Wall { WallType: { Kind: not WallKind.Basic } });

        /// <summary>Whether another element stands at the same time as a new one: a demolished wall and one of another design option are not there for it.</summary>
        public static bool StandsWith(Element other, Element mine) => JoinOrder.StandsWith(
            other.DemolishedPhaseId is { } phase && phase != ElementId.InvalidElementId,
            other.DesignOption is { } option ? Ids.Of(option.Id) : (long?)null,
            other.DesignOption is { IsPrimary: true },
            mine.DesignOption is { } own ? Ids.Of(own.Id) : (long?)null);

        public static bool IsBeam(Element? e) => e is FamilyInstance && Is(e, BuiltInCategory.OST_StructuralFraming);

        private static bool Is(Element e, params BuiltInCategory[] categories) => e.Category is { } c && categories.Any(b => Ids.Of(c.Id) == (long)b);
    }
}
