using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>Whether a new fitting has the sizes of what it is joined to, and in which other order its ends go to Revit when not (<see cref="MepTurn"/>).</summary>
public class MepTurnTests
{
    private const double Mm = 1 / 304.8;
    private static readonly MepUnits Units = new("mm");
    private static readonly P3 X = new(1, 0, 0);
    private static readonly P3 Y = new(0, 1, 0);
    private static readonly P3 At = new(2, 3, 4);

    private static MepProfile Round(double size) => MepProfile.Round(size * Mm);

    private static MepProfile Duct(double width, double height) => MepProfile.Rectangular(width * Mm, height * Mm);

    private static JointEnd Pipe(double size, P3 outwards) => new("round", size * Mm, 0, At, outwards, Y, isPipe: true);

    private static JointEnd Flat(string shape, double width, double height, P3 outwards) => new(shape, width * Mm, height * Mm, At, outwards, Y);

    private static List<string> Orders(string fitting, params MepProfile[] sizes) => MepTurn.Orders(fitting, sizes, runs: true).Select(o => string.Concat(o)).ToList();

    // ---- the order of the ends ----

    [Fact]
    public void AReducingTee_IsTriedBothWaysRound_AndOneWithAMainOfOneSizeOnlyAsItIs()
    {
        Assert.Equal(["012", "102"], Orders("tee", Round(25), Round(20), Round(15)));
        Assert.Equal(["012"], Orders("tee", Round(25), Round(25), Round(15)));
        Assert.Equal(["012", "102"], Orders("tee", Duct(400, 200), Duct(300, 200), Duct(200, 200)));
        Assert.Equal(["012"], Orders("tee", Duct(400, 200), Duct(400, 200), Duct(200, 200)));
        Assert.Equal(["012", "102"], Orders("tee", new MepProfile("oval", 400 * Mm, 200 * Mm), new MepProfile("oval", 300 * Mm, 200 * Mm), Round(100)));
    }

    [Fact]
    public void ACross_IsTriedInEveryOrderThatBringsOtherSizesToItsPlaces()
    {
        Assert.Equal(["0123"], Orders("cross", Round(50), Round(50), Round(50), Round(50)));
        Assert.Equal(["0123", "2301"], Orders("cross", Round(50), Round(50), Round(25), Round(25)));
        Assert.Equal(["0123", "1023", "2301", "2310"], Orders("cross", Round(50), Round(40), Round(25), Round(25)));
        Assert.Equal(8, Orders("cross", Round(50), Round(40), Round(25), Round(20)).Count);
    }

    [Fact]
    public void AReducer_IsTurnedOnlyBetweenTwoRuns_AndNothingElseIs()
    {
        Assert.Equal(["01", "10"], Orders("transition", Round(50), Round(25)));
        Assert.Equal([0, 1], Assert.Single(MepTurn.Orders("transition", [Round(50), Round(25)], runs: false))); // Revit wants a run first
        Assert.Equal(["01"], Orders("elbow", Round(50), Round(25)));
        Assert.Equal(["0"], Orders("takeoff", Round(25)));
        Assert.Equal(["01"], Orders("union", Round(25), Round(25)));
        Assert.Equal(["01"], Orders("connection", Round(25), Round(25.4)));
    }

    [Fact]
    public void ATeeThatIsMadeAlready_IsLaidOnItsRunsOnlyWhereItsSizesFit()
    {
        MepProfile[] runs = [Round(25), Round(20), Round(15)];
        Assert.Equal("012", Ways([Round(25), Round(20), Round(15)], runs));
        Assert.Equal("102", Ways([Round(20), Round(25), Round(15)], runs)); // the wrong way round
        Assert.Equal("012", Ways([Round(25), Round(25), Round(15)], runs)); // fits in none
        Assert.Equal("012 102", Ways([Round(25), Round(25), Round(15)], [Round(25), Round(25), Round(15)]));
        Assert.Equal("012 102", Ways([Round(32), Round(32), Round(15)], [Round(25), Round(25), Round(15)])); // as before: the flow decides
        Assert.Equal("012", Ways([Round(25.4), Round(19.05), Round(12.7)], runs)); // inch sizes of the same nominal ones

        static string Ways(MepProfile[] tee, MepProfile[] runs) => string.Join(' ', MepTurn.Ways(tee, runs).Select(o => string.Concat(o)));
    }

