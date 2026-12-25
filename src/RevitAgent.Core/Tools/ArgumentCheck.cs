using System.Globalization;
using System.Text.Json;

namespace RevitAgent.Core.Tools;

/// <summary>
/// Compares the top-level arguments of a call with the tool's input schema before the tool runs: names, types and fixed words
/// (enum). Dropped in silence, a misspelt optional argument ("year" for "years") would run the call with the default instead, e.g.
/// for every Revit version. What a tool can read in spite of its type passes: a number or boolean as text, one value for a list, a
/// point or vector as {x, y, z}, a list or object as JSON text, null or blank for "not given". Objects inside are checked by the tools that take them.
/// </summary>
internal static class ArgumentCheck
{
    private const int MaxShown = 60;

    /// <summary>Words a tool reads besides those of its schema, which leaves them out because the text of the core profile has to stay short.</summary>
    private static readonly Dictionary<(string Tool, string Argument), string[]> Synonyms = new()
    {
        [("ui_wait", "state")] = ["exists", "visible", "appear"],
        [("ui_toggle", "state")] = ["true", "false", "1", "0", "checked", "unchecked"],
    };

    /// <summary>VALIDATION_FAILED that names every argument the tool cannot take, and what it takes instead.</summary>
    public static void Ensure(IGatewayTool tool, ToolCall call)
    {
        var schema = tool.InputSchema;
        if (!schema.TryGetProperty("properties", out var properties))
        {
            return; // the tool takes anything
        }

        var closed = schema.TryGetProperty("additionalProperties", out var extra) && extra.ValueKind == JsonValueKind.False;
        var unknown = new List<string>();
        var problems = new List<string>();
        foreach (var argument in call.Arguments.EnumerateObject())
        {
            if (properties.TryGetProperty(argument.Name, out var declared))
            {
                if (Problem(argument.Value, declared) is { } problem &&
                    !(Synonyms.TryGetValue((tool.Name, argument.Name), out var more) && more.Contains(argument.Value.ToString(), StringComparer.OrdinalIgnoreCase)))
                {
                    problems.Add($"Argument '{argument.Name}' must be {problem}.");
                }
            }
            else if (closed)
            {
                unknown.Add(argument.Name);
            }
        }

        if (unknown.Count > 0)
        {
            var accepted = properties.EnumerateObject().Select(p => p.Name).ToArray();
            var named = unknown.Distinct().Select(n => Closest(n, accepted) is { } near ? $"'{n}' (did you mean '{near}'?)" : $"'{n}'");
            problems.Insert(0, $"Tool '{tool.Name}' has no argument {string.Join(", ", named)}. " +
                (accepted.Length == 0 ? "It takes no arguments." : $"Accepted: {string.Join(", ", accepted)}."));
        }

        if (problems.Count > 0)
        {
            throw GatewayException.Validation(string.Join(" ", problems) + " Nothing was done.");
        }
    }

    /// <summary>What the value must be and what it is, e.g. <c>an integer (got 'many')</c>; null when a tool can read it.</summary>
    private static string? Problem(JsonElement value, JsonElement declared)
    {
        if (value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())))
        {
            return null; // not given: the tool decides
        }

        var types = Types(declared);
        if (types.Length > 0 && !types.Any(t => Fits(value, t, declared)))
        {
            var wrongItem = types.Contains("array") && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList().FindIndex(i => !FitsItem(i, declared)) : -1;
            return $"{string.Join(" or ", types.Select(t => Named(t, declared)))} (" +
                (wrongItem < 0 ? $"got {Shown(value)}" : $"item {wrongItem + 1} is {Shown(value[wrongItem])}") + ")";
        }

        if (declared.TryGetProperty("enum", out var words) && !words.EnumerateArray().Any(w => IsWord(value.ToString(), w.ToString())))
        {
            return $"one of {string.Join(", ", words.EnumerateArray())} (got {Shown(value)})";
        }

        return null;
    }

    private static string[] Types(JsonElement declared) =>
        !declared.TryGetProperty("type", out var type) ? []
        : type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()!).ToArray()
        : [type.GetString()!];

    /// <summary>True when the readers of <see cref="ToolCall"/>, of the tool or of the Bridge can make a <paramref name="type"/> of the value.</summary>
    private static bool Fits(JsonElement value, string type, JsonElement declared)
    {
        var kind = value.ValueKind;
        var text = kind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;
        return type switch
        {
            "string" => kind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False,
            "integer" => kind == JsonValueKind.Number ? value.GetDouble() % 1 == 0 : IsInteger(text),
            "number" => kind == JsonValueKind.Number || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _),
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False || value.GetRawText() is "0" or "1" || bool.TryParse(text, out _),
            "array" => kind == JsonValueKind.Array ? value.EnumerateArray().All(i => FitsItem(i, declared)) : text.StartsWith('[') || IsPoint(value, declared) || FitsItem(value, declared),
            "object" => kind == JsonValueKind.Object || text.StartsWith('{'),
            _ => true,
        };
    }

    private static bool IsPoint(JsonElement value, JsonElement list) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty("x", out _) && value.TryGetProperty("y", out _) &&
        list.TryGetProperty("items", out var declared) && Types(declared).Contains("number");

    private static bool FitsItem(JsonElement item, JsonElement list) =>
        !list.TryGetProperty("items", out var declared) || Types(declared) is not { Length: > 0 } types || types.Any(t => Fits(item, t, declared));

    private static bool IsInteger(string text) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
        (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _));

    private static string Named(string type, JsonElement declared) => type switch
    {
        "integer" or "object" => "an " + type,
        "boolean" => "true or false",
        "array" => "a list" + (declared.TryGetProperty("items", out var items) && Types(items) is [var item] ? $" of {item}s" : string.Empty),
        _ => "a " + type,
    };

    private static string Shown(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "a list",
        JsonValueKind.String => $"'{Clip(value.GetString()!)}'",
        _ => Clip(value.GetRawText()),
    };

    private static string Clip(string s) => s.Length <= MaxShown ? s : s[..MaxShown] + "…";

    /// <summary>Tools read a fixed word in any case and with other separators: "Not Measurable", "not-measurable" and "notMeasurable" are NOT_MEASURABLE.</summary>
    private static bool IsWord(string given, string word) =>
        Plain(given) == Plain(word) || string.Equals(given.Replace(' ', '_'), word, StringComparison.OrdinalIgnoreCase);

    private static string Plain(string s) => s.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();

    /// <summary>The accepted name that <paramref name="name"/> most likely stands for; null when none is near.</summary>
    private static string? Closest(string name, IReadOnlyList<string> accepted)
    {
        static bool IsPartOf(string part, string whole) => part.Split('_').All(whole.Split('_').Contains); // "path" of "source_path"

        var wanted = Plain(name);
        var best = accepted
            .Select(a => (Name: a, Distance: Plain(a) == wanted ? 0 : IsPartOf(name, a) || IsPartOf(a, name) ? 1 : 1 + EditDistance(wanted, Plain(a))))
            .OrderBy(c => c.Distance)
            .FirstOrDefault();
        return best.Distance <= 1 + (wanted.Length + 2) / 3 ? best.Name : null;
    }

    /// <summary>Levenshtein: single letters to insert, delete or replace.</summary>
    private static int EditDistance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }
}
