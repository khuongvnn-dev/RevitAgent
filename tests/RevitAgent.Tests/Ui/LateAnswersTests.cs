using System.Runtime.InteropServices;
using RevitAgent.Core.Ui;

namespace RevitAgent.Tests.Ui;

/// <summary>An answer that comes after the time limit is given to the next question (Revit's main window, live 2026-12-28).</summary>
public sealed class LateAnswersTests
{
    private static readonly int[] Select = [7, 1, 10];
    private static readonly int[] Build = [7, 1, 11];

    private readonly List<TimeSpan> _waits = [];
    private readonly LateAnswers _late;
    private TimeSpan _now;

    public LateAnswersTests() => _late = new LateAnswers(
        t =>
        {
            _waits.Add(t);
            _now += t;
        },
        () => _now);

    private int[] Ask(int[] asked, params int[][] answers)
    {
        var left = new Queue<int[]>(answers);
        return _late.Ask(() => left.Dequeue(), () => asked, a => a);
    }

    private void RunIntoTheTimeLimit() =>
        Assert.Throws<COMException>(() => _late.Ask<int[]>(() => throw new COMException("time limit", UiaCore.UiaTimeout), () => Select, a => a));

    [Fact]
    public void AfterATimeLimit_NothingIsAskedForAWhile()
    {
        RunIntoTheTimeLimit();
        Assert.Equal([TimeSpan.FromSeconds(3)], _waits);
        Assert.Equal(Build, Ask(Build, Build));
        Assert.Single(_waits);
    }

    [Fact]
    public void TheAnswerOfAnotherElement_IsAskedAgain_AfterAPause()
    {
        RunIntoTheTimeLimit();
        Assert.Equal(Build, Ask(Build, Select, Build));
        Assert.Equal(2, _waits.Count);
    }

    [Fact]
    public void AnAnswerThatStaysWrong_IsNone()
    {
        RunIntoTheTimeLimit();
        var ex = Assert.Throws<COMException>(() => Ask(Build, Select, Select));
        Assert.Equal(UiaCore.UiaElementNotAvailable, ex.HResult);
    }

    [Fact]
    public void WithoutATimeLimit_OrLongAfterIt_NobodyWaits()
    {
        Assert.Equal(Select, Ask(Build, Select)); // an application may give an element another id each time
        RunIntoTheTimeLimit();
        _now += TimeSpan.FromSeconds(31);
        Assert.Equal(Select, Ask(Build, Select));
        Assert.Single(_waits);
    }

    [Fact]
    public void AnotherError_IsNotWaitedFor()
    {
        Assert.Throws<COMException>(() => _late.Ask<int[]>(() => throw new COMException("gone", UiaCore.UiaElementNotAvailable), () => Select, a => a));
        Assert.Empty(_waits);
    }
}
