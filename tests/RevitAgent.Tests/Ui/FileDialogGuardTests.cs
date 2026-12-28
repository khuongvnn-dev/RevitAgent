using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;

namespace RevitAgent.Tests.Ui;

/// <summary>Found with a real mouse in Revit on 2026-12-26: the Open dialog deleted a file outside the run folder and opened an original, and key tips opened the Macro Manager.</summary>
[Collection(UiDesktopCollection.Name)] // a file name is typed with keys, so the dialog must be in front
public sealed class FileDialogGuardTests
{
    private static readonly UiElementId NameBox = new(ControlTypes.Edit, "1001"), Main = new(ControlTypes.Button, "1");

    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("file_dialogs_"));
    private readonly GatewayPolicy _policy = new();

    private string InRun(string name) => Path.Combine(_paths.RunsDir, "r1", name);

    private string Outside(string name)
    {
        var file = Path.Combine(TestGateway.NewTempDir("outside_"), name);
        File.WriteAllText(file, "x");
        return file;
    }

    private string? Try(string main, string? fileName, UiInput? input)
    {
        try
        {
            FileDialogGuard.Ensure(_policy, _paths, new FileDialogState("Dialog", main, "Cancel", fileName), input);
            return null;
        }
        catch (GatewayException ex)
        {
            return ex.Code;
        }
    }

    private static UiInput Press(int type, string id) => new() { On = new UiElementId(type, id), Press = true };

    private static UiInput Keys(string keys, UiElementId? on = null) => new() { On = on, Keys = InputSender.ParseSendKeys(keys) };

    /// <summary>Live finding 2026-12-27: Save As showed the name that was set and saved under the old one.</summary>
    [Theory]
    [InlineData(ControlTypes.Edit, "1001", true)]
    [InlineData(ControlTypes.ComboBox, "1148", true)]
    [InlineData(ControlTypes.Edit, "FileNameControlHost", true)]
    [InlineData(ControlTypes.ComboBox, "1136", false)] // the list of file types
    [InlineData(ControlTypes.Button, "1001", false)]
    [InlineData(ControlTypes.Edit, "SearchEditBox", false)]
    public void TheFileNameBox_IsTypedInto_NotSet(int type, string id, bool keys)
    {
        var dialog = new FileDialogState("Save As", "Save", "Cancel", "Project1.rvt");
        Assert.Equal(keys, FileDialogGuard.TakesOnlyKeys(dialog, new UiElementId(type, id), @"C:\runs\a.rvt"));
        Assert.False(FileDialogGuard.TakesOnlyKeys(null, new UiElementId(type, id), "a\nb")); // any other window
    }

    [Theory]
    [InlineData("C:\\runs\\a.rvt\n")] // Enter would press Save before anybody has read the name back
    [InlineData("C:\\runs\\a.rvt\t")]
    public void AFileName_HasNoKeysInIt(string text)
    {
        var dialog = new FileDialogState("Save As", "Save", "Cancel", "Project1.rvt");
        var ex = Assert.Throws<GatewayException>(() => FileDialogGuard.TakesOnlyKeys(dialog, NameBox, text));
        Assert.Equal(GatewayErrorCodes.ValidationFailed, ex.Code);
    }

    /// <summary>
    /// Review finding 2026-12-27: with keyboard=true and in ui_run_script the text went through as one path below the runs, and the line break in it
    /// saved the file under the first half.
    /// </summary>
    [Fact]
    public void ALineBreakInAPath_IsRefused_HoweverItIsTyped()
    {
        var root = Path.GetPathRoot(InRun("x.csv"))!;
        var twoLines = root + "Work\\a.csv\n\\..\\..\\" + InRun("x.csv")[root.Length..];
        foreach (var main in new[] { "Save", "Open", string.Empty })
        {
            foreach (var bad in new[] { twoLines, InRun("x.csv") + "\r", InRun("x\t.csv"), InRun("x" + (char)3 + ".csv"), "C:\n" })
            {
                Assert.Equal(GatewayErrorCodes.ValidationFailed, Try(main, null, new UiInput { On = NameBox, Text = bad }));
                Assert.Equal(GatewayErrorCodes.ValidationFailed, Try(main, bad, Press(ControlTypes.Button, "1")));
                Assert.Equal(GatewayErrorCodes.ValidationFailed, Try(main, bad, Keys("{ENTER}", NameBox)));
            }
        }
    }

    [Fact]
    public void OnlyTheRunFolder_IsWrittenTo()
    {
        foreach (var main in new[] { "Save", "Speichern", "Select Folder", "OK", string.Empty })
        {
            Assert.Null(Try(main, InRun("out.csv"), Press(ControlTypes.Button, "1")));
            Assert.Null(Try(main, null, new UiInput { On = NameBox, Text = InRun("out.csv") }));
            foreach (var bad in new[] { Outside("out.csv"), _paths.RunsDir + @"\..\out.csv" })
            {
                Assert.Equal(GatewayErrorCodes.SandboxViolation, Try(main, bad, Press(ControlTypes.Button, "1")));
                Assert.Equal(GatewayErrorCodes.SandboxViolation, Try(main, null, new UiInput { On = NameBox, Text = bad }));
                Assert.Equal(GatewayErrorCodes.SandboxViolation, Try(main, bad, Keys("{ENTER}", NameBox)));
            }
        }
    }

    [Theory]
    [InlineData("out.csv")] // in the folder that is shown, whichever that is
    [InlineData(@"..\out.csv")]
    [InlineData(@"%TEMP%\out.csv")]
    [InlineData(@"\\server\share\out.csv")]
    [InlineData(@"\\?\C:\out.csv")]
    [InlineData(@"C:\out.csv:stream")]
    [InlineData("\"C:\\a.csv\" \"C:\\b.csv\"")]
    [InlineData("shell:startup")]
    [InlineData("")]
    [InlineData(null)]
    public void AFileName_MustBeOneFullPath(string? name)
    {
        foreach (var main in new[] { "Save", "Open" })
        {
            Assert.Equal(GatewayErrorCodes.PermissionDenied, Try(main, name, Press(ControlTypes.Button, "1")));
        }
    }

    [Fact]
    public void Open_ReadsFiles_ButNoOriginalsAndNoScripts()
    {
        Assert.Null(Try("Open", Outside("sheets.json"), Press(ControlTypes.Button, "1")));
        Assert.Null(Try("開く", Outside("plan.dwg"), Press(ControlTypes.Button, "1")));
        Assert.Null(Try("Open", InRun("Copy.rvt"), Press(ControlTypes.Button, "1")));
        foreach (var original in new[] { "House.rvt", "Door.RFA", "Start.rte", "House.rvt." })
        {
            Assert.Equal(GatewayErrorCodes.SandboxViolation, Try("Open", Path.Combine(@"D:\Projects", original), Press(ControlTypes.Button, "1")));
        }

        foreach (var ifc in new[] { "House.ifc", "House.IFCZIP", "House.ifcxml", "House.ifc." }) // Revit writes files beside it
        {
            Assert.Equal(GatewayErrorCodes.SandboxViolation, Try("Open", Outside(ifc), Press(ControlTypes.Button, "1")));
            Assert.Null(Try("Open", InRun(ifc), Press(ControlTypes.Button, "1")));
        }

        foreach (var script in new[] { "run.py", "graph.dyn", "addin.dll", "a.lnk", "x.cmd" })
        {
            Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", Outside(script), Press(ControlTypes.Button, "1")));
            Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Save", InRun(script), Press(ControlTypes.Button, "1")));
        }

        _policy.AllowAuto(TimeSpan.FromHours(1));
        Assert.Null(Try("Open", Outside("run.py"), Press(ControlTypes.Button, "1")));
        Assert.Equal(GatewayErrorCodes.SandboxViolation, Try("Open", Outside("House.rvt"), Press(ControlTypes.Button, "1"))); // copies only is on
        _policy.EnforceSandbox = false;
        Assert.Null(Try("Open", Outside("House.rvt"), Press(ControlTypes.Button, "1")));
    }

    [Fact]
    public void NothingElseInTheDialog_TakesInput()
    {
        var good = InRun("out.csv");
        foreach (var (type, id) in new[]
        {
            (ControlTypes.Button, "13014"), (ControlTypes.Button, "13013"), (ControlTypes.Button, "13005"), (ControlTypes.ListItem, "0"), (ControlTypes.ListItem, "1"),
            (ControlTypes.TreeItem, "1"), (ControlTypes.ComboBox, "41477"), (ControlTypes.MenuItem, "1"), (ControlTypes.Edit, "41477"), (ControlTypes.SplitButton, "2"),
        })
        {
            Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, Press(type, id)));
        }

        Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, null)); // a click at a point
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, new UiInput { On = Main })); // double click, right click
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, new UiInput { On = NameBox })); // text appended to what is there
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, new UiInput { On = new UiElementId(ControlTypes.Edit, "SearchEditBox"), Text = good }));
        foreach (var keys in new[] { "{DEL}", "+{DEL}", "{F2}", "{TAB}", "{ENTER}", "%d", "^v", "a", "+{F10}", "%{F4}" })
        {
            Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, Keys(keys)));
        }

        Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, Keys("{DEL}", NameBox)));
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Try("Open", good, Keys("{ENTER}", new UiElementId(ControlTypes.Button, "13014"))));
    }

    [Fact]
    public void Cancel_FileTypes_AndOptions_StayUsable()
    {
        Assert.Null(Try("Open", null, Press(ControlTypes.Button, "2")));
        Assert.Null(Try("Open", null, Press(ControlTypes.Button, "Close")));
        Assert.Null(Try("Open", null, Press(ControlTypes.ComboBox, "13002")));
        Assert.Null(Try("Open", null, Press(ControlTypes.CheckBox, "2275")));
        Assert.Null(Try("Open", null, Keys("{ESC}{ESC}")));
        Assert.Null(Try("Open", null, new UiInput { Looks = true }));
    }

    [Theory]
    [InlineData("Cancel", null)]
    [InlineData("2", null)]
    [InlineData("Open", GatewayErrorCodes.SandboxViolation)]
    [InlineData("&Open", GatewayErrorCodes.SandboxViolation)]
    [InlineData("1", GatewayErrorCodes.SandboxViolation)]
    [InlineData("Delete (Del)", GatewayErrorCodes.PermissionDenied)]
    [InlineData("13014", GatewayErrorCodes.PermissionDenied)]
    public void RevitHandleDialog_FollowsTheSameRule(string button, string? code)
    {
        void Do() => FileDialogGuard.EnsureButton(_policy, _paths, new FileDialogState("Open", "Open", "Cancel", @"D:\Projects\House.rvt"), button);
        if (code is null)
        {
            Do();
            return;
        }

        Assert.Equal(code, Assert.Throws<GatewayException>(Do).Code);
    }

    [Theory]
    [InlineData("{F10}", true)]
    [InlineData("%g", true)]
    [InlineData("%(gma)", true)]
    [InlineData("{ESC}{F10}ma", true)]
    [InlineData("%{F4}", false)] // has its own rule
    [InlineData("^z", false)]
    [InlineData("{ESC}{ESC}", false)]
    [InlineData("wa", false)]
    public void KeyTips_OfTheRibbon_AreRefusedInLevelSafe(string keys, bool refused)
    {
        var strokes = InputSender.ParseSendKeys(keys);
        TopLevelWindow Revit(string cls = "HwndWrapper") => new(1, 1, "Revit", "Autodesk Revit 2024", cls, 0, true, 0, 0, 100, 100);
        Assert.Equal(refused ? GatewayErrorCodes.PermissionDenied : null, (Record.Exception(() => UiSafety.EnsureNoKeyTips(_policy, Revit(), strokes)) as GatewayException)?.Code);
        UiSafety.EnsureNoKeyTips(_policy, Revit("#32770"), strokes); // Alt+letter in a dialog
        _policy.AllowAuto(TimeSpan.FromHours(1));
        UiSafety.EnsureNoKeyTips(_policy, Revit(), strokes);
    }

    [Fact]
    public void ARecentFile_IsNotOpenedByAClick()
    {
        foreach (var id in new[] { "ID_FILE_MRU_FILE6", "ID_FILE_MRU_FILE6_RibbonItemControl", "House.rvt_CommandButton" })
        {
            Assert.Equal(GatewayErrorCodes.SandboxViolation, Assert.Throws<GatewayException>(() => UiSafety.EnsureNoScriptButton(_policy, ControlTypes.Button, id, "House.rvt")).Code);
        }

        UiSafety.EnsureNoScriptButton(_policy, ControlTypes.TreeItem, "House.rvt", "House.rvt"); // a link in the Project Browser
        Assert.NotNull(CommandSafety.BlockReason("ID_FILE_MRU_FILE1"));
        _policy.AllowAuto(TimeSpan.FromHours(1));
        _policy.EnforceSandbox = false;
        UiSafety.EnsureNoScriptButton(_policy, ControlTypes.Button, "ID_FILE_MRU_FILE6", "House.rvt");
    }

    private const string Script = """
        param([string]$Kind, [string]$Dir)
        Add-Type -AssemblyName System.Windows.Forms
        $d = if ($Kind -eq 'Save') { New-Object System.Windows.Forms.SaveFileDialog } else { New-Object System.Windows.Forms.OpenFileDialog }
        $d.Title = "Audit $Kind"; $d.InitialDirectory = $Dir; $d.Filter = 'All|*.*'; $d.AutoUpgradeEnabled = $true
        if ($d.ShowDialog() -eq 'OK') { if ($Kind -eq 'Save') { [IO.File]::WriteAllText($d.FileName, 'saved') } else { [IO.File]::WriteAllText("$Dir\opened.txt", $d.FileName) } }
        """;

    [DesktopTheory] // the real dialogs of Windows
    [InlineData("Save")]
    [InlineData("Open")]
    public async Task TheRealDialogOfWindows_IsRecognised_AndHeldToTheRule(string kind)
    {
        var dir = TestGateway.NewTempDir("real_dialog_");
        var script = Path.Combine(dir, "dialog.ps1");
        var victim = Path.Combine(dir, "victim.txt");
        File.WriteAllText(script, Script);
        File.WriteAllText(victim, "keep me");
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-STA", "-File", script, "-Kind", kind, "-Dir", dir })
        {
            start.ArgumentList.Add(a);
        }

        using var host = Process.Start(start)!;
        try
        {
            TopLevelWindow? Window() => TopLevelWindows.List(host.Id).FirstOrDefault(w => w.Title == "Audit " + kind);
            // Windows makes the file name box twice while the dialog comes up: wait until it has been there for half a second.
            for (int i = 0, steady = 0; i < 200 && steady < 5; i++)
            {
                steady = Window() is { } w && FileDialogGuard.Read(w) is { FileName: not null } ? steady + 1 : 0;
                await Task.Delay(100);
            }

            var state = FileDialogGuard.Read(Window()!);
            Assert.NotNull(state);
            Assert.NotNull(state.FileName);
            Assert.NotEmpty(state.Confirm);
            await using var sp = TestGateway.BuildProvider(out var paths);
            async Task<string?> Call(string tool, object args) =>
                (await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None)).ErrorCode;
            var hwnd = Window()!.HwndHex;

            Assert.Equal(GatewayErrorCodes.PermissionDenied, await Call("ui_keys", new { pid = host.Id, hwnd, keys = "{DEL}" }));
            Assert.Equal(GatewayErrorCodes.PermissionDenied, await Call("ui_click", new { pid = host.Id, hwnd, x = 300, y = 200 }));
            Assert.NotNull(await Call("ui_click", new { pid = host.Id, hwnd, selector = "name~=victim" })); // refused, or not found while the list still fills
            Assert.Equal(GatewayErrorCodes.PermissionDenied, await Call("ui_type", new { pid = host.Id, hwnd, text = victim }));
            var box = "type=Edit id=" + state.FileNameId; // the way the message tells
            const string main = "id=1 type=Button";
            Assert.Equal(GatewayErrorCodes.PermissionDenied, await Call("ui_type", new { pid = host.Id, hwnd, selector = box, text = "victim.txt" }));
            Assert.Equal(GatewayErrorCodes.PermissionDenied, await Call("ui_click", new { pid = host.Id, hwnd, selector = main })); // empty box
            Assert.Equal(
                kind == "Save" ? GatewayErrorCodes.SandboxViolation : GatewayErrorCodes.PermissionDenied,
                await Call("ui_type", new { pid = host.Id, hwnd, selector = box, text = Path.Combine(dir, kind == "Save" ? "new.csv" : "run.ps1") }));

            Directory.CreateDirectory(Path.Combine(paths.RunsDir, "r1"));
            var good = kind == "Save" ? Path.Combine(paths.RunsDir, "r1", "new.csv") : victim;
            Assert.Null(await Call("ui_type", new { pid = host.Id, hwnd, selector = box, text = good }));
            Assert.Null(await Call("ui_click", new { pid = host.Id, hwnd, selector = main }));
            var result = kind == "Save" ? good : Path.Combine(dir, "opened.txt");
            for (var i = 0; i < 50 && !File.Exists(result); i++)
            {
                await Task.Delay(100);
            }

            await Task.Delay(200);
            Assert.Equal(kind == "Save" ? "saved" : victim, File.ReadAllText(result), ignoreCase: true);
            Assert.Equal("keep me", File.ReadAllText(victim));
        }
        finally
        {
            if (!host.HasExited)
            {
                host.Kill();
            }
        }
    }
}
