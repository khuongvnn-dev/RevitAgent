namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// The directions of an opening in its host: it is cut straight through along <see cref="Cut"/>, its width is measured along
    /// <see cref="U"/> and its height along <see cref="V"/>. All three have length 1.
    /// </summary>
    public readonly struct HostFrame
    {
        private const double Plumb = 5; // degrees

        public HostFrame(P3 cut, P3 u)
        {
            Cut = cut.Unit();
            U = (u - (Cut * u.Dot(Cut))).Unit();
            U = U.Length < 0.5 ? Cut.AnySquare() : U;
            V = Cut.Cross(U);
        }

        public P3 Cut { get; }

        public P3 U { get; }

        public P3 V { get; }

        /// <summary>An upright wall: the width runs along it, the height is upright.</summary>
        public static HostFrame Wall(P3 outside) => new HostFrame(outside, new P3(0, 0, 1).Cross(outside));

        /// <summary>
        /// A floor, ceiling or roof. It is cut plumb; only for a run that goes squarely through a slope the hole is square to the slope. The width
        /// follows the profile of the run, or for a slanting round one the slant, so that the hole stays small.
        /// </summary>
        /// <param name="normal">Of its face.</param>
        /// <param name="turn">Without a run: the direction of the width in plan, in degrees from x.</param>
        public static HostFrame Slab(P3 normal, RunBody? run = null, double turn = 0)
        {
            var up = new P3(0, 0, 1);
            double Off(P3 a, P3 b) => Math.Min(a.DegreesTo(b), a.DegreesTo(b * -1));
            if (run == null)
            {
                return new HostFrame(up, new P3(Math.Cos(turn * Math.PI / 180), Math.Sin(turn * Math.PI / 180), 0));
            }

            var rises = Off(run.Along, up);
            var cut = Off(normal, up) < Plumb || rises < Plumb ? up : normal;
            var slant = new P3(run.Along.X, run.Along.Y, 0);
            return new HostFrame(cut, !run.Round ? run.Across : rises < 0.05 ? new P3(1, 0, 0) : slant);
        }

        /// <summary>
        /// A beam, brace or column: from side to side, or along its other cross axis when the run goes that way. Null for a run that goes
        /// along the member.
        /// </summary>
        /// <param name="along">The axis of the member.</param>
        /// <param name="side">Square to it: of a beam the level one.</param>
        public static HostFrame? Member(P3 along, P3 side, RunBody? run = null)
        {
            if (run == null)
            {
                return new HostFrame(side, along);
            }

            var other = along.Cross(side).Unit();
            var (a, s, o) = (Math.Abs(run.Along.Dot(along.Unit())), Math.Abs(run.Along.Dot(side.Unit())), Math.Abs(run.Along.Dot(other)));
            return a > Math.Max(s, o) ? (HostFrame?)null : new HostFrame(s >= o ? side : other, along);
        }
    }

    /// <summary>One opening to be cut into one host, or why it is not.</summary>
    public sealed class Hole
    {
        public Hole(string host, HostFrame frame, P3 center, bool round, double width, double height)
        {
            (Host, Frame, Center, Round) = (host, frame, center, round);
            (Width, Height) = (width, round ? width : height);
        }

        /// <summary>Names the host; the same element in two placed links is two hosts.</summary>
        public string Host { get; }

        public HostFrame Frame { get; }

        public P3 Center { get; }

        public bool Round { get; }

        /// <summary>The diameter of a round one.</summary>
        public double Width { get; }

        public double Height { get; }

        /// <summary>The places where runs go through it; empty for an opening that the caller placed himself.</summary>
        public List<RunCrossing> Crossings { get; } = new List<RunCrossing>();

        public IEnumerable<long> Runs => Crossings.SelectMany(c => c.Runs).Distinct();

        public List<string> Notes { get; } = new List<string>();

        /// <summary>Why it is not cut; null for one that is.</summary>
        public string? Why { get; set; }

        /// <summary>The corners of the rectangle in order; of a round one the ends of its diameters.</summary>
        public IReadOnlyList<P3> Corners
        {
            get
            {
                var (u, v) = (Frame.U * (Width / 2), Frame.V * (Height / 2));
                return Round
                    ? new[] { Center + u, Center + v, Center - u, Center - v }
                    : new[] { Center - u - v, Center + u - v, Center + u + v, Center - u + v };
            }
        }

        /// <summary>The free distance to another opening in the same face; below 0 they overlap.</summary>
        internal double GapTo(Hole other)
        {
            var d = other.Center - Center;
            if (Round && other.Round)
            {
                return (d - (Frame.Cut * d.Dot(Frame.Cut))).Length - ((Width + other.Width) / 2);
            }

            var (w, h) = other.Reach(Frame);
            var (x, y) = (Math.Abs(d.Dot(Frame.U)) - (Width / 2) - w, Math.Abs(d.Dot(Frame.V)) - (Height / 2) - h);
            return x > 0 && y > 0 ? Math.Sqrt((x * x) + (y * y)) : Math.Max(x, y);
        }

        /// <summary>The free distance to the edge of a hole of any form in the same face; 0 when they overlap.</summary>
        internal double GapTo(IReadOnlyList<P3> edge)
        {
            P3 Flat(P3 p) => new P3((p - Center).Dot(Frame.U), (p - Center).Dot(Frame.V), 0);
            var (other, own) = (edge.Select(Flat).ToList(), Round ? new List<P3> { default } : Corners.Select(Flat).ToList());
            bool Holds(List<P3> outline, P3 p) => outline.Count > 2 && HostFace.Inside((p.X, p.Y), outline.Select(q => (q.X, q.Y)).ToList());
            if (Holds(other, own[0]) || Holds(own, other[0]))
            {
                return 0;
            }

            var free = own.SelectMany((a, i) => other.Select((c, j) => Lines.Nearest(a, own[(i + 1) % own.Count], c, other[(j + 1) % other.Count]).Distance)).Min();
            return Math.Max(0, Round ? free - (Width / 2) : free);
        }

        /// <summary>Half of its width and height, seen in the directions of another frame.</summary>
        internal (double U, double V) Reach(HostFrame frame)
        {
            var corners = Corners.Select(c => c - Center).ToList();
            return Round ? (Width / 2, Width / 2) : (corners.Max(c => Math.Abs(c.Dot(frame.U))), corners.Max(c => Math.Abs(c.Dot(frame.V))));
        }
    }

    /// <summary>
    /// Turns places where runs go through a host into openings: how large the shadow of the run is on the host, which size the rule gives, and
    /// which openings are so close that they become one. No Revit type is used. Feet, coordinates of the model.
    /// </summary>
    public static class OpeningPlan
    {
        /// <summary>The opening around one run, or one with <see cref="Hole.Why"/>.</summary>
        /// <param name="frame">Null when the run goes along the host.</param>
        internal static Hole Around(RunCrossing crossing, HostFrame? frame, SleeveRule rule, bool round, CheckUnit unit)
        {
            var (run, way) = (crossing.Body, crossing.Crossing);
            Hole No(string why)
            {
                var none = new Hole(crossing.Host, frame ?? new HostFrame(way.Normal, run.Across), way.Middle, round, 0, 0) { Why = why };
                none.Crossings.Add(crossing);
                return none;
            }

            if (!crossing.Through)
            {
                return No("the run ends inside the host: move its end or its fitting out of it first");
            }

            if (frame == null || way.Thickness > SleevePlan.MaxThickness)
            {
                return No("the run lies along the host for " + unit.Text(way.To - way.From) + ", it does not cross it");
            }

            if (Math.Abs(way.Normal.Dot(frame.Value.Cut)) < 0.5)
            {
                return No("the run goes in at an edge of the host, not through its faces");
            }

            if (way.Angle > SleeveRule.MaxAngle)
            {
                return No("the run slants through the host at " + SleevePlan.Degrees(way.Angle) + "; an opening is cut up to " + SleevePlan.Degrees(SleeveRule.MaxAngle));
            }

            var f = frame.Value;
            var (w, h) = Shadow(run, way, f, round, rule.Clearance);
            if (!(rule.SizeFor(new RunBody(run.From, run.To, round, w, h, run.Across), round, unit, out var why) is { } size))
            {
                return No(why!);
            }

            var hole = new Hole(crossing.Host, f, way.Middle, round, size.Width, size.Height);
            hole.Crossings.Add(crossing);
            if (way.Angle > SleeveRule.SquareWithin)
            {
                hole.Notes.Add("the run slants at " + SleevePlan.Degrees(way.Angle) + ": the opening is larger, so that it fits on both faces");
            }

            return hole;
        }

        /// <summary>
        /// What must go straight through the hole, to which the rule adds the clearance on both sides: the profile of the run as it is cut by the
        /// faces, and the way it moves sideways between them. The clearance counts square to the run, so on a slant it takes more of the hole; that
        /// part is in here. For a round hole both numbers are the diameter.
        /// </summary>
        internal static (double Width, double Height) Shadow(RunBody run, Crossing way, HostFrame frame, bool round, double clearance)
        {
            var slants = way.Angle > SleeveRule.SquareWithin; // the fall of a drain is no slant: it would only take the next size
            var speed = run.Along.Dot(way.Normal);
            var shift = slants ? way.Exit - way.Enter : default;
            P3 OnFace(P3 axis) => slants ? axis - (way.Normal * (run.Along.Dot(axis) / speed)) : axis; // a point of the profile goes along the run until it meets the face
            var corners = round && !run.Round; // of a duct in a round hole
            var more = corners ? clearance * (slants ? (1 / Math.Abs(speed)) - 1 : 0) : -clearance;
            run = corners ? run : new RunBody(run.From, run.To, run.Round, run.Width, run.Height, run.Across, clearance);
            var (width, height) = Outline(run, OnFace, shift, frame, round);
            return (width + (2 * more), height + (2 * more));
        }

        private static (double Width, double Height) Outline(RunBody run, Func<P3, P3> onFace, P3 shift, HostFrame frame, bool round)
        {
            P3 OnFace(P3 axis) => onFace(axis);
            if (!round)
            {
                double Size(P3 axis) => (2 * Reach(run, OnFace(axis))) + Math.Abs(shift.Dot(axis));
                return (Size(frame.U), Size(frame.V));
            }

            var (x, y) = (shift.Dot(frame.U) / 2, shift.Dot(frame.V) / 2);
            double widest;
            if (run.Round)
            {
                var (a, b) = (OnFace(frame.U), OnFace(frame.V));
                widest = 0;
                for (var i = 0; i < 180; i++)
                {
                    var (cos, sin) = (Math.Cos(i * Math.PI / 90), Math.Sin(i * Math.PI / 90));
                    widest = Math.Max(widest, Reach(run, (a * cos) + (b * sin)) + Math.Abs((x * cos) + (y * sin)));
                }
            }
            else
            {
                widest = new[] { (1, 1), (1, -1) }.SelectMany(c => new[] { 1, -1 }.Select(s =>
                {
                    var corner = (run.Across * (c.Item1 * run.Width / 2)) + (run.Up * (c.Item2 * run.Height / 2));
                    var (u, v) = (corner.Dot(OnFace(frame.U)) + (s * x), corner.Dot(OnFace(frame.V)) + (s * y));
                    return Math.Sqrt((u * u) + (v * v));
                })).Max();
            }

            return (2 * widest, 2 * widest);
        }

        /// <summary>
        /// Makes one rectangle of openings in the same host that overlap or have less than <paramref name="gap"/> between them: what would be left
        /// of the wall there holds nothing.
        /// </summary>
        internal static List<Hole> Merged(IEnumerable<Hole> holes, double gap, SleeveRule rule)
        {
            var result = holes.ToList();
            for (var again = true; again;)
            {
                again = false;
                for (var i = 0; i < result.Count && !again; i++)
                {
                    for (var j = i + 1; j < result.Count && !again; j++)
                    {
                        var (a, b) = (result[i], result[j]);
                        if (a.Why == null && b.Why == null && a.Host == b.Host && a.Frame.Cut.Cross(b.Frame.Cut).Length < 0.01 && Overlaps(a, b) && a.GapTo(b) < Math.Max(gap, UpToTable.Same))
                        {
                            result[i] = Both(a, b, rule);
                            result.RemoveAt(j);
                            again = true;
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Tells in the notes when a hole that the host has already is closer than <paramref name="gap"/>. The two cannot become one, as new ones
        /// do in <see cref="Merged"/>: somebody made the other one for something. A door that stands on the floor is no hole but a notch.
        /// </summary>
        /// <param name="faces">Of the host, before anything is cut.</param>
        /// <returns>Whether there is one.</returns>
        internal static bool NoteHoleBeside(Hole hole, IReadOnlyList<HostFace> faces, double gap, CheckUnit unit)
        {
            var beside = faces.SelectMany(f => f.Holes)
                .Select(edge => (Middle: Box.Around(edge)!.Value.Middle, Gap: hole.GapTo(edge)))
                .Select(h => (h.Middle, h.Gap, Deep: (h.Middle - hole.Center).Dot(hole.Frame.Cut)))
                .Where(h => Math.Abs(h.Deep) < SleevePlan.MaxThickness && h.Gap < Math.Max(gap, UpToTable.Same))
                .OrderBy(h => h.Gap)
                .Select(h => (Middle: h.Middle - (hole.Frame.Cut * h.Deep), h.Gap)) // as deep in the host as the new one, not on its face
                .ToList();
            if (beside.Count == 0)
            {
                return false;
            }

            var (middle, free) = beside[0];
            hole.Notes.Add((free < UpToTable.Same ? "overlaps a hole" : "only " + unit.Text(free) + " from a hole") + " that is in the host already, with its middle at ["
                + string.Join(", ", unit.Point(middle).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))) + "]" + (gap > 0 ? "; rule.gap is " + unit.Text(gap) : string.Empty));
            return true;
        }

        /// <summary>The same plate of the host: a folded roof has two that lie over each other.</summary>
        private static bool Overlaps(Hole a, Hole b) => Math.Abs((a.Center - b.Center).Dot(a.Frame.Cut)) < SleevePlan.MaxThickness;

        private static Hole Both(Hole a, Hole b, SleeveRule rule)
        {
            var f = a.Frame;
            var d = b.Center - a.Center;
            var (w, h) = b.Reach(f);
            (double From, double To) Span(double half, double at, double other) => (Math.Min(-half, at - other), Math.Max(half, at + other));
            var (u, v) = (Span(a.Width / 2, d.Dot(f.U), w), Span(a.Height / 2, d.Dot(f.V), h));
            double Whole(double size) => rule.Larger(size) ?? size;
            var both = new Hole(a.Host, f, a.Center + (f.U * ((u.From + u.To) / 2)) + (f.V * ((v.From + v.To) / 2)), false, Whole(u.To - u.From), Whole(v.To - v.From));
            both.Crossings.AddRange(a.Crossings.Concat(b.Crossings));
            both.Notes.AddRange(a.Notes.Concat(b.Notes).Distinct());
            const string TooLarge = "rule.sizes has none for an opening of several runs this large: it is as large as needed";
            if (rule.HasSizes && (rule.Larger(u.To - u.From) == null || rule.Larger(v.To - v.From) == null) && !both.Notes.Contains(TooLarge))
            {
                both.Notes.Add(TooLarge);
            }

            return both;
        }

        /// <summary>How far the profile of the run reaches from its axis in a direction (of any length).</summary>
        private static double Reach(RunBody run, P3 axis)
        {
            var (a, u) = (axis.Dot(run.Across), axis.Dot(run.Up));
            return run.Round ? run.Width / 2 * Math.Sqrt((a * a) + (u * u)) : (run.Width / 2 * Math.Abs(a)) + (run.Height / 2 * Math.Abs(u));
        }
    }
}
