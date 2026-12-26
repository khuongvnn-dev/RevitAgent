using RevitAgent.Contracts.Bridge.Mep;
using System.Globalization;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// Joints of a sample model of Revit whose fittings were deleted and made again (positions in mm, tolerance 600 as in that trial): short
/// ducts between two elbows, eccentric transitions, reducers beside a stub that is shorter than they are.
/// </summary>
public class MepJointsSampleTests
{
    private const double Mm = 1 / 304.8; // feet
    private static readonly MepUnits Units = new("mm");

    [Theory] // the second or the first duct is 3 to 146 mm long, less than the half diameter that may be cut off an end
    [InlineData("250: 9232.363 6113.108 7973.223 > 9335.916 6113.108 8076.777", "250: 9534 6113.108 8150 > 9512.693 6113.108 8150", 45)]
    [InlineData("250: 4440.544 3150 7895 > 4232.651 3150 7895", "250: 4055.874 3150 7968.223 > 4047.321 3150 7976.777", 45)]
    [InlineData("250: 2402.291 2040 8223.747 > 2404.783 2040 8226.254", "250: 2130 2040 8150 > 2224.992 2040 8150", 45.2)]
    [InlineData("250: 21425 2100 8226.777 > 21421.447 2100 8223.223", "250: 21601.777 2100 8300 > 25723.529 2100 8300", 45)]
    [InlineData("250: 2465.05 6113.108 8052.719 > 3100.907 6113.108 8147.281", "250: 3140.5 6113.108 8150 > 3137.681 6113.108 8150", 8.5)]
    public void AShortDuctBetweenTwoElbows_GetsAnElbow_NotATee(string first, string second, double angle)
    {
        foreach (var parts in new[] { new[] { Part(1, first), Part(2, second) }, [Part(2, second), Part(1, first)] })
        {
            var joint = Single(parts);
            Assert.Equal("elbow", joint.Fitting);
            Assert.Equal(angle, joint.Angle, 1);
            Assert.Empty(joint.Through);
            Assert.Equal(2, joint.Ends.Select(e => e.Element).Distinct().Count());
        }
    }

    [Fact]
    public void AnElbow_IsOfTheTwoEndsThatLookAtTheCorner()
    {
        var joint = Single([Part(1, "250: 9232.363 6113.108 7973.223 > 9335.916 6113.108 8076.777"), Part(2, "250: 9534 6113.108 8150 > 9512.693 6113.108 8150")]);
        Assert.Equal([9335.916, 9512.693], joint.Ends.Select(e => Math.Round(e.At.X / Mm, 3)).Order());
        Assert.Equal(9409.14, joint.At.X / Mm, 2);
        Assert.Equal(8150, joint.At.Z / Mm, 2);
    }

    [Fact]
    public void AShortRun_WhoseNearEndIsConnected_IsNotTurnedRound()
    {
        // Only the far end of the 21 mm duct is free: the corner lies behind the whole duct.
        var full = Part(2, "250: 9534 6113.108 8150 > 9512.693 6113.108 8150");
        var rest = new MepPart(2, "duct", full.Free.Where(e => e.At.X / Mm > 9530), full.Start, full.End);
        Assert.Empty(MepJoints.Plan([Part(1, "250: 9232.363 6113.108 7973.223 > 9335.916 6113.108 8076.777"), rest], 600 * Mm, null, Units).Joints);
    }

