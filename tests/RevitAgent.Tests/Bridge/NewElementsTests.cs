using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>How the edit tools list the elements they made: every id, below the size at which the gateway cuts an answer.</summary>
public class NewElementsTests
{
    private static WireObject Created(int count, IReadOnlyList<string>? notes = null, string name = "Generic - 200mm") => NewElements.Created(
        Enumerable.Range(0, count).ToList(),
        i => new WireObject { { "item", i % 500 }, { "id", 1234560000L + i } },
        (_, row) => row["name"] = name,
        notes ?? Array.Empty<string>());

    private static List<WireObject> Rows(WireObject result) => ((IEnumerable<WireObject>)result["elements"]!).ToList();

    private static List<string> Notes(WireObject result) => ((IEnumerable<string>?)result["notes"] ?? Array.Empty<string>()).ToList();

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(101)] // the ids after the first hundred were missing, and nothing said so
    [InlineData(NewElements.MaxRows)]
    public void EveryNewElement_IsListedWithItsId_TheFirstOnesAreDescribed(int count)
    {
        var result = Created(count);

        var rows = Rows(result);
        Assert.Equal(count, result["created"]);
        Assert.Equal(count, rows.Select(r => r["id"]).Distinct().Count());
        Assert.All(rows, r => Assert.True(r.ContainsKey("item")));
        Assert.Equal(Math.Min(count, NewElements.MaxDescribed), rows.Count(r => r.ContainsKey("name")));
        Assert.True(rows[0].ContainsKey("name"));
        Assert.False(result.ContainsKey("truncated"));
        Assert.False(result.ContainsKey("notes"));
    }

    [Fact]
    public void MoreThanFit_TheTotalIsTrue_AndTheAnswerSaysHowToGetTheRest()
    {
        var result = Created(NewElements.MaxRows + 345, new[] { "items[0]: a note" });

        Assert.Equal(NewElements.MaxRows + 345, result["created"]);
        Assert.Equal(NewElements.MaxRows, Rows(result).Count);
        Assert.Equal(true, result["truncated"]);
        var notes = Notes(result);
        Assert.Contains("first 2000 of 2345", notes[0]);
        Assert.Contains("model_query_elements", notes[0]);
        Assert.Equal("items[0]: a note", notes[1]);
    }

    [Fact]
    public void Places_KeepTheirItem_AndTheFirstOfEachItem_WhenThereAreTooMany()
    {
        static List<object?> Places(int count) => Enumerable.Range(0, count).Select(i => (object?)new WireObject { { "n", i } }).ToList();

        Assert.False(NewElements.WithRows([(0, Places(0))], Created(1)).ContainsKey("rows"));

        var few = NewElements.WithRows([(0, Places(2)), (3, Places(1))], Created(1));
        Assert.Equal([0, 0, 3], ((List<object?>)few["rows"]!).Select(r => ((WireObject)r!)["item"]));
        Assert.False(few.ContainsKey("rows_left_out"));

        var many = NewElements.WithRows([(0, Places(NewElements.MaxPlaces)), (1, Places(10))], Created(1));
        var rows = ((List<object?>)many["rows"]!).Cast<WireObject>().ToList();
        Assert.Equal(NewElements.MaxPlaces, rows.Count);
        Assert.Equal(10, rows.Count(r => Equals(r["item"], 1)));
        Assert.Equal(10, many["rows_left_out"]);
    }

    [Fact]
    public void Notes_ThatAreLeftOut_AreCounted()
    {
        Assert.Equal(100, Notes(Created(1, Enumerable.Range(0, 100).Select(i => "n" + i).ToList())).Count);

        var notes = Notes(Created(1, Enumerable.Range(0, 130).Select(i => "n" + i).ToList()));
        Assert.Equal(101, notes.Count);
        Assert.Equal("n99", notes[99]);
        Assert.StartsWith("30 more notes", notes[100]);
    }

    [Fact]
    public void Copies_AllIdsUpToTheLimit_ThenTheAnswerSaysSo()
    {
        static (WireObject Result, List<string> Notes) Copies(int count)
        {
            var result = new WireObject { { "count", count } };
            var notes = new List<string>();
            NewElements.AddCopies(result, notes, Enumerable.Range(1, count).Select(i => (long)i).ToList());
            return (NewElements.WithNotes(result, notes), notes);
        }

        var (all, none) = Copies(300);
        Assert.Equal(300, ((IEnumerable<long>)all["new_ids"]!).Count());
        Assert.False(all.ContainsKey("truncated"));
        Assert.Empty(none);

        var (cut, said) = Copies(NewElements.MaxIds + 1);
        Assert.Equal(NewElements.MaxIds, ((IEnumerable<long>)cut["new_ids"]!).Count());
        Assert.Equal(true, cut["truncated"]);
        Assert.Contains("first 5000 of 5001", Assert.Single(said));
    }

    /// <summary>Above ToolResult.MaxTextChars the text ends in the middle of the JSON, and the agent can read none of it.</summary>
    [Fact]
    public void TheLongestAnswers_StayBelowTheLimitOfTheGateway()
    {
        var created = Created(NewElements.MaxRows + 1, Enumerable.Repeat(new string('n', 200), 500).ToList(), new string('x', 200));
        Assert.InRange(WireJson.Serialize(created).Length, 60_000, ToolResult.MaxTextChars);

        var copies = new WireObject();
        NewElements.AddCopies(copies, new List<string>(), Enumerable.Repeat(12345678901L, NewElements.MaxIds).ToList());
        Assert.InRange(WireJson.Serialize(copies).Length, 50_000, ToolResult.MaxTextChars - 20_000); // the positions come on top
    }
}
