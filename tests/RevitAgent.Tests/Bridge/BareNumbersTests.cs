using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>The one line that says in which unit numbers without a unit were read: 1300 for a door became 1300 m in a project in metres (2026-12-27).</summary>
public class BareNumbersTests
{
    private static readonly string[] Lengths = ["feet", "meters", "millimeters", "feetFractionalInches"];
    private static readonly string[] Areas = ["squareFeet", "squareMeters"];
    private static readonly string[] Volumes = ["cubicFeet", "cubicMeters", "liters"];
    private static readonly string[] Angles = ["degrees", "radians"];

    [Fact]
    public void OneNumber_NamesItsUnitAndTheWayToGiveAnother()
    {
        var bare = new BareNumbers(takesUnits: false);
        bare.Add("1300", 1300, "meters", Lengths);

        Assert.Equal("1300 read as 1300 m, the project unit; if you meant another, write it: \"1300 mm\".", bare.Note);
    }

    [Fact]
    public void AToolWithUnits_IsToldToPassThem()
    {
        var bare = new BareNumbers(takesUnits: true);
        bare.Add("1300", 1300, "meters", Lengths);

        Assert.Equal("1300 read as 1300 m, the project unit; if you meant another, pass units: \"mm\".", bare.Note);
    }

    [Fact]
    public void Units_AreForLengthsOnly()
    {
        var bare = new BareNumbers(takesUnits: true);
        bare.Add("45", 45, "degrees", Angles);

        Assert.Equal("45 read as 45°, the project unit; if you meant another, write it: \"45 rad\".", bare.Note);
    }

    [Theory]
    [InlineData("millimeters", "1300 mm", "1300 m")]
    [InlineData("feetFractionalInches", "1300 ft", "1300 mm")]
    [InlineData("fractionalInches", "1300 in", "1300 mm")]
    [InlineData("usSurveyFeet", "1300 usSurveyFeet", "1300 mm")]
    public void TheExample_IsAnotherUnitThanTheOneOfTheProject(string unit, string read, string example)
    {
        var bare = new BareNumbers(takesUnits: false);
        bare.Add("1300", 1300, unit, Lengths);

        Assert.Equal($"1300 read as {read}, the project unit; if you meant another, write it: \"{example}\".", bare.Note);
    }

    [Fact]
    public void ManyNumbers_AreOneNote_WithTheFirstOfEachKind()
    {
        var bare = new BareNumbers(takesUnits: false);
        bare.Add("45", 45, "degrees", Angles);
        bare.Add("1300", 1300, "meters", Lengths);
        bare.Add("1300", 1300, "meters", Lengths);
        bare.Add("2000", 2000, "meters", Lengths);
        bare.Add("12.5", 12.5, "squareMeters", Areas);
        bare.Add("3", 3, "cubicMeters", Volumes);

        Assert.Equal("1300 read as 1300 m, 12.5 as 12.5 m², 3 as 3 m³, 45 as 45°: the project units; if you meant another, write it: \"1300 mm\".", bare.Note);
    }

    [Fact]
    public void NothingToSay_ForZero_ForOtherQuantities_AndWithoutNumbers()
    {
        var bare = new BareNumbers(takesUnits: false);
        Assert.Null(bare.Note);

        bare.Add("0", 0, "meters", Lengths);
        bare.Add("20", 20, "litersPerSecond", ["litersPerSecond", "cubicMetersPerHour"]);
        bare.Add("2", 2, "general", ["general", "percentage"]);

        Assert.Null(bare.Note);
    }
}
