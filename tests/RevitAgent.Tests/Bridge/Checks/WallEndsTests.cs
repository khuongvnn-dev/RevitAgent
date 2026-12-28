using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>The ends of a new wall beside what was asked: what a join at a corner does to its location line is no difference.</summary>
public class WallEndsTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y) => new(x * Mm, y * Mm, 0);

    /// <summary>A wall asked from (0, 75) to (8000, 75).</summary>
    private static (double Moved, Comparison Check) Ends(P3 start, P3 end, double giveStart = 150, double giveEnd = 150)
    {
        var check = new Comparison("mm");
        return (DesignLine.Ends(check, P(0, 75), P(8000, 75), start, end, giveStart * Mm, giveEnd * Mm, i => "joined " + i) / Mm, check);
    }

    private static string[] What(Comparison check) => [.. check.Differs.Select(d => (string)d["what"]!)];

    [Fact]
    public void TrimmedOrExtendedAtBothCorners_IsAsAsked()
    {
        var (moved, check) = Ends(P(75, 75), P(7925, 75));
        Assert.Empty(check.Differs);
        Assert.Equal(75, moved, 6);

        (moved, check) = Ends(P(-150, 75), P(8000, 75));
        Assert.Empty(check.Differs);
        Assert.Equal(150, moved, 6);
    }

    [Fact]
    public void AsAsked_NothingMoved()
    {
        var (moved, check) = Ends(P(0, 75), P(8000, 75), 0, 0);
        Assert.Empty(check.Differs);
        Assert.Equal(0, moved, 6);
    }

    [Fact]
    public void FartherThanTheJoinedWallIsThick_OrWithoutAJoin_IsADifference()
    {
        var (moved, check) = Ends(P(151, 75), P(7925, 75));
        Assert.Equal(["start", "length"], What(check));
        Assert.Equal("joined 0", check.Differs[0]["because"]);
        Assert.Equal(7849.0, check.Differs[1]["got"]); // the trimmed end counts as asked, the other one as it is
        Assert.Equal(75, moved, 6);

        Assert.Equal(["end", "length"], What(Ends(P(75, 75), P(7925, 75), giveEnd: 0).Check));
    }

    [Fact]
    public void BesideTheLine_IsADifference_ToldAsItIs()
    {
        var (_, check) = Ends(P(75, 95), P(7925, 75));
        Assert.Equal(["start", "length"], What(check));
        Assert.Equal([75.0, 95.0], (IEnumerable<object?>)check.Differs[0]["got"]!);
    }
}
