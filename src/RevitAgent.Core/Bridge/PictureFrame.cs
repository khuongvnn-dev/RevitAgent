using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RevitAgent.Core.Bridge;

/// <summary>The pixels of a picture as numbers, read once: 0xAARRGGBB, row by row from the top.</summary>
public sealed class PixelMap
{
    private readonly int[] _argb;

    public PixelMap(int width, int height, int[] argb)
    {
        Width = width;
        Height = height;
        _argb = argb;
    }

    public int Width { get; }

    public int Height { get; }

    public static PixelMap Read(string path)
    {
        using var picture = new Bitmap(path);
        var argb = new int[picture.Width * picture.Height];
        var data = picture.LockBits(new Rectangle(0, 0, picture.Width, picture.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < data.Height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), argb, y * data.Width, data.Width);
            }
        }
        finally
        {
            picture.UnlockBits(data);
        }

        return new PixelMap(picture.Width, picture.Height, argb);
    }

    /// <summary>Something is drawn here: a pixel that is clearly darker than white in one of its colours.</summary>
    public bool IsDrawn(int x, int y)
    {
        var c = Color.FromArgb(_argb[(y * Width) + x]);
        return c.A > 128 && Math.Min(c.R, Math.Min(c.G, c.B)) < 200;
    }

    /// <summary>How far a pixel is from a colour: 0 = the same, 765 = black against white.</summary>
    public int Distance(int x, int y, Color to)
    {
        var c = Color.FromArgb(_argb[(y * Width) + x]);
        return Math.Abs(c.R - to.R) + Math.Abs(c.G - to.G) + Math.Abs(c.B - to.B);
    }
}

/// <summary>
/// Where the frame of a close look lies in its picture. The Bridge shows the border of the crop region, so the frame is measured in the
/// picture and not assumed: Revit does not say how much white it leaves around a view.
/// </summary>
public sealed record PictureFrame(double Left, double Top, double Right, double Bottom, bool IsMeasured)
{
    private const double FullLine = 0.95; // of a side of the frame: elements may cover pieces of the border in another colour
    private const int ThickestLine = 8;
    private const int SameColor = 120; // a line of one pixel is mixed with what is beside it; half-toned it is about 380 away
    private const int FewestPixels = 3;

    public double Width => Right - Left;

    public double Height => Bottom - Top;

    /// <summary>
    /// The frame with sides like <paramref name="width"/> to <paramref name="height"/>: the border when it is drawn, else the whole
    /// picture when that has the same sides; null when neither fits, so that nobody measures with a wrong scale.
    /// </summary>
    public static PictureFrame? Find(PixelMap map, double width, double height)
    {
        var (left, right) = (Outermost(map.Width, map.Height, (x, y) => map.IsDrawn(x, y), false), Outermost(map.Width, map.Height, (x, y) => map.IsDrawn(x, y), true));
        var (top, bottom) = (Outermost(map.Height, map.Width, (y, x) => map.IsDrawn(x, y), false), Outermost(map.Height, map.Width, (y, x) => map.IsDrawn(x, y), true));
        if (left >= 0 && top >= 0 && right > left && bottom > top)
        {
            bool IsColumn(int x) => IsLine(top, bottom, y => map.IsDrawn(x, y));
            bool IsRow(int y) => IsLine(left, right, x => map.IsDrawn(x, y));
            if (Thickness(left, 1, right, IsColumn) is var a and > 0 && Thickness(right, -1, left, IsColumn) is var b and > 0 &&
                Thickness(top, 1, bottom, IsRow) is var c and > 0 && Thickness(bottom, -1, top, IsRow) is var d and > 0)
            {
                // The border runs in the middle of its line. In pixels a line at column 5 covers 5 to 6.
                var border = new PictureFrame(left + (a / 2.0), top + (c / 2.0), right + 1 - (b / 2.0), bottom + 1 - (d / 2.0), true);
                if (border.HasSides(width, height))
                {
                    return border;
                }
            }
        }

        var whole = new PictureFrame(0, 0, map.Width, map.Height, false);
        return whole.HasSides(width, height) ? whole : null;
    }

    /// <summary>Millimeters of the model in one pixel; <paramref name="width"/> of the frame in mm.</summary>
    public double MillimetersPerPixel(double width) => width / Width;

    /// <summary>
    /// The pixels [x0, y0, x1, y1] (from the top left) of a box that is given in the lengths of the frame, from its left bottom corner:
    /// [u0, v0, u1, v1]. Cut off at the edge of the picture.
    /// </summary>
    public int[] Pixels(IReadOnlyList<double> box, double width, double height, PixelMap map)
    {
        int X(double u) => (int)Math.Round(Math.Clamp(Left + (u / width * Width), 0, map.Width - 1));
        int Y(double v) => (int)Math.Round(Math.Clamp(Bottom - (v / height * Height), 0, map.Height - 1));
        return [X(box[0]), Y(box[3]), X(box[2]), Y(box[1])];
    }

    /// <summary>
    /// Whether lines of this colour are in these pixels. An element that Revit counts as visible may stand behind another one: then nothing
    /// of its colour is there. (Inside the box of another element of the same colour this cannot be told apart.)
    /// </summary>
    public static bool Has(PixelMap map, int[] pixels, Color color)
    {
        var found = 0;
        for (var y = Math.Max(0, pixels[1] - 2); y <= Math.Min(map.Height - 1, pixels[3] + 2); y++)
        {
            for (var x = Math.Max(0, pixels[0] - 2); x <= Math.Min(map.Width - 1, pixels[2] + 2); x++)
            {
                if (map.Distance(x, y, color) <= SameColor && ++found >= FewestPixels)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The sides match within the pixel or two that rounding and the width of a line cost.</summary>
    private bool HasSides(double width, double height)
    {
        var expected = Width * height / width;
        return Math.Abs(Height - expected) <= Math.Max(3, 0.005 * Math.Max(Width, Height));
    }

    /// <summary>The first (or last) line across the picture with anything drawn on it; -1 for an empty picture.</summary>
    private static int Outermost(int lines, int length, Func<int, int, bool> isDrawn, bool last)
    {
        for (var i = 0; i < lines; i++)
        {
            var line = last ? lines - 1 - i : i;
            for (var at = 0; at < length; at++)
            {
                if (isDrawn(line, at))
                {
                    return line;
                }
            }
        }

        return -1;
    }

    private static int Thickness(int from, int step, int end, Func<int, bool> isLine)
    {
        var thick = 0;
        while (thick < ThickestLine && from + (thick * step) != end && isLine(from + (thick * step)))
        {
            thick++;
        }

        return thick;
    }

    private static bool IsLine(int from, int to, Func<int, bool> isDrawn)
    {
        var drawn = 0;
        for (var i = from; i <= to; i++)
        {
            drawn += isDrawn(i) ? 1 : 0;
        }

        return drawn >= FullLine * (to - from + 1);
    }
}
