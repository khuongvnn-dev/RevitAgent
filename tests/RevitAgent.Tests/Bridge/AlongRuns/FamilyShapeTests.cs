using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>
/// Finding out what the parameters of a sleeve or hanger family do from its geometry alone: names in any language, insertion point anywhere.
/// Lengths in mm, the code works in feet.
/// </summary>
public class FamilyShapeTests
{
    private const double Mm = 1 / 304.8;

    private static readonly Dictionary<string, string> NoNames = [];

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    /// <summary>One round face from <paramref name="a"/> along <paramref name="axis"/>, as two halves like Revit makes them.</summary>
    private static IEnumerable<RoundFace> Tube(P3 a, P3 axis, double length, double diameter)
    {
        var u = axis.AnySquare();
        var v = axis.Cross(u);
        P3 On(double t, double angle) => a + (axis * (t * Mm)) + (((u * Math.Cos(angle)) + (v * Math.Sin(angle))) * (diameter / 2 * Mm));
        foreach (var half in new[] { 0, Math.PI })
        {
            yield return new RoundFace(a, axis, diameter / 2 * Mm, Enumerable.Range(0, 9).SelectMany(i => new[] { On(0, half + (i * Math.PI / 8)), On(length, half + (i * Math.PI / 8)) }).ToList());
        }
    }

    private static readonly P3 X = new(1, 0, 0);
    private static readonly P3 Y = new(0, 1, 0);
    private static readonly P3 Z = new(0, 0, 1);

    /// <summary>A sleeve along x from <paramref name="start"/> on, with a wall of 7 and a marker tube across it.</summary>
    private static FamilyShape Sleeve(double diameter, double length, double start, bool hollow = true, bool marker = true)
    {
        var faces = Tube(P(start, 0, 0), X, length, diameter + 14).ToList();
        if (hollow)
        {
            faces.AddRange(Tube(P(start, 0, 0), X, length, diameter));
        }

        if (marker)
        {
            faces.AddRange(Tube(P(start + (length / 2), 0, 0), Z, 60, 10));
        }

        return FamilyShape.Of(faces, [])!;
    }

    private static FamilyShape Box(double x, double y, double z) => FamilyShape.Of([], [P(-x / 2, -y / 2, 0), P(x / 2, y / 2, z)])!;

    // ---- the body ----

    [Fact]
    public void ATube_HasItsAxisMiddleLengthAndDiameters_WhereverTheInsertionPointIs()
    {
        foreach (var start in new[] { -150.0, 0, -300 }) // insertion point in the middle, at one end, at the other
        {
            var s = Sleeve(300, 300, start);
            Assert.True(s.IsRound);
            Assert.Equal(1, Math.Abs(s.Axis.X), 9);
            Assert.Equal(start + 150, s.Middle.X / Mm, 6);
            Assert.Equal(300, s.Length / Mm, 6);
            Assert.Equal([300.0, 314], s.Diameters.Select(d => Math.Round(d / Mm, 6)));
            Assert.Equal(300, s.Diameter / Mm, 6);
        }
    }

    [Fact]
    public void AFlange_IsNotTheLength_AndNotTheDiameter()
    {
        var s = FamilyShape.Of([.. Tube(P(0, 0, 0), X, 300, 100), .. Tube(P(-5, 0, 0), X, 5, 180)], [])!;
        Assert.Equal((300.0, 100.0, 150.0), (Math.Round(s.Length / Mm, 6), Math.Round(s.Diameter / Mm, 6), Math.Round(s.Middle.X / Mm, 6)));
    }

    [Fact]
    public void ABoxWithRoundedCorners_IsNoTube()
    {
        // a quarter of a circle of 80 at one corner, and a bolt
        var corner = new RoundFace(P(0, 70, 20), X, 80 * Mm, Enumerable.Range(0, 5).Select(i => i * Math.PI / 8).SelectMany(a => new[] { 0.0, 300 }.Select(x => P(x, 70 + (80 * Math.Cos(a)), 20 + (80 * Math.Sin(a))))).ToList());
        var s = FamilyShape.Of([corner, .. Tube(P(0, -130, -80), X, 300, 20)], [P(0, -150, -100), P(300, 150, 100)])!;
        Assert.False(s.IsRound);
        Assert.Equal((300.0, 300.0, 200.0), (Math.Round(s.Size(0) / Mm, 6), Math.Round(s.Size(1) / Mm, 6), Math.Round(s.Size(2) / Mm, 6)));
        Assert.Null(FamilyShape.Of([], []));
    }

