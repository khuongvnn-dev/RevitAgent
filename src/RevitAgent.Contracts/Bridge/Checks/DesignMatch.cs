namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>How a thing lies in the model, which decides how its place is compared.</summary>
    internal enum DesignForm
    {
        Point,
        Line,

        /// <summary>An outline, or a body without a point: From and To are its lowest and highest corner.</summary>
        Area,
    }

    /// <summary>One thing that a design item asks for; a route has one for each of its segments. Lengths and points are feet.</summary>
    internal sealed class DesignPart
    {
        /// <param name="key">The text of the item: it decides between equals, so that the order of the items does not matter.</param>
        public DesignPart(int item, int segment, string key, DesignForm form, P3 from, P3 to)
        {
            (Item, Segment, Key, Form, From, To) = (item, segment, key, form, from, to);
        }

        public int Item { get; }

        public int Segment { get; }

        public string Key { get; }

        public DesignForm Form { get; }

        public P3 From { get; }

        public P3 To { get; }

        /// <summary>The categories that are right; empty when the family is not in the model, so that nothing tells.</summary>
        public HashSet<string> Categories { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The type as the item names it.</summary>
        public string? Type { get; set; }

        public string? Level { get; set; }

        /// <summary>The height it stands at (of a floor its top, of a ceiling its underside); null when the item does not say, then the level decides.</summary>
        public double? Low { get; set; }

        /// <summary>The top of a wall or stair, when the item says it.</summary>
        public double? High { get; set; }

        /// <summary>A line that counts in plan only: a wall, a stair, a grid.</summary>
        public bool InPlan { get; set; }

        /// <summary>Several elements on the line may answer together: a wall split by another one, a run cut by its fittings.</summary>
        public bool InPieces { get; set; }

        /// <summary>All corners of a railing, which is one element for all its segments.</summary>
        public IReadOnlyList<P3>? Path { get; set; }

        /// <summary>The item itself asks for a plain solid.</summary>
        public bool Solid { get; set; }

        /// <summary>The number of a room, the name of a level or grid.</summary>
        public string? Name { get; set; }

        /// <summary>The name decides before the place: Revit allows it only once.</summary>
        public bool ByName { get; set; }

        /// <summary>How far another one may stand higher or lower and still be this one.</summary>
        public double HeightReach { get; set; } = DesignMatcher.Storey;
    }

    /// <summary>An element of the model that may answer for an item.</summary>
    internal sealed class DesignThing
    {
        public DesignThing(long id, string category, DesignForm form, P3 from, P3 to)
        {
            (Id, Category, Form, From, To) = (id, category, form, from, to);
            (Low, High) = (Math.Min(from.Z, to.Z), Math.Max(from.Z, to.Z));
            Box = Box.Around(new[] { from, to })!.Value;
        }

        public long Id { get; }

        public string Category { get; }

        public DesignForm Form { get; }

        public P3 From { get; }

        public P3 To { get; }

        /// <summary>The height that is compared with that of the item.</summary>
        public double Low { get; set; }

        public double High { get; set; }

        public Box Box { get; set; }

        /// <summary>As <see cref="DesignPart.Path"/>.</summary>
        public IReadOnlyList<P3>? Path { get; set; }

        /// <summary>The lower end of a slanted column: it lies in the model as a line, but an item gives the one point it stands on.</summary>
        public P3? Foot { get; set; }

        public string? Family { get; set; }

        public string? Type { get; set; }

        public long TypeId { get; set; }

        public string? Name { get; set; }

        /// <summary>A body without a family or system type.</summary>
        public bool Solid { get; set; }

        /// <summary>The name of its level; asked only when it matters.</summary>
        public Func<string?> Level { get; set; } = () => null;

        /// <summary>The outline of a room; asked only when a point may be in it.</summary>
        public Func<IReadOnlyList<double[]>?> Outline { get; set; } = () => null;

        /// <summary>False for what the scope of the call leaves out: it can answer for an item, but it is no extra.</summary>
        public bool InScope { get; set; } = true;
    }

    /// <summary>Which elements answer for which part of the design.</summary>
    internal sealed class DesignMatch
    {
        private readonly Dictionary<DesignPart, List<DesignThing>> _claims = new Dictionary<DesignPart, List<DesignThing>>();
        private readonly Dictionary<long, DesignPart> _owners = new Dictionary<long, DesignPart>();
        private readonly HashSet<DesignPart> _wrong = new HashSet<DesignPart>();

        /// <summary>The time was over: nothing of this counts.</summary>
        public bool Stopped { get; set; }

        /// <summary>Elements that no part claims, though they are of a kind and in a place that the design covers.</summary>
        public List<DesignThing> Extras { get; } = new List<DesignThing>();

        /// <summary>What a part without an element has at its place, or an extra element beside it: the best that was not to be had.</summary>
        internal Dictionary<DesignPart, DesignThing> Near { get; } = new Dictionary<DesignPart, DesignThing>();

        internal Dictionary<long, DesignPart> Beside { get; } = new Dictionary<long, DesignPart>();

        /// <summary>In the order of the line; empty when nothing answers.</summary>
        public IReadOnlyList<DesignThing> Of(DesignPart part) => _claims.TryGetValue(part, out var things) ? things : (IReadOnlyList<DesignThing>)new DesignThing[0];

        /// <summary>What stands there is of another kind.</summary>
        public bool IsWrongKind(DesignPart part) => _wrong.Contains(part);

        public bool IsClaimed(long id) => _owners.ContainsKey(id);

        public DesignPart? Owner(DesignThing thing) => _owners.TryGetValue(thing.Id, out var part) ? part : null;

        /// <summary>For a missing part: the element at its place that answers for another item.</summary>
        public (DesignThing Thing, DesignPart For)? TakenBy(DesignPart part) =>
            Near.TryGetValue(part, out var thing) && Owner(thing) is { } owner && owner != part ? (thing, owner) : ((DesignThing, DesignPart)?)null;

        /// <summary>For an extra element: the part at whose place it stands and that another element answers for.</summary>
        public DesignPart? PlaceOf(DesignThing extra) => Beside.TryGetValue(extra.Id, out var part) ? part : null;

        internal void Claim(DesignPart part, DesignThing thing, bool wrongKind)
        {
            if (!_claims.TryGetValue(part, out var things))
            {
                _claims[part] = things = new List<DesignThing>();
            }

            things.Add(thing);
            _owners[thing.Id] = part;
            if (wrongKind)
            {
                _wrong.Add(part);
            }
        }

        internal void Sort()
        {
            foreach (var claim in _claims.Where(c => c.Value.Count > 1))
            {
                var way = (claim.Key.To - claim.Key.From).Unit();
                claim.Value.Sort((a, b) => ((a.From + a.To).Dot(way)).CompareTo((b.From + b.To).Dot(way)));
            }
        }
    }

    /// <summary>
    /// Finds for each part of a design the element that should be it. Elements are compared by kind and place, never by id: the nearest one
    /// of the right category, then, for what is left, one of a related category at the same place. One element answers for one part, and the
    /// best pair is taken first, whatever the order of the items is.
    /// </summary>
    internal static class DesignMatcher
    {
        internal const double Millimeter = 1 / 304.8;

        /// <summary>Farther away it is another one: half its size, but at least this and at most <see cref="Farthest"/>.</summary>
        internal const double Reach = 500 * Millimeter;
        internal const double Farthest = 1500 * Millimeter;
        internal const double Storey = 1200 * Millimeter; // less than from one storey to the next
        internal const double SameLine = 10 * Millimeter; // pieces of one wall or run lie on one line

        private const double Instead = 300 * Millimeter; // nearer than this something of another kind stands instead of the asked one, farther away it is only a neighbour
        private const double OtherType = 100 * Millimeter; // of two elements that are equally near the one of the asked type is meant
        private const double Turned = 0.17; // the sine of 10 degrees
        private const double Anywhere = 1e6;

        /// <param name="stop">Asked now and then; true ends the search.</param>
        public static DesignMatch Run(IReadOnlyList<DesignPart> parts, IReadOnlyList<DesignThing> things, Func<bool>? stop = null)
        {
            var match = new DesignMatch();
            Named(match, parts, things);
            var (right, related) = (new List<Pair>(), new List<Pair>());
            var relatedOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var visited = 0;
            match.Stopped = !BoxPairs.Between(parts.Select(BoxOf).ToList(), things.Select(BoxOf).ToList(), Farthest, (i, j) =>
            {
                var (part, thing) = (parts[i], things[j]);
                var isRight = IsRight(part, thing);
                if ((isRight || IsRelated(part, thing, relatedOf)) && Place(part, thing) is { } place && (isRight || place <= Instead) && Heights(part, thing) is { } height)
                {
                    var isType = part.Type == null || DesignNames.Answers(part.Type, thing.Family, thing.Type, thing.TypeId);
                    var pair = new Pair(part, thing, place + height + (isType ? 0 : OtherType), isType, StandsThere(part, thing));
                    if (isRight || pair.StandsThere)
                    {
                        (isRight ? right : related).Add(pair);
                    }
                }

                return ++visited % 256 != 0 || stop?.Invoke() != true;
            });
            if (match.Stopped)
            {
                return match;
            }

            var sorted = Sorted(right);
            foreach (var anyType in new[] { false, true }) // a further piece of another type only where none of the right type is
            {
                foreach (var pair in sorted.Where(p => match.Owner(p.Thing) == null && (match.Of(p.Part).Count == 0 ? p.StandsThere
                    : p.Part.InPieces && (anyType || p.IsType || IsSameType(match.Of(p.Part)[0], p.Thing)) && Continues(p.Part, match.Of(p.Part), p.Thing))))
                {
                    match.Claim(pair.Part, pair.Thing, wrongKind: false);
                }
            }

            foreach (var pair in Sorted(related).Where(p => match.Of(p.Part).Count == 0 && match.Owner(p.Thing) == null))
            {
                match.Claim(pair.Part, pair.Thing, wrongKind: true);
            }

            Elsewhere(match, parts, things);
            foreach (var pair in sorted.Where(p => p.StandsThere))
            {
                if (match.Of(pair.Part).Count == 0 && !match.Near.ContainsKey(pair.Part))
                {
                    match.Near[pair.Part] = pair.Thing;
                }

                if (match.Owner(pair.Thing) == null && !match.Beside.ContainsKey(pair.Thing.Id))
                {
                    match.Beside[pair.Thing.Id] = pair.Part;
                }
            }

            match.Sort();
            match.Extras.AddRange(Extras(parts, things.Where(t => t.InScope && match.Owner(t) == null)));
            return match;
        }

        /// <summary>
        /// The elements of the categories that the design has, on the levels that it covers with this category; of runs those in the box around
        /// the designed ones, because the level of a run is only where it was drawn.
        /// </summary>
        private static IEnumerable<DesignThing> Extras(IReadOnlyList<DesignPart> parts, IEnumerable<DesignThing> free)
        {
            var covered = parts.SelectMany(p => p.Categories.Select(c => (Category: c, Part: p))).GroupBy(p => p.Category, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
            {
                var own = g.Select(p => p.Part).ToList();
                return (
                    Levels: new HashSet<string>(own.Where(p => p.Level != null).Select(p => p.Level!), StringComparer.OrdinalIgnoreCase),
                    Box: Box.Around(own.SelectMany(p => BoxOf(p).Corners()))!.Value.Grown(Reach),
                    Runs: own.All(p => p.Form == DesignForm.Line && !p.InPlan && p.InPieces));
            }, StringComparer.Ordinal);
            foreach (var thing in free)
            {
                if (covered.TryGetValue(thing.Category, out var area))
                {
                    var level = area.Runs || area.Levels.Count == 0 ? null : thing.Level();
                    if (level != null ? area.Levels.Contains(level) : area.Box.Contains((thing.From + thing.To) * 0.5))
                    {
                        yield return thing;
                    }
                }
            }
        }

        private static void Named(DesignMatch match, IReadOnlyList<DesignPart> parts, IReadOnlyList<DesignThing> things)
        {
            foreach (var part in parts.Where(p => p.ByName && p.Name != null).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (things.FirstOrDefault(t => match.Owner(t) == null && part.Categories.Contains(t.Category) && DesignNames.Same(t.Name, part.Name)) is { } thing)
                {
                    match.Claim(part, thing, wrongKind: false);
                }
            }
        }

        /// <summary>A room with the asked number on the same level that is not where it was asked.</summary>
        private static void Elsewhere(DesignMatch match, IReadOnlyList<DesignPart> parts, IReadOnlyList<DesignThing> things)
        {
            foreach (var part in parts.Where(p => !p.ByName && p.Name != null && match.Of(p).Count == 0).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var same = things.Where(t => match.Owner(t) == null && part.Categories.Contains(t.Category) && DesignNames.Same(t.Name, part.Name) && (part.Level == null || DesignNames.Same(t.Level(), part.Level))).ToList();
                if (same.Count == 1)
                {
                    match.Claim(part, same[0], wrongKind: false);
                }
            }
        }

        private static bool IsRight(DesignPart part, DesignThing thing) =>
            (part.Categories.Count == 0 || part.Categories.Contains(thing.Category)) && (part.Solid || !thing.Solid);

        private static bool IsRelated(DesignPart part, DesignThing thing, Dictionary<string, HashSet<string>> known)
        {
            if (part.Categories.Count == 0 || part.Categories.Contains(thing.Category))
            {
                return true; // a plain solid instead of a family or system type
            }

            var key = string.Join("|", part.Categories.OrderBy(c => c, StringComparer.Ordinal));
            if (!known.TryGetValue(key, out var related))
            {
                known[key] = related = new HashSet<string>(DesignKinds.Related(part.Categories), StringComparer.Ordinal);
            }

            return related.Contains(thing.Category);
        }

        private static List<Pair> Sorted(IEnumerable<Pair> pairs) =>
            pairs.OrderBy(p => Math.Round(p.Cost, 6)).ThenBy(p => p.Part.Key, StringComparer.Ordinal).ThenBy(p => p.Part.Segment).ThenBy(p => p.Thing.Id).ThenBy(p => p.Part.Item).ToList();

        // ---- how far apart ----

        /// <summary>How far the element is from where the part was asked, in feet; null when it is another one.</summary>
        private static double? Place(DesignPart part, DesignThing thing) =>
            part.Path != null && thing.Path != null ? DesignPath.Apart(part.Path, thing.Path)
            : part.Form == DesignForm.Point && thing.Foot is { } foot ? Within(Flat(part.From).DistanceTo(Flat(foot)), 0)
            : part.Form != thing.Form ? ByBox(part, thing)
            : part.Form == DesignForm.Point ? Points(part, thing)
            : part.Form == DesignForm.Line ? Along(part, thing)
            : Areas(part, thing);

        private static double? Points(DesignPart part, DesignThing thing) => Within(Flat(part.From).DistanceTo(Flat(thing.From)), Size(thing.Box) / 2);

        private static double? Within(double apart, double half) => apart <= Math.Max(Reach, Math.Min(Farthest, half)) ? apart : null;

        private static double? Along(DesignPart part, DesignThing thing)
        {
            if (Lie(part, thing) is not { } lie)
            {
                return null;
            }

            var ends = Math.Max(Math.Abs(lie.From), Math.Abs(lie.To - lie.Length));
            return lie.Beside.Length <= Reach && (lie.Shared >= Math.Min(lie.Length, lie.To - lie.From) / 2 || ends <= Reach)
                ? lie.Beside.Length + (0.05 * (Math.Max(0, -lie.From) + Math.Max(0, lie.To - lie.Length))) + (0.002 * (lie.Length - lie.Shared))
                : null;
        }

        /// <summary>
        /// Where a line lies along that of a part: its ends as distances from the start of the part, what both share, and how far it is beside
        /// it in the middle of that. Null when it runs in another direction.
        /// </summary>
        private static (double From, double To, double Length, double Shared, P3 Beside)? Lie(DesignPart part, DesignThing thing)
        {
            P3 Of(P3 p) => part.InPlan ? Flat(p) : p;
            var (a, b, c, d) = (Of(part.From), Of(part.To), Of(thing.From), Of(thing.To));
            var (length, own) = ((b - a).Length, (d - c).Length);
            var (way, other) = ((b - a).Unit(), (d - c).Unit());
            if (length < Millimeter || own < Millimeter || way.Cross(other).Length > Turned)
            {
                return null;
            }

            var (first, last) = ((c - a).Dot(way), (d - a).Dot(way));
            var (from, to) = (Math.Min(first, last), Math.Max(first, last));
            var middle = Math.Max(from, Math.Min(to, (Math.Max(0, from) + Math.Min(length, to)) / 2));
            var at = c + ((d - c) * ((middle - first) / (last - first)));
            return (from, to, length, Math.Max(0, Math.Min(length, to) - Math.Max(0, from)), at - a - (way * middle));
        }

        private static double? Areas(DesignPart part, DesignThing thing)
        {
            var (a, b, c, d) = (part.From, part.To, thing.From, thing.To);
            double Shared(double low, double high, double otherLow, double otherHigh) => Math.Max(0, Math.Min(high, otherHigh) - Math.Max(low, otherLow));
            var shared = Shared(a.X, b.X, c.X, d.X) * Shared(a.Y, b.Y, c.Y, d.Y);
            var larger = Math.Max((b.X - a.X) * (b.Y - a.Y), (d.X - c.X) * (d.Y - c.Y));
            bool Alike(double x, double y) => Math.Abs(x - y) <= 0.2 * Math.Max(x, y);
            var moved = Alike(b.X - a.X, d.X - c.X) && Alike(b.Y - a.Y, d.Y - c.Y) && Flat(a + b).DistanceTo(Flat(c + d)) / 2 <= Reach;
            return shared > 0.4 * larger || moved ? Math.Max(Flat(a).DistanceTo(Flat(c)), Flat(b).DistanceTo(Flat(d))) : null;
        }

        /// <summary>For what lies in the model in another way than it was asked, such as a solid instead of a door: its box tells the place.</summary>
        private static double? ByBox(DesignPart part, DesignThing thing)
        {
            var box = thing.Box;
            var middle = Flat(box.Middle);
            switch (part.Form)
            {
                case DesignForm.Point when thing.Outline() is { } outline:
                    return PlanGeometry.Contains(outline, new[] { part.From.X, part.From.Y }) ? 0 : null;
                case DesignForm.Point:
                    return Within(Flat(part.From).DistanceTo(middle), 0);
                case DesignForm.Line:
                    var (a, b) = (Flat(part.From), Flat(part.To));
                    var way = (b - a).Unit();
                    var along = (Math.Abs(way.X) * (box.Max.X - box.Min.X)) + (Math.Abs(way.Y) * (box.Max.Y - box.Min.Y));
                    var length = (b - a).Length;
                    return along >= length / 2 && along <= (length * 1.5) + Reach ? Within(((a + b) * 0.5).DistanceTo(middle), 0) : null;
                default:
                    return Areas(part, new DesignThing(thing.Id, thing.Category, DesignForm.Area, box.Min, box.Max));
            }
        }

        /// <summary>How much higher or lower it stands; null when it belongs to another storey.</summary>
        private static double? Heights(DesignPart part, DesignThing thing)
        {
            if (part.Form == DesignForm.Line && !part.InPlan && thing.Form == DesignForm.Line)
            {
                return 0; // is in the place already
            }

            if (part.Low is not { } low)
            {
                return part.Level == null || !(thing.Level() is { } own) || DesignNames.Same(own, part.Level) ? 0 : null;
            }

            var apart = Math.Abs(low - thing.Low);
            var high = part.High ?? thing.High;
            var share = Math.Min(high, thing.High) - Math.Max(low, thing.Low);
            return apart <= part.HeightReach || (part.InPlan && share > Math.Min(high - low, thing.High - thing.Low) / 2) ? apart : null;
        }

        /// <summary>
        /// Whether an element can answer for the part by itself. Of a wall whose item does not say how high it is only the base is known: one that
        /// starts a storey above is another one, and one that starts below must reach up past the base. Such a one can still be a further piece.
        /// </summary>
        private static bool StandsThere(DesignPart part, DesignThing thing) =>
            part.Low is not { } low || !part.InPlan || part.High != null || Math.Abs(low - thing.Low) <= part.HeightReach
            || (thing.Low < low && thing.High - low > Math.Min(part.HeightReach, (thing.High - thing.Low) / 2));

        /// <summary>Pieces of one wall stand beside each other: about as high at their base, or one beside the other for more than half of the lower one.</summary>
        private static bool IsAsHigh(DesignPart part, DesignThing a, DesignThing b) =>
            (part.Form == DesignForm.Line && !part.InPlan) || Math.Abs(a.Low - b.Low) <= Reach
            || Math.Min(a.High, b.High) - Math.Max(a.Low, b.Low) > Math.Min(a.High - a.Low, b.High - b.Low) / 2;

        private static bool IsSameType(DesignThing a, DesignThing b) => a.TypeId == b.TypeId && a.Type == b.Type && a.Family == b.Family;

        /// <summary>A further piece of the same wall or run: on the line of the first one, as high as it, and beside the others, not on them.</summary>
        private static bool Continues(DesignPart part, IReadOnlyList<DesignThing> own, DesignThing thing)
        {
            if (part.Path != null)
            {
                return thing.Path != null && own.All(o => o.Path != null) && DesignPath.Continues(part.Path, own.Select(o => o.Path!), thing.Path);
            }

            if (own.Count == 0 || own[0].Form != DesignForm.Line || thing.Form != DesignForm.Line || !IsAsHigh(part, own[0], thing) || Lie(part, thing) is not { } lie || Lie(part, own[0]) is not { } first)
            {
                return false;
            }

            // A tenth of the shorter one: a short piece that lies wholly beside a long one is on it, not next to it.
            return (lie.Beside - first.Beside).Length <= SameLine && own.All(o => Lie(part, o) is { } other
                && Math.Min(lie.To, other.To) - Math.Max(lie.From, other.From) <= Math.Max(50 * Millimeter, Math.Min(lie.To - lie.From, other.To - other.From) / 10));
        }

        private static P3 Flat(P3 p) => new P3(p.X, p.Y, 0);

        private static double Size(Box box) => Math.Max(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y);

        private static Box BoxOf(DesignPart part)
        {
            var box = Box.Around(new[] { part.From, part.To })!.Value;
            var (low, high) = part.Form == DesignForm.Line && !part.InPlan ? (box.Min.Z, box.Max.Z) : part.Low is { } z ? (z, Math.Max(z, part.High ?? z)) : (-Anywhere, Anywhere);
            return new Box(new P3(box.Min.X, box.Min.Y, low), new P3(box.Max.X, box.Max.Y, high));
        }

        private static Box BoxOf(DesignThing thing) => Box.Around(thing.Box.Corners().Concat(new[] { thing.From, thing.To, new P3(thing.From.X, thing.From.Y, thing.Low), new P3(thing.From.X, thing.From.Y, thing.High) }))!.Value;

        private sealed class Pair
        {
            public Pair(DesignPart part, DesignThing thing, double cost, bool isType, bool standsThere) => (Part, Thing, Cost, IsType, StandsThere) = (part, thing, cost, isType, standsThere);

            public DesignPart Part { get; }

            public DesignThing Thing { get; }

            public double Cost { get; }

            /// <summary>It has the type that the item names, or the item names none.</summary>
            public bool IsType { get; }

            public bool StandsThere { get; }
        }
    }
}
