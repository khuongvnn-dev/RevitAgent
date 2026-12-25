using System.Drawing;
using System.IO;
using RevitAgent.Core.Families;

namespace RevitAgent.Tests.Families;

/// <summary>What the gateway reads from the dialog "Load Autodesk Family": its picture and Revit's journal.</summary>
public class OnlineFamilyPageTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void Tiles_AreFoundRowByRow_WithTheChosenOne_AndNothingElse(double scale)
    {
        var expected = new List<Rectangle>();
        using var page = Page(scale, expected);

        var tiles = OnlineFamilyPage.Tiles(page, scale);

        Assert.Equal(expected.Count, tiles.Count);
        Assert.All(expected.Zip(tiles), p => Assert.True(Math.Abs(p.First.X - p.Second.X) <= 3 && Math.Abs(p.First.Y - p.Second.Y) <= 3, $"{p.First} {p.Second}"));

        using var numbered = OnlineFamilyPage.Numbered(page, tiles, scale);
        Assert.Equal(page.Size, numbered.Size);
        Assert.Equal(Color.DarkRed.ToArgb(), numbered.GetPixel(tiles[0].Right - 2, tiles[0].Bottom - 2).ToArgb());
        Assert.False(OnlineFamilyPage.SameResults(page, numbered, scale));
        Assert.True(OnlineFamilyPage.SameResults(page, page, scale));
    }

    [Fact]
    public void Tiles_OfAPageWithoutResults_AreNone()
    {
        using var page = new Bitmap(1440, 759);
        using var g = Graphics.FromImage(page);
        g.Clear(Color.White);
        g.DrawString("0 results", SystemFonts.DefaultFont, Brushes.Black, 420, 200);
        Assert.Empty(OnlineFamilyPage.Tiles(page, 1));
    }

    [Fact]
    public void Tiles_BehindAMessageOfThePage_AreNone()
    {
        using var page = Page(1, []);
        using var g = Graphics.FromImage(page);
        using var dim = new SolidBrush(Color.FromArgb(128, 0, 0, 0));
        g.FillRectangle(dim, 0, 0, page.Width, page.Height);
        Assert.Empty(OnlineFamilyPage.Tiles(page, 1));
    }

    [Fact]
    public void Journal_TellsTheLastValues_AndTheClickedFamily_FromWhereItWasSkippedTo()
    {
        var file = Path.Combine(TestGateway.NewTempDir("revitagent_journal_"), "journal.0001.txt");
        File.WriteAllText(file, "  'FCS.Search.Count: 3864\r\n");
        using var revit = new StreamWriter(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        var journal = new JournalTail(file);
        Assert.Null(JournalTail.Value(journal.Read(), "FCS.Search.Count"));

        revit.Write("  'FCS.Search.Count: 21\r\n  'FCS.Search.Query: sliding door\r\n  'FCS.Family.Download.Success: False\r\n  'FCS.Family.Download.Success: True\r\n" +
            "    Jrn.AddInEvent \"AddInJournaling\"  , \"WpfWindow(,Load Autodesk Family).WpfChromiumWebBrowser(0,BrowserView).ElementClick(//*[@id=\"\"cont-disp-grid-Doors/Door-Double-Sliding\"\"]/div[1]/img,{\"\"screenX\"\":823\\,\"\"x\"\":1})\" \r\n");
        var text = journal.Read();
        Assert.Equal("21", JournalTail.Value(text, "FCS.Search.Count"));
        Assert.Equal("sliding door", JournalTail.Value(text, "FCS.Search.Query"));
        Assert.Equal("True", JournalTail.Value(text, "FCS.Family.Download.Success"));
        Assert.Equal("Doors/Door-Double-Sliding", JournalTail.ClickedFamily(text));

        Assert.False(JournalTail.CommandEnded(text));
        revit.Write("Jrn.Directive  _\r\n        \"IdleTimeTaskInvocation\"  , \"5.PostCommandTask\" , 0 _\r\n        , \"{}\" \r\n");
        Assert.False(JournalTail.CommandEnded(journal.Read())); // it starts
        revit.Write("Jrn.Directive  _\r\n        \"IdleTimeTaskInvocation\"  , \"5.PostCommandTask\" , 0 _\r\n        , \"end\" \r\n");
        Assert.True(JournalTail.CommandEnded(journal.Read()));

        journal.Skip();
        Assert.Equal(string.Empty, journal.Read());
        Assert.Null(JournalTail.ClickedFamily(string.Empty));
    }

    [Theory]
    [InlineData("sliding door", "Sliding Door", true)]
    [InlineData("sliding door", "slidi", false)] // someone else typed too
    [InlineData("sliding door", "", false)]
    [InlineData("sliding door", null, false)]
    [InlineData("Schiebetür", "Schiebet?r", true)] // the journal has no such letter
    [InlineData("障子", "??", true)]
    [InlineData("障子", "sliding door", false)] // the words of the last time
    [InlineData("障子", "", false)]
    public void SameWords_ComparesWhatTheJournalCanHold(string typed, string? logged, bool same) => Assert.Equal(same, JournalTail.SameWords(typed, logged));

    /// <summary>Two rows of results with a checkbox and a drawing in each, one of them chosen, and what else is grey on the page.</summary>
    private static Bitmap Page(double scale, List<Rectangle> tiles)
    {
        int S(double v) => (int)(v * scale);
        var page = new Bitmap(S(1440), S(759));
        using var g = Graphics.FromImage(page);
        g.Clear(Color.White);
        g.FillRectangle(Brushes.WhiteSmoke, 0, S(31), S(308), S(660));
        using var frame = new Pen(Color.FromArgb(217, 217, 217), S(2));
        using var chosen = new Pen(Color.FromArgb(150, 150, 150), S(2));
        g.DrawRectangle(frame, S(319), S(42), S(980), S(34)); // the search box
        g.DrawLine(frame, S(8), S(694), S(1430), S(694)); // above the buttons
        for (var i = 0; i < 13; i++)
        {
            var tile = new Rectangle(S(318 + ((i % 9) * 123.6)), S(123 + ((i / 9) * 146.5)), S(100), S(100));
            tiles.Add(tile);
            g.DrawRectangle(i == 4 ? chosen : frame, tile.X + (S(2) / 2), tile.Y + (S(2) / 2), tile.Width - S(2), tile.Height - S(2));
            g.DrawRectangle(Pens.Silver, tile.X + S(2), tile.Y + S(2), S(15), S(15));
            g.DrawRectangle(Pens.Black, tile.X + S(20), tile.Y + S(20), S(60), S(60));
            g.DrawString("Aluminum Sliding Door", SystemFonts.DefaultFont, Brushes.Black, tile.X, tile.Bottom + S(4));
        }

        return page;
    }
}
