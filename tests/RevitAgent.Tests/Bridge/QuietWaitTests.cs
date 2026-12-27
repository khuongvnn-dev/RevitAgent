using System.Collections.Concurrent;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// A call that waits until Revit has finished calculating the pipe and duct networks. An edit that starts meanwhile can hang Revit for good (seen live
/// on 2026-12-27), so there must be no way round the wait.
/// </summary>
public class QuietWaitTests
{
    /// <summary>Revit's thread, driven by hand: <see cref="Turn"/> is what ExternalEvent.Execute does. It calculates while <see cref="Calculates"/> says so.</summary>
    private sealed class FakeRevit
    {
        private readonly BlockingCollection<QuietWork<FakeRevit>> _queue = [];

        public NullBridgeLog Log { get; } = new();

        public double Now { get; set; } = 1000;

        public Func<double, bool> Calculates { get; set; } = _ => false;

        public List<bool> MayWait { get; } = [];

        public int Asked { get; private set; }

        public CancellationToken Token { get; private set; }

        /// <summary>Set it to keep a waiting call away.</summary>
        public bool Holds { get; set; }

        public QuietWork<FakeRevit> Start(string tool, Func<bool, object?> work, double most = 90)
        {
            var item = new QuietWork<FakeRevit>(tool, most, (_, mayWait) =>
            {
                MayWait.Add(mayWait);
                return work(mayWait);
            }, _ =>
            {
                Asked++;
                return Calculates(Now);
            }, _queue.Add, Log, () => Now, async token =>
            {
                Token = token;
                if (Holds)
                {
                    await Task.Delay(-1, token);
                }

                Now += 0.4;
            });
            _queue.Add(item);
            return item;
        }

        public void Turn()
        {
            Assert.True(_queue.TryTake(out var item, TimeSpan.FromSeconds(10)), "nothing came into the queue");
            item.Run(this);
        }

        public async Task<string> Finish(QuietWork<FakeRevit> call)
        {
            while (!call.Completion.IsCompleted)
            {
                Turn();
            }

            return WireJson.Serialize(await call.Completion);
        }

        public bool IsEmpty => _queue.Count == 0;
    }

    private static WireObject Fine() => new() { { "ok", true } };

    // ---- an edit ----

    [Fact]
    public async Task WhileRevitDoesNotCalculate_ACallRunsAtOnce()
    {
        var revit = new FakeRevit();
        var call = revit.Start(BridgeToolNames.ModelSetValues, _ => Fine());
        Assert.False(call.Started);
        revit.Turn();
        Assert.True(call.Started);
        Assert.Equal("""{"ok":true}""", WireJson.Serialize(await call.Completion));
        Assert.Empty(revit.Log.Lines);
        Assert.False(call.TryCancelIfNotStarted());
    }

    [Theory]
    [InlineData(BridgeToolNames.ModelTransformElements, 2.5, """{"ok":true}""")]
    [InlineData(BridgeToolNames.ModelTransformElements, 22, """{"ok":true,"waited":"waited 22 s for Revit's network calculation"}""")]
    [InlineData(BridgeToolNames.DocSave, 22, """{"ok":true,"waited":"waited 22 s for Revit's network calculation"}""")]
    public async Task AnEditOrASave_BeginsAfterTheCalculation_AndOnlyALongWaitIsTold(string tool, double seconds, string answer)
    {
        var revit = new FakeRevit();
        var end = revit.Now + seconds;
        revit.Calculates = now => now < end;
        var call = revit.Start(tool, _ => revit.Calculates(revit.Now) ? throw new InvalidOperationException("too early") : Fine());
        revit.Turn();
        Assert.False(call.Started); // what happens in Revit now is the user's own work
        Assert.Equal(answer, await revit.Finish(call));
        Assert.Single(revit.MayWait);
        Assert.Matches("^" + tool + " waited .* it has ended$", Assert.Single(revit.Log.Lines));
    }

