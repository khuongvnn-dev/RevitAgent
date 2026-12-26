using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// Tees between runs that do not meet square (<see cref="MepSkew"/>). The places are connectors and pipes of tees in a real drainage model, in
/// millimetres: such a tee, taken from anywhere, must find back to where it stood, and no pipe may move for it.
/// </summary>
public class MepSkewTests
{
    private const double Mm = 1 / 304.8;

    private static readonly Vec Origin = new(0, 0, 0);
    private static readonly Vec Up = new(0, 0, 1);
    private static readonly Func<int?> Nobody = () => null;

    // Per run: the far end of the pipe and its end at the tee. The two of the main, then the branch.
    public static TheoryData<string, double[], double[], double> Joints => new()
    {
        { "stack on a main with 2 percent", [-11711.7, 10437.8, -2247.5], [-11711.7, 9234.5, -2222.5, -11711.7, 10327.6, -2245.2, -11711.7, 12131.9, -2282.8, -11711.7, 10580.7, -2250.5, -11711.7, 10437.8, -1740.7, -11711.7, 10437.8, -2104.6], 0.1 },
        { "45 degrees on a stack", [-21691, -1711.3, -2761.2], [-21691, -1711.3, -2563.2, -21691, -1711.3, -2659.3, -21691, -1711.3, -2944.8, -21691, -1711.3, -2839, -21691, -1325.8, -2375.6, -21691, -1639.3, -2689.1], 0.1 },
        { "45 degrees on a sloped main", [-19280.6, 9429.3, 17099.6], [-20012.3, 8697.6, 17110.4, -19490.8, 9219.1, 17102.7, -17931.1, 10778.8, 17079.7, -19136.9, 9573, 17097.5, -19280.6, 3673.5, 17159.6, -19280.6, 9132.1, 17102.7], 0.1 },
        { "75 degrees on a sloped main", [-17840.2, 11791, 17068.8], [-19083.9, 11468.1, 17082.2, -18030.6, 11741.6, 17070.8, -15576.3, 12378.7, 17044.4, -17643.5, 11842.1, 17066.7, -17840.2, 10998.3, 17077.1, -17840.2, 11587.8, 17070.9], 0.1 },
        { "a main that is not straight", [9461.5, 5289.6, 13258.8], [9902.8, 5290.3, 13258.8, 9604.4, 5290.3, 13258.8, 6836.6, 5322.6, 13258.8, 9359.9, 5290.3, 13258.8, 9461.5, 5290.3, 13784.2, 9461.5, 5290.3, 13401.7], 0.8 },
        { "a main that is not straight, short branch", [-3746.5, -2054.2, 9499.6], [-4035.5, -2055.2, 9499.6, -3848.1, -2055.2, 9499.6, -1500.6, -2033.3, 9499.6, -3603.6, -2052.9, 9499.6, -3746.5, -2054.2, 9720.2, -3746.5, -2054.2, 9642.5], 0.6 },
    };

    [Theory]
    [MemberData(nameof(Joints))]
    public void ATee_FindsBackToItsPlace_OnTheAxesOfItsPipes(string what, double[] at, double[] pipes, double kink)
    {
        var runs = Runs(pipes);
        foreach (var turned in new[] { 0.0, 0.02, 2.5, Math.PI })
        {
            var tee = runs.Select(r => Moved(r, turned)).ToList(); // its connectors look along the pipes, but at another place

            var seat = MepSkew.Seat(tee, runs, Points(at)[0]);

            Assert.True(seat != null, what);
            for (var i = 0; i < 3; i++)
            {
                Assert.True(seat.Points[i].To(runs[i].At) < 0.3 * Mm, what + ": connector " + i + " is " + (seat.Points[i].To(runs[i].At) / Mm) + " mm away");
            }

            Assert.True(seat.Kink < 0.1, what);
        }

        // The straight tee of the catalogue: of a main that is not straight one half stays off by the bend.
        var straight = Straight(runs);
        var laid = MepSkew.Seat(straight, runs, Points(at)[0])!;
        Assert.InRange(laid.Kink, 0, kink);
        Assert.All(laid.Points.Select((p, i) => (p - runs[i].At).Beside(runs[i].Away).Length), beside => Assert.True(beside < 1e-6));
        Assert.InRange(laid.Points[0].To(laid.Points[1]) - straight[0].At.To(straight[1].At), -1e-6, 1e-6);
    }

