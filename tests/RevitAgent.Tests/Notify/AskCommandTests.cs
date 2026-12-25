using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Composition;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Notify;
using Xunit;

namespace RevitAgent.Tests.Notify;

/// <summary><c>RevitAgent.Shim.exe ask</c>: its command line, and the call through a real gateway pipe with a fake owner.</summary>
public class AskCommandTests
{
    private static readonly string[] Minimal = ["--from", "Tower", "--title", "Missing template", "--text", "Go on?", "--options", "Yes | No", "--safe", "No"];

    private sealed class FakeOwner : IHumanEscalation
    {
        public Func<HumanQuestion, HumanAnswer> Answer { get; init; } = _ => throw new InvalidOperationException("not expected");

        public HumanQuestion? Asked { get; private set; }

        public Task<HumanAnswer> AskAsync(HumanQuestion q, CancellationToken ct = default)
        {
            Asked = q;
            return Task.FromResult(Answer(q));
        }
    }

    private static HumanAnswer Answered(string choice, string? timedOutBecause = null) =>
        new(choice, timedOutBecause is null ? "owner" : "system", timedOutBecause is not null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, timedOutBecause);

    private static async Task<(int Exit, JsonElement Json)> RunAsync(FakeOwner owner, params string[] args)
    {
        var parsed = AskCommand.Parse(args, out var error);
        Assert.True(parsed is not null, error);

        var services = new ServiceCollection().AddTestGateway(new AgentPaths(TestGateway.NewTempDir("revitagent_ask_")));
        services.AddSingleton<IHumanEscalation>(owner);
        await using var sp = services.BuildServiceProvider();
        await using var listener = sp.GetRequiredService<GatewayPipeListener>();
        var name = "revitagent-test-" + Guid.NewGuid().ToString("N")[..8];
        listener.Start(name);
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);

