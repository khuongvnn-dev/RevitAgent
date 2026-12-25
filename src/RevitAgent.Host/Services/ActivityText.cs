namespace RevitAgent.Host.Services;

using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Tools;
using RevitAgent.Host.ViewModels;

/// <summary>How much a line of the log matters to the owner.</summary>
public enum ActivityLevel
{
    /// <summary>Reading, clicking, looking: only shown under "Everything".</summary>
    Routine,

    /// <summary>Something changed.</summary>
    Notable,

    /// <summary>Something failed.</summary>
    Problem,
}

/// <summary>Turns audited tool calls into sentences: who, what, on what. The technical line stays available as the detail.</summary>
public sealed class ActivityText
{
    private readonly ILocalizationService _localization;

    public ActivityText(ILocalizationService localization) => _localization = localization;

    public static ActivityLevel LevelOf(AuditEntry entry)
    {
        // Reading and searching fail all the time while an AI looks around; only failed work is worth a red line.
        var acts = !string.Equals(entry.Permission, nameof(ToolPermission.Read), StringComparison.OrdinalIgnoreCase);
        if (!entry.Ok)
        {
            return acts ? ActivityLevel.Problem : ActivityLevel.Routine;
        }

        // Clicks are routine; an answered dialog may have decided something.
        return acts && (entry.Tool == "revit_handle_dialog" || !string.Equals(entry.Permission, nameof(ToolPermission.Interact), StringComparison.OrdinalIgnoreCase))
            ? ActivityLevel.Notable
            : ActivityLevel.Routine;
    }

    /// <summary>"AI opened Revit 2024", "You could not install the Bridge for Revit 2022".</summary>
    public string Sentence(AuditEntry entry)
    {
        var who = L(entry.SessionId switch
        {
            DashboardViewModel.SessionId => "Str_WhoYou",
            DashboardViewModel.UpdateSessionId => "Str_WhoProgram",
            _ => entry.SessionId.Contains("/scenario", StringComparison.OrdinalIgnoreCase) ? "Str_WhoScenario" : "Str_WhoAi",
        });
        return string.Format(CultureInfo.CurrentCulture, L(entry.Ok ? "Str_DidFmt" : "Str_CouldNotFmt"), who, Phrase(entry.Tool, Subject(entry.Args), !entry.Ok));
    }

    /// <summary>The verb phrase of a tool. English strings hold "did|do"; a tool without a phrase is named.</summary>
    public string Phrase(string tool, string subject = "", bool failed = false)
    {
        var key = "Str_" + "Act_" + tool;
        var text = L(key);
        if (text == key)
        {
            text = L("Str_ActOther").Replace("{1}", tool, StringComparison.Ordinal);
        }

        var forms = text.Split('|');
        return string.Format(CultureInfo.CurrentCulture, forms[failed && forms.Length > 1 ? 1 : 0], subject.Length > 0 ? " " + subject : string.Empty).Trim();
    }

    public static string Detail(AuditEntry entry) =>
        string.Join(", ", new[]
        {
            entry.Tool,
            entry.Ok ? null : entry.ErrorCode,
            string.Format(CultureInfo.CurrentCulture, "{0:0.0} s", entry.DurationMs / 1000d),
            string.IsNullOrWhiteSpace(entry.Note) ? null : entry.Note,
        }.Where(p => !string.IsNullOrWhiteSpace(p))) + "\n" + entry.Args;

    /// <summary>The Revit release or the file a call was about, when its arguments name one.</summary>
    internal static string Subject(string args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            foreach (var property in doc.RootElement.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "year" when property.Value.ValueKind == JsonValueKind.Number:
                        return property.Value.GetRawText();
                    case "years" when property.Value.ValueKind == JsonValueKind.Array:
                        return string.Join(", ", property.Value.EnumerateArray().Select(y => y.ToString()));
                    case "path" or "source" or "source_path" or "model_path" or "scenario" when property.Value.ValueKind == JsonValueKind.String:
                        return Path.GetFileName(property.Value.GetString()!.TrimEnd('\\', '/'));
                }
            }
        }
        catch (JsonException)
        {
            // Long arguments are clipped in the audit log and no longer parse.
        }

        return string.Empty;
    }

    private string L(string key) => _localization.GetString(key);
}
