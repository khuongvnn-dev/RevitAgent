namespace RevitAgent.Host.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RevitAgent.Core.Report;
using RevitAgent.Core.RunStore;
using RevitAgent.Host.Services;

/// <summary>A file the owner adds to a problem report.</summary>
public sealed record ReportFile(string Path, string SizeText)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// "Report a problem": the owner says what happened, adds files, and gets one ZIP to take wherever they like. Nothing is sent from here.
/// </summary>
public sealed partial class ReportViewModel : ObservableObject
{
    private readonly ProblemReport _report;
    private readonly ILocalizationService _localization;
    private readonly Func<IReadOnlyList<string>> _pickFiles;
    private readonly Action<string> _copyFile;
    private readonly Action<string> _showInFolder;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _withLogs = true;

    [ObservableProperty]
    private bool _withRun = true;

    [ObservableProperty]
    private string _factsSize = string.Empty;

    [ObservableProperty]
    private string _logsSize = string.Empty;

    [ObservableProperty]
    private string _runSize = string.Empty;

    [ObservableProperty]
    private bool _hasFailedRun = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunText))]
    private RunSummary? _failedRun;

    /// <summary>The finished ZIP; while there is one, the box shows it instead of the questions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMade), nameof(MadeName), nameof(MadeText), nameof(MadeNote))]
    private ReportResult? _made;

    [ObservableProperty]
    private string _problem = string.Empty;

    [ObservableProperty]
    private bool _isCopied;

    public ReportViewModel(
        ProblemReport report,
        ILocalizationService localization,
        Func<IReadOnlyList<string>>? pickFiles = null,
        Action<string>? copyFile = null,
        Action<string>? showInFolder = null)
    {
        _report = report;
        _localization = localization;
        _pickFiles = pickFiles ?? PickFiles;
        _copyFile = copyFile ?? (file => Clipboard.SetFileDropList(new StringCollection { file }));
        _showInFolder = showInFolder ?? ReportResult.ShowInFolder;
        _localization.LanguageChanged += _ =>
        {
            OnPropertyChanged(nameof(RunText));
            OnPropertyChanged(nameof(MadeText));
            OnPropertyChanged(nameof(MadeNote));
        };
    }

    public ObservableCollection<ReportFile> Files { get; } = new();

    /// <summary>Which run it is and what is in it.</summary>
    public string RunText => FailedRun is null ? string.Empty : L("Str_ReportRunMoreFmt", FailedRun.Scenario, Services.RunText.When(_localization, FailedRun.StartedAt, DateTime.Today));

    public bool IsMade => Made is not null;

    public string MadeName => Path.GetFileName(Made?.File) ?? string.Empty;

    public string MadeText => Made is null ? string.Empty : L("Str_ReportMadeFmt", Size(Made.Bytes));

    /// <summary>What the owner has to know about this ZIP, or empty.</summary>
    public string MadeNote => string.Join(" ", new[]
    {
        Made is { FitsGithub: false } ? _localization.GetString("Str_ReportTooBig") : string.Empty,
        Made is { LeftOut.Count: > 0 } ? L("Str_ReportLeftOutFmt", string.Join(", ", Made.LeftOut.Select(Why))) : string.Empty,
        Made is { HasNames: true } ? _localization.GetString("Str_ReportHasNames") : string.Empty,
    }.Where(t => t.Length > 0));

    private string Why(LeftOut left) => L(left.Reason switch
    {
        LeftOutReason.NotThere => "Str_LeftOutGoneFmt",
        LeftOutReason.TooManyPictures => "Str_LeftOutPicturesFmt",
        LeftOutReason.RevitJournal => "Str_LeftOutJournalFmt",
        _ => "Str_LeftOutUnreadableFmt",
    }, left.What);

    /// <summary>The box opens: with the ZIP that was made last, or with the questions and what was already filled in.</summary>
    public async Task OpenAsync()
    {
        Problem = string.Empty;
        if (IsMade)
        {
            return;
        }

        try
        {
            var (facts, logs, run, failed) = await Task.Run(() =>
                (_report.Measure(ReportPart.Facts), _report.Measure(ReportPart.Logs), _report.Measure(ReportPart.FailedRun), _report.LastFailedRun()));
            (FactsSize, LogsSize, RunSize) = (Size(facts), Size(logs), run > 0 ? Size(run) : string.Empty);
            (HasFailedRun, FailedRun) = (run > 0, failed);
        }
        catch (Exception)
        {
            (FactsSize, LogsSize, RunSize) = (string.Empty, string.Empty, string.Empty); // the ZIP can still be made, or says why not
        }
    }

    /// <summary>From the finished ZIP back to the questions, with everything still filled in.</summary>
    [RelayCommand]
    private Task ChangeAsync()
    {
        Made = null;
        return OpenAsync();
    }

    /// <summary>From the finished ZIP to a report about something else.</summary>
    [RelayCommand]
    private Task StartOverAsync()
    {
        Text = string.Empty;
        Files.Clear();
        WithLogs = WithRun = true;
        return ChangeAsync();
    }

    [RelayCommand]
    private void PickMore() => Add(_pickFiles());

    /// <summary>Files from the dialog, or dropped on the box.</summary>
    public void Add(IEnumerable<string> paths)
    {
        foreach (var file in paths.Where(File.Exists).Where(p => Files.All(f => !string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase))))
        {
            Files.Add(new ReportFile(file, Size(new FileInfo(file).Length)));
        }
    }

    [RelayCommand]
    private void Remove(ReportFile? file)
    {
        if (file is not null)
        {
            Files.Remove(file);
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        Problem = string.Empty;
        IsCopied = false;
        var request = new ReportRequest(Text, Files.Select(f => f.Path).ToArray(), WithLogs, WithRun && HasFailedRun, FailedRun);
        try
        {
            Made = await Task.Run(() => _report.Create(request));
        }
        catch (Exception ex)
        {
            Problem = L("Str_ReportFailedFmt", ex.Message);
        }
    }

    [RelayCommand]
    private void Copy() => Use(file =>
    {
        _copyFile(file);
        IsCopied = true;
    });

    [RelayCommand]
    private void OpenFolder() => Use(_showInFolder);

    private void Use(Action<string> what)
    {
        Problem = string.Empty;
        try
        {
            what(Made!.File);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or IOException)
        {
            Problem = ex.Message; // another program holds the clipboard
        }
    }

    private IReadOnlyList<string> PickFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = _localization.GetString("Str_BtnAddFiles"), Multiselect = true, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileNames : Array.Empty<string>();
    }

    private string L(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, _localization.GetString(key), args);

    private static string Size(long bytes) => bytes < 1_000_000
        ? string.Create(CultureInfo.CurrentCulture, $"{Math.Max(1, bytes / 1000)} KB")
        : string.Create(CultureInfo.CurrentCulture, $"{bytes / 1e6:0.0} MB");
}
