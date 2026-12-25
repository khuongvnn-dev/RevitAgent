using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests;

/// <summary>A registry with one scripted tool ("fake_save") and what its observers and the audit log saw.</summary>
internal sealed class RegistryRig : IAsyncDisposable, IToolCallObserver
{
    private readonly ServiceProvider _sp = TestGateway.BuildProvider(out _);

    public RegistryRig(Func<ToolCall, CancellationToken, Task<ToolResult>>? run = null, JsonElement? schema = null, GatewayPolicy? policy = null, TimeSpan? timeout = null, TimeSpan? grace = null)
    {
        Audit = _sp.GetRequiredService<AuditLog>();
        Tool = new ScriptedTool(run ?? ((_, _) => Task.FromResult(ToolResult.Json(new { ok = true }))), schema ?? DefaultSchema, timeout ?? TimeSpan.FromMinutes(5));
        Registry = new ToolRegistry([Tool], policy ?? new GatewayPolicy(), _sp.GetRequiredService<ActionGuard>(), Audit, [this]) { CancelGrace = grace ?? TimeSpan.FromMinutes(1) };
    }

    public static JsonElement DefaultSchema { get; } = Schema.Object()
        .String("path", "p", required: true).Integer("view_id", "v").Boolean("overwrite", "o").AnyObject("options", "n").Build();

    public ScriptedTool Tool { get; }

    public ToolRegistry Registry { get; }

    public AuditLog Audit { get; }

    public int Started { get; private set; }

    public List<ToolResult> Completed { get; } = [];

    public void OnStarted(ToolCall call, IGatewayTool tool) => Started++;

    public void OnCompleted(ToolCall call, IGatewayTool tool, ToolResult result, TimeSpan duration) => Completed.Add(result);

    public Task<ToolResult> CallAsync(string json, CancellationToken ct = default) =>
        Registry.InvokeAsync(Tool.Name, JsonDocument.Parse(json).RootElement, "s", ct);

    public ValueTask DisposeAsync() => _sp.DisposeAsync();

    public sealed class ScriptedTool(Func<ToolCall, CancellationToken, Task<ToolResult>> run, JsonElement schema, TimeSpan timeout, string name = "fake_save") : IGatewayTool
    {
        public string Name => name;

        public string Description => "fake";

        public ToolPermission Permission => ToolPermission.Write;

        public JsonElement InputSchema => schema;

        public TimeSpan Timeout => timeout;

        public List<ToolCall> Calls { get; } = [];

        public Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
        {
            Calls.Add(call);
            return run(call, cancellationToken);
        }
    }
}

/// <summary>A misspelt argument is refused with the right name; it used to be dropped and the call ran with the default.</summary>
public class ToolArgumentNameTests
{
    private static string Text(ToolResult r) => ((TextContent)r.Content[0]).Text;

