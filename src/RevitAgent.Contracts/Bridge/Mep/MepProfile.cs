namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;

    /// <summary>The cross section of a pipe, duct, cable tray or conduit, or of a connector: round with a diameter, else width and height. Feet.</summary>
    internal sealed class MepProfile
    {
        public const string RoundShape = "round";
        public const string RectangularShape = "rectangular";
        public const string OvalShape = "oval";

        private const double Same = 0.1 / 304.8; // a tenth of a millimetre: sizes of a table differ by more, rounding by less

        public MepProfile(string shape, double width, double height)
        {
            Shape = shape;
            Width = width;
            Height = height;
        }

        public static MepProfile Round(double diameter) => new MepProfile(RoundShape, diameter, diameter);

        public static MepProfile Rectangular(double width, double height) => new MepProfile(RectangularShape, width, height);

        public string Shape { get; }

        /// <summary>The diameter of a round one.</summary>
        public double Width { get; }

        public double Height { get; }

        public static bool Equal(double a, double b) => Math.Abs(a - b) <= Same;

        public bool Fits(MepProfile other) => Shape == other.Shape && Equal(Width, other.Width) && Equal(Height, other.Height);

        public string Text(MepUnits units) => Shape == RoundShape ? units.Num(Width) : units.Plain(Width) + " x " + units.Num(Height);
    }
}
