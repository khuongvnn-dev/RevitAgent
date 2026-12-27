using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>How doc_close gets rid of the active document, which Revit's API cannot close.</summary>
public class ClosePlanTests
{
    private const int Pid = 616161;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20); // a test never waits for a fake Bridge that nobody calls

    [Theory]
    // active, activate_other, another has a file, helper allowed, is the helper
    [InlineData(false, false, false, false, false, CloseStep.Close)]
    [InlineData(false, true, true, true, false, CloseStep.Close)]
    [InlineData(true, false, true, true, false, CloseStep.Refuse)] // nobody said that another one may become active
    [InlineData(true, true, true, true, false, CloseStep.SwitchToOther)]
    [InlineData(true, true, false, true, false, CloseStep.OpenEmptyProject)] // alone, or beside a "Project1" that was never saved
    [InlineData(true, true, false, false, false, CloseStep.Refuse)] // a person's Revit
    [InlineData(true, true, false, true, true, CloseStep.Refuse)] // the helper is not closed for another helper
    [InlineData(true, true, true, true, true, CloseStep.SwitchToOther)]
    public void First(bool active, bool activateOther, bool hasOther, bool mayOpenEmpty, bool isEmpty, CloseStep expected) =>
        Assert.Equal(expected, ClosePlan.First(active, activateOther, hasOther, mayOpenEmpty, isEmpty));

    [Fact]
    public void Refusal_TellsTheWayOut()
    {
        Assert.Contains("activate_other=true: another open document", ClosePlan.Refusal("M", activateOther: false, hasOther: true, mayOpenEmpty: true, isEmptyProject: false));
        Assert.Contains("activate_other=true: no other open document has a file, so an empty helper", ClosePlan.Refusal("M", false, false, true, false));
        var persons = ClosePlan.Refusal("M", activateOther: true, hasOther: false, mayOpenEmpty: false, isEmptyProject: false);
        Assert.Contains("doc_open first", persons);
        Assert.DoesNotContain("revit_close", persons); // never for a person's Revit
        Assert.Contains("revit_close", ClosePlan.Refusal("M", true, false, true, isEmptyProject: true));
        Assert.Contains("did not make another document active", ClosePlan.Refusal("M", true, true, true, false));
    }

    [Fact]
    public void EachRevitProcess_HasItsOwnHelper()
    {
        var start = new DateTime(2026, 12, 27, 18, 30, 5);
        Assert.Equal("empty-helper-4711-20261227183005.rvt", ClosePlan.HelperName(4711, start));
        Assert.NotEqual(ClosePlan.HelperName(4711, start), ClosePlan.HelperName(4711, start.AddMinutes(1)));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)] // it was not allowed to make another document active
    [InlineData(false, true, false)] // a Revit that a person opened gets no document that nobody asked for
    public async Task DocClose_TellsWhereAHelperMayBe_OnlyInARevitOfTheGateway(bool launched, bool activateOther, bool told)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        string? copy = null;
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s =>
        {
            if (launched)
            {
                s.AddSingleton<IOwnedProcessLookup>(new OwnedByGateway());
            }
        });
        copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var helpers = Directory.CreateDirectory(Path.Combine(paths.RunsDir, "helper")).FullName;
        var (old, open) = (Path.Combine(helpers, ClosePlan.HelperPrefix + "1.rvt"), Path.Combine(helpers, ClosePlan.HelperPrefix + "2.rvt"));
        await File.WriteAllTextAsync(old, "old");
        await File.WriteAllTextAsync(open, "of today");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
        var server = ScheduleCreateToolTests.RunScriptedBridge(
            pipe, 2, (tool, _) => tool == "doc_info" ? JsonSerializer.Serialize(new { title = "model", path = copy }) : """{"closed":true}""", requests);

        var foreign = await CloseAsync(sp, new { pid = Pid, activate_other = activateOther, helper_folder = @"C:\elsewhere" });
        Assert.Equal(GatewayErrorCodes.ValidationFailed, foreign.ErrorCode); // only the gateway says where
        var r = await CloseAsync(sp, new { pid = Pid, activate_other = activateOther });
        await server.WaitAsync(Limit);

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        var args = requests.Last(c => c.Tool == "doc_close").Args;
        Assert.Equal(told, args.TryGetProperty(ClosePlan.HelperFolder, out var folder));
        if (told)
        {
            Assert.Equal(helpers, folder.GetString());
        }

        Assert.Equal(!told, File.Exists(old));
        Assert.True(File.Exists(open));
    }

    private static async Task<ToolResult> CloseAsync(IServiceProvider sp, object args)
    {
        using var stop = new CancellationTokenSource(Limit);
        return await sp.GetRequiredService<ToolRegistry>().InvokeAsync("doc_close", JsonSerializer.SerializeToElement(args), "t", stop.Token);
    }
}
