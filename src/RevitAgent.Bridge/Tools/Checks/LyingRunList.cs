namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>The runs that lie along inside a host, for model_check penetrations: listed once per host and layer, never as a missing opening.</summary>
    internal static class LyingRunList
    {
        private const int MaxIds = 20;
        private const double SameThickness = 2 * Penetrations.Touch;

        /// <summary>The thickness that the type of a wall, floor, roof or ceiling has, or the axis of a beam or column; null for a host that nothing can lie along in.</summary>
        public static (double Thickness, P3? Axis)? ShapeOf(ModelSource source, Element host)
        {
            try
            {
                switch (host)
                {
                    case Wall wall:
                        return (wall.Width, null);
                    case HostObject:
                        return (Layers(host)?.GetWidth() ?? 0, null);
                    case FamilyInstance { Location: LocationCurve { Curve: Line line } }:
                        return (0, source.Vector(line.Direction));
                    case FamilyInstance member when CheckRun.Is(member, BuiltInCategory.OST_StructuralColumns) || CheckRun.Is(member, BuiltInCategory.OST_Columns) || CheckRun.Is(member, BuiltInCategory.OST_StructuralFraming):
                        return (0, source.Vector(member.GetTotalTransform().BasisZ));
                    default:
                        return null;
                }
            }
            catch (RevitException)
            {
                return null; // then it counts as a crossing
            }
        }

        public static void Tell(CheckRun run, List<PenetrationCheck.Place> places, CheckResult result)
        {
            result.Summary["along_inside_host"] = places.Sum(p => p.Passing.Runs.Count);
            if (places.Count == 0)
            {
                return;
            }

            foreach (var group in places.Select(p => (Place: p, Layer: LayerOf(p))).GroupBy(p => (p.Place.Passing.Host, p.Layer)))
            {
                var (first, layer) = group.First();
                var all = group.Select(p => p.Place).OrderByDescending(p => p.LengthInside).ToList();
                var ids = all.SelectMany(p => p.Passing.Runs).Distinct().ToList();
                result.Add(1000 - all.Sum(p => p.LengthInside) / 1000, "along " + group.Key.Host + ":" + layer + ":" + ids.Count, () => new WireObject
                {
                    { "listed", "along_inside_host" }, { "host", MepCheck.With(run.Describe(first.Host, first.HostSource), ("is", first.Kind)) }, { "layer", layer },
                    { "thickness", run.Unit.Length(first.Lying!.Thickness) }, { "count", ids.Count }, { "length", run.Unit.Length(all.Sum(p => p.LengthInside)) },
                    { "longest", run.Unit.Length(all[0].LengthInside) }, { "at", run.Unit.Point(all[0].Passing.Crossing.Middle) }, { "runs", ids.Take(MaxIds).ToList() },
                }, problem: false);
            }

            result.Notes.Add("along_inside_host: runs that lie in a floor build-up, a chase or the like, about parallel to its faces and longer inside it than twice its thickness. They are listed once per host and layer and are no missing opening; "
                + "look whether that layer may hold them. Where such a run leaves the host square to it, it is counted as a crossing.");
        }

        /// <summary>The layers the run touches, from the outer side of a wall or the top of a slab: "Thermal/Air: XPS 100 mm"; null when it cannot be told.</summary>
        private static string? LayerOf(PenetrationCheck.Place place)
        {
            try
            {
                var (host, lying) = (place.Host, place.Lying!);
                if (!(Layers(host) is { } structure) || !structure.IsVerticallyHomogeneous() || System.Math.Abs(structure.GetWidth() - lying.Thickness) > SameThickness)
                {
                    return null;
                }

                var first = place.HostSource.Vector(host is Wall wall ? wall.Orientation : XYZ.BasisZ);
                var depth = lying.Normal.Dot(first) > 0 ? lying.Depth : lying.Thickness - lying.Depth;
                var layers = structure.GetLayers();
                return LyingRuns.Layers(depth, LyingRuns.Half(place.Passing.Body, lying.Normal), layers.Select(l => l.Width).ToList()) is { } hit
                    ? string.Join(" + ", layers.Skip(hit.First).Take(hit.Last - hit.First + 1).Where(l => l.Width > 0).Select(l => l.Function + ": " + (host.Document.GetElement(l.MaterialId)?.Name ?? "no material")))
                    : null;
            }
            catch (RevitException)
            {
                return null;
            }
        }

        private static CompoundStructure? Layers(Element host) => (host.Document.GetElement(host.GetTypeId()) as HostObjAttributes)?.GetCompoundStructure();
    }
}
