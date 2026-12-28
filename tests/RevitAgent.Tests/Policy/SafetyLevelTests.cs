using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Tests.Bridge;

namespace RevitAgent.Tests.Policy;

/// <summary>The two levels (ADR-007): Safe refuses the script tools of Revit and edits copies only, Auto allows scripts until its time is over.</summary>
public sealed class SafetyLevelTests
{
    private const int Revit = 100;

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ---------------------------------------------------------------- the level

    [Fact]
    public void Level_IsSafe_UntilTheOwnerSwitchesAutoOn_AndAgainWhenItsTimeIsOver()
    {
        var time = new FakeTime();
        var policy = new GatewayPolicy(time);
        Assert.Equal(SafetyLevel.Safe, policy.Level);
        Assert.Null(policy.AutoUntil);

        policy.AllowAuto(TimeSpan.FromHours(1));
        time.Now += TimeSpan.FromMinutes(59);
        Assert.Equal(SafetyLevel.Auto, policy.Level);
        Assert.Equal(time.Now + TimeSpan.FromMinutes(1), policy.AutoUntil);

        time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(SafetyLevel.Safe, policy.Level);
        Assert.Null(policy.AutoUntil);

        policy.AllowAuto(TimeSpan.FromHours(1));
        policy.BackToSafe();
        Assert.Equal(SafetyLevel.Safe, policy.Level);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(13)]
    public void Auto_NeedsAnEnd_WithinTwelveHours(int hours)
    {
        var policy = new GatewayPolicy();
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.AllowAuto(TimeSpan.FromHours(hours)));
        Assert.Equal(SafetyLevel.Safe, policy.Level);
    }

    [Fact]
    public void Safe_EditsCopiesOnly_WhateverTheOwnersSwitchSays()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_home_"));
        var policy = new GatewayPolicy { EnforceSandbox = false };
        Assert.True(policy.CopiesOnly);
        var refused = Assert.Throws<GatewayException>(() => policy.EnsureInSandbox(@"D:\Projects\original.rvt", paths, "Model"));
        Assert.Equal(GatewayErrorCodes.SandboxViolation, refused.Code);

        policy.AllowAuto(TimeSpan.FromHours(1));
        Assert.False(policy.CopiesOnly);
        policy.EnsureInSandbox(@"D:\Projects\original.rvt", paths, "Model");

        policy.EnforceSandbox = true; // Auto is about scripts; the switch still holds
        Assert.True(policy.CopiesOnly);
    }

    // ---------------------------------------------------------------- what is a script tool

    [Theory]
    [InlineData("ID_VISUAL_PROGRAMMING_DYNAMO", true)] // seen live in Revit 2024 on 2026-12-26
    [InlineData("ID_VISUAL_PROGRAMMING_DYNAMO_PLAYER", true)]
    [InlineData("MacroManager", true)]
    [InlineData("ID_MACRO_MANAGER", true)]
    [InlineData("CustomCtrl_%CustomCtrl_%Add-Ins%RevitPythonShell%Run", true)]
    [InlineData("CustomCtrl_%pyRevit%Tools%Reload", true)]
    [InlineData("CustomCtrl_%CustomCtrl_%Add-Ins%Add-In Manager%Manual", true)]
    [InlineData("Dynamo Player", true)]
    [InlineData("AnalyticalAutomation", true)] // = ID_ANALYTICAL_AUTOMATION_PLAYLIST_DYNAMO, was posted live on 2026-12-26
    [InlineData("ID_GENERATIVE_DESIGN_CREATE_STUDY", true)] // runs Dynamo graphs
    [InlineData("Generative Design", true)]
    [InlineData("AnalyticalModel", false)]
    [InlineData("ID_OBJECTS_WALL", false)]
    [InlineData("ThinLines", false)]
    [InlineData("CustomCtrl_%CustomCtrl_%SampleAddin%Drawings%Sheet", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Commands_ThatLeadToAScriptTool(string? command, bool script) => Assert.Equal(script, ScriptDoors.IsCommand(command));

    [Theory]
    [InlineData("Dynamo", true)]
    [InlineData("Dynamo Player", true)]
    [InlineData("Dynamo 2.19", true)]
    [InlineData("Python Script", true)]
    [InlineData("RevitPythonShell", true)]
    [InlineData("Macro Manager", true)]
    [InlineData("Makro-Manager", true)]
    [InlineData("Gestionnaire de macros", true)]
    [InlineData("MyMacros - SharpDevelop", true)]
    [InlineData("pyRevit", true)]
    [InlineData("Add-In Manager", true)]
    [InlineData("Autodesk Revit 2024.2 - [Dynamo.rvt - Floor Plan: Level 1]", false)]
    [InlineData("Autodesk Revit 2024.2 - [Python Script.rvt - 3D View: {3D}]", false)]
    [InlineData("Dynamo.rvt - 3D View: {3D}", false)] // a view in a window of its own
    [InlineData("Dynamo Pump Station", false)]
    [InlineData("Visibility/Graphic Overrides", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Windows_OfAScriptTool(string? title, bool script) => Assert.Equal(script, ScriptDoors.IsTitle(title));

    [Fact]
    public void APromptOfDynamo_BelongsToDynamo_AndADialogOfRevitDoesNot()
    {
        var windows = new Dictionary<long, (string? Title, long Owner)>
        {
            [1] = ("Autodesk Revit 2024.2 - [Dynamo.rvt - Floor Plan: Level 1]", 0),
            [2] = ("Dynamo", 1),
            [3] = ("", 2), // a menu without a title
        };
        (string? Title, long Owner)? Describe(long hwnd) => windows.TryGetValue(hwnd, out var w) ? w : null;

        Assert.Equal("Dynamo", ScriptDoors.ToolOf("Save Changes", 3, Describe));
        Assert.Null(ScriptDoors.ToolOf("Visibility/Graphic Overrides", 1, Describe));
        Assert.Null(ScriptDoors.ToolOf("Gone", 99, Describe));

        windows[4] = ("a", 5);
        windows[5] = ("b", 4);
        Assert.Null(ScriptDoors.ToolOf("Loop", 4, Describe)); // ends
    }

    // ---------------------------------------------------------------- the checks

    [Fact]
    public void TheButtonOfAScriptTool_IsRefusedInSafe_ButNotAViewWithThatName()
    {
        var policy = new GatewayPolicy();
        Refused(() => UiSafety.EnsureNoScriptButton(policy, ControlTypes.Button, "ID_VISUAL_PROGRAMMING_DYNAMO", string.Empty));
        Refused(() => UiSafety.EnsureNoScriptButton(policy, ControlTypes.MenuItem, string.Empty, "Dynamo"));
        Refused(() => UiSafety.EnsureNoScriptButton(policy, ControlTypes.SplitButton, string.Empty, "Macro Manager"));
        UiSafety.EnsureNoScriptButton(policy, ControlTypes.TreeItem, string.Empty, "Dynamo");
        UiSafety.EnsureNoScriptButton(policy, ControlTypes.Button, "ID_OBJECTS_WALL", "Wall");

        policy.AllowAuto(TimeSpan.FromHours(1));
        UiSafety.EnsureNoScriptButton(policy, ControlTypes.Button, "ID_VISUAL_PROGRAMMING_DYNAMO", "Dynamo");
    }

    /// <summary>EnsureActionAllowed is the path of every click, key and text, also in UI scripts.</summary>
    [Fact]
    public async Task InputToTheWindowOfDynamo_IsRefusedInSafe_AndPassesThisCheckInAuto()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_home_"));
        await using var sp = new ServiceCollection()
            .AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit))
            .AddTestGateway(paths)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        sp.GetRequiredService<ActionGrantStore>().Grant(GrantScope.All, null, TimeSpan.FromMinutes(5));
        var ui = sp.GetRequiredService<UiAutomationService>();
        Task<Exception?> Act() => ui.RunAsync<Exception?>("s", TimeSpan.FromSeconds(20), input: true, CancellationToken.None, op =>
            Record.Exception(() => UiSafety.EnsureActionAllowed(op, new TopLevelWindow(0x7FFFFFF1, Revit, "Revit", "Dynamo", "HwndWrapper", 0, true, 0, 0, 800, 600))));

        var refused = Assert.IsType<GatewayException>(await Act());
        Assert.Equal(GatewayErrorCodes.PermissionDenied, refused.Code);
        Assert.Contains("level Safe", refused.Message);
        Assert.Contains("tell the user", refused.Message);

        sp.GetRequiredService<GatewayPolicy>().AllowAuto(TimeSpan.FromHours(1));
        Assert.DoesNotContain("level Safe", (await Act())?.Message ?? string.Empty);
    }

    [Fact]
    public async Task CommandPost_OfAScriptTool_IsRefusedInSafe_AndGoesToRevitInAuto()
    {
        await using var sp = TestGateway.BuildProvider(out _, s => s.AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit)));
        sp.GetRequiredService<ActionGrantStore>().Grant(GrantScope.All, null, TimeSpan.FromMinutes(5));
        var registry = sp.GetRequiredService<ToolRegistry>();
        Task<ToolResult> Post() => registry.InvokeAsync(
            "command_post", JsonSerializer.SerializeToElement(new { pid = Revit, command = "ID_VISUAL_PROGRAMMING_DYNAMO" }), "t", CancellationToken.None);

        var refused = await Post();
        Assert.Equal(GatewayErrorCodes.PermissionDenied, refused.ErrorCode);
        Assert.Contains("level Safe", ((TextContent)refused.Content[0]).Text);

        sp.GetRequiredService<GatewayPolicy>().AllowAuto(TimeSpan.FromHours(1));
        var posted = await Post(); // no Bridge behind this pid: the call got as far as Revit
        Assert.NotEqual(GatewayErrorCodes.PermissionDenied, posted.ErrorCode);
    }

    [Fact]
    public async Task AuditAndInfo_TellTheLevel()
    {
        await using var sp = TestGateway.BuildProvider(out _);
        var registry = sp.GetRequiredService<ToolRegistry>();
        var policy = sp.GetRequiredService<GatewayPolicy>();
        async Task<JsonElement> InfoAsync() => (await registry.InvokeAsync("gateway_get_info", null, "t", CancellationToken.None)).Structured!.Value.GetProperty("policy");

        var safe = await InfoAsync();
        Assert.Equal("safe", safe.GetProperty("level").GetString());
        Assert.Contains("stop and tell the user", safe.GetProperty("level_rule").GetString());
        Assert.Null(sp.GetRequiredService<AuditLog>().Recent()[^1].Level);

        policy.EnforceSandbox = false;
        policy.AllowAuto(TimeSpan.FromHours(1));
        var auto = await InfoAsync();
        Assert.Equal("auto", auto.GetProperty("level").GetString());
        Assert.Equal(policy.AutoUntil, auto.GetProperty("level_ends").GetDateTimeOffset());
        Assert.False(auto.GetProperty("enforce_sandbox").GetBoolean());
        Assert.Equal("auto", sp.GetRequiredService<AuditLog>().Recent()[^1].Level);
    }

    private static void Refused(Action act) => Assert.Equal(GatewayErrorCodes.PermissionDenied, Assert.Throws<GatewayException>(act).Code);
}
