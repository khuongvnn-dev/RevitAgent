using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// Whether a fitting has room and to which side the branch of a tee bends (<see cref="MepFit"/>). The numbers are places of connectors in
/// millimetres from tees, reducers and runs of a real drainage and duct model.
/// </summary>
public class MepFitTests
{
    private const double Mm = 1 / 304.8;
    private const double Rest = 304.8 / 120; // the shortest run of Revit, in mm

    private static readonly MepUnits Units = new("mm");
    private static readonly Vec Up = new(0, 0, 1);
    private static readonly Vec Along = new(1, 0, 0);
    private static readonly Vec Origin = new(0, 0, 0);
    private static readonly Func<int?> Nothing = () => null; // what the network tells

    // ---- to which side a tee bends ----

    // Heights of the upper or lower connector of the riser, the other one, and the branch.
    [Theory]
    [InlineData(27499.2, 27740.4, 27650.0)]
    [InlineData(5347.3, 5229.3, 5300.0)]
    [InlineData(5300.3, 5075.3, 5200.0)]
    [InlineData(2916.8, 2761.8, 2850.0)]
    [InlineData(8147.3, 8029.3, 8100.0)]
    [InlineData(17497.3, 17379.3, 17450.0)]
    [InlineData(17225.3, 17450.3, 17350.0)]
    [InlineData(17300.3, 17075.3, 17200.0)]
    [InlineData(5075.3, 5300.3, 5200.0)]
    [InlineData(27750.3, 27525.3, 27650.0)]
    [InlineData(25550.3, 25325.3, 25450.0)]
    [InlineData(25357.9, 25527.7, 25450.0)]
    [InlineData(29787.3, 29689.3, 29750.0)]
    [InlineData(20159.0, 20301.0, 20250.0)]
    [InlineData(5171.5, 4872.0, 5050.0)]
    [InlineData(3345.0, 3665.0, 3550.0)]
    public void TheTeesOfRealDrains_BendDown_AndSoDoesTheRule(double first, double second, double branch)
    {
        double[] takes = [Math.Abs(first - branch) * Mm, Math.Abs(second - branch) * Mm, 100 * Mm];
        var into = new Vec(0, 0, first - branch);

        Assert.Equal(MepFit.Bends(takes), MepFit.Side(new Vec(0, 0, branch * Mm), into, null, Nothing, null));
        Assert.False(MepFit.Turned(takes, [10, 10], Rest * Mm, MepFit.Side(Origin, into, null, Nothing, null))); // as it is, it is right
        Assert.True(MepFit.Turned([takes[1], takes[0], takes[2]], [10, 10], Rest * Mm, MepFit.Side(Origin, into, null, Nothing, null))); // mirrored, as Revit made half of them
    }

    [Fact]
    public void ALevelMain_TellsNothing_UntilTheCallerOrTheSystemDoes()
    {
        double[] takes = [37.3 * Mm, 60.7 * Mm, 60.7 * Mm]; // the branch bends to run 1, the original to run 0
        Assert.Equal(1, MepFit.Bends(takes));
        Assert.Null(MepFit.Side(Origin, Along, null, Nothing, null));
        Assert.False(MepFit.Turned(takes, [10, 10], Rest * Mm, null)); // Revit's choice stays

        Assert.Equal(0, MepFit.Side(Origin, Along, new Vec(3, 5, 0), Nothing, null));
        Assert.Equal(1, MepFit.Side(Origin, Along, new Vec(-3, 5, 0), Nothing, null));
        Assert.True(MepFit.Turned(takes, [10, 10], Rest * Mm, 0));
        Assert.False(MepFit.Turned(takes, [10, 10], Rest * Mm, 1));

        Assert.Equal(0, MepFit.Side(Origin, Along, null, Nothing, new Vec(2, 0, 0)));
        Assert.Equal(1, MepFit.Side(Origin, Along, null, Nothing, new Vec(-2, 0, 0)));
        Assert.Null(MepFit.Side(Origin, Along, null, Nothing, new Vec(0, 2, 0))); // the flow of something else
    }

