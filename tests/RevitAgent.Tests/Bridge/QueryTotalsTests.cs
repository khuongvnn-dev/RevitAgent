using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>The arithmetic of groups and totals: exact, the same in every order, and honest about what is no number.</summary>
public class QueryTotalsTests
{
    private const double Foot = 304.8;

    [Fact]
    public void Totals_CoverEveryElement_InBothUnits()
    {
        var o = Totals([Mm(1000), Mm(2500.5), Mm(300)]);

        Assert.Equal(3800.5, o["sum"]);
        Assert.Equal(300d, o["min"]);
        Assert.Equal(2500.5, o["max"]);
        Assert.Equal("millimeters", o["unit"]);
        Assert.Equal(3L, o["min_id"]);
        Assert.Equal(2L, o["max_id"]);
        Assert.Equal(3, o["with_value"]);
        Assert.Equal(0, o["without_value"]);
        var metric = Assert.IsType<WireObject>(o["metric"]);
        Assert.Equal(3800.5, metric["sum"]);
        Assert.Equal("mm", metric["unit"]);
    }

    [Fact]
    public void Totals_AProjectInFeet_AlsoGetsMillimetres()
    {
        var o = Totals([Feet(10), Feet(5.5)]);

        Assert.Equal((15.5, "feet"), (o["sum"], o["unit"]));
        Assert.Equal(4724.4, ((WireObject)o["metric"]!)["sum"]);
    }

    [Fact]
    public void Sum_KeepsWhatPlainAdditionLoses()
    {
        // 0.1 ten thousand times is 1000.0000000001588 with plain addition; 1e16 + 1 - 1e16 is 0.
        var sum = default(QueryTotals.ExactSum);
        for (var i = 0; i < 10_000; i++)
        {
            sum.Add(0.1);
        }

        Assert.Equal(1000d, sum.Value);
        var big = default(QueryTotals.ExactSum);
        foreach (var x in new[] { 1e16, 1, -1e16 })
        {
            big.Add(x);
        }

        Assert.Equal(1d, big.Value);
    }