    // ---- a round sleeve ----

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 14)] // only the outside is modelled: the body is 14 mm wider than its nominal size
    public void DiameterAndLength_AreFoundByWhatTheyDo_InAnyLanguage(bool hollow, double wall)
    {
        var before = Sleeve(150, 300, -150, hollow);
        var tries = new[]
        {
            new ParameterTry("オフセット", false, 0, 50 * Mm, before, Sleeve(150, 300, -100, hollow)),
            new ParameterTry("長さ", false, 300 * Mm, 350 * Mm, before, Sleeve(150, 350, -175, hollow)),
            new ParameterTry("スリーブ径", false, 150 * Mm, 200 * Mm, before, Sleeve(200, 300, -150, hollow)),
        };
        var found = SleeveParameters.Find(before, tries, NoNames, out var why)!;
        Assert.Equal(string.Empty, why);
        Assert.Equal("diameter = 'スリーブ径', length = '長さ'", found.Text);
        Assert.Equal(1, found.Diameter!.Factor, 9);
        Assert.Equal(wall, found.Diameter.Offset / Mm, 6);
        Assert.Equal(100, found.Diameter.NominalValue(100 * Mm) / Mm, 6);
        Assert.Equal(600, found.Length.ExactValue(600 * Mm) / Mm, 6);
        Assert.Equal(1, Math.Abs(found.Axis.X), 9);
    }

    /// <summary>What is found for a sleeve whose parameter has the value <paramref name="value"/> when its tube is 150 inside and 164 outside.</summary>
    private static SleeveParameters Found(double value, bool hollow = true)
    {
        var before = Sleeve(150, 300, -150, hollow);
        return SleeveParameters.Find(before,
        [
            new ParameterTry("L", false, 300 * Mm, 350 * Mm, before, Sleeve(150, 350, -175, hollow)),
            new ParameterTry("D", false, value * Mm, (value + 50) * Mm, before, Sleeve(200, 300, -150, hollow)),
        ], NoNames, out _)!;
    }

    [Fact]
    public void WhenTheParameterIsTheOutside_TheInsideIsWhatCounts_AndItIsTold()
    {
        var found = Found(164);
        Assert.Equal(14, found.Wall / Mm, 6);
        Assert.Equal("'D' is the outside of the tube, which is 14 mm narrower inside: size and clearance are judged by the inside.", found.WallNote(Unit));

        // built with D = 300, and this size has a wall of 10 instead of 7
        var built = FamilyShape.Of([.. Tube(P(0, 0, 0), X, 300, 300), .. Tube(P(0, 0, 0), X, 300, 280)], [])!;
        Assert.Equal(300, found.SizeOf(built, 300 * Mm) / Mm, 6);
        Assert.Equal(280, found.InsideOf(built, 300 * Mm) / Mm, 6);
        Assert.Equal(200, found.SizeOf(FamilyShape.Of([.. Tube(P(0, 0, 0), X, 300, 200), .. Tube(P(0, 0, 0), X, 300, 186)], [])!, 214 * Mm) / Mm, 6); // not 186 + 2 walls = 200, nor 214
    }

    [Fact]
    public void WhenTheParameterIsTheInside_NothingIsTakenOff()
    {
        var found = Found(150);
        Assert.Equal((0.0, null), (found.Wall, found.WallNote(Unit)));
        var built = Sleeve(100, 300, 0);
        Assert.Equal((100.0, 100.0), (Math.Round(found.SizeOf(built, 100 * Mm) / Mm, 6), Math.Round(found.InsideOf(built, 100 * Mm) / Mm, 6)));

        var solid = Found(150, hollow: false); // the outside alone is drawn, 14 wider
        Assert.Equal("The body measures 14 mm more than its size parameter (the wall).", solid.WallNote(Unit));
        Assert.Equal(100, solid.InsideOf(Sleeve(100, 300, 0, hollow: false), solid.SizeOf(Sleeve(100, 300, 0, hollow: false), 100 * Mm)) / Mm, 6);
    }

    [Fact]
    public void AFullBody_AndABox_DoNotTellTheirWall()
    {
        Assert.Contains("The wall of this sleeve is not known (its body is drawn full): clearance counts to its outside", Found(164, hollow: false).WallNote(Unit));
        var before = Box(300, 400, 200);
        var box = SleeveParameters.Find(before,
            [new("Length", false, 300 * Mm, 350 * Mm, before, Box(350, 400, 200)), new("Width", false, 400 * Mm, 450 * Mm, before, Box(300, 450, 200)), new("Height", false, 200 * Mm, 250 * Mm, before, Box(300, 400, 250))], NoNames, out _)!;
        Assert.Equal(0, box.Wall);
        Assert.Contains("The wall of this box is not known (only the outside of a box is measured)", box.WallNote(Unit));
    }

    [Fact]
    public void ARadius_HalfALength_AndCapsBeyondTheParameter_AreComputed()
    {
        var before = Sleeve(100, 210, -105);
        var found = SleeveParameters.Find(before,
        [
            new ParameterTry("r", true, 50 * Mm, 60 * Mm, before, Sleeve(120, 210, -105)),
            new ParameterTry("half", false, 100 * Mm, 150 * Mm, before, Sleeve(100, 310, -155)),
        ], NoNames, out _)!;
        Assert.Equal((2.0, 2.0), (found.Diameter!.Factor, found.Length.Factor));
        Assert.Equal(75, found.Diameter.NominalValue(150 * Mm) / Mm, 6);
        Assert.Equal(145, found.Length.ExactValue(300 * Mm) / Mm, 6); // 2 * 145 + 10
        Assert.Equal("diameter = 'r' of the type, length = 'half'", found.Text);
    }

    [Fact]
    public void OfTwoDiameters_TheOneThatIsASizeOfTheBody_IsTaken_UnlessTheCallerNamesOne()
    {
        FamilyShape Both(double tube, double flange, double length = 300) => FamilyShape.Of([.. Tube(P(0, 0, 0), X, length, tube), .. Tube(P(0, 0, 0), X, length, flange)], [])!;
        var before = Both(150, 160);
        ParameterTry[] tries =
        [
            new("wall x 2 + 7", false, 17 * Mm, 27 * Mm, before, Both(160, 170)),
            new("DN", false, 150 * Mm, 170 * Mm, before, Both(170, 180)),
            new("L", false, 300 * Mm, 310 * Mm, before, Both(150, 160, 310)),
        ];
        Assert.Equal("DN", SleeveParameters.Find(before, tries, NoNames, out _)!.Diameter!.Name);
        Assert.Equal("wall x 2 + 7", SleeveParameters.Find(before, tries, new Dictionary<string, string> { ["diameter"] = " Wall x 2 + 7 " }, out _)!.Diameter!.Name);
    }

    [Fact]
    public void WhatCannotBeFound_IsToldWithWhatEachParameterDoes()
    {
        var before = Sleeve(100, 300, 0);
        ParameterTry[] tries = [new("A", false, 1, 2, before, before), new("L", false, 300 * Mm, 350 * Mm, before, Sleeve(100, 350, 0)), new("B", false, 1, 2, before, null)];
        Assert.Null(SleeveParameters.Find(before, tries, NoNames, out var why));
        Assert.Contains("No parameter changes the diameter of this family alone. Found by trying: 'L' changes the length; 'B' leaves no body; 'A' changes nothing.", why);
        Assert.Contains("\"params\": {\"diameter\"", why);

        Assert.Null(SleeveParameters.Find(before, tries, new Dictionary<string, string> { ["diameter"] = "Ø" }, out why));
        Assert.StartsWith("'Ø' is no length parameter of this family that can be changed. Found by trying", why);
        Assert.Null(SleeveParameters.Find(before, tries, new Dictionary<string, string> { ["diameter"] = "A" }, out why));
        Assert.StartsWith("'A' does not change the diameter", why);
        Assert.Null(SleeveParameters.Find(before, tries, new Dictionary<string, string> { ["width"] = "A" }, out why));
        Assert.Contains("this family is round", why);
        Assert.Null(SleeveParameters.Find(before, [], NoNames, out why));
        Assert.Contains("The family has no length parameter that can be changed.", why);
    }

    // ---- a box sleeve ----

    private static ParameterTry[] BoxTries(FamilyShape before, string x, string y, string z) =>
    [
        new(x, false, 300 * Mm, 400 * Mm, before, Box(400, 500, 200)), new(y, false, 500 * Mm, 600 * Mm, before, Box(300, 600, 200)), new(z, false, 200 * Mm, 300 * Mm, before, Box(300, 500, 300)),
    ];

    [Theory]
    [InlineData("Length", "Width", "Height")]
    [InlineData("長さ", "幅", "高さ")]
    [InlineData("Dài", "Rộng", "Cao")]
    [InlineData("a", "Width", "Height")] // the last one is what is left
    public void ABox_IsReadByTheDirectionsItsParametersChange(string x, string y, string z)
    {
        var before = Box(300, 500, 200);
        var found = SleeveParameters.Find(before, BoxTries(before, x, y, z), NoNames, out var why)!;
        Assert.Equal(string.Empty, why);
        Assert.Equal((x, y, z), (found.Length.Name, found.Width!.Name, found.Height!.Name));
        Assert.Equal((1.0, 1.0), (found.Axis.X, found.Across.Y));
        Assert.Equal(450, found.Width.ExactValue(450 * Mm) / Mm, 6);
    }

    [Fact]
    public void ABoxWithUnknownNames_IsNotGuessed_ButNamingTheParametersSettlesIt()
    {
        var before = Box(300, 500, 200);
        var tries = BoxTries(before, "A", "B", "C");
        Assert.Null(SleeveParameters.Find(before, tries, NoNames, out var why));
        Assert.Contains("which parameter is the length and which the width and which the height", why);
        Assert.Contains("'A' changes the size along x of the family", why);
        var found = SleeveParameters.Find(before, tries, new Dictionary<string, string> { ["length"] = "C", ["width"] = "A" }, out _)!;
        Assert.Equal((1.0, "B"), (found.Axis.Z, found.Height!.Name));
    }

    [Fact]
    public void ASquareSleeve_HasOneParameterForBothSides()
    {
        var before = Box(300, 200, 200);
        ParameterTry[] tries = [new("L", false, 300 * Mm, 400 * Mm, before, Box(400, 200, 200)), new("S", false, 200 * Mm, 250 * Mm, before, Box(300, 250, 250))];
        var found = SleeveParameters.Find(before, tries, new Dictionary<string, string> { ["length"] = "L", ["width"] = "S", ["height"] = "S" }, out var why)!;
        Assert.Equal(string.Empty, why);
        Assert.Equal((1.0, 1.0, "S", "S"), (found.Axis.X, found.Across.Y, found.Width!.Name, found.Height!.Name));
    }

    // ---- hangers ----

    /// <summary>A ring along y with a rod up; the insertion point is on the axis of the ring, or at the top.</summary>
    private static FamilyShape Ring(double diameter, double rod, bool fromTop = false)
    {
        var z = fromTop ? -rod : 0;
        return FamilyShape.Of([.. Tube(P(0, -15, z), Y, 30, diameter), .. Tube(P(0, -15, z), Y, 30, diameter + 6), .. Tube(P(0, 0, z + (diameter / 2)), Z, rod - (diameter / 2), 10)], [], ringOnly: true)!;
    }

    /// <summary>A bar 40 deep and 5 thick on two rods, across x.</summary>
    private static FamilyShape Trapeze(double width, double rod) => FamilyShape.Of([], [P(-width / 2, -20, -5), P(width / 2, 20, rod)], [new Shelf(0, width * 40 * Mm * Mm), new Shelf(rod * Mm, 50 * Mm * Mm)], ringOnly: true)!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARingHanger_HoldsTheAxis_AndItsRodIsFound(bool fromTop)
    {
        var before = Ring(114.3, 500, fromTop);
        var shape = HangerShape.Of(before)!;
        Assert.True(shape.HasRing);
        Assert.Equal(500, shape.Height / Mm, 6);
        Assert.Equal(1, Math.Abs(shape.Along.Y), 9);
        Assert.False(shape.IsUpsideDown);

        var problems = new List<string>();
        var (rod, diameter, width) = HangerShape.Find(before,
            [new("H", false, 500 * Mm, 600 * Mm, before, Ring(114.3, 600, fromTop)), new("D", false, 114.3 * Mm, 164.3 * Mm, before, Ring(164.3, 500, fromTop))], NoNames, problems);
        Assert.Empty(problems);
        Assert.Equal(("H", "D"), (rod!.Name, diameter!.Name));
        Assert.Null(width);
        Assert.Equal(735.5, rod.ExactValue(735.5 * Mm) / Mm, 6);
        var pipe = new RunBody(P(0, 0, 2700), P(0, 5000, 2700), true, 114.3 * Mm, 0);
        Assert.Equal(2700, shape.HoldsRunAt(pipe, P(0, 100, 2700)) / Mm, 6);
    }

    [Fact]
    public void ATrapeze_CarriesTheRunOnItsBar()
    {
        var before = Trapeze(600, 400);
        var shape = HangerShape.Of(before)!;
        Assert.False(shape.HasRing);
        Assert.Equal((0.0, 400.0), (Math.Round(shape.HoldsAt / Mm, 6), Math.Round(shape.Height / Mm, 6)));
        Assert.Equal(1, shape.Along.Y);

        var problems = new List<string>();
        var (rod, diameter, width) = HangerShape.Find(before,
            [new("Rod", false, 400 * Mm, 500 * Mm, before, Trapeze(600, 500)), new("W", false, 600 * Mm, 700 * Mm, before, Trapeze(700, 400))], NoNames, problems);
        Assert.Equal(("Rod", "W"), (rod!.Name, width!.Name));
        Assert.Null(diameter);
        Assert.Empty(problems);

        var duct = new RunBody(P(0, 0, 3000), P(0, 5000, 3000), false, 400 * Mm, 200 * Mm, X, 25 * Mm);
        Assert.Equal(3000 - 125, shape.HoldsRunAt(duct, P(0, 100, 3000)) / Mm, 6);
        Assert.Equal(450 + 100, HangerShape.BarFor(duct) / Mm, 6);
    }

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    [Theory]
    [InlineData(60, 216.3, "its ring is 60 mm wide inside and the run needs 216.3 mm: pass a type for this size, or name the parameter of the ring in rule.params.diameter", null)]
    [InlineData(216.3, 216.3, null, null)]
    [InlineData(215.5, 216.3, null, null)] // less than a millimetre
    [InlineData(230, 216.3, null, null)]
    [InlineData(216.3, 60.5, null, "its ring is 155.8 mm wider than the run, which does not rest in it")]
    public void ARingOfAnotherSize_IsNoHangerForTheRun(double ring, double pipe, string? misfit, string? doubt)
    {
        var shape = HangerShape.Of(Ring(ring, 500))!;
        var run = new RunBody(P(0, 0, 2700), P(0, 5000, 2700), true, pipe * Mm, 0);
        Assert.Equal((misfit, doubt), (shape.Misfit(run, Unit), shape.Doubt(run, Unit)));
    }

    [Fact]
    public void ARing_CountsTheInsulation_AndTheCornersOfADuct()
    {
        var shape = HangerShape.Of(Ring(120, 500))!;
        Assert.Contains("needs 154.3 mm", shape.Misfit(new RunBody(P(0, 0, 0), P(0, 5000, 0), true, 114.3 * Mm, 0, insulation: 20 * Mm), Unit));
        var duct = new RunBody(P(0, 0, 0), P(0, 5000, 0), false, 120 * Mm, 90 * Mm, X);
        Assert.Equal(150, HangerShape.RingFor(duct) / Mm, 6);
        Assert.Contains("needs 150 mm", shape.Misfit(duct, Unit));
    }

    [Fact]
    public void ABarThatIsTooShort_IsFound_AlsoUnderARunThatLiesAskew()
    {
        // the bar of 550 x 40 turned by 45 degrees: its box in x and y is only 417 wide
        var (c, s) = (Math.Sqrt(0.5), Math.Sqrt(0.5));
        FamilyShape Turned(double width) => FamilyShape.Of([], new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }
            .Select(k => (U: k.Item1 * width / 2, V: k.Item2 * 20.0)).Select(k => P((k.U * c) - (k.V * s), (k.U * s) + (k.V * c), 0)).Append(P(0, 0, 400)).ToList(), [new Shelf(0, 1)], ringOnly: true)!;
        var along = new P3(-s, c, 0);
        RunBody Duct(double width) => new(P(0, 0, 0), along * (5000 * Mm), false, width * Mm, 200 * Mm, new P3(c, s, 0));
        var shape = HangerShape.Of(Turned(550))!;
        Assert.Null(shape.Misfit(Duct(450), Unit));
        Assert.Null(shape.Doubt(Duct(450), Unit));
        Assert.Equal("it is only 10 mm wider than the run: check that its rods clear it", shape.Doubt(Duct(540), Unit));
        Assert.Equal("it is 550 mm wide and the run needs 600 mm: pass a wider type, or name the parameter of its width in rule.params.width", shape.Misfit(Duct(600), Unit));
    }

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(0, 45, 0, true)] // the same place along the run
    [InlineData(0, 60, 0, false)]
    [InlineData(40, 0, 0, false)] // the next pipe of a rack
    [InlineData(0, 0, 40, false)]
    [InlineData(1, 0, 1, true)]
    public void AHangerThatIsThereAlready_IsFoundOnItsOwnRunOnly(double beside, double along, double above, bool same)
    {
        var run = new RunBody(P(0, 0, 0), P(0, 5000, 0), true, 21.7 * Mm, 0);
        Assert.Equal(same, HangerShape.Of(Ring(21.7, 500))!.StandsAt(run, P(-beside, -along, -above)));

        var bar = HangerShape.Of(Trapeze(200, 400))!; // its bar is at 0, so the axis of the run is half a pipe higher
        Assert.Equal(same, bar.StandsAt(run, P(-beside, -along, (21.7 / 2) - above)));
    }

    [Fact]
    public void WhyAPlaceGetsNoSecondHanger_NamesTheOneThere()
    {
        Assert.Equal("has the hanger 7 already", HangerShape.Taken(7, false, true, null));
        Assert.Equal("has the stand-in 7 already", HangerShape.Taken(7, true, false, null));
        Assert.Equal("has the stand-in 7 already: delete it and send this item again to put the family there", HangerShape.Taken(7, true, true, null));
        Assert.Equal("has the hanger 7 already, but its ring is too small", HangerShape.Taken(7, false, true, "its ring is too small"));
    }

    [Fact]
    public void ARingOnAShortSupport_IsUpsideDown_AndWrongNamesAreTold()
    {
        var standing = FamilyShape.Of([.. Tube(P(0, -15, 500), Y, 30, 100), .. Tube(P(0, 0, 0), Z, 450, 10)], [], ringOnly: true)!;
        Assert.True(HangerShape.Of(standing)!.IsUpsideDown);

        var before = Ring(100, 500);
        var problems = new List<string>();
        HangerShape.Find(before, [new("H", false, 500 * Mm, 600 * Mm, before, Ring(100, 600)), new("X", false, 1, 2, before, before)],
            new Dictionary<string, string> { ["rod"] = "X", ["width"] = "H", ["diameter"] = "Ø" }, problems);
        Assert.Contains("rule.params.rod: 'X' does not change it; these do: 'H'", problems);
        Assert.Contains("rule.params.width: this hanger has a ring: name diameter", problems);
        Assert.Contains("rule.params.diameter: 'Ø' is no length parameter of this family that can be changed", problems);
    }
}