    [Theory] // the axes are 25 to 185 mm apart; both ends stay where they are
    [InlineData("200: 8935.59 11368.67 8075 > 8964.944 11368.67 8075", "250: 8269.143 11368.67 8050 > 8875.235 11368.67 8050", 25.0)]
    [InlineData("250x250: 20756.176 7330.995 3750 > 21605.746 7330.995 3750", "300: 20566.282 7330.995 3700 > 20300 7330.995 3700", 50.0)]
    [InlineData("300: 20566.282 9637.595 3700 > 20300 9637.595 3700", "250x250: 20756.176 9637.595 3750 > 21580.746 9637.595 3750", 50.0)]
    [InlineData("500x350: 21137.346 19995.202 3647.368 > 21137.346 20063.665 3647.368", "290x460: 21137.346 19717.691 3702.368 > 21137.346 19741.709 3702.368", 55.0)]
    [InlineData("500x350: 21882.346 18305.791 3750 > 21882.346 18428.059 3750", "290x460: 21882.346 18800.191 3564.868 > 21882.346 18790.191 3564.868", 185.1)]
    [InlineData("250x250: 21530.746 12078.173 3750 > 21076.176 12078.173 3750", "300: 20300 12078.173 3700 > 20886.282 12078.173 3700", 50.0)]
    [InlineData("250x250: 20345.711 4746.396 3700 > 20675.91 4746.396 3700", "250x250: 21655.746 4746.396 3750 > 20700.91 4746.396 3750", 50.0)]
    [InlineData("150: 4091.207 18477.941 2875 > 3515.257 18477.941 2875", "100: 4908.447 18477.941 2900 > 4151.562 18477.941 2900", 25.0)]
    public void ParallelEndsThatLookIntoEachOther_GetAnOffsetTransition(string first, string second, double apart)
    {
        var parts = new[] { Part(1, first), Part(2, second) };
        var joint = Single(parts);
        Assert.Equal("transition", joint.Fitting);
        Assert.Equal(apart, joint.Apart / Mm, 1);
        Assert.Contains("(axes ", joint.Text(Units));

        // Within the usual tolerance nothing is guessed, and the message says how to ask for it.
        var refused = MepJoints.Plan(parts, MepJoints.DefaultTolerance, null, Units);
        Assert.Empty(refused.Joints);
        Assert.Matches("parallel, .* apart; tolerance is 10 mm. With a 'tolerance' of .* an offset transition is tried. Or draw a short run", Assert.Single(refused.Problems));
    }

    [Fact]
    public void ParallelEndsThatPassEachOther_GetNoTransition()
    {
        var plan = MepJoints.Plan([Part(1, "100: 0 0 0 > 3000 0 0"), Part(2, "100: 3200 101 0 > 6000 101 0")], 600 * Mm, null, Units);
        Assert.Empty(plan.Joints);
        Assert.Contains("apart; tolerance is 600 mm. Draw a short run of the same kind", Assert.Single(plan.Problems));
        Assert.Single(MepJoints.Plan([Part(1, "100: 0 0 0 > 3000 0 0"), Part(2, "100: 3200 99 0 > 6000 99 0")], 600 * Mm, null, Units).Joints);
    }

    [Fact]
    public void ARowOfPipes_IsJoinedStraight_NotToItsNeighbours()
    {
        // The next pipe is nearer than the gap is long, so only being in line tells which one belongs to which.
        var plan = MepJoints.Plan([
            Part(1, "80: 0 0 0 > 3000 0 0"), Part(2, "80: 0 60 0 > 3000 60 0"), Part(3, "50: 3100 60 0 > 6000 60 0"), Part(4, "50: 3100 0 0 > 6000 0 0")], 600 * Mm, null, Units);
        Assert.Equal(["1, 4", "2, 3"], plan.Joints.Select(j => string.Join(", ", j.Elements.Order())).Order());
        Assert.All(plan.Joints, j => Assert.Equal(0, j.Apart));
    }

