using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Install;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Report;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Schedule;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Config;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>A scripted gateway tool: records every call (name, arguments, session id) and answers with <see cref="Handler"/>.</summary>
internal sealed class FakeTool : IGatewayTool
{
    private readonly List<ToolCall> _calls = new();

    public FakeTool(string name, ToolPermission permission = ToolPermission.Read, Func<ToolCall, ToolResult>? handler = null)
    {
        Name = name;
        Permission = permission;
        Handler = handler ?? (_ => ToolResult.Json(new { ok = true }));
    }

    public string Name { get; }

    public string Description => "fake " + Name;

    public ToolPermission Permission { get; }

    /// <summary>Takes any argument, until <see cref="HostRig.AddTool"/> gives it the arguments of the real tool with this name.</summary>
    public JsonElement InputSchema { get; set; } = JsonSerializer.SerializeToElement(new { type = "object" });

    public Func<ToolCall, ToolResult> Handler { get; set; }

    public IReadOnlyList<ToolCall> Calls
    {
        get
        {
            lock (_calls)
            {
                return _calls.ToArray();
            }
        }
    }

    public Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        lock (_calls)
        {
            _calls.Add(call);
        }

        return Task.FromResult(Handler(call));
    }
}

/// <summary>
/// Dashboard + settings view models wired to an isolated gateway (temp home, temp DPAPI config, unique pipe) and a
/// registry of FAKE tools, so no test can touch a real Revit process. Listing is injected, capture and clipboard are faked.
/// </summary>
internal sealed class HostRig : IDisposable
{
    public ServiceProvider Provider { get; }
    public AgentPaths Paths { get; }
    public GatewayPolicy Policy { get; } = new();
    public EncryptedConfigService Config { get; }
    public AuditLogService Log { get; } = new();
    public NotificationService Notifications { get; } = new();
    public LocalizationService Localization { get; } = new();
    public DashboardApprovalChannel Approvals { get; } = new();
    public ActivityTracker Activity { get; private set; } = null!;
    public RevitListStore RevitList { get; private set; } = null!;

    /// <summary>What the file dialog for Revit.exe answers.</summary>
    public string? PickedExe { get; set; }

    /// <summary>The Revit.exe files on the "machine".</summary>
    public List<string> Exes { get; } = new();

    /// <summary>The installer behind the Bridge buttons, on a temp folder; <see cref="Rebuild"/> hands it to the dashboard. Null: the fake tools do it.</summary>
    public BridgeInstaller? Bridges { get; set; }

    public AuditLog Audit => Provider.GetRequiredService<AuditLog>();

    /// <summary>The clock of the tracker and of the first page.</summary>
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, FakeTool> Tools { get; } = new(StringComparer.Ordinal);

    /// <summary>The Revit of the runs that the scenario page and the schedule start.</summary>
    public Scenarios.FakeRevit Revit => Provider.GetRequiredService<Scenarios.FakeRevit>();
    public List<RevitInstance> Instances { get; } = new();
    public List<string> Clipboard { get; } = new();
    public List<IntPtr> Captured { get; } = new();
    public ToolRegistry Registry { get; private set; } = null!;
    public DashboardViewModel Dashboard { get; private set; } = null!;
    public string BaseDirectory { get; }

    /// <summary>In place of ~/.cursor/mcp.json; does not exist at first.</summary>
    public string CursorConfigFile => Path.Combine(BaseDirectory, ".cursor", "mcp.json");
    public HostIpcService Ipc { get; }
    public byte[]? CaptureBytes { get; set; } = TinyPng();

