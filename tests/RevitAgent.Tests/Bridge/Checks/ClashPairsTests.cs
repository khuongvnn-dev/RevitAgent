using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

public class ClashPairsTests
{
    [Theory]
    [InlineData(5, 0, 0, 0, false, "No two boxes came near each other")]
    [InlineData(5, 5, 7, 0, true, "only touches its own host")] // the doors of a storey and their walls
    [InlineData(5, 2, 7, 0, false, "The 7 pairs that come near each other are all connected, joined or hosted")]
    [InlineData(5, 5, 9, 2, false, null)]
    public void WithoutATestedPair_TheAnswerSaysWhy(int scope, int hosted, int near, int tested, bool nothing, string? note)
    {
        var (none, told) = ClashPairs.Judge(scope, hosted, near, tested);
        Assert.Equal(nothing, none);
        if (note is null)
        {
            Assert.Null(told);
        }
        else
        {
            Assert.Contains(note, told, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void APipeThroughAWall_IsNotCalledFarFromEverything()
    {
        var (_, told) = ClashPairs.Judge(scope: 1, hosted: 0, near: 0, tested: 0, ways: 1);
        Assert.Contains("the check penetrations", told, StringComparison.Ordinal);
        Assert.DoesNotContain("No two boxes", told, StringComparison.Ordinal);
        Assert.Null(ClashPairs.Judge(scope: 1, hosted: 0, near: 2, tested: 2, ways: 1).Note);
    }
}
