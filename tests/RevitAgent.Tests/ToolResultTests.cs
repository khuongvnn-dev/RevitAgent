using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests;

/// <summary>
/// The JSON text of a result has a size limit. A longer result used to be cut in the middle: broken JSON that said returned: 1000,
/// so an agent that paged by "returned" skipped the elements it never got.
/// </summary>
public class ToolResultTests
{
    private const int Max = ToolResult.MaxTextChars;

    private static string Text(ToolResult r) => Assert.IsType<TextContent>(r.Content[0]).Text;

    private static JsonElement Parsed(ToolResult r)
    {
        var text = Text(r);
        Assert.InRange(text.Length, 1, Max);
        return JsonDocument.Parse(text).RootElement;
    }

    /// <summary>The shape of model_query_elements.</summary>
    private static JsonObject Page(int offset, int count, int total, int textLength = 100) => new()
    {
        ["category"] = "OST_PipeCurves",
        ["total"] = total,
        ["offset"] = offset,
        ["returned"] = count,
        ["truncated"] = offset + count < total,
        ["elements"] = new JsonArray(Enumerable.Range(offset, count).Select(i => (JsonNode)new JsonObject { ["id"] = i, ["mark"] = new string('m', textLength) }).ToArray()),
    };

    private static ToolResult Result(JsonNode payload) => ToolResult.Json(JsonSerializer.SerializeToElement(payload));

    /// <summary><see cref="Page"/> with 1000 elements, filled up so that its text has exactly <paramref name="length"/> characters.</summary>
    private static JsonObject PageOfLength(int length)
    {
        var page = Page(0, 1000, 1000, textLength: 80);
        page["note"] = string.Empty;
        page["note"] = new string('n', length - Text(Result(page)).Length);
        return page;
    }

    [Theory]
    [InlineData(Max - 1)]
    [InlineData(Max)]
    public void ResultWithinTheLimit_IsSentAsItIs(int length)
    {
        var page = PageOfLength(length);

        var text = Text(Result(page));

        Assert.Equal(length, text.Length);
        Assert.Equal(page.ToJsonString(), text);
    }

    [Fact]
    public void OneCharacterTooMuch_DropsWholeItems_AndCorrectsTheCounters()
    {
        var page = PageOfLength(Max + 1);

        var r = Result(page);

        var json = Parsed(r);
        var kept = json.GetProperty("elements").GetArrayLength();
        Assert.InRange(kept, 900, 999);
        Assert.Equal(kept, json.GetProperty("returned").GetInt32());
        Assert.True(json.GetProperty("truncated").GetBoolean());
        Assert.Equal(1000, json.GetProperty("total").GetInt32());
        Assert.Equal(page["elements"]![kept - 1]!.ToJsonString(), json.GetProperty("elements")[kept - 1].GetRawText());
        Assert.Contains($"elements holds {kept} of 1000 items (continue with offset {kept})", json.GetProperty("size_limit").GetString());
        Assert.Equal(1000, r.Structured!.Value.GetProperty("elements").GetArrayLength()); // scenarios and macros still get everything
    }

    [Fact]
    public void AnAgentThatPages_GetsEveryElementOnce()
    {
        const int total = 2_500;
        var ids = new List<int>();
        JsonElement json;
        do
        {
            json = Parsed(Result(Page(ids.Count, Math.Min(1000, total - ids.Count), total, textLength: 150)));
            Assert.InRange(json.GetProperty("returned").GetInt32(), 1, 1000);
            ids.AddRange(json.GetProperty("elements").EnumerateArray().Select(e => e.GetProperty("id").GetInt32()));
            Assert.Equal(ids.Count, json.GetProperty("offset").GetInt32() + json.GetProperty("returned").GetInt32());
        }
        while (json.GetProperty("truncated").GetBoolean());

        Assert.Equal(Enumerable.Range(0, total), ids);
    }

    [Fact]
    public void NestedList_IsCutWithItsOwnCounters_TheRestStays()
    {
        // The shape of schedule_read.
        var r = ToolResult.Json(new
        {
            id = 7,
            fields = new[] { "Name", "Area" },
            header = new { total_rows = 1, returned_rows = 1, truncated = false, rows = new[] { new[] { "Rooms" } } },
            body = new { data_rows = 5_000, offset = 2_000, returned_rows = 1_000, truncated = false, rows = Enumerable.Range(0, 1_000).Select(i => new[] { new string('x', 200), i.ToString() }) },
        });

        var json = Parsed(r);
        var body = json.GetProperty("body");
        var kept = body.GetProperty("rows").GetArrayLength();
        Assert.InRange(kept, 400, 700);
        Assert.Equal(kept, body.GetProperty("returned_rows").GetInt32());
        Assert.True(body.GetProperty("truncated").GetBoolean());
        Assert.Equal(5_000, body.GetProperty("data_rows").GetInt32());
        Assert.Equal("""{"total_rows":1,"returned_rows":1,"truncated":false,"rows":[["Rooms"]]}""", json.GetProperty("header").GetRawText());
        Assert.Equal(2, json.GetProperty("fields").GetArrayLength());
        Assert.Contains($"body.rows holds {kept} of 1000 items (continue with offset {2_000 + kept})", json.GetProperty("size_limit").GetString());
    }

    [Fact]
    public void ListWithoutAnOffset_DoesNotPromiseOne()
    {
        var json = Parsed(ToolResult.Json(new { total = 3_000, returned = 3_000, warnings = Enumerable.Range(0, 3_000).Select(_ => new { description = new string('w', 60) }) }));

        Assert.Equal(json.GetProperty("warnings").GetArrayLength(), json.GetProperty("returned").GetInt32());
        Assert.True(json.GetProperty("truncated").GetBoolean());
        Assert.Contains("of 3000 items.", json.GetProperty("size_limit").GetString());
        Assert.DoesNotContain("offset", json.GetProperty("size_limit").GetString());
    }

