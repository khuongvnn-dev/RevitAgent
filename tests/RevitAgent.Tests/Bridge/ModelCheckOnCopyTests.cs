using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// The check design may make a plan for a moment to see how a window opens. Only in a sandbox copy, which the gateway finds out and the caller
/// cannot claim; an original is checked all the same, without such a plan.
/// </summary>
public class ModelCheckOnCopyTests
{
    private const string Window = """{"checks":["design"],"units":"mm","document":"house","items":[{"kind":"family_instance","type":"Single Window","points":[[6825,15470]],"opens_to":[6825,16000]}]}""";
    private const string Original = """{"title":"house","path":"C:\\Projects\\house.rvt","is_active":true}""";

    [Fact]
    public async Task OnACopy_TheBridgeIsTold_AndTheDocumentIsTheOneThatWasLookedAt()
    {
        string? copy = null;
        var (r, calls) = await Ask(Window, paths => JsonSerializer.Serialize(new { title = "house", path = copy = Path.Combine(paths.RunsDir, "r1", "house.rvt") }));
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal(["doc_info", "model_check"], calls.Select(c => c.Tool));
        Assert.True(calls[1].Args.GetProperty(CheckVocabulary.OnCopy).GetBoolean());
        Assert.Equal(copy, calls[1].Args.GetProperty("document").GetString());
    }

    [Theory]
    [InlineData(Original)]
    [InlineData("""{"title":"Project1","path":""}""")] // never saved
    public async Task AnOriginal_IsCheckedWithoutSuchAPlan(string docInfo)
    {
        var (r, calls) = await Ask(Window, _ => docInfo);
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal(["doc_info", "model_check"], calls.Select(c => c.Tool));
        Assert.False(calls[1].Args.TryGetProperty(CheckVocabulary.OnCopy, out _));
        Assert.Equal("house", calls[1].Args.GetProperty("document").GetString());
    }

    [Theory]
    [InlineData("""{"checks":["hosts_levels"]}""")]
    [InlineData("""{"checks":["design"],"units":"mm","items":[{"kind":"family_instance","type":"Single Window","points":[[6825,15470]]}]}""")]
    public async Task WhereNobodyAsksHowSomethingOpens_NoFileIsLookedUp(string arguments)
    {
        var (r, calls) = await Ask(arguments, _ => Original);
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal("model_check", Assert.Single(calls).Tool);
    }

    [Fact]
    public async Task ACallerCannotClaimThatItIsACopy()
    {
        var (r, calls) = await Ask(Window.Replace("\"units\"", "\"on_copy\":true,\"no_plan_because\":\"mine\",\"units\"", StringComparison.Ordinal), _ => Original);
        Assert.DoesNotContain(calls, c => c.Args.TryGetProperty(CheckVocabulary.OnCopy, out _));
        Assert.DoesNotContain(calls, c => c.Args.TryGetProperty(CheckVocabulary.NoPlanBecause, out var why) && why.GetString() == "mine");
        Assert.True(!r.IsError || r.ErrorCode == GatewayErrorCodes.ValidationFailed);
    }

    /// <summary>The owner's switch "Edit copies only" is about the changing tools: a check makes no plan in an original without it either.</summary>
    [Fact]
    public async Task TheOwnersSwitch_AllowsNoPlanInAnOriginal()
    {
        var (r, calls) = await Ask(Window, _ => Original, sp =>
        {
            var policy = sp.GetRequiredService<RevitAgent.Core.Policy.GatewayPolicy>();
            policy.EnforceSandbox = false;
            policy.AllowAuto(TimeSpan.FromHours(1));
        });
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.False(calls[^1].Args.TryGetProperty(CheckVocabulary.OnCopy, out _));
    }

    /// <summary>A copy of a type with all its layers: an agent that had to invent some wrote one of concrete.</summary>
    [Fact]
    public async Task ALayeredTypeWithoutLayers_IsAnExactCopy_AndNoMistake()
    {
        var (r, calls) = await Ask("""{"items":[{"kind":"layered_type","name":"PH WT-OUT-L1","type":"WT-OUT-L1 Outside wall, ground floor"}]}""", paths => JsonSerializer.Serialize(new { title = "house", path = Path.Combine(paths.RunsDir, "r1", "house.rvt") }), tool: "model_create_elements");
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.False(calls.Single(c => c.Tool == "model_create_elements").Args.GetProperty("items")[0].TryGetProperty("layers", out _));
    }

    private static async Task<(ToolResult Result, List<(string Tool, JsonElement Args)> Calls)> Ask(string arguments, Func<AgentPaths, string> docInfo, Action<IServiceProvider>? setUp = null, string tool = "model_check")
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        AgentPaths? paths = null;
        using var stop = new CancellationTokenSource();
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 2, (name, _) => name == "doc_info" ? docInfo(paths!) : """{"checks":[]}""", requests, stop.Token);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out paths, pipe);
        setUp?.Invoke(sp);
        var input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!;
        input["pid"] = JsonSerializer.SerializeToElement(616161);
        var result = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(input), "t", CancellationToken.None);
        stop.Cancel();
        await Task.WhenAny(server, Task.Delay(2000));
        return (result, requests.ToList());
    }
}