    [Fact]
    public void ASquareTeeOnASlope_SlidesAlongTheMain_AndIsOffTheBranchByTheSlope()
    {
        var runs = new[] { new MepAxis(Origin, new Vec(-1, 0, 0.0208)), new MepAxis(Origin, new Vec(1, 0, -0.0208)), new MepAxis(Origin, Up) };
        var tee = Square(101.6, 142.9, 142.9);

        var seat = MepSkew.Seat(tee, runs, Origin)!;

        Assert.Equal([0, 0, 1.19], seat.Kinks.Select(k => Math.Round(k, 2)));
        Assert.Equal(1.19, Math.Round(MepSkew.Off(runs), 2));
        Assert.All(seat.Points.Select((p, i) => p.Beside(runs[i].Away).Length), beside => Assert.True(beside < 1e-6)); // no pipe moves
        Assert.InRange(seat.Points[0].Length / Mm, 104.4, 104.7); // 143 mm x 2.08 %
    }

    [Theory]
    [InlineData(-1.19, 0)] // the angle turned the right way
    [InlineData(1.19, 2.38)] // and the wrong one
    public void WhetherTheFamilyTurnedTheBranchTheRightWay_IsMeasured(double turn, double kink)
    {
        var runs = new[] { new MepAxis(Origin, new Vec(-1, 0, 0.0208)), new MepAxis(Origin, new Vec(1, 0, -0.0208)), new MepAxis(Origin, Up) };
        var tee = Square(110.2, 142.9, 142.9, turn);

        Assert.Equal(kink, MepSkew.Seat(tee, runs, Origin)!.Kink, 1);
        Assert.Equal(2.38 - kink, MepSkew.Seat([tee[1], tee[0], tee[2]], runs, Origin)!.Kink, 1); // turned round it is the other way
    }

    [Fact]
    public void WithoutAnAngleInTheFamily_ABranchAt45Degrees_IsOffByAsMuch()
    {
        var runs = new[] { new MepAxis(Origin, Up), new MepAxis(Origin, -Up), new MepAxis(Origin, new Vec(0, 1, 1)) };
        Assert.InRange(MepSkew.Seat(Square(77.8, 77.8, 77.8), runs, Origin)?.Kink ?? 45, 20, 90);
    }

    // ---- the copies, and what a tee takes ----

    [Fact]
    public void TheCopies_AreSquare_AndKeepThePlaneOfTheBranch()
    {
        var (main, branch) = MepSkew.Copies([new(Origin, new Vec(0, 0, 1)), new(Origin, new Vec(0, 0, -1)), new(Origin, new Vec(3, 4, 5))]);
        Assert.True(main.To(Up) < 1e-9);
        Assert.True(branch.To(new Vec(0.6, 0.8, 0)) < 1e-9);
    }

    [Fact]
    public void WhatTheTeeTakes_IsCountedFromWhereTheAxesMeet()
    {
        Assert.Equal([101.6, 142.9, 142.9], MepSkew.Takes(Square(101.6, 142.9, 142.9)).Select(t => Math.Round(t / Mm, 1)));
        Assert.Equal([142.8, 197.8, 197.7], MepSkew.Takes(Square(142.8, 197.8, 197.7, 45)).Select(t => Math.Round(t / Mm, 1)));
    }

    // ---- which way round ----

    [Fact]
    public void NearASquare_TheLongSideIsDownstream_AtASteepAngleItIsUnderTheBranch()
    {
        IReadOnlyList<MepAxis> Branch(double angle) => [new(Origin, Up), new(Origin, -Up), new(Origin, new Vec(Math.Sin(angle * Math.PI / 180), 0, Math.Cos(angle * Math.PI / 180)))];
        Assert.Equal(1, MepSkew.Long(Branch(88.8), () => 1));
        Assert.Equal(1, MepSkew.Long(Branch(75.4), () => 1)); // the original has it below, where the water goes
        Assert.Null(MepSkew.Long(Branch(88.8), Nobody));
        Assert.Equal(0, MepSkew.Long(Branch(63), () => throw new InvalidOperationException())); // and here above
        Assert.Equal(0, MepSkew.Long(Branch(45), Nobody));
        Assert.Equal(1, MepSkew.Long(Branch(135), Nobody));
    }

