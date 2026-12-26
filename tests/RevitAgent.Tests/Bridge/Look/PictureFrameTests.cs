using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using RevitAgent.Core.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>The frame of a close look is measured in the picture, so a wrong assumption about Revit's white border cannot give a wrong scale.</summary>
public class PictureFrameTests
{
    private static readonly Color Ink = Color.FromArgb(230, 0, 150);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void TheBorder_GivesTheScale(int line)
    {
        // 4000 x 2000 mm in 1000 x 500 pixels, with white around it
        var map = Draw(1040, 560, g => Border(g, 20, 30, 1000, 500, line));
        var frame = PictureFrame.Find(map, 4000, 2000)!;
        Assert.True(frame.IsMeasured);
        Assert.InRange(frame.MillimetersPerPixel(4000), 3.98, 4.02);
        Assert.InRange(frame.Left, 19, 21);
        Assert.InRange(frame.Bottom, 529, 531);
    }

    [Fact]
    public void ElementsOverTheBorder_DoNotHideIt()
    {
        var map = Draw(1040, 560, g =>
        {
            Border(g, 20, 30, 1000, 500, 2);
            g.FillRectangle(Brushes.White, 200, 25, 30, 10); // 3 % of the upper side
            g.FillRectangle(Brushes.DimGray, 400, 100, 90, 429);
        });
        Assert.True(PictureFrame.Find(map, 4000, 2000)!.IsMeasured);
    }

    [Fact]
    public void WithoutABorder_AWholePictureWithTheSameSidesIsTaken()
    {
        var frame = PictureFrame.Find(Draw(1000, 500, g => g.FillRectangle(Brushes.Black, 300, 200, 100, 100)), 4000, 2000)!;
        Assert.False(frame.IsMeasured);
        Assert.Equal(4, frame.MillimetersPerPixel(4000), 6);
    }

    [Fact]
    public void WhenNothingFits_ThereIsNoScale()
    {
        Assert.Null(PictureFrame.Find(Draw(1000, 700, g => g.FillRectangle(Brushes.Black, 300, 200, 100, 100)), 4000, 2000));
        Assert.Null(PictureFrame.Find(Draw(1000, 700, _ => { }), 4000, 2000));
        Assert.Null(PictureFrame.Find(Draw(1040, 700, g => Border(g, 20, 30, 1000, 640, 2)), 4000, 2000)); // a border of other sides
    }

    [Fact]
    public void ABox_BecomesPixelsFromTheTopLeft()
    {
        var map = Draw(1000, 500, _ => { });
        var frame = new PictureFrame(0, 0, 1000, 500, true);
        Assert.Equal([250, 125, 500, 375], frame.Pixels([1000, 500, 2000, 1500], 4000, 2000, map));
        Assert.Equal([0, 0, 999, 499], frame.Pixels([-900, -900, 9000, 9000], 4000, 2000, map)); // a run that leaves the picture
    }

    [Fact]
    public void AnElementBehindAnother_HasNothingOfItsColour()
    {
        var map = Draw(400, 400, g =>
        {
            using var ink = new Pen(Ink, 1);
            using var grey = new Pen(Color.FromArgb(128, 128, 128), 3);
            g.DrawRectangle(ink, 50, 50, 60, 60);
            g.DrawRectangle(grey, 200, 200, 60, 60);
        });
        Assert.True(PictureFrame.Has(map, [50, 50, 110, 110], Ink));
        Assert.False(PictureFrame.Has(map, [200, 200, 260, 260], Ink));
    }

    /// <summary>Half-toned magenta and the light fill are not the colour of the highlight.</summary>
    [Fact]
    public void PaleShadesOfTheColour_DoNotCount()
    {
        var map = Draw(100, 100, g =>
        {
            using var tint = new SolidBrush(Color.FromArgb(252, 220, 240));
            g.FillRectangle(tint, 0, 0, 100, 100);
        });
        Assert.False(PictureFrame.Has(map, [0, 0, 99, 99], Ink));
    }

    [Fact]
    public void AFileIsRead_AndNotLocked()
    {
        var path = Path.Combine(Path.GetTempPath(), "look_" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            File.WriteAllBytes(path, Png(120, 80, g => g.FillRectangle(Brushes.Black, 10, 20, 5, 5)));
            var map = PixelMap.Read(path);
            Assert.Equal((120, 80), (map.Width, map.Height));
            Assert.True(map.IsDrawn(12, 22));
            Assert.False(map.IsDrawn(22, 12));
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static void Border(Graphics g, int x, int y, int width, int height, int line)
    {
        // the line lies half inside and half outside, as a pen draws it
        g.FillRectangle(Brushes.Black, x - (line / 2), y - (line / 2), width + line, line);
        g.FillRectangle(Brushes.Black, x - (line / 2), y + height - (line / 2), width + line, line);
        g.FillRectangle(Brushes.Black, x - (line / 2), y - (line / 2), line, height + line);
        g.FillRectangle(Brushes.Black, x + width - (line / 2), y - (line / 2), line, height + line);
    }

    internal static byte[] Png(int width, int height, Action<Graphics> draw)
    {
        using var picture = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(picture))
        {
            g.Clear(Color.White);
            draw(g);
        }

        using var stream = new MemoryStream();
        picture.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static PixelMap Draw(int width, int height, Action<Graphics> draw)
    {
        using var stream = new MemoryStream(Png(width, height, draw));
        using var picture = new Bitmap(stream);
        var argb = new int[width * height];
        for (var i = 0; i < argb.Length; i++)
        {
            argb[i] = picture.GetPixel(i % width, i / width).ToArgb();
        }

        return new PixelMap(width, height, argb);
    }
}
