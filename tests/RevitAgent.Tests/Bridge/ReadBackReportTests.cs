using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>How the read-back reaches the answer: one line for the call, the differences on the rows, and a limit on both.</summary>
public class ReadBackReportTests
{
    [Theory]
    [InlineData(37, 0, "37 of 37 as asked")]
    [InlineData(37, 2, "2 of 37 differ from what was asked: see 'differs'")]
    public void Summary_IsOneLine(int compared, int differing, string line) => Assert.Equal(line, ReadBackReport.Summary(compared, differing));

    [Fact]
    public void AllAsAsked_AddsOnlyTheLine()
    {
        var result = Rows(1, 2);
        ReadBackReport.Attach(result, [(1, Check(0)), (2, Check(0))]);

        Assert.Equal("2 of 2 as asked", result[ReadBackReport.Line]);
        Assert.DoesNotContain("differs", WireJson.Serialize(result));
    }

    [Fact]
    public void NothingCompared_AddsNothing()
    {
        var result = Rows(1);
        ReadBackReport.Attach(result, [(1, new Comparison("mm"))]);

        Assert.False(result.ContainsKey(ReadBackReport.Line));
    }

    [Fact]
    public void ADifference_StandsOnTheRowOfItsElement()
    {
        var result = Rows(1, 2);
        ReadBackReport.Attach(result, [(1, Check(0)), (2, Check(1))]);

        var rows = ((IEnumerable<object?>)result["elements"]!).Cast<WireObject>().ToList();
        Assert.Equal("1 of 2 differ from what was asked: see 'differs'", result[ReadBackReport.Line]);
        Assert.False(rows[0].ContainsKey("differs"));
        Assert.Single((List<WireObject>)rows[1]["differs"]!);
    }

    [Fact]
    public void AnElementWithoutARow_GetsOne()
    {
        var result = Rows(1);
        ReadBackReport.Attach(result, [(1, Check(0)), (77, Check(1))]);

        var rows = ((IEnumerable<object?>)result["elements"]!).Cast<WireObject>().ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(77L, rows[1]["id"]);
    }

    [Fact]
    public void ManyDifferences_AreCutAndTheLineSaysSo()
    {
        var result = Rows();
        ReadBackReport.Attach(result, Enumerable.Range(1, 500).Select(i => ((long)i, Check(20))));

        var rows = ((IEnumerable<object?>)result["elements"]!).Cast<WireObject>().ToList();
        Assert.Equal(ReadBackReport.MaxElements, rows.Count);
        Assert.All(rows, r => Assert.Equal(ReadBackReport.MaxPerElement, ((List<WireObject>)r["differs"]!).Count));
        Assert.Contains("500 of 500 differ", (string)result[ReadBackReport.Line]!);
        Assert.Contains("the first " + ReadBackReport.MaxElements + " are shown", (string)result[ReadBackReport.Line]!);
        Assert.True(WireJson.Serialize(result).Length < 60_000);
    }

    [Fact]
    public void Notes_OfTheSameText_AreToldOnce()
    {
        var notes = ReadBackReport.Grouped([(0, "type not given."), (1, "type not given."), (2, "type not given."), (2, "other."), (7, "type not given."), (9, "type not given.")]);

        Assert.Equal(["items[0-2, 7, 9]: type not given.", "items[2]: other."], notes);
    }

    [Theory]
    [InlineData(new[] { 0 }, "0")]
    [InlineData(new[] { 0, 1 }, "0, 1")]
    [InlineData(new[] { 0, 1, 2 }, "0-2")]
    [InlineData(new[] { 5, 0, 1, 2, 3, 3, 8 }, "0-3, 5, 8")]
    public void Numbers_AreShortened(int[] items, string text) => Assert.Equal(text, ReadBackReport.Numbers(items));

