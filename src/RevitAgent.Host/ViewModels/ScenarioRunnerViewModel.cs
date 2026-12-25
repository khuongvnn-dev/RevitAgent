using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RevitAgent.Core.Machine;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Schedule;
using RevitAgent.Host.Models;
using RevitAgent.Host.Services;

namespace RevitAgent.Host.ViewModels;

/// <summary>Running scenarios by hand (drawer + live row) and the overnight schedule (drawer + one line on the Runs page).</summary>
public partial class ScenarioRunnerViewModel : ObservableObject
{
    private const string DefaultTime = "22:00";

    private readonly ScenarioLibraryService _libraryService;
    private readonly ScenarioBatchRunner _batchRunner;
    private readonly ScheduleService _scheduleService;
    private readonly MachineReadiness _machineReadiness;
    private readonly ILocalizationService _localization;
    private readonly IAuditLogService? _auditLogService;
    private readonly INotificationService? _notifications;
    private readonly ActivityTracker? _activity;
    private readonly ActivityText _text;
    private int? _defaultYear;
    private long _startedAt;
    private int _index;
    private int _total;

    public ObservableCollection<ScenarioItemViewModel> Scenarios { get; } = new();

    [ObservableProperty]
    private bool _hasScenarios;

    [ObservableProperty]
    private string _libraryDir = string.Empty;

    /// <summary>A run started here or by the schedule is going on.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunBatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(RunAnywayCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isStopping;

    [ObservableProperty]
    private string _currentScenario = string.Empty;

    /// <summary>"2 of 3, 01:25, opened a view".</summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>The finished part of several scenarios. One alone has no bar: nobody knows how far it is.</summary>
    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _hasSeveral;

    /// <summary>"Run 2 scenarios".</summary>
    [ObservableProperty]
    private string _runButtonText = string.Empty;

    /// <summary>What the machine check found; the drawer shows it with "Run anyway".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReadinessProblems))]
    private IReadOnlyList<string> _readinessProblems = Array.Empty<string>();

