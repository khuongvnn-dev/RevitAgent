using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>Where the sizes of an element come from: which texts are accepted, and how elements are found by it.</summary>
public class ElementSourceTests
{
    [Theory]
    [InlineData("door schedule row 4", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData(null, false)]
    public void Problem_WantsAText(string? text, bool good) => Assert.Equal(good, ElementSource.Problem(text) is null);

    [Fact]
    public void Problem_NamesTheLongestText() => Assert.Contains("300", ElementSource.Problem(new string('x', 301)));

    [Theory]
    [InlineData(null, "exists", "false", true)]
    [InlineData(null, "exists", null, false)]
    [InlineData("row 4", "exists", null, true)]
    [InlineData("row 4", "exists", "False", false)]
    [InlineData(null, "equals", "", true)]
    [InlineData("Row 4", "equals", "row 4", true)]
    [InlineData("row 4", "not_equals", "row 4", false)]
    [InlineData("Door schedule, row 4", "contains", "door SCHEDULE", true)]
    [InlineData(null, "contains", "", false)]
    public void Matches_FindsElementsWithAndWithoutASource(string? source, string op, string? value, bool found) =>
        Assert.Equal(found, ElementSource.Matches(source, op, value));

    [Fact]
    public void Matches_HasNoAnswerForComparisonsOfNumbers() => Assert.Null(ElementSource.Matches("row 4", "gt", "3"));

    [Fact]
    public void TheSchema_NeverChanges() // models keep it: another id would lose every source written before
    {
        Assert.Equal(new Guid("22a98f09-6bcc-45c0-90f1-9059bcfd6da4"), ElementSource.SchemaId);
        Assert.Equal(("RevitAgentSource", "Source"), (ElementSource.Schema, ElementSource.Field));
    }
}

/// <summary>The size of a solid from what the caller wrote.</summary>
public class SolidMeasureTests
{
    [Fact]
    public void Volume_AddsTheParts()
    {
        var parts = Parts("""[{"shape":"box","size":[2,3,4]},{"shape":"cylinder","radius":1,"height":5},{"shape":"cone","radius":1,"height":3},{"shape":"sphere","radius":1}]""");

        Assert.Equal(24 + (5 * Math.PI) + Math.PI + (4 * Math.PI / 3), SolidMeasure.Volume(parts)!.Value, 6);
        Assert.Equal(0.05, SolidMeasure.Tolerance(parts));
    }

    [Fact]
    public void Extents_FollowTheTurnOfTheItem()
    {
        var parts = Parts("""[{"shape":"box","base":[10,0,1],"size":[2,4,3]}]""");

        var (low, high) = SolidMeasure.Extents(parts, [100, 200, 0], 90)!.Value;
        Assert.Equal([98, 209, 1], low.Select(v => Math.Round(v, 6)));
        Assert.Equal([102, 211, 4], high.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void Extents_OfARoundPart_AreNotCompared() => Assert.Null(SolidMeasure.Extents(Parts("""[{"shape":"sphere","radius":1}]"""), [0, 0, 0], 0));

    private static List<SolidPart> Parts(string json)
    {
        var problems = new List<string>();
        var parts = SolidPart.Read(WireJson.Parse(json), 1, 0, problems);
        Assert.Empty(problems);
        return parts;
    }
}
