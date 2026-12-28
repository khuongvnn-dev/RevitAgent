using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;

namespace RevitAgent.Tests.Ui;

/// <summary>
/// UI Automation lists the windows that a window owns below it, so a button of Dynamo is also found from the main window of Revit.
/// Found by the permission audit of 2026-12-26: the window that the call named was checked, not the one that holds the button.
/// Real windows of a powershell.exe, pattern actions only.
/// </summary>
[Collection(UiDesktopCollection.Name)]
public sealed class ScriptWindowTests
{
    private const string Main = "Autodesk Revit 2024.2 - [Test.rvt - Floor Plan: Level 1]";

    private const string Script = """
        param([string]$OutFile)
        Add-Type -AssemblyName System.Windows.Forms
        function Mark($t) { [IO.File]::AppendAllText($OutFile, $t + "`n") }
        function Btn($parent, $text, $top) { $b = New-Object System.Windows.Forms.Button; $b.Text = $text; $b.Name = 'x' + $top; $b.Top = $top; $b.Left = 10; $b.Width = 200; $b.Add_Click({ param($s, $e) Mark $s.Text }); $parent.Controls.Add($b) }
        $main = New-Object System.Windows.Forms.Form; $main.Text = 'Autodesk Revit 2024.2 - [Test.rvt - Floor Plan: Level 1]'; $main.Width = 900; $main.Height = 600
        Btn $main 'Wall' 60
        $m = New-Object System.Windows.Forms.MenuStrip; $m.Name = 'menu'
        foreach ($x in 'View', 'Python Shell') { $i = New-Object System.Windows.Forms.ToolStripMenuItem $x; $i.Add_Click({ param($s, $e) Mark $s.Text }); [void]$m.Items.Add($i) }
        $main.Controls.Add($m)
        $main.Add_Shown({
            foreach ($t in 'Dynamo Player', 'Analytical Automation', 'Harmless', 'Delete old files') {
                $f = New-Object System.Windows.Forms.Form; $f.Text = $t; $f.Width = 300; $f.Height = 150; Btn $f ('Start ' + $t.Substring(0, 2)) 50; $f.Show($main)
            }
            Mark 'ready'
        })
        [System.Windows.Forms.Application]::Run($main)
        """;

    [DesktopFact]
    public async Task TheWindowThatHoldsTheElement_IsTheOneThatIsChecked()
    {
        var dir = TestGateway.NewTempDir("script_windows_");
        var (script, marks) = (Path.Combine(dir, "host.ps1"), Path.Combine(dir, "marks.txt"));
        File.WriteAllText(script, Script);
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-STA", "-File", script, "-OutFile", marks })
        {
            start.ArgumentList.Add(a);
        }

        using var host = Process.Start(start)!;
        try
        {
            for (var i = 0; i < 200 && !(File.Exists(marks) && TopLevelWindows.List(host.Id).Count >= 5); i++)
            {
                await Task.Delay(100);
            }

            await using var sp = TestGateway.BuildProvider(out _);
            var ui = sp.GetRequiredService<UiAutomationService>();
            var main = new WindowSpec { Pid = host.Id, Hwnd = TopLevelWindows.List(host.Id).First(w => w.Title == Main).Hwnd };
            async Task<(string Pressed, string? Refused)> Act(Action<UiOp> work)
            {
                File.WriteAllText(marks, string.Empty);
                string? refused = null;
                try
                {
                    await ui.RunAsync("s", TimeSpan.FromSeconds(40), input: true, CancellationToken.None, op =>
                    {
                        work(op);
                        return true;
                    }, op => op.WaitUntil = DateTime.UtcNow.AddSeconds(5));
                }
                catch (GatewayException ex)
                {
                    refused = ex.Code;
                }

                await Task.Delay(400);
                return (File.ReadAllText(marks).Trim(), refused);
            }

            UiTarget Get(UiOp op, string selector) => ui.ResolveActionable(op, main, null, selector, true, TimeSpan.FromSeconds(5));
            Task<(string, string?)> Click(string selector) => Act(op => UiActions.Click(op, Get(op, selector), "left", false, false));
            Task<(string, string?)> Select(string item) => Act(op => UiActions.Select(op, Get(op, "id=menu"), item, null));

            Assert.Equal(("Wall", null), await Click("name=Wall type=Button"));
            Assert.Equal(("Start Ha", null), await Click("name=\"Start Ha\"")); // a harmless window that Revit owns
            Assert.Equal((string.Empty, GatewayErrorCodes.PermissionDenied), await Click("name=\"Start Dy\""));
            Assert.Equal((string.Empty, GatewayErrorCodes.PermissionDenied), await Click("name=\"Start An\""));
            Assert.Equal((string.Empty, GatewayErrorCodes.PermissionDenied), await Click("name=\"Start De\"")); // a dialog that a person must answer
            Assert.Equal((string.Empty, GatewayErrorCodes.PermissionDenied), await Select("Python Shell"));
            Assert.Equal(("View", null), await Select("View"));

            sp.GetRequiredService<GatewayPolicy>().AllowAuto(TimeSpan.FromHours(1));
            Assert.Equal(("Start Dy", null), await Click("name=\"Start Dy\""));
            Assert.Equal((string.Empty, GatewayErrorCodes.PermissionDenied), await Click("name=\"Start De\"")); // in level Auto too
        }
        finally
        {
            host.Kill();
        }
    }
}