    [Theory]
    [InlineData("""{"path":"a","overwrit":true}""", "'overwrit' (did you mean 'overwrite'?). Accepted: path, view_id, overwrite, options.")]
    [InlineData("""{"path":"a","viewId":5}""", "'viewId' (did you mean 'view_id'?).")]
    [InlineData("""{"path":"a","id":5}""", "'id' (did you mean 'view_id'?).")]
    [InlineData("""{"target_path":"b"}""", "'target_path' (did you mean 'path'?).")]
    [InlineData("""{"Path":"a"}""", "'Path' (did you mean 'path'?).")]
    [InlineData("""{"path":"a","colour":null}""", "'colour'. Accepted:")]
    [InlineData("""{"path":"a","":1}""", "''. Accepted:")]
    [InlineData("""{"path":"a","colour":1,"overwrit":true}""", "'colour', 'overwrit' (did you mean 'overwrite'?). Accepted:")]
    public async Task UnknownArgument_IsRefused_WithTheNearestName_AndTheToolDoesNotRun(string args, string expected)
    {
        await using var rig = new RegistryRig();

        var r = await rig.CallAsync(args);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("Tool 'fake_save' has no argument " + expected, r.Structured!.Value.GetProperty("message").GetString());
        Assert.EndsWith("Nothing was done.", r.Structured!.Value.GetProperty("message").GetString());
        Assert.Empty(rig.Tool.Calls);
        Assert.Equal(0, rig.Started);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, Assert.Single(rig.Audit.Recent()).ErrorCode);
    }

    [Theory]
    [InlineData("""{"path":"a"}""")]
    [InlineData("""{"path":"a","view_id":5,"overwrite":null}""")]
    [InlineData("""{}""")] // a missing argument is the tool's business
    [InlineData("""{"path":"a","options":{"overwrit":true,"path":{"x":1}}}""")] // so is a nested object
    public async Task KnownArguments_ReachTheToolUnchanged(string args)
    {
        await using var rig = new RegistryRig();

        var r = await rig.CallAsync(args);

        Assert.False(r.IsError, Text(r));
        Assert.Equal(args, Assert.Single(rig.Tool.Calls).Arguments.GetRawText());
        Assert.Equal(1, rig.Started);
    }

    [Theory]
    [InlineData("""{"type":"object"}""")]
    [InlineData("""{"type":"object","properties":{"path":{}},"additionalProperties":true}""")]
    public async Task ToolWithAnOpenSchema_TakesAnyArgument(string schema)
    {
        await using var rig = new RegistryRig(schema: JsonDocument.Parse(schema).RootElement);
        Assert.False((await rig.CallAsync("""{"anything":1}""")).IsError);
    }

    [Fact]
    public async Task ToolAboveThePolicy_SaysThat_NotTheArgument()
    {
        await using var rig = new RegistryRig(policy: new GatewayPolicy { MaxPermission = ToolPermission.Read });
        Assert.Equal(GatewayErrorCodes.PermissionDenied, (await rig.CallAsync("""{"overwrit":true}""")).ErrorCode);
    }

    [Fact]
    public async Task ToolWithoutArguments_RefusesOne_AndStillRunsWithNone()
    {
        await using var sp = TestGateway.BuildProvider(out _);
        var registry = sp.GetRequiredService<ToolRegistry>();

        var r = await registry.InvokeAsync("gateway_get_info", JsonSerializer.SerializeToElement(new { verbose = true }), "s", CancellationToken.None);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("has no argument 'verbose'. It takes no arguments.", Text(r));
        Assert.False((await registry.InvokeAsync("gateway_get_info", null, "s", CancellationToken.None)).IsError);
    }

    /// <summary>The check reads the schema, so a tool that forgets to close its schema would go back to dropping arguments.</summary>
    [Fact]
    public async Task EveryTool_DeclaresAllItsArguments()
    {
        await using var sp = TestGateway.BuildProvider(out _);
        var open = sp.GetRequiredService<ToolRegistry>().Tools
            .Where(t => t.InputSchema.GetProperty("properties").ValueKind != JsonValueKind.Object || t.InputSchema.GetProperty("additionalProperties").ValueKind != JsonValueKind.False)
            .Select(t => t.Name);
        Assert.Empty(open);
    }
}

/// <summary>
/// A value of the wrong type or outside the fixed words is refused before the tool runs. What the tools can read in spite of its
/// type (a number as text, one value for a list, a list as JSON text, blank for "not given") still reaches them.
/// </summary>
public class ToolArgumentValueTests
{
    private static readonly JsonElement AllTypes = Schema.Object()
        .String("verdict", "v", enumValues: ["PASS", "NOT_MEASURABLE"])
        .Integer("limit", "l")
        .Number("angle", "a")
        .Boolean("all", "b")
        .String("name", "n")
        .StringArray("fields", "f")
        .Raw("ids", ListOf("integer"))
        .Raw("changes", ListOf("object"))
        .Raw("hwnd", new JsonObject { ["type"] = new JsonArray("string", "integer") })
        .AnyObject("options", "o")
        .Raw("untyped", new JsonObject { ["description"] = "u" })
        .Raw("vector", ListOf("number"))
        .Build();