    [Fact]
    public void AStraightTee_OnTheRightSide_IsTheBest_ThenASmallAngle_ThenTheOtherSide()
    {
        var runs = new[] { new MepAxis(Origin, new Vec(-1, 0, 0.0208)), new MepAxis(Origin, new Vec(1, 0, -0.0208)), new MepAxis(Origin, Up) };
        (string Name, MepSeat Seat, bool Right) Way(string name, double turn, bool right) => (name, MepSkew.Seat(Square(110.2, 142.9, 142.9, turn), runs, Origin)!, right);
        string? Best(bool kinks, params (string Name, MepSeat Seat, bool Right)[] ways) =>
            MepSkew.Best(ways.Select(w => Tuple.Create(w.Name, w.Seat, w.Right)), w => w.Item2, w => w.Item3, kinks)?.Item1;

        var (exact, bent, wrong, off) = (Way("exact", -1.19, true), Way("bent", 0, true), Way("wrong side", -1.19, false), Way("too far", 10, true));
        Assert.Equal("exact", Best(false, bent, wrong, exact));
        Assert.Null(Best(false, bent, wrong, off));
        Assert.Equal("bent", Best(true, off, wrong, bent));
        Assert.Equal("wrong side", Best(true, off, wrong));
        Assert.Null(Best(true, off));
    }

    // ---- when it is tried ----

    [Theory]
    [InlineData(88.8, 0, true)]
    [InlineData(45, 0, true)]
    [InlineData(90, 0.73, true)] // the branch is square, the main is not straight
    [InlineData(90, 0, false)]
    [InlineData(90, 0.02, false)]
    public void OnlyATeeThatIsNotSquare_IsMadeThisWay(double angle, double bend, bool applies)
    {
        MepEnd End(long id, Vec outward) => new(id, Origin, outward, MepProfile.Round(100 * Mm), isRun: true);
        var other = new Vec(-Math.Cos(bend * Math.PI / 180), Math.Sin(bend * Math.PI / 180), 0);
        MepEnd[] ends = [End(1, new Vec(1, 0, 0)), End(2, other), End(3, -Up)];

        Assert.Equal(applies, MepSkew.Applies(new MepJoint(MepFitting.Tee, Origin, ends, [], angle)));
        Assert.False(MepSkew.Applies(new MepJoint(MepFitting.Elbow, Origin, [ends[0], ends[2]], [], angle)));
    }

    [Fact]
    public void AMoveOfHalfAMillimetre_IsTheLimit()
    {
        Assert.Null(MepSkew.Moved(new Vec(0.4 * Mm, 0, 0), Origin));
        Assert.Equal(0.6 * Mm, MepSkew.Moved(new Vec(0.6 * Mm, 0, 0), Origin)!.Value, 6);
    }

    // ---- helpers ----

    private static List<Vec> Points(double[] mm) => mm.Chunk(3).Select(p => new Vec(p[0], p[1], p[2]) * Mm).ToList();

    private static List<MepAxis> Runs(double[] pipes) => Points(pipes).Chunk(2).Select(p => new MepAxis(p[1], p[0] - p[1])).ToList();

    /// <summary>A tee as a catalogue has it: the main along x with connector 0 at the left, the branch up, turned by an angle toward connector 1.</summary>
    private static MepAxis[] Square(double first, double second, double branch, double turn = 0)
    {
        var up = new Vec(Math.Sin(turn * Math.PI / 180), 0, Math.Cos(turn * Math.PI / 180));
        return [new(new Vec(-first * Mm, 0, 0), new Vec(-1, 0, 0)), new(new Vec(second * Mm, 0, 0), new Vec(1, 0, 0)), new(up * (branch * Mm), up)];
    }

    /// <summary>The tee that stood there with a straight main: its connectors 0 and 1 look away from each other.</summary>
    private static List<MepAxis> Straight(List<MepAxis> runs)
    {
        var main = (runs[0].At - runs[1].At).Unit;
        return [new(runs[0].At, main), new(runs[1].At, -main), runs[2]];
    }

    private static MepAxis Moved(MepAxis axis, double angle)
    {
        var about = new Vec(1, 2, -1).Unit;
        Vec Turn(Vec v) => (v * Math.Cos(angle)) + (about.Cross(v) * Math.Sin(angle)) + (about * (about.Dot(v) * (1 - Math.Cos(angle))));
        return new MepAxis(Turn(axis.At) + new Vec(3, -40, 7), Turn(axis.Away));
    }
}