    [Fact]
    public async Task AnEdit_NeverStarts_WhenTheCalculationDoesNotEnd()
    {
        var revit = new FakeRevit { Calculates = _ => true };
        var call = revit.Start(BridgeToolNames.ModelTransformElements, _ => Fine());
        var error = await Assert.ThrowsAsync<BridgeToolException>(() => revit.Finish(call));
        Assert.Equal(GatewayErrorCodes.Busy, error.Code);
        Assert.Contains("(waited 90 s for Revit's network calculation)", error.Message);
        Assert.Contains("did NOT start", error.Message);
        Assert.Contains("Try again", error.Message);
        Assert.Null(Assert.IsType<WireObject>(error.Details)["running_tool"]); // with it the gateway would send the call again at once
        Assert.Empty(revit.MayWait);
        Assert.True(revit.IsEmpty);
        Assert.Contains("did not start", Assert.Single(revit.Log.Lines));
        Assert.InRange(revit.Now, 1090, 1090.5);
    }

    [Theory]
    [InlineData(BridgeToolNames.DocSave)]
    [InlineData(BridgeToolNames.DocClose)]
    [InlineData(BridgeToolNames.ViewActivate)]
    public async Task ASave_GoesOn_WhenTheCalculationDoesNotEnd(string tool)
    {
        var revit = new FakeRevit { Calculates = _ => true };
        Assert.Contains("waited 90 s", await revit.Finish(revit.Start(tool, _ => Fine())));
    }

    // ---- a read ----

    [Fact]
    public async Task ARead_IsNotDelayed_WhenItNeedsNoCalculatedValue()
    {
        var revit = new FakeRevit { Calculates = _ => true };
        var call = revit.Start(BridgeToolNames.ModelQueryElements, _ => Fine());
        revit.Turn();
        Assert.Equal("""{"ok":true}""", WireJson.Serialize(await call.Completion));
        Assert.Equal(0, revit.Asked);
    }

    [Fact]
    public async Task ARead_ThatComesToACalculatedValue_RunsAgainAfterwards()
    {
        var revit = new FakeRevit();
        var end = revit.Now + 12;
        revit.Calculates = now => now < end;
        var call = revit.Start(BridgeToolNames.ModelQueryElements, _ => revit.Calculates(revit.Now) ? throw new NotQuietException() : new WireObject { { "flow", 5 } });
        Assert.Equal("""{"flow":5,"waited":"waited 12 s for Revit's network calculation"}""", await revit.Finish(call));
        Assert.Equal([true, true], revit.MayWait); // the whole query is not repeated for each question
        Assert.InRange(revit.Asked, 29, 32);
    }

    [Fact]
    public async Task ARead_DoesWithoutTheValue_WhenTheCalculationDoesNotEnd()
    {
        var revit = new FakeRevit { Calculates = _ => true };
        var call = revit.Start(BridgeToolNames.ModelQueryElements, mayWait => mayWait ? throw new NotQuietException() : new WireObject { { "flow", null } });
        Assert.Equal("""{"flow":null,"waited":"waited 90 s for Revit's network calculation"}""", await revit.Finish(call));
        Assert.Equal([true, false], revit.MayWait);
    }

    [Fact]
    public async Task AReadThatIsWorthNothingWithoutTheValue_TellsHowLongItWaited()
    {
        var revit = new FakeRevit { Calculates = _ => true };
        var call = revit.Start(BridgeToolNames.ScheduleRead, mayWait => throw (mayWait ? new NotQuietException() : (Exception)new BridgeToolException(GatewayErrorCodes.Busy, "No table.")));
        var error = await Assert.ThrowsAsync<BridgeToolException>(() => revit.Finish(call));
        Assert.Equal((GatewayErrorCodes.Busy, "No table. (waited 90 s for Revit's network calculation)"), (error.Code, error.Message));
    }

