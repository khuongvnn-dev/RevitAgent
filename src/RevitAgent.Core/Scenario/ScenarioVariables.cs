using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RevitAgent.Core.Scenario;

/// <summary>
/// Placeholder substitution for scenario values: <c>{run_dir}</c>, <c>{pid}</c>, <c>{model}</c> (the opened sandbox copy),
/// <c>{task_dir}</c> (the scenario folder) and <c>{dataset}</c> (the <c>dataset</c> run argument).
/// Unknown placeholders are left untouched (scenario_validate warns about them).
/// <c>{step:NAME.path}</c> is a value from the result of the earlier step NAME (dots for properties, <c>[n]</c> for list items):
/// an argument that is exactly one such placeholder becomes the JSON value itself, inside a longer string it becomes text.
/// Relative input paths: <c>input\X</c> → <c>&lt;task_dir&gt;\input\X</c>; <c>{dataset}\X</c> →
/// <c>&lt;task_dir&gt;\input\X</c> when the scenario overrides it, else <c>&lt;dataset&gt;\X</c>.
/// </summary>
public sealed class ScenarioVariables
{
    public static readonly IReadOnlyList<string> Known = new[] { "run_dir", "pid", "model", "task_dir", "dataset" };

    /// <summary>How a step result reference starts.</summary>
    public const string StepPrefix = "{step:";

