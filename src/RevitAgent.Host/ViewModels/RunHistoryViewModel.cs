using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RevitAgent.Core.RunStore;
using RevitAgent.Host.Models;
using RevitAgent.Host.Services;

namespace RevitAgent.Host.ViewModels;

/// <summary>The list on the Runs page, newest first. It follows the run store by itself, whoever started the run.</summary>
public partial class RunHistoryViewModel : ObservableObject
{
    private const int MaxRuns = 500;

    private readonly RunStore _runStore;
    private readonly IAuditLogService? _auditLogService;
    private readonly ILocalizationService _localization;
    private (DateTime Index, int Version) _stamp;
    private bool _loading;

    /// <summary>Part of a scenario name or a run id.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Only the runs that did not pass.</summary>
    [ObservableProperty]
    private bool _onlyNotPassed;

    /// <summary>At least one run matches the filter.</summary>
    [ObservableProperty]
    private bool _hasRuns;

    /// <summary>There is no run at all yet (a different text than "nothing matches").</summary>
    [ObservableProperty]
    private bool _isEmpty = true;

    public ObservableCollection<RunHistoryItem> Runs { get; } = new();

    public ICollectionView RunsView { get; }

    public RunHistoryViewModel(RunStore runStore, IAuditLogService? auditLogService = null, ILocalizationService? localizationService = null)
    {
        _runStore = runStore ?? throw new ArgumentNullException(nameof(runStore));
        _auditLogService = auditLogService;
        _localization = localizationService ?? new LocalizationService();

        RunsView = CollectionViewSource.GetDefaultView(Runs);
        RunsView.Filter = o => o is RunHistoryItem item && Matches(item);
        _localization.LanguageChanged += _ => Refresh();

        Refresh();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnOnlyNotPassedChanged(bool value) => ApplyFilter();

    /// <summary>Reads the run store again.</summary>
    public void Refresh()
    {
        _stamp = Stamp();
        Show(ReadRuns());
    }

    /// <summary>Called by the shell timer: reads the store again, off the UI thread, only when its index changed or a run was created here.</summary>
    public async Task RefreshIfChangedAsync()
    {
        if (_loading || Stamp() == _stamp)
        {
            return;
        }

        _loading = true;
        try
        {
            _stamp = Stamp();
            Show(await Task.Run(ReadRuns).ConfigureAwait(true));
        }
        finally
        {
            _loading = false;
        }
    }

    // Cheap on purpose: the folders are walked only after one of these two changed.
    private (DateTime, int) Stamp() => (IndexStamp(), _runStore.Version);

    private DateTime IndexStamp()
    {
        try
        {
            return File.GetLastWriteTimeUtc(_runStore.IndexFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return default;
        }
    }

    private RunHistoryItem[]? ReadRuns()
    {
        try
        {
            return _runStore.ListRuns(new RunFilter { Limit = MaxRuns }).Select(ToItem).ToArray();
        }
        catch (Exception ex)
        {
            _auditLogService?.AddLog("ERROR", "RunStore Refresh Failed", ex.Message);
            return null;
        }
    }

    private RunHistoryItem ToItem(RunSummary s)
    {
        var verdict = s.Stopped ? "STOPPED" : RunText.IsUnfinished(s.Verdict) ? "UNFINISHED" : s.Verdict;
        return new RunHistoryItem
        {
            Id = s.Id,
            Scenario = s.Scenario,
            Verdict = verdict,
            VerdictText = RunText.Verdict(_localization, verdict),
            TriggerText = RunText.Trigger(_localization, s.Trigger),
            WhenText = RunText.When(_localization, s.StartedAt, DateTime.Today),
            DurationText = s.EndedAt is { } end ? RunText.Duration(_localization, end - s.StartedAt) : string.Empty,
            RunDir = s.RunDir,
            ReportHtml = s.ReportHtml,
        };
    }

    private void Show(RunHistoryItem[]? items)
    {
        if (items is null)
        {
            return;
        }

        Runs.Clear();
        foreach (var item in items)
        {
            Runs.Add(item);
        }

        IsEmpty = Runs.Count == 0;
        ApplyFilter();
    }

    [RelayCommand]
    public void OpenReport(RunHistoryItem? item)
    {
        if (item is { HasReport: true })
        {
            Open(item.ReportHtml!);
        }
    }

    [RelayCommand]
    public void OpenFolder(RunHistoryItem? item)
    {
        if (item is { HasFolder: true })
        {
            Open(item.RunDir);
        }
    }

    private void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _auditLogService?.AddLog("ERROR", "Open Run Failed", ex.Message);
        }
    }

    private bool Matches(RunHistoryItem item)
    {
        var search = SearchText.Trim();
        return (!OnlyNotPassed || !item.IsPass) &&
               (search.Length == 0 || item.Scenario.Contains(search, StringComparison.CurrentCultureIgnoreCase) || item.Id.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyFilter()
    {
        RunsView.Refresh();
        HasRuns = !RunsView.IsEmpty;
    }
}