        var outcome = await AskCommand.RunAsync(pipe, parsed).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.All(outcome.Json, c => Assert.InRange(c, ' ', '~')); // one line, and the same in every console code page
        return (outcome.ExitCode, JsonDocument.Parse(outcome.Json).RootElement.Clone());
    }

    [Fact]
    public void Parse_ReadsEveryArgument()
    {
        var a = AskCommand.Parse(
            [.. Minimal, "--timeout", "15", "--image", "shot.png", "--columns", "2", "--confirm", "--pipe", "p", "--no-autostart", "--host-exe", "h.exe"], out var error)!;

        Assert.Null(error);
        Assert.Equal(("Tower", "Missing template", "Go on?", "No"), (a.From, a.Title, a.Text, a.Safe));
        Assert.Equal(new[] { "Yes", "No" }, a.Options);
        Assert.Equal((15, 2, true, false), (a.TimeoutMinutes, a.Columns, a.Confirm, a.Autostart));
        Assert.Equal(("p", "h.exe"), (a.PipeName, a.HostExe));
        Assert.Equal(System.IO.Path.GetFullPath("shot.png"), a.ImagePath); // RevitAgent has another working folder

        var minimal = AskCommand.Parse(Minimal, out _)!;
        Assert.Equal((null, null, null, null, true), (minimal.TimeoutMinutes, minimal.ImagePath, minimal.Columns, minimal.Confirm, minimal.Autostart));
        Assert.False(AskCommand.Parse([.. Minimal, "--no-confirm"], out _)!.Confirm);
    }

    [Theory]
    [InlineData("Missing: --from, --title, --text, --options, --safe")]
    [InlineData("Unknown argument '--tilte'", "--tilte", "x")]
    [InlineData("'--title' needs a value", "--title", "--text", "x")]
    [InlineData("'--safe' needs a value", "--safe")]
    [InlineData("'--from' is given twice", "--from", "a", "--from", "b")]
    public void Parse_SaysWhatIsWrong(string expected, params string[] args)
    {
        Assert.Null(AskCommand.Parse(args, out var error));
        Assert.Contains(expected, error);
    }

    [Theory]
    [InlineData("whole number", "--timeout", "soon")]
    [InlineData("whole number", "--columns", "2.5")]
    [InlineData("either", "--confirm", "--no-confirm")]
    public void Parse_RefusesWrongOptionalValues(string expected, params string[] extra)
    {
        Assert.Null(AskCommand.Parse([.. Minimal, .. extra], out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public async Task Answered_PrintsTheAnswer_AndTheOwnerGetsTheWholeForm()
    {
        var owner = new FakeOwner { Answer = _ => Answered("Yes") };

        var (exit, json) = await RunAsync(owner, [.. Minimal, "--timeout", "15", "--columns", "2", "--confirm"]);

        Assert.Equal(AskCommand.ExitAnswered, exit);
        Assert.Equal("Yes", json.GetProperty("choice").GetString());
        Assert.Equal("owner", json.GetProperty("answered_by").GetString());
        Assert.False(json.GetProperty("timed_out").GetBoolean());
        var q = owner.Asked!;
        Assert.Equal(("Missing template", "Tower", "Go on?", "No"), (q.Title, q.From, q.Text, q.SafeOption));
        Assert.Equal((2, true, TimeSpan.FromMinutes(15)), (q.Columns, q.Confirm, q.Timeout));
    }

    [Fact]
    public async Task VietnameseChoice_SurvivesTheOutput()
    {
        var (_, json) = await RunAsync(new FakeOwner { Answer = _ => Answered("Đồng ý 👍") },
            "--from", "Tòa A", "--title", "Hỏi", "--text", "Chạy tiếp?", "--options", "Đồng ý 👍|Hủy", "--safe", "Hủy");

        Assert.Equal("Đồng ý 👍", json.GetProperty("choice").GetString());
    }

    [Theory]
    [InlineData(HumanAnswerReasons.Timeout, AskCommand.ExitTimedOut)]
    [InlineData("Telegram channel is disabled or unconfigured", AskCommand.ExitUnavailable)]
    public async Task NoAnswer_TellsASilentOwnerFromAQuestionThatNeverArrived(string reason, int expected)
    {
        var (exit, json) = await RunAsync(new FakeOwner { Answer = q => Answered(q.SafeOption, reason) }, Minimal);

        Assert.Equal(expected, exit);
        Assert.Equal("No", json.GetProperty("choice").GetString());
        Assert.True(json.GetProperty("timed_out").GetBoolean());
        Assert.Equal(reason, json.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("--options", "Only one", "Only one")]
    [InlineData("--safe", "Maybe", null)]
    [InlineData("--timeout", "241", null)]
    [InlineData("--image", "no-such-file.png", null)]
    public async Task ValuesTheServerRefuses_AreWrongArguments_AndNothingIsAsked(string flag, string value, string? safe)
    {
        var values = new Dictionary<string, string>();
        for (var i = 0; i < Minimal.Length; i += 2)
        {
            values[Minimal[i]] = Minimal[i + 1];
        }

        values[flag] = value;
        values["--safe"] = safe ?? values["--safe"];
        var owner = new FakeOwner();

        var (exit, json) = await RunAsync(owner, values.SelectMany(v => new[] { v.Key, v.Value }).ToArray());

        Assert.Equal(AskCommand.ExitInvalid, exit);
        Assert.Equal("VALIDATION_FAILED", json.GetProperty("code").GetString());
        Assert.Null(owner.Asked);
    }

    /// <summary>An owner who never answers; records when the question is withdrawn.</summary>
    private sealed class SilentOwner : IHumanEscalation
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Withdrawn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HumanAnswer> AskAsync(HumanQuestion q, CancellationToken ct = default)
        {
            Asked.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                Withdrawn.TrySetResult();
            }

            throw new InvalidOperationException("unreachable");
        }
    }

    [Theory]
    [InlineData(false)] // Ctrl+C
    [InlineData(true)]  // the process is killed: its end of the pipe just closes
    public async Task StoppedWhileWaiting_WithdrawsTheQuestion(bool killed)
    {
        var owner = new SilentOwner();
        var services = new ServiceCollection().AddTestGateway(new AgentPaths(TestGateway.NewTempDir("revitagent_ask_")));
        services.AddSingleton<IHumanEscalation>(owner);
        await using var sp = services.BuildServiceProvider();
        await using var listener = sp.GetRequiredService<GatewayPipeListener>();
        var name = "revitagent-test-" + Guid.NewGuid().ToString("N")[..8];
        listener.Start(name);
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        using var cts = new CancellationTokenSource();

        var run = AskCommand.RunAsync(pipe, AskCommand.Parse(Minimal, out _)!, cts.Token);
        await owner.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (killed)
        {
            await pipe.DisposeAsync();
        }
        else
        {
            cts.Cancel();
            _ = run.ContinueWith(_ => pipe.Dispose(), TaskScheduler.Default); // as the Shim does right after
        }

        await owner.Withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(AskCommand.ExitUnavailable, (await run.WaitAsync(TimeSpan.FromSeconds(15))).ExitCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2025-06-18")]
    public async Task HumanAsk_CancelledByAClientThatStaysConnected_WithdrawsTheQuestion(string? protocol)
    {
        var owner = new SilentOwner();
        var services = new ServiceCollection().AddTestGateway(new AgentPaths(TestGateway.NewTempDir("revitagent_ask_")));
        services.AddSingleton<IHumanEscalation>(owner);
        await using var sp = services.BuildServiceProvider();
        await using var listener = sp.GetRequiredService<GatewayPipeListener>();
        var name = "revitagent-test-" + Guid.NewGuid().ToString("N")[..8];
        listener.Start(name);
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        await using var client = await McpClient.CreateAsync(new StreamClientTransport(pipe, pipe), new McpClientOptions { ProtocolVersion = protocol });
        using var cts = new CancellationTokenSource();

        var call = client.CallToolAsync("human_ask", new Dictionary<string, object?> { ["question"] = "Go on?", ["options"] = new[] { "Yes", "No" }, ["safe_option"] = "No" }, cancellationToken: cts.Token).AsTask();
        await owner.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await owner.Withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.NotEmpty(await client.ListToolsAsync()); // the session goes on
    }

    [Fact]
    public async Task ConnectionLost_IsUnavailable_NotAnAnswer()
    {
        var name = "revitagent-test-" + Guid.NewGuid().ToString("N")[..8];
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        await server.DisposeAsync();

        var outcome = await AskCommand.RunAsync(client, AskCommand.Parse(Minimal, out _)!).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(AskCommand.ExitUnavailable, outcome.ExitCode);
        Assert.Contains("DEPENDENCY_FAILED", outcome.Json);
    }
}
