using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text;
using System.Text.RegularExpressions;

namespace RevitAgent.Core.Families;

/// <summary>
/// Revit's dialog "Load Autodesk Family" is a web page that Revit paints as one picture: UI Automation sees nothing in it. This class
/// knows where its parts are. The search box follows the upper left corner, the button Load the lower right one, and the results are
/// squares with a grey frame, which are found in the picture. All numbers are pixels at 100 % scaling.
/// </summary>
public static class OnlineFamilyPage
{
    private const int TileSize = 100;
    private const int LeftOfResults = 310;
    private const int TopOfResults = 112;
    private const int BottomBar = 66;

    public static Point SearchBox(double scale) => new((int)(600 * scale), (int)(59 * scale));

    public static Point LoadButton(Size window, double scale) => new(window.Width - (int)(241 * scale), window.Height - (int)(36 * scale));

    /// <summary>The frames of the results, row by row.</summary>
    public static IReadOnlyList<Rectangle> Tiles(Bitmap page, double scale)
    {
        int size = (int)(TileSize * scale), least = (int)(size * 0.88), tolerance = Math.Max(3, size / 20);
        var tiles = new List<Rectangle>();
        for (var y = (int)(TopOfResults * scale); y < page.Height - (int)(BottomBar * scale); y++)
        {
            var from = -1;
            for (var x = (int)(LeftOfResults * scale); x <= page.Width; x++)
            {
                if (x < page.Width && IsFrame(page.GetPixel(x, y)))
                {
                    from = from < 0 ? x : from;
                    continue;
                }

                if (from >= 0 && x - from >= least && x - from <= size + tolerance)
                {
                    var tile = new Rectangle(from - ((size - (x - from)) / 2), y, size, size);
                    if (!tiles.Exists(t => t.IntersectsWith(tile)) && HasSides(page, tile, tolerance))
                    {
                        tiles.Add(tile);
                    }
                }

                from = -1;
            }
        }

        return tiles.OrderBy(t => t.Y / (size / 2)).ThenBy(t => t.X).ToList();
    }

    /// <summary>A copy of the page with the number of each result in its lower right corner.</summary>
    public static Bitmap Numbered(Bitmap page, IReadOnlyList<Rectangle> tiles, double scale)
    {
        var copy = new Bitmap(page);
        using var g = Graphics.FromImage(copy);
        using var font = new Font("Segoe UI", (float)(15 * scale), FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        int w = (int)(28 * scale), h = (int)(22 * scale);
        for (var i = 0; i < tiles.Count; i++)
        {
            var label = new Rectangle(tiles[i].Right - w, tiles[i].Bottom - h, w, h);
            g.FillRectangle(Brushes.DarkRed, label);
            g.DrawString((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), font, Brushes.White, label, center);
        }

        return copy;
    }

    /// <summary>True when the results of two pictures look alike, so the page has stopped loading.</summary>
    public static bool SameResults(Bitmap a, Bitmap b, double scale)
    {
        if (a.Size != b.Size)
        {
            return false;
        }

        for (var y = (int)(TopOfResults * scale); y < a.Height - (int)(BottomBar * scale); y += 5)
        {
            for (var x = (int)(LeftOfResults * scale); x < a.Width; x += 5)
            {
                if (a.GetPixel(x, y) != b.GetPixel(x, y))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The grey of a frame; the frame of a chosen result is darker.</summary>
    private static bool IsFrame(Color c) => c.R == c.G && c.G == c.B && c.R is > 90 and < 226;

    private static bool HasSides(Bitmap page, Rectangle tile, int tolerance)
    {
        bool Side(int edge) => Enumerable.Range(1, 8).Count(i =>
        {
            var y = tile.Y + (tile.Height * i / 9);
            return y < page.Height && Enumerable.Range(edge - tolerance, (2 * tolerance) + 1).Any(x => x >= 0 && x < page.Width && IsFrame(page.GetPixel(x, y)));
        }) >= 7;
        var beside = page.GetPixel(Math.Max(0, tile.X - (2 * tolerance)), tile.Y + (tile.Height / 2)); // a page behind a message is dimmed
        return beside.R > 235 && beside.G > 235 && beside.B > 235 && Side(tile.X) && Side(tile.Right - 1);
    }
}

/// <summary>What Revit writes into its journal while the dialog is open: the only place that says when a search or a download has ended.</summary>
public sealed class JournalTail
{
    private static readonly Regex Clicked = new(@"cont-disp-grid-(.+?)""""\]");
    private static readonly Regex Ended = new(@"PostCommandTask""\s*,\s*0\s*_\s*,\s*""end""");
    private readonly string _path;
    private long _from;

    public JournalTail(string path)
    {
        _path = path;
        Skip();
    }

    /// <summary>Forgets what was written until now.</summary>
    public void Skip()
    {
        using var file = Open();
        _from = file.Length;
    }

    public string Read()
    {
        using var file = Open();
        file.Seek(Math.Min(_from, file.Length), SeekOrigin.Begin);
        using var reader = new StreamReader(file, Encoding.Latin1); // Revit writes the code page of Windows, and ? for what that does not have
        return reader.ReadToEnd();
    }

    /// <summary>The last value of a line like <c>'FCS.Search.Count: 21</c>.</summary>
    public static string? Value(string text, string key) =>
        Regex.Matches(text, @"^\s*'\s*" + Regex.Escape(key) + @":[ \t]*(.*?)\s*$", RegexOptions.Multiline).LastOrDefault()?.Groups[1].Value;

    /// <summary>"Doors/Floor_Lamp": folder and name of the result that was clicked last, with _ for spaces.</summary>
    public static string? ClickedFamily(string text) => Clicked.Matches(text).LastOrDefault()?.Groups[1].Value;

    /// <summary>True when the logged words are the typed ones; letters the journal cannot hold are left out of the comparison.</summary>
    public static bool SameWords(string typed, string? logged)
    {
        static string Plain(string s) => string.Concat(s.Where(c => char.IsAscii(c) && c != '?')).ToUpperInvariant();
        return logged is { Length: > 0 } && (string.Equals(typed, logged, StringComparison.OrdinalIgnoreCase) || (!typed.All(char.IsAscii) && Plain(typed) == Plain(logged)));
    }

    /// <summary>True when the command that Revit was given has ended, with everything it asked.</summary>
    public static bool CommandEnded(string text) => Ended.IsMatch(text);

    private FileStream Open() => new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