    private static JsonObject ListOf(string type) => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = type } };

    private static string Message(ToolResult r) => r.Structured!.Value.GetProperty("message").GetString()!;

    [Theory]
    [InlineData("""{"verdict":"MAYBE"}""", "'verdict' must be one of PASS, NOT_MEASURABLE (got 'MAYBE').")]
    [InlineData("""{"verdict":" pass"}""", "'verdict' must be one of PASS, NOT_MEASURABLE (got ' pass').")]
    [InlineData("""{"verdict":"P ASS"}""", "'verdict' must be one of PASS, NOT_MEASURABLE (got 'P ASS').")]
    [InlineData("""{"verdict":true}""", "'verdict' must be one of PASS, NOT_MEASURABLE (got true).")]
    [InlineData("""{"verdict":["PASS"]}""", "'verdict' must be a string (got a list).")]
    [InlineData("""{"limit":"many"}""", "'limit' must be an integer (got 'many').")]
    [InlineData("""{"limit":1.5}""", "'limit' must be an integer (got 1.5).")]
    [InlineData("""{"limit":true}""", "'limit' must be an integer (got true).")]
    [InlineData("""{"limit":[5]}""", "'limit' must be an integer (got a list).")]
    [InlineData("""{"limit":{}}""", "'limit' must be an integer (got an object).")]
    [InlineData("""{"angle":"30 deg"}""", "'angle' must be a number (got '30 deg').")]
    [InlineData("""{"angle":false}""", "'angle' must be a number (got false).")]
    [InlineData("""{"all":"yes"}""", "'all' must be true or false (got 'yes').")]
    [InlineData("""{"all":2}""", "'all' must be true or false (got 2).")]
    [InlineData("""{"name":{"a":1}}""", "'name' must be a string (got an object).")]
    [InlineData("""{"ids":[1,null,3]}""", "'ids' must be a list of integers (item 2 is null).")]
    [InlineData("""{"ids":[1,2,"x"]}""", "'ids' must be a list of integers (item 3 is 'x').")]
    [InlineData("""{"ids":[[1]]}""", "'ids' must be a list of integers (item 1 is a list).")]
    [InlineData("""{"ids":"x"}""", "'ids' must be a list of integers (got 'x').")]
    [InlineData("""{"ids":{"x":1,"y":2}}""", "'ids' must be a list of integers (got an object).")]
    [InlineData("""{"vector":{"a":1}}""", "'vector' must be a list of numbers (got an object).")]
    [InlineData("""{"fields":["a",{"b":1}]}""", "'fields' must be a list of strings (item 2 is an object).")]
    [InlineData("""{"fields":[null]}""", "'fields' must be a list of strings (item 1 is null).")]
    [InlineData("""{"changes":[{"a":1},5]}""", "'changes' must be a list of objects (item 2 is 5).")]
    [InlineData("""{"changes":5}""", "'changes' must be a list of objects (got 5).")]
    [InlineData("""{"options":"text"}""", "'options' must be an object (got 'text').")]
    [InlineData("""{"options":[]}""", "'options' must be an object (got a list).")]
    [InlineData("""{"hwnd":[1]}""", "'hwnd' must be a string or an integer (got a list).")]
    public async Task ValueTheToolCannotRead_IsRefused_AndTheToolDoesNotRun(string args, string expected)
    {
        await using var rig = new RegistryRig(schema: AllTypes);

        var r = await rig.CallAsync(args);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Equal($"Argument {expected} Nothing was done.", Message(r));
        Assert.Empty(rig.Tool.Calls);
        Assert.Equal(0, rig.Started);
    }

    [Theory]
    [InlineData("""{"verdict":null,"limit":null,"angle":null,"all":null,"name":null,"fields":null,"ids":null,"options":null,"hwnd":null}""")]
    [InlineData("""{"verdict":"","limit":"","all":" ","fields":"","ids":"","options":""}""")]
    [InlineData("""{"verdict":"PASS"}""")]
    [InlineData("""{"verdict":"pass"}""")]
    [InlineData("""{"verdict":"not-measurable"}""")]
    [InlineData("""{"verdict":"Not Measurable"}""")]
    [InlineData("""{"limit":5,"angle":5,"all":true}""")]
    [InlineData("""{"limit":"5","angle":"-1.5e3","all":"True"}""")]
    [InlineData("""{"limit":5.0,"all":1}""")]
    [InlineData("""{"limit":"0x1F"}""")]
    [InlineData("""{"limit":-9007199254740993}""")]
    [InlineData("""{"name":5,"fields":[1,true,""]}""")]
    [InlineData("""{"fields":"one","ids":7}""")]
    [InlineData("""{"fields":[],"ids":[],"changes":[]}""")]
    [InlineData("""{"ids":["1",2]}""")]
    [InlineData("""{"ids":" [1,2]","changes":"[{}]","options":"{}"}""")]
    [InlineData("""{"changes":{"a":null}}""")]
    [InlineData("""{"changes":["{}",{}]}""")]
    [InlineData("""{"hwnd":"0x1A"}""")]
    [InlineData("""{"hwnd":26}""")]
    [InlineData("""{"untyped":[null,{"a":1}]}""")]
    [InlineData("""{"options":{"limit":"many","verdict":"MAYBE"}}""")]
    [InlineData("""{"vector":{"x":1,"y":2.5}}""")]
    [InlineData("""{"vector":[1,"2",3.5]}""")]
    public async Task ValueTheToolCanRead_ReachesItUnchanged(string args)
    {
        await using var rig = new RegistryRig(schema: AllTypes);

        var r = await rig.CallAsync(args);

        Assert.False(r.IsError, r.IsError ? Message(r) : null);
        Assert.Equal(args, Assert.Single(rig.Tool.Calls).Arguments.GetRawText());
    }

    [Fact]
    public async Task SeveralMistakes_AreNamedInOneError()
    {
        await using var rig = new RegistryRig(schema: AllTypes);

        var r = await rig.CallAsync("""{"colour":1,"limit":"many","verdict":"MAYBE"}""");

        Assert.Equal(
            "Tool 'fake_save' has no argument 'colour'. Accepted: verdict, limit, angle, all, name, fields, ids, changes, hwnd, options, untyped, vector. " +
            "Argument 'limit' must be an integer (got 'many'). Argument 'verdict' must be one of PASS, NOT_MEASURABLE (got 'MAYBE'). Nothing was done.",
            Message(r));
    }

    [Fact]
    public async Task LongWrongValue_IsShortenedInTheError()
    {
        await using var rig = new RegistryRig(schema: AllTypes);

        var r = await rig.CallAsync(JsonSerializer.Serialize(new { limit = new string('x', 5_000) }));

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.InRange(Message(r).Length, 60, 160);
    }

    /// <summary>What the schemas promise must pass: every default and every fixed word, and no type the check does not know.</summary>
    [Fact]
    public async Task EveryTool_PassesItsOwnDefaultsAndWords()
    {
        await using var sp = TestGateway.BuildProvider(out _);
        string[] known = ["string", "integer", "number", "boolean", "array", "object"];
        var tools = sp.GetRequiredService<ToolRegistry>().Tools;
        Assert.NotEmpty(tools);
        foreach (var tool in tools)
        {
            foreach (var p in tool.InputSchema.GetProperty("properties").EnumerateObject())
            {
                var type = p.Value.GetProperty("type");
                var types = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()).ToArray() : [type.GetString()];
                Assert.True(types.All(known.Contains), $"{tool.Name}.{p.Name}: {type}");

                var values = p.Value.TryGetProperty("enum", out var words) ? words.EnumerateArray().ToList() : [];
                if (p.Value.TryGetProperty("default", out var standard))
                {
                    values.Add(standard);
                }

                foreach (var value in values)
                {
                    await using var rig = new RegistryRig(schema: tool.InputSchema);
                    var r = await rig.CallAsync(new JsonObject { [p.Name] = JsonNode.Parse(value.GetRawText()) }.ToJsonString());
                    Assert.False(r.IsError, $"{tool.Name}.{p.Name} = {value}: {(r.IsError ? Message(r) : null)}");
                }
            }
        }
    }

    // Without a pid: if the check ever breaks, the Bridge tools stop at the missing pid and never reach a Revit on this machine.
    [Theory]
    [InlineData("scenario_list_runs", """{"verdict":"MAYBE"}""", "'verdict' must be one of PASS, FAIL, SUSPECT, ERROR, RUNNING (got 'MAYBE')")]
    [InlineData("runs_list", """{"verdict":"MAYBE"}""", "'verdict' must be one of PASS, FAIL, SUSPECT, ERROR, RUNNING, SKIPPED, UNKNOWN (got 'MAYBE')")]
    [InlineData("selection_set", """{"ids":[1,null]}""", "'ids' must be a list of integers (item 2 is null)")]
    [InlineData("model_query_elements", """{"category":"OST_Walls","limit":"all"}""", "'limit' must be an integer (got 'all')")]
    [InlineData("ui_wait", """{"window":"x","state":"ready"}""", "'state' must be one of appears, gone, enabled (got 'ready')")]
    [InlineData("ui_wait", """{"window":"x","state":"checked"}""", "'state' must be one of appears, gone, enabled (got 'checked')")] // a word of ui_toggle
    public async Task RealTools_RefuseIt_BeforeTheyNeedRevit(string tool, string args, string expected)
    {
        await using var sp = TestGateway.BuildProvider(out _);

        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonDocument.Parse(args).RootElement, "s", CancellationToken.None);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains(expected, Message(r));
    }

    // A pid that cannot exist: the calls stop at their target.
    [Theory]
    [InlineData("ui_wait", "\"exists\"")]
    [InlineData("ui_wait", "\"Visible\"")]
    [InlineData("ui_wait", "\"appear\"")]
    [InlineData("ui_toggle", "true")]
    [InlineData("ui_toggle", "\"False\"")]
    [InlineData("ui_toggle", "1")]
    [InlineData("ui_toggle", "\"checked\"")]
    [InlineData("ui_toggle", "\"unchecked\"")]
    public async Task WordsThatAToolReadsAsWell_AreNotRefused(string tool, string state)
    {
        await using var sp = TestGateway.BuildProvider(out _);
        var args = JsonDocument.Parse($$"""{"pid":999999999,"selector":"id=x","timeout_s":0,"state":{{state}}}""").RootElement;

        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, args, "s", CancellationToken.None);

        Assert.True(r.IsError);
        Assert.DoesNotContain("'state'", Message(r));
    }

    [Theory]
    [InlineData("scenario_list_runs", """{"verdict":"pass","limit":"5"}""")]
    [InlineData("scenario_list_runs", """{"verdict":"RUNNING"}""")]
    [InlineData("scenario_list_runs", """{"verdict":""}""")]
    [InlineData("runs_list", """{"verdict":"running"}""")]
    [InlineData("runs_list", """{"verdict":"SKIPPED"}""")]
    public async Task ListingRuns_StillTakesEveryVerdictARunCanHave(string tool, string args)
    {
        await using var sp = TestGateway.BuildProvider(out _);
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonDocument.Parse(args).RootElement, "s", CancellationToken.None);
        Assert.False(r.IsError, r.IsError ? Message(r) : null);
    }
}

