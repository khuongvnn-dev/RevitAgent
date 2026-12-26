using System.Globalization;
using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>
/// Sleeves of model_create_elements without Revit: size and length by the rule of the caller, hosts that share a sleeve, sleeves that come
/// too close, and the check of what was built. Lengths in the tests are mm, the code works in feet.
/// </summary>
public class SleeveTests
{
    private const double Mm = 1 / 304.8;

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Pipe(double diameter, P3? from = null, P3? to = null, double insulation = 0) =>
        new(from ?? P(-1000, 0, 0), to ?? P(1000, 0, 0), true, diameter * Mm, 0, insulation: insulation * Mm);

    private static RunBody Duct(double width, double height, P3? from = null, P3? to = null) =>
        new(from ?? P(-1000, 0, 0), to ?? P(1000, 0, 0), false, width * Mm, height * Mm, new P3(0, 1, 0));

    /// <summary>A wall square to x from <paramref name="x"/> on, turned around the vertical by <paramref name="turn"/> degrees.</summary>
    private static List<HostFace> Wall(double x, double thickness, double turn = 0)
    {
        var a = turn * Math.PI / 180;
        P3 Turned(double u, double v, double z) => P(x + (u * Math.Cos(a)) - (v * Math.Sin(a)), (u * Math.Sin(a)) + (v * Math.Cos(a)), z);
        HostFace Face(double u, double sign) => HostFace.Flat(
            Turned(u, 0, 0), new P3(sign * Math.Cos(a), sign * Math.Sin(a), 0), [new[] { Turned(u, -5000, -3000), Turned(u, 5000, -3000), Turned(u, 5000, 3000), Turned(u, -5000, 3000) }]);
        return [Face(0, -1), Face(thickness, 1)];
    }

    private static List<HostFace> Slab(double z, double thickness)
    {
        HostFace Face(double at, double sign) => HostFace.Flat(P(0, 0, at), new P3(0, 0, sign), [new[] { P(-5000, -5000, at), P(5000, -5000, at), P(5000, 5000, at), P(-5000, 5000, at) }]);
        return [Face(z, -1), Face(z + thickness, 1)];
    }

    private static RunCrossing Cross(RunBody run, List<HostFace> host, string name = "1", long id = 1) =>
        new(id, id, name, run, Assert.Single(Penetrations.Find(run, host, out _)));

    private static SleeveRule Rule(string json, string unit = "mm")
    {
        var problems = new List<string>();
        var rule = SleeveRule.Read(WireJson.Parse(json), 1 / (unit == "mm" ? 304.8 : 1), problems);
        Assert.Empty(problems);
        return rule!;
    }

    private static List<SleevePlace> Plan(SleeveRule rule, params RunCrossing[] crossings) => SleevePlan.Make(crossings, rule, true, SleevePose.Any, Unit, _ => null);

    private static string? Size(SleeveRule rule, RunBody run, bool round = true) => rule.SizeFor(run, round, Unit, out var why) is { } s ? Unit.Size(round, s.Width, s.Height) : why;

    // ---- size ----

    [Theory] // sizes that real drawings use for these outside diameters
    [InlineData(48.6, 10, "100 mm")]
    [InlineData(48.6, 26, "150 mm")]
    [InlineData(76.3, 10, "100 mm")]
    [InlineData(114.3, 10, "150 mm")]
    [InlineData(165.2, 10, "200 mm")]
    [InlineData(150, 25, "200 mm")] // exactly the size counts as fitting
    [InlineData(150, 25.1, "250 mm")]
    [InlineData(200, 25, "250 mm")]
    [InlineData(250, 25, "300 mm")]
    public void TheNextLargerStandardSize_IsTaken(double outside, double clearance, string size) =>
        Assert.Equal(size, Size(Rule(FormattableString.Invariant($$"""{"clearance":{{clearance}},"sizes":[300,100,150,200,250]}""")), Pipe(outside)));

    [Theory]
    [InlineData(48.6, "100 mm")]
    [InlineData(90, "100 mm")]
    [InlineData(90.04, "100 mm")]
    [InlineData(100.8, "150 mm")]
    [InlineData(165.2, "200 mm")]
    [InlineData(216.3, "the run is 216.3 mm wide outside and rule.sizes ends at 180 mm")]
    public void ATableOfTheCaller_IsReadByTheOutsideOfTheRun(double outside, string expected) =>
        Assert.Equal(expected, Size(Rule("""{"sizes":[[130,150],[90,100],[180,200]]}"""), Pipe(outside)));

