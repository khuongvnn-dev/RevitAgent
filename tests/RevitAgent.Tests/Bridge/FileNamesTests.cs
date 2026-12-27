using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Sandbox;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;

namespace RevitAgent.Tests.Bridge;

/// <summary>Names that Windows keeps for devices, wherever the text of an agent becomes the name of a file or a folder.</summary>
public sealed class FileNamesTests
{
    private const int Pid = 616161;

    [Theory]
    [InlineData("con")]
    [InlineData("CON")]
    [InlineData("Prn")]
    [InlineData("aux")]
    [InlineData("nul")]
    [InlineData("com1")]
    [InlineData("COM9")]
    [InlineData("lpt1")]
    [InlineData("LPT9")]
    [InlineData("com¹")]
    [InlineData("com²")]
    [InlineData("LPT³")]
    [InlineData("conin$")]
    [InlineData("CONOUT$")]
    [InlineData("con.ifc")]
    [InlineData("nul.tar.gz")]
    [InlineData("con.")]
    [InlineData("con...")]
    [InlineData("con  ")]
    [InlineData("con .png")]
    [InlineData("con. .png")]
    [InlineData("aux:x")]
    public void ADevice_IsKnown_AndGetsAnotherName(string name)
    {
        Assert.True(FileNames.IsDevice(name));
        Assert.Equal(name, FileNames.DeviceIn(@"D:\runs\" + name + @"\x.png"));
        Assert.Equal(name, FileNames.DeviceIn("D:/runs/" + name));
        Assert.Equal("_" + name, FileNames.NoDevice(name));
        Assert.False(FileNames.IsDevice("_" + name));
        Assert.False(FileNames.IsDevice(FileNames.Valid(name)));
        Assert.False(FileNames.IsDevice(ExportFiles.FileName(name, 100)));
        Assert.False(FileNames.IsDevice(ScenarioRunner.SafeName(name) + ".json"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("con1")]
    [InlineData("console")]
    [InlineData("icon")]
    [InlineData("_con")]
    [InlineData("con-1.png")]
    [InlineData("con_x")]
    [InlineData("com")]
    [InlineData("com0")]
    [InlineData("com10")]
    [InlineData("com⁴")]
    [InlineData("lpt")]
    [InlineData("conin")]
    [InlineData("nuls.txt")]
    [InlineData("A101.con")]
    public void AnyOtherName_StaysAsItIs(string name)
    {
        Assert.False(FileNames.IsDevice(name));
        Assert.Null(FileNames.DeviceIn(@"D:\runs\" + name + ".x"));
        Assert.Equal(name, FileNames.Valid(name));
    }

    [Theory]
    [InlineData("con", 100, "_con")]
    [InlineData(" Nul.v2 ", 100, "_Nul.v2")]
    [InlineData("console", 3, "_con")] // what the cut leaves counts
    public void AnExport_NeverGetsTheNameOfADevice(string name, int length, string expected) =>
        Assert.Equal(expected, ExportFiles.FileName(name, length));

    [Fact]
    public void ASheetNamedLikeADevice_IsExportedToAFile() => Assert.Equal("_CON", ExportFiles.FileName(null, "CON", 40));

    [Theory]
    [InlineData("con.png")]
    [InlineData("nul")]
    [InlineData(@"aux\x.png")]
    [InlineData("COM1 .png")]
    public void APathOfTheAgent_WithADevice_IsRefused_WithTheReason(string name)
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_home_"));
        foreach (var requested in new[] { name, Path.Combine(paths.RunsDir, name) })
        {
            var ex = Assert.Throws<GatewayException>(() => UiPaths.Evidence(paths, requested, paths.CapturesDir));
            Assert.Equal(GatewayErrorCodes.ValidationFailed, ex.Code);
            Assert.Contains("for a device", ex.Message);
        }
    }

    [Theory]
    [InlineData("view_export_image", "save_path", "con.png")]
    [InlineData("doc_export", "folder", "nul")]
    [InlineData("doc_save", "save_as", "con.rvt")]
    public async Task ATool_RefusesADevice_BeforeItReachesRevit(string tool, string argument, string name)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths);
        var args = new Dictionary<string, object> { ["pid"] = Pid, [argument] = Path.Combine(paths.RunsDir, name) };
        if (tool == "doc_export")
        {
            args["format"] = "ifc";
        }

        Refused(await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None));
    }

    [Fact]
    public async Task ARecording_IsNotExportedToADevice()
    {
        await using var host = new Scenarios.ScenarioHost();
        await host.CallOkAsync("recorder_start");
        await host.CallOkAsync("model_query_elements", new { pid = Scenarios.FakeRevit.ExistingPid, category = "Levels" });

        Refused(await host.CallAsync("recorder_export", new { name = "con" }));
        Refused(await host.CallAsync("recorder_export", new { name = "draft", out_dir = Path.Combine(host.Paths.Root, "scenarios", "aux", "draft") }));
    }

    private static void Refused(ToolResult r)
    {
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("for a device", r.Content.OfType<TextContent>().First().Text);
    }

    [Fact]
    public void ARunAndACopy_NamedLikeADevice_AreARealFolderAndFile()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_home_"));
        var sandbox = new SandboxService(paths, new GatewayPolicy());
        var model = @"\\?\" + Path.Combine(TestGateway.NewTempDir("revitagent_src_"), "con.rvt"); // only this way Windows makes such a file
        File.WriteAllBytes(model, new byte[10]);
        try
        {
            var copy = sandbox.CopyModel(model, null, null, "con", null, CancellationToken.None);

            Assert.EndsWith("-con", copy.RunId);
            Assert.Equal("_con.rvt", Path.GetFileName(copy.CopyPath));
            Assert.Equal(10, new FileInfo(copy.CopyPath).Length);
        }
        finally
        {
            File.Delete(model); // the Explorer cannot
        }
    }
}