/// <summary>
/// A client's cancel reaches the running tool, which gets a moment to clean up; nobody waits for a tool that does not listen.
/// The cancel used to end the call only: the tool ran on without a signal and without its time limit.
/// </summary>
public class ToolCancelTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15); // only a broken gateway takes that long

    private static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string Message(ToolResult r) => r.Structured!.Value.GetProperty("message").GetString()!;

    /// <summary>Cancels while the tool runs and returns the answer the client gets. The MCP server cancels from a pool thread, too.</summary>
    private static async Task<ToolResult> CancelAsync(RegistryRig rig)
    {
        using var client = new CancellationTokenSource();
        var call = rig.CallAsync("{}", client.Token);
        Assert.Single(rig.Tool.Calls);
        await Task.Run(client.Cancel);
        return await call.WaitAsync(Soon);
    }

    [Fact]
    public async Task Cancel_ReachesTheTool_AndTheAnswerWaitsForItsCleanUp()
    {
        var token = CancellationToken.None;
        var cleaning = Signal<bool>();
        var cleaned = Signal<bool>();
        await using var rig = new RegistryRig(async (_, ct) =>
        {
            token = ct;
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                cleaning.SetResult(true);
                await cleaned.Task;
            }

            return null!;
        });
        using var client = new CancellationTokenSource();
        var call = rig.CallAsync("{}", client.Token);

        await Task.Run(client.Cancel);
        await cleaning.Task.WaitAsync(Soon);
        Assert.False(call.IsCompleted);
        cleaned.SetResult(true);
        var r = await call.WaitAsync(Soon);

        Assert.Equal(GatewayErrorCodes.Timeout, r.ErrorCode);
        Assert.Equal("Call to 'fake_save' was cancelled by the client.", Message(r));
        Assert.Same(r, Assert.Single(rig.Completed));
        Assert.Throws<ObjectDisposedException>(() => token.WaitHandle); // the link to the client ends with the tool
    }

    [Fact]
    public async Task ToolThatIgnoresTheCancel_IsNotWaitedFor_AndTheAnswerSaysSo()
    {
        var token = CancellationToken.None;
        var release = Signal<bool>();
        await using var rig = new RegistryRig(async (_, ct) =>
        {
            token = ct;
            await release.Task;
            return ToolResult.Json(new { ok = true });
        }, grace: TimeSpan.Zero);

        var r = await CancelAsync(rig);

        Assert.Equal(GatewayErrorCodes.Timeout, r.ErrorCode);
        Assert.StartsWith("Call to 'fake_save' was cancelled by the client", Message(r));
        Assert.Contains("may still be running", Message(r));
        Assert.True(token.IsCancellationRequested); // it can still notice later
        release.SetResult(true);
    }

    [Fact]
    public async Task ToolThatEndsWithAResult_KeepsIt()
    {
        // scenario_run does this: a stopped run still has a report.
        await using var rig = new RegistryRig(async (_, ct) =>
        {
            await Task.WhenAny(Task.Delay(Timeout.Infinite, ct));
            return ToolResult.Json(new { stopped = true });
        });

        var r = await CancelAsync(rig);

        Assert.True(r.Structured!.Value.GetProperty("stopped").GetBoolean());
        Assert.Null(Assert.Single(rig.Audit.Recent()).ErrorCode);
    }

    [Fact]
    public async Task ToolThatEndsWithItsOwnError_KeepsIt()
    {
        await using var rig = new RegistryRig(async (_, ct) =>
        {
            await Task.WhenAny(Task.Delay(Timeout.Infinite, ct));
            throw GatewayException.Dependency("stopped after item 3 of 5");
        });

        var r = await CancelAsync(rig);

        Assert.Equal(GatewayErrorCodes.DependencyFailed, r.ErrorCode);
        Assert.Equal("stopped after item 3 of 5", Message(r));
    }

    [Fact]
    public async Task CallCancelledBeforeItStarts_DoesNotStart()
    {
        await using var rig = new RegistryRig();

        var r = await rig.CallAsync("{}", new CancellationToken(canceled: true));

        Assert.Equal(GatewayErrorCodes.Timeout, r.ErrorCode);
        Assert.Contains("cancelled by the client", Message(r));
        Assert.Empty(rig.Tool.Calls);
        Assert.Equal(0, rig.Started);
    }

    [Fact]
    public async Task CancelAfterTheAnswer_ChangesNothing()
    {
        var token = CancellationToken.None;
        await using var rig = new RegistryRig((_, ct) =>
        {
            token = ct;
            return Task.FromResult(ToolResult.Json(new { ok = true }));
        });
        using var client = new CancellationTokenSource();

        Assert.False((await rig.CallAsync("{}", client.Token)).IsError);
        client.Cancel();

        Assert.False(token.IsCancellationRequested);
        Assert.Single(rig.Completed);
    }

    [Fact]
    public async Task TimeLimit_StillStopsTheTool_AndIsNotCalledACancel()
    {
        await using var rig = new RegistryRig(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null!;
        }, timeout: TimeSpan.FromMilliseconds(50));

        var r = await rig.CallAsync("{}").WaitAsync(Soon);

        Assert.Equal(GatewayErrorCodes.Timeout, r.ErrorCode);
        Assert.Contains("exceeded its", Message(r));
    }
}