    public HostRig(IEnumerable<string>? toolNames = null, string? baseDirectory = null)
    {
        Provider = TestGateway.BuildProvider(out var paths, services => services.AddSingleton<Scenarios.FakeRevit>().AddSingleton(ScriptedRuns));
        Paths = paths;
        Config = TestGateway.CreateTempConfigService();
        Ipc = new HostIpcService(
            Provider.GetRequiredService<GatewayPipeListener>(),
            Provider.GetRequiredService<GatewayEvents>(),
            Log);
        BaseDirectory = baseDirectory ?? TestGateway.NewTempDir("revitagent_hostbase_");

        foreach (var name in toolNames ?? new[] { "revit_list_installed", "revit_launch", "revit_close", "revit_list_dialogs" })
        {
            AddTool(new FakeTool(name, name is "revit_launch" or "revit_close" or "bridge_install" or "bridge_uninstall" ? ToolPermission.Admin : ToolPermission.Read));
        }

        Rebuild();
    }

    /// <summary>The provider has the real tools; scenario runs get <see cref="Revit"/> and <see cref="Tools"/> instead.</summary>
    private ScenarioBatchRunner ScriptedRuns(IServiceProvider sp) => new(
        new ToolRegistry(
            Revit.Tools.Values.Concat<IGatewayTool>(Tools.Values.Where(t => !Revit.Tools.ContainsKey(t.Name))),
            sp.GetRequiredService<GatewayPolicy>(),
            new ActionGuard(new ActionGrantStore(), new Bridge.FakeRevitProbe(), new Scenarios.NoOwned(), new SystemWindowProcessResolver()),
            sp.GetRequiredService<AuditLog>(),
            Array.Empty<IToolCallObserver>()),
        Paths,
        sp.GetRequiredService<GatewayPolicy>(),
        sp.GetRequiredService<RevitAgent.Core.RunStore.RunStore>(),
        sp.GetRequiredService<RevitAgent.Core.Notify.INotifier>(),
        sp.GetRequiredService<RevitAgent.Core.Machine.MachineReadiness>(),
        sp.GetRequiredService<RevitAgent.Core.Notify.OwnerLanguage>());

    public FakeTool AddTool(FakeTool tool)
    {
        if (Provider.GetRequiredService<ToolRegistry>().TryGet(tool.Name, out var real))
        {
            tool.InputSchema = real.InputSchema; // so a call with an argument the real tool does not have fails here too
        }

        Tools[tool.Name] = tool;
        return tool;
    }

    /// <summary>(Re)creates the registry and dashboard from the current <see cref="Tools"/>.</summary>
    public void Rebuild()
    {
        Activity = new ActivityTracker(() => Now);
        RevitList = new RevitListStore(Path.Combine(Paths.ConfigDir, "revit-list.json"), _ => 2027);
        Registry = new ToolRegistry(Tools.Values, Policy, Provider.GetRequiredService<RevitAgent.Core.Policy.ActionGuard>(), Provider.GetRequiredService<AuditLog>(), new IToolCallObserver[] { Activity });
        Dashboard = new DashboardViewModel(
            Registry,
            Provider.GetRequiredService<RevitProcessService>(),
            Provider.GetRequiredService<GatewayPipeListener>(),
            Paths,
            Config,
            Ipc,
            Log,
            Localization,
            Notifications,
            listInstances: () => Instances.ToArray(),
            uacParity: _ => true,
            capture: hwnd =>
            {
                Captured.Add(hwnd);
                return CaptureBytes;
            },
            setClipboard: text => Clipboard.Add(text),
            baseDirectory: BaseDirectory,
            cursorConfig: CursorConfigFile,
            bridgeInstaller: Bridges,
            gatewayAudit: Bridges is null ? null : Audit,
            grants: new ActionGrantStore(TimeProvider.System, _ => new DateTime(2026, 11, 25, 8, 0, 0)),
            approvalChannel: Approvals,
            revitList: RevitList,
            discoverExes: () => Exes.ToArray(),
            pickExe: () => PickedExe);
    }

    public SettingsViewModel NewSettings(GatewayPolicy? policy = null) =>
        new(Config, policy ?? Policy, Paths, Log, Localization, null, Notifications);

    public ActivityLogViewModel NewLog() => new(Audit, Log, Localization);

