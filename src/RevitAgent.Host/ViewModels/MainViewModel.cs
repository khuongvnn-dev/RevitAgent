namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.ObjectModel;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core.Audit;
    using RevitAgent.Core.Mcp;
    using RevitAgent.Host.Models;
    using RevitAgent.Host.Services;

    /// <summary>The four pages of the dashboard.</summary>
    public enum AppPage
    {
        Now,
        Runs,
        Log,
        Settings,
    }

    /// <summary>The box or drawer on top of the page; only one at a time.</summary>
    public enum OverlayKind
    {
        None,
        Connect,
        Screenshot,
        RunScenarios,
        Schedule,
        AddRevit,
        AutoLevel,
        Addin,
        Report,
        About,
    }

    /// <summary>The shell: which page and which box is open, the 1 s tick, and starting the gateway.</summary>
    public partial class MainViewModel : ObservableObject
    {
        private readonly IHostIpcService _ipcService;
        private readonly IAuditLogService _auditLogService;

        [ObservableProperty]
        private AppPage _page = AppPage.Now;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasOverlay))]
        private OverlayKind _overlay = OverlayKind.None;

        public MainViewModel(
            DashboardViewModel dashboard,
            NowViewModel now,
            SafetyLevelViewModel level,
            SettingsViewModel settings,
            ActivityLogViewModel log,
            RunHistoryViewModel runs,
            ScenarioRunnerViewModel scenarios,
            AddinAllowlistViewModel addins,
            ReportViewModel report,
            AboutViewModel about,
            IHostIpcService ipcService,
            IAuditLogService auditLogService,
            INotificationService notifications)
        {
            Dashboard = dashboard ?? throw new ArgumentNullException(nameof(dashboard));
            Now = now ?? throw new ArgumentNullException(nameof(now));
            Level = level ?? throw new ArgumentNullException(nameof(level));
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            Log = log ?? throw new ArgumentNullException(nameof(log));
            Runs = runs ?? throw new ArgumentNullException(nameof(runs));
            Scenarios = scenarios ?? throw new ArgumentNullException(nameof(scenarios));
            Addins = addins ?? throw new ArgumentNullException(nameof(addins));
            Report = report ?? throw new ArgumentNullException(nameof(report));
            About = about ?? throw new ArgumentNullException(nameof(about));
            Notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
            _ipcService = ipcService ?? throw new ArgumentNullException(nameof(ipcService));
            _auditLogService = auditLogService ?? throw new ArgumentNullException(nameof(auditLogService));

            Scenarios.RunStarted += CloseOverlay;
            Scenarios.ScheduleSaved += CloseOverlay;
            Addins.Saved += CloseOverlay;
            Level.SwitchedOn += CloseOverlay;
            Settings.PipeNameChanged += name => _ = RestartGatewayAsync(name);
            Dashboard.Grants.Changed += (row, granted) => _auditLogService.AddLog("GRANT", granted ? "Granted" : "Revoked", row.Label);
        }

        public DashboardViewModel Dashboard { get; }

        public NowViewModel Now { get; }

        /// <summary>Level Safe or Auto.</summary>
        public SafetyLevelViewModel Level { get; }

        public SettingsViewModel Settings { get; }

        public ActivityLogViewModel Log { get; }

        public RunHistoryViewModel Runs { get; }

        public ScenarioRunnerViewModel Scenarios { get; }

        public AddinAllowlistViewModel Addins { get; }

        public ReportViewModel Report { get; }

        public AboutViewModel About { get; }

        public INotificationService Notifications { get; }

        public ObservableCollection<NotificationItem> Toasts => Notifications.ActiveToasts;

        public bool HasOverlay => Overlay != OverlayKind.None;

        [RelayCommand]
        private void DismissToast(NotificationItem? item)
        {
            if (item is not null)
            {
                Notifications.DismissToast(item);
            }
        }

        /// <summary>The button of a toast (Undo) works once.</summary>
        [RelayCommand]
        private void UseToast(NotificationItem? item)
        {
            item?.ActionCommand?.Execute(null);
            DismissToast(item);
        }

        // ---------------------------------------------------------------- pages and boxes

        [RelayCommand]
        private void OpenOverlay(OverlayKind overlay)
        {
            switch (overlay)
            {
                case OverlayKind.RunScenarios:
                    Scenarios.RefreshLibrary();
                    break;
                case OverlayKind.Schedule:
                    Scenarios.RefreshLibrary();
                    Scenarios.LoadSchedule();
                    Scenarios.UseYears(Dashboard.InstalledVersions.Select(v => v.Year).ToArray());
                    break;
                case OverlayKind.Report:
                    _ = Report.OpenAsync();
                    break;
            }

            Overlay = overlay;
        }

        [RelayCommand]
        private void CloseOverlay() => Overlay = OverlayKind.None;

        /// <summary>Captures one Revit and shows the picture.</summary>
        [RelayCommand]
        private async Task ShowScreenAsync(RevitInstanceItem? item)
        {
            await Dashboard.CaptureScreenshotAsync(item).ConfigureAwait(true);
            if (Dashboard.HasScreenshot)
            {
                Overlay = OverlayKind.Screenshot;
            }
        }

        /// <summary>Opens the add-in drawer, filled with <paramref name="row"/> or empty for a new one.</summary>
        [RelayCommand]
        private void EditAddin(AddinAllowlistRow? row)
        {
            Addins.ClearForm();
            Addins.Edit(row);
            Overlay = OverlayKind.Addin;
        }

        // ---------------------------------------------------------------- start and tick

        public async Task InitializeAsync()
        {
            _auditLogService.AddLog("SYSTEM", "Dashboard Started", "RevitAgent Host Dashboard (gateway v2) is ready.");
            OnTick();
            await Log.LoadHistoryAsync();
            await Dashboard.InitializeAsync();
            Scenarios.UseYears(Dashboard.InstalledVersions.Select(v => v.Year).ToArray());

            try
            {
                if (!Dashboard.IsGateClosedByOwner)
                {
                    await _ipcService.StartServerAsync(PipeName(Settings.IpcPipeName));
                }
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "AutoStart IPC Failed", ex.Message);
            }

            Now.Update();
        }

        private static string PipeName(string? name) => string.IsNullOrWhiteSpace(name) ? HostInstance.PipeName : name;

        private async Task RestartGatewayAsync(string pipeName)
        {
            if (!_ipcService.IsRunning)
            {
                return; // the new name is used when the owner opens the gateway
            }

            try
            {
                await _ipcService.StopServerAsync().ConfigureAwait(true);
                await _ipcService.StartServerAsync(PipeName(pipeName)).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _auditLogService.AddLog("ERROR", "Restart IPC Failed", ex.Message);
            }
        }

        public void OnTick()
        {
            Dashboard.OnPollTick();
            Scenarios.OnTick();
            Now.RunningScenario = Scenarios.IsRunning ? Scenarios.CurrentScenario : null;
            Now.OnTick();
            Level.OnTick();
            About.OnTick();
            if (Page == AppPage.Runs)
            {
                _ = Runs.RefreshIfChangedAsync();
            }
        }

        partial void OnPageChanged(AppPage value)
        {
            if (value == AppPage.Runs)
            {
                _ = Runs.RefreshIfChangedAsync();
            }
        }
    }
}
