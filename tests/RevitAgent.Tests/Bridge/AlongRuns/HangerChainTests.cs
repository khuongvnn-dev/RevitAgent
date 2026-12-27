using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>Short pieces between fittings, each too short for a hanger by the rule: together they may be longer than the spacing. Lengths in mm.</summary>
public class HangerChainTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y, double z = 0) => new(x * Mm, y * Mm, z * Mm);

    /// <summary>A staircase of pieces with 50 mm for each elbow; piece n has the number n + 1.</summary>
    private static List<HangerLine> Stairs(params double[] lengths)
    {
        var runs = new List<HangerRun>();
        var (x, y) = (0.0, 0.0);
        for (var i = 0; i < lengths.Length; i++)
        {
            var (dx, dy) = i % 2 == 0 ? (1, 0) : (0, 1);
            var to = (X: x + (dx * lengths[i]), Y: y + (dy * lengths[i]));
            runs.Add(new HangerRun(i + 1, 1, new RunBody(P(x, y), P(to.X, to.Y), true, 60 * Mm, 0), 50 * Mm));
            (x, y) = i % 2 == 0 ? (to.X, to.Y + 50) : (to.X + 50, to.Y);
        }

        return HangerLine.Of(runs, Next);
    }

    private static bool Next(long a, long b) => Math.Abs(a - b) <= 1;

    [Fact]
    public void AStaircaseOfShortPieces_IsOneChain_WithItsFittings_AndHangsAtItsLongestPiece()
    {
        var chain = Assert.Single(HangerChain.Of(Stairs(250, 180, 280, 200, 250), Next));
        Assert.Equal(5, chain.Lines.Count);
        Assert.Equal(1160 + 200, chain.Length / Mm, 3);
        Assert.Equal(3, chain.Holder!.Pieces[0].Id);
        Assert.Equal(140, chain.At / Mm, 3);
        Assert.Equal(P(0, 0).DistanceTo(P(880, 480)), chain.Ends.From.DistanceTo(chain.Ends.To), 9);
    }

    [Theory] // counted from the hanger before the chain, 300 away, to the one behind it
    [InlineData(2000, false, false)]
    [InlineData(1960, false, false)]
    [InlineData(1900, true, false)]
    [InlineData(1000, true, false)]
    [InlineData(970, true, true)]
    public void OnlyAChainLongerThanTheSpacing_NeedsAHanger(double spacing, bool one, bool more)
    {
        var chain = Assert.Single(HangerChain.Of(Stairs(250, 180, 280, 200, 250), Next));
        Assert.Equal((one, more), (chain.NeedsHanger(spacing * Mm, 300 * Mm), chain.NeedsMore(spacing * Mm, 300 * Mm)));
    }

    [Fact]
    public void PiecesThatAreNotJoined_AreChainsOfTheirOwn()
    {
        var chains = HangerChain.Of(Stairs(250, 180, 280), (a, b) => a == b || (a + b == 3));
        Assert.Equal([2, 1], chains.Select(c => c.Lines.Count));
        Assert.Equal(480, chains[0].Length / Mm, 3);
    }

    [Fact]
    public void AHangerKeepsOutOfHosts_AndAChainWithoutAFreePart_HasNoPlace()
    {
        var lines = Stairs(250, 280);
        lines[1].Block(0, 200 * Mm); // a wall
        var chain = Assert.Single(HangerChain.Of(lines, Next));
        Assert.Equal((1L, 125.0), (chain.Holder!.Pieces[0].Id, Math.Round(chain.At / Mm, 3)));

        lines[0].Block(-10 * Mm, 260 * Mm);
        lines[1].Block(0, 240 * Mm);
        Assert.Null(Assert.Single(HangerChain.Of(lines, Next)).Holder); // 40 mm are left
    }

    [Fact]
    public void ABranchBetweenTheEndsOfALine_CountsWithItsOwnLengthOnly()
    {
        var lines = HangerLine.Of(
            [new HangerRun(1, 1, new RunBody(P(0, 0), P(280, 0), true, 60 * Mm, 0), 50 * Mm), new HangerRun(2, 2, new RunBody(P(140, 40), P(140, 240), true, 60 * Mm, 0), 50 * Mm)], Next);
        Assert.Equal(280 + 200 + 40, Assert.Single(HangerChain.Of(lines, Next)).Length / Mm, 3);
    }

    [Fact]
    public void AChainGoesThroughAFitting_AndEndsAtEquipment()
    {
        var graph = new RunGraph();
        graph.Add(10);
        graph.Add(20, ends: true);
        graph.Connect(1, 10, P(1, 0), P(-1, 0));
        graph.Connect(2, 10, P(0, 1), P(0, -1));
        graph.Connect(2, 20, P(0, -1), P(0, 1));
        graph.Connect(3, 20, P(0, 1), P(0, -1));
        Assert.True(graph.AreJoined(1, 2));
        Assert.True(graph.AreNeighbours(2, 3));
        Assert.False(graph.AreJoined(2, 3));
        Assert.False(graph.AreJoined(1, 3));
    }
}
