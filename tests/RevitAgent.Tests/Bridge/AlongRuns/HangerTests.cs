using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>Hangers of model_create_elements without Revit: where they stand along a run and what is above them. Lengths in mm, the code works in feet.</summary>
public class HangerTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static HangerRow Row(double length, double spacing, double fromEnd = 300, double fromFitting = 100, params (double, double)[] blocked) =>
        HangerRow.Along(length * Mm, blocked.Select(b => (b.Item1 * Mm, b.Item2 * Mm)), spacing * Mm, fromEnd * Mm, fromFitting * Mm);

    private static double[] Places(HangerRow row) => row.Places.Select(p => Math.Round(p / Mm, 3)).ToArray();

    private static HangerRun Run(long id, double from, double to, double size = 100, double y = 0, long chain = 1) => new(id, chain, new RunBody(P(from, y, 0), P(to, y, 0), true, size * Mm, 0), size * Mm);

    // ---- places along a line ----

    [Theory]
    [InlineData(6000, 2000, new[] { 300.0, 2100, 3900, 5700 })]
    [InlineData(4600, 2000, new[] { 300.0, 2300, 4300 })] // exactly two spacings
    [InlineData(4600.4, 2000, new[] { 300.0, 2300.2, 4300.4 })] // less than half a millimetre is no reason for one more
    [InlineData(4610, 2000, new[] { 300.0, 1636.667, 2973.333, 4310 })]
    [InlineData(1000, 2000, new[] { 300.0, 700 })]
    [InlineData(600, 2000, new[] { 300.0 })]
    [InlineData(400, 2000, new[] { 200.0 })]
    public void TheEndsComeFirst_AndTheRestIsSharedEvenly(double length, double spacing, double[] places)
    {
        var row = Row(length, spacing);
        Assert.Equal(places, Places(row));
        Assert.True(row.IsWithin);
        Assert.Null(row.Why);
        Assert.True(row.LargestSpacing <= (spacing + 0.51) * Mm);
    }

    [Fact]
    public void AShortStub_HasNoHanger_AndSaysWhy()
    {
        var row = Row(150, 2000);
        Assert.Empty(row.Places);
        Assert.Equal("shorter than twice from_fitting", row.Why);
        Assert.False(row.IsWithin);
        Assert.Equal(150, row.LargestGap / Mm, 6);
    }

    [Fact]
    public void AFittingAtTheIdealPlace_MovesTheHangerBesideIt()
    {
        var row = Row(6000, 2000, blocked: (2050, 2250));
        Assert.Equal([300, 2050, 3900, 5700], Places(row));
        Assert.Equal(1850, row.LargestSpacing / Mm, 3);
        Assert.True(row.IsWithin);
    }

    [Fact]
    public void WhereMovingWouldBreakTheSpacing_OneMoreHangerIsAdded()
    {
        var row = Row(4600, 2000, blocked: (2200, 2600)); // the only place for three hangers is 2300
        Assert.True(row.IsWithin);
        Assert.Equal(4, row.Places.Count);
        Assert.All(row.Places, p => Assert.False(p > 2200.01 * Mm && p < 2599.99 * Mm));
        Assert.True(row.LargestSpacing <= 2000 * Mm);
    }

    [Fact]
    public void AWallWiderThanTheSpacing_LeavesAGap_ThatIsTold()
    {
        var row = Row(9000, 2000, blocked: (3000, 6000));
        Assert.False(row.IsWithin);
        Assert.Equal("fittings or hosts leave no free place within the spacing", row.Why);
        Assert.Equal(3000, row.LargestGap / Mm, 3);
        Assert.Contains(3000.0, Places(row));
        Assert.Contains(6000.0, Places(row));
        var gaps = row.Places.Skip(1).Zip(row.Places, (b, a) => (b - a) / Mm).ToList();
        Assert.Single(gaps, g => g > 2000.5); // only the wall
    }

    [Theory] // the first free place is behind a wall, so the end hangs farther out than the spacing allows
    [InlineData(6000, 2000, 0, 2500, 2500)]
    [InlineData(6000, 2000, 3400, 6000, 2600)]
    [InlineData(3000, 2000, 0, 2750, 2750)] // a single hanger
    [InlineData(500, 200, 0, 0, 250)] // a spacing smaller than from_end
    public void AnEndPieceLongerThanTheSpacing_IsTold(double length, double spacing, double from, double to, double gap)
    {
        var row = Row(length, spacing, blocked: (from, to));
        Assert.Equal("from an end of the line to its next hanger is more than the spacing", row.Why);
        Assert.False(row.IsWithin);
        Assert.Equal(gap, row.LargestGap / Mm, 3);
    }

    [Fact]
    public void AnEndPieceAsLongAsTheSpacing_IsRight()
    {
        var row = Row(6000, 2000, blocked: (0, 2000.4));
        Assert.Null(row.Why);
        Assert.True(row.IsWithin);
    }

    [Fact]
    public void TheEndsOfTheLine_KeepTheirDistance_AlsoWhenTheyAreBlocked()
    {
        Assert.Equal([500, 2700], Places(Row(3000, 2500, blocked: (0, 500))));
        Assert.Empty(Places(Row(3000, 2500, blocked: (-100, 3100))));
    }

    [Fact]
    public void NoHangerStandsInABlockedPart_AndNoSpacingIsBroken_WhateverTheNumbers()
    {
        var random = new Random(7);
        for (var i = 0; i < 2000; i++)
        {
            var length = random.Next(100, 20000);
            var spacing = random.Next(900, 4000);
            var blocked = Enumerable.Range(0, random.Next(0, 6)).Select(_ => (From: (double)random.Next(-200, length), Size: random.Next(20, 700))).Select(b => (b.From, b.From + b.Size)).ToArray();
            var row = Row(length, spacing, blocked: blocked);
            Assert.All(row.Places, p => Assert.InRange(p / Mm, 100 - 0.001, length - 100 + 0.001));
            Assert.All(row.Places, p => Assert.DoesNotContain(blocked, b => p / Mm > b.Item1 + 0.001 && p / Mm < b.Item2 - 0.001));
            Assert.Equal(row.Places.Order(), row.Places);
            Assert.Equal(row.Places.Count, row.Places.Distinct().Count());
            if (row.Why == null)
            {
                Assert.True(row.LargestGap <= (spacing + 0.51) * Mm, $"case {i}: {row.LargestGap / Mm} > {spacing}");
                Assert.True(row.IsWithin);
            }
        }
    }

    [Theory] // a drain that goes down into the ground: walls leave little room, and the rule put two hangers 187 apart
    [InlineData(1186, 2500, new[] { 573.85 }, new[] { 0.0, 480.3, 667.4, 1186 })]
    [InlineData(645, 2000, new[] { 322.5 }, new double[0])] // 45 apart, one does
    [InlineData(710, 2000, new[] { 300.0, 410 }, new double[0])]
    [InlineData(1186, 900, new[] { 480.3, 667.4 }, new[] { 0.0, 480.3, 667.4, 1186 })] // one in the middle would leave more than half the spacing at an end
    public void TwoHangersPushedTogether_BecomeOne_WhenThatIsEnough(double length, double spacing, double[] places, double[] blocked) =>
        Assert.Equal(places, Places(Row(length, spacing, blocked: blocked.Chunk(2).Select(b => (b[0], b[1])).ToArray())));

    [Fact] // between other hangers one goes only when the spacing is kept without it
    public void HangersInTheMiddle_StayWhenTheSpacingNeedsBoth()
    {
        Assert.Equal([300, 2100, 2300, 4100], Places(Row(4400, 1850, blocked: [(400, 2100), (2300, 4000)])));
        Assert.Equal([300, 2200, 4100], Places(Row(4400, 1900, blocked: [(400, 2100), (2300, 4000)])));
    }

    // ---- lines ----

    [Fact]
    public void PiecesWithACouplingOrATeeBetweenThem_AreOneLine()
    {
        var line = Assert.Single(HangerLine.Of([Run(2, 4060, 8000), Run(1, 0, 4000), Run(3, 12000, 8000)], (_, _) => true));
        Assert.Equal(12000, line.Length / Mm, 3);
        Assert.Equal([1L, 2, 3], line.Pieces.Select(p => p.Id).Order());
        var coupling = line.Fittings.OrderByDescending(f => f.To - f.From).First();
        Assert.Equal(60, (coupling.To - coupling.From) / Mm, 3);

        var row = line.Row(2000 * Mm, 300 * Mm, 100 * Mm);
        Assert.True(row.IsWithin);
        var places = row.Places.Select(p => line.Point(p).X / Mm).ToList();
        Assert.All(places, x => Assert.False(x > 3900.01 && x < 4159.99, $"{x} is at the coupling"));
        Assert.All(places, x => Assert.False(x > 7900.01 && x < 8099.99, $"{x} is at the joint"));
        Assert.Equal(1, line.PieceAt(line.At(P(1000, 0, 0))).Id);
        Assert.Equal(2, line.PieceAt(line.At(P(6000, 0, 0))).Id);
    }

    [Fact]
    public void AnotherSize_AnotherAxis_OrNoConnection_StartsANewLine()
    {
        HangerRun[] runs = [Run(1, 0, 4000), Run(2, 4000, 8000, size: 80), Run(3, 0, 4000, y: 500), Run(4, 8000, 9000)];
        Assert.Equal(4, HangerLine.Of(runs, (a, b) => (a, b) is (1, 2) or (2, 1) or (1, 3) or (3, 1)).Count);
        Assert.Equal(3, HangerLine.Of(runs, (_, _) => true).Count); // 1 and 4
        Assert.Equal(4, HangerLine.Of(runs, (_, _) => false).Count);
    }

    [Fact]
    public void ARiser_IsNoLineForHangers()
    {
        static HangerLine Line(P3 to) => HangerLine.Of([new HangerRun(1, 1, new RunBody(P(0, 0, 0), to, true, 0.1, 0), 0.1)], (_, _) => true)[0];
        Assert.True(Line(P(0, 0, 3000)).IsRiser);
        Assert.False(Line(P(3000, 0, 60)).IsRiser);
    }

    [Fact]
    public void AWall_BlocksItsPartOfTheLine()
    {
        var line = HangerLine.Of([Run(1, 0, 6000)], (_, _) => true)[0];
        line.Block(line.At(P(2300, 0, 0)), line.At(P(2000, 0, 0)));
        Assert.DoesNotContain(line.Row(2000 * Mm, 300 * Mm, 100 * Mm).Places, p => p / Mm > 2000.01 && p / Mm < 2299.99);
    }

    // ---- the rule ----

    [Fact]
    public void TheSpacing_ComesFromTheTableOfTheCaller()
    {
        var problems = new List<string>();
        var rule = HangerRule.Read(WireJson.Parse("""{"spacing":[[100,3000],[40,2000]],"from_end":500}"""), Mm, problems)!;
        Assert.Empty(problems);
        Assert.Equal(2000, rule.SpacingFor(25 * Mm)!.Value / Mm, 6);
        Assert.Equal(3000, rule.SpacingFor(100 * Mm)!.Value / Mm, 6);
        Assert.Null(rule.SpacingFor(125 * Mm));
        Assert.Equal(100, rule.LargestSize / Mm, 6);
        Assert.Equal((500.0, 100.0), (Math.Round(rule.FromEnd / Mm, 6), Math.Round(rule.FromFitting / Mm, 6)));
        Assert.Equal("from_fitting", Assert.Single(rule.Chosen).Key); // a default is told

        Assert.Equal(1800, HangerRule.Read(WireJson.Parse("""{"spacing":1800}"""), Mm, problems)!.SpacingFor(9)!.Value / Mm, 6);
    }

    [Theory]
    [InlineData("""{}""", "rule.spacing must be the largest distance")]
    [InlineData("""{"spacing":[2000]}""", "rule.spacing must be the largest distance")]
    [InlineData("""{"spacing":2000,"from_end":50}""", "must not be smaller than rule.from_fitting")]
    [InlineData("""{"spacing":2000,"sizes":[100]}""", "rule has unknown sizes; allowed: spacing, from_end")]
    [InlineData("""{"spacing":2000,"params":{"length":"L"}}""", "keys: rod, diameter, width")]
    [InlineData("""{"spacing":2000,"reach":0}""", "rule.reach must be a number above 0")]
    public void AWrongRule_IsToldWithTheFix(string json, string expected) => Assert.Contains(expected, string.Join("; ", HangerRule.Problems(json, "mm")));

    // ---- what is above ----

    private static List<HostFace> Slab(double z, double thickness, double x0 = -5000, double x1 = 5000)
    {
        HostFace Face(double at, double sign) => HostFace.Flat(P(0, 0, at), new P3(0, 0, sign), [new[] { P(x0, -5000, at), P(x1, -5000, at), P(x1, 5000, at), P(x0, 5000, at) }]);
        return [Face(z + thickness, 1), Face(z, -1)];
    }

    [Fact]
    public void TheRodEnds_AtTheLowestUndersideAbove()
    {
        var (slab, beam) = (Slab(3000, 200), Slab(2600, 400, 1000, 1400));
        double? At(double x, double z, double reach = 5000) => StructureAbove.Underside(P(x, 0, z), [slab, beam], reach * Mm, out _)?.Z / Mm;
        Assert.Equal(3000, At(0, 2000)!.Value, 6);
        Assert.Equal(2600, At(1200, 2000)!.Value, 6);
        Assert.Equal(1, StructureAbove.Underside(P(1200, 0, 2000), [slab, beam], 5000 * Mm, out _)!.Value.Host);
        Assert.Null(At(0, 2000, reach: 900));
        Assert.Null(At(0, 3500)); // above everything
    }

    [Fact]
    public void APointInsideAHost_IsNoPlaceForAHanger()
    {
        Assert.Null(StructureAbove.Underside(P(0, 0, 3100), [Slab(3000, 200), Slab(4000, 200)], 5000 * Mm, out var inside));
        Assert.True(inside);
    }

    [Fact]
    public void AnOpeningInTheSlab_IsNoUnderside()
    {
        IReadOnlyList<P3> Square(double half, double z) => [P(-half, -half, z), P(half, -half, z), P(half, half, z), P(-half, half, z)];
        var slab = new List<HostFace> { HostFace.Flat(P(0, 0, 3000), new P3(0, 0, -1), [Square(5000, 3000), Square(300, 3000)]), HostFace.Flat(P(0, 0, 3200), new P3(0, 0, 1), [Square(5000, 3200), Square(300, 3200)]) };
        Assert.Null(StructureAbove.Underside(P(0, 0, 2000), [slab], 5000 * Mm, out var inside));
        Assert.False(inside);
        Assert.Equal(3000, StructureAbove.Underside(P(1000, 0, 2000), [slab], 5000 * Mm, out _)!.Value.Z / Mm, 6);
    }
}
