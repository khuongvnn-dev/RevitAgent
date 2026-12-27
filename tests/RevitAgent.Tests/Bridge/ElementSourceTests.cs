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
    [InlineData(null, "exists", "\"false\"", true)]
    [InlineData(null, "exists", "true", false)]
    [InlineData(null, "exists", "null", false)]
    [InlineData("row 4", "exists", "null", true)]
    [InlineData("row 4", "exists", "false", false)]
    [InlineData("Row 4", "equals", "\"row 4\"", true)]
    [InlineData("row 4", "not_equals", "\"row 4\"", false)]
    [InlineData(null, "not_equals", "\"row 4\"", true)]
    [InlineData("Door schedule, row 4", "contains", "\"door SCHEDULE\"", true)]
    [InlineData(null, "contains", "\"row\"", false)]
    [InlineData("row 4", "gt", "3", false)] // a text is not in any order; the filter says so in its note
    public void AFilter_FindsElementsWithAndWithoutASource(string? source, string op, string value, bool found)
    {
        var request = QueryRequest.Read((WireObject)WireJson.Parse($$"""{"filters":[{"name":"@source","op":"{{op}}","value":{{value}}}]}""")!);

        Assert.False(request.UsesMemberPaths); // though it starts with @
        Assert.Equal(found, Assert.Single(request.Filters).Matches(Value(source)));
    }

    [Fact]
    public void Groups_AreMadeOfTheSource_AndOfTheElementsWithoutOne()
    {
        var request = QueryRequest.Read((WireObject)WireJson.Parse("""{"group_by":["@source"]}""")!);
        Assert.False(request.UsesMemberPaths);
        var totals = new QueryTotals(request.GroupBy, request.Totals);
        string?[] sources = ["row 4", null, "row 4", null, null];
        for (var i = 0; i < sources.Length; i++)
        {
            totals.Add(i, [Value(sources[i])], []);
        }

        var groups = ((System.Collections.IEnumerable)totals.ToWire()["groups"]!).Cast<WireObject>().ToDictionary(g => ((WireObject)g["key"]!)["@source"] ?? "none", g => Convert.ToInt32(g["elements"]));
        Assert.Equal(2, groups["row 4"]);
        Assert.Equal(3, groups["none"]);
    }

    [Fact]
    public void TheSchema_NeverChanges() // models keep it: another id would lose every source written before
    {
        Assert.Equal(new Guid("22a98f09-6bcc-45c0-90f1-9059bcfd6da4"), ElementSource.SchemaId);
        Assert.Equal(("RevitAgentSource", "Source"), (ElementSource.Schema, ElementSource.Field));
    }

    private static QueryValue Value(string? source) => QueryValue.OfText(source, source != null); // as QueryReader in the Bridge reads it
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
