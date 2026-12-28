namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// The routes of model_create_elements (pipe, duct, cable_tray, conduit): one segment per straight run, a fitting at every corner and
    /// change of size, a slope, and its ends connected to equipment and to other runs. All lengths and points in here are feet.
    /// </summary>
    internal static class CreateMepRoutes
    {
        private const double Parallel = 1 - 1e-6; // cosine of the angle up to which two directions count as the same

        private static readonly BuiltInParameter[] SizeParameters =
        {
            BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM,
            BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM,
        };

        /// <summary>
        /// Draws the route. A corner without a fitting stays open and is noted; it does not fail the item. An element that the ends were to be
        /// connected to, and that they do not reach, does.
        /// </summary>
        public static IEnumerable<Element> Make(CreateItem item, Func<ElementId, XYZ, XYZ, MEPCurve> create)
        {
            var doc = item.Doc;
            var units = Units(item);
            var (level, route) = Read(item);
            var sizes = route.Sizes;
            var at = route.Corners.Select(P).ToList();
            var curves = new List<MEPCurve>();
            for (var i = 1; i < at.Count; i++)
            {
                curves.Add(create(level.Id, at[i - 1], at[i]));
            }

            // Size first: a fitting takes the size its segments have when it is made, and has no size parameters of its own to set.
            item.ApplySet(curves);
            for (var i = 0; sizes != null && i < curves.Count; i++)
            {
                SetSize(curves[i], sizes[i]);
            }

            doc.Regenerate();
            for (var i = 0; sizes != null && i < curves.Count; i++)
            {
                var asked = sizes[i];
                if (!Nominal(curves[i]).Fits(asked))
                {
                    throw ToolArgs.Invalid("Revit made segment " + i + " " + Nominal(curves[i]).Text(units) + " instead of " + asked.Text(units) + ".");
                }
            }

            CheckSizes(item, curves, sizes);
            TurnRisers(doc, curves);
            var ids = curves.Select(c => c.Id).ToList();
            var joiner = new MepJoiner(item);
            var joints = Enumerable.Range(1, ids.Count - 1).Select(i => Corner(doc, ids[i - 1], ids[i], at[i])).ToList();
            if (ids.Count > 2 && at[0].DistanceTo(at[ids.Count]) < CreateModelKinds.Millimeter)
            {
                joints.Add(Corner(doc, ids[ids.Count - 1], ids[0], at[0]));
            }

            var open = 0;
            foreach (var joint in joints)
            {
                if (joiner.Make(joint) is { } reason)
                {
                    open++;
                    item.Notes.Add("no " + joint.Fitting + " at " + units.Point(joint.At) + (joint.Angle > 0 ? " (turn of " + MepUnits.Degrees(joint.Angle) + " degrees)" : string.Empty)
                        + ", the segments are not connected there: " + reason);
                }
            }

            var fittings = joiner.Fittings.Select(id => PartTypeOf((doc.GetElement(id) as FamilyInstance)?.Symbol) ?? "fitting").GroupBy(p => p).Select(g => g.Count() + " " + g.Key.ToLowerInvariant() + "(s)").ToList();
            item.Notes.Add(ids.Count + " segment(s) of size " + string.Join(", ", ids.Concat(joiner.Runs).Select(id => Nominal((MEPCurve)doc.GetElement(id)).Text(units)).Distinct()) + ", " + (fittings.Count > 0 ? string.Join(", ", fittings) : "no fittings") + "."
                + (fittings.Count > 0 && item.Has("set") ? " 'set' went to the segments only." : string.Empty)
                + (open > 0 ? " Joints left open: " + open + "." : string.Empty));
            Connect(item, joiner, ids, new[] { at[0], at[at.Count - 1] });
            return ids.Concat(joiner.Runs).Concat(joiner.Fittings).Distinct().Select(id => doc.GetElement(id)).ToList();
        }

        /// <summary>The route that an item asks for, with one size for each segment; also in its Place. Nothing is drawn.</summary>
        internal static (Level Level, MepAsked Route) Read(CreateItem item)
        {
            var (level, given) = CreateModelKinds.Place(item, 2);
            var sizes = item.Has("sizes") ? MepRoute.Sizes(item.Key("sizes"), given.Count - 1, item.Unit!.ToFeet(1)) : null;
            if (sizes != null && SetsSize(item))
            {
                throw ToolArgs.Invalid("Pass the size in 'sizes' or in 'set', not in both.");
            }

            var points = Sloped(item, given.Select(V).ToList(), Units(item));
            var corners = MepRoute.Corners(points, sizes);
            if (corners.Count < points.Count)
            {
                item.Notes.Add((points.Count - corners.Count) + " point(s) lie on a straight run; one segment goes through them.");
            }

            var route = item.Place.Route = new MepAsked(corners.Select(i => points[i]).ToList(), sizes == null ? null : corners.Skip(1).Select(i => sizes[i - 1]).ToList(), MepRoute.Percent(item.Key("slope")) ?? 0);
            return (level, route);
        }

        private static List<Vec> Sloped(CreateItem item, List<Vec> points, MepUnits units)
        {
            if (!(MepRoute.Percent(item.Key("slope")) is { } percent) || percent == 0)
            {
                return points;
            }

            var result = MepRoute.Fall(points, percent);
            item.Notes.Add("slope " + WireValues.AsString(Math.Abs(percent)) + " %: the " + (percent > 0 ? "first" : "last") + " point is the high end; points[0] is at z = " + units.Num(result[0].Z)
                + ", the last point at z = " + units.Num(result[result.Count - 1].Z) + ".");
            return result;
        }

        private static MepJoint Corner(Document doc, ElementId from, ElementId to, XYZ corner)
        {
            var ends = new[] { from, to }.Select(id =>
            {
                var run = (MEPCurve)doc.GetElement(id);
                var end = EndAt(run, corner);
                var outward = corner - (Axis(run).GetEndPoint(0).DistanceTo(corner) < Axis(run).GetEndPoint(1).DistanceTo(corner) ? Axis(run).GetEndPoint(1) : Axis(run).GetEndPoint(0));
                return new MepEnd(Ids.Of(id), V(end.Origin), V(outward), Profile(end), true);
            }).ToList();
            var turn = ends[0].Out.AngleTo(-ends[1].Out);
            var inLine = turn < MepJoints.InLine && !ends[0].Profile.Fits(ends[1].Profile);
            return new MepJoint(inLine ? MepFitting.Transition : MepFitting.Elbow, V(corner), ends, new long[0], inLine ? 0 : turn);
        }

        /// <summary>Joins the two ends of the route to the elements of the property element.</summary>
        private static void Connect(CreateItem item, MepJoiner joiner, List<ElementId> segments, XYZ[] tips)
        {
            var targets = item.Pieces.With(item.IdList("element"));
            if (targets.Count == 0)
            {
                return;
            }

            var doc = item.Doc;
            var units = Units(item);
            targets.ForEach(id => Find.ById(doc, id, "element"));
            var tolerance = MepJoiner.Tolerance(item);
            var junction = MepJoiner.Junction(item);
            var own = item.Pieces.With(new[] { segments[0], segments[segments.Count - 1] }.Select(Ids.Of)).Select(Ids.Make).ToList(); // an elbow of two sizes cuts its segment
            List<MepPart> With(IEnumerable<long> others) => Parts(doc, own.Concat(others.Select(Ids.Make)))
                .Select(p => own.Any(o => Ids.Of(o) == p.Id) ? Tips(p, tips) : p).ToList();

            var plan = MepJoints.Plan(With(targets), tolerance, junction, units);
            var joints = plan.Joints.Where(j => j.Elements.Any(e => own.Any(o => Ids.Of(o) == e))).ToList();
            var missed = item.IdList("element").Where(t => !joints.Any(j => j.Elements.Intersect(item.Pieces.With(new[] { t })).Any())).ToList();
            if (missed.Count > 0)
            {
                throw ToolArgs.Invalid("The route does not reach " + string.Join(", ", missed) + ": " + string.Join(" ", missed.SelectMany(m => Why(m, With, own, tolerance, junction, units)).Distinct().Take(3)));
            }

            item.Notes.AddRange(plan.Notes);
            foreach (var joint in joints)
            {
                if (joiner.Make(joint) is { } reason)
                {
                    throw ToolArgs.Invalid("no " + joint.Text(units) + ": " + reason);
                }

                item.Notes.Add("connected: " + joint.Text(units) + ".");
            }

            item.Around.AddRange(targets.Select(Ids.Make));
        }

        /// <summary>Of the segments of a route only the two tips are free: a corner without an elbow is no place to connect to.</summary>
        private static MepPart Tips(MepPart part, XYZ[] tips) =>
            new MepPart(part.Id, part.Domain, part.Free.Where(e => tips.Any(t => t.DistanceTo(P(e.At)) < CreateModelKinds.Millimeter)), part.Start, part.End, part.PrefersTap, part.System);

        private static IEnumerable<string> Why(long target, Func<IEnumerable<long>, List<MepPart>> with, List<ElementId> own, double tolerance, string? junction, MepUnits units)
        {
            var parts = with(new[] { target });
            var other = parts.Where(p => p.Id == target).ToList();
            foreach (var part in parts.Where(p => own.Any(o => Ids.Of(o) == p.Id) && p.Free.Count > 0))
            {
                foreach (var problem in MepJoints.Plan(new[] { part }.Concat(other.Take(1)).ToList(), tolerance, junction, units).Problems)
                {
                    yield return problem;
                }
            }

            foreach (var end in other.SelectMany(p => p.Free).Where(e => !e.IsRun))
            {
                yield return "Free connector of " + target + ": " + units.Point(end.At) + ", looks along " + MepJoints.Direction(end.Out) + ", " + end.Profile.Text(units) + (end.System == null ? string.Empty : ", " + end.System) + ".";
            }
        }

        // ---- sizes ----

        public static void SetSize(MEPCurve run, MepProfile size)
        {
            var round = size.Shape == MepProfile.RoundShape;
            var (first, second) = run switch
            {
                Pipe => (BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.INVALID),
                Conduit => (BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, BuiltInParameter.INVALID),
                CableTray => (BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM),
                _ => round ? (BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, BuiltInParameter.INVALID) : (BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM),
            };
            if (round != (second == BuiltInParameter.INVALID)
                || !CreateModelKinds.TrySet(run, first, size.Width)
                || (!round && !CreateModelKinds.TrySet(run, second, size.Height)))
            {
                throw ToolArgs.Invalid("Type '" + run.Name + "' takes " + (Profile(Ends(run)[0]).Shape == MepProfile.RoundShape ? "a diameter" : "[width, height]") + ", not a size of "
                    + (round ? "one number" : "two numbers") + ": change the size or the 'type'.");
            }
        }

        /// <summary>The profile that the size of an item asks for; Invalid when it gives no size.</summary>
        public static ConnectorProfileType ShapeOf(CreateItem item)
        {
            if (item.Key("sizes") is List<object?> { Count: > 0 } sizes)
            {
                return sizes[0] is List<object?> { Count: 2 } ? ConnectorProfileType.Rectangular : ConnectorProfileType.Round;
            }

            return CreateModelKinds.Sets(item, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM) ? ConnectorProfileType.Round
                : CreateModelKinds.Sets(item, BuiltInParameter.RBS_CURVE_WIDTH_PARAM) || CreateModelKinds.Sets(item, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM) ? ConnectorProfileType.Rectangular
                : ConnectorProfileType.Invalid;
        }

        private static bool SetsSize(CreateItem item) => SizeParameters.Any(p => CreateModelKinds.Sets(item, p));

        /// <summary>Refuses a size that was asked for and is in no catalogue, unless any_size is true.</summary>
        private static void CheckSizes(CreateItem item, List<MEPCurve> curves, IReadOnlyList<MepProfile>? sizes)
        {
            var any = item.Flag(MepSizes.OptOut);
            if (any || (sizes == null && !SetsSize(item)))
            {
                return;
            }

            foreach (var curve in curves.GroupBy(c => Nominal(c).Text(Units(item))).Select(g => g.First()))
            {
                MepCatalog.CheckSize(item, curve);
            }
        }

        // ---- risers ----

        /// <summary>
        /// Turns vertical ducts and trays around their own axis until the profile fits the elbow to the neighbour. Revit creates all of them
        /// with the same orientation, and an elbow bends a profile but cannot twist it.
        /// </summary>
        private static void TurnRisers(Document doc, List<MEPCurve> curves)
        {
            if (curves.Count < 2 || Ends(curves[0])[0].Shape == ConnectorProfileType.Round)
            {
                return;
            }

            var risers = curves.Select(c => Math.Abs(Direction(c).Z) >= Parallel).ToList();
            for (var i = 0; i < curves.Count; i++)
            {
                var beside = risers[i] ? MepRoute.BendOf(risers, i) : -1;
                if (beside < 0)
                {
                    continue;
                }

                var riser = Direction(curves[i]);
                var neighbour = curves[beside];
                var bend = Direction(neighbour).CrossProduct(riser);

                var wanted = Transform.CreateRotation(bend.Normalize(), Direction(neighbour).AngleTo(riser)).OfVector(ProfileUp(neighbour));
                var start = Axis(curves[i]).GetEndPoint(0);
                ElementTransformUtils.RotateElement(doc, curves[i].Id, Line.CreateBound(start, start + riser), ProfileUp(curves[i]).AngleOnPlaneTo(wanted, riser));
            }

            doc.Regenerate();
        }

        /// <summary>The direction in which the height of a duct or tray is measured; a tray is open to this side.</summary>
        private static XYZ ProfileUp(MEPCurve curve) => curve is CableTray tray ? tray.CurveNormal : Ends(curve)[0].CoordinateSystem.BasisY;
    }
}
