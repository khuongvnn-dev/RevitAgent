namespace RevitAgent.Host.Services;

using System;
using System.Globalization;

/// <summary>Words for results, times and durations of runs, in the language of the dashboard.</summary>
public static class RunText
{
    /// <summary>
    /// "Running" in a run file only means that no result was written: a folder an AI opened for free work never gets one, and
    /// neither does a run that was killed. What really runs is in the live row above the list.
    /// </summary>
    public static bool IsUnfinished(string? verdict) => string.Equals(verdict, "RUNNING", StringComparison.OrdinalIgnoreCase);

    public static string Verdict(ILocalizationService localization, string? verdict) => localization.GetString((verdict ?? string.Empty).ToUpperInvariant() switch
    {
        "UNFINISHED" or "RUNNING" => "Str_VerdictUnfinished",
        "STOPPED" => "Str_VerdictStopped",
        "PASS" => "Str_VerdictPass",
        "FAIL" => "Str_VerdictFail",
        "SUSPECT" => "Str_VerdictSuspect",
        "ERROR" => "Str_VerdictError",
        "SKIPPED" => "Str_VerdictSkipped",
        _ => "Str_VerdictUnknown",
    });

    public static string Trigger(ILocalizationService localization, string? trigger) => localization.GetString((trigger ?? string.Empty).ToLowerInvariant() switch
    {
        "agent" => "Str_ByAi",
        "cli" => "Str_ByCli",
        "schedule" => "Str_BySchedule",
        "manual" => "Str_ByYou",
        _ => "Str_ByUnknown",
    });

    public static string When(ILocalizationService localization, DateTimeOffset at, DateTime today)
    {
        var local = at.ToLocalTime();
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.Date == today ? string.Format(CultureInfo.CurrentCulture, localization.GetString("Str_TodayFmt"), time)
            : local.Date == today.AddDays(-1) ? string.Format(CultureInfo.CurrentCulture, localization.GetString("Str_YesterdayFmt"), time)
            : local.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    public static string Duration(ILocalizationService localization, TimeSpan time)
    {
        var seconds = (int)Math.Round(Math.Max(0, time.TotalSeconds));
        return seconds < 60
            ? string.Format(CultureInfo.CurrentCulture, localization.GetString("Str_SecondsFmt"), seconds)
            : string.Format(CultureInfo.CurrentCulture, localization.GetString("Str_MinutesFmt"), seconds / 60, seconds % 60);
    }
}
