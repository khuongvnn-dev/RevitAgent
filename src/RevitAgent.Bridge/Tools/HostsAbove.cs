namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// The walls, floors, roofs and beams around and above the runs of a scope, in the model and in links: some of them carry hangers (the hosts
    /// of the item, or floors, beams and roofs), the rods keep out of all others.
    /// </summary>
    internal sealed class HostsAbove
    {
        private static readonly BuiltInCategory[] Structure = { BuiltInCategory.OST_Floors, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_Roofs };

        private readonly double _reach;
        private readonly List<(ModelSource Source, Element Element, Box Box, bool Carries)> _hosts = new List<(ModelSource Source, Element Element, Box Box, bool Carries)>();
        private readonly Dictionary<int, List<HostFace>> _faces = new Dictionary<int, List<HostFace>>();

        public HostsAbove(RunScope scope, IEnumerable<RunBody> runs, double reach)
        {
            _reach = reach;
            if (!(Box.Around(runs.SelectMany(r => new[] { r.Box.Min, r.Box.Max })) is { } all))
            {
                return;
            }

            var around = new Box(all.Min, all.Max + new P3(0, 0, reach)).Grown(0.5); // the rods stand beside the runs
            var check = scope.Check;
            var carry = check.AgainstOr(Structure.Select(c => new ElementId(c)));
            var named = scope.NamedHosts();
            Add(check.Sources[0], named, true);
            var ids = new HashSet<ElementId>(named.Select(e => e.Id));
            foreach (var source in check.Sources)
            {
                var near = source.Near(PenetrationCheck.UsualHosts().Union(carry).ToList(), around).Where(e => !(e is Wall { IsStackedWall: true }) && !(source == check.Sources[0] && ids.Contains(e.Id)));
                foreach (var kind in near.ToLookup(e => carry.Contains(e.Category.Id)))
                {
                    Add(source, kind, kind.Key);
                }
            }
        }

        /// <summary>What is above and around one line.</summary>
        /// <param name="rods">How far the rods stand beside the axis; 0 for one above it.</param>
        public Overhead Over(HangerLine line, double rods)
        {
            var overhead = new Overhead(line, rods, _reach);
            var to = line.Point(line.Length);
            for (var i = 0; i < _hosts.Count; i++)
            {
                var (_, element, box, carries) = _hosts[i];
                box = box.Grown(rods + Overhead.Beside);
                if (new Box(box.Min - new P3(0, 0, _reach), box.Max).Touches(line.From, to))
                {
                    overhead.Add(i, Faces(i), carries, Category(element) is BuiltInCategory.OST_StructuralFraming or BuiltInCategory.OST_Walls);
                }
            }

            return overhead;
        }

        /// <summary>The parts of a line that lie inside a floor: in its build-up they rest on what is below and need no hanger.</summary>
        public List<BarePart> InFloors(Overhead overhead) => overhead.InsideParts
            .Where(p => _hosts[p.Host].Element is Floor)
            .Select(p => (Part: p, _hosts[p.Host].Element, _hosts[p.Host].Source))
            .Select(p => new BarePart(p.Part.From, p.Part.To, "inside floor " + Ids.Of(p.Element.Id) + (p.Source.Link == null ? string.Empty : " (link '" + p.Source.Doc.Title + "')") + ", which carries it", false)).ToList();

        /// <summary>The underside of the host that carries a hanger at <paramref name="at"/>; null when there is none in reach, or when the run is inside one.</summary>
        public (double Z, Element Host, ModelSource Source)? Underside(P3 at, out bool inside)
        {
            var up = at + new P3(0, 0, _reach);
            var above = Enumerable.Range(0, _hosts.Count).Where(i => _hosts[i].Carries && _hosts[i].Box.Grown(Penetrations.Touch).Touches(at, up)).ToList();
            return StructureAbove.Underside(at, above.Select(Faces), _reach, out inside) is { } found
                ? (found.Z, _hosts[above[found.Host]].Element, _hosts[above[found.Host]].Source)
                : ((double Z, Element Host, ModelSource Source)?)null;
        }

        /// <summary>The floors and roofs that the rods at this place go through to the beam in them: the key of each, its id, and how thick it is there.</summary>
        public List<(string Key, long Id, double Cover)> Linings(Overhead overhead, double at) =>
            overhead.Linings(at).Select(l => (_hosts[l.Host].Source.Key(_hosts[l.Host].Element), Ids.Of(_hosts[l.Host].Element.Id), l.Cover)).ToList();

        /// <summary>An answer of <see cref="Overhead"/> in words.</summary>
        public string? Text((int Host, bool Inside)? found) => found is { } f
            ? Overhead.Text(Category(_hosts[f.Host].Element).ToString(), Ids.Of(_hosts[f.Host].Element.Id), f.Inside, _hosts[f.Host].Source.Link == null ? null : _hosts[f.Host].Source.Doc.Title)
            : null;

        private static BuiltInCategory Category(Element e) => e.Category is { } category ? (BuiltInCategory)Ids.Of(category.Id) : BuiltInCategory.INVALID;

        private void Add(ModelSource source, IEnumerable<Element> elements, bool carries) =>
            _hosts.AddRange(elements.Select(e => (source, e, source.BoxOf(e))).Where(h => h.Item3 != null).Select(h => (h.source, h.e, h.Item3!.Value, carries)));

        private List<HostFace> Faces(int host) => _faces.TryGetValue(host, out var known) ? known : _faces[host] = HostSolids.Faces(_hosts[host].Source, _hosts[host].Element);
    }
}