    [Fact]
    public void OnlyTheCounterOfTheCutList_IsChanged()
    {
        var json = Parsed(ToolResult.Json(new { returned = 40, returned_ids = 9_000, small = Enumerable.Range(0, 40), ids = Enumerable.Range(1_000_000, 9_000).Select(i => new { id = i, x = "yy" }) }));

        Assert.Equal(40, json.GetProperty("returned").GetInt32());
        Assert.Equal(40, json.GetProperty("small").GetArrayLength());
        Assert.InRange(json.GetProperty("returned_ids").GetInt32(), 1_000, 8_999);
        Assert.Equal(json.GetProperty("ids").GetArrayLength(), json.GetProperty("returned_ids").GetInt32());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void OneHugeItem_IsKept_AndShortenedInside(int count)
    {
        var page = Page(0, count, 3);
        page["elements"]![0]!["mark"] = new string('h', 200_000);

        var json = Parsed(Result(page));

        var only = Assert.Single(json.GetProperty("elements").EnumerateArray()); // never an empty page: paging would not get past the item
        Assert.Equal(0, only.GetProperty("id").GetInt32());
        Assert.InRange(only.GetProperty("mark").GetString()!.Length, 100_000, Max);
        Assert.Equal(1, json.GetProperty("returned").GetInt32());
        Assert.Contains("elements[0].mark was cut to", json.GetProperty("size_limit").GetString());
        Assert.Contains("of 200000 characters", json.GetProperty("size_limit").GetString());
    }

    [Fact]
    public void LongTextWithCharactersThatNeedEscapes_StaysReadable()
    {
        var text = string.Concat(Enumerable.Repeat($"\"line\\\r\n{(char)1}😀é", 20_000));

        var json = Parsed(ToolResult.Json(new { ok = true, tree = text }));

        var tree = json.GetProperty("tree").GetString()!;
        Assert.InRange(tree.Length, 10_000, Max);
        Assert.StartsWith(tree[..^1], text); // the last character is the ellipsis
        Assert.False(char.IsHighSurrogate(tree[^2]));
        Assert.True(json.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void TextWithAllItsEscapesAtTheBeginning_StillFits()
    {
        var json = Parsed(ToolResult.Json(new { log = string.Concat(Enumerable.Repeat("😀", 10_500)) + new string('p', 1_000_000) }));

        Assert.EndsWith("😀…", json.GetProperty("log").GetString());
    }

    [Fact]
    public void SeveralLongParts_AreCutOneAfterAnother()
    {
        var json = Parsed(ToolResult.Json(new { ok = true, a = new string('a', 300_000), b = new { returned = 5_000, rows = Enumerable.Range(0, 5_000).Select(_ => new string('b', 50)) }, c = "short" }));

        var rows = json.GetProperty("b").GetProperty("rows").GetArrayLength();
        Assert.InRange(rows, 1, 4_999);
        Assert.Equal(rows, json.GetProperty("b").GetProperty("returned").GetInt32());
        Assert.Equal("short", json.GetProperty("c").GetString());
        Assert.Contains("a was cut to", json.GetProperty("size_limit").GetString());
        Assert.Contains("b.rows holds", json.GetProperty("size_limit").GetString());
    }

    [Fact]
    public void ResultWithoutAnythingToCut_IsSentAsTextInValidJson()
    {
        var many = new JsonObject(Enumerable.Range(0, 20_000).Select(i => KeyValuePair.Create($"p{i}", (JsonNode?)i)));

        var json = Parsed(Result(new JsonObject { ["values"] = many }));

        Assert.True(json.GetProperty("truncated").GetBoolean());
        Assert.StartsWith("""{"values":{"p0":0,"p1":1,""", json.GetProperty("text").GetString());
    }

    [Fact]
    public void TopLevelList_IsWrapped()
    {
        var json = Parsed(ToolResult.Json(Enumerable.Range(0, 50_000).ToArray()));

        Assert.InRange(json.GetProperty("items").GetArrayLength(), 10_000, 49_999);
        Assert.True(json.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public void ResultThatOnlyHasLongEscapes_IsRewritten_NotCut()
    {
        const string escaped = "\\" + "u00e9"; // é as a client may send it: six characters for one
        var name = "\"" + string.Concat(Enumerable.Repeat(escaped, 4)) + "\"";
        var raw = "{\"names\":[" + string.Join(",", Enumerable.Repeat(name, 6_000)) + "]}";
        Assert.True(raw.Length > Max);

        var json = Parsed(ToolResult.Json(JsonDocument.Parse(raw).RootElement));

        Assert.Equal(6_000, json.GetProperty("names").GetArrayLength());
        Assert.Equal("éééé", json.GetProperty("names")[5_999].GetString());
        Assert.False(json.TryGetProperty("truncated", out _));
    }

    [Fact]
    public void PlainText_IsStillCutWithANote()
    {
        var text = new string('t', Max) + "end";

        foreach (var sent in new[] { Text(ToolResult.Text(text)), Assert.IsType<TextContent>(ToolResult.Json(new { ok = true }).AddText(text).Content[1]).Text })
        {
            Assert.StartsWith(new string('t', Max) + "\n…[truncated 3 chars", sent);
        }

        Assert.Equal("short", Text(ToolResult.Text("short")));
    }
}
