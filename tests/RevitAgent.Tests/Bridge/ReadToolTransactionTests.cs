using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Mcp;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// Three tools of permission Read start a transaction in Revit for some calls, and roll it back. For these calls they need what a changing tool
/// needs: a Revit that the gateway launched or that has "Let AI act" on, and a sandbox copy. An original gets none, whatever the owner's switches say.
/// </summary>
public class ReadToolTransactionTests
{
    private const int Pid = 616161;
    private const string CloseLook = """{"ids":[5],"document":"house"}""";
    private const string AreaLook = """{"points":[[0,0,0],[1,1,1]],"units":"m"}""";
    private const string Ifc = """{"format":"IFC","document":"house"}""";
    private const string Swing = """{"checks":["design"],"units":"mm","document":"house","items":[{"kind":"family_instance","type":"Single Window","points":[[6825,15470]],"opens_to":[6825,16000]}]}""";

    public static TheoryData<string, string> Transactions => new()
    {
        { BridgeToolNames.ViewExportImage, CloseLook },
        { BridgeToolNames.ViewExportImage, AreaLook },
        { BridgeToolNames.DocExport, Ifc },
    };

    [Theory]
    [MemberData(nameof(Transactions))]
    public async Task ARevitThatTheOwnerDidNotRelease_IsNotEvenAsked(string tool, string arguments)
    {
        foreach (var before in new Action<Rig>[] { _ => { }, GrantThatRanOut })
        {
            await using var rig = new Rig();
            before(rig);
            var r = await rig.Call(tool, arguments);
            Assert.Equal(GatewayErrorCodes.PermissionDenied, r.ErrorCode);
            Assert.Contains(ActionGuard.DashboardSwitch, r.Structured!.Value.GetRawText(), StringComparison.Ordinal);
            Assert.Empty(rig.Requests);
        }
    }

    [Theory]
    [MemberData(nameof(Transactions))]
    public async Task ACopy_InAReleasedRevitOrOneOfTheGateway_IsWorkedOn_UnderItsFullPath(string tool, string arguments)
    {
        foreach (var launched in new[] { false, true })
        {
            await using var rig = new Rig(launched);
            if (!launched)
            {
                rig.Grant();
            }

            var r = await rig.Call(tool, arguments);
            Assert.False(r.IsError, r.Structured?.GetRawText());
            Assert.Equal([BridgeToolNames.DocInfo, tool], rig.Requests.Select(q => q.Tool));
            Assert.Equal(rig.Copy, rig.Requests.Last().Args.GetProperty("document").GetString());
        }
    }

    [Theory]
    [MemberData(nameof(Transactions))]
    public async Task AnOriginal_IsRefused_AlsoWithTheOwnersSwitchOff(string tool, string arguments)
    {
        foreach (var switchOff in new[] { false, true })
        {
            await using var rig = new Rig(launched: true) { File = @"C:\Projects\house.rvt" };
            if (switchOff)
            {
                rig.OriginalsMayBeEdited();
            }

            var r = await rig.Call(tool, arguments);
            Assert.Equal(GatewayErrorCodes.SandboxViolation, r.ErrorCode);
            Assert.Contains("sandbox_copy_model", r.Structured!.Value.GetRawText(), StringComparison.Ordinal);
            Assert.Equal([BridgeToolNames.DocInfo], rig.Requests.Select(q => q.Tool));
        }
    }

    /// <summary>The right is checked when it is used: here it ends while the call waits for the answer to its first question.</summary>
    [Theory]
    [MemberData(nameof(Transactions))]
    [InlineData(BridgeToolNames.ModelCheck, Swing)]
    public async Task AGrantTakenBackWhileTheCallWaits_StopsIt(string tool, string arguments)
    {
        await using var rig = new Rig();
        rig.Grant();
        rig.WhileAsked = rig.Grants.RevokeAll;
        var r = await rig.Call(tool, arguments);
        Assert.Equal(GatewayErrorCodes.PermissionDenied, r.ErrorCode);
        Assert.Equal([BridgeToolNames.DocInfo], rig.Requests.Select(q => q.Tool));
    }

