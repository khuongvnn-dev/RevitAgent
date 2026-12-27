using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>doc_new with a scripted Bridge.</summary>
public class DocNewToolTests
{
    private const int Pid = 616161;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20); // a test never waits for a fake Bridge that has given up

    private static async Task<ToolResult> CallAsync(IServiceProvider sp, string tool, object args)
    {
        using var stop = new CancellationTokenSource(Limit);
        return await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", stop.Token);
    }

    private static string TextOf(ToolResult r) => (r.Content[0] as TextContent)?.Text ?? string.Empty;

    /// <summary>What the Bridge does with doc_new: first the template, then the file.</summary>
    private static string Make(JsonElement args, string template)
    {
        if (args.TryGetProperty("path", out var path))
        {
            File.WriteAllText(path.GetString()!, "a new project");
        }

        return JsonSerializer.Serialize(new { template, created = true });
    }

    [Fact]
    public async Task ANewProject_IsMadeInARun_RecordedAndOpened()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe);
        var template = Path.Combine(paths.Root, "Systems.rte");
        await File.WriteAllTextAsync(template, "a template");
        var server = ScheduleCreateToolTests.RunScriptedBridge(
            pipe, 3, (tool, args) => tool == "doc_new" ? Make(args, template) : """{"opened":true,"title":"Boiler room","is_active":true}""", requests);

        var r = await CallAsync(sp, "doc_new", new { pid = Pid, template = "Systems", name = "Boiler room.rvt" });
        await server.WaitAsync(Limit);

        Assert.False(r.IsError, TextOf(r));
        var calls = requests.ToArray();
        Assert.Equal(["doc_new", "doc_new", "doc_open"], calls.Select(c => c.Tool));
        Assert.Equal("Systems", calls[0].Args.GetProperty("template").GetString());
        Assert.False(calls[0].Args.TryGetProperty("path", out _)); // only the template: nothing is made yet
        var path = calls[1].Args.GetProperty("path").GetString()!;
        Assert.Equal(template, calls[1].Args.GetProperty("template").GetString());
        Assert.Equal(path, calls[2].Args.GetProperty("path").GetString());
        Assert.StartsWith(paths.RunsDir, path);
        Assert.Equal("Boiler room.rvt", Path.GetFileName(path));

        var result = r.Structured!.Value;
        Assert.Equal(path, result.GetProperty("path").GetString());
        Assert.True(result.GetProperty("template_unchanged").GetBoolean());
        Assert.True(result.GetProperty("is_active").GetBoolean());
        var info = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(result.GetProperty("run_dir").GetString()!, "run-info.json"))).RootElement;
        var entry = Assert.Single(info.GetProperty("copies").EnumerateArray());
        Assert.Equal(path, entry.GetProperty("copy_path").GetString());
        Assert.Equal(template, entry.GetProperty("source").GetString());
        Assert.Equal("new_project", entry.GetProperty("made").GetString());
        Assert.Equal("a template", await File.ReadAllTextAsync(template));
    }

    [Fact]
    public async Task ANameThatIsTaken_GetsANumber_AndAPathIsNoName()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe);
        var template = Path.Combine(paths.Root, "Systems.rte");
        await File.WriteAllTextAsync(template, "a template");
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 7, (tool, args) => tool == "doc_new" ? Make(args, template) : """{"opened":true}""", requests);

        var first = (await CallAsync(sp, "doc_new", new { pid = Pid })).Structured!.Value;
        var second = (await CallAsync(sp, "doc_new", new { pid = Pid, run_id = first.GetProperty("run_id").GetString() })).Structured!.Value;
        var path = await CallAsync(sp, "doc_new", new { pid = Pid, name = @"..\outside" });
        await server.WaitAsync(Limit);

        Assert.Equal("new-project.rvt", Path.GetFileName(first.GetProperty("path").GetString()));
        Assert.Equal("new-project-2.rvt", Path.GetFileName(second.GetProperty("path").GetString()));
        Assert.Equal(first.GetProperty("run_id").GetString(), second.GetProperty("run_id").GetString());
        Assert.False(second.GetProperty("run_created").GetBoolean());
        Assert.Equal(GatewayErrorCodes.ValidationFailed, path.ErrorCode);
    }

    [Fact]
    public async Task AWrongTemplate_LeavesNoRunBehind_AndTheListComesThrough()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
            """{"id":"x","ok":false,"error":{"code":"VALIDATION_FAILED","message":"There is no template named 'Sytems'. Templates of this Revit: D:\\T\\Systems.rte."}}""");
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe);

        var r = await CallAsync(sp, "doc_new", new { pid = Pid, template = "Sytems" });
        await server.WaitAsync(Limit);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("Systems.rte", TextOf(r));
        Assert.Empty(Directory.EnumerateFiles(paths.RunsDir, "run-info.json", SearchOption.AllDirectories));
    }
}