    [Fact]
    public void TheCallerComesFirst_ThenTheFall_ThenTheNetwork_ThenTheSystem()
    {
        var falling = new Vec(1, 0, -0.01); // 1 percent down into run 0
        Assert.Equal(0, MepFit.Side(Origin, falling, null, Nothing, null));
        Assert.Equal(1, MepFit.Side(Origin, -falling, null, Nothing, null));
        Assert.Equal(0, MepFit.Side(Origin, falling, null, Nothing, new Vec(-1, 0, 0)));
        Assert.Equal(1, MepFit.Side(Origin, falling, new Vec(-1, 0, 0), Nothing, new Vec(1, 0, 0)));
        Assert.Null(MepFit.Side(Origin, new Vec(1, 0, -0.001), null, Nothing, null)); // 0.1 percent: not a fall that anybody drew
    }

    [Fact]
    public void TheNetworkIsAsked_OnlyForALevelMain()
    {
        Assert.Equal(1, MepFit.Side(Origin, Along, null, () => 1, new Vec(1, 0, 0)));
        Assert.Equal(0, MepFit.Side(Origin, new Vec(1, 0, -0.01), null, () => throw new InvalidOperationException(), null));
        Assert.Equal(0, MepFit.Side(Origin, Along, new Vec(1, 0, 0), () => throw new InvalidOperationException(), null));
    }

    [Fact]
    public void ABranchThatIsFed_BendsToWhereTheFlowComesFrom()
    {
        var main = new Vec(1, 0, 0);
        var away = new Vec(0, 1, 0);
        Assert.Equal(1, MepFit.Flow(main, new Vec(0, -1, 0), away)!.Value.X); // a drain: the branch flows into the main
        Assert.Equal(-1, MepFit.Flow(main, new Vec(0, 1, 0), away)!.Value.X); // a supply
        Assert.Equal(1, MepFit.Flow(main, null, away)!.Value.X);
        Assert.Null(MepFit.Flow(null, new Vec(0, 1, 0), away));
    }

    [Fact]
    public void OnlyASquareTeeWithAMainOfOneSize_HasTwoWays()
    {
        var (large, small) = (MepProfile.Round(100 * Mm), MepProfile.Round(80 * Mm));
        Assert.True(MepFit.Reversible("tee", 90, large, large));
        Assert.True(MepFit.Reversible("tee", 89.4, large, large)); // a vertical branch on a main with 1 percent
        Assert.False(MepFit.Reversible("tee", 45, large, large));
        Assert.False(MepFit.Reversible("tee", 90, large, small));
        Assert.False(MepFit.Reversible("cross", 90, large, large));
        Assert.Null(MepFit.Bends([51 * Mm, 49.5 * Mm, 47.8 * Mm])); // alike but for rounding
        Assert.Null(MepFit.Bends([10 * Mm, 90 * Mm]));
    }

    [Fact]
    public void APointBesideTheTee_SaysNothingAboutTheSide()
    {
        Assert.True(MepFit.Beside(Origin, Along, new Vec(0.02, 9, 0)));
        Assert.False(MepFit.Beside(Origin, Along, new Vec(-0.2, 9, 0)));
        Assert.True(MepFit.Beside(Origin, Up, new Vec(4, 4, 0)));
    }

    // ---- room ----

    // Per tee: what the fitting of the original takes of both ends of the main and of the branch, and what it left of the three runs.
    [Theory]
    [InlineData(66.8, 88.2, 88.2, 156.2, 3267.4, 6.5)]
    [InlineData(47.3, 70.7, 70.7, 141.9, 599.8, 22.4)]
    [InlineData(124.7, 100.3, 124.7, 1063.3, 3358.8, 39.3)]
    [InlineData(100.3, 124.7, 124.7, 1791.7, 375.7, 43.2)]
    [InlineData(70.7, 47.3, 70.7, 53.9, 90.5, 10.8)]
    [InlineData(70.7, 47.3, 70.7, 53.9, 168.3, 10.8)]
    public void TheFittingOfTheOriginal_FitsBetweenShortRuns_ALongerOneIsRefusedBeforeRevitIsAsked(double a, double b, double c, double leftA, double leftB, double leftC)
    {
        double[] lengths = [(a + leftA) * Mm, (b + leftB) * Mm, (c + leftC) * Mm];
        Assert.Null(MepFit.Short("tee", [1, 2, 3], lengths, [a * Mm, b * Mm, c * Mm], Rest * Mm, Units));

        var longer = c + leftC + 1; // the bend of a longer family goes past the end of the short branch
        Assert.Equal($"run 3 is {Text(c + leftC)} mm long up to the meeting point and the tee takes {Text(longer)} mm of it",
            MepFit.Short("tee", [1, 2, 3], lengths, [a * Mm, b * Mm, longer * Mm], Rest * Mm, Units));
        Assert.NotNull(MepFit.Short("tee", [1, 2, 3], lengths, [a * Mm, b * Mm, (c + leftC - 1) * Mm], Rest * Mm, Units)); // 1 mm is no run
    }

