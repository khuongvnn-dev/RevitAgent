using System;
using System.IO;

namespace RevitAgent.Host.Models;

/// <summary>One finished (or interrupted) run on the Runs page. The texts are in the language of the dashboard.</summary>
public sealed class RunHistoryItem
{
    public string Id { get; init; } = string.Empty;

    public string Scenario { get; init; } = string.Empty;

    /// <summary>PASS, FAIL, SUSPECT, ERROR, SKIPPED, RUNNING, UNFINISHED or UNKNOWN.</summary>
    public string Verdict { get; init; } = "UNKNOWN";

    public string VerdictText { get; init; } = string.Empty;

    public string TriggerText { get; init; } = string.Empty;

    public string WhenText { get; init; } = string.Empty;

    public string DurationText { get; init; } = string.Empty;

    public string RunDir { get; init; } = string.Empty;

    public string? ReportHtml { get; init; }

    /// <summary>The name of the row for a screen reader.</summary>
    public override string ToString() => Scenario + ", " + VerdictText;

    public bool IsPass => string.Equals(Verdict, "PASS", StringComparison.OrdinalIgnoreCase);

    public bool HasReport => !string.IsNullOrWhiteSpace(ReportHtml) && File.Exists(ReportHtml);

    public bool HasFolder => !string.IsNullOrWhiteSpace(RunDir) && Directory.Exists(RunDir);
}