    [Theory] // the short stub comes first: 13 to 43 mm
    [InlineData("100: 30475.9 15279.181 5200 > 30515.186 15279.181 5200", "80: 31103.561 15279.181 5200 > 30600.186 15279.181 5200")]
    [InlineData("100: 30475.9 15279.181 25450 > 30519.095 15279.181 25450", "65: 31104.561 15279.181 25450 > 30604.095 15279.181 25450")]
    [InlineData("25: 26900 16954.025 25550 > 26900 16968.326 25550", "20: 26900 17010.326 25550 > 26900 17287.427 25550")]
    [InlineData("100: 29721.573 15279.131 27538 > 29721.573 15279.115 27525", "40: 29721.573 15278.997 25798 > 29721.573 15278.997 27427")]
    [InlineData("250: 18681 17525 8127.5 > 18681 17500 8127.5", "150: 18681 17379.289 8127.5 > 18681 17297.546 8127.5")]
    public void AReducerBesideAShortStub_LeavesTheStubAllTheRoom(string stub, string run)
    {
        var joint = Single([Part(1, stub), Part(2, run)]);
        Assert.Equal("transition", joint.Fitting);
        Assert.Equal(0, joint.Apart);
        var end = joint.Ends.Single(e => e.Element == 2);
        Assert.True(joint.At.To(end.At) < 1e-9, "the longer run keeps its end");
    }

    // ---- where a fitting in line goes ----

    [Theory]
    [InlineData(30515.186, 30515.186, 30600.186, 0)] // it filled the gap: stays
    [InlineData(30515.186, 30557.686, 30642.686, -42.5)] // half a length too far, what the trial measured
    [InlineData(30515.186, 30430.186, 30515.186, 85)] // it went into the run that keeps its end
    public void AReducer_GoesBackToTheEndOfTheLargerRun(double end, double atKept, double atOther, double way) =>
        Assert.Equal(way, MepInline.Slide(end, atKept, atOther, 30475.9, 31103.561, 2.54)!.Value, 6);

    [Fact]
    public void AFittingInLine_LeavesBothRunsALength_OrSaysThatItCannot()
    {
        Assert.Equal(17.46, MepInline.Slide(1000, 950, 1050, 0, 1070, 2.54)!.Value, 6); // the other run is only 20 mm long: no farther
        Assert.Equal(-12.54, MepInline.Slide(1000, 950, 1050, 0, 1040, 2.54)!.Value, 6); // it was longer than the other run: back out of it
        Assert.Null(MepInline.Slide(1000, 950, 1050, 930, 1030, 2.54)); // 100 mm of fitting between two far ends that are 100 mm apart
    }

    [Fact]
    public void TheLargerRunKeepsItsEnd_OfTwoEqualOnesTheFirst()
    {
        MepProfile Round(double d) => MepProfile.Round(d * Mm);
        Assert.Equal(0, MepInline.Kept(Round(100), Round(80)));
        Assert.Equal(1, MepInline.Kept(Round(65), Round(100)));
        Assert.Equal(0, MepInline.Kept(Round(100), Round(100)));
        Assert.Equal(1, MepInline.Kept(MepProfile.Rectangular(290 * Mm, 460 * Mm), MepProfile.Rectangular(500 * Mm, 350 * Mm)));
    }

    // ---- which family ----

    [Fact]
    public void AChangeOfTheShape_HasItsOwnGroupOfRules()
    {
        var (transition, tee) = (MepRouting.Find("transition")!, MepRouting.Find("tee")!);
        Assert.Equal("Transitions", MepRouting.Group(transition, ["round", "round"]));
        Assert.Equal("Transitions", MepRouting.Group(transition, ["rectangular", "rectangular"]));
        Assert.Equal("TransitionsRectangularToRound", MepRouting.Group(transition, ["round", "rectangular"]));
        Assert.Equal("TransitionsRectangularToOval", MepRouting.Group(transition, ["oval", "rectangular"]));
        Assert.Equal("TransitionsOvalToRound", MepRouting.Group(transition, ["round", "oval"]));
        Assert.Equal("Junctions", MepRouting.Group(tee, ["round", "rectangular"]));
    }

