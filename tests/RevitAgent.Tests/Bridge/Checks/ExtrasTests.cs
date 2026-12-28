using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>What a careful caller gives beside what is needed: no difference when it is true of the new element.</summary>
public class ExtrasTests
{
    private const double Mm = 1 / 304.8;

    private static readonly ExtraFact Type = new(["Chair: Red", "Red", "Chair", "41"]);

    private static readonly Dictionary<string, ExtraFact> Element = new()
    {
        ["name"] = new(["Red", "Chair: Red", "Red", "Chair", "41", null, "F-01"]),
        ["number"] = new([null, null, "F-01"]),
        ["type"] = Type,
        ["path"] = new(["Chair"]),
        ["category"] = new(["Möbel", "OST_Furniture", "-2000080"]),
        ["level"] = new(["Level 1", "311"]),
        ["system"] = new(["Domestic Cold Water", "512", "Piping System: Domestic Cold Water", "CW 1", "Domestic Cold Water"]),
        ["element"] = new(["77", "78"]),
        ["material"] = new(["Oak", "9", "Steel", "10"], "Oak, Steel"),
        ["thickness"] = new(200 * Mm),
        ["height"] = new(3000 * Mm),
        ["diameter"] = new(100 * Mm),
        ["elevation"] = new(-50 * Mm),
        ["view"] = new([null]),
    };

    private static LeftOut? Judge(string name, object? asked, double? unit = Mm) => Extras.Judge(new LeftOut(name, asked, "ignored"), [Element.GetValueOrDefault(name)], unit);

    [Theory]
    [InlineData("name", "Chair")] // the family that was loaded from Chair.rfa
    [InlineData("name", " chair ")]
    [InlineData("name", "Chair.rfa")]
    [InlineData("name", "Chair: Red")]
    [InlineData("name", "F-01")] // its mark
    [InlineData("number", "F-01")]
    [InlineData("type", "Red")]
    [InlineData("type", "Chair: Red")]
    [InlineData("type", 41L)]
    [InlineData("path", @"C:\Families\Chair.rfa")]
    [InlineData("path", "//server/families/CHAIR.RFA")]
    [InlineData("category", "OST_Furniture")]
    [InlineData("category", "Furniture")] // in a Revit of another language
    [InlineData("category", "Möbel")]
    [InlineData("level", "level 1")] // of a lamp on a ceiling
    [InlineData("level", 311L)]
    [InlineData("system", "Domestic Cold Water")]
    [InlineData("system", "CW 1")]
    [InlineData("element", 77L)]
    [InlineData("element", 78L)] // the member of a stacked wall
    [InlineData("material", "Steel")]
    [InlineData("thickness", 200L)]
    [InlineData("height", 3000L)]
    [InlineData("diameter", 100L)]
    [InlineData("elevation", -50.0)] // beside a z in 'points'
    public void WhatIsTrueOfTheElement_IsNoDifference(string name, object asked) => Assert.Null(Judge(name, asked));

    [Theory]
    [InlineData("name", "Table", "Red")]
    [InlineData("name", "Table.rfa", "Red")]
    [InlineData("number", "F-02", "F-01")]
    [InlineData("type", "Blue", "Chair: Red")]
    [InlineData("path", @"C:\Families\Table.rfa", "Chair")]
    [InlineData("category", "OST_Doors", "Möbel")]
    [InlineData("level", "Level 2", "Level 1")]
    [InlineData("system", "Sanitary", "Domestic Cold Water")]
    [InlineData("element", 79L, "77")]
    [InlineData("material", "Glass", "Oak, Steel")]
    [InlineData("thickness", 240L, 200.0)]
    [InlineData("height", 2800L, 3000.0)]
    [InlineData("elevation", 0L, -50.0)]
    public void WhatIsNotTrue_IsADifference_WithWhatTheElementHas(string name, object asked, object got)
    {
        var left = Judge(name, asked)!;
        Assert.Equal(got, left.Got);
        var check = new Comparison("mm");
        LeftOut.Compare(check, [left]);
        var differs = Assert.Single(check.Differs);
        Assert.Equal((name, asked, got, "ignored, and it is not true of the new element"), ((string)differs["what"]!, differs["asked"], differs["got"], (string)differs["because"]!));
    }

    [Theory]
    [InlineData("color", "red")] // no element tells
    [InlineData("view", "Level 1")] // this one has none
    [InlineData("thickness", "thick")]
    public void WhatNothingCanTell_StaysADifference(string name, object asked)
    {
        var left = Judge(name, asked)!;
        Assert.Null(left.Got);
        Assert.Equal("ignored", left.Why);
    }

    [Fact]
    public void ALengthWithoutUnits_CannotBeTold() => Assert.Equal("ignored", Judge("thickness", 200L, unit: null)!.Why);

    [Fact]
    public void SeveralElements_MustAllHaveIt_ExceptThoseThatCannotTell()
    {
        var left = new LeftOut("level", "Level 1", "ignored");
        ExtraFact one = new(["Level 1"]), two = new(["Level 2"]);
        Assert.Null(Extras.Judge(left, [one, null, one], Mm));
        Assert.Equal("Level 2", Extras.Judge(left, [one, null, two], Mm)!.Got);
        Assert.Same(left, Extras.Judge(left, [null, null], Mm));
        Assert.Same(left, Extras.Judge(left, [], Mm));
    }

    [Fact]
    public void OfAList_EveryEntryMustBeTrue()
    {
        ExtraFact host = new(["77", "78"]);
        Assert.Null(Extras.Judge(new LeftOut("element", new List<object?> { 77L }, "ignored"), [host], Mm));
        Assert.NotNull(Extras.Judge(new LeftOut("element", new List<object?> { 77L, 5L }, "ignored"), [host], Mm));
        Assert.NotNull(Extras.Judge(new LeftOut("element", new List<object?>(), "ignored"), [host], Mm));
    }
}