    public bool HasReadinessProblems => ReadinessProblems.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunBatchCommand))]
    private bool _isChecking;

    // The saved schedule, for the line on the page
    [ObservableProperty]
    private bool _isScheduleOn;

    [ObservableProperty]
    private string _scheduleSummary = string.Empty;

    // The schedule drawer
    [ObservableProperty]
    private bool _scheduleEnabled;

    [ObservableProperty]
    private string _scheduleTime = DefaultTime;

    [ObservableProperty]
    private bool _dayMon = true;

    [ObservableProperty]
    private bool _dayTue = true;

    [ObservableProperty]
    private bool _dayWed = true;

    [ObservableProperty]
    private bool _dayThu = true;

    [ObservableProperty]
    private bool _dayFri = true;

    [ObservableProperty]
    private bool _daySat;

    [ObservableProperty]
    private bool _daySun;

    [ObservableProperty]
    private int _scheduleRevitYear;

    /// <summary>Why the schedule cannot be saved, or empty.</summary>
    [ObservableProperty]
    private string _scheduleProblem = string.Empty;

    /// <summary>A run began: the drawer can close.</summary>
    public event Action? RunStarted;

    /// <summary>The schedule was saved: the drawer can close.</summary>
    public event Action? ScheduleSaved;

    public ScenarioRunnerViewModel(
        ScenarioLibraryService libraryService,
        ScenarioBatchRunner batchRunner,
        ScheduleService scheduleService,
        MachineReadiness machineReadiness,
        ILocalizationService localization,
        IAuditLogService? auditLogService = null,
        INotificationService? notifications = null,
        ActivityTracker? activity = null)
    {
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
        _batchRunner = batchRunner ?? throw new ArgumentNullException(nameof(batchRunner));
        _scheduleService = scheduleService ?? throw new ArgumentNullException(nameof(scheduleService));
        _machineReadiness = machineReadiness ?? throw new ArgumentNullException(nameof(machineReadiness));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
        _auditLogService = auditLogService;
        _notifications = notifications;
        _activity = activity;
        _text = new ActivityText(_localization);

        _batchRunner.Progress += OnBatchProgress;
        _localization.LanguageChanged += _ => RefreshLibrary();

        RefreshLibrary();
        LoadSchedule();
    }

    /// <summary>The owner's Revit list: a schedule can only name one of these, and the first is used when it names another.</summary>
    public void UseYears(IReadOnlyList<int> years)
    {
        _defaultYear = years.Count > 0 ? years[0] : null;
        if (years.Count > 0 && !years.Contains(ScheduleRevitYear))
        {
            ScheduleRevitYear = years[0];
        }
    }

    /// <summary>Reads the scenario folder again and keeps what is ticked.</summary>
    public void RefreshLibrary()
    {
        LibraryDir = _libraryService.LibraryDir;
        var selected = Ticked(s => s.IsSelected).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scheduled = _scheduleService.GetConfig().Scenarios.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in Scenarios)
        {
            old.PropertyChanged -= OnScenarioChanged;
        }

        Scenarios.Clear();
        foreach (var item in _libraryService.ListScenarios())
        {
            var row = new ScenarioItemViewModel(item, LastResult(item)) { IsSelected = selected.Contains(item.Directory), IsScheduled = scheduled.Contains(item.Directory) };
            row.PropertyChanged += OnScenarioChanged;
            Scenarios.Add(row);
        }

        HasScenarios = Scenarios.Count > 0;
        UpdateRunButton();
        UpdateSummary();
    }

    private string LastResult(ScenarioLibraryItem item) => string.IsNullOrWhiteSpace(item.LastVerdict)
        ? _localization.GetString("Str_NeverRun")
        : L("Str_LastResultFmt", RunText.Verdict(_localization, item.LastStopped ? "STOPPED" : item.LastVerdict), item.LastRunTime is { } at ? RunText.When(_localization, at, DateTime.Today) : string.Empty).TrimEnd(',', ' ');

    private IEnumerable<string> Ticked(Func<ScenarioItemViewModel, bool> which) => Scenarios.Where(which).Select(s => s.Directory);

    private void OnScenarioChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScenarioItemViewModel.IsSelected))
        {
            ReadinessProblems = Array.Empty<string>();
            UpdateRunButton();
        }
        else if (e.PropertyName == nameof(ScenarioItemViewModel.IsScheduled))
        {
            ScheduleProblem = string.Empty;
        }
    }

    private void UpdateRunButton()
    {
        var count = Ticked(s => s.IsSelected).Count();
        RunButtonText = count == 0 ? L("Str_BtnRun") : L("Str_BtnRunCountFmt", count);
        RunBatchCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- run now

    private bool CanRun() => !IsRunning && !IsChecking && Scenarios.Any(s => s.IsSelected);

    /// <summary>Checks the machine first; problems are shown in the drawer and "Run anyway" goes on.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task RunBatchAsync()
    {
        ReadinessProblems = Array.Empty<string>();
        IsChecking = true;
        MachineReadinessReport report;
        try
        {
            report = await _machineReadiness.CheckAsync(new MachineCheckOptions { Year = Year() ?? new MachineCheckOptions().Year }).ConfigureAwait(true);
        }
        finally
        {
            IsChecking = false;
        }

        var failed = report.Items.Where(i => string.Equals(i.Status, MachineCheckStatus.Fail, StringComparison.OrdinalIgnoreCase)).ToList();
        if (failed.Count > 0)
        {
            ReadinessProblems = failed.Select(f => $"{f.Title}: {f.Detail}").ToList();
            return;
        }

        await RunNowAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    public Task RunAnywayAsync() => RunNowAsync();

    private int? Year() => ScheduleRevitYear > 0 ? ScheduleRevitYear : _defaultYear;

    private async Task RunNowAsync()
    {
        ReadinessProblems = Array.Empty<string>();
        var request = new BatchRequest
        {
            ScenarioDirs = Ticked(s => s.IsSelected).ToList(),
            Trigger = "manual",
            RevitYear = Year(),
            IgnoreReadinessErrors = true,
            SessionId = DashboardViewModel.SessionId,
        };

        CurrentScenario = string.Join(", ", Scenarios.Where(s => s.IsSelected).Select(s => s.Name));
        BeginRun();
        IsRunning = true;
        RunStarted?.Invoke();
        try
        {
            var result = await _batchRunner.RunBatchAsync(request).ConfigureAwait(true);
            if (result.Cancelled)
            {
                _notifications?.ShowInfo(L("Str_NavRuns"), L("Str_MsgRunStopped"));
            }
            else if (!result.Success)
            {
                _notifications?.ShowError(L("Str_MsgRunFailed"), result.ErrorMessage ?? L("Str_MsgRunSeeReport"));
            }
            else
            {
                _notifications?.ShowSuccess(L("Str_NavRuns"), L("Str_MsgRunDoneFmt", result.Runs.Count));
            }
        }
        catch (Exception ex)
        {
            _auditLogService?.AddLog("ERROR", "Batch Execution Failed", ex.Message);
            _notifications?.ShowError(L("Str_MsgRunFailed"), ex.Message);
        }
        finally
        {
            EndRun();
        }
    }

    private void BeginRun()
    {
        _startedAt = Environment.TickCount64;
        _index = 0;
        _total = 0;
        _activity?.ForgetScenario();
        ShowProgress();
    }

    private void ShowProgress()
    {
        HasSeveral = _total > 1;
        ProgressPercent = _total > 0 ? 100d * (_index - 1) / _total : 0;
        if (_total == 0)
        {
            ProgressText = L("Str_RunStarting");
            return;
        }

        var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - _startedAt);
        var clock = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", (int)elapsed.TotalMinutes, elapsed.Seconds);
        ProgressText = L("Str_RunProgressFmt", _index, _total, clock) + (_activity?.ScenarioTool is { } tool ? ", " + _text.Phrase(tool) : string.Empty);
    }

    private void EndRun()
    {
        IsRunning = false;
        IsStopping = false;
        _total = 0;
        RefreshLibrary();
    }

    [RelayCommand]
    public void StopBatch()
    {
        if (IsRunning)
        {
            IsStopping = true;
            _batchRunner.Cancel();
        }
    }

    /// <summary>Some scenario runs now; one that an AI started does not show in the live row.</summary>
    public bool IsAnyRunning => _batchRunner.ConcurrencyGate.CurrentCount == 0;

    /// <summary>1 s tick: the clock of the live row. A run of the schedule starts and ends without this view model.</summary>
    public void OnTick()
    {
        if (IsRunning != _batchRunner.IsRunning && !RunBatchCommand.IsRunning && !RunAnywayCommand.IsRunning)
        {
            if (_batchRunner.IsRunning)
            {
                if (_total == 0)
                {
                    BeginRun();
                }

                IsRunning = true;
            }
            else
            {
                EndRun();
            }
        }

        if (IsRunning)
        {
            ShowProgress();
        }
    }

    private void OnBatchProgress(object? sender, BatchProgressEventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnBatchProgress(sender, e));
            return;
        }

        if (!string.IsNullOrWhiteSpace(e.CurrentScenario))
        {
            CurrentScenario = e.CurrentScenario;
        }

        _index = Math.Max(1, e.ScenarioIndex);
        _total = Math.Max(1, e.TotalScenarios);
        _startedAt = Environment.TickCount64 - (long)e.Elapsed.TotalMilliseconds;
        ShowProgress();
    }

    // ---------------------------------------------------------------- overnight schedule

    /// <summary>Fills the drawer with the saved schedule.</summary>
    public void LoadSchedule()
    {
        var config = _scheduleService.GetConfig();
        ScheduleEnabled = config.Enabled;
        ScheduleTime = string.IsNullOrWhiteSpace(config.Time) ? DefaultTime : config.Time;
        ScheduleRevitYear = config.RevitYear > 0 ? config.RevitYear : _defaultYear ?? 0;

        var days = config.Days ?? new List<string>();
        DayMon = ScheduleService.IsDayMatching(DayOfWeek.Monday, days);
        DayTue = ScheduleService.IsDayMatching(DayOfWeek.Tuesday, days);
        DayWed = ScheduleService.IsDayMatching(DayOfWeek.Wednesday, days);
        DayThu = ScheduleService.IsDayMatching(DayOfWeek.Thursday, days);
        DayFri = ScheduleService.IsDayMatching(DayOfWeek.Friday, days);
        DaySat = ScheduleService.IsDayMatching(DayOfWeek.Saturday, days);
        DaySun = ScheduleService.IsDayMatching(DayOfWeek.Sunday, days);

        var scheduled = config.Scenarios.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var scenario in Scenarios)
        {
            scenario.IsScheduled = scheduled.Contains(scenario.Directory);
        }

        ScheduleProblem = string.Empty;
        UpdateSummary();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (ScheduleProblem.Length > 0 && (e.PropertyName is nameof(ScheduleTime) or nameof(ScheduleEnabled) || e.PropertyName?.StartsWith("Day", StringComparison.Ordinal) == true))
        {
            ScheduleProblem = string.Empty; // what was wrong is being corrected
        }
    }

    [RelayCommand]
    public void SaveSchedule()
    {
        if (!TimeOnly.TryParseExact(ScheduleTime.Trim(), new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            ScheduleProblem = L("Str_ErrTime");
            return;
        }

        var days = new (bool On, string Name)[] { (DayMon, "Mon"), (DayTue, "Tue"), (DayWed, "Wed"), (DayThu, "Thu"), (DayFri, "Fri"), (DaySat, "Sat"), (DaySun, "Sun") }
            .Where(d => d.On).Select(d => d.Name).ToList();
        var scenarios = Ticked(s => s.IsScheduled).ToList();
        if (ScheduleEnabled && (days.Count == 0 || scenarios.Count == 0))
        {
            ScheduleProblem = L(days.Count == 0 ? "Str_ErrNoDay" : "Str_ErrNoScenario");
            return;
        }

        var existing = _scheduleService.GetConfig();
        _scheduleService.SaveConfig(new ScheduleConfig
        {
            Enabled = ScheduleEnabled,
            Time = time.ToString("HH:mm", CultureInfo.InvariantCulture),
            Days = days,
            Scenarios = scenarios,
            RevitYear = Year() ?? existing.RevitYear,
            LastFired = existing.LastFired,
            LastMissedNotified = existing.LastMissedNotified,
        });

        LoadSchedule();
        _notifications?.ShowSuccess(L("Str_ScheduleTitle"), ScheduleSummary);
        ScheduleSaved?.Invoke();
    }

    private void UpdateSummary()
    {
        var config = _scheduleService.GetConfig();
        IsScheduleOn = config.Enabled;
        ScheduleSummary = !config.Enabled ? L("Str_ScheduleOff")
            : _scheduleService.CalculateNextRunTime(DateTimeOffset.Now) is { } next ? L("Str_ScheduleOnFmt", next.ToLocalTime().ToString("HH:mm, dd/MM", CultureInfo.InvariantCulture), config.Scenarios.Count)
            : L("Str_ScheduleOnIdle");
    }

    private string L(string key) => _localization.GetString(key);

    private string L(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, _localization.GetString(key), args);
}