    /// <summary>A family out of a model file: the file is copied first, for minutes when it is big, and then opened in the Revit of the user.</summary>
    [Fact]
    public async Task AGrantTakenBackBeforeAModelFileIsOpened_KeepsItClosed()
    {
        await using var rig = new Rig();
        rig.Grant();
        rig.WhileAsked = rig.Grants.RevokeAll;
        var model = Path.Combine(TestGateway.NewTempDir("revitagent_model_"), "sample.rvt");
        await File.WriteAllTextAsync(model, "a model");
        var r = await rig.Call(BridgeToolNames.ModelCreateElements, JsonSerializer.Serialize(new { items = new[] { new { kind = "family", path = model, name = "Chair" } } }));
        Assert.Equal(GatewayErrorCodes.PermissionDenied, r.ErrorCode);
        Assert.Contains("Let AI act", r.Structured!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Equal([BridgeToolNames.DocInfo], rig.Requests.Select(q => q.Tool));
    }

    /// <summary>The check itself only reads, so it is not refused; it does without the temporary plan.</summary>
    [Fact]
    public async Task TheCheck_InARevitThatTheOwnerDidNotRelease_RunsWithoutATemporaryPlan()
    {
        foreach (var before in new Action<Rig>[] { _ => { }, GrantThatRanOut })
        {
            await using var rig = new Rig();
            before(rig);
            var r = await rig.Call(BridgeToolNames.ModelCheck, Swing);
            Assert.False(r.IsError, r.Structured?.GetRawText());
            var sent = Assert.Single(rig.Requests);
            Assert.Equal(BridgeToolNames.ModelCheck, sent.Tool);
            Assert.False(sent.Args.TryGetProperty(CheckVocabulary.OnCopy, out _));
            Assert.Equal(CheckVocabulary.NoGrant, sent.Args.GetProperty(CheckVocabulary.NoPlanBecause).GetString());
            Assert.Equal("house", sent.Args.GetProperty("document").GetString());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCheck_OfACopy_InAReleasedRevitOrOneOfTheGateway_MayMakeThePlan(bool launched)
    {
        await using var rig = new Rig(launched);
        if (!launched)
        {
            rig.Grant();
        }

        var r = await rig.Call(BridgeToolNames.ModelCheck, Swing);
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.True(rig.Requests.Last().Args.GetProperty(CheckVocabulary.OnCopy).GetBoolean());
        Assert.False(rig.Requests.Last().Args.TryGetProperty(CheckVocabulary.NoPlanBecause, out _));
    }

    [Fact]
    public async Task TheCheck_OfAnOriginal_MakesNoPlan_AlsoWithTheOwnersSwitchOff()
    {
        await using var rig = new Rig(launched: true) { File = @"C:\Projects\house.rvt" };
        rig.OriginalsMayBeEdited();
        var r = await rig.Call(BridgeToolNames.ModelCheck, Swing);
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.False(rig.Requests.Last().Args.TryGetProperty(CheckVocabulary.OnCopy, out _));
        Assert.Equal(CheckVocabulary.Original, rig.Requests.Last().Args.GetProperty(CheckVocabulary.NoPlanBecause).GetString());
    }

    /// <summary>What starts no transaction stays free: the owner's Revit may always be read.</summary>
    [Theory]
    [InlineData(BridgeToolNames.ViewExportImage, """{}""")]
    [InlineData(BridgeToolNames.DocExport, """{"format":"pdf","views":["A-101"]}""")]
    [InlineData(BridgeToolNames.DocExport, """{"format":"dwg","views":["A-101"]}""")]
    [InlineData(BridgeToolNames.ModelCheck, """{"checks":["duplicates"]}""")]
    public async Task CallsThatOnlyRead_NeedNeitherAGrantNorACopy(string tool, string arguments)
    {
        await using var rig = new Rig { File = @"C:\Projects\house.rvt" };
        var r = await rig.Call(tool, arguments);
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal(tool, Assert.Single(rig.Requests).Tool);
    }

    /// <summary>
    /// Every place of the Bridge that starts a transaction or an edit mode. A new one belongs to a tool that changes the model
    /// (<c>SandboxDocument</c>); when a Read tool reaches it, that tool needs <c>SandboxWhen</c> or <c>TellCopy</c> and a case above.
    /// </summary>
    [Fact]
    public void EveryPlaceThatStartsATransaction_IsKnown()
    {
        Assert.Equal(
            [
                "CreateRoofStairKinds.cs 1", // model_create_elements: stair
                "DocumentExportTools.cs 1", // doc_export: ifc
                "HoleCutter.cs 2", // model_create_elements: opening
                "LookTool.cs 1", // view_export_image: ids, points
                "ModelEdit.cs 2", // the changing tools
                "ScheduleTools.cs 1", // schedule_create
                "TemporaryView.cs 1", // view_export_image: ids, points; model_check: opens_to, hinge_at
                "WallJoins.cs 1", // model_create_elements: wall with an outline
            ],
            PlacesOf(@"new (Transaction|TransactionGroup|\w*EditScope)\("));
    }

    /// <summary>
    /// Every place of the Bridge that has such a transaction made for it. The test above does not see a new one, since the transaction itself is in
    /// ModelEdit or TemporaryView; what is said there about Read tools holds here too.
    /// </summary>
    [Fact]
    public void EveryPlaceThatHasATransactionMade_IsKnown() => Assert.Equal(
        [
            "CreateRoofStairKinds.cs 2", // model_create_elements: stair
            "CreateTools.cs 3", // model_create_elements
            "EditTools.cs 1", // model_set_values
            "HoleCutter.cs 2", // model_create_elements: opening
            "JoinOrders.cs 1", // model_create_elements: beams_cut
            "LookTool.cs 2", // view_export_image: ids, points (SandboxWhen)
            "ProjectPositionTools.cs 1", // project_set_position
            "SwingPlans.cs 1", // model_check: opens_to, hinge_at (TellCopy)
            "TransformJoins.cs 1", // model_transform_elements: join, unjoin, cut_joined
            "TransformTools.cs 5", // model_transform_elements
            "ViewChangeTool.cs 1", // view_change
            "WallJoins.cs 1", // model_create_elements: wall with an outline
        ],
        PlacesOf(@"ModelEdit\.(Run|RunGroup|InTransaction)\(|TemporaryView\.Undone(<\w+>)?\("));

    /// <summary>
    /// In a Revit that the gateway launched the Bridge knows the sandbox too, and asks before anything starts. So a tool whose flag was forgotten in
    /// the catalog changes no original there.
    /// </summary>
    [Theory]
    [InlineData("ModelEdit.cs", "void InTransaction(", "Transact(", "NeedsCopy(doc, tool);")]
    [InlineData("ModelEdit.cs", "WireObject RunGroup(", "new TransactionGroup(", "NeedsCopy(doc, tool);")]
    [InlineData("TemporaryView.cs", "T Undone<T>(", "new Transaction(", "ModelEdit.NeedsCopy(doc, tool);")]
    [InlineData("ScheduleTools.cs", "object? Create(", "new Transaction(", "ModelEdit.NeedsCopy(doc, ")]
    [InlineData("LookTool.cs", "WireObject Run(", "Take(doc", "TemporaryView.Refusal(doc)")]
    [InlineData("DocumentExportTools.cs", "Writer Ifc(", "new Transaction(", "TemporaryView.Refusal(doc)")]
    public void TheBridgeAsksForACopyToo_BeforeItStartsATransaction(string file, string method, string start, string question)
    {
        var code = File.ReadAllText(Path.Combine(CoreHintTests.FindRepoRoot(), "src", "RevitAgent.Bridge", "Tools", file));
        var from = code.IndexOf(method, StringComparison.Ordinal);
        Assert.True(from >= 0, method + " is not in " + file);
        var to = code.IndexOf(start, from, StringComparison.Ordinal);
        Assert.True(to >= 0, start + " is not in " + method);
        Assert.Contains(question, code[from..to], StringComparison.Ordinal);
    }

    private static IEnumerable<string> PlacesOf(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(CoreHintTests.FindRepoRoot(), "src", "RevitAgent.Bridge"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) && !f.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))
            .Select(f => (Name: Path.GetFileName(f), Count: Regex.Matches(File.ReadAllText(f), pattern).Count))
            .Where(f => f.Count > 0).OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => f.Name + " " + f.Count);

    private static void GrantThatRanOut(Rig rig)
    {
        rig.Grant();
        rig.Time.Now += TimeSpan.FromMinutes(61);
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.Ticks;
    }

    /// <summary>A gateway and one Revit with one open document; no grant yet.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly ServiceProvider _sp;
        private readonly Task _server;

        public Rig(bool launched = false)
        {
            Grants = new ActionGrantStore(Time, _ => FakeRevitProbe.DefaultStart);
            var pipe = BridgeClientProtocolTests.NewPipeName();
            _sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s =>
            {
                s.AddSingleton(Grants);
                if (launched)
                {
                    s.AddSingleton<IOwnedProcessLookup>(new OwnedByGateway());
                }
            });
            File = Copy = Path.Combine(paths.RunsDir, "r1", "house.rvt");
            _server = ScheduleCreateToolTests.RunScriptedBridge(
                pipe,
                2,
                (tool, _) =>
                {
                    if (tool != BridgeToolNames.DocInfo)
                    {
                        return """{"done":true}""";
                    }

                    WhileAsked?.Invoke();
                    return JsonSerializer.Serialize(new { title = "house", path = File, is_active = true });
                },
                Requests,
                _stop.Token);
        }

        public FakeTime Time { get; } = new();

        public ActionGrantStore Grants { get; }

        public ConcurrentQueue<(string Tool, JsonElement Args)> Requests { get; } = new();

        public string Copy { get; }

        /// <summary>The open document; the copy when nothing else is said.</summary>
        public string File { get; init; }

        public Action? WhileAsked { get; set; }

        public void Grant() => Grants.Grant(GrantScope.Pid, Pid, TimeSpan.FromHours(1));

        /// <summary>Level Auto with "Edit copies only" off.</summary>
        public void OriginalsMayBeEdited()
        {
            var policy = _sp.GetRequiredService<GatewayPolicy>();
            policy.EnforceSandbox = false;
            policy.AllowAuto(TimeSpan.FromHours(1));
        }

        public Task<ToolResult> Call(string tool, string arguments)
        {
            var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!;
            args["pid"] = JsonSerializer.SerializeToElement(Pid);
            return _sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await Task.WhenAny(_server, Task.Delay(2000));
            await _sp.DisposeAsync();
            _stop.Dispose();
        }
    }
}
