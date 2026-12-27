namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>What the faces of a host show at the place of an opening.</summary>
    public enum HoleState
    {
        /// <summary>Nothing of the host is there: the opening lies beside it, or reaches over its edge.</summary>
        Beside,

        /// <summary>The host is solid there.</summary>
        Solid,

        /// <summary>A hole with an edge all around on both faces.</summary>
        Through,
    }

    /// <summary>
    /// Measures an opening on the faces of its host, not on the opening element: Revit can make the element without cutting anything. Feet,
    /// coordinates of the model.
    /// </summary>
    public sealed class HoleMeasure
    {
        /// <summary>Largest difference in place and size that counts as right.</summary>
        public const double Tolerance = 1 / 304.8;

        private const double ToleranceOfSize = 0.05; // of the asked size, for one below 20 mm: 11 mm is not 10 mm

        /// <summary>For <c>near</c> in <see cref="Of"/>: the host is known, its height is not.</summary>
        public const double Anywhere = double.PositiveInfinity;

        private HoleMeasure(HoleState state, P3 middle) => (State, Middle) = (state, middle);

        public HoleState State { get; }

        /// <summary>The middle of the hole; without one the middle of the host on the axis that was looked along.</summary>
        public P3 Middle { get; }

        public bool Round { get; private set; }

        /// <summary>The diameter of a round one.</summary>
        public double Width { get; private set; }

        public double Height { get; private set; }

        /// <summary>Between the middle of the opening and the asked place, square to the axis.</summary>
        public double Off { get; private set; }

        /// <summary>Of the host along the opening.</summary>
        public double Depth { get; private set; }

        /// <summary>
        /// What is there on the axis of the opening. An axis that goes exactly through the edge between two faces, the ridge of a roof, meets neither
        /// of them: then it is looked at a hair beside it, on both sides.
        /// </summary>
        /// <param name="near">How far along the axis the host may be from <paramref name="center"/>, in feet, or <see cref="Anywhere"/>.</param>
        public static HoleMeasure Of(IReadOnlyList<HostFace> faces, HostFrame frame, P3 center, double near = 1)
        {
            var seen = On(faces, frame, center, near);
            if (seen.State != HoleState.Beside)
            {
                return seen;
            }

            var hair = ((frame.U * 0.8) + (frame.V * 0.6)) * (Tolerance / 10); // square to neither side of the opening
            return new[] { hair, hair * -1 }.Select(h => On(faces, frame, center + h, near)).FirstOrDefault(s => s.State != HoleState.Beside) ?? seen;
        }

        private static HoleMeasure On(IReadOnlyList<HostFace> faces, HostFrame frame, P3 center, double near)
        {
            if (near == Anywhere) // look from the middle of the host: it may be a slab 150 m above the origin
            {
                var along = faces.SelectMany(f => f.Corners).Select(c => (c - center).Dot(frame.Cut)).DefaultIfEmpty(0).ToList();
                var (low, high) = (along.Min(), along.Max());
                (center, near) = (center + (frame.Cut * ((low + high) / 2)), ((high - low) / 2) + 1);
            }

            var far = near + 100;
            var axis = new RunBody(center - (frame.Cut * far), center + (frame.Cut * far), true, 0, 0, frame.U);
            double Away(Crossing c) => Math.Max(0, Math.Max(c.From - far, far - c.To));
            var way = Penetrations.Find(axis, faces, out _).Where(c => Away(c) < near).OrderBy(Away).FirstOrDefault();
            if (way == null)
            {
                return new HoleMeasure(HoleState.Beside, center);
            }

            var depth = way.To - way.From;
            if (way.Holes.Count == 0)
            {
                return new HoleMeasure(HoleState.Solid, way.Middle) { Depth = depth };
            }

            var edges = way.Holes.Select(h => Surround.OfLoop(h, axis)).ToList();
            var (x, y) = edges.OrderByDescending(e => Beside(e.Middle)).First().Middle;
            return new HoleMeasure(HoleState.Through, way.Middle + (axis.Across * x) + (axis.Up * y))
            {
                Round = edges.All(e => e.Round),
                Width = edges.Min(e => e.Width),
                Height = edges.Min(e => e.Height),
                Off = Beside((x, y)),
                Depth = depth,
            };
        }

        /// <summary>The size as it is told: 400 x 200 mm, diameter 150 mm.</summary>
        internal static string Size(CheckUnit unit, bool round, double width, double height) => (round ? "diameter " : string.Empty) + unit.Size(round, width, height);

        /// <summary>What is wrong with a finished opening, or null when it goes through the host as asked.</summary>
        internal static string? Wrong(IReadOnlyList<HostFace> faces, Hole asked, CheckUnit unit)
        {
            var seen = Of(faces, asked.Frame, asked.Center);
            switch (seen.State)
            {
                case HoleState.Solid:
                    return "the host is still solid there, " + unit.Text(seen.Depth) + " deep";
                case HoleState.Beside: // over the edge of the host: no edge all around, so only what is gone can be looked at
                    return IsFree(faces, asked.Frame.Cut, asked.Corners.Select(c => c + ((asked.Center - c).Unit() * (2 * Tolerance)))) ? null : "the host is still solid in a part of it";
            }

            var problems = new List<string>();
            bool Differs(double made, double wanted) => Math.Abs(made - wanted) > Math.Min(Tolerance, wanted * ToleranceOfSize);
            if (Differs(seen.Width, asked.Width) || Differs(seen.Height, asked.Height) || seen.Round != asked.Round)
            {
                problems.Add("the hole measures " + Size(unit, seen.Round, seen.Width, seen.Height) + ", asked " + Size(unit, asked.Round, asked.Width, asked.Height));
            }

            if (seen.Off > Tolerance)
            {
                problems.Add("its middle is " + unit.Text(seen.Off) + " beside the place");
            }

            return problems.Count == 0 ? null : string.Join("; ", problems);
        }

        /// <summary>The free distance around a run in a hole, measured on both faces; null when it does not go through one.</summary>
        internal static double? ClearanceOf(IReadOnlyList<HostFace> faces, RunCrossing crossing) =>
            Penetrations.Find(crossing.Body, faces, out _)
                .Where(c => c.Holes.Count > 0 && c.Middle.DistanceTo(crossing.Crossing.Middle) < Penetrations.Touch + (crossing.Crossing.Thickness / 2))
                .Select(c => Penetrations.HoleAround(crossing.Body, c)?.Clearance(crossing.Body))
                .FirstOrDefault();

        /// <summary>The host has no material at any of the <paramref name="points"/>, looking along <paramref name="cut"/>.</summary>
        internal static bool IsFree(IReadOnlyList<HostFace> faces, P3 cut, IEnumerable<P3> points, double near = 1) =>
            points.All(p => Of(faces, new HostFrame(cut, cut.AnySquare()), p, near).State != HoleState.Solid);

        private static double Beside((double X, double Y) middle) => Math.Sqrt((middle.X * middle.X) + (middle.Y * middle.Y));
    }

    /// <summary>
    /// Looks at an opening of any outline in floors, roofs and ceilings, straight down at places just inside and just outside its edges.
    /// </summary>
    internal sealed class OutlineProbe
    {
        private static readonly P3 Down = new P3(0, 0, 1);

        private readonly List<P3> _inside = new List<P3>();
        private readonly List<P3> _outside = new List<P3>();
        private readonly double _near;

        /// <param name="outline">Its corners in order; only x and y count when <paramref name="near"/> is <see cref="HoleMeasure.Anywhere"/>.</param>
        public OutlineProbe(IReadOnlyList<P3> outline, double near)
        {
            _near = near;
            var area = outline.Select((p, i) => outline[(i + 1) % outline.Count]).Select((q, i) => (outline[i].X * q.Y) - (outline[i].Y * q.X)).Sum();
            for (var i = 0; i < outline.Count; i++)
            {
                var (a, b) = (outline[i], outline[(i + 1) % outline.Count]);
                var along = (b - a).Unit();
                var inward = new P3(-along.Y, along.X, 0) * (Math.Sign(area) * HoleMeasure.Tolerance * 1.5);
                foreach (var part in new[] { 0.02, 0.5, 0.98 })
                {
                    var p = a + ((b - a) * part);
                    _inside.Add(p + inward);
                    _outside.Add(p - inward);
                }
            }
        }

        /// <summary>Something of the host lies inside the outline.</summary>
        public bool Meets(IReadOnlyList<HostFace> faces) => !HoleMeasure.IsFree(faces, Down, _inside, _near);

        /// <summary>The number of places outside the outline where the host is solid.</summary>
        public int SolidAround(IReadOnlyList<HostFace> faces) => _outside.Count(p => !HoleMeasure.IsFree(faces, Down, new[] { p }, _near));

        /// <summary>Why a slab at the place of a shaft is still there; null when the shaft cuts it. <paramref name="from"/> and <paramref name="to"/>: the ends of the shaft.</summary>
        public string? WhyNotCut(IReadOnlyList<HostFace> faces, double from, double to, CheckUnit unit)
        {
            if (!Meets(faces))
            {
                return null;
            }

            var heights = faces.SelectMany(f => f.Corners).Select(c => c.Z).ToList();
            return heights.Min() < from ? "it lies below the shaft, which starts at z " + unit.Text(from) + ": pass a negative elevation to cut it"
                : heights.Max() > to ? "it lies above the shaft, which ends at z " + unit.Text(to) + ": pass top_offset to cut it"
                : "Revit left it solid";
        }

        /// <summary>What is wrong with the finished opening; null when the host is gone up to the outline and not further.</summary>
        /// <param name="before"><see cref="SolidAround"/> before it was cut.</param>
        public string? Wrong(IReadOnlyList<HostFace> faces, int before) =>
            Meets(faces) ? "the host is still solid in a part of the outline" : SolidAround(faces) < before ? "more of the host is gone than the outline" : null;
    }
}
