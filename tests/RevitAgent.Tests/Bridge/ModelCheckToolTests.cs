using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>model_check as the gateway exposes it: the schema, the mistakes answered without Revit, and what reaches the Bridge.</summary>
public class ModelCheckToolTests
{
    private const int Pid = 616161;

    [Fact]
    public async Task IsAReadToolOfTheCoreProfile_WhoseWordsMatchTheBridge()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        Assert.True(sp.GetRequiredService<ToolRegistry>().TryGet("model_check", out var tool));
        Assert.Equal(ToolPermission.Read, tool.Permission);
        Assert.Contains("model_check", ToolProfiles.CoreTools);
        var checks = tool.InputSchema.GetProperty("properties").GetProperty("checks").GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString());
        Assert.Equal(CheckVocabulary.All, checks);
    }

    [Theory]
    [InlineData("""{}""", "checks must name one or more of: open_ends, joints, duplicates, clash, penetrations, hosts_levels, rules, design, lod")]
    [InlineData("""{"checks":["all"]}""", "open_ends")]
    [InlineData("""{"checks":["rules"]}""", "needs 'rules'")]
    [InlineData("""{"checks":["rules"],"rules":[{"parameter":"Mark","op":"like","value":1}]}""", "rules[0].op must be one of equals")]
    [InlineData("""{"checks":["design"]}""", "the check design needs 'items'")]
    [InlineData("""{"checks":["lod"],"items":[{"kind":"wall","points":[[0,0],[1,0]]}]}""", "'items' is only used by the checks design")]
    [InlineData("""{"checks":["design"],"items":[{"kind":"wall","points":[[0,0],[8000,0]]}]}""", "units must say the unit of points")]
    [InlineData("""{"checks":["design"],"units":"mm","items":[{"kind":"wall","points":[[0,0],[8000,0]]},{"kind":"door","points":[[0,0]]},{"kind":"family_instance","points":[[0,0]],"size":5}]}""", "items[1].kind must be one of wall")]
    [InlineData("""{"checks":["design"],"units":"mm","items":[{"kind":"family_instance","points":[[0,0]],"size":5}]}""", "items[0] (family_instance) has unknown size")]
    [InlineData("""{"checks":["design"],"units":"mm","items":[{"kind":"family_instance","points":[[0,0]]},{"kind":"family_instance","points":[[9,0]]}]}""", "items[0-1] (family_instance) need type (or category: OST_Doors, OST_Windows...)")]
    [InlineData("""{"checks":["clash"],"clearance":50}""", "units is required with clearance")]
    [InlineData("""{"checks":["clash"],"units":"yard"}""", "units must be one of mm, cm, m, in, ft")]
    [InlineData("""{"checks":["joints"],"against":["OST_Walls"]}""", "'against' is only used by the checks clash and penetrations")]
    [InlineData("""{"checks":["joints"],"max_seconds":900}""", "max_seconds must be 1 to 270")]
    [InlineData("""{"checks":["joints"],"unit":"mm"}""", "did you mean 'units'")]
    public async Task Mistakes_AreAnsweredWithoutRevit(string arguments, string expected)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await Call(sp, arguments);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains(expected, r.Structured!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListsSentAsTextOrAsOneValue_ReachTheBridgeAsLists()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var sent = new TaskCompletionSource<string>();
        using var stop = new CancellationTokenSource();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, request) =>
        {
            sent.TrySetResult(request);
            return "{\"id\":\"" + JsonDocument.Parse(request).RootElement.GetProperty("id").GetString() + "\",\"ok\":true,\"result\":{\"checks\":[]}}";
        }, stop.Token);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _, pipe);
        var r = await Call(sp, """{"checks":"Open ends","ids":"[5,6]","categories":"OST_PipeCurves"}""");
        Assert.False(r.IsError, r.Structured?.GetRawText());
        var args = JsonDocument.Parse(await sent.Task).RootElement.GetProperty("args");
        Assert.Equal("""["open_ends"]""", args.GetProperty("checks").GetRawText());
        Assert.Equal("[5,6]", args.GetProperty("ids").GetRawText());
        Assert.Equal("""["OST_PipeCurves"]""", args.GetProperty("categories").GetRawText());
        stop.Cancel();
        await server.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>A drawing says where a door is and how large, not which family it is.</summary>
    [Fact]
    public void AnItemOfADesign_NeedsNoType_WhenItsCategoryIsKnown_ButOneToMakeDoes()
    {
        const string items = """{"units":"mm","items":[{"kind":"family_instance","category":"OST_Doors","points":[[0,0]]},{"kind":"inline_part","element":[7],"points":[[0,0,0]]}]}""";
        JsonObject Args() => JsonNode.Parse(items)!.AsObject();
        Assert.Equal(2, EditToolSupport.PrepareItems(Args(), design: true)["items"]!.AsArray().Count);
        var ex = Assert.Throws<GatewayException>(() => EditToolSupport.PrepareItems(Args(), design: false));
        Assert.Contains("items[0] (family_instance) needs type (or category and sizes: OST_Doors, OST_Windows...); items[1] (inline_part) needs type", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>The same list, wrong in the same way, gets the same words from both tools: an agent corrects it once.</summary>
    [Theory]
    [InlineData("""[{"kind":"stair","points":[[0,0],[3000,0]]}]""")]
    [InlineData("""[{"kind":"pipe","points":[[0,0],[3000,0]],"junction":"weld","colour":1}]""")]
    [InlineData("""[5]""")]
    public async Task AnInvalidItem_GetsTheErrorOfModelCreateElements(string items)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        async Task<string> Message(string tool, string arguments)
        {
            var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!;
            args["pid"] = JsonSerializer.SerializeToElement(Pid);
            var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
            Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
            return r.Structured!.Value.GetProperty("message").GetString()!;
        }

        var sent = "\"units\":\"mm\",\"items\":" + items + "}";
        Assert.Equal(await Message("model_create_elements", "{" + sent), await Message("model_check", "{\"checks\":[\"design\"]," + sent));
    }

    /// <summary>The grading table in the docs is the one the tool grades by.</summary>
    [Fact]
    public void TheDocsHaveTheSameGradingTable()
    {
        var docs = File.ReadAllLines(Path.Combine(CoreHintTests.FindRepoRoot(), "docs", "agent-guide", "tool-catalog.md"));
        var rows = docs.Select(l => l.Split('|', StringSplitOptions.TrimEntries)).Where(c => c.Length > 4 && c[2] is "300" or "350").Select(c => (Id: c[1].Trim('`'), Level: int.Parse(c[2], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(LodRules.Table.Select(r => (r.Id, r.Level)), rows);
    }

    private static Task<ToolResult> Call(IServiceProvider sp, string arguments)
    {
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!;
        args["pid"] = JsonSerializer.SerializeToElement(Pid);
        return sp.GetRequiredService<ToolRegistry>().InvokeAsync("model_check", JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
    }
}