    [Fact]
    public void WhenEveryFamilyFails_AllReasonsAreTold()
    {
        Assert.Equal("failed to insert tee", MepRouting.Tried([("Wye long", "failed to insert tee.")]));
        Assert.Equal(
            "failed to insert tee. Also tried: 'Wye' (run 5 is shorter than the tee), 'Tee' (failed to insert tee)",
            MepRouting.Tried([("Wye long", "failed to insert tee."), ("Wye", "run 5 is shorter than the tee"), ("Tee", "failed to insert tee.")]));
        Assert.EndsWith("(+2 more)", MepRouting.Tried(Enumerable.Range(0, 8).Select(i => ("T" + i, "x")).ToList()));
    }

    // ---- which system ----

    private static readonly MepSystem[] Systems =
    [
        new(1, "Refrigerant", "OtherPipe", 0), new(2, "Drain", "Sanitary", 312), new(3, "Hot water", "DomesticHotWater", 40), new(4, "Vent", "Vent", 0), new(5, "Drain, kitchen", "Sanitary", 7),
    ];

    [Fact]
    public void ANewRun_GetsTheSystemOfWhatItIsJoinedTo()
    {
        var (type, why) = MepSystems.Choose(Systems, [(77, 3, null)], "SupplyHydronic");
        Assert.Equal(3, type.Id);
        Assert.Equal(" like 77, which it is joined to", why);
        Assert.Equal(" like 77, which it is joined to; 78 has 'Drain'", MepSystems.Choose(Systems, [(77, 3, null), (78, 2, null), (79, 3, null)], "SupplyHydronic").Why);

        (type, why) = MepSystems.Choose(Systems, [(80, null, "Sanitary")], "SupplyHydronic"); // a fixture without a system: what its connector is for
        Assert.Equal(2, type.Id);
        Assert.Equal(" because the connector of 80 is for Sanitary", why);
        Assert.Equal(3, MepSystems.Choose(Systems, [(80, null, "Sanitary"), (77, 3, null)], "SupplyHydronic").Type.Id); // a real system before a connector
    }

    [Fact]
    public void WithoutAnythingToJoin_TheSystemOfMostRunsIsTaken_NotTheFirstOfTheModel()
    {
        var (type, why) = MepSystems.Choose(Systems, [], "SupplyHydronic");
        Assert.Equal(2, type.Id);
        Assert.Equal(", which most runs of this kind have (312 of 359)", why);
        Assert.Equal(2, MepSystems.Choose(Systems, [(81, null, null), (82, 99, "FireProtectWet")], "SupplyHydronic").Type.Id); // nothing known about them

        var unused = Systems.Select(s => new MepSystem(s.Id, s.Name, s.Classification, 0)).ToList();
        (type, why) = MepSystems.Choose(unused, [], "Vent");
        Assert.Equal(4, type.Id);
        Assert.Equal("; the model has no run of this kind yet", why);
        Assert.Equal(1, MepSystems.Choose(unused, [], "SupplyHydronic").Type.Id);
    }

    // ---- helpers ----

    private static MepJoint Single(MepPart[] parts)
    {
        var plan = MepJoints.Plan(parts, 600 * Mm, null, Units);
        Assert.Empty(plan.Problems);
        return Assert.Single(plan.Joints);
    }

    /// <summary>A duct from a text "size: x y z > x y z" in mm; the size is a diameter or width x height.</summary>
    private static MepPart Part(long id, string text)
    {
        var (size, line) = (text.Split(':')[0], text.Split(':')[1]);
        var ends = line.Split('>').Select(p => Numbers(p.Trim().Split(' '))).Select(p => new Vec(p[0], p[1], p[2])).ToArray();
        var sides = Numbers(size.Split('x'));
        var profile = sides.Length == 1 ? MepProfile.Round(sides[0]) : MepProfile.Rectangular(sides[0], sides[1]);
        return new MepPart(id, "duct", [new MepEnd(id, ends[0], ends[0] - ends[1], profile, true), new MepEnd(id, ends[1], ends[1] - ends[0], profile, true)], ends[0], ends[1]);
    }

    private static double[] Numbers(string[] texts) => texts.Select(t => double.Parse(t, CultureInfo.InvariantCulture) * Mm).ToArray();
}