    [Fact]
    public void Warnings_NameTheItemsThatMadeTheirElements()
    {
        var result = new WireObject
        {
            { "warnings", new List<object?> { new WireObject { { "description", "overlap" }, { "element_ids", new List<object?> { 11L, 12L, 99L } } }, new WireObject { { "description", "old" }, { "element_ids", new List<object?> { 5L } } } } },
        };
        ReadBackReport.NameItems(result, id => id == 11 ? 4 : id == 12 ? 0 : null);

        var warnings = ((List<object?>)result["warnings"]!).Cast<WireObject>().ToList();
        Assert.Equal([0, 4], (List<int>)warnings[0]["items"]!);
        Assert.False(warnings[1].ContainsKey("items"));
    }

    [Fact]
    public void Others_AreCut()
    {
        var result = new WireObject();
        ReadBackReport.AddOthers(result, []);
        Assert.False(result.ContainsKey("also_changed"));

        ReadBackReport.AddOthers(result, Enumerable.Range(0, 50).Select(i => new WireObject { { "id", (long)i } }).ToList());
        Assert.Equal(ReadBackReport.MaxOthers, ((List<WireObject>)result["also_changed"]!).Count);
        Assert.Equal(50, result["also_changed_total"]);
    }

    /// <summary>A lintel that a new wall emptied and also moved has one row; the emptied ones come first, because the list is cut.</summary>
    [Fact]
    public void Others_InBothLists_GetOneRow_WithTheChangesOfBoth()
    {
        static WireObject Row(long id, params string[] changes) => new() { { "id", id }, { "name", "n" }, { ReadBackReport.Changes, changes.Select(c => new WireObject { { "what", c } }).ToList() } };
        var moved = Row(5, "start");
        moved["note"] = "look";

        var all = ReadBackReport.Together([Row(7, "own volume"), Row(5, "own volume")], [Row(3, "end"), moved, new WireObject { { "id", 9 }, { "deleted", true } }]);

        Assert.Equal([7L, 5, 3, 9], all.Select(r => Convert.ToInt64(r["id"])));
        Assert.Equal(["own volume", "start"], ((System.Collections.IEnumerable)all[1][ReadBackReport.Changes]!).Cast<WireObject>().Select(c => c["what"]));
        Assert.Equal("look", all[1]["note"]);
        Assert.Equal(true, all[3]["deleted"]);
    }

    [Fact]
    public void TheLongestAnswer_StaysBelowTheLimitOfTheGateway()
    {
        var made = Enumerable.Range(0, NewElements.MaxRows + 1).ToList();
        var result = NewElements.Created(
            made,
            i => new WireObject { { "item", 499 }, { "id", 12345678L + i } },
            (_, row) =>
            {
                row["category"] = new string('c', 30);
                row["name"] = new string('n', 60);
                row["type"] = new string('t', 80);
            },
            ReadBackReport.Grouped(Enumerable.Range(0, 200).Select(i => (i, i + new string('n', 150)))));
        var length = WireJson.Serialize(result).Length;
        ReadBackReport.Attach(result, made.Select(i => (12345678L + i, Check(20))));
        ReadBackReport.AddOthers(result, Enumerable.Range(0, 500).Select(i => new WireObject
        {
            { "id", 12345678L + i }, { "name", new string('n', 60) }, { "changes", Check(2).AsChanges() },
        }).ToList());

        var all = WireJson.Serialize(result).Length;
        Assert.True(all <= ToolResult.MaxTextChars, $"{length} characters without the read-back, {all} with it");
    }

    private static WireObject Rows(params long[] ids) => new() { { "created", ids.Length }, { "elements", ids.Select(i => new WireObject { { "item", 0 }, { "id", i } }).ToList() } };

    private static Comparison Check(int differences)
    {
        var check = new Comparison("mm");
        check.Length("same", 1, 1);
        for (var i = 0; i < differences; i++)
        {
            check.Length("length " + i, 1, 2);
        }

        return check;
    }
}