    [Fact]
    public void Result_DoesNotDependOnTheOrderOfTheElements()
    {
        var random = new Random(7);
        var elements = Enumerable.Range(1, 2000)
            .Select(i => (Id: (long)i, Key: QueryValue.OfText("Level " + random.Next(1, 13)), Value: random.Next(10) == 0 ? QueryValue.Nothing : Mm(random.NextDouble() * 10_000)))
            .ToList();

        string Run(IEnumerable<(long Id, QueryValue Key, QueryValue Value)> list)
        {
            var totals = new QueryTotals(["level"], ["Length"]);
            foreach (var e in list)
            {
                totals.Add(e.Id, [e.Key], [e.Value]);
            }

            return WireJson.Serialize(totals.ToWire());
        }

        var expected = Run(elements);
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(expected, Run(elements.OrderBy(_ => random.Next())));
        }
    }

    [Fact]
    public void ElementsWithoutAValue_AreCountedApart_NeverAsZero()
    {
        var o = Totals([Mm(100), QueryValue.Nothing, null, Mm(300)]);

        Assert.Equal(400d, o["sum"]);
        Assert.Equal(100d, o["min"]);
        Assert.Equal(2, o["with_value"]);
        Assert.Equal(2, o["without_value"]);
    }

    [Fact]
    public void NoValueAtAll_HasNoSum()
    {
        var o = Totals([QueryValue.Nothing, null]);

        Assert.True(o.ContainsKey("sum"));
        Assert.Null(o["sum"]);
        Assert.False(o.ContainsKey("min"));
        Assert.Equal(2, o["without_value"]);
    }

    [Fact]
    public void TextsAndChoices_AreNoNumbers()
    {
        var o = Totals([Mm(100), QueryValue.OfText("12"), QueryValue.OfText("300 x 200"), QueryValue.OfInteger(3, "Fine")]);

        Assert.Equal(100d, o["sum"]);
        Assert.Equal(1, o["with_value"]);
        Assert.Equal(3, o["not_a_number"]);
        Assert.Equal("12", o["not_a_number_example"]);
    }

    [Fact]
    public void ARoomThatIsNotEnclosed_HasNoArea()
    {
        // Revit stores 0 and shows a word.
        var o = Totals([Mm(100), QueryValue.OfNumber(0, 0, "millimeters", 0, "mm", shown: () => "Not Enclosed"), QueryValue.OfNumber(0, 0, "millimeters", 0, "mm", shown: () => "0.00 m2")]);

        Assert.Equal(2, o["with_value"]);
        Assert.Equal(0d, o["min"]);
        Assert.Equal(1, o["not_a_number"]);
        Assert.Equal("Not Enclosed", o["not_a_number_example"]);
    }

    [Fact]
    public void MixedUnits_AreAnErrorWithOneTotalPerUnit()
    {
        var o = Totals([Mm(100), Mm(50), QueryValue.OfNumber(2, 2, "squareMeters", 2, "m2")]);

        Assert.Contains("mixed units", (string?)o["error"]);
        Assert.False(o.ContainsKey("sum"));
        var units = Assert.IsType<List<object?>>(o["by_unit"]).Cast<WireObject>().ToList();
        Assert.Equal(new object?[] { "millimeters", "squareMeters" }, units.Select(u => u["unit"]));
        Assert.Equal(new object?[] { 150d, 2d }, units.Select(u => u["sum"]));
        Assert.Equal(new object?[] { 2, 1 }, units.Select(u => u["with_value"]));
        Assert.Equal(3, o["with_value"]);
    }

    [Fact]
    public void Temperatures_HaveNoSum_ButAMinAndMax()
    {
        var o = Totals([QueryValue.OfNumber(293.15, 20, "celsius", 20, "C"), QueryValue.OfNumber(295.15, 22, "celsius", 22, "C")]);

        Assert.False(o.ContainsKey("sum"));
        Assert.Equal((20d, 22d), (o["min"], o["max"]));
        Assert.False(((WireObject)o["metric"]!).ContainsKey("sum"));
    }

    [Fact]
    public void YesNo_AddsUpToTheNumberOfYes_AndACountHasNoUnit()
    {
        var yes = Totals([QueryValue.OfYesNo(true), QueryValue.OfYesNo(false), QueryValue.OfYesNo(true)]);
        var count = Totals([QueryValue.OfInteger(16, "16"), QueryValue.OfInteger(1234, "1.234"), QueryValue.OfInteger(-2, null)]);

        Assert.Equal((2d, "yes"), (yes["sum"], yes["unit"]));
        Assert.Equal((1248d, "none"), (count["sum"], count["unit"]));
        Assert.False(count.ContainsKey("metric"));
    }

    [Fact]
    public void Groups_AreSortedAsPeopleSort_WithoutValueLast()
    {
        var o = Groups([QueryValue.OfText("Level 10"), QueryValue.Nothing, QueryValue.OfText("Level 2"), QueryValue.OfText("level 1"), QueryValue.OfText("Level 2")]);

        Assert.Equal(new object?[] { "level 1", "Level 2", "Level 10", null }, Keys(o));
        Assert.Equal(new object?[] { 1, 2, 1, 1 }, Rows(o).Select(g => g["elements"]));
    }

    [Fact]
    public void Groups_NumbersAreSortedByValue_AndMadeOfRoundedNumbers()
    {
        // 100 mm that went through feet and back is still one size.
        var o = Groups([Mm(100), Feet2(100 / Foot), Feet2(100 / Foot * (1 + 1e-15)), Mm(25), Mm(1000)]);

        var keys = Keys(o).Cast<WireObject>().ToList();
        Assert.Equal(new object?[] { 25d, 100d, 1000d }, keys.Select(k => k["number"]));
        Assert.Equal(new object?[] { 1, 3, 1 }, Rows(o).Select(g => g["elements"]));
        Assert.All(keys, k => Assert.Equal("millimeters", k["unit"]));
    }

    [Fact]
    public void Groups_AnEmptyTextAndNoTextAreOneGroup() =>
        Assert.Equal(2, Assert.Single(Rows(Groups([QueryValue.OfText(""), QueryValue.OfText(null, false)])))["elements"]);

    [Fact]
    public void Groups_ReferencesAreTheSameElement_NotTheSameName()
    {
        var o = Groups([QueryValue.OfReference(5, "Standard"), QueryValue.OfReference(9, "Standard"), QueryValue.OfReference(5, "Standard")]);

        Assert.Equal(new object?[] { 5L, 9L }, Keys(o).Cast<WireObject>().Select(k => k["id"]));
    }

    [Fact]
    public void Groups_TheirTotalsAddUpToTheWhole()
    {
        var totals = new QueryTotals(["type", "Phase"], ["Length", "Area"]);
        for (var i = 1; i <= 9; i++)
        {
            totals.Add(i, [QueryValue.OfReference(i % 3, "T" + (i % 3)), QueryValue.OfText(i % 2 == 0 ? "New" : "Old")], [Mm(i * 0.1), i > 5 ? QueryValue.Nothing : QueryValue.OfNumber(i, i)]);
        }

        var o = totals.ToWire();
        Assert.Equal(9, o["elements"]);
        Assert.Equal(6, o["groups_total"]);
        Assert.Equal(false, o["groups_truncated"]);
        Assert.Equal(4.5, ((WireObject)((WireObject)o["totals"]!)["Length"]!)["sum"]);
        Assert.Equal(4.5, Rows(o).Sum(g => (double?)((WireObject)((WireObject)g["totals"]!)["Length"]!)["sum"])!.Value, 9);
        Assert.Equal(new[] { "type", "Phase" }, ((WireObject)Rows(o)[0]["key"]!).Keys);
        Assert.Equal(4, Rows(o).Sum(g => (int)((WireObject)((WireObject)g["totals"]!)["Area"]!)["without_value"]!));
    }

    [Fact]
    public void Groups_TooMany_AreCut_ButTheTotalIsNot()
    {
        var totals = new QueryTotals(["Mark"], ["Length"]);
        for (var i = 0; i < QueryTotals.MaxGroups + 100; i++)
        {
            totals.Add(i, [QueryValue.OfText("D" + i)], [Mm(1)]);
        }

        var o = totals.ToWire();
        Assert.Equal(QueryTotals.MaxGroups, Rows(o).Count);
        Assert.Equal(QueryTotals.MaxGroups + 100, o["groups_total"]);
        Assert.Equal(true, o["groups_truncated"]);
        Assert.Equal(QueryTotals.MaxGroups + 100d, ((WireObject)((WireObject)o["totals"]!)["Length"]!)["sum"]);
    }

    [Fact]
    public void Totals_WithoutGroupBy_HaveNoGroups()
    {
        var totals = new QueryTotals([], ["Length"]);
        totals.Add(1, [], [Mm(1)]);

        Assert.Equal(new[] { "elements", "totals" }, totals.ToWire().Keys);
    }

    [Fact]
    public void GroupBy_WithoutTotals_Counts()
    {
        var o = Groups([QueryValue.OfYesNo(true), QueryValue.OfYesNo(false), QueryValue.OfYesNo(true)]);

        Assert.False(o.ContainsKey("totals"));
        Assert.Equal(new object?[] { false, true }, Keys(o));
        Assert.Equal(new object?[] { 1, 2 }, Rows(o).Select(g => g["elements"]));
    }

    [Theory]
    [InlineData("Level 2", "Level 10", -1)]
    [InlineData("P-007", "P-7", 0)]
    [InlineData("a", "B", -1)]
    [InlineData("Level", "Level 1", -1)]
    [InlineData("10", "9", 1)]
    public void CompareText_ReadsNumbersInTexts(string a, string b, int expected) => Assert.Equal(expected, Math.Sign(QueryTotals.CompareText(a, b)));

    [Theory]
    [InlineData(-0.0000001, 0)]
    [InlineData(1.0000005, 1.000001)]
    [InlineData(2743.2000000000003, 2743.2)]
    public void Round_IsSixDecimals_AndNeverMinusZero(double value, double expected)
    {
        Assert.Equal(expected, QueryTotals.Round(value));
        Assert.False(double.IsNegative(QueryTotals.Round(-0.0000001)));
    }

    [Fact]
    public void OfMember_ReadsWhatAMemberPathGives()
    {
        Assert.Equal((QueryKind.Number, QueryValue.Internal), (QueryValue.OfMember(0.656).Kind, QueryValue.OfMember(0.656).Unit));
        Assert.Equal(QueryKind.Whole, QueryValue.OfMember(100).Kind);
        Assert.Equal(QueryKind.YesNo, QueryValue.OfMember(true).Kind);
        Assert.Equal(7L, QueryValue.OfMember(new WireObject { { "id", 7L }, { "name", "Level 1" } }).Id);
        Assert.Null(QueryValue.OfMember(new WireObject { { "id", -1L }, { "name", null } }).Id);
        Assert.Equal(QueryKind.None, QueryValue.OfMember(new WireObject { { "id", -1L }, { "name", null } }).Kind);
        var connectors = QueryValue.OfMember(new WireObject { { "items", new List<object?> { 1, 2 } }, { "count", 2 }, { "truncated", false } });
        Assert.Equal((QueryKind.Whole, 2d), (connectors.Kind, connectors.Number));
        Assert.Equal(QueryKind.Other, QueryValue.OfMember(new WireObject { { "x", 1d } }).Kind);
        Assert.Equal(QueryKind.None, QueryValue.OfNumber(double.NaN, double.NaN).Kind);
    }

    private static QueryValue Mm(double mm) => QueryValue.OfNumber(mm / Foot, mm, "millimeters", mm, "mm");

    private static QueryValue Feet2(double feet) => QueryValue.OfNumber(feet, feet * Foot, "millimeters", feet * Foot, "mm");

    private static QueryValue Feet(double feet) => QueryValue.OfNumber(feet, feet, "feet", feet * Foot, "mm");

    private static WireObject Totals(IEnumerable<QueryValue?> values)
    {
        var totals = new QueryTotals([], ["Length"]);
        var id = 1L;
        foreach (var v in values)
        {
            totals.Add(id++, [], [v]);
        }

        return (WireObject)((WireObject)totals.ToWire()["totals"]!)["Length"]!;
    }

    private static WireObject Groups(IEnumerable<QueryValue> keys)
    {
        var totals = new QueryTotals(["key"], []);
        var id = 1L;
        foreach (var k in keys)
        {
            totals.Add(id++, [k], []);
        }

        return totals.ToWire();
    }

    private static List<WireObject> Rows(WireObject summary) => Assert.IsType<List<object?>>(summary["groups"]).Cast<WireObject>().ToList();

    private static IEnumerable<object?> Keys(WireObject summary) => Rows(summary).Select(g => ((WireObject)g["key"]!)["key"]);
}
