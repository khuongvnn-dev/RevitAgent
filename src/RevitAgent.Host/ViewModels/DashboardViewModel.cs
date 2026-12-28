namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Media;
    using System.Windows.Media.Imaging;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core;
    using RevitAgent.Core.Audit;
    using RevitAgent.Core.Install;
    using RevitAgent.Core.Policy;
    using RevitAgent.Core.Mcp;
    using RevitAgent.Core.Revit;
    using RevitAgent.Core.Tools;
    using RevitAgent.Host.Automation;
    using RevitAgent.Host.Models;
    using RevitAgent.Host.Services;

    /// <summary>
    /// The running Revit instances, the Revit list + Bridge, and how to connect an AI client.
    /// It only ever LISTS processes by itself; anything that touches a Revit (capture, close, launch, Bridge)
    /// runs when the user presses a button, and goes through the gateway ToolRegistry (policy + audit, session "dashboard").
    /// </summary>
    public partial class DashboardViewModel : ObservableObject
    {
        public const string SessionId = "dashboard";

        /// <summary>Session of what the program does by itself after an update.</summary>
        public const string UpdateSessionId = "update";
        public const string BridgeInstallTool = "bridge_install";
        public const string BridgeUninstallTool = "bridge_uninstall";

        private const int InstalledRefreshEveryNthTick = 30;

        private readonly ToolRegistry _tools;
        private readonly RevitProcessService _processes;
        private readonly GatewayPipeListener _listener;
        private readonly AgentPaths _paths;
        private readonly IEncryptedConfigService _configService;
        private readonly IHostIpcService _ipcService;
        private readonly IAuditLogService _auditLogService;
        private readonly ILocalizationService _localizationService;
        private readonly INotificationService? _notificationService;
        private readonly BridgeInstaller? _bridgeInstaller;
        private readonly AuditLog? _gatewayAudit;
        private readonly RevitListStore _revitList;
        private readonly Func<IReadOnlyList<string>> _discoverExes;
        private readonly Func<string?> _pickExe;

        private readonly Func<IReadOnlyList<RevitInstance>> _listInstances;
        private readonly Func<int, bool> _uacParity;
        private readonly Func<IntPtr, byte[]?> _capture;
        private readonly Action<string> _setClipboard;
        private readonly string? _baseDirectory;
        private readonly string _cursorConfig;

        private int _refreshing;
        private int _pollCount;

        /// <summary>Bridge manifest paths of the installs from the last revit_list_installed call, and which of them existed then.</summary>
        private volatile string[] _manifestPaths = Array.Empty<string>();
        private volatile string _manifestFingerprint = string.Empty;

        /// <summary>The Revit.exe files found at the last check; a change means Revit was installed or removed.</summary>
        private volatile string _exeFingerprint = string.Empty;

        /// <summary>Every release found on this machine, on the owner's list or not.</summary>
        private IReadOnlyList<InstalledRevitItem> _found = Array.Empty<InstalledRevitItem>();

        [ObservableProperty]
        private ObservableCollection<RevitInstanceItem> _revitInstances = new();

        /// <summary>The owner's Revit list: Settings, "Open Revit" and the overnight schedule all use this one.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasInstalledVersions))]
        private ObservableCollection<InstalledRevitItem> _installedVersions = new();

        /// <summary>Found on this machine, but not on the owner's list.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasHiddenVersions))]
        private ObservableCollection<InstalledRevitItem> _hiddenVersions = new();

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(LaunchRevitCommand))]
        [NotifyCanExecuteChangedFor(nameof(InstallBridgeCommand))]
        [NotifyCanExecuteChangedFor(nameof(UninstallBridgeCommand))]
        private InstalledRevitItem? _selectedInstalled;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(LaunchRevitCommand))]
        private bool _isLaunching;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(InstallBridgeCommand))]
        [NotifyCanExecuteChangedFor(nameof(UninstallBridgeCommand))]
        private bool _isBridgeBusy;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(InstallBridgeCommand))]
        [NotifyCanExecuteChangedFor(nameof(UninstallBridgeCommand))]
        private bool _areBridgeToolsAvailable;

        [ObservableProperty]
        private string _bridgeInstallTooltip = string.Empty;

        [ObservableProperty]
        private string _bridgeUninstallTooltip = string.Empty;

        [ObservableProperty]
        private int _activeSessions;

        [ObservableProperty]
        private string? _shimPath;

        [ObservableProperty]
        private string _shimText = string.Empty;

        [ObservableProperty]
        private bool _isShimAvailable;

        [ObservableProperty]
        private string _claudeCodeCommand = string.Empty;

        [ObservableProperty]
        private string _antigravityCommand = string.Empty;

        [ObservableProperty]
        private string _claudeDesktopJson = string.Empty;

        [ObservableProperty]
        private ImageSource? _screenshotPreview;

        /// <summary>The Revit shown in <see cref="ScreenshotPreview"/>; "Capture again" uses it.</summary>
        [ObservableProperty]
        private RevitInstanceItem? _screenshotOf;

        /// <summary>The release being opened, or null.</summary>
        [ObservableProperty]
        private int? _launchingYear;

        [ObservableProperty]
        private bool _hasScreenshot;

        [ObservableProperty]
        private bool _isServerRunning;

        /// <summary>"Let AI act": time-limited action grants (Host memory only).</summary>
        public ActionGrantViewModel Grants { get; }

        /// <summary>Owner approval requests (agents asking to install / uninstall the Bridge), null when not wired.</summary>
        public OwnerApprovalViewModel? Approvals { get; }

        public bool HasInstalledVersions => InstalledVersions.Count > 0;

        public bool HasHiddenVersions => HiddenVersions.Count > 0;

        /// <summary>Raised on the UI thread after every pass over the Revit processes.</summary>
        public event Action? Refreshed;

        public DashboardViewModel(
            ToolRegistry tools,
            RevitProcessService processes,
            GatewayPipeListener listener,
            AgentPaths paths,
            IEncryptedConfigService configService,
            IHostIpcService ipcService,
            IAuditLogService auditLogService,
            ILocalizationService? localizationService = null,
            INotificationService? notificationService = null,
            Func<IReadOnlyList<RevitInstance>>? listInstances = null,
            Func<int, bool>? uacParity = null,
            Func<IntPtr, byte[]?>? capture = null,
            Action<string>? setClipboard = null,
            string? baseDirectory = null,
            RevitAgent.Core.Policy.ActionGrantStore? grants = null,
            BridgeInstaller? bridgeInstaller = null,
            AuditLog? gatewayAudit = null,
            DashboardApprovalChannel? approvalChannel = null,
            RevitListStore? revitList = null,
            Func<IReadOnlyList<string>>? discoverExes = null,
            Func<string?>? pickExe = null,
            string? cursorConfig = null)
        {
            _tools = tools ?? throw new ArgumentNullException(nameof(tools));
            _processes = processes ?? throw new ArgumentNullException(nameof(processes));
            _listener = listener ?? throw new ArgumentNullException(nameof(listener));
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _configService = configService ?? throw new ArgumentNullException(nameof(configService));
            _ipcService = ipcService ?? throw new ArgumentNullException(nameof(ipcService));
            _auditLogService = auditLogService ?? throw new ArgumentNullException(nameof(auditLogService));
            _localizationService = localizationService ?? new LocalizationService();
            _notificationService = notificationService;
            _baseDirectory = baseDirectory;
            _cursorConfig = cursorConfig ?? CursorConfig.DefaultPath;
            _bridgeInstaller = bridgeInstaller;
            _gatewayAudit = gatewayAudit;
            if (approvalChannel is not null)
            {
                Approvals = new OwnerApprovalViewModel(approvalChannel, _localizationService, notificationService, auditLogService);
            }

            Grants = new ActionGrantViewModel(grants ?? new RevitAgent.Core.Policy.ActionGrantStore(), _localizationService);

            _listInstances = listInstances ?? (() => _processes.ListInstances());
            _uacParity = uacParity ?? DefaultUacParity;
            _capture = capture ?? (hwnd => RevitAgent.Core.Ui.WindowCapture.CapturePng(hwnd));
            _setClipboard = setClipboard ?? DefaultSetClipboard;
            _revitList = revitList ?? new RevitListStore(paths);
            _discoverExes = discoverExes ?? (() => RevitInstallations.Discover().Select(i => i.ExePath).ToArray());
            _pickExe = pickExe ?? DefaultPickExe;

            _ipcService.ServerStateChanged += OnServerStateChanged;
            _localizationService.LanguageChanged += _ => UpdateLocalizedTexts();

            IsServerRunning = _ipcService.IsRunning;
            AreBridgeToolsAvailable = _tools.TryGet(BridgeInstallTool, out _) && _tools.TryGet(BridgeUninstallTool, out _);
            ResolveShim();
            UpdateLocalizedTexts();
        }

        public string PipeFullName => $@"\\.\pipe\{_listener.PipeName ?? _ipcService.ActivePipeName}";

        // ---------------------------------------------------------------- localisation

        private string L(string key) => _localizationService.GetString(key);

        private string L(string key, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, _localizationService.GetString(key), args);

        private void UpdateLocalizedTexts()
        {
            BridgeInstallTooltip = AreBridgeToolsAvailable ? L("Str_Tip_BridgeInstall") : L("Str_Tooltip_BridgeUnavailable");
            BridgeUninstallTooltip = AreBridgeToolsAvailable ? L("Str_Tip_BridgeRemove") : L("Str_Tooltip_BridgeUnavailable");
            ShimText = ShimPath ?? L("Str_ValShimNotFound");
        }

        private void OnServerStateChanged(bool running)
        {
            IsServerRunning = running;
            OnPropertyChanged(nameof(PipeFullName));
        }

        // ---------------------------------------------------------------- connect an AI client

        private void ResolveShim()
        {
            ShimPath = ShimLocator.Resolve(_baseDirectory);
            IsShimAvailable = ShimPath is not null;

            // Without a built Shim still give a usable template (the user adjusts the path).
            var shown = ShimPath ?? ShimLocator.DevLayoutCandidate(_baseDirectory ?? AppContext.BaseDirectory)
                ?? Path.Combine(_baseDirectory ?? AppContext.BaseDirectory, ShimLocator.ShimFileName);
            ClaudeCodeCommand = ShimLocator.ClaudeCodeCommand(shown);
            AntigravityCommand = ShimLocator.AntigravityCommand(shown);
            ClaudeDesktopJson = ShimLocator.McpServersJson(shown);
        }

        [RelayCommand]
        public void CopyClaudeCode() => CopyToClipboard(ClaudeCodeCommand);

        [RelayCommand]
        public void CopyAntigravity() => CopyToClipboard(AntigravityCommand);

        [RelayCommand]
        public void CopyClaudeJson() => CopyToClipboard(ClaudeDesktopJson);

        /// <summary>Cursor has no command for this, only its file.</summary>
        [RelayCommand]
        public void ConnectCursor()
        {
            try
            {
                if (ShimPath is null)
                {
                    Notify(NotificationKind.Error, L("Str_TitleConnectAi"), L("Str_ValShimNotFound"));
                    return;
                }

                CursorConfig.Connect(_cursorConfig, ShimPath);
                Notify(NotificationKind.Success, L("Str_TitleConnectAi"), L("Str_MsgCursorConnected"));
            }
            catch (System.Text.Json.JsonException)
            {
                Notify(NotificationKind.Error, L("Str_TitleConnectAi"), L("Str_MsgCursorUnreadable", _cursorConfig));
            }
            catch (Exception ex)
            {
                Notify(NotificationKind.Error, L("Str_TitleConnectAi"), ex.Message);
            }
        }

        private void CopyToClipboard(string text)
        {
            try
            {
                _setClipboard(text);
                Notify(NotificationKind.Success, L("Str_TitleConnectAi"), IsShimAvailable ? L("Str_MsgCopied") : L("Str_MsgCopiedNoShim"));
            }
            catch (Exception ex)
            {
                Notify(NotificationKind.Error, L("Str_TitleConnectAi"), ex.Message);
            }
        }

        private static void DefaultSetClipboard(string text) => Clipboard.SetText(text);

        // ---------------------------------------------------------------- polling (never blocks the UI thread)

        /// <summary>
        /// Called by the shell timer (1 s tick): every 3rd tick re-lists Revit; every 30th checks the installed Revit.exe files and
        /// their Bridge manifests, and re-reads the installed versions (an audited revit_list_installed call) only when one
        /// appeared or disappeared.
        /// </summary>
        public void OnPollTick()
        {
            _pollCount++;
            Grants.Tick();
            Approvals?.Tick();
            if (_pollCount % 3 == 0)
            {
                _ = RefreshAsync();
            }

            if (_pollCount % InstalledRefreshEveryNthTick == 0)
            {
                _ = RefreshInstalledIfChangedAsync();
            }
        }

        private async Task RefreshInstalledIfChangedAsync()
        {
            var paths = _manifestPaths;
            var (manifests, exes) = await Task.Run(() => (ManifestFingerprint(paths), ExeFingerprint())).ConfigureAwait(true);
            if (!string.Equals(manifests, _manifestFingerprint, StringComparison.Ordinal) || !string.Equals(exes, _exeFingerprint, StringComparison.Ordinal))
            {
                await RefreshInstalledAsync().ConfigureAwait(true);
            }
        }

        private string ExeFingerprint()
        {
            try
            {
                return string.Join("|", _discoverExes());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return _exeFingerprint; // unreadable registry: keep what was found
            }
        }

        private static string ManifestFingerprint(IEnumerable<string> manifests) =>
            string.Concat(manifests.Select(m => File.Exists(m) ? '1' : '0'));

        public async Task InitializeAsync()
        {
            await RenewBridgesAsync().ConfigureAwait(true);
            await RefreshInstalledAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }

        /// <summary>Lists Revit processes on a background thread (read-only, no message is sent to Revit) and applies the result.</summary>
        public async Task RefreshAsync()
        {
            if (Interlocked.Exchange(ref _refreshing, 1) == 1)
            {
                return;
            }

            try
            {
                var snapshot = await Task.Run(() =>
                {
                    var list = _listInstances();
                    return list.Select(i => RevitInstanceItem.From(i, SafeParity(i.Pid))).OrderBy(i => i.Pid).ToList();
                }).ConfigureAwait(true);

                ApplyInstances(snapshot);
                ActiveSessions = _listener.ActiveSessions;
                OnPropertyChanged(nameof(PipeFullName));
                UpdateLocalizedTexts();
                Refreshed?.Invoke();
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("WARN", "Revit List Failed", ex.Message);
            }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
            }
        }

        private bool SafeParity(int pid)
        {
            try
            {
                return _uacParity(pid);
            }
            catch
            {
                return true;
            }
        }

        private static bool DefaultUacParity(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return DesktopPreflight.CheckElevationParity(process);
            }
            catch
            {
                return true;
            }
        }

        private void ApplyInstances(IReadOnlyList<RevitInstanceItem> snapshot)
        {
            Grants.Update(snapshot);
            var current = string.Join(";", RevitInstances.Select(i => i.Signature));
            var next = string.Join(";", snapshot.Select(i => i.Signature));
            if (current == next)
            {
                return;
            }

            RevitInstances = new ObservableCollection<RevitInstanceItem>(snapshot);
        }

        partial void OnAreBridgeToolsAvailableChanged(bool value) => UpdateLocalizedTexts();

        // ---------------------------------------------------------------- installed versions + Bridge

        /// <summary>Reads installed Revit versions through the revit_list_installed tool (off the UI thread).</summary>
        public async Task RefreshInstalledAsync()
        {
            AreBridgeToolsAvailable = _tools.TryGet(BridgeInstallTool, out _) && _tools.TryGet(BridgeUninstallTool, out _);

            if (!_tools.TryGet("revit_list_installed", out _))
            {
                return;
            }

            try
            {
                var result = await Task.Run(() => CallToolAsync("revit_list_installed", new { })).ConfigureAwait(true);
                if (result.IsError || result.Structured is not { } json || !json.TryGetProperty("installs", out var installs))
                {
                    return;
                }

                var bridges = _bridgeInstaller is { } installer
                    ? (await Task.Run(installer.States).ConfigureAwait(true)).ToDictionary(b => b.Year)
                    : new Dictionary<int, BridgeState>();
                var items = new List<InstalledRevitItem>();
                var manifests = new List<string>();
                var fingerprint = new System.Text.StringBuilder();
                foreach (var e in installs.EnumerateArray())
                {
                    if (e.TryGetProperty("user_addins_dir", out var dir) && dir.ValueKind == JsonValueKind.String && dir.GetString() is { Length: > 0 } addins)
                    {
                        // Same check as the tool's bridge_manifest_installed, so the poll compares like with like.
                        manifests.Add(Path.Combine(addins, RevitProcessService.BridgeManifestName));
                        fingerprint.Append(e.TryGetProperty("bridge_manifest_installed", out var mi) && mi.ValueKind == JsonValueKind.True ? '1' : '0');
                    }

                    if (e.TryGetProperty("year", out var y) && y.TryGetInt32(out var year))
                    {
                        var bridge = bridges.GetValueOrDefault(year);
                        items.Add(new InstalledRevitItem
                        {
                            Year = year,
                            ExePath = e.TryGetProperty("exe_path", out var p) ? p.GetString() ?? string.Empty : string.Empty,
                            BridgeInstalled = e.TryGetProperty("bridge_manifest_installed", out var b) && b.ValueKind == JsonValueKind.True,
                            BridgeVersion = bridge?.Version,
                            BridgeOutdated = bridge is { Installed: true, UpToDate: false },
                        });
                    }
                }

                _manifestFingerprint = fingerprint.ToString();
                _manifestPaths = manifests.ToArray();
                _exeFingerprint = await Task.Run(ExeFingerprint).ConfigureAwait(true);

                items.Sort((a, b) => b.Year.CompareTo(a.Year));
                _found = items;
                ApplyRevitList();
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("WARN", "Revit List Installed Failed", ex.Message);
            }
        }

        /// <summary>Splits what was found into the owner's list and the rest.</summary>
        private void ApplyRevitList()
        {
            var hidden = _revitList.Load().Hidden.ToHashSet();
            int? selectedYear = SelectedInstalled?.Year;
            InstalledVersions = new ObservableCollection<InstalledRevitItem>(_found.Where(i => !hidden.Contains(i.Year)));
            HiddenVersions = new ObservableCollection<InstalledRevitItem>(_found.Where(i => hidden.Contains(i.Year)));
            SelectedInstalled = InstalledVersions.FirstOrDefault(i => i.Year == selectedYear) ?? InstalledVersions.FirstOrDefault();
        }

        /// <summary>Takes a release off the list. Revit and its Bridge stay installed.</summary>
        [RelayCommand]
        public void HideVersion(InstalledRevitItem? item) => EditRevitList(item, _revitList.Hide, "Str_MsgRevitHidden");

        [RelayCommand]
        public void ShowVersion(InstalledRevitItem? item) => EditRevitList(item, _revitList.Show, "Str_MsgRevitShown");

        private void EditRevitList(InstalledRevitItem? item, Action<int> edit, string messageKey)
        {
            if (item is null)
            {
                return;
            }

            try
            {
                edit(item.Year);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notify(NotificationKind.Error, L("Str_TitleRevit"), ex.Message);
                return;
            }

            ApplyRevitList();
            _auditLogService.AddLog("CONFIG", "Revit List", L(messageKey, item.Year));
            Notify(NotificationKind.Success, L("Str_TitleRevit"), L(messageKey, item.Year));
        }

        /// <summary>Points at a Revit.exe in an unusual folder; its year is read from the file.</summary>
        [RelayCommand]
        public async Task PickRevitExeAsync()
        {
            if (_pickExe() is not { Length: > 0 } path)
            {
                return;
            }

            int? year;
            try
            {
                year = _revitList.AddExecutable(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notify(NotificationKind.Error, L("Str_TitleRevit"), ex.Message);
                return;
            }

            if (year is null)
            {
                Notify(NotificationKind.Warning, L("Str_TitleRevit"), L("Str_MsgNotRevitExe"));
                return;
            }

            await RefreshInstalledAsync().ConfigureAwait(true);
            Notify(NotificationKind.Success, L("Str_TitleRevit"), L("Str_MsgRevitShown", year));
        }

        private string? DefaultPickExe()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = L("Str_BtnPickRevitExe"),
                Filter = "Revit.exe|Revit.exe",
                CheckFileExists = true,
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        private bool CanBridge(InstalledRevitItem? item) =>
            AreBridgeToolsAvailable && !IsBridgeBusy && (item ?? SelectedInstalled) is { SupportsBridge: true };

        [RelayCommand(CanExecute = nameof(CanBridge))]
        public Task InstallBridgeAsync(InstalledRevitItem? item) => RunBridgeAsync(item, BridgeInstallTool, "Str_MsgBridgeInstalled");

        [RelayCommand(CanExecute = nameof(CanBridge))]
        public Task UninstallBridgeAsync(InstalledRevitItem? item) => RunBridgeAsync(item, BridgeUninstallTool, "Str_MsgBridgeRemoved");

        private async Task RunBridgeAsync(InstalledRevitItem? item, string tool, string successKey)
        {
            if (!_tools.TryGet(tool, out _))
            {
                Notify(NotificationKind.Warning, L("Str_TitleBridge"), L("Str_Tooltip_BridgeUnavailable"));
                return;
            }

            if ((item ?? SelectedInstalled) is not { } installed)
            {
                Notify(NotificationKind.Warning, L("Str_TitleBridge"), L("Str_MsgSelectYear"));
                return;
            }

            IsBridgeBusy = true;
            try
            {
                // The owner pressing the button acts directly: no agent session, no approval prompt. The installer is
                // called here, never through the tool registry (whose bridge tools ask the owner first).
                var (failure, result) = _bridgeInstaller is { } installer
                    ? (await Task.Run(() => RunInstallerDirect(installer, tool, installed.Year)).ConfigureAwait(true), (ToolResult?)null)
                    : (null, await CallToolAsync(tool, new { years = new[] { installed.Year } }).ConfigureAwait(true));
                failure ??= result is { IsError: true } r ? Describe(r) : null;
                if (failure is not null)
                {
                    Notify(NotificationKind.Error, L("Str_TitleBridge"), L("Str_MsgToolFailed", tool, failure));
                }
                else
                {
                    Notify(NotificationKind.Success, L("Str_TitleBridge"), L(successKey, installed.Year));
                }
            }
            finally
            {
                IsBridgeBusy = false;
            }

            await RefreshInstalledAsync().ConfigureAwait(true);
        }

        /// <summary>
        /// An update of RevitAgent brings newer Bridges along. They replace the ones that RevitAgent installed before, without asking:
        /// the owner approved the Bridge when it was installed. Revit loads them at its next start.
        /// </summary>
        private async Task RenewBridgesAsync()
        {
            if (_bridgeInstaller is not { } installer)
            {
                return;
            }

            try
            {
                var renewed = await Task.Run(() => installer.RenewFrom(Path.Combine(_baseDirectory ?? AppContext.BaseDirectory, "bridge"))).ConfigureAwait(true);
                foreach (var bridge in renewed)
                {
                    AuditBridge(BridgeInstallTool, bridge.Year, bridge.Problem, 0, "renewed after an update of RevitAgent", UpdateSessionId);
                    if (bridge.Problem is not null)
                    {
                        Notify(NotificationKind.Warning, L("Str_TitleBridge"), L("Str_MsgBridgeNotRenewed", bridge.Year, bridge.Problem));
                    }
                }

                if (renewed.Where(b => b.Problem is null).Select(b => b.Year).ToArray() is { Length: > 0 } years)
                {
                    Notify(NotificationKind.Info, L("Str_TitleBridge"), L("Str_MsgBridgeRenewed", string.Join(", ", years)));
                }
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Bridge Renewal Failed", ex.Message);
            }
        }

        /// <summary>Runs the installer for one year on the owner's behalf; returns a failure text or null. Audited as session "dashboard".</summary>
        private string? RunInstallerDirect(BridgeInstaller installer, string tool, int year)
        {
            var sw = Stopwatch.StartNew();
            string? failure = null;
            try
            {
                var years = new[] { year };
                var results = tool == BridgeUninstallTool ? installer.Uninstall(years) : installer.Install(years);
                var bad = results.OfType<Dictionary<string, object?>>().FirstOrDefault(d => d.TryGetValue("ok", out var ok) && ok is not true);
                if (bad is not null)
                {
                    failure = Str(GatewayJson.ToElement(bad["error"]), "message");
                }
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }

            AuditBridge(tool, year, failure, (long)sw.Elapsed.TotalMilliseconds, "owner action (dashboard button)");
            return failure;
        }

        private void AuditBridge(string tool, int year, string? failure, long milliseconds, string why, string session = SessionId) =>
            _gatewayAudit?.Record(new AuditEntry(
                DateTimeOffset.Now,
                Guid.NewGuid().ToString("N")[..12],
                session,
                tool,
                ToolPermission.Admin.ToString(),
                "{\"years\":[" + year.ToString(CultureInfo.InvariantCulture) + "]}",
                failure is null,
                failure is null ? null : "DEPENDENCY_FAILED",
                milliseconds,
                Note: failure is null ? why : why + ": " + failure));

        // ---------------------------------------------------------------- launch / close / dialogs / capture

        private bool CanLaunch() => !IsLaunching && SelectedInstalled is not null;

        /// <summary>Start a NEW Revit of the selected year (revit_launch). Long running: shows a busy state.</summary>
        [RelayCommand(CanExecute = nameof(CanLaunch))]
        public async Task LaunchRevitAsync()
        {
            if (SelectedInstalled is not { } installed)
            {
                Notify(NotificationKind.Warning, L("Str_TitleRevit"), L("Str_MsgSelectYear"));
                return;
            }

            LaunchingYear = installed.Year;
            IsLaunching = true;
            Refreshed?.Invoke(); // the status sentence says so at once
            try
            {
                var result = await CallToolAsync("revit_launch", new { year = installed.Year }).ConfigureAwait(true);
                if (result.IsError)
                {
                    Notify(NotificationKind.Error, L("Str_TitleRevit"), L("Str_MsgToolFailed", "revit_launch", Describe(result)));
                }
                else
                {
                    var pid = GetInt(result, "pid");
                    var ready = result.Structured is { } s && s.TryGetProperty("ready", out var r) && r.ValueKind == JsonValueKind.True;
                    if (ready)
                    {
                        Notify(NotificationKind.Success, L("Str_TitleRevit"), L("Str_MsgLaunched", installed.Year, pid?.ToString(CultureInfo.InvariantCulture) ?? "?"));
                    }
                    else
                    {
                        Notify(NotificationKind.Warning, L("Str_TitleRevit"), L("Str_MsgLaunchNotReady", Describe(result)));
                    }
                }
            }
            finally
            {
                IsLaunching = false;
                LaunchingYear = null;
            }

            await RefreshAsync().ConfigureAwait(true);
        }

        private static bool CanActOn(RevitInstanceItem? item) => item is not null;

        private static bool CanClose(RevitInstanceItem? item) => item is { LaunchedByGateway: true };

        /// <summary>Screenshot of one Revit's main window into <see cref="ScreenshotPreview"/> and the captures folder.</summary>
        [RelayCommand(CanExecute = nameof(CanActOn))]
        public async Task CaptureScreenshotAsync(RevitInstanceItem? item)
        {
            HasScreenshot = false;
            if (item is null)
            {
                return;
            }

            if (item.MainWindow == IntPtr.Zero)
            {
                Notify(NotificationKind.Warning, L("Str_TitleRevit"), L("Str_MsgNoMainWindow", item.Pid));
                return;
            }

            try
            {
                var hwnd = item.MainWindow;
                var path = Path.Combine(_paths.CapturesDir, $"dashboard_revit{item.Pid}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                var png = await Task.Run(() =>
                {
                    var bytes = _capture(hwnd);
                    if (bytes is not null)
                    {
                        File.WriteAllBytes(path, bytes);
                    }

                    return bytes;
                }).ConfigureAwait(true);

                if (png is null)
                {
                    Notify(NotificationKind.Warning, L("Str_TitleRevit"), L("Str_MsgCaptureFailed"));
                    return;
                }

                ScreenshotPreview = LoadPreview(png);
                ScreenshotOf = item;
                HasScreenshot = true;
                _auditLogService.AddLog("CAPTURE", "Screenshot", $"Revit pid {item.Pid} → {path}");
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Screenshot Failed", ex.Message);
                Notify(NotificationKind.Error, L("Str_TitleRevit"), ex.Message);
            }
        }

        private static BitmapImage LoadPreview(byte[] png)
        {
            var bitmap = new BitmapImage();
            using var ms = new MemoryStream(png);
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>Closes a Revit the gateway launched. Foreign (user-owned) Revit instances are never closed from here.</summary>
        [RelayCommand(CanExecute = nameof(CanClose))]
        public async Task CloseRevitAsync(RevitInstanceItem? item)
        {
            if (item is not { LaunchedByGateway: true })
            {
                return;
            }

            var result = await CallToolAsync("revit_close", new { pid = item.Pid }).ConfigureAwait(true);
            if (result.IsError)
            {
                Notify(NotificationKind.Warning, L("Str_TitleRevit"), L("Str_MsgToolFailed", "revit_close", Describe(result)));
            }
            else
            {
                Notify(NotificationKind.Success, L("Str_TitleRevit"), L("Str_MsgClosed", item.Pid));
            }

            await RefreshAsync().ConfigureAwait(true);
        }

        // ---------------------------------------------------------------- gateway toggle

        /// <summary>The owner closed the gate, in this run or an earlier one: nothing but the owner's button opens it.</summary>
        public bool IsGateClosedByOwner => _configService.CurrentConfig.GateClosed;

        /// <summary>The owner's button of the AI gate. Its state is saved, so that a closed gate is still closed after a restart.</summary>
        [RelayCommand]
        public async Task ToggleServerAsync()
        {
            if (IsServerRunning)
            {
                RememberGate(closed: true); // first: closing waits up to 5 s for the running sessions
                await _ipcService.StopServerAsync();
            }
            else
            {
                string pipeName = _configService.CurrentConfig.IpcPipeName ?? HostInstance.PipeName;
                await _ipcService.StartServerAsync(pipeName);
                RememberGate(closed: false);
            }
        }

        private void RememberGate(bool closed)
        {
            try
            {
                var config = _configService.CurrentConfig;
                config.GateClosed = closed;
                _configService.SaveConfig(config);
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Save Gate Failed", ex.Message);
                Notify(NotificationKind.Error, L("Str_MsgSettingsNotSaved"), L(closed ? "Str_MsgGateMayOpen" : "Str_MsgGateMayClose"));
            }
        }

        // ---------------------------------------------------------------- helpers

        private enum NotificationKind { Info, Success, Warning, Error }

        private void Notify(NotificationKind kind, string title, string message)
        {
            switch (kind)
            {
                case NotificationKind.Success: _notificationService?.ShowSuccess(title, message); break;
                case NotificationKind.Warning: _notificationService?.ShowWarning(title, message); break;
                case NotificationKind.Error: _notificationService?.ShowError(title, message); break;
                default: _notificationService?.ShowInfo(title, message); break;
            }
        }

        private async Task<ToolResult> CallToolAsync(string tool, object args)
        {
            var json = JsonSerializer.SerializeToElement(args);
            return await _tools.InvokeAsync(tool, json, SessionId, CancellationToken.None).ConfigureAwait(false);
        }

        private static string Describe(ToolResult result)
        {
            if (result.Structured is { } s)
            {
                var message = Str(s, "message");
                var code = Str(s, "code");
                var next = Str(s, "next_step");
                var reason = Str(s, "reason");
                var text = string.Join(" ", new[] { code, message, reason, next }.Where(t => t.Length > 0));
                if (text.Length > 0)
                {
                    return text;
                }
            }

            return result.ErrorCode ?? "error";
        }

        private static int? GetInt(ToolResult result, string name) =>
            result.Structured is { } s && s.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;

        private static string Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
    }
}
