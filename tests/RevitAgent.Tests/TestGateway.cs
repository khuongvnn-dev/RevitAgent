using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Composition;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Config;
using RevitAgent.Host.Services;

namespace RevitAgent.Tests;

/// <summary>
/// Isolated gateway + config for tests: temp REVITAGENT home, temp DPAPI config and a unique pipe
/// name, so tests never touch the user's real %LOCALAPPDATA%\RevitAgent data, the real
/// revitagent-mcp pipe, or a Revit process that happens to be running on the machine.
/// </summary>
internal static class TestGateway
{
    public static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Creates a directory junction (no elevation needed). Remove it with Directory.Delete(link).</summary>
    public static void Junction(string link, string target)
    {
        using var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mk.WaitForExit(15000);
        Assert.True(Directory.Exists(link), "junction could not be created");
    }

    /// <summary>
    /// Helper processes the desktop tests drive (the WPF test app and the powershell.exe dialog hosts). UI input reaches only
    /// Revit by default, so the test gateway allows these the way an owner would in the dashboard settings.
    /// </summary>
    public static readonly string[] TestInputProcesses = { "RevitAgent.UiTestApp", "powershell" };

    /// <summary>The gateway for a test that registers services of its own: <see cref="GatewayServices.AddRevitAgentGateway"/>, but it cannot start Revit.</summary>
    public static IServiceCollection AddTestGateway(this IServiceCollection services, AgentPaths paths) =>
        services.AddRevitAgentGateway(paths)
            .AddSingleton<RefusedRevit>()
            .AddSingleton(sp => new InputTargetGuard(sp.GetRequiredService<GatewayPolicy>(), sp.GetRequiredService<ActionGuard>(), sp.GetRequiredService<Core.Bridge.IRevitProcessProbe>()) { ExemptShell = "powershell" })
            .AddSingleton<RevitStarter>(sp => sp.GetRequiredService<RefusedRevit>().Start);

    /// <param name="paths">The temp home of this gateway.</param>
    /// <param name="replace">Registers services that take the place of the gateway's own.</param>
    public static ServiceProvider BuildProvider(out AgentPaths paths, Action<IServiceCollection>? replace = null)
    {
        paths = new AgentPaths(NewTempDir("revitagent_home_"));
        var services = new ServiceCollection().AddTestGateway(paths);
        replace?.Invoke(services);
        var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        sp.GetRequiredService<GatewayPolicy>().SetAllowedInputProcesses(TestInputProcesses);
        return sp;
    }

    public static HostIpcService CreateIpcService(IAuditLogService logService)
    {
        var sp = BuildProvider(out _);
        return new HostIpcService(
            sp.GetRequiredService<GatewayPipeListener>(),
            sp.GetRequiredService<GatewayEvents>(),
            logService);
    }

    /// <summary>Config service backed by a temp encrypted file with a unique MCP pipe name.</summary>
    public static EncryptedConfigService CreateTempConfigService()
    {
        var manager = new EncryptedConfigManager(Path.Combine(NewTempDir("revitagent_cfg_"), "appsettings.enc"));
        var service = new EncryptedConfigService(manager);
        var cfg = service.LoadConfig();
        cfg.Language = LocalizationService.CultureVietnamese; // its default follows the process culture, which parallel tests change
        cfg.IpcPipeName = "revitagent-test-" + Guid.NewGuid().ToString("N")[..8];
        service.SaveConfig(cfg);
        return service;
    }
}

/// <summary>
/// The launcher of every test home. It refuses: somebody may be working in the Revit of the machine the tests run on. A tool turns
/// the exception into an error result that a test may never look at, so the attempt also fails the test when its home is disposed.
/// </summary>
internal sealed class RefusedRevit : IDisposable
{
    private string? _refused;

    public Process? Start(ProcessStartInfo start, IReadOnlyDictionary<string, string?> environment)
    {
        _refused = $"A unit test tried to start Revit ({start.FileName}). Let it use a scripted one (FakeRevit).";
        throw GatewayException.Dependency(_refused);
    }

    public void Dispose()
    {
        if (_refused is not null)
        {
            throw new InvalidOperationException(_refused);
        }
    }
}