    [Fact]
    public async Task ARead_EndsInTime_WhenTheCalculationStartsAgainAndAgain()
    {
        // Each time it is over when the call asks, and there again when it comes to the value.
        var revit = new FakeRevit();
        var call = revit.Start(BridgeToolNames.ModelQueryElements, mayWait => mayWait ? throw new NotQuietException() : Fine(), most: 10);
        Assert.Contains("waited 10 s", await revit.Finish(call));
        Assert.False(revit.MayWait[^1]);
        Assert.InRange(revit.Now, 1009.9, 1010.5);
    }

    // ---- the document ----

    private sealed class Doc(string name)
    {
        public string Name => name;

        public bool IsOpen { get; set; } = true;
    }

    private static CallTarget<Doc> Target(string tool) => new(tool, (first, now) => first.IsOpen && ReferenceEquals(first, now), d => d.Name);

    [Theory]
    [InlineData(BridgeToolNames.ModelSetValues)]
    [InlineData(BridgeToolNames.DocSave)]
    [InlineData(BridgeToolNames.ModelQueryElements)]
    public async Task ACall_DoesNotMoveToTheDocumentThatIsActivatedWhileItWaits(string tool)
    {
        var (revit, target) = (new FakeRevit(), Target(tool));
        var active = new Doc("Copy");
        var end = revit.Now + 5;
        revit.Calculates = now =>
        {
            target.Look(active);
            return now < end;
        };
        var call = revit.Start(tool, _ =>
        {
            target.Look(active);
            return revit.Now < end ? throw new NotQuietException() : Fine(); // only a read gets here while Revit calculates
        });
        revit.Turn();
        revit.Turn();
        var before = revit.MayWait.Count;
        active = new Doc("Original");
        var error = await Assert.ThrowsAsync<BridgeToolException>(() => revit.Finish(call));
        Assert.Equal(GatewayErrorCodes.Conflict, error.Code);
        Assert.StartsWith("'" + tool + "' did NOT run: it was asked for 'Copy'", error.Message);
        Assert.Contains("'Original' became the active document", error.Message);
        Assert.Equal(before, revit.MayWait.Count);
        Assert.True(revit.IsEmpty);
        Assert.False(call.TryCancelIfNotStarted());
    }

    [Fact]
    public void TheDocumentOfACall_MustStayOpen()
    {
        var doc = new Doc("House");
        var target = Target(BridgeToolNames.ModelSetValues);
        target.Look(doc);
        target.Look(doc);
        doc.IsOpen = false;
        Assert.Contains("was closed, or", Assert.Throws<BridgeToolException>(() => target.Look(null)).Message);
        Assert.Contains("another one with its name is in its place", Assert.Throws<BridgeToolException>(() => target.Look(new Doc("House"))).Message);
        Assert.Contains("did NOT run", Assert.Throws<BridgeToolException>(() => target.Look(doc)).Message);
    }

    [Fact]
    public void ACallThatFindsNoDocument_GetsTheErrorOfItsTool()
    {
        var target = Target(BridgeToolNames.ModelSetValues);
        target.Look(null);
        target.Look(null);
    }

    // ---- cancelled ----

    [Theory]
    [InlineData(BridgeToolNames.ModelCreateElements)]
    [InlineData(BridgeToolNames.ModelQueryElements)]
    public async Task ACallThatIsCancelledWhileItWaits_NeverRuns(string tool)
    {
        var revit = new FakeRevit { Calculates = _ => true, Holds = true };
        var call = revit.Start(tool, _ => throw new NotQuietException());
        revit.Turn();
        Assert.True(SpinWait.SpinUntil(() => revit.Token.CanBeCanceled, TimeSpan.FromSeconds(10)));
        var runs = revit.MayWait.Count;
        Assert.True(call.TryCancelIfNotStarted());
        Assert.True(revit.Token.IsCancellationRequested);
        await Assert.ThrowsAsync<TaskCanceledException>(() => call.Completion);
        await Task.Delay(50);
        Assert.True(revit.IsEmpty);
        Assert.Equal(runs, revit.MayWait.Count);
    }

