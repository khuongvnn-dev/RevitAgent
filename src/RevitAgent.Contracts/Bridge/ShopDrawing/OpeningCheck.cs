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

        private const double Far = 100; // feet: the axis of the opening is looked at this far on both sides

        private HoleMeasure(HoleState state) => State = state;

        public HoleState State { get; }

        public bool Round { get; private set; }

        /// <summary>The diameter of a round one.</summary>
        public double Width { get; private set; }

        public double Height { get; private set; }

        /// <summary>Between the middle of the opening and the asked place.</summary>
        public double Off { get; private set; }

        /// <summary>Of the host along the opening.</summary>
        public double Depth { get; private set; }

        /// <summary>The face that the opening goes through first, out of the host.</summary>
        public P3 Normal { get; private set; }

        /// <summary>What is there on the axis of the opening.</summary>
        public static HoleMeasure Of(IReadOnlyList<HostFace> faces, HostFrame frame, P3 center)
        {
            var axis = new RunBody(center - (frame.Cut * Far), center + (frame.Cut * Far), true, 0, 0, frame.U);
            var way = Penetrations.Find(axis, faces, out _).OrderBy(c => Math.Max(c.From - Far, Far - c.To)).FirstOrDefault(c => c.From - Far < 1 && Far - c.To < 1);
            if (way == null)
            {
                return new HoleMeasure(HoleState.Beside);
            }

            if (way.Holes.Count == 0)
            {
                return new HoleMeasure(HoleState.Solid) { Depth = way.To - way.From, Normal = way.Normal };
            }

            var edges = way.Holes.Select(h => Surround.OfLoop(h, axis)).ToList();
            var worst = edges.OrderByDescending(e => Beside(e)).First();
            return new HoleMeasure(HoleState.Through)
            {
                Round = edges.All(e => e.Round),
                Width = edges.Min(e => e.Width),
                Height = edges.Min(e => e.Height),
                Off = Beside(worst),
                Depth = way.To - way.From,
                Normal = way.Normal,
            };
        }

        /// <summary>What is wrong with the opening; empty when it is as asked. An opening over the edge of its host has no size to compare.</summary>
        internal List<string> Problems(Hole asked, CheckUnit unit)
        {
            var problems = new List<string>();
            if (State != HoleState.Through)
            {
                if (State == HoleState.Solid)
                {
                    problems.Add("the host is still solid there, " + unit.Text(Depth) + " deep");
                }

                return problems;
            }

            if (Math.Abs(Width - asked.Width) > Tolerance || Math.Abs(Height - asked.Height) > Tolerance || Round != asked.Round)
            {
                problems.Add("the hole measures " + Shape(Round) + unit.Size(Round, Width, Height) + ", asked " + Shape(asked.Round) + unit.Size(asked.Round, asked.Width, asked.Height));
            }

            if (Off > Tolerance)
            {
                problems.Add("its middle is " + unit.Text(Off) + " beside the place");
            }

            return problems;
        }

        /// <summary>The host has no material at any of the <paramref name="points"/>, looking along <paramref name="cut"/>: for an opening of any outline.</summary>
        internal static bool IsFree(IReadOnlyList<HostFace> faces, P3 cut, IEnumerable<P3> points) =>
            points.All(p => Of(faces, new HostFrame(cut, cut.AnySquare()), p).State != HoleState.Solid);

        private static double Beside(Surround edge) => Math.Sqrt((edge.Middle.X * edge.Middle.X) + (edge.Middle.Y * edge.Middle.Y));

        private static string Shape(bool round) => round ? "diameter " : string.Empty;
    }
}
