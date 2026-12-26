using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;

namespace RevitAgent.Tests.Bridge;

/// <summary>Filters of model_query_elements: a number decides a numeric filter, in the unit that was named, and never the rounded text.</summary>
public class QueryFilterTests
{
    [Theory]
    [InlineData("Family Name", true)]
    [InlineData("family name ", true)]
    [InlineData("SYMBOL_FAMILY_NAME_PARAM", true)]
    [InlineData("Familienname", true)] // as Revit writes it here
    [InlineData("Family", false)] // another parameter, which has a value
    [InlineData("Type Name", false)]
    public void TheFamilyName_HasSeveralNames(string name, bool expected) => Assert.Equal(expected, ParameterNames.IsFamilyName(name, "Familienname"));

    [Theory]
    [InlineData("equals", 300L, null, true)]
    [InlineData("equals", "300", null, true)]
    [InlineData("equals", "300 mm", null, true)]
    [InlineData("equals", "30 cm", null, true)]
    [InlineData("equals", "0,3 m", null, true)]
    [InlineData("equals", 0.3, "m", true)]
    [InlineData("equals", 300L, "mm", true)]
    [InlineData("equals", "300 millimeters", null, true)]
    [InlineData("equals", 300L, "m", false)]
    [InlineData("equals", "301 mm", null, false)]
    [InlineData("not_equals", "30 cm", null, false)]
    [InlineData("gt", "29 cm", null, true)]
    [InlineData("gt", "30 cm", null, false)]
    [InlineData("gte", "30 cm", null, true)]
    [InlineData("lt", 1L, "ft", true)]
    [InlineData("lt", 0.9, "ft", false)]
    [InlineData("lte", "0.3 m", null, true)]
    public void Length_IsComparedInTheUnitOfTheCaller(string op, object value, string? units, bool expected) =>
        Assert.Equal(expected, Filter(op, value, units).Matches(Mm(300)));

    [Fact]
    public void APlainNumber_IsInTheUnitOfTheProject()
    {
        Assert.True(Filter("equals", 0.3).Matches(Length(0.3 / 0.3048, "meters")));
        Assert.False(Filter("equals", 300L).Matches(Length(0.3 / 0.3048, "meters")));
    }

    [Fact]
    public void TheRoundedText_DoesNotDecide()
    {
        // Revit shows 300 for 300.4 mm.
        var actual = Mm(300.4, "300");

        Assert.False(Filter("equals", 300L).Matches(actual));
        Assert.False(Filter("equals", "300").Matches(actual));
        Assert.True(Filter("not_equals", "300 mm").Matches(actual));
        Assert.True(Filter("gt", 300L).Matches(actual));
    }

    [Theory]
    [InlineData("gt", false)]
    [InlineData("lt", false)]
    [InlineData("gte", true)]
    [InlineData("lte", true)]
    [InlineData("equals", true)]
    public void TheRoundingOfFeet_DoesNotDecideEither(string op, bool expected)
    {
        Assert.Equal(expected, Filter(op, 300L).Matches(Mm(300.00000000003)));
        Assert.Equal(expected, Filter(op, 300L).Matches(Mm(299.99999999997)));
    }