    [Fact]
    public async Task ACallThatIsCancelledInTheQueue_IsNotEvenAsked()
    {
        var revit = new FakeRevit();
        var call = revit.Start(BridgeToolNames.ModelCreateElements, _ => Fine());
        Assert.True(call.TryCancelIfNotStarted());
        revit.Turn();
        Assert.Equal(0, revit.Asked);
        await Assert.ThrowsAsync<TaskCanceledException>(() => call.Completion);
    }

    [Fact]
    public async Task AReadThatIsGivenUpWhileItRuns_DoesNotComeBack()
    {
        var revit = new FakeRevit { Calculates = _ => true };
        QuietWork<FakeRevit>? call = null;
        call = revit.Start(BridgeToolNames.ModelQueryElements, _ =>
        {
            Assert.False(call!.TryCancelIfNotStarted()); // the caller is told that it may still be running
            throw new NotQuietException();
        });
        revit.Turn();
        await Assert.ThrowsAsync<TaskCanceledException>(() => call.Completion);
        await Task.Delay(50);
        Assert.True(revit.IsEmpty);
    }

    [Fact]
    public async Task AnErrorOfTheTool_IsItsAnswer()
    {
        var revit = new FakeRevit();
        var call = revit.Start(BridgeToolNames.ModelSetValues, _ => throw new InvalidOperationException("no"));
        revit.Turn();
        Assert.Equal("no", (await Assert.ThrowsAsync<InvalidOperationException>(() => call.Completion)).Message);
        Assert.True(call.Started);
    }

    // ---- which tools, and their time ----

    [Fact]
    public void EveryToolHasARule()
    {
        // These neither change the model nor show, write or read calculated values. command_post hands over to Revit, which runs the command later.
        string[] none =
        [
            BridgeToolNames.DocInfo, BridgeToolNames.DocListOpen, BridgeToolNames.DocNew, BridgeToolNames.DocOpen, BridgeToolNames.ModelListCategories, BridgeToolNames.ModelListViews, BridgeToolNames.ModelGetWarnings,
            BridgeToolNames.ScheduleListSchedulableCategories, BridgeToolNames.RibbonListItems, BridgeToolNames.CommandListPostable, BridgeToolNames.CommandPost,
            BridgeToolNames.SelectionGet, BridgeToolNames.DialogListEvents,
        ];
        Assert.Equal(none.Order(), BridgeToolNames.Forwarded.Append(BridgeToolNames.FamilyRead).Append(BridgeToolNames.DocNew).Where(t => QuietRules.Of(t) == QuietNeed.None).Order());
        Assert.Equal(["model_create_elements", "model_set_values", "model_transform_elements", "project_set_position", "schedule_create", "view_change"], BridgeToolNames.Forwarded.Where(t => QuietRules.Of(t) == QuietNeed.Must).Order());
    }

    [Fact]
    public void TheWait_TakesNothingFromTheTimeOfATool()
    {
        foreach (var tool in BridgeToolCatalog.All)
        {
            var (own, asked) = (tool.TimeoutSeconds, TimeSpan.FromSeconds(tool.TimeoutSeconds + QuietRules.ExtraSeconds(tool.Name)));
            var bridge = asked - new BridgeClientOptions().BridgeTimeoutMargin;
            var left = bridge.TotalSeconds - (QuietRules.Of(tool.Name) == QuietNeed.None ? 0 : QuietRules.Most(bridge));
            Assert.True(left >= own - 4, $"{tool.Name}: {left} s of {own} s are left");
        }

        Assert.Equal(90, QuietRules.Most(TimeSpan.FromSeconds(600)));
        Assert.Equal(20, QuietRules.Most(TimeSpan.FromSeconds(30))); // an older gateway: answered in time all the same
    }

