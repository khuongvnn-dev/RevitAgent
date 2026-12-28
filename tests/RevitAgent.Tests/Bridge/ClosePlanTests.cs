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
    // active, activate_other, another has a file, helper allowed, is the helper, unsaved changes without save=false
    [InlineData(false, false, false, false, false, false, CloseStep.Close)]
    [InlineData(false, true, true, true, false, false, CloseStep.Close)]
    [InlineData(true, false, true, true, false, false, CloseStep.Refuse)] // nobody said that another one may become active
    [InlineData(true, true, true, true, false, false, CloseStep.SwitchToOther)]
    [InlineData(true, true, false, true, false, false, CloseStep.OpenEmptyProject)] // alone, or beside a "Project1" that was never saved
    [InlineData(true, true, false, true, false, true, CloseStep.Refuse)] // the last model keeps its unsaved changes
    [InlineData(true, true, true, true, false, true, CloseStep.SwitchToOther)] // as before
    [InlineData(true, true, false, false, false, false, CloseStep.Refuse)] // a person's Revit
    [InlineData(true, true, false, true, true, false, CloseStep.Refuse)] // the helper is not closed for another helper
    [InlineData(true, true, true, true, true, false, CloseStep.SwitchToOther)]
    public void First(bool active, bool activateOther, bool hasOther, bool mayOpenEmpty, bool isEmpty, bool losesChanges, CloseStep expected) =>
        Assert.Equal(expected, ClosePlan.First(active, activateOther, hasOther, mayOpenEmpty, isEmpty, losesChanges));

    [Fact]
    public void Refusal_TellsTheWayOut()
    {
        Assert.Contains("activate_other=true: another open document", ClosePlan.Refusal("M", activateOther: false, hasOther: true, mayOpenEmpty: true, isEmptyProject: false, losesChanges: false));
        Assert.Contains("activate_other=true: no other open document has a file, so an empty helper", ClosePlan.Refusal("M", false, false, true, false, false));
        var persons = ClosePlan.Refusal("M", activateOther: true, hasOther: false, mayOpenEmpty: false, isEmptyProject: false, losesChanges: false);
        Assert.Contains("doc_open first", persons);
        Assert.DoesNotContain("revit_close", persons); // never for a person's Revit
        Assert.Contains("revit_close", ClosePlan.Refusal("M", true, false, true, isEmptyProject: true, losesChanges: false));
        Assert.Contains("did not make another document active", ClosePlan.Refusal("M", true, true, true, false, false));
    }

    [Fact]
    public void TheLastModelWithUnsavedChanges_StaysOpen_AndTheAnswerNamesBothWays()
    {
        var kept = ClosePlan.Refusal("M", activateOther: true, hasOther: false, mayOpenEmpty: true, isEmptyProject: false, losesChanges: true);
        Assert.Contains("unsaved changes", kept);
        Assert.Contains("doc_save", kept);
        Assert.Contains("save=false", kept);
        Assert.Contains("doc_open first", ClosePlan.Refusal("M", true, false, false, false, losesChanges: true)); // a person's Revit: as before
    }

    /// <summary>Review finding 2026-12-27: a helper that stayed open, because somebody had drawn in it, came to the front before a real model.</summary>
    [Theory]
    [InlineData(null, "helper,B,C", "B")]
    [InlineData("C", "helper,B,C", "C")]
    [InlineData("helper", "helper,B", "B")]
    [InlineData(null, "helper", "helper")]
    [InlineData("helper", "helper", "helper")]
    [InlineData(null, "", null)]
    public void TheHelper_ComesToTheFront_OnlyWhenThereIsNoOther(string? named, string open, string? expected) =>
        Assert.Equal(expected, ClosePlan.PickOther(named, open.Split(',', StringSplitOptions.RemoveEmptyEntries), d => d == "helper"));

    [Fact]
    public void AHelperThatSomebodySaved_IsNoEmptyOneAnyMore()
    {
        Assert.True(ClosePlan.IsUntouched(ClosePlan.Untouched));
        Assert.True(ClosePlan.IsUntouched(ClosePlan.Untouched.AddSeconds(2))); // FAT counts in steps of two seconds
        Assert.False(ClosePlan.IsUntouched(new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc)));
        Assert.Contains("save_as", ClosePlan.SaveRefusal("empty-helper-1"));
    }

    [Fact]
    public void EachRevitProcess_HasItsOwnHelper()
    {
        var start = new DateTime(2026, 12, 27, 18, 30, 5);
        Assert.Equal("empty-helper-4711-20261227183005.rvt", ClosePlan.HelperName(4711, start));
        Assert.NotEqual(ClosePlan.HelperName(4711, start), ClosePlan.HelperName(4711, start.AddMinutes(1)));
        Assert.Equal("empty-helper-4711-20261227183005-2.rvt", ClosePlan.HelperName(4711, start, 2)); // somebody saved in the first
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)] // so that the refusal can name activate_other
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
        var saved = Path.Combine(helpers, ClosePlan.HelperPrefix + "3.rvt");
        await File.WriteAllTextAsync(saved, "somebody's work");
        foreach (var (file, days, write) in new[] { (old, 3, ClosePlan.Untouched), (open, 0, ClosePlan.Untouched), (saved, 3, DateTime.UtcNow.AddDays(-3)) })
        {
            File.SetCreationTimeUtc(file, DateTime.UtcNow.AddDays(-days));
            File.SetLastWriteTimeUtc(file, write);
        }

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
        Assert.True(File.Exists(saved));
        Assert.False(args.TryGetProperty(ClosePlan.MayDiscard, out _)); // nobody said save=false
    }

    [Fact]
    public async Task DocClose_PassesOnAnExplicitSaveFalse_AndNoOtherWayToSayIt()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        string? copy = null;
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IOwnedProcessLookup>(new OwnedByGateway()));
        copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var server = ScheduleCreateToolTests.RunScriptedBridge(
            pipe, 2, (tool, _) => tool == "doc_info" ? JsonSerializer.Serialize(new { title = "model", path = copy }) : """{"closed":true}""", requests);

        Assert.True(sp.GetRequiredService<ToolRegistry>().TryGet("doc_close", out var close));
        Assert.False(close!.InputSchema.GetProperty("properties").GetProperty("save").TryGetProperty("default", out _)); // a client that fills in defaults would say it for the caller
        Assert.Equal(GatewayErrorCodes.ValidationFailed, (await CloseAsync(sp, new { pid = Pid, activate_other = true, may_discard = true })).ErrorCode);
        var r = await CloseAsync(sp, new { pid = Pid, activate_other = true, save = false });
        await server.WaitAsync(Limit);

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        var args = requests.Last(c => c.Tool == "doc_close").Args;
        Assert.True(args.GetProperty(ClosePlan.MayDiscard).GetBoolean());
        Assert.False(args.TryGetProperty("save", out _));
    }

    private static async Task<ToolResult> CloseAsync(IServiceProvider sp, object args)
    {
        using var stop = new CancellationTokenSource(Limit);
        return await sp.GetRequiredService<ToolRegistry>().InvokeAsync("doc_close", JsonSerializer.SerializeToElement(args), "t", stop.Token);
    }
}