    [Fact]
    public void AnEmptyParameter_IsNotZero()
    {
        Assert.False(Filter("equals", 0L).Matches(QueryValue.Nothing));
        Assert.False(Filter("lt", 100L).Matches(QueryValue.Nothing));
        Assert.True(Filter("not_equals", 0L).Matches(QueryValue.Nothing));
        Assert.False(Filter("exists", null).Matches(QueryValue.Nothing));
        Assert.True(Filter("exists", null).Matches(Mm(0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData("false")]
    public void Exists_WithFalse_FindsWhatHasNoValue(object without)
    {
        var filter = Filter("exists", without);
        Assert.True(filter.Matches(QueryValue.Nothing));
        Assert.True(filter.Matches(null));
        Assert.False(filter.Matches(Mm(0)));
        Assert.True(Filter("exists", true).Matches(Mm(0)));
        Assert.Contains("none of the 1 elements", Noted(Filter("exists", without))); // a misspelled name matches everything: say so
    }

    private static string? Noted(QueryFilter filter)
    {
        filter.Matches(null);
        return filter.Note();
    }

    [Fact]
    public void AMissingParameter_OnlyDiffers_AndIsReported()
    {
        var filter = Filter("equals", 1L);

        Assert.False(filter.Matches(null));
        Assert.False(filter.Matches(null));
        Assert.True(Filter("not_equals", 1L).Matches(null));
        Assert.Contains("none of the 2 elements", filter.Note());
        filter.Matches(Mm(1));
        Assert.Null(filter.Note());
    }

    [Fact]
    public void ARoomThatIsNotEnclosed_IsFoundByNumberAndByWord()
    {
        var area = QueryValue.OfNumber(0, 0, "squareMeters", 0, "m2", Fake.Lengths, () => "Not Enclosed");

        Assert.True(Filter("equals", 0L).Matches(area));
        Assert.True(Filter("equals", "Not Enclosed").Matches(area));
        Assert.False(Filter("equals", "Not Enclosed").Matches(Mm(12, "12")));
    }

    [Fact]
    public void AUnitThatDoesNotFit_IsRefusedWithTheOnesThatDo()
    {
        var error = Assert.Throws<BridgeToolException>(() => Filter("gt", "3 m2").Matches(Mm(300)));

        Assert.Equal(GatewayErrorCodes.ValidationFailed, error.Code);
        Assert.Contains("'m2'", error.Message);
        Assert.Contains("mm, cm, m, ft", error.Message);
    }

    [Fact]
    public void ATextWithDigitsThatIsNoNumber_IsReadByRevit_OrRefused()
    {
        Assert.True(Filter("equals", "1' 0\"").Matches(Mm(304.8)));
        Assert.Contains("needs a number", Assert.Throws<BridgeToolException>(() => Filter("equals", "12-34").Matches(Mm(300))).Message);
    }

    [Theory]
    [InlineData("1,234")]
    [InlineData("1,234 mm")]
    public void AnUnclearNumber_IsRefusedForAMeasure_ButIsATextForATextParameter(string value)
    {
        Assert.Contains("thousands", Assert.Throws<BridgeToolException>(() => Filter("equals", value).Matches(Mm(1234))).Message);
        Assert.True(Filter("equals", value).Matches(QueryValue.OfText(value)));
        Assert.Throws<BridgeToolException>(() => Filter("gt", value));
    }

    [Fact]
    public void ADotBeforeThreeDigits_IsUnclearInAProjectWithDecimalComma()
    {
        var actual = QueryValue.OfNumber(2700 / 304.8, 2700, "millimeters", 2700, "mm", Fake.Comma);

        Assert.Throws<BridgeToolException>(() => Filter("equals", "2.700").Matches(actual));
        Assert.True(Filter("equals", "2.700 m").Matches(actual));
        Assert.True(Filter("equals", 2700L).Matches(actual));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData("yes", true)]
    [InlineData("Yes", true)]
    [InlineData("true", true)]
    [InlineData(1L, true)]
    [InlineData("1", true)]
    [InlineData("Ja", true)]
    [InlineData(false, false)]
    [InlineData("no", false)]
    [InlineData(0L, false)]
    public void YesNo_IsReadInEveryForm(object value, bool expected)
    {
        Assert.Equal(expected, Filter("equals", value).Matches(QueryValue.OfYesNo(true, "Ja")));
        Assert.Equal(!expected, Filter("not_equals", value).Matches(QueryValue.OfYesNo(true, "Ja")));
    }

    [Fact]
    public void ChoicesAndReferences_AreFoundByTextAndByNumber()
    {
        Assert.True(Filter("equals", "fine").Matches(QueryValue.OfInteger(3, "Fine")));
        Assert.True(Filter("equals", 3L).Matches(QueryValue.OfInteger(3, "Fine")));
        Assert.True(Filter("equals", "Level 1").Matches(QueryValue.OfReference(311, "Level 1")));
        Assert.True(Filter("equals", 311L).Matches(QueryValue.OfReference(311, "Level 1")));
        Assert.True(Filter("equals", "Unconnected").Matches(QueryValue.OfReference(null, "Unconnected")));
        Assert.False(Filter("equals", 312L).Matches(QueryValue.OfReference(311, "Level 1")));
    }

    [Fact]
    public void Texts_AreComparedAsTexts_AndNumbersInThemAsNumbers()
    {
        Assert.True(Filter("equals", "300 mm").Matches(QueryValue.OfText("300 MM ")));
        Assert.True(Filter("contains", "x200").Matches(QueryValue.OfText("300X200")));
        Assert.True(Filter("gt", 5L).Matches(QueryValue.OfText("12")));
        Assert.True(Filter("equals", 12L).Matches(QueryValue.OfText("12.0")));

        var size = Filter("gt", 5L);
        Assert.False(size.Matches(QueryValue.OfText("300x200")));
        Assert.Contains("left out 1 elements", size.Note());
    }

    [Fact]
    public void Contains_OnANumber_WarnsThatTheTextIsRounded()
    {
        var filter = Filter("contains", "30");

        Assert.True(filter.Matches(Mm(300.4, "300")));
        Assert.Contains("rounded text", filter.Note());
    }

    [Fact]
    public void AMemberPathNumber_HasNoUnitToConvert()
    {
        Assert.True(Filter("gt", 0.5).Matches(QueryValue.OfMember(0.656)));
        Assert.Contains("internal units", Assert.Throws<BridgeToolException>(() => Filter("gt", "150 mm").Matches(QueryValue.OfMember(0.656))).Message);
        Assert.True(Filter("gt", 0L).Matches(QueryValue.OfMember(2)));
    }

    [Theory]
    [InlineData("gt", "abc", null, "needs a numeric value")]
    [InlineData("equals", "abc", "mm", "must be a number")]
    [InlineData("equals", 300L, "parsec", "does not know the unit")]
    [InlineData("equals", "300 mm", "cm", "two units")]
    [InlineData("equals", null, null, "needs a 'value'")]
    [InlineData("between", 1L, null, "Use one of: equals")]
    public void BadFilters_AreRefusedBeforeAnyElementIsRead(string op, object? value, string? units, string message)
    {
        var error = Assert.Throws<BridgeToolException>(() => Filter(op, value, units));

        Assert.Equal(GatewayErrorCodes.ValidationFailed, error.Code);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void Read_ChecksNamesAndKeys()
    {
        Assert.Contains("'unit'", Refusal(new WireObject { { "filters", new List<object?> { new WireObject { { "name", "Length" }, { "value", 1L }, { "unit", "mm" } } } } }));
        Assert.Contains("missing 'name'", Refusal(new WireObject { { "filters", new List<object?> { new WireObject { { "value", 1L } } } } }));
        Assert.Contains("must be an object", Refusal(new WireObject { { "filters", new List<object?> { "Length" } } }));
        Assert.Contains("type, level, category, system", Refusal(new WireObject { { "group_by", new List<object?> { 5L } } }));
        Assert.Contains("lists members", Refusal(new WireObject { { "totals", new List<object?> { "@ConnectorManager.*" } } }));
        Assert.Contains("cannot take arguments", Refusal(new WireObject { { "group_by", new List<object?> { "@GetParameters(x)" } } }));
        Assert.Contains("lists members", Refusal(new WireObject { { "filters", new List<object?> { new WireObject { { "name", "@*" }, { "value", 1L } } } } }));
    }

    [Fact]
    public void Read_KeepsEachNameOnce()
    {
        var request = QueryRequest.Read(new WireObject { { "group_by", "type" }, { "totals", new List<object?> { "Length", " Length ", "@GetTypeId" } } });

        Assert.Equal(["type"], request.GroupBy);
        Assert.Equal(["Length", "@GetTypeId"], request.Totals);
        Assert.True(request.Summarize);
        Assert.True(request.UsesMemberPaths);
        Assert.False(QueryRequest.Read(new WireObject()).Summarize);
    }

    private static string Refusal(WireObject args) => Assert.Throws<BridgeToolException>(() => QueryRequest.Read(args)).Message;

    private static QueryFilter Filter(string op, object? value, string? units = null) =>
        Assert.Single(QueryRequest.Read(new WireObject { { "filters", new List<object?> { new WireObject { { "name", "Length" }, { "op", op }, { "value", value }, { "units", units } } } } }).Filters);

    private static QueryValue Mm(double mm, string? shown = null) => QueryValue.OfNumber(mm / 304.8, mm, "millimeters", mm, "mm", Fake.Lengths, () => shown);

    private static QueryValue Length(double feet, string unit) => QueryValue.OfNumber(feet, Fake.Lengths.FromInternal(feet, unit), unit, feet * 304.8, "mm", Fake.Lengths);

    /// <summary>Lengths as Revit converts them.</summary>
    private sealed class Fake(bool decimalComma) : IQuantity
    {
        public static readonly Fake Lengths = new(false);
        public static readonly Fake Comma = new(true);

        private static readonly Dictionary<string, double> PerFoot = new() { ["millimeters"] = 304.8, ["centimeters"] = 30.48, ["meters"] = 0.3048, ["feet"] = 1 };

        public IReadOnlyList<string> Units => ["millimeters", "centimeters", "meters", "feet"];

        public bool DecimalComma => decimalComma;

        public double FromInternal(double raw, string unit) => raw * PerFoot[unit];

        public double? Parse(string text) => text == "1' 0\"" ? 1 : null;
    }
}