    // ---- in the server ----

    /// <summary>The real server and the real call, in a Revit that never stops calculating.</summary>
    private sealed class CalculatingExecutor(FakeRevitThread ui, IBridgeLog log) : IBridgeExecutor
    {
        private int _asked;

        public int Runs { get; private set; }

        public TimeSpan Timeout { get; private set; }

        public bool Waits => Volatile.Read(ref _asked) > 1;

        public IReadOnlyCollection<string> ToolNames => [BridgeToolNames.ModelSetValues];

        public BridgeToolKind GetKind(string tool) => BridgeToolKind.Revit;

        public object? RunImmediate(string tool, WireObject args, BridgeServerCore server) => null;

        public IBridgeWork Schedule(string tool, WireObject args, TimeSpan timeout)
        {
            Timeout = timeout;
            var item = new QuietWork<int>(tool, 90, (_, _) => Runs++, _ => Interlocked.Increment(ref _asked) > 0, again => ui.Post(() => again.Run(0)), log);
            ui.Post(() => item.Run(0));
            return item;
        }

        public BridgeToolException MapException(string tool, Exception exception) => new(GatewayErrorCodes.Internal, exception.Message);
    }

    private const string Request = """{"id":"1","tool":"model_set_values","timeout_sec":300}""";

    [Fact]
    public async Task WhenTheCallerLeaves_TheWaitEnds_AndTheBridgeIsFree()
    {
        using var ui = new FakeRevitThread();
        var log = new NullBridgeLog();
        var executor = new CalculatingExecutor(ui, log);
        using var server = new BridgeServerCore("unused", () => throw new NotSupportedException(), executor, log);
        var left = false;
        var answer = server.HandleRequestAsync(Request, () => Volatile.Read(ref left));
        Assert.True(SpinWait.SpinUntil(() => executor.Waits, TimeSpan.FromSeconds(10)));
        Assert.Equal(BridgeToolNames.ModelSetValues, server.BusyTool);
        Assert.Null(server.RunningTool);
        Assert.Equal(300, executor.Timeout.TotalSeconds);

        Volatile.Write(ref left, true);
        Assert.Contains("did NOT run", await answer.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(server.BusyTool);
        await Task.Delay(600);
        Assert.Equal(0, executor.Runs);
    }

    [Fact]
    public async Task ADialogThatOpensWhileItWaits_GivesTheCallBack()
    {
        using var ui = new FakeRevitThread();
        var log = new NullBridgeLog();
        var executor = new CalculatingExecutor(ui, log);
        using var server = new BridgeServerCore("unused", () => throw new NotSupportedException(), executor, log) { ModalGrace = TimeSpan.FromMilliseconds(300) };
        server.ModalDialog = () => executor.Waits ? (7, "Export") : null;
        var answer = await server.HandleRequestAsync(Request).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(GatewayErrorCodes.ModalBlocked, answer);
        Assert.Contains("Export", answer);
        Assert.Null(server.BusyTool);
    }

    [Fact]
    public async Task ACallThatRevitHasNotStarted_IsCancelled_WhenItsPipeIsClosed()
    {
        using var h = new BridgeHarness();
        using var client = new CancellationTokenSource();
        h.Ui.Pause();
        var call = h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(300), client.Token);
        Assert.True(SpinWait.SpinUntil(() => h.Server.BusyTool == "echo", TimeSpan.FromSeconds(10)));
        await Task.Delay(1200); // the caller is there: it goes on waiting
        Assert.Equal("echo", h.Server.BusyTool);

        client.Cancel();
        await Assert.ThrowsAsync<GatewayException>(() => call);
        Assert.True(SpinWait.SpinUntil(() => h.Server.BusyTool is null, TimeSpan.FromSeconds(10)));
        h.Ui.Resume();
        Assert.True(h.Executor.Scheduled.Single().Completion.IsCanceled);
    }
}