    [Fact]
    public void TheInsulation_BelongsToTheRun()
    {
        var rule = Rule("""{"clearance":10,"sizes":[100,150,200]}""");
        Assert.Equal("100 mm", Size(rule, Pipe(48.6)));
        Assert.Equal("150 mm", Size(rule, Pipe(48.6, insulation: 40)));
    }

    [Fact]
    public void Messages_HaveADecimalPoint_WhateverTheLanguageOfTheMachine()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
            Assert.Equal("the run is 216.3 mm wide outside and rule.sizes ends at 180.5 mm", Size(Rule("""{"sizes":[[130,150],[180.5,200]]}"""), Pipe(216.3)));
            Assert.Equal("12.5 degrees", SleevePlan.Degrees(12.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void ARunThatIsTooLarge_GetsNoSleeve_AndTheReasonHasTheNumbers() =>
        Assert.Equal("needs 316.3 mm and the largest of rule.sizes is 300 mm", Size(Rule("""{"clearance":50,"sizes":[100,300]}"""), Pipe(216.3)));

    [Fact]
    public void ATableThatContradictsTheClearance_IsNotFollowed() =>
        Assert.Equal("rule.sizes gives 125 mm, which leaves 5.4 mm around the run; clearance asks for 20 mm", Size(Rule("""{"clearance":20,"sizes":[[130,125]]}"""), Pipe(114.3)));

    [Fact]
    public void ABox_IsRoundedUpPerSide_AndARoundSleeveGoesAroundTheCorners()
    {
        Assert.Equal("450 x 300 mm", Size(Rule("""{"clearance":25,"step":50}"""), Duct(400, 230), round: false));
        Assert.Equal("500 x 300 mm", Size(Rule("""{"clearance":25,"sizes":[200,300,500]}"""), Duct(400, 230), round: false));
        Assert.Equal("150 x 150 mm", Size(Rule("""{"clearance":25,"step":50}"""), Pipe(76.3), round: false));
        Assert.Equal("550 mm", Size(Rule("""{"clearance":25,"step":50}"""), Duct(400, 300))); // diagonal 500
        Assert.Equal("150 mm", Size(Rule("""{"clearance":25,"step":50}"""), Pipe(76.3)));
    }

    [Theory]
    [InlineData("""{"sizes":[100]}""", "rule needs clearance")]
    [InlineData("""{"clearance":25}""", "rule needs sizes")]
    [InlineData("""{"clearance":-1,"sizes":[100]}""", "rule.clearance must be a number from 0 up")]
    [InlineData("""{"clearance":25,"sizes":["big"]}""", "rule.sizes must list the standard sizes")]
    [InlineData("""{"clearance":25,"sizes":[]}""", "rule.sizes must list the standard sizes")]
    [InlineData("""{"clearance":25,"sizes":[[100,150],[200]]}""", "rule.sizes must list the standard sizes")]
    [InlineData("""{"clearance":25,"step":0}""", "rule.step must be a number above 0")]
    [InlineData("""{"clearance":25,"diameters":[100]}""", "rule has unknown diameters; allowed: clearance, sizes")]
    [InlineData("""{"clearance":25,"sizes":[100],"params":{"diameter":150}}""", "rule.params must name parameters")]
    [InlineData("""{"clearance":25,"sizes":[100],"params":{"size":"D"}}""", "keys: diameter, width, height, length")]
    [InlineData("\"25\"", "'rule' must be an object")]
    public void AWrongRule_IsToldWithTheFix(string json, string expected) => Assert.Contains(expected, string.Join("; ", SleeveRule.Problems(json, "mm")));

    [Fact]
    public void ARule_IsReadInTheUnitOfTheCall()
    {
        Assert.Empty(SleeveRule.Problems("""{"clearance":1,"sizes":[4,6,8],"extend":0.5,"gap":2,"join":0,"link":"STR","params":{"diameter":"D","length":"L"}}""", "in"));
        var rule = Rule("""{"clearance":0.1,"sizes":[0.5,1]}""", "ft");
        Assert.Equal(1, rule.SizeFor(Pipe(100 * 1.5), true, Unit, out _)!.Value.Width, 9);
    }

    // ---- length ----

    [Theory]
    [InlineData(300, 0, 150, 0, 300)]
    [InlineData(600, 0.57, 100, 0, 600)] // a drain with a fall of 1:100
    [InlineData(300, 1.15, 100, 0, 300)] // 1:50
    [InlineData(300, 0, 150, 25, 350)]
    [InlineData(300, 45, 100, 0, 524.264)] // 300 / cos + 100 * tan
    [InlineData(200, 30, 150, 10, 337.543)]
    public void TheLength_CoversTheWayThroughTheHost(double thickness, double angle, double size, double extend, double length) =>
        Assert.Equal(length, Rule(FormattableString.Invariant($$"""{"clearance":0,"sizes":[100],"extend":{{extend}}}""")).LengthFor(thickness * Mm, angle, size * Mm) / Mm, 3);

    // ---- places ----

    [Fact]
    public void ASquareCrossing_GivesTheMiddleOfTheHost_AndTheAxisOfTheRun()
    {
        var place = Assert.Single(Plan(Rule("""{"clearance":10,"sizes":[100,150]}"""), Cross(Pipe(114.3, P(-1000, 500, 2700), P(1000, 500, 2700)), Wall(200, 300))));
        Assert.Null(place.Why);
        Assert.Equal((350.0, 500.0, 2700.0), (Math.Round(place.Middle.X / Mm, 6), Math.Round(place.Middle.Y / Mm, 6), Math.Round(place.Middle.Z / Mm, 6)));
        Assert.Equal((300.0, 150.0), (Math.Round(place.Length / Mm, 6), Math.Round(place.Width / Mm, 6)));
        Assert.Equal(1, place.Axis.X, 9);
        Assert.Empty(place.Notes);
    }

    [Fact]
    public void ASlantingRun_GetsALongerSleeve_AndANote_AndAFlatOneNone()
    {
        var rule = Rule("""{"clearance":10,"sizes":[100]}""");
        var slanting = Assert.Single(Plan(rule, Cross(Pipe(48.6), Wall(0, 300, 30))));
        Assert.Equal((300 / Math.Cos(Math.PI / 6)) + (100 * Math.Tan(Math.PI / 6)), slanting.Length / Mm, 3);
        Assert.Contains("slants at 30 degrees", Assert.Single(slanting.Notes));

        var flat = Assert.Single(Plan(rule, Cross(Pipe(48.6, P(-4000, 0, 0), P(4000, 0, 0)), Wall(0, 300, 70))));
        Assert.Contains("slants through the host at 70 degrees", flat.Why);
    }

    [Fact]
    public void ARunThatEndsInsideTheHost_IsReported_AndGetsNoSleeve()
    {
        var place = Assert.Single(Plan(Rule("""{"clearance":10,"sizes":[100]}"""), Cross(Pipe(48.6, to: P(120, 0, 0)), Wall(0, 300))));
        Assert.Contains("ends inside the host: 120 mm of 300 mm", place.Why);
    }

    [Fact]
    public void ARunThatLiesInASlab_IsNoCrossing()
    {
        var place = Assert.Single(Plan(Rule("""{"clearance":10,"sizes":[100]}"""), Cross(Pipe(48.6, P(-9000, 0, 0), P(9000, 0, 0)), Wall(0, 6000))));
        Assert.Contains("lies inside the host for 6000 mm", place.Why);
    }

    [Fact]
    public void TheSameWallInTwoLinks_GetsOneSleeve_ThroughTheThickerOne()
    {
        var run = Pipe(48.6);
        var rule = Rule("""{"clearance":10,"sizes":[100]}""");
        var place = Assert.Single(Plan(rule, Cross(run, Wall(0, 300), "7:1"), Cross(run, Wall(0, 200), "8:1"), Cross(run, Wall(50, 280), "9:1")));
        Assert.Equal(["7:1", "8:1", "9:1"], place.Hosts.Order());
        Assert.Equal((330.0, 165.0), (Math.Round(place.Length / Mm, 6), Math.Round(place.Middle.X / Mm, 6)));
    }

    [Fact]
    public void HostsThatOnlyTouch_GetTheirOwnSleeves_UnlessTheRuleJoinsThem()
    {
        var run = Pipe(48.6);
        RunCrossing[] leaves() => [Cross(run, Wall(0, 150), "a"), Cross(run, Wall(150, 100), "b"), Cross(run, Wall(300, 100), "c")];
        Assert.Equal([150.0, 100, 100], Plan(Rule("""{"clearance":10,"sizes":[100]}"""), leaves()).Select(p => Math.Round(p.Length / Mm, 6)));
        Assert.Equal([250.0, 100], Plan(Rule("""{"clearance":10,"sizes":[100],"join":0}"""), leaves()).Select(p => Math.Round(p.Length / Mm, 6)));
        Assert.Equal([400.0], Plan(Rule("""{"clearance":10,"sizes":[100],"join":50}"""), leaves()).Select(p => Math.Round(p.Length / Mm, 6)));
    }

    [Fact]
    public void AWallBetweenTwoOthers_IsJoinedWithBoth_InAnyOrder()
    {
        var run = Pipe(48.6);
        foreach (var order in new[] { new[] { 0, 1, 2 }, [0, 2, 1], [2, 0, 1], [1, 2, 0] })
        {
            var hosts = new[] { Cross(run, Wall(0, 100), "a"), Cross(run, Wall(90, 100), "b"), Cross(run, Wall(180, 100), "c") };
            var place = Assert.Single(Plan(Rule("""{"clearance":10,"sizes":[100]}"""), order.Select(i => hosts[i]).ToArray()));
            Assert.Equal((280.0, 140.0), (Math.Round(place.Length / Mm, 6), Math.Round(place.Middle.X / Mm, 6)));
        }
    }

    [Fact]
    public void AnotherRunBesideIt_KeepsItsOwnSleeve()
    {
        var places = Plan(Rule("""{"clearance":10,"sizes":[100]}"""), Cross(Pipe(48.6), Wall(0, 300), id: 1), Cross(Pipe(48.6, P(-1000, 500, 0), P(1000, 500, 0)), Wall(0, 300), id: 2));
        Assert.Equal(2, places.Count);
        Assert.All(places, p => Assert.Empty(p.Close));
        Assert.All(places, p => Assert.Equal(0, p.Group));
    }

    [Fact]
    public void WhatHasASleeve_IsLeftOut()
    {
        var place = Assert.Single(SleevePlan.Make([Cross(Pipe(48.6), Wall(0, 300))], Rule("""{"clearance":10,"sizes":[100]}"""), true, SleevePose.Any, Unit, _ => "has the sleeve 5"));
        Assert.Equal("has the sleeve 5", place.Why);
    }

    // ---- level and upright families ----

    [Fact]
    public void ALevelFamily_LiesLevelInAFallingDrain_ThroughTheMiddle()
    {
        var run = Pipe(48.6, P(-1000, 0, 20), P(1000, 0, 0)); // 1:100
        var place = Assert.Single(SleevePlan.Make([Cross(run, Wall(0, 600))], Rule("""{"clearance":10,"sizes":[100]}"""), true, SleevePose.Level, Unit, _ => null));
        Assert.Null(place.Why);
        Assert.Equal(0, place.Axis.Z);
        Assert.Equal(600, place.Length / Mm, 1);
        Assert.Equal(7, place.Middle.Z / Mm, 3);
        Assert.Equal(0, place.Angle, 3);
        Assert.Equal("the run is 0.6 degrees off, the sleeve lies level", Assert.Single(place.Notes));

        // the free space is measured at the ends, where the run is 3 mm off the axis
        Assert.Equal(25.7 - 3, SleeveCheck.Clearance(run, place.Body(true)) / Mm, 1);
    }

    [Theory]
    [InlineData(SleevePose.Level, "this family always lies level: pass a type that is placed on a work plane or face")]
    [InlineData(SleevePose.Upright, null)]
    [InlineData(SleevePose.Any, null)]
    public void ARiserThroughASlab_NeedsAFamilyThatCanStand(SleevePose pose, string? why)
    {
        var place = Assert.Single(SleevePlan.Make([Cross(Pipe(48.6, P(0, 0, -1000), P(0, 0, 1000)), Slab(0, 200))], Rule("""{"clearance":10,"sizes":[100]}"""), true, pose, Unit, _ => null));
        Assert.Contains(why ?? string.Empty, place.Why ?? string.Empty);
        Assert.Equal(why == null, place.Why == null);
        if (why == null)
        {
            Assert.Equal((1.0, 200.0), (Math.Round(place.Axis.Z, 9), Math.Round(place.Length / Mm, 6)));
        }
    }

    // ---- sleeves close to each other ----

    [Fact]
    public void SleevesThatOverlap_AreGrouped_WithTheOpeningThatHoldsThemAll()
    {
        RunCrossing At(double y, double z, long id) => Cross(Pipe(114.3, P(-1000, y, z), P(1000, y, z)), Wall(0, 300), id: id);
        var places = Plan(Rule("""{"clearance":10,"sizes":[150]}"""), At(0, 0, 1), At(140, 0, 2), At(280, 100, 3), At(1000, 0, 4));
        Assert.All(places, p => Assert.Null(p.Why)); // they are placed and reported, a gap in the model would be found by nobody
        Assert.Equal(-10, Assert.Single(places[0].Close).Gap / Mm, 3);
        Assert.Same(places[0], Assert.Single(places[1].Close).Other);
        Assert.Empty(places[2].Close); // 22 mm away
        Assert.Empty(places[3].Close);
        var group = Assert.Single(SleevePlan.Groups(places));
        Assert.Equal([1L, 2], group.Members.SelectMany(m => m.Runs).Order());
        Assert.Equal((290.0, 150.0), (Math.Round(group.Width / Mm, 3), Math.Round(group.Height / Mm, 3)));
    }

    [Fact]
    public void ADistanceAskedBetweenSleeves_CountsTheSameWay_AndGroupsThroughAThird()
    {
        RunCrossing At(double y, double z, long id) => Cross(Pipe(114.3, P(-1000, y, z), P(1000, y, z)), Wall(0, 300), id: id);
        var places = Plan(Rule("""{"clearance":10,"sizes":[150],"gap":100}"""), At(0, 0, 1), At(480, 0, 3), At(240, 0, 2), At(900, 0, 4));
        var group = Assert.Single(SleevePlan.Groups(places));
        Assert.Equal([1L, 2, 3], group.Members.SelectMany(m => m.Runs).Order());
        Assert.Equal(630, group.Width / Mm, 3);
        Assert.Equal(90, places[0].Close[0].Gap / Mm, 3);
    }

    [Fact]
    public void BoxSleeves_AreComparedByTheirSides()
    {
        RunBody Box(double y, double z, double w, double h) => new(P(0, y, z), P(300, y, z), false, w * Mm, h * Mm, new P3(0, 1, 0));
        Assert.Equal(100, SleevePlan.GapBetween(Box(0, 0, 400, 200), Box(500, 0, 400, 200)) / Mm, 3);
        Assert.Equal(-100, SleevePlan.GapBetween(Box(0, 0, 400, 200), Box(0, 100, 400, 200)) / Mm, 3);
        Assert.Equal(50, SleevePlan.GapBetween(Box(0, 0, 400, 200), Box(430, 240, 400, 200)) / Mm, 3); // corner to corner: 30, 40
        var behind = new RunBody(P(350, 0, 0), P(650, 0, 0), false, 400 * Mm, 200 * Mm, new P3(0, 1, 0));
        Assert.Equal(50, SleevePlan.GapBetween(Box(0, 0, 400, 200), behind) / Mm, 3);
    }

    // ---- the check of what was built ----

    private static List<string> Check(Func<SleevePlace, RunBody> built)
    {
        var place = Assert.Single(Plan(Rule("""{"clearance":10,"sizes":[100]}"""), Cross(Pipe(48.6), Wall(0, 300))));
        return SleeveCheck.Problems(place, built(place), Unit);
    }

    [Fact]
    public void WhatWasBuiltAsAsked_HasNoProblem_AlsoWhenItsAxisPointsTheOtherWay()
    {
        Assert.Empty(Check(p => p.Body(true)));
        Assert.Empty(Check(p => new RunBody(p.Middle + (p.Axis * (p.Length / 2)), p.Middle - (p.Axis * (p.Length / 2)), true, p.Width, 0)));
        Assert.Empty(Check(p => new RunBody(P(0.9, 0, 0), P(300.9, 0, 0), true, 100 * Mm, 0)));
    }

    [Theory]
    [InlineData(0, 12, 300, 100, "its middle is 12 mm beside the place")]
    [InlineData(150, 0, 300, 100, "its middle is 150 mm beside the place")] // the insertion point is at one end
    [InlineData(0, 0, 250, 100, "it is 250 mm long, asked 300 mm")]
    [InlineData(0, 0, 300, 114, "its size is 114 mm, asked 100 mm")]
    public void WhatIsOff_IsNamedWithItsNumber(double along, double beside, double length, double diameter, string expected) =>
        Assert.Contains(expected, Check(_ => new RunBody(P(150 + along - (length / 2), beside, 0), P(150 + along + (length / 2), beside, 0), true, diameter * Mm, 0)));

    [Fact]
    public void ATurnedSleeve_AndARunThatDoesNotFit_AreFound()
    {
        Assert.Contains("its axis is 5.7 degrees off", string.Join("; ", Check(_ => new RunBody(P(0, -15, 0), P(300, 15, 0), true, 100 * Mm, 0))));
        Assert.Equal(-10, SleeveCheck.Clearance(Duct(80, 60), new RunBody(P(0, 0, 0), P(300, 0, 0), true, 80 * Mm, 0)) / Mm, 3); // half the diagonal is 50
        Assert.Equal(20, SleeveCheck.Clearance(Duct(80, 60), new RunBody(P(0, 0, 0), P(300, 0, 0), false, 120 * Mm, 100 * Mm, new P3(0, 1, 0))) / Mm, 3);
    }
}
