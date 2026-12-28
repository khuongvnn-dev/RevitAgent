namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.ShopDrawing;

    /// <summary>The end of a beam that shows in the outer face of a wall.</summary>
    internal sealed class FaceEnd
    {
        public FaceEnd(bool atStart, double by, double overlap, P3 at, Box beyond) => (AtStart, By, Overlap, At, Beyond) = (atStart, by, overlap, at, beyond);

        /// <summary>The start of the location line, else its end.</summary>
        public bool AtStart { get; }

        /// <summary>How far it comes out of the face; 0 when it ends in it.</summary>
        public double By { get; }

        /// <summary>The height that the beam and the wall share; 0 when one stands on the other.</summary>
        public double Overlap { get; }

        /// <summary>Where the middle of the beam meets the face.</summary>
        public P3 At { get; }

        /// <summary>The part before the face, without the first bit that touches the wall itself. Only for one that comes out far.</summary>
        public Box Beyond { get; }

        /// <summary>So far out that it may be meant: a purlin under the verge, a beam under a balcony.</summary>
        public bool IsFar => By > OuterFaces.Projection;

        /// <summary>It ends in the face itself, not past it: on a wall that is bare structure that is right.</summary>
        public bool IsFlush => By <= OuterFaces.Bit;
    }

    /// <summary>
    /// Structure in the outer face of an outer wall. Judged are only the ends of beams: about level, coming from inside the building and running
    /// towards the wall, whose measured body ends in the outer face (1 mm) or beyond it. A rafter slopes, a column stands, the edge beam of a frame
    /// runs along the wall: none of them has such an end. An end more than 100 mm outside is only told when it carries nothing. Feet.
    /// </summary>
    internal static class OuterFaces
    {
        /// <summary>Problem of model_check hosts_levels.</summary>
        public const string Problem = "structure_in_outer_face";

        public const string Sloping = "a sloping member: a rafter or a brace";
        public const string Curved = "not a straight member";
        public const string Carries = "carries something outside: a roof, a floor or another member";
        public const string Hidden = "a wall or a slab stands before the face";
        public const string Bare = "a beam flush in a wall of bare concrete";

        /// <summary>Farther out than this it may be meant.</summary>
        public const double Projection = 100 / 304.8;

        private const double Flush = Penetrations.Touch;
        private const double Along = 0.26; // sine of 15 degrees
        private const double Level = 0.17; // sine of 10 degrees
        private const double Parallel = 0.02; // sine of about one degree
        internal const double Bit = 10 / 304.8;
        private const double Bearing = 50 / 304.8;
        private const double Cladding = 300 / 304.8;
        private const double Above = 300 / 304.8; // rafters or battens between a purlin and the roof

        private static readonly Regex ConcreteWords = Words(HangerNames.ConcreteWords + "|be ?tong|hormig[oó]n|concreto|calcestruzzo|бетон|混凝土|コンクリート|콘크리트");
        private static readonly Regex Blocks = Words(@"masonry|\bcmu\b|brick|block|\bgạch|mauer|betonstein|brique|parpaing|ladrillo|bloque");

        public static bool IsLevel(P3 from, P3 to) => Math.Abs((to - from).Unit().Z) <= Level;

        /// <summary>
        /// The outer face of the wall is concrete structure itself: one layer, or plaster on the inside only. A concrete beam that is joined to it is
        /// cast with it and ends in that face, and that is right. In brick, timber or a generic wall, or of steel, the end shows.
        /// </summary>
        /// <param name="layers">From the real outside to the inside. Structure is what carries and lies in the core; concrete is null when nothing tells the material.</param>
        /// <param name="beamIsConcrete">Null when nothing tells it; then only a wall of one layer counts.</param>
        public static bool IsBare(IEnumerable<(double Width, bool IsStructure, bool? IsConcrete)> layers, bool? beamIsConcrete)
        {
            var thick = layers.Where(l => l.Width > 0).ToList(); // a membrane has no thickness
            return thick.Count > 0 && thick[0].IsStructure && thick[0].IsConcrete == true
                && !thick.SkipWhile(l => l.IsStructure).Any(l => l.IsStructure) // an outer leaf before the insulation is a facade
                && (beamIsConcrete ?? thick.Count == 1);
        }

        /// <summary>Whether a material is concrete: by its class, its structural asset, else its name; null when none of them tells. Blocks of concrete are masonry.</summary>
        /// <param name="materialClass">Free text, in the language of the one who made the material; often empty.</param>
        /// <param name="assetClass">StructuralAssetClass of Revit; the same in every language.</param>
        public static bool? IsConcrete(string? materialClass, string? assetClass, string? name)
        {
            var (kind, called) = ((materialClass ?? string.Empty).Trim().Normalize(NormalizationForm.FormC), (name ?? string.Empty).Normalize(NormalizationForm.FormC));
            bool Is(params string[] words) => words.Contains(kind, StringComparer.OrdinalIgnoreCase);
            if (Blocks.IsMatch(kind) || Blocks.IsMatch(called) || Is("Stone"))
            {
                return false;
            }

            if (ConcreteWords.IsMatch(kind) || assetClass == "Concrete")
            {
                return true;
            }

            var isOther = !(assetClass is null or "Undefined" or "Basic" or "Generic") || Is("Metal", "Steel", "Wood", "Glass", "Plastic", "Gypsum", "Insulation");
            return isOther ? false : ConcreteWords.IsMatch(called) ? true : Is(string.Empty, "Generic", "Unassigned", "Miscellaneous") ? null : false;
        }

        /// <summary>The end that shows in the face of the wall on the side <paramref name="outside"/>; null when none does.</summary>
        /// <param name="body">The corners of the solids of the beam as Revit cut and joined them.</param>
        /// <param name="from">Start of its location line.</param>
        /// <param name="wall">The wall in plan, from <paramref name="low"/> to <paramref name="high"/>.</param>
        /// <param name="outside">Square to the wall, length 1.</param>
        public static FaceEnd? Of(IReadOnlyList<P3> body, P3 from, P3 to, RoomEdge wall, double low, double high, P3 outside)
        {
            var axis = new P3(to.X - from.X, to.Y - from.Y, 0).Unit();
            var towards = axis.Dot(outside);
            if (body.Count == 0 || Math.Abs(towards) < Along)
            {
                return null; // it runs along the wall
            }

            var face = wall.From.Dot(outside) + (wall.Width / 2);
            var (inner, outer) = (body.Min(p => p.Dot(outside)) - face, body.Max(p => p.Dot(outside)) - face);
            if (outer < -Flush || inner > -wall.Width - Bit)
            {
                return null; // it ends inside, or does not come from inside the building
            }

            var way = axis * Math.Sign(towards);
            var across = new P3(-way.Y, way.X, 0);
            var (back, tip) = (body.Min(p => p.Dot(way)), body.Max(p => p.Dot(way)));
            var end = body.Where(p => p.Dot(way) > (back + tip) / 2).ToList(); // of a beam with a fall only the height at this end counts
            var (bottom, top) = (end.Min(p => p.Z), end.Max(p => p.Z));
            var (left, right) = (end.Min(p => p.Dot(across)), end.Max(p => p.Dot(across)));
            var overlap = Math.Min(top, high) - Math.Max(bottom, low);
            if (overlap < -Bit)
            {
                return null; // above or below the wall
            }

            var middle = (across * ((left + right) / 2)) + new P3(0, 0, (bottom + top) / 2);
            var at = middle + (way * ((face - middle.Dot(outside)) / way.Dot(outside)));
            var line = wall.To - wall.From;
            var (place, spare) = ((at - wall.From).Dot(line.Unit()), outer > Projection ? 0 : wall.Width + Flush); // at a corner the line ends in the other wall
            if (place < -spare || place > line.Length + spare)
            {
                return null; // beside the wall
            }

            var start = way * Math.Min(Bearing / way.Dot(outside), (outer + Flush) / way.Dot(outside));
            var far = way * Math.Max(outer / way.Dot(outside), start.Length);
            var half = across * ((right - left) / 2);
            var beyond = Box.Around(new[] { start, far }.SelectMany(d => new[] { at + d + half, at + d - half }).SelectMany(p => new[] { new P3(p.X, p.Y, bottom), new P3(p.X, p.Y, top) }))!.Value;
            return new FaceEnd(towards < 0, outer <= Flush ? 0 : outer, Math.Max(0, overlap), at, beyond);
        }

        private static Regex Words(string pattern) => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Whether a wall stands in the line of another one, above or below it: a gable, a low wall under the roof. The storey plan is cut 1200 mm above
        /// a level and may miss it, but the wall in its line has the same outer side.
        /// </summary>
        /// <returns>1 when both run in the same direction, -1 when they run in opposite ones, 0 when it is another line.</returns>
        public static int InLine(RoomEdge wall, RoomEdge other)
        {
            var (a, b) = ((wall.To - wall.From).Unit(), (other.To - other.From).Unit());
            bool Beside(P3 p) => Math.Abs((p - other.From).Cross(b).Z) > (other.Width / 2) + Flush;
            if (Math.Abs(a.Cross(b).Z) > Parallel || Beside(wall.From) || Beside(wall.To))
            {
                return 0;
            }

            var (from, to) = ((wall.From - other.From).Dot(b), (wall.To - other.From).Dot(b));
            var shared = Math.Min(Math.Max(from, to), other.From.DistanceTo(other.To)) - Math.Max(Math.Min(from, to), 0);
            return shared < wall.From.DistanceTo(wall.To) / 2 ? 0 : Math.Sign(a.Dot(b));
        }

        /// <summary>Another wall stands close before the face, so that nobody sees the end.</summary>
        /// <param name="others">Without the wall itself.</param>
        public static bool IsHidden(FaceEnd end, P3 outside, IEnumerable<(RoomEdge Edge, double Low, double High)> others)
        {
            var before = others.Where(o => o.Low < end.At.Z && o.High > end.At.Z).ToList();
            for (var by = end.By + Bit; by <= end.By + Cladding; by += Bit)
            {
                var p = new P3(end.At.X, end.At.Y, 0) + (outside * by);
                if (before.Any(o => o.Edge.Contains(p)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The middle of the end meets the body of a slab outside: a balcony at the height of the beam, the eaves.</summary>
        /// <param name="slabs">The faces of each floor, roof or ceiling near it.</param>
        public static bool IsCovered(FaceEnd end, P3 outside, IEnumerable<IReadOnlyList<HostFace>> slabs)
        {
            var before = end.At + (outside * (end.By + Bit));
            return slabs.Any(s => s.SelectMany(f => f.Hits(before, new P3(0, 0, 1))).Where(h => h.At > 0).OrderBy(h => h.At).Take(1).Any(h => h.Cosine > 0 && h.Hole == null));
        }

        /// <summary>Something rests on the part before the face, or it ends at something: a member, column or wall beside it, or a slab close above it.</summary>
        /// <param name="members">Boxes of other beams, columns, walls and stairs.</param>
        /// <param name="slabs">Faces of floors, roofs and ceilings near it.</param>
        public static bool CarriesSomething(FaceEnd end, IEnumerable<Box> members, IEnumerable<HostFace> slabs)
        {
            var near = end.Beyond.Grown(2 * Bit);
            var foot = new P3(end.Beyond.Middle.X, end.Beyond.Middle.Y, end.Beyond.Min.Z);
            var reach = end.Beyond.Max.Z - end.Beyond.Min.Z + Above;
            return members.Any(near.Overlaps) || slabs.SelectMany(f => f.Hits(foot, new P3(0, 0, 1))).Any(h => h.Hole == null && h.At >= -Bit && h.At <= reach);
        }
    }
}
