using System.IO;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;

namespace RevitAgent.Tests.Bridge;

/// <summary>After the commit an error would say that nothing was changed, and the caller would send the call again and get everything twice.</summary>
public class AfterCommitTests
{
    [Fact]
    public void Read_WhenNothingFails_GivesTheAnswerAsItIs()
    {
        var answer = new WireObject { { "created", 2 } };
        Assert.Same(answer, AfterCommit.Read(() => answer));
        Assert.Equal(["created"], answer.Keys);
    }

    [Fact]
    public void Read_WhenItFails_SaysThatTheChangeIsMade_WithTheReasonAndWhatIsKnown()
    {
        Exception? logged = null;
        foreach (var failure in new Exception[] { new InvalidOperationException("The element\r\nis gone."), new BridgeToolException(GatewayErrorCodes.NotFound, "The element is gone.") })
        {
            var answer = AfterCommit.Read(() => throw failure, () => new WireObject { { "elements", new List<object?> { 7L } }, { "notes", new List<string> { "first" } } }, ex => logged = ex);
            Assert.Equal(true, answer["changed"]);
            Assert.Equal(new List<object?> { 7L }, answer["elements"]);
            var notes = Assert.IsType<List<object?>>(answer["notes"]);
            Assert.Equal("first", notes[0]);
            var note = Assert.IsType<string>(notes[1]);
            Assert.StartsWith("The change is made, but it could not be read back: The element is gone. Do not send the call again", note, StringComparison.Ordinal);
            Assert.Same(failure, logged);
        }

        Assert.Equal(["changed", "notes"], AfterCommit.Read(() => throw new InvalidOperationException("gone")).Keys);
    }

    [Fact]
    public void Read_WhenNothingIsLeftOfTheChange_StaysAnError()
    {
        var failure = new NothingDoneException(GatewayErrorCodes.Conflict, "Nothing was copied.");
        Assert.Same(failure, Assert.Throws<NothingDoneException>(() => AfterCommit.Read(() => throw failure)));
        Assert.Equal(GatewayErrorCodes.Conflict, Assert.IsAssignableFrom<BridgeToolException>(failure).Code);
    }

    /// <summary>The two ways of a changing tool through its transaction both read back like this.</summary>
    [Fact]
    public void EveryChangingTool_ReadsBackLikeThis()
    {
        var tools = Path.Combine(CoreHintTests.FindRepoRoot(), "src", "RevitAgent.Bridge", "Tools");
        var edit = File.ReadAllText(Path.Combine(tools, "ModelEdit.cs"));
        Assert.Equal(2, edit.Split("WithWarnings(AfterCommit.Read(readBack), failures)").Length - 1);
        Assert.DoesNotContain("readBack()", edit, StringComparison.Ordinal);
        Assert.Contains("new NothingDoneException(GatewayErrorCodes.Conflict, \"Nothing was copied", File.ReadAllText(Path.Combine(tools, "TransformTools.cs")), StringComparison.Ordinal);
    }
}
