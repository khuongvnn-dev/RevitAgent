using RevitAgent.Core.Ui;
using Xunit;

namespace RevitAgent.Tests.Ui;

/// <summary>ui_snapshot of a window that hands out nothing of what is in it (a busy Revit, live 2026-12-27).</summary>
public class EmptyWindowTests
{
    private static List<string> Ask(Queue<(List<string>, bool)> answers, bool mustHaveSome, out bool answered, out int asked, int waits = int.MaxValue)
    {
        var count = 0;
        var result = TreeSnapshot.UntilAnswered(
            () =>
            {
                count++;
                return answers.Count > 1 ? answers.Dequeue() : answers.Peek();
            },
            mustHaveSome,
            () => waits-- > 0,
            out answered);
        asked = count;
        return result;
    }

    private static Queue<(List<string>, bool)> Answers(params (string[] Children, bool Complete)[] answers) =>
        new(answers.Select(a => (a.Children.ToList(), a.Complete)));

    [Fact]
    public void AnEmptyWindow_IsAskedAgain_UntilItGivesItsContent()
    {
        var kids = Ask(Answers(([], true), ([], false), (["ribbon", "canvas"], true)), true, out var answered, out var asked);
        Assert.Equal(["ribbon", "canvas"], kids);
        Assert.True(answered);
        Assert.Equal(3, asked);
    }

    [Fact]
    public void AWindowThatStaysEmpty_IsNotCalledComplete_AndDoesNotHoldTheCall()
    {
        var kids = Ask(Answers(([], true)), true, out var answered, out var asked);
        Assert.Empty(kids);
        Assert.False(answered);
        Assert.Equal(4, asked);
    }

    [Fact]
    public void WhenTheTimeIsUp_ItStopsAsking()
    {
        Ask(Answers(([], true)), true, out var answered, out var asked, waits: 1);
        Assert.False(answered);
        Assert.Equal(2, asked);
    }

    [Fact]
    public void AnElementWithoutChildren_IsAskedOnce()
    {
        var kids = Ask(Answers(([], true)), false, out var answered, out var asked);
        Assert.Empty(kids);
        Assert.True(answered);
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChildrenOfAnApplicationThatStoppedAnswering_AreKept_AndToldAsIncomplete(bool window)
    {
        var kids = Ask(Answers((["first"], false)), window, out var answered, out var asked);
        Assert.Equal(["first"], kids);
        Assert.False(answered);
        Assert.Equal(1, asked);
    }
}