    private static readonly Regex Placeholder = new(@"\{([a-z_]+)\}", RegexOptions.Compiled);
    private static readonly Regex StepReference = new(@"\{step:([^{}]*)\}", RegexOptions.Compiled);
    private static readonly Regex AnyPlaceholder = new(@"\{step:(?<step>[^{}]*)\}|\{(?<name>[a-z_]+)\}", RegexOptions.Compiled);
    private static readonly Regex StepPath = new(@"^(\.[^.\[\]]+(\[[0-9]+\])*)+$", RegexOptions.Compiled);
    private static readonly Regex PathSegment = new(@"\.(?<property>[^.\[\]]+)|\[(?<index>[0-9]+)\]", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions TextJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <summary>Step code → its result; null when the step did not succeed.</summary>
    private readonly Dictionary<string, JsonNode?> _steps = new(StringComparer.Ordinal);

    public ScenarioVariables(string taskDir) => Set("task_dir", taskDir);

    public string TaskDir => _values["task_dir"];

    public string? Get(string name) => _values.TryGetValue(name, out var v) ? v : null;

    public ScenarioVariables Set(string name, string? value)
    {
        if (value is null)
        {
            _values.Remove(name);
        }
        else
        {
            _values[name] = value;
        }

        return this;
    }

    /// <summary>Keeps what a finished step returned, for <c>{step:…}</c>; a step that did not succeed has no result.</summary>
    public void SetStepResult(string code, JsonNode? result, bool succeeded) => _steps[code] = succeeded ? result : null;

    /// <summary>
    /// Splits the inside of <c>{step:…}</c> into the step code and the path (with its leading dot). The longest of
    /// <paramref name="codes"/> wins, so a step name may contain dots. False when the syntax is broken.
    /// </summary>
    public static bool TryParseStepReference(string reference, IEnumerable<string> codes, out string code, out string path)
    {
        code = codes.Where(c => reference.StartsWith(c + ".", StringComparison.Ordinal)).MaxBy(c => c.Length)
            ?? reference.Split('.')[0];
        path = reference[code.Length..];
        return code.Length > 0 && StepPath.IsMatch(path);
    }

    /// <summary>
    /// The <c>{step:…}</c> references in <paramref name="text"/> (the inside of each); null stands for one that is not closed
    /// or holds a brace.
    /// </summary>
    public static IEnumerable<string?> StepReferences(string text)
    {
        for (var i = text.IndexOf(StepPrefix, StringComparison.Ordinal); i >= 0; i = text.IndexOf(StepPrefix, i + 1, StringComparison.Ordinal))
        {
            var m = StepReference.Match(text, i);
            yield return m.Success && m.Index == i ? m.Groups[1].Value : null;
        }
    }

    /// <summary>Placeholders used in <paramref name="text"/> that are not in <see cref="Known"/>.</summary>
    public static IEnumerable<string> UnknownPlaceholders(string text) =>
        Placeholder.Matches(text).Select(m => m.Groups[1].Value).Where(n => !Known.Contains(n)).Distinct();

    /// <summary>Known placeholders used in <paramref name="text"/>.</summary>
    public static IEnumerable<string> UsedPlaceholders(string text) =>
        Placeholder.Matches(text).Select(m => m.Groups[1].Value).Where(n => Known.Contains(n)).Distinct();

    /// <summary>Replaces known and step placeholders; throws <see cref="InvalidOperationException"/> for one without a value.</summary>
    public string Expand(string text) =>
        AnyPlaceholder.Replace(text, m =>
        {
            if (m.Groups["step"].Success)
            {
                var found = StepValue(m.Groups["step"].Value);
                return found is JsonValue j && j.TryGetValue<string>(out var str) ? str : found.ToJsonString(TextJson);
            }

            var n = m.Groups["name"].Value;
            if (!Known.Contains(n))
            {
                return m.Value;
            }

            return _values.TryGetValue(n, out var v)
                ? v
                : throw new InvalidOperationException(n switch
                {
                    "dataset" => "The scenario uses {dataset} but no 'dataset' folder was given to scenario_run.",
                    "pid" => "The scenario uses {pid} but no Revit process is attached (pass pid or launch: true).",
                    "model" => "The scenario uses {model} but has no 'model' (nothing was opened).",
                    _ => $"Variable {{{n}}} has no value yet.",
                });
        });

    /// <summary>Expands a value and resolves relative input paths against the scenario folder.</summary>
    public string ExpandPath(string value)
    {
        var raw = value.Trim();
        var datasetRel = DatasetRelative(raw);
        var s = Expand(raw);
        if (datasetRel is not null)
        {
            var taskInput = Path.Combine(TaskDir, "input", datasetRel);
            if (File.Exists(taskInput) || Directory.Exists(taskInput))
            {
                return taskInput;
            }
        }

        if (IsInputRelative(s))
        {
            return Path.GetFullPath(Path.Combine(TaskDir, s));
        }

        return s;
    }

    /// <summary>Resolves a scenario file reference (model, ui script): absolute stays, relative is under the scenario folder.</summary>
    public string ResolveFile(string value)
    {
        var s = ExpandPath(value);
        return Path.IsPathRooted(s) ? Path.GetFullPath(s) : Path.GetFullPath(Path.Combine(TaskDir, s));
    }

    /// <summary>Deep copy of <paramref name="args"/> with every string expanded (relative input paths included).</summary>
    public JsonObject ExpandArgs(JsonObject args) => (JsonObject)ExpandNode(args)!;

    private JsonNode? ExpandNode(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, ExpandNode(p.Value)))),
        JsonArray a => new JsonArray(a.Select(ExpandNode).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => ExpandString(s),
        _ => node.DeepClone(),
    };

    private JsonNode? ExpandString(string s) =>
        StepReference.Match(s) is { Success: true } m && m.Length == s.Length
            ? StepValue(m.Groups[1].Value).DeepClone()
            : JsonValue.Create(ExpandPath(s));

    private JsonNode StepValue(string reference)
    {
        var name = $"{StepPrefix}{reference}}}";
        if (!TryParseStepReference(reference, _steps.Keys, out var code, out var path))
        {
            throw new InvalidOperationException($"{name} is not a valid step reference; write {{step:<step name>.<path>}}.");
        }

        if (!_steps.TryGetValue(code, out var node))
        {
            throw new InvalidOperationException($"{name}: step '{code}' has not run.");
        }

        if (node is null)
        {
            throw new InvalidOperationException($"{name}: step '{code}' did not succeed, so it has no result.");
        }

        foreach (Match segment in PathSegment.Matches(path))
        {
            var property = segment.Groups["property"];
            JsonNode? next = null;
            if (property.Success)
            {
                (node as JsonObject)?.TryGetPropertyValue(property.Value, out next);
            }
            else if (node is JsonArray list && int.TryParse(segment.Groups["index"].Value, CultureInfo.InvariantCulture, out var i) && i < list.Count)
            {
                next = list[i];
            }

            node = next ?? throw new InvalidOperationException(
                $"{name}: the result of step '{code}' has no value at '{path[1..(segment.Index + segment.Length)]}'.");
        }

        return node;
    }

    private static bool IsInputRelative(string s) =>
        s.StartsWith(@"input\", StringComparison.OrdinalIgnoreCase) || s.StartsWith("input/", StringComparison.OrdinalIgnoreCase);

    private static string? DatasetRelative(string raw)
    {
        foreach (var prefix in new[] { @"{dataset}\", "{dataset}/" })
        {
            if (raw.StartsWith(prefix, StringComparison.Ordinal))
            {
                return raw[prefix.Length..];
            }
        }

        return null;
    }
}
