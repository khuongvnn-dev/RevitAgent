namespace RevitAgent.Host.ViewModels;

using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RevitAgent.Core;
using RevitAgent.Host.Services;

/// <summary>The About box: version and updates, Bridge, who made this, where to ask, license.</summary>
public sealed partial class AboutViewModel : ObservableObject
{
    public const string Author = "khuongvnn-dev";
    public const string AuthorUrl = "https://github.com/" + Author;
    public const string IssuesUrl = AppUpdateService.RepoUrl + "/issues";
    public const string LicenseUrl = AppUpdateService.RepoUrl + "/blob/main/LICENSE";
    public const string ThirdPartyUrl = AppUpdateService.RepoUrl + "/blob/main/THIRD-PARTY-NOTICES.md";

    private readonly AppUpdateService _updates;
    private readonly IEncryptedConfigService _config;
    private readonly IAuditLogService _log;
    private readonly ILocalizationService _localization;
    private readonly DashboardViewModel _dashboard;
    private readonly ScenarioRunnerViewModel _scenarios;
    private readonly Action<string> _open;
    private readonly Action _shutdown;
    private bool _scenarioRuns;

    /// <summary>Applies and saves at once, like theme and language.</summary>
    [ObservableProperty]
    private bool _earlyAccess;

    public AboutViewModel(
        AppUpdateService updates,
        IEncryptedConfigService config,
        IAuditLogService log,
        ILocalizationService localization,
        DashboardViewModel dashboard,
        ScenarioRunnerViewModel scenarios,
        Action<string>? open = null,
        Action? shutdown = null)
    {
        _updates = updates;
        _config = config;
        _log = log;
        _localization = localization;
        _dashboard = dashboard;
        _scenarios = scenarios;
        _open = open ?? (url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose());
        _shutdown = shutdown ?? (() => Application.Current.Shutdown());
        _earlyAccess = config.CurrentConfig.EarlyAccess;

        _updates.StatusChanged += Refresh;
        _localization.LanguageChanged += _ => Refresh();
        _dashboard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DashboardViewModel.InstalledVersions))
            {
                Refresh();
            }
        };
    }

    public static string Version => ProgramInfo.Readable(ProgramInfo.Version);

    public static string RepoText => AppUpdateService.RepoUrl["https://".Length..];

    public bool HasUpdate => _updates.Status.State == UpdateState.Ready;

    public bool CanCheck => _updates.Status.State is UpdateState.UpToDate or UpdateState.Failed;

    public string UpdateText
    {
        get
        {
            var status = _updates.Status;
            return status.State switch
            {
                UpdateState.Checking => L("Str_UpdChecking"),
                UpdateState.Downloading => L("Str_UpdDownloadingFmt", ProgramInfo.Readable(status.Version!)),
                UpdateState.UpToDate when _updates.IsEarlyRelease && !EarlyAccess => L("Str_UpdStaysPre"),
                UpdateState.UpToDate => L("Str_UpdLatestFmt", status.At!.Value.ToString("HH:mm", CultureInfo.InvariantCulture)),
                UpdateState.Ready => L("Str_UpdReadyFmt", ProgramInfo.Readable(status.Version!)),
                UpdateState.Failed => L("Str_UpdFailed"),
                _ => L("Str_UpdNotInstalled"),
            };
        }
    }

    public string BridgeText
    {
        get
        {
            var bridges = _dashboard.InstalledVersions.Where(v => v.BridgeVersion is not null).Select(v => $"Revit {v.Year}: {ProgramInfo.Readable(v.BridgeVersion!)}").ToArray();
            return bridges.Length > 0 ? string.Join(Environment.NewLine, bridges) : L("Str_AboutNoBridge");
        }
    }

    public string BridgeNote => L(_dashboard.InstalledVersions.Any(v => v.BridgeOutdated) ? "Str_AboutBridgeOutdated" : "Str_AboutBridgeNote");

    private void Refresh()
    {
        OnPropertyChanged(string.Empty); // every text here can have changed
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnEarlyAccessChanged(bool value)
    {
        try
        {
            var config = _config.CurrentConfig;
            config.EarlyAccess = value;
            _config.SaveConfig(config);
            _log.AddLog("CONFIG", "Pre Versions", value ? "On" : "Off");
        }
        catch (Exception ex)
        {
            _log.AddLog("ERROR", "Save Pre Versions Failed", ex.Message);
        }

        _ = _updates.CheckAsync(value);
    }

    [RelayCommand]
    private Task CheckAsync() => _updates.CheckAsync(EarlyAccess);

    /// <summary>1 s tick: a scenario that an AI runs starts and ends without telling this box.</summary>
    public void OnTick()
    {
        if (_scenarios.IsAnyRunning != _scenarioRuns)
        {
            _scenarioRuns = !_scenarioRuns;
            InstallCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanInstall() => HasUpdate && !_scenarios.IsAnyRunning;

    /// <summary>Closes the dashboard; on its way out it starts the updater, which opens the new version.</summary>
    [RelayCommand(CanExecute = nameof(CanInstall))]
    private void Install()
    {
        _updates.RestartAfterUpdate = true;
        _shutdown();
    }

    [RelayCommand]
    private void OpenLink(string url)
    {
        try
        {
            _open(url);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _log.AddLog("ERROR", "Open Link", ex.Message); // no web browser
        }
    }

    private string L(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, _localization.GetString(key), args);
}
