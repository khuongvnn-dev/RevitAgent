using RevitAgent.Core.Revit;

namespace RevitAgent.Tests.Revit;

/// <summary>One question to the owner per dialog window at a time, whoever asks.</summary>
public class OwnerQuestionsTests
{
    private static readonly IntPtr Box = new(0x10);
    private readonly OwnerQuestions<string> _questions = new();
    private int _asked;

    private Task<string> Ask(Task<string> answer, bool onlyOnce = false, IntPtr? hwnd = null) => _questions.Ask(hwnd ?? Box, () =>
    {
        Interlocked.Increment(ref _asked);
        return answer;
    }, onlyOnce);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhileAQuestionIsOpen_EverybodyGetsItsAnswer_AndTheOwnerIsAskedOnce(bool onlyOnce)
    {
        var owner = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Ask(owner.Task, onlyOnce: true);

        Assert.Same(first, _questions.Open(Box));
        var others = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => new[] { Ask(Task.FromResult("other"), onlyOnce) })));
        owner.SetResult("OK");

        Assert.Equal("OK", await first);
        Assert.All(others, o => Assert.Same(first, o[0]));
        Assert.Equal(1, _asked);
        Assert.Null(_questions.Open(Box));
    }

    [Fact]
    public async Task AfterTheAnswer_AWaitThatMayAsk_AsksAgain_TheWatchdogDoesNot()
    {
        Assert.Equal("Cancel", await Ask(Task.FromResult("Cancel")));

        Assert.Equal("Cancel", await Ask(Task.FromResult("watchdog"), onlyOnce: true));
        Assert.Equal(1, _asked);

        Assert.Equal("again", await Ask(Task.FromResult("again")));
        Assert.Equal(2, _asked);
    }

    [Fact]
    public async Task AFailedOrWithdrawnQuestion_IsOver()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(Task.FromException<string>(new InvalidOperationException())));
        Assert.Null(_questions.Open(Box));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(Task.FromCanceled<string>(new CancellationToken(true))));
        Assert.Null(_questions.Open(Box));
        Assert.Equal("OK", await Ask(Task.FromResult("OK")));
    }

    [Theory]
    [InlineData("OK", "OK", 1)]
    [InlineData("", "own", 2)] // nobody answered the watchdog's question, and its timeout presses nothing
    [InlineData(null, "own", 2)] // withdrawn
    public async Task AWaitThatJoins_AsksItself_WhenTheOpenQuestionEndsWithoutAnAnswer(string? answer, string expected, int asked)
    {
        var owner = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Ask(owner.Task, onlyOnce: true);
        var wait = _questions.AskOrJoinAsync(Box, () =>
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult("own");
        }, a => a.Length > 0, CancellationToken.None);
        Assert.False(wait.IsCompleted);

        if (answer is null)
        {
            owner.SetCanceled();
        }
        else
        {
            owner.SetResult(answer);
        }

        Assert.Equal(expected, await wait);
        Assert.Equal(asked, _asked);
    }

    [Fact]
    public async Task AWaitThatIsCancelled_DoesNotAskItself()
    {
        _ = Ask(new TaskCompletionSource<string>().Task, onlyOnce: true);
        using var cts = new CancellationTokenSource();
        var wait = _questions.AskOrJoinAsync(Box, () => throw new InvalidOperationException("asked"), a => a.Length > 0, cts.Token);

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public async Task AnotherWindow_HasItsOwnQuestion()
    {
        var owner = new TaskCompletionSource<string>();
        var first = Ask(owner.Task);
        Assert.Null(_questions.Open(new IntPtr(0x20)));

        Assert.Equal("No", await Ask(Task.FromResult("No"), onlyOnce: true, hwnd: new IntPtr(0x20)));

        Assert.False(first.IsCompleted);
        owner.SetResult("Yes");
        Assert.Equal("Yes", await first);
        Assert.Equal(2, _asked);
    }
}
