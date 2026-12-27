namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// The real body of a hanger: one box per solid (a bar, each rod), measured from its place on the axis of the run in three directions, along
    /// the run seen from above, across it and up. It tells how far the hanger reaches into a wall, another run or another hanger. Feet.
    /// </summary>
    public sealed class HangerBody
    {
        /// <summary>Two bodies that share less than this only touch.</summary>
        public const double Contact = 2 / 304.8;

        private const double Inset = 0.5 / 304.8;
        private const double Step = 50 / 304.8;
        private const double Parallel = 1e-6;
        private const double RodRoom = 10 / 304.8; // between a rod and the run
        private const double Hidden = 25 / 304.8; // from the end of a bar to the inside of its rod, where the family does not show it

        private static readonly P3 Up = new P3(0, 0, 1);

        private readonly List<(P3 Min, P3 Max)> _parts;
        private readonly List<P3> _corners = new List<P3>(); // of a body that was measured: they show the rods of a family of one solid
        private readonly P3[] _axes;

        /// <param name="parts">Each with its smallest and largest distance along, across and up.</param>
        /// <param name="along">The direction of the run; its rise does not count.</param>
        public HangerBody(IEnumerable<(P3 Min, P3 Max)> parts, P3 along)
        {
            _parts = parts.ToList();
            var level = new P3(along.X, along.Y, 0).Unit();
            level = level.Length < 0.5 ? new P3(1, 0, 0) : level;
            _axes = new[] { level, level.Cross(Up), Up };
        }

        public IReadOnlyList<(P3 Min, P3 Max)> Parts => _parts;

        /// <summary>The body of a hanger that stands at <paramref name="at"/>; null when it has no points.</summary>
        /// <param name="solids">The corners of each of its solids, in the model.</param>
        public static HangerBody? Of(IEnumerable<IReadOnlyList<P3>> solids, P3 at, P3 along)
        {
            var body = new HangerBody(new (P3 Min, P3 Max)[0], along);
            foreach (var points in solids)
            {
                var corners = points.Select(p => body.Local(p - at)).ToList();
                if (Box.Around(corners) is { } box)
                {
                    body._parts.Add((box.Min, box.Max));
                    body._corners.AddRange(corners);
                }
            }

            return body._parts.Count == 0 ? null : body;
        }

        /// <summary>A bar under the run on two rods, as the stand-in is drawn.</summary>
        /// <param name="up">From the axis of the run up to the structure.</param>
        /// <param name="more">What else stands on the bar, measured from the middle of its upper face: along, across and up.</param>
        /// <param name="slope">How much higher the structure is over the two rods than over the axis: on the side of <see cref="Across"/> and on the other one.</param>
        public static HangerBody Bar(RunBody run, double deep, double thick, double rod, double up, IEnumerable<(P3 Min, P3 Max)>? more = null, (double Across, double Other) slope = default)
        {
            var (bottom, wide, side) = (-HangerShape.Below(run), HangerShape.BarFor(run) / 2, HangerShape.RodsFor(run));
            return new HangerBody(
                new[]
                {
                    (new P3(-deep / 2, -wide, bottom - thick), new P3(deep / 2, wide, bottom)),
                    (new P3(-rod, side - rod, bottom - thick), new P3(rod, side + rod, up + slope.Across)),
                    (new P3(-rod, -side - rod, bottom - thick), new P3(rod, rod - side, up + slope.Other)),
                }.Concat((more ?? new (P3 Min, P3 Max)[0]).Select(m => (m.Min + new P3(0, 0, bottom), m.Max + new P3(0, 0, bottom)))),
                run.Along);
        }

        /// <summary>The same hanger with its middle beside the axis of the run.</summary>
        public HangerBody Sideways(double by) => new HangerBody(_parts.Select(p => (p.Min + new P3(0, by, 0), p.Max + new P3(0, by, 0))), _axes[0]);

        /// <summary>The direction in which <see cref="Sideways"/> moves it.</summary>
        public P3 Across => _axes[1];

        /// <summary>
        /// How far the hanger may go sideways, as a hanger on two rods, until one of them is too near to the run; null when it has no room, or no rod
        /// on each side. A family of one solid does not show its rods: they stand near the ends of its bar.
        /// </summary>
        public (double From, double To)? Slack(RunBody run)
        {
            var (low, high) = (_parts.Min(p => p.Min.Y), _parts.Max(p => p.Max.Y));
            var rods = Rods(low, high);
            var (left, right) = rods.Count == 0 ? (low + Hidden, high - Hidden)
                : (rods.Where(r => r.Max.Y < 0).Select(r => r.Max.Y).DefaultIfEmpty(0).Max(), rods.Where(r => r.Min.Y > 0).Select(r => r.Min.Y).DefaultIfEmpty(0).Min());
            var half = (HangerShape.Level(run) / 2) + RodRoom;
            return left < 0 && right > 0 && half - right <= -half - left ? (half - right, -half - left) : ((double From, double To)?)null;
        }

        /// <summary>How far a rod of it goes into a run that it carries; null when all rods stand beside the run.</summary>
        public double? RodInto(P3 at, RunBody run)
        {
            var rods = Rods(_parts.Min(p => p.Min.Y), _parts.Max(p => p.Max.Y));
            return rods.Count == 0 ? null : new HangerBody(rods, _axes[0]).IntoRun(at, run);
        }

        /// <summary>
        /// Its rods: how far beside its place each stands, and how high over it each ends. In a family of one solid they are where its highest corners
        /// are.
        /// </summary>
        public List<(double Across, double Top)> RodEnds()
        {
            var rods = Rods(_parts.Min(p => p.Min.Y), _parts.Max(p => p.Max.Y)).Select(r => ((r.Min.Y + r.Max.Y) / 2, r.Max.Z)).ToList();
            var top = _parts.Max(p => p.Max.Z);
            var highest = _corners.Where(c => c.Z > top - Contact).Select(c => c.Y).ToList();
            if (rods.Count > 0 || highest.Count == 0)
            {
                return rods;
            }

            var middle = (highest.Min() + highest.Max()) / 2;
            return highest.Max() - highest.Min() < Step ? new List<(double Across, double Top)> { (middle, top) }
                : new List<(double Across, double Top)> { (highest.Where(y => y < middle).Average(), top), (highest.Where(y => y > middle).Average(), top) };
        }

        /// <summary>The narrow parts that go up to the top. Under a slope across the run one rod ends lower than the other one.</summary>
        private List<(P3 Min, P3 Max)> Rods(double low, double high)
        {
            var top = _parts.Max(p => p.Max.Z);
            var narrow = _parts.Where(p => p.Max.Y - p.Min.Y < (high - low) / 4).ToList();
            var rods = narrow.Where(p => p.Max.Z > top - Contact).ToList();
            bool Slender((P3 Min, P3 Max) p) => p.Max.Z - p.Min.Z > 3 * (p.Max.Y - p.Min.Y);
            if (rods.Count > 0 && rods.All(r => r.Min.Y > 0))
            {
                rods.AddRange(narrow.Where(p => p.Max.Y < 0 && Slender(p)).OrderBy(p => p.Min.Y).Take(1));
            }
            else if (rods.Count > 0 && rods.All(r => r.Max.Y < 0))
            {
                rods.AddRange(narrow.Where(p => p.Min.Y > 0 && Slender(p)).OrderByDescending(p => p.Max.Y).Take(1));
            }

            return rods;
        }

        /// <summary>The same hanger with rods that go up by <paramref name="by"/> more.</summary>
        public HangerBody Longer(double by)
        {
            var top = _parts.Max(p => p.Max.Z);
            return new HangerBody(_parts.Select(p => p.Max.Z > top - Contact ? (p.Min, new P3(p.Max.X, p.Max.Y, Math.Max(p.Min.Z, p.Max.Z + by))) : p), _axes[0]);
        }

        /// <summary>The box around it when it stands at <paramref name="at"/>.</summary>
        public Box BoxAt(P3 at) => Box.Around(_parts.SelectMany(p => new Box(p.Min, p.Max).Corners()).Select(c => at + World(c)))!.Value;

        /// <summary>
        /// The run passes through the space between the outermost parts, so it may lie on any tier or saddle of the hanger. That is less than
        /// "it holds the run", and enough not to take the hanger away.
        /// </summary>
        public bool Spans(P3 at, RunBody run)
        {
            var whole = Box.Around(_parts.SelectMany(p => new[] { p.Min, p.Max }))!.Value;
            return new HangerBody(new[] { (whole.Min, whole.Max) }, _axes[0]).IntoRun(at, run) != null;
        }

        /// <summary>How far it reaches into another run; null when it is clear of it or only touches it.</summary>
        public double? IntoRun(P3 at, RunBody run) => Deepest(p =>
        {
            var (middle, half) = Middle(p, at);
            var center = (run.From + run.To) * 0.5;
            var ways = new List<P3>(_axes) { run.Along, run.Across, run.Up };
            ways.AddRange(_axes.SelectMany(a => new[] { a.Cross(run.Along), a.Cross(run.Across), a.Cross(run.Up) }));
            if (run.Round)
            {
                // The way from the axis to an edge of the hanger: a corner beside a round pipe is clear of it.
                ways.AddRange(new Box(p.Min, p.Max).Corners().Select(c => at + World(c) - run.From).Select(d => d - (run.Along * d.Dot(run.Along))));
            }

            double Reach(P3 way)
            {
                var along = way.Dot(run.Along);
                return (run.Length / 2 * Math.Abs(along)) + (run.Round
                    ? run.Width / 2 * Math.Sqrt(Math.Max(0, 1 - (along * along)))
                    : (run.Width / 2 * Math.Abs(way.Dot(run.Across))) + (run.Height / 2 * Math.Abs(way.Dot(run.Up))));
            }

            return Shared(ways, w => ReachOf(half, w) + Reach(w) - Math.Abs((middle - center).Dot(w)));
        });

        /// <summary>How far it reaches into another hanger.</summary>
        public double? Into(P3 at, HangerBody other, P3 otherAt) => Deepest(p =>
        {
            var (middle, half) = Middle(p, at);
            double? deepest = null;
            foreach (var q in other._parts)
            {
                var (center, size) = other.Middle(q, otherAt);
                var ways = _axes.Concat(other._axes); // both stand upright, so no edges cross in other directions
                deepest = Larger(deepest, Shared(ways, w => ReachOf(half, w) + other.ReachOf(size, w) - Math.Abs((middle - center).Dot(w))));
            }

            return deepest;
        });

        /// <summary>
        /// How far it reaches into a wall, floor or beam: how far it would have to go in the best direction to come out. Null when it is clear.
        /// </summary>
        /// <param name="structure">
        /// Height over <paramref name="at"/> of the underside it hangs from. What a part enters only from below, at that height or less than
        /// <see cref="Overhead.Step"/> lower, is structure too: the next slab, or the same slab in another link.
        /// </param>
        public double? IntoHost(P3 at, IReadOnlyList<HostFace> faces, double? structure = null) => Deepest(p =>
        {
            if (structure is { } height)
            {
                var starts = Rays(p, 2).SelectMany(r => Inside(at + World(r.From), Up, faces).Where(i => Math.Min(r.End, i.OutOf) > Math.Max(r.Start, i.Into)).Select(i => i.Into)).ToList();
                if (starts.Count > 0 && starts.All(s => s >= height - Overhead.Step - 1e-6))
                {
                    return null;
                }
            }

            double? least = null;
            for (var way = 0; way < 3; way++)
            {
                double? most = null;
                foreach (var (from, start, end) in Rays(p, way))
                {
                    foreach (var (into, outOf) in Inside(at + World(from), _axes[way], faces))
                    {
                        if (Math.Min(end, outOf) - Math.Max(start, into) > 0)
                        {
                            most = Larger(most, Math.Min(end - into, outOf - start));
                        }
                    }
                }

                least = most == null || most >= least ? least : most;
            }

            return least > Contact ? least : null; // less than that in any direction: they only touch
        });

        /// <summary>Where the line is inside the material, as distances along it.</summary>
        private static IEnumerable<(double Into, double OutOf)> Inside(P3 from, P3 along, IReadOnlyList<HostFace> faces)
        {
            double? into = null;
            foreach (var hit in faces.SelectMany(f => f.Hits(from, along)).Where(h => h.Hole == null).OrderBy(h => h.At))
            {
                if (hit.Cosine < 0)
                {
                    into = hit.At;
                }
                else if (into is { } start)
                {
                    into = null;
                    yield return (start, hit.At);
                }
            }
        }

        /// <summary>Lines through a part in one of the three directions, close enough together to meet whatever is thicker than a step.</summary>
        private static IEnumerable<(P3 From, double Start, double End)> Rays((P3 Min, P3 Max) part, int way)
        {
            double Low(int axis) => axis == 0 ? part.Min.X : axis == 1 ? part.Min.Y : part.Min.Z;
            double High(int axis) => axis == 0 ? part.Max.X : axis == 1 ? part.Max.Y : part.Max.Z;
            var (a, b) = ((way + 1) % 3, (way + 2) % 3);
            foreach (var u in Marks(Low(a), High(a)))
            {
                foreach (var v in Marks(Low(b), High(b)))
                {
                    var at = new double[3];
                    (at[a], at[b]) = (u, v);
                    yield return (new P3(at[0], at[1], at[2]), Low(way), High(way));
                }
            }
        }

        private static IEnumerable<double> Marks(double low, double high)
        {
            if (high - low <= 4 * Inset)
            {
                return new[] { (low + high) / 2 };
            }

            var parts = Math.Max(2, (int)Math.Ceiling((high - low) / Step));
            return Enumerable.Range(0, parts + 1).Select(i => low + Inset + ((high - low - (2 * Inset)) * i / parts));
        }

        /// <summary>The least that two bodies share over all directions; null when they are apart in one of them.</summary>
        private static double? Shared(IEnumerable<P3> ways, Func<P3, double> overlap)
        {
            var least = double.MaxValue;
            foreach (var way in ways.Where(w => w.Length > Parallel).Select(w => w.Unit()))
            {
                least = Math.Min(least, overlap(way));
                if (least <= Contact)
                {
                    return null;
                }
            }

            return least;
        }

        private static double? Larger(double? a, double? b) => a == null || b > a ? b : a;

        private double? Deepest(Func<(P3 Min, P3 Max), double?> into) => _parts.Select(into).Aggregate((double?)null, Larger);

        private P3 Local(P3 v) => new P3(v.Dot(_axes[0]), v.Dot(_axes[1]), v.Z);

        private P3 World(P3 v) => (_axes[0] * v.X) + (_axes[1] * v.Y) + (_axes[2] * v.Z);

        private (P3 Middle, P3 Half) Middle((P3 Min, P3 Max) part, P3 at) => (at + World((part.Min + part.Max) * 0.5), (part.Max - part.Min) * 0.5);

        private double ReachOf(P3 half, P3 way) => (half.X * Math.Abs(way.Dot(_axes[0]))) + (half.Y * Math.Abs(way.Dot(_axes[1]))) + (half.Z * Math.Abs(way.Z));
    }

    /// <summary>Looks along the line for a place where a hanger that stands in the way of something is clear of everything.</summary>
    public static class HangerMove
    {
        private const double Step = 50 / 304.8;
        private const double Same = 0.5 / 304.8;
        private const double Apart = 100 / 304.8; // two hangers closer than this are one too many
        private const double Side = 5 / 304.8;

        /// <summary>
        /// The free place nearest to <paramref name="at"/> that keeps the spacing to the hangers before and behind it; null when there is none. A
        /// distance that is more than the spacing already may stay as it is, but not grow.
        /// </summary>
        /// <param name="others">Where the other hangers of the line stand.</param>
        /// <param name="free">Whether the hanger is clear of everything at a place.</param>
        public static double? Nearest(HangerLine line, double at, IEnumerable<double> others, double spacing, double fromFitting, Func<double, bool> free)
        {
            var stops = others.ToList();
            var (before, behind) = (stops.Where(o => o < at).Select(o => (double?)o).Max(), stops.Where(o => o > at).Select(o => (double?)o).Min());
            var tried = new HashSet<double> { line.UnderStructure(at) }; // under single beams many steps lead to the same one
            for (var by = Step; at - by >= 0 || at + by <= line.Length; by += Step)
            {
                foreach (var x in new[] { at - by, at + by }.Select(line.UnderStructure))
                {
                    if (tried.Add(x) && Keeps(line, at, x, before, behind, spacing) && line.CanStand(x, fromFitting) && free(x))
                    {
                        return x;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// The smallest step sideways at which a hanger on two rods is clear of everything, with the run still between its rods; null when there is
        /// none. Beside a wall this helps, where another place along the run does not.
        /// </summary>
        /// <param name="slack"><see cref="HangerBody.Slack"/>.</param>
        public static double? Aside((double From, double To)? slack, Func<double, bool> free)
        {
            if (!(slack is var (from, to)))
            {
                return null;
            }

            bool In(double x) => x >= from - 1e-9 && x <= to + 1e-9;
            for (var by = Side; In(by) || In(-by); by += Side)
            {
                foreach (var x in new[] { by, -by }.Where(In))
                {
                    if (free(x))
                    {
                        return x;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Which hangers of the line stand for a place of the rule although they are not at it: an earlier call moved them out of the way of
        /// something. Without this the same item sent again would hang a second one there.
        /// </summary>
        /// <param name="places">The places of the rule, ascending.</param>
        /// <param name="taken">Indexes of places with a hanger exactly there.</param>
        /// <param name="stands">Where the other hangers of the line stand.</param>
        /// <returns>From the index of a place to the index of its hanger.</returns>
        public static Dictionary<int, int> Stood(HangerLine line, IReadOnlyList<double> places, ICollection<int> taken, IReadOnlyList<double> stands, double spacing)
        {
            var found = new Dictionary<int, int>();
            for (var s = 0; s < stands.Count && places.Count > 0; s++)
            {
                double Away(int place) => Math.Abs(places[place] - stands[s]);
                var nearest = Enumerable.Range(0, places.Count).OrderBy(Away).First();
                if (!taken.Contains(nearest) && Away(nearest) <= (spacing / 2) + Same && (!found.TryGetValue(nearest, out var other) || Away(nearest) < Math.Abs(places[nearest] - stands[other])))
                {
                    found[nearest] = s;
                }
            }

            double Now(int place) => found.TryGetValue(place, out var s) ? stands[s] : places[place];
            bool Fits(int place) => Keeps(line, places[place], Now(place), place == 0 ? (double?)null : Now(place - 1), place == places.Count - 1 ? (double?)null : Now(place + 1), spacing);
            while (found.Keys.Where(p => !Fits(p)).Select(p => (int?)p).FirstOrDefault() is { } wrong)
            {
                found.Remove(wrong);
            }

            return found;
        }

        /// <summary>The hangers that would be taken away without a new one near their place, within half the spacing.</summary>
        /// <param name="old">Where they stand.</param>
        /// <param name="stand">Where hangers stand afterwards.</param>
        /// <returns>Indexes in <paramref name="old"/>.</returns>
        public static List<int> Lost(IReadOnlyList<double> old, IReadOnlyCollection<double> stand, double spacing, double fromEnd) =>
            Enumerable.Range(0, old.Count).Where(i => !stand.Any(s => Math.Abs(s - old[i]) <= Math.Max(spacing / 2, fromEnd) + Step)).ToList();

        private static bool Keeps(HangerLine line, double at, double x, double? before, double? behind, double spacing)
        {
            var part = line.Hanging.Where(h => at >= h.From - Same && at <= h.To + Same).DefaultIfEmpty((0, line.Length)).First();
            var (low, high) = (Math.Max(before ?? part.Item1, part.Item1), Math.Min(behind ?? part.Item2, part.Item2));
            return x - low <= Math.Max(spacing, at - low) + Same && high - x <= Math.Max(spacing, high - at) + Same
                && (before == null || x - before >= Apart) && (behind == null || behind - x >= Apart) && x >= part.Item1 && x <= part.Item2;
        }
    }
}
