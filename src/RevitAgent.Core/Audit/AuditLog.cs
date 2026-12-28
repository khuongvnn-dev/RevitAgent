using System.Text.Json;
using System.Text.RegularExpressions;

namespace RevitAgent.Core.Audit;

/// <summary>One audited tool call: tool, args summary, result. <c>Level</c> is "auto" for a call in level Auto, else absent.</summary>
public sealed record AuditEntry(
    DateTimeOffset At,
    string CallId,
    string SessionId,
    string Tool,
    string Permission,
    string Args,
    bool Ok,
    string? ErrorCode,
    long DurationMs,
    string? Note = null,
    bool GrantUsed = false,
    string? Level = null);

/// <summary>
/// Append-only JSONL audit log at <c>&lt;root&gt;\audit\yyyyMMdd.jsonl</c>, plus an in-memory ring
/// buffer for the dashboard. Secrets in arguments are redacted; long arguments are clipped.
/// Thread-safe.
/// </summary>
public sealed class AuditLog
{
    private const int MaxArgsChars = 2_000;
    private const int RingSize = 500;

    private static readonly Regex SecretPattern = new(
        "(\"(?:[a-z_]*token|password|passwd|secret|api_key|apikey|authorization)\"\\s*:\\s*)(\"[^\"]*\"|[0-9]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly Queue<AuditEntry> _recent = new();
    private readonly AgentPaths _paths;

    public AuditLog(AgentPaths paths) => _paths = paths;

    /// <summary>Raised after an entry is recorded (dashboard live view). Handlers must be cheap.</summary>
    public event Action<AuditEntry>? Recorded;

    public IReadOnlyList<AuditEntry> Recent()
    {
        lock (_gate)
        {
            return _recent.ToArray();
        }
    }

    /// <summary>The newest entries on disk (oldest first), so the dashboard has a history right after a restart.</summary>
    public IReadOnlyList<AuditEntry> LoadRecent(int max, int days = 7)
    {
        var found = new List<AuditEntry>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(_paths.AuditDir, "*.jsonl").OrderDescending(StringComparer.Ordinal).Take(days))
            {
                var lines = new List<string>();
                using (var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                {
                    while (reader.ReadLine() is { } line)
                    {
                        lines.Add(line);
                    }
                }

                for (var i = lines.Count - 1; i >= 0 && found.Count < max; i--)
                {
                    if (Parse(lines[i]) is { } entry)
                    {
                        found.Add(entry);
                    }
                }

                if (found.Count >= max)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable history is an empty one.
        }

        found.Reverse();
        return found;
    }

    private static AuditEntry? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<AuditEntry>(line, Tools.GatewayJson.Options);
        }
        catch (JsonException)
        {
            return null; // a half-written line
        }
    }

    public static string SummarizeArgs(JsonElement args)
    {
        var raw = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();
        raw = SecretPattern.Replace(raw, "$1\"[REDACTED]\"");
        return raw.Length <= MaxArgsChars ? raw : raw[..MaxArgsChars] + "…";
    }

    public void Record(AuditEntry entry)
    {
        lock (_gate)
        {
            _recent.Enqueue(entry);
            while (_recent.Count > RingSize)
            {
                _recent.Dequeue();
            }

            try
            {
                var file = Path.Combine(_paths.AuditDir, entry.At.ToLocalTime().ToString("yyyyMMdd") + ".jsonl");
                LogFiles.Append(file, JsonSerializer.Serialize(entry, Tools.GatewayJson.Options) + "\n");
            }
            catch (IOException)
            {
                // Audit must never break a tool call; the in-memory ring still has the entry.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        try
        {
            Recorded?.Invoke(entry);
        }
        catch
        {
            // A broken subscriber must not affect the gateway.
        }
    }

    /// <summary>Writes a diagnostic line (with full exception) to logs\gateway-yyyyMMdd.log.</summary>
    public void Diagnostic(string message, Exception? ex = null)
    {
        lock (_gate)
        {
            LogFiles.Write(_paths, "gateway", message, ex);
        }
    }
}