    /// <summary>The first page with a scripted readiness, an unlocked desktop and <see cref="Now"/> as clock.</summary>
    public NowViewModel NewNow(Func<int, bool, RevitState?>? readState = null, Func<bool>? desktop = null, Action<IntPtr, int>? bringToFront = null) =>
        new(Dashboard, Activity, Localization, readState ?? ((_, _) => null), desktop ?? (() => true), bringToFront ?? ((_, _) => { }), () => Now);

    public ScenarioRunnerViewModel NewScenarios() =>
        new(Provider.GetRequiredService<ScenarioLibraryService>(), Provider.GetRequiredService<ScenarioBatchRunner>(), Provider.GetRequiredService<ScheduleService>(),
            Provider.GetRequiredService<RevitAgent.Core.Machine.MachineReadiness>(), Localization, Log, Notifications, Activity);

    public AddinAllowlistViewModel NewAddins() => new(Provider.GetRequiredService<AddinAllowlistStore>(), Localization, Notifications);

    /// <summary>The files the box "Report a problem" copied or showed in their folder.</summary>
    public List<string> CopiedFiles { get; } = new();
    public List<string> ShownFiles { get; } = new();

    public ReportViewModel NewReport(Func<IReadOnlyList<string>>? pickFiles = null) =>
        new(new ProblemReport(Paths, Bridges ?? new BridgeInstaller(NoRevit())), Localization, pickFiles ?? (() => []), CopiedFiles.Add, ShownFiles.Add);

    public List<string> OpenedLinks { get; } = new();

    /// <summary>How often the About box closed the program to update it.</summary>
    public int Shutdowns { get; private set; }

    public AboutViewModel NewAbout(AppUpdateService? updates = null, ScenarioRunnerViewModel? scenarios = null) =>
        new(updates ?? new AppUpdateService(Audit, _ => FakeFeed.Empty(), new FakeInstall()), Config, Log, Localization, Dashboard, scenarios ?? NewScenarios(), OpenedLinks.Add, () => Shutdowns++);

    private BridgeInstallEnvironment NoRevit() => new()
    {
        InstallRoot = Path.Combine(Paths.Root, "bridge"),
        UserAddinsDir = _ => Path.Combine(Paths.Root, "addins"),
        Trust = new InMemoryBridgeTrustStore(),
        Installations = () => [],
        PayloadRoots = () => [],
    };

    public SafetyLevelViewModel NewLevel() => new(Policy, Log, Localization, Notifications, () => Now);

    public MainViewModel NewMain(SettingsViewModel? settings = null) =>
        new(Dashboard, NewNow(), NewLevel(), settings ?? NewSettings(), NewLog(), new RunHistoryViewModel(Provider.GetRequiredService<RevitAgent.Core.RunStore.RunStore>(), Log, Localization), NewScenarios(), NewAddins(), NewReport(), NewAbout(), Ipc, Log, Notifications);

    /// <summary>One call of an AI, as the gateway reports it to its observers.</summary>
    public async Task<ToolResult> AiCallsAsync(string tool, object? args = null) =>
        await Registry.InvokeAsync(tool, args is null ? null : JsonSerializer.SerializeToElement(args), "agent-1", CancellationToken.None);

    public static RevitInstance Instance(int pid, int year = 2024, string state = "ready", bool launchedByGateway = false, bool bridge = false, string? hwnd = "0x1A2B", string? document = "Project1") =>
        new()
        {
            Pid = pid,
            Year = year,
            State = state,
            LaunchedByGateway = launchedByGateway,
            BridgePipeAvailable = bridge,
            MainWindowHwnd = hwnd,
            MainWindowTitle = "Autodesk Revit " + year,
            ActiveDocumentGuess = document,
        };

    public static byte[] TinyPng()
    {
        var pixels = new byte[4 * 4 * 4];
        var source = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 4 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public void Dispose()
    {
        Notifications.Dispose();
        Provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
