namespace RevitAgent.Contracts.Bridge.Look
{
    using System;

    /// <summary>
    /// The size of a picture of a rectangle of the model. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public sealed class PictureSize
    {
        public const int Fewest = 64;
        public const int Most = 4096;

        /// <summary>A close look that names no width: enough for lines of 3 mm in a frame of 4 m, and cheap to look at.</summary>
        public const int Usual = 1200;

        private const double DotsPerMillimeter = 150 / 25.4;

        private PictureSize(int pixels, bool upright, int scale)
        {
            Pixels = pixels;
            IsUpright = upright;
            Scale = scale;
        }

        /// <summary>Of the longer side.</summary>
        public int Pixels { get; }

        /// <summary>The picture is higher than wide, so <see cref="Pixels"/> is its height.</summary>
        public bool IsUpright { get; }

        /// <summary>
        /// The scale of the view, 1 : this. Revit draws lines and hatches as wide as on paper and then stretches the paper to the picture: at
        /// 1:100 the lines around a door would be a hand wide. With this one the paper has 150 dots per inch.
        /// </summary>
        public int Scale { get; }

        /// <param name="width">Feet, like <paramref name="height"/>.</param>
        public static PictureSize Of(double width, double height, int pixels)
        {
            var wanted = Math.Max(Fewest, Math.Min(Most, pixels));
            var millimeters = Math.Max(width, height) * 304.8;
            var scale = (int)Math.Ceiling(Math.Min(24000, millimeters / (wanted / DotsPerMillimeter)));
            return new PictureSize(wanted, height > width, Math.Max(1, scale));
        }
    }
}
