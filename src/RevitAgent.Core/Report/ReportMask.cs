namespace RevitAgent.Core.Report;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Takes out of a log line what the reader of a problem report must not see: bot tokens, the names of the Windows user, the
/// computer, its domain and whoever answered on Telegram, and the text an AI typed into other programs (it may be a password).
/// File and project names stay; the owner is told so.
/// </summary>
public sealed partial class ReportMask
{
    private const int ShortestSecret = 4;
    private const int ShortestName = 3;
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>ui_expect too: it usually checks what was just typed.</summary>
    private static readonly HashSet<string> TypingTools = new(StringComparer.Ordinal) { "ui_type", "ui_keys", "ui_run_script", "ui_expect" };
    private static readonly HashSet<string> TypedFields = new(StringComparer.Ordinal) { "text", "keys", "script", "vars" };
    private static readonly char[] Quotes = { '"', '\'' };

    /// <summary>Names that many computers share and that tell nothing about anybody. A log is full of some of these words.</summary>
    private static readonly HashSet<string> CommonNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "administrator", "default", "desktop", "guest", "laptop", "owner", "public", "revit", "server", "system", "test", "user", "users", "windows", "workgroup",
    };

    private readonly Regex _profile;
    private readonly Regex? _names;

    /// <param name="userNames">The name of the Windows user and of the profile folder, which can differ (name.DOMAIN).</param>
    /// <param name="computerNames">The computer and its domain.</param>
    public ReportMask(IReadOnlyList<string> userNames, IReadOnlyList<string> computerNames)
    {
        // C:\Users\name as a path, in JSON, in JSON inside JSON, and with slashes; also the short form NAMEAB~1.
        var folders = LongestFirst(userNames).SelectMany(n => new[] { Pattern(n), Pattern(n.Replace(" ", string.Empty)[..Math.Min(6, n.Replace(" ", string.Empty).Length)]) + @"~\d" });
        _profile = new Regex($@"[a-z]:(\\{{1,4}}|/)users\1(?:{string.Join('|', folders)})(?![\w-])", Options);

        // Anywhere else as a whole word: \\COMPUTER\Jobs, Tower_name.rvt. In JSON the word can follow an escape such as \n.
        var names = LongestFirst(userNames.Concat(computerNames).Where(n => n.Length >= ShortestName && !CommonNames.Contains(n))).Select(Pattern).ToArray();
        _names = names.Length == 0 ? null
            : new Regex($@"(?:(?<![\p{{L}}\p{{Nd}}])|(?<=\\[bfnrt]|\\u[0-9a-f]{{4}}))(?:{string.Join('|', names)})(?![\p{{L}}\p{{Nd}}])", Options);
    }

    public static ReportMask ForThisUser() => new(
        new[] { Environment.UserName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) },
        new[] { Environment.MachineName, Environment.UserDomainName });

    private static IEnumerable<string> LongestFirst(IEnumerable<string> names) =>
        names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length);

    /// <summary>What is no plain letter can also stand there the way JSON or the HTML of a run report writes it.</summary>
    private static string Pattern(string name) =>
        string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : $@"(?:{Regex.Escape(c.ToString())}{(c == '&' ? "(?:amp;)?" : "")}|\\{{1,4}}u{(int)c:x4}|&\#{(int)c};)"));

    public string Line(string line)
    {
        line = WithoutTypedText(line);
        line = BotToken().Replace(line, "[telegram token]");
        line = PersonField().Replace(line, "${key}${q}[hidden]${q}");
        line = TelegramName().Replace(line, "[hidden]");
        line = _profile.Replace(line, "%USERPROFILE%");
        return _names?.Replace(line, "[hidden]") ?? line;
    }

    // Also right after a letter: https://api.telegram.org/bot123456789:AA...
    [GeneratedRegex(@"(?<!\d)\d{6,12}:[A-Za-z0-9_-]{30,}")]
    private static partial Regex BotToken();

    // Also in JSON inside JSON, where each quote has a backslash.
    [GeneratedRegex("""(?<key>(?<q>\\*")(?:user|machine|answered_by)\k<q>\s*:\s*)\k<q>.*?(?<!\\)\k<q>""")]
    private static partial Regex PersonField();

    // The same name in sentences: "owner (telegram: Name)", "(answered on Telegram by Name)".
    [GeneratedRegex(@"(?<=\(telegram: |answered on Telegram by )[^)]+")]
    private static partial Regex TelegramName();

    private static string WithoutTypedText(string line)
    {
        if (!line.StartsWith('{') || !TypingTools.Any(t => line.Contains("\"" + t + "\"", StringComparison.Ordinal)))
        {
            return line;
        }

        try
        {
            if (JsonNode.Parse(line) is not JsonObject entry || !TypingTools.Contains(entry["tool"]?.GetValue<string>() ?? string.Empty))
            {
                return line;
            }

            var typed = new List<string>();
            entry["args"] = HideArgs(entry["args"]?.GetValue<string>() ?? string.Empty, typed);
            if (entry["note"]?.GetValue<string>() is { } note)
            {
                entry["note"] = typed.Where(t => t.Length >= ShortestSecret).Aggregate(WithoutQuoted(note), (n, t) => n.Replace(t, Hidden(t), StringComparison.Ordinal));
            }

            return entry.ToJsonString(Tools.GatewayJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return "[a line that could not be read]"; // for one: the same field twice
        }
    }

    /// <summary>In quotes, the reason of a failure repeats what was typed or what the field holds, clipped or changed.</summary>
    private static string WithoutQuoted(string note)
    {
        var first = note.IndexOfAny(Quotes);
        if (first < 0)
        {
            return note;
        }

        // A long reason is cut off in the log, perhaps between two quotes.
        var last = note.LastIndexOfAny(Quotes);
        var end = last == first || note.EndsWith('…') ? note.Length : last + 1;
        return note[..first] + Hidden(note[first..end]) + note[end..];
    }

    private static string HideArgs(string args, List<string> typed)
    {
        try
        {
            var node = JsonNode.Parse(args);
            Hide(node, typed, all: false);
            return node?.ToJsonString(Tools.GatewayJson.Options) ?? string.Empty;
        }
        catch (JsonException)
        {
            return Hidden(args); // long arguments are clipped in the log
        }
    }

    /// <param name="all">Every value below here is one to type (the variables of a script), whatever its name.</param>
    private static void Hide(JsonNode? node, List<string> typed, bool all)
    {
        switch (node)
        {
            case JsonArray list:
                for (var i = 0; i < list.Count; i++)
                {
                    if (all && list[i] is JsonValue plain)
                    {
                        list[i] = Typed(plain);
                    }
                    else
                    {
                        Hide(list[i], typed, all);
                    }
                }

                break;
            case JsonObject obj:
                foreach (var (name, value) in obj.ToArray())
                {
                    if ((all || TypedFields.Contains(name)) && value is JsonValue plain)
                    {
                        obj[name] = Typed(plain);
                    }
                    else
                    {
                        Hide(value, typed, all || (name != "script" && TypedFields.Contains(name))); // a script names windows and buttons too
                    }
                }

                break;
        }

        string Typed(JsonValue value)
        {
            typed.Add(value.ToString()); // a number too: a PIN
            return Hidden(value.ToString());
        }
    }

    private static string Hidden(string text) => $"[{text.Length} characters]";
}
