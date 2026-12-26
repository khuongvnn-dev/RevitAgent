namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What the caller writes in <c>refs</c> of the kind dimension: an element id, or id:face. Shared (linked source) by the gateway and the
    /// Bridge.
    /// </summary>
    public static class DimensionWords
    {
        public const string Center = "center";
        public const string Exterior = "exterior";
        public const string Interior = "interior";
        public const string Left = "left";
        public const string Right = "right";
        public const string Front = "front";
        public const string Back = "back";
        public const string Top = "top";
        public const string Bottom = "bottom";

        public static readonly string[] Faces = { Exterior, Interior, "core_exterior", "core_interior", "core_center", Center, Left, Right, Front, Back, Top, Bottom };

        /// <summary>The element and the face of one entry; null with the problem when it cannot be read.</summary>
        public static (long Id, string? Face)? Read(object? entry, out string? problem)
        {
            var text = (WireValues.AsString(entry) ?? string.Empty).Trim();
            var parts = text.Split(new[] { ':' }, 2);
            var face = parts.Length < 2 ? null : parts[1].Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            problem = !long.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? "refs has '" + text + "': write an element id, or id:face like 123:exterior"
                : face != null && Array.IndexOf(Faces, face) < 0 ? "refs has '" + text + "': the face must be one of " + string.Join(", ", Faces)
                : null;
            return problem == null ? (id, face) : ((long Id, string? Face)?)null;
        }

        /// <summary>For the gateway: what is wrong with the list in <paramref name="json"/>.</summary>
        public static List<string> Problems(string json)
        {
            var problems = new List<string>();
            var entries = WireJson.Parse(json) as List<object?>;
            foreach (var entry in entries ?? new List<object?>())
            {
                Read(entry, out var problem);
                if (problem != null)
                {
                    problems.Add(problem);
                }
            }

            if (entries == null || entries.Count < 2)
            {
                problems.Add("refs must list at least 2 references, e.g. [\"123:exterior\", 456]");
            }

            return problems;
        }
    }

    /// <summary>One plane or line of an element that a dimension can go to. Feet, coordinates of the model.</summary>
    internal sealed class DimensionOption
    {
        private DimensionOption(string face, P3 at, P3 direction, bool isLine, bool exact) => (Face, At, Direction, IsLine, Exact) = (face, at, direction.Unit(), isLine, exact);

        public string Face { get; }

        /// <summary>A point of it.</summary>
        public P3 At { get; }

        /// <summary>Square to the plane, or along the line.</summary>
        public P3 Direction { get; }

        public bool IsLine { get; }

        /// <summary>The place comes from geometry, so it can be compared with what Revit measures; that of a plane inside a family is only near.</summary>
        public bool Exact { get; }

        public static DimensionOption Plane(string face, P3 at, P3 normal, bool exact = true) => new DimensionOption(face, at, normal, false, exact);

        public static DimensionOption Line(string face, P3 at, P3 along) => new DimensionOption(face, at, along, true, true);

        /// <summary>The direction in which a dimension to it runs in a view; null when it is not seen as a line there.</summary>
        public P3? SeenFrom(P3 toViewer)
        {
            const double Aslant = 0.0035; // sine of 0.2 degrees: Revit takes a plane for square to the view up to about 0.1
            if (!IsLine)
            {
                return Math.Abs(Direction.Dot(toViewer)) > Aslant ? (P3?)null : (Direction - (toViewer * Direction.Dot(toViewer))).Unit();
            }

            var across = Direction.Cross(toViewer);
            return across.Length < 0.05 ? (P3?)null : across.Unit();
        }
    }

    /// <summary>One entry of <c>refs</c> with what it can mean: the centre of a column is a plane in both directions.</summary>
    internal sealed class DimensionRef
    {
        public DimensionRef(long id, IEnumerable<DimensionOption> options) => (Id, Options) = (id, options.ToList());

        public long Id { get; }

        public List<DimensionOption> Options { get; }
    }

    /// <summary>One place of the chain: which entry of the caller, and which of its options.</summary>
    internal sealed class DimensionStop
    {
        public DimensionStop(int index, DimensionRef entry, DimensionOption option, double at) => (Index, Ref, Option, At) = (index, entry, option, at);

        /// <summary>Of the entry in <c>refs</c>.</summary>
        public int Index { get; }

        public DimensionRef Ref { get; }

        public DimensionOption Option { get; }

        /// <summary>Along the chain.</summary>
        public double At { get; }

        public string Name => Ref.Id.ToString(CultureInfo.InvariantCulture) + ":" + Option.Face;
    }

    /// <summary>
    /// The arithmetic of a chain of dimensions: the common direction of its references, their order, the line through the point of the caller,
    /// and what the coordinates of the model say each segment must measure. No Revit type is used.
    /// </summary>
    internal sealed class DimensionPlan
    {
        /// <summary>Two references this near each other give a segment without length; a measured segment may be off by as much.</summary>
        public const double Same = 0.1 / 304.8;

        private const double Parallel = 0.05; // degrees
        private const double Margin = 1; // feet

        private DimensionPlan(P3 direction, List<DimensionStop> stops)
        {
            Direction = direction;
            Stops = stops;
        }

        /// <summary>From left to right in the view, or upward.</summary>
        public P3 Direction { get; }

        /// <summary>In the order of the chain.</summary>
        public List<DimensionStop> Stops { get; }

        private double Spread => Stops[Stops.Count - 1].At - Stops[0].At;

        /// <summary>The plan, or null with the reasons in <paramref name="problems"/>; they name the entries to change.</summary>
        /// <param name="right">To the right in the view, and <paramref name="up"/> upward in it.</param>
        public static DimensionPlan? Make(IReadOnlyList<DimensionRef> refs, P3 right, P3 up, List<string> problems)
        {
            var toViewer = right.Cross(up);
            var seen = refs.Select(r => r.Options.Select(o => (Option: o, Runs: o.SeenFrom(toViewer))).Where(o => o.Runs != null).Select(o => (o.Option, Runs: o.Runs!.Value)).ToList()).ToList();
            var hidden = refs.Where((r, i) => seen[i].Count == 0).ToList();
            if (hidden.Count > 0)
            {
                problems.Add("not seen as a line in this view, so no dimension can go to it: " + string.Join(", ", hidden.Select(NameOf)) + ". Use a view that looks along it (a plan for walls, a section for levels and slabs)");
                return null;
            }

            if (refs.Count < 2)
            {
                problems.Add("a dimension needs at least 2 references");
                return null;
            }

            // An entry with one meaning decides the direction; when all have several, the direction in which they lie farthest apart.
            var single = seen.FirstOrDefault(s => s.Count == 1);
            var directions = (single ?? seen[0]).Select(o => o.Runs).ToList();
            List<string>? first = null;
            DimensionPlan? best = null;
            foreach (var direction in directions)
            {
                var wrong = new List<string>();
                var plan = Along(refs, seen, Forward(direction, right, up), wrong);
                best = plan != null && (best == null || plan.Spread > best.Spread) ? plan : best;
                first ??= wrong;
            }

            problems.AddRange(best == null ? first! : new List<string>());
            return best;
        }

        /// <summary>The line of the dimension through <paramref name="through"/>, a point in the plane of the view.</summary>
        public (P3 From, P3 To) LineThrough(P3 through)
        {
            var at = through.Dot(Direction);
            return (through + (Direction * (Stops[0].At - at - Margin)), through + (Direction * (Stops[Stops.Count - 1].At - at + Margin)));
        }

        /// <summary>
        /// The stops in the order in which Revit lists the references of the finished dimension; null for one that nobody asked for. Two faces of one
        /// wall have the same id, so their references are compared by <paramref name="keys"/>, and when Revit writes these otherwise, by their order.
        /// </summary>
        public List<DimensionStop?> InOrder(IReadOnlyList<(long Id, string? Key)> listed, IReadOnlyDictionary<DimensionStop, string?> keys)
        {
            var free = Stops.ToList();
            var known = listed.Select(r => Stops.Where(s => s.Ref.Id == r.Id).ToList()).Where(s => s.Count == 1).Select(s => s[0].At).ToList();
            var backward = known.Count > 1 && known[0] > known[known.Count - 1];
            var result = new List<DimensionStop?>();
            foreach (var (id, key) in listed)
            {
                var of = free.Where(s => s.Ref.Id == id).ToList();
                var stop = of.FirstOrDefault(s => key != null && keys.TryGetValue(s, out var own) && own == key) ?? (backward ? of.LastOrDefault() : of.FirstOrDefault());
                result.Add(stop);
                if (stop != null)
                {
                    free.Remove(stop);
                }
            }

            return result;
        }

        /// <summary>What the coordinates say the distance between two stops is; null when one of them is only known roughly.</summary>
        public static double? Expected(DimensionStop a, DimensionStop b) => a.Option.Exact && b.Option.Exact ? Math.Abs(a.At - b.At) : (double?)null;

        /// <summary>
        /// One row per segment, in the unit of the call: what Revit measures from where to where, and beside it what the coordinates say when that
        /// is something else.
        /// </summary>
        /// <param name="measured">In the order of Revit; a stop is null when Revit names a reference that nobody asked for.</param>
        public static List<WireObject> Rows(IEnumerable<(DimensionStop? From, DimensionStop? To, double Value, string? Text)> measured, string? unit, out int differing)
        {
            var (feet, digits) = (EditVocabulary.FeetPer(unit) ?? 1, unit == "mm" ? 2 : unit == "cm" ? 3 : unit == "in" ? 4 : 5);
            var rows = new List<WireObject>();
            differing = 0;
            foreach (var (from, to, value, text) in measured)
            {
                var row = new WireObject { { "from", from?.Name }, { "to", to?.Name }, { "value", Math.Round(value / feet, digits) }, { "text", text } };
                if (from != null && to != null && Expected(from, to) is { } expected && Math.Abs(expected - value) > Same)
                {
                    row["by_coordinates"] = Math.Round(expected / feet, digits);
                    differing++;
                }

                rows.Add(row);
            }

            return rows;
        }

        private static DimensionPlan? Along(
            IReadOnlyList<DimensionRef> refs, List<List<(DimensionOption Option, P3 Runs)>> seen, P3 direction, List<string> problems)
        {
            var stops = new List<DimensionStop>();
            var turned = new List<(DimensionRef Ref, DimensionOption Option, double Degrees)>();
            for (var i = 0; i < refs.Count; i++)
            {
                var best = seen[i].Select(o => (o.Option, Degrees: Math.Min(o.Runs.DegreesTo(direction), o.Runs.DegreesTo(direction * -1)))).OrderBy(o => o.Degrees).First();
                if (best.Degrees > Parallel)
                {
                    turned.Add((refs[i], best.Option, best.Degrees));
                }
                else
                {
                    stops.Add(new DimensionStop(i, refs[i], best.Option, best.Option.At.Dot(direction)));
                }
            }

            if (turned.Count > 0)
            {
                problems.Add("the references are not parallel: " + string.Join(", ", stops.Select(s => s.Name)) + " run one way, but "
                    + string.Join(", ", turned.Select(t => t.Ref.Id + ":" + t.Option.Face + " is turned by " + Math.Round(t.Degrees, 2).ToString(CultureInfo.InvariantCulture) + " degrees"))
                    + ". Make one dimension per direction");
                return null;
            }

            stops = stops.OrderBy(s => s.At).ToList();
            for (var i = 1; i < stops.Count; i++)
            {
                var (a, b) = (stops[i - 1], stops[i]);
                if (a.Name == b.Name || (a.Option.Exact && b.Option.Exact && b.At - a.At < Same))
                {
                    problems.Add(a.Name + " and " + b.Name + (a.Name == b.Name ? " are the same reference" : " lie on one line") + ": the segment between them would have no length. Leave one of them out");
                }
            }

            return problems.Count == 0 ? new DimensionPlan(direction, stops) : null;
        }

        private static P3 Forward(P3 direction, P3 right, P3 up)
        {
            var (x, y) = (direction.Dot(right), direction.Dot(up));
            return x < -1e-6 || (Math.Abs(x) <= 1e-6 && y < 0) ? direction * -1 : direction;
        }

        private static string NameOf(DimensionRef r) => r.Id + (r.Options.Count == 0 ? string.Empty : ":" + r.Options[0].Face);
    }
}
