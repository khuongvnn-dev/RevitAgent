using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Unit words and numbers written as text: read exactly or refused, never guessed.</summary>
public class QueryUnitsTests
{
    private static readonly string[] Length = ["feet", "feetFractionalInches", "inches", "meters", "decimeters", "centimeters", "millimeters", "metersCentimeters"];
    private static readonly string[] Area = ["squareFeet", "squareMeters", "squareMillimeters", "hectares"];

    [Theory]
    [InlineData("autodesk.unit.unit:millimeters-1.0.1", "millimeters")]
    [InlineData("autodesk.unit.unit:squareMeters-1.0.0", "squareMeters")]
    [InlineData("millimeters", "millimeters")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Of_IsThePlainNameInRevitsIdentifier(string? typeId, string? name) => Assert.Equal(name, UnitNames.Of(typeId));

    // The units that the schema files of Revit 2022 and 2024 list for these specs.
    [Theory]
    [InlineData("number", null, "general", "fixed", "percentage")]
    [InlineData("electrical/demandFactor", "percentage", "fixed", "percentage")]
    [InlineData("hvac/factor", "percentage", "fixed", "percentage")]
    [InlineData("slope", "percentage", "percentage", "perMille", "ratioTo10", "ratioTo12", "ratioTo1", "riseDividedBy1000Millimeters", "1ToRatio")]
    public void Metric_APlainNumberIsNoPercentage(string spec, string? expected, params string[] valid)
    {
        Assert.True(expected == UnitNames.Metric(valid)?.Name, spec);
        Assert.Equal(expected, UnitNames.Metric(valid.Reverse())?.Name);
        Assert.Equal("percentage", UnitNames.Meant("%", valid)); // a filter can still say "80 %"
    }

    [Fact]
    public void Metric_IsTheFixedUnitOfTheQuantity()
    {
        Assert.Equal(("millimeters", "mm"), UnitNames.Metric(Length));
        Assert.Equal(("squareMeters", "m2"), UnitNames.Metric(Area));
        Assert.Equal(("degrees", "deg"), UnitNames.Metric(["radians", "degrees", "gradians"]));
        Assert.Null(UnitNames.Metric(["general", "fixed"]));
    }

    [Theory]
    [InlineData("mm", "millimeters")]
    [InlineData("MM", "millimeters")]
    [InlineData(" m ", "meters")]
    [InlineData("'", "feet")]
    [InlineData("Millimeters", "millimeters")]
    [InlineData("m2", null)]
    [InlineData("furlong", null)]
    public void Meant_FindsAUnitThatTheParameterCanHave(string word, string? unit) => Assert.Equal(unit, UnitNames.Meant(word, Length));

    [Theory]
    [InlineData("m²")]
    [InlineData("m2")]
    [InlineData("m^2")]
    [InlineData("sqm")]
    [InlineData("sq m")]
    public void Meant_ReadsEveryWayToWriteSquareMetres(string word) => Assert.Equal("squareMeters", UnitNames.Meant(word, Area));

    [Fact]
    public void Meant_ADegreeOfASlopeIsAnotherUnitThanOneOfAnAngle()
    {
        Assert.Equal("degrees", UnitNames.Meant("°", ["radians", "degrees"]));
        Assert.Equal("slopeDegrees", UnitNames.Meant("°", ["percentage", "slopeDegrees"]));
        Assert.Equal("celsius", UnitNames.Meant("°C", ["kelvin", "celsius"]));
    }

    [Fact]
    public void WordsFor_ListsWhatACallerCanWrite() => Assert.Equal("mm, cm, dm, m, in, ft", UnitNames.WordsFor(Length));

    [Theory]
    [InlineData("millimeters", true)]
    [InlineData("degrees", true)]
    [InlineData(null, true)]
    [InlineData("celsius", false)]
    [InlineData("riseDividedBy1000Millimeters", false)]
    [InlineData("ratioTo1", false)]
    [InlineData("1ToRatio", false)]
    public void CanAddUp_TemperaturesAndSlopesCannot(string? unit, bool expected) => Assert.Equal(expected, UnitNames.CanAddUp(unit));

    [Theory]
    [InlineData("300", 300, null)]
    [InlineData("300 mm", 300, "mm")]
    [InlineData("300mm", 300, "mm")]
    [InlineData("-2.5 m", -2.5, "m")]
    [InlineData("2,5 m", 2.5, "m")]
    [InlineData("0,125 m", 0.125, "m")]
    [InlineData("1.234", 1.234, null)]
    [InlineData("1 234,5 mm", 1234.5, "mm")]
    [InlineData("1,234.5 mm", 1234.5, "mm")]
    [InlineData("1.234,5 mm", 1234.5, "mm")]
    [InlineData("1,234,567", 1234567, null)]
    [InlineData("1e3", 1000, null)]
    [InlineData("12.5 m²", 12.5, "m²")]
    [InlineData("12.5 m2", 12.5, "m2")]
    [InlineData("30°", 30, "°")]
    [InlineData(".5 in", 0.5, "in")]
    public void TryRead_ReadsANumberAndItsUnit(string text, double number, string? unit)
    {
        Assert.True(NumberText.TryRead(text, out var value, out var word, out var error), error);
        Assert.Equal(number, value, 12);
        Assert.Equal(unit, word);
    }

    [Theory]
    [InlineData("9' 2\"")]
    [InlineData("300 x 200")]
    [InlineData("300x200")]
    [InlineData("1:100")]
    [InlineData("1 2")]
    [InlineData("1.2.3")]
    [InlineData("12,34,5")]
    [InlineData("Level 1")]
    [InlineData("")]
    [InlineData(null)]
    public void TryRead_WhatIsNoSingleNumber_IsNotRead(string? text)
    {
        Assert.False(NumberText.TryRead(text, out _, out _, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("1,234")]
    [InlineData("12,500 mm")]
    public void TryRead_ACommaBeforeThreeDigits_IsRefusedAsUnclear(string text)
    {
        Assert.False(NumberText.TryRead(text, out _, out _, out var error));
        Assert.Contains("decimal number or thousands", error);
    }
}
