using System.Text.Json;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui.Tools;

namespace RevitAgent.Tests.Ui;

/// <summary>ui_run_script without a UI: how it reads its variables and where it writes.</summary>
public class UiRunScriptToolTests
{
    private static ToolCall Call(string json) => new("ui_run_script", JsonDocument.Parse(json).RootElement);

    [Theory]
    [InlineData("""{"vars":{"name":"A","count":2}}""")]
    [InlineData("""{"vars":"{\"name\":\"A\",\"count\":2}"}""")] // JSON text used to be dropped: the script ran with its own values
    public void Vars_AreReadAsAnObjectOrAsJsonText(string args)
    {
        var vars = UiRunScriptTool.ReadVars(Call(args));

        Assert.Equal("A", vars!["name"]);
        Assert.Equal("2", vars["COUNT"]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"vars":null}""")]
    [InlineData("""{"vars":" "}""")]
    public void Vars_NotGiven_LeaveTheScriptsOwn(string args) => Assert.Null(UiRunScriptTool.ReadVars(Call(args)));

    [Fact]
    public void Vars_BrokenJsonText_IsRefused()
    {
        var ex = Assert.Throws<GatewayException>(() => UiRunScriptTool.ReadVars(Call("""{"vars":"{name:"}""")));
        Assert.Equal(GatewayErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains("'vars'", ex.Message);
    }
}
