namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>Something that a hanger reaches into.</summary>
    internal sealed class HangerHit
    {
        public HangerHit(string key, string with, double into, HangerRun? run, Func<TriMesh?> mesh, bool isRun = false) => (Key, With, Into, Run, Mesh, IsRun) = (key, with, into, run, mesh, isRun);

        public string Key { get; }

        /// <summary>For the answer: "wall 123".</summary>
        public string With { get; }

        /// <summary>How far the two share the same space.</summary>
        public double Into { get; }

        /// <summary>The run it hits, or the one that the hanger it hits belongs to; null for a wall and the like.</summary>
        public HangerRun? Run { get; }

        /// <summary>It hits <see cref="Run"/> itself.</summary>
        public bool IsRun { get; }

        /// <summary>Its real surface; null when that cannot say more than the measure does.</summary>
        public Func<TriMesh?> Mesh { get; }
    }

    /// <summary>
    /// The walls, structure, runs and hangers around new hangers, in the model and in links. The body of a hanger is compared with them after it
    /// is made: before that nobody knows how wide a family really is.
    /// </summary>
    internal sealed class HangerObstacles
    {
        private static readonly List<ElementId> Structure = new[]
        {
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_StructuralFoundation,
        }.Select(c => new ElementId(c)).ToList();

        private static readonly Dictionary<BuiltInCategory, string> RunWords = new Dictionary<BuiltInCategory, string>
        {
            { BuiltInCategory.OST_PipeCurves, "pipe" }, { BuiltInCategory.OST_DuctCurves, "duct" }, { BuiltInCategory.OST_CableTray, "cable tray" }, { BuiltInCategory.OST_Conduit, "conduit" },
        };

        private const double Insulated = 0.5; // feet; the box of a run leaves out its insulation

        /// <summary>Everything that can lie on a hanger.</summary>
        private static readonly List<ElementId> Carried = RunWords.Keys.Concat(new[]
        {
            BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_FabricationPipework, BuiltInCategory.OST_FabricationDuctwork, BuiltInCategory.OST_FabricationContainment,
        }).Select(c => new ElementId(c)).ToList();

        private readonly List<(ModelSource Source, Element Element, Box Box, string Name)> _solids = new List<(ModelSource Source, Element Element, Box Box, string Name)>();
        private readonly List<(ModelSource Source, Element Element, HangerRun Run, string Name)> _runs = new List<(ModelSource Source, Element Element, HangerRun Run, string Name)>();
        private readonly List<(Element Element, HangerBody Body, P3 At, HangerRun? Run)> _hangers = new List<(Element Element, HangerBody Body, P3 At, HangerRun? Run)>();
        private readonly Dictionary<string, List<HostFace>> _faces = new Dictionary<string, List<HostFace>>();
        private readonly Dictionary<string, TriMesh> _meshes = new Dictionary<string, TriMesh>();
        private readonly BoxGrid _solidGrid = new BoxGrid();
        private readonly BoxGrid _runGrid = new BoxGrid();
        private readonly BoxGrid _hangerGrid = new BoxGrid();
        private readonly ModelSource _own;

        /// <param name="boxes">Around each line with hangers, as far as they may reach. What lies between the lines is left out.</param>
        public HangerObstacles(RunScope scope, IReadOnlyCollection<Box> boxes)
        {
            _own = scope.Check.Sources[0];
            if (!(Box.Around(boxes.SelectMany(b => new[] { b.Min, b.Max })) is { } around))
            {
                return;
            }

            var places = new BoxGrid(boxes);
            foreach (var source in scope.Check.Sources)
            {
                string Named(string word, Element e) => word + " " + Ids.Of(e.Id) + (source.Link == null ? string.Empty : " (link '" + source.Doc.Title + "')");
                foreach (var e in source.Near(Structure, around).Where(e => !(e is Wall { IsStackedWall: true })))
                {
                    scope.StopWhenLate();
                    if (source.BoxOf(e) is { } box && places.Near(box).Count > 0)
                    {
                        _solidGrid.Add(box);
                        var kind = HostKinds.Of(Ids.BuiltInCategoryName(e.Category.Id), false);
                        _solids.Add((source, e, box, Named(kind == HostKinds.Other ? "element" : kind, e)));
                    }
                }

                foreach (var e in source.Near(RunWords.Keys.Select(c => new ElementId(c)).ToList(), around).Where(MepReader.IsRun))
                {
                    scope.StopWhenLate();
                    if (source.BoxOf(e) is { } box && places.Near(box.Grown(Insulated)).Count > 0 && MepReader.Body(e, out _) is { } body)
                    {
                        _runGrid.Add(InModel(source, body).Box);
                        _runs.Add((source, e, new HangerRun(Ids.Of(e.Id), 0, InModel(source, body), Math.Max(body.Width, body.Height)), Named(RunWords[(BuiltInCategory)Ids.Of(e.Category.Id)], e)));
                    }
                }
            }
        }

        /// <summary>A hanger that stood here before the call.</summary>
        /// <param name="run">One that it carries, when that is known.</param>
        public void Add(Element hanger, HangerBody body, P3 at, HangerRun? run)
        {
            _hangers.Add((hanger, body, at, run));
            _hangerGrid.Add(body.BoxAt(at));
        }

        /// <summary>
        /// What may lie on a hanger besides the runs in <paramref name="hung"/>, in the model and in links; null when the hanger has no box. Everything
        /// between its outermost parts counts, because a trapeze can have a second tier. A fabrication part or a flexible run has no axis to
        /// measure from, so its box decides.
        /// </summary>
        public static List<string>? AlsoOn(RunScope scope, Element hanger, HangerShape shape, ICollection<long> hung)
        {
            if (!(scope.Check.Sources[0].BoxOf(hanger) is { } box))
            {
                return null;
            }

            var found = new List<string>();
            var body = BodyOf(hanger, shape.Middle, shape.Along);
            foreach (var source in scope.Check.Sources)
            {
                foreach (var e in source.Near(Carried, box.Grown(Insulated)).Where(e => (e is FabricationPart || MepReader.IsRun(e)) && !(source.Link == null && hung.Contains(Ids.Of(e.Id)))))
                {
                    scope.StopWhenLate();
                    var run = e is FabricationPart || MepReader.Body(e, out _) is not { } straight ? null : InModel(source, straight);
                    if (run == null ? source.BoxOf(e) is { } other && other.Overlaps(box)
                        : Holds(shape, new HangerRun(Ids.Of(e.Id), 0, run, run.Width)) || (body == null ? run.Box.Overlaps(box) : body.Spans(shape.Middle, run)))
                    {
                        found.Add(source.IdOf(e).ToString() ?? string.Empty);
                    }
                }
            }

            return found;
        }

        /// <summary>What a hanger that stood here before reaches into, without itself and the runs that it carries.</summary>
        /// <param name="host">The key of what it hangs from.</param>
        /// <param name="underside">Where that begins, in the model.</param>
        public List<HangerHit> HitsOf(Element hanger, HangerBody body, HangerShape shape, ICollection<long> carried, string? host, double? underside, ICollection<string>? through = null)
        {
            var hits = Hits(body, shape.Middle, carried, host, underside, through);
            hits.RemoveAll(h => h.Key == _own.Key(hanger) || (h.IsRun && Holds(shape, h.Run!)));
            Confirm(hanger, hits);
            return hits;
        }

        /// <summary>What the hanger reaches into at this place, the deepest first.</summary>
        /// <param name="carried">The pieces of the line it carries.</param>
        /// <param name="host">The key of what it hangs from: the rods may go into that.</param>
        /// <param name="underside">Where that begins, in the model: other structure at the same height is no obstacle either.</param>
        /// <param name="through">The keys of what the rods go through to reach it, see <see cref="HostsAbove.Linings"/>.</param>
        public List<HangerHit> Hits(HangerBody body, P3 at, ICollection<long> carried, string? host, double? underside, ICollection<string>? through = null)
        {
            var hits = new List<HangerHit>();
            var box = body.BoxAt(at);
            foreach (var (source, e, around, name) in _solidGrid.Near(box).Select(i => _solids[i]))
            {
                var key = source.Key(e);
                if (key != host && through?.Contains(key) != true && body.IntoHost(at, Faces(key, source, e), underside - at.Z) is { } into)
                {
                    hits.Add(new HangerHit(key, name, into, null, () => Mesh(key, source, e)));
                }
            }

            foreach (var (source, e, run, name) in _runGrid.Near(box).Select(i => _runs[i]))
            {
                if (!(source.Link == null && carried.Contains(run.Id)) && body.IntoRun(at, run.Body) is { } into)
                {
                    var key = source.Key(e);
                    hits.Add(new HangerHit(key, name, into, run, () => HasInsulation(e) ? null : Mesh(key, source, e), isRun: true)); // the insulation is no part of the mesh
                }
            }

            foreach (var (e, other, there, run) in _hangerGrid.Near(box).Select(i => _hangers[i]))
            {
                if (body.Into(at, other, there) is { } into)
                {
                    var key = _own.Key(e);
                    hits.Add(new HangerHit(key, "hanger " + Ids.Of(e.Id), into, run, () => Mesh(key, _own, e)));
                }
            }

            return hits.OrderByDescending(h => h.Into).ToList();
        }

        /// <summary>
        /// Drops the hits that are none: a family drawn as one solid has a box around its bar and rods, and a pipe may pass between them. What
        /// Revit cannot mesh stays.
        /// </summary>
        public void Confirm(Element hanger, List<HangerHit> hits)
        {
            if (hits.Count > 0)
            {
                Confirm(MeshNow(hanger), hits);
            }
        }

        /// <param name="body">The surface of the hanger, also at a place where it does not stand yet.</param>
        public static void Confirm(TriMesh body, List<HangerHit> hits) => hits.RemoveAll(h => body is { IsPartial: false, Count: > 0 } && h.Mesh() is { IsPartial: false, Count: > 0 } other && !(MeshGap.Between(body, other, 0) is { Distance: <= 1e-6 }));

        /// <summary>The surface of a hanger that may have moved since the last look.</summary>
        public TriMesh MeshNow(Element hanger) => HostSolids.Mesh(_own, hanger);

        public TriMesh MeshOf(Element hanger) => Mesh(_own.Key(hanger), _own, hanger);

        /// <summary>The body of a hanger that is in the model; null when it has no solid.</summary>
        public static HangerBody? BodyOf(Element hanger, P3 at, P3 along) => HangerBody.Of(
            HostSolids.Solids(hanger).Select(s => (IReadOnlyList<P3>)s.Edges.Cast<Edge>().SelectMany(e => e.Tessellate()).Select(ModelSource.Of).ToList()), at, along);

        private static bool Holds(HangerShape shape, HangerRun run) => HangerLine.Of(new[] { run }, (_, _) => false).Any(l => shape.PlaceOn(l) != null);

        private static bool HasInsulation(Element run) => MepReader.Number(run, BuiltInParameter.RBS_REFERENCE_INSULATION_THICKNESS) > 0;

        private static RunBody InModel(ModelSource source, RunBody body) => source.Link == null ? body : new RunBody(
            source.Point(CreateSleeveKind.ToXyz(body.From)), source.Point(CreateSleeveKind.ToXyz(body.To)), body.Round, body.Width, body.Height, source.Vector(CreateSleeveKind.ToXyz(body.Across)));

        private List<HostFace> Faces(string key, ModelSource source, Element e) => _faces.TryGetValue(key, out var known) ? known : _faces[key] = HostSolids.Faces(source, e);

        private TriMesh Mesh(string key, ModelSource source, Element e) => _meshes.TryGetValue(key, out var known) ? known : _meshes[key] = HostSolids.Mesh(source, e);
    }
}
