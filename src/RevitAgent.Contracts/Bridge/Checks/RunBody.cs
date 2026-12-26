namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;

    /// <summary>
    /// A straight piece of a pipe, duct, cable tray or conduit: its axis and its outside size with the insulation. Oval ducts count as
    /// rectangular, so what is measured around them is on the safe side.
    /// </summary>
    public sealed class RunBody
    {
        /// <param name="widthAxis">The direction in which the width of a rectangular profile is measured.</param>
        /// <param name="insulation">Its thickness; <paramref name="width"/> and <paramref name="height"/> are without it.</param>
        public RunBody(P3 from, P3 to, bool round, double width, double height, P3 widthAxis = default, double insulation = 0)
        {
            From = from;
            To = to;
            Round = round;
            Insulation = insulation;
            Width = width + (2 * insulation);
            Height = (round ? width : height) + (2 * insulation);
            Length = from.DistanceTo(to);
            Along = (to - from).Unit();
            var across = widthAxis - (Along * widthAxis.Dot(Along));
            Across = across.Length < 1e-6 ? Along.AnySquare() : across.Unit();
            Up = Along.Cross(Across);
        }

        public P3 From { get; }

        public P3 To { get; }

        /// <summary>From one end to the other, length 1.</summary>
        public P3 Along { get; }

        /// <summary>The direction of the width.</summary>
        public P3 Across { get; }

        /// <summary>The direction of the height.</summary>
        public P3 Up { get; }

        public double Length { get; }

        public bool Round { get; }

        /// <summary>Outside, with insulation; the diameter of a round one.</summary>
        public double Width { get; }

        public double Height { get; }

        public double Insulation { get; }

        public Box Box
        {
            get
            {
                // How far the profile reaches from the axis in x, y and z.
                double Reach(double along, double across, double up) => Round
                    ? Width / 2 * Math.Sqrt(Math.Max(0, 1 - (along * along)))
                    : (Width / 2 * Math.Abs(across)) + (Height / 2 * Math.Abs(up));
                var reach = new P3(Reach(Along.X, Across.X, Up.X), Reach(Along.Y, Across.Y, Up.Y), Reach(Along.Z, Across.Z, Up.Z));
                var axis = Checks.Box.Around(new[] { From, To })!.Value;
                return new Box(axis.Min - reach, axis.Max + reach);
            }
        }

        /// <summary>How far <paramref name="p"/> is along the axis, counted from <see cref="From"/>.</summary>
        public double At(P3 p) => (p - From).Dot(Along);

        /// <summary>The distance from <paramref name="p"/> to the side of the run, below 0 inside it; the ends do not count.</summary>
        public double SideGap(P3 p)
        {
            var (x, y) = (Math.Abs((p - From).Dot(Across)), Math.Abs((p - From).Dot(Up)));
            if (Round)
            {
                return Math.Sqrt((x * x) + (y * y)) - (Width / 2);
            }

            var (dx, dy) = (x - (Width / 2), y - (Height / 2));
            return dx <= 0 && dy <= 0 ? Math.Max(dx, dy) : Math.Sqrt((Math.Max(dx, 0) * Math.Max(dx, 0)) + (Math.Max(dy, 0) * Math.Max(dy, 0)));
        }
    }
}
