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
        private const int MaxMs = 10000; // for the elements that nobody named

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
            var asked = made.Where(m => m.Asked.Place.BeamsCut).SelectMany(m => m.Ids.Select(id => (m.Asked, Id: Ids.Of(id)))).ToList();
            if (asked.Count == 0)
            {
                return;
            }

            var plan = JoinOrder.BeamsOverWalls(
                asked.Select(a => a.Id), id => JoinedTo(doc, id), id => IsBeam(doc.GetElement(Ids.Make(id))), id => doc.GetElement(Ids.Make(id)) is Wall, (by, of) => Cuts(doc, by, of));
            foreach (var item in asked.Where(a => plan.Alone.Contains(a.Id)).Select(a => a.Asked).Distinct())
            {
                item.Leave(Option, "no wall is joined to this beam. A wall made later takes its volume all the same: give " + Option + " on that wall too, or use model_transform_elements, action " + JoinOrder.Cut + ", afterwards.");
            }

            if (plan.Pairs.Count == 0)
            {
                return;
            }

            try
            {
                ModelEdit.InTransaction(
                    doc,
                    Step,
                    () =>
                    {
                        foreach (var pair in plan.Pairs)
                        {
                            Do(doc, JoinOrder.Cut, pair);
                        }
                    },
                    failures);
            }
            catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
            {
                var known = ex as BridgeToolException;
                throw new BridgeToolException(
                    known?.Code ?? GatewayErrorCodes.Conflict,
                    "Nothing was created, the other items were rolled back too: Revit does not let the beams cut the walls (" + Option + "): " + ModelEdit.Reason(ex),
                    known?.Details);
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

                Compare(c.Check(e), e, Drawn(c, e), id => c.Names(new List<ElementId> { id }));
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
                    Compare(check, other, null, o => Ids.Of(o) + (itemOf.TryGetValue(o, out var item) ? " (items[" + item + "])" : string.Empty));
                    if (check.Differs.Count > 0)
                    {
                        rows.Add(new WireObject { { "id", Ids.Of(id) }, { "name", Describe.SafeName(other) }, { ReadBackReport.Changes, check.AsChanges() } });
                    }
                }
            }

            if (left > 0)
            {
                notes.Add("Not measured, to save time: whether " + left + " more elements that the new ones cut have a body left. model_check 'lod' tells it for beams and columns (without_own_solid).");
            }

            return rows;
        }

        private static void Compare(Comparison check, Element e, double? drawn, Func<ElementId, string> name)
        {
            var doc = e.Document;
            var holders = JoinGeometryUtils.GetJoinedElements(doc, e).Select(id => doc.GetElement(id)).Where(o => o != null && JoinGeometryUtils.IsCuttingElementInJoin(doc, o, e)).ToList();
            if (holders.Count == 0 || !(Volume(e) is { } own))
            {
                return; // nothing was taken in a join: what openings and slopes cut off is no loss
            }

            var isUsual = IsBeam(e) && holders.All(o => Is(o, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns)); // a short beam between thick columns
            JoinOrder.Compare(check, own, isUsual ? null : drawn ?? Whole(e), holders.Select(o => DesignKinds.Word(Ids.BuiltInCategoryName(o.Category?.Id ?? ElementId.InvalidElementId) ?? "element") + " " + name(o.Id)).ToList());
        }

        /// <summary>The volume of a new floor from its outline; null for one with an opening of its own, and for everything else.</summary>
        private static double? Drawn(ReadBack.Case c, Element e) =>
            e is Floor floor && c.Kind == "floor" && c.Place.Loops is { } loops && !HasInserts(floor) && ReadBack.Number(floor, BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM) is { } thickness
                ? PlanGeometry.Area(loops.Select(l => (IReadOnlyList<double[]>)l.Select(ReadBack.Flat).ToList()).ToList()) * thickness : (double?)null;

        /// <summary>
        /// The volume before joins: Revit keeps the shape of a family, and a straight wall has a length, a height and a thickness. Null when that does not
        /// tell it, as for a wall with openings or an outline of its own.
        /// </summary>
        private static double? Whole(Element e)
        {
            switch (e)
            {
                case FamilyInstance f:
                    return Sum(f, () => f.GetOriginalGeometry(new Options { DetailLevel = ViewDetailLevel.Fine })) is { } before && !JoinOrder.IsNothing(before) ? before : (double?)null;
                case Wall { Location: LocationCurve line } wall when wall.SketchId == ElementId.InvalidElementId && !HasInserts(wall):
                    return line.Curve.Length * wall.Width * ReadBack.Number(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM);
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

        /// <summary>An element that is made of something: a curtain or stacked wall has its body in other elements.</summary>
        private static bool HasBody(Element e) => Is(e, Bodies) && !(e is Wall { WallType: { Kind: not WallKind.Basic } });

        private static bool IsBeam(Element? e) => e is FamilyInstance && Is(e, BuiltInCategory.OST_StructuralFraming);

        private static bool Is(Element e, params BuiltInCategory[] categories) => e.Category is { } c && categories.Any(b => Ids.Of(c.Id) == (long)b);
    }
}
