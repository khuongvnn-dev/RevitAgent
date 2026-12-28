namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// The part of <see cref="ReadBack"/> for pipes, ducts, cable trays, conduits and what stands in them. Which change of a run belongs to a
    /// joint and which one is a difference is decided in <see cref="MepCompare"/>.
    /// </summary>
    internal static class MepReadBack
    {
        /// <summary>How many ends of each element are connected; elements without a connected end are left out.</summary>
        public static Dictionary<ElementId, int> Connected(IEnumerable<Element> elements) =>
            elements.GroupBy(e => e.Id).Select(g => (g.Key, Count: Joined(g.First()))).Where(e => e.Count > 0).ToDictionary(e => e.Key, e => e.Count);

        /// <summary>Ends that were connected when their item was done and are open now: a later item or the commit took the connection away.</summary>
        public static void StayConnected(ReadBack.Case c)
        {
            foreach (var before in c.Place.Connected)
            {
                if (c.Doc.GetElement(before.Key) is { } e)
                {
                    c.Check(e).Quantity("connected ends", before.Value, Math.Min(before.Value, Joined(e)), 0, null); // a later joint can add some
                }
            }
        }

        /// <summary>
        /// Where new fittings and parts, and what was joined without one, meet their neighbours: sizes, shapes, places and directions agree by the
        /// same comparison as model_check joints. A tee that stands the wrong way round is connected as well as a right one.
        /// </summary>
        public static void Joints(ReadBack.Case c)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var units = Units(c.Item);
            void Look(Element? e, ElementId? only)
            {
                foreach (var joint in e == null ? new List<Checks.MepCheck.Joint>() : Checks.MepCheck.JointsOf(e, out _, out _))
                {
                    if ((only == null || joint.Other.Id == only) && seen.Add(joint.Key))
                    {
                        MepTurn.Compare(c.Check(e!), Ids.Of(joint.Other.Id), joint.A, joint.B, units);
                    }
                }
            }

            foreach (var part in c.Elements.Where(e => IsFitting(e) || (c.Kind == "inline_part" && e is FamilyInstance)))
            {
                Look(part, null);
            }

            foreach (var (a, b) in c.Item.Direct)
            {
                Look(c.Doc.GetElement(a), b);
            }
        }

        /// <summary>The segments of a route with the pieces that joints cut off them; the fittings behind them have nothing the caller asked for.</summary>
        public static void Route(ReadBack.Case c)
        {
            var route = c.Place.Route!;
            for (var i = 0; i < route.Segments && i < c.Elements.Count; i++)
            {
                if (!(c.Elements[i] is MEPCurve first))
                {
                    continue;
                }

                var pieces = c.Item.Pieces.With(new[] { Ids.Of(first.Id) }).Select(id => c.Doc.GetElement(Ids.Make(id))).Where(IsRun).Cast<MEPCurve>().ToDictionary(r => Ids.Of(r.Id));
                MepCompare.Segment(route, i, pieces.Values.Select(Piece).ToList(), c.ToleranceOf(pieces.Values), !c.SetMovesIt, Units(c.Item), id => c.Check(pieces[id]));
                ReadBack.LevelOf(c, c.Check(first), first);
                System(c, first);
            }
        }

        /// <summary>A valve or damper: the middle between its two connectors goes to the point, whatever its insertion point is.</summary>
        public static void InlinePart(ReadBack.Case c)
        {
            if (c.Elements.Count < 2 || !(c.Elements[0] is FamilyInstance part) || !IsRun(c.Elements[1]))
            {
                return;
            }

            var line = MepInline.Pair(CreateMepKinds.PartEnds(part, Ends(c.Elements[1])[0].Domain));
            c.Check(part).Point("point", Numbers(V(c.Place.Points![0])), line == null ? null : Numbers((line.Value.First.At + line.Value.Second.At) * 0.5), c.MovedAlong(XYZ.BasisZ));
        }

        public static void Insulation(ReadBack.Case c)
        {
            foreach (var insulation in c.Elements.OfType<InsulationLiningBase>())
            {
                c.Check(insulation).Length("thickness", c.Item.Length("thickness")!.Value, insulation.Thickness);
            }
        }

        /// <summary>The routing of a pipe or duct type: the parts that were named come first, in their order.</summary>
        public static void Type(ReadBack.Case c)
        {
            if (!(c.Elements.FirstOrDefault() is MEPCurveType type))
            {
                return;
            }

            ReadBack.Named(c);
            foreach (var (word, names) in c.Place.Routing)
            {
                c.Check(type).Text("routing " + word.Word, string.Join(", ", names), string.Join(", ", MepCatalog.InType(type, word).Take(names.Count).Select(MepCatalog.Name)));
            }

            if (MepJoiner.Junction(c.Item) is { } junction)
            {
                c.Check(type).Text("junction", junction, type.RoutingPreferenceManager.PreferredJunctionType == PreferredJunctionType.Tap ? MepFitting.Takeoff : MepFitting.Tee);
            }
        }

        internal static void System(ReadBack.Case c, MEPCurve run)
        {
            var parameter = run.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM) ?? run.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
            if (parameter == null || !c.Item.Has("system"))
            {
                c.Gaps?.Add("this run has no system type", "system");
                return;
            }

            var type = c.Doc.GetElement(parameter.AsElementId()) as ElementType;
            var names = type == null ? new string?[0] : new[] { type.Name, Find.TypeName(type), WireValues.AsString(Ids.Of(type.Id)) };
            var asked = WireValues.AsString(c.Item.Key("system"));
            c.Check(run).Text("system", asked, names.FirstOrDefault(n => Contracts.Bridge.Comparison.Same(n, asked)) ?? type?.Name);
        }

        internal static MepPiece Piece(MEPCurve run)
        {
            var (start, end) = (Axis(run).GetEndPoint(0), Axis(run).GetEndPoint(1));
            return new MepPiece(Ids.Of(run.Id), V(start), V(end), EndAt(run, start).IsConnected, EndAt(run, end).IsConnected, Nominal(run));
        }

        private static int Joined(Element e) => Ends(e).Count(c => c.IsConnected);

        private static double[] Numbers(Vec p) => new[] { p.X, p.Y, p.Z };
    }
}