    [Fact]
    public void WhenNothingTellsTheSide_TheWayThatFitsIsTaken()
    {
        double[] takes = [124.7 * Mm, 100.3 * Mm, 124.7 * Mm];
        double[] lengths = [110.9 * Mm, 526 * Mm, 990 * Mm]; // 10.6 mm of the first run were left in the original
        Assert.True(MepFit.Turned(takes, lengths, Rest * Mm, null));
        Assert.False(MepFit.Turned(takes, lengths, Rest * Mm, 0)); // it must bend to the short run: then it does not fit
        Assert.False(MepFit.Turned(takes, [101 * Mm, 101 * Mm], Rest * Mm, null)); // no way fits
    }

    // Reducers between short runs: far end of the larger run, its end, the end of the smaller one, its far end; Revit takes all of it from the larger run.
    [Theory]
    [InlineData(16954.0, 16968.3, 17010.3, 17287.4)]
    [InlineData(16576.0, 16612.1, 16705.4, 16720.1)]
    [InlineData(17297.5, 17379.3, 17500.0, 17530.2)]
    public void AReducerBetweenShortRuns_GetsTheMeetingPointFromWhichBothRunsEndWhereTheyDid(double far, double end, double other, double otherFar)
    {
        var length = other - end;
        Assert.Equal(length, MepInline.Slide(end, end - length, end, far, otherFar, Rest)!.Value, 6);
        Assert.Equal(0, MepInline.Slide(end, end, end + length, far, otherFar, Rest)!.Value, 6); // the same place when it takes all from the smaller one
        Assert.Null(MepInline.Slide(end, end - (otherFar - far), end, far, otherFar, Rest)); // longer than both runs and the gap
    }

    // ---- what the notes say ----

    [Fact]
    public void TeesWhoseSideNothingDecided_AreListedOnce_WithTheRunTheyBendTo()
    {
        Assert.Null(MepFit.NoReason([]));
        var note = MepFit.NoReason([(11, 5), (12, 7)])!;
        Assert.StartsWith("side chosen without a reason for 2 tee(s): the branch of 11 bends to run 5, 12 bends to run 7. ", note);
        Assert.Contains("again with toward: the id of the run on the other side", note);
        Assert.Contains("(+10 more)", MepFit.NoReason(Enumerable.Range(1, 60).Select(i => ((long)i, 100L + i)).ToList()));
    }

    [Fact]
    public void ATeeThatRevitMadeLongerThanItIs_IsTold_WithTheRunOnThatSide()
    {
        double[] takes = [70.7 * Mm, 47.3 * Mm, 70.7 * Mm];
        Assert.Equal("the tee is 20.2 mm longer toward run 1 than the same one between long runs: Revit changed its length instead of the end of the run.",
            MepFit.Stretched("tee", [1, 2, 3], [90.9 * Mm, 47.3 * Mm, 70.7 * Mm], takes, false, Units));
        Assert.Null(MepFit.Stretched("tee", [1, 2, 3], [71.2 * Mm, 47.3 * Mm, 70.7 * Mm], takes, false, Units));

        // A reducer may lie anywhere between its runs: only its whole length counts.
        Assert.Null(MepFit.Stretched("transition", [1, 2], [20 * Mm, 22 * Mm], [42 * Mm, 0], true, Units));
        Assert.Equal("the transition is 5 mm shorter than the same one between long runs: Revit changed its length.", MepFit.Stretched("transition", [1, 2], [37 * Mm, 0], [42 * Mm, 0], true, Units));
    }

    private static string Text(double mm) => Math.Round(mm, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