    // ---- what does not fit ----

    [Fact]
    public void AMisfit_NamesTheEndAndTheRun()
    {
        (long, JointEnd, JointEnd)[] turned = [(7, Pipe(25, X), Pipe(20, X * -1)), (8, Pipe(20, X), Pipe(25, X * -1)), (9, Pipe(15, X), Pipe(15, X * -1))];
        Assert.Equal("its end of 25 mm is at 7, which has 20 mm; its end of 20 mm is at 8, which has 25 mm", MepTurn.Misfit(turned, Units));
        Assert.Null(MepTurn.Misfit([turned[2]], Units));
        Assert.Contains("300 x 200 mm is at 7, which has 200 x 200 mm", MepTurn.Misfit([(7, Flat("rectangular", 300, 200, X), Flat("rectangular", 200, 200, X * -1))], Units));
        Assert.Contains("300 x 200 mm oval is at 7, which has 300 x 200 mm", MepTurn.Misfit([(7, Flat("oval", 300, 200, X), Flat("rectangular", 300, 200, X * -1))], Units));
    }

    [Fact]
    public void ASmallAngle_IsNoReasonToTurnAFitting_ButItIsTold()
    {
        var leaning = new P3(-1, Math.Tan(2 * Math.PI / 180), 0).Unit();
        Assert.Null(MepTurn.Misfit([(7, Pipe(25, X), Pipe(25, leaning))], Units));
        var differs = Assert.Single(Differs(Pipe(25, X), Pipe(25, leaning)));
        Assert.Equal(("direction at the joint with 7", 2.0, "degrees"), (differs["what"], differs["got"], differs["unit"]));
    }

    [Fact]
    public void TheReadBack_SaysWhatModelCheckJointsFinds()
    {
        (JointEnd, JointEnd)[] pairs =
        [
            (Pipe(25, X), Pipe(25, X * -1)), (Pipe(25, X), Pipe(20, X * -1)), (Pipe(50.8, X), Pipe(50, X * -1)), (Flat("rectangular", 300, 200, X), Flat("rectangular", 200, 300, X * -1)),
            (Flat("oval", 300, 200, X), Flat("rectangular", 300, 200, X * -1)), (Pipe(25, X), Pipe(25, Y)), (Pipe(25, X), new JointEnd("round", 25 * Mm, 0, At + (Y * (5 * Mm)), X * -1, Y, true)),
        ];
        Assert.All(pairs, p => Assert.Equal(Joints.Differences(p.Item1, p.Item2).Select(d => d.What), Differs(p.Item1, p.Item2).Select(d => ((string)d["what"]!).Split(' ')[0])));

        var size = Assert.Single(Differs(Pipe(25, X), Pipe(20, X * -1)));
        Assert.Equal(("size at the joint with 7", "20 mm", "25 mm"), (size["what"], size["asked"], size["got"]));
        Assert.Contains("wrong way round", (string)size["because"]!);
    }

    [Fact]
    public void AJointThatFits_CountsAsCompared()
    {
        var check = new Comparison("mm");
        MepTurn.Compare(check, 7, Pipe(25, X), Pipe(25, X * -1), Units);
        Assert.Equal((1, 0), (check.Count, check.Differs.Count));
    }

    private static List<WireObject> Differs(JointEnd own, JointEnd its)
    {
        var check = new Comparison("mm");
        MepTurn.Compare(check, 7, own, its, Units);
        return check.Differs;
    }
}
