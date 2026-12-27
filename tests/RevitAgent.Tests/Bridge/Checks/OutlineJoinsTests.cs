using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Which ends of new outline walls are joined: only where the join draws nothing along, now or when a wall there changes, and only while there is time.</summary>
public class OutlineJoinsTests
{
    private const double Mm = 1 / 304.8;
    private const string Moved = "an outline moved";

    private static double[] At(double x, double y) => [x * Mm, y * Mm];

    /// <summary>A gable of 365 mm that runs along +y at x = 182.5 ends at y, where a strip of 175 mm runs along +x with its middle line at y = 5912.5.</summary>
    private static bool Draws(double y, double stripFrom = 182.5) =>
        OutlineJoins.Draws(At(182.5, y), [0, 1], 365 * Mm, (At(stripFrom, 5912.5), At(9635, 5912.5), 175 * Mm));

    [Theory]
    [InlineData(6000, true)] // over the whole thickness of the strip: a later change of the strip drew this end to 5912.5 in Revit
    [InlineData(5825, true)] // at its face
    [InlineData(5912.5, false)] // on its middle line: the join has nothing to draw
    [InlineData(5912.9, false)] // less than the tolerance
    [InlineData(5700, false)] // the strip is not reached
    public void Draws_AtAStrip_OnlyWhenTheEndIsNotOnItsMiddleLine(double y, bool expected)
    {
        Assert.Equal(expected, Draws(y));
        Assert.Equal(expected, Draws(y, stripFrom: 365)); // before Revit has drawn the strip to the middle of the gable
        Assert.False(Draws(y, stripFrom: 400)); // it does not touch the gable
    }

    [Fact]
    public void Draws_ByAWallInTheSameDirection_Never()
    {
        Assert.False(OutlineJoins.Draws(At(182.5, 6000), [0, 1], 365 * Mm, (At(182.5, 6000), At(182.5, 9000), 365 * Mm)));
        Assert.False(OutlineJoins.Draws(At(182.5, 6000), [0, 1], 365 * Mm, (At(400, 0), At(400, 9000), 100 * Mm)));
    }

    [Fact]
    public void Draws_AtASlantedWall_CountsAlongTheOwnWall()
    {
        var slanted = (At(-1000, 5000), At(1000, 7000), 200 * Mm);
        Assert.False(OutlineJoins.Draws(At(0, 6000), [0, 1], 365 * Mm, slanted));
        Assert.True(OutlineJoins.Draws(At(0, 6100), [0, 1], 365 * Mm, slanted));
    }

    [Fact]
    public void Try_WhenAllStayTogether_JoinsThemInOneStep()
    {
        var trials = new List<string>();
        Assert.Empty(Try(["A", "B"], trials, (_, _) => null));
        Assert.Equal(["AB must keep AB"], trials);
    }

    [Fact]
    public void Try_WhenTheNextWallDrawsAnEarlierOneAlong_LeavesTheNextOneFree()
    {
        // A and B meet in a corner. Alone each of them stays, because the end of the other one is still barred; together B draws A along.
        var trials = new List<string>();
        var together = new HashSet<string>();
        var free = Try(["A", "B", "C"], trials, (next, stay) =>
        {
            var joined = together.Concat(next).ToHashSet();
            if (joined.Contains("A") && joined.Contains("B") && stay.Contains("A"))
            {
                return Moved;
            }

            together = joined;
            return null;
        });
        Assert.Equal([("B", Moved)], free);
        Assert.Equal(["ABC must keep ABC", "A must keep A", "B must keep AB", "C must keep AC"], trials);
        Assert.Equal(["A", "C"], together.Order());
    }

    [Fact]
    public void Try_WhenTheTimeIsOver_LeavesTheRestFreeAndSaysSo()
    {
        var now = 0.0;
        var trials = new List<string>();
        var free = Try(["A", "B", "C"], trials, (next, _) =>
        {
            now += 80;
            return next.Count > 1 ? Moved : null;
        }, new CheckClock(200, () => now)); // 80 s for all at once, 160 with A, 240 with B
        Assert.Equal(3, trials.Count);
        var (wall, why) = Assert.Single(free);
        Assert.Equal("C", wall);
        Assert.Contains("no time left", why);
        Assert.Contains("do not repeat the call", why);

        trials.Clear();
        Assert.Equal(["A", "B"], Try(["A", "B"], trials, (_, _) => null, new CheckClock(200, () => 200)).Select(f => f.Wall));
        Assert.Empty(trials);
    }

    [Fact]
    public void Try_WhenAWallIsBarred_DoesNotEvenTryIt_AndTellsWhatRevitSaidOfTheOthers()
    {
        var trials = new List<string>();
        var free = OutlineJoins.Try(["A", "B"], w => w == "A" ? OutlineJoins.Moves("12") : null, Record(trials, (_, _) => "Revit refused it: no"), new CheckClock(200, () => 0));
        Assert.Equal(["B must keep B"], trials);
        Assert.Equal(["A", "B"], free.Select(f => f.Wall));
        Assert.Contains("the walls that stand there (12)", free[0].Why);
        Assert.Equal("Revit refused it: no", free[1].Why);
    }

    private static List<(string Wall, string Why)> Try(string[] walls, List<string> trials, Func<IReadOnlyList<string>, IReadOnlyList<string>, string?> join, CheckClock? clock = null) =>
        OutlineJoins.Try(walls, _ => null, Record(trials, join), clock ?? new CheckClock(200, () => 0));

    private static Func<IReadOnlyList<string>, IReadOnlyList<string>, string?> Record(List<string> trials, Func<IReadOnlyList<string>, IReadOnlyList<string>, string?> join) => (next, stay) =>
    {
        trials.Add(string.Concat(next) + " must keep " + string.Concat(stay));
        return join(next, stay);
    };
}
