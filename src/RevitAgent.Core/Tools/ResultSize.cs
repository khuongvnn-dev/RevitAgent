using System.Text.Json;
using System.Text.Json.Nodes;

namespace RevitAgent.Core.Tools;

/// <summary>
/// Shortens the JSON text of a tool result that is over the limit. Whole items are dropped from the end of the longest list (one is
/// always kept, so that paging gets on), a long text is cut inside. The answer stays valid JSON with true counters: a
/// <c>returned*</c> next to a shortened list is corrected, <c>truncated</c> is true, and <c>size_limit</c> says what is missing and
/// which offset comes next. <c>total</c> and <c>count</c> keep the numbers from before.
/// </summary>
internal static class ResultSize
{
    /// <summary>Room for the properties added to a shortened result.</summary>
    private const int Reserve = 600;

    /// <summary>A part shorter than this is not worth cutting.</summary>
    private const int MinPart = 200;

    private const int MaxRounds = 20;

    public static string Fit(string json, int max)
    {
        if (json.Length <= max)
        {
            return json;
        }

        var parsed = JsonNode.Parse(json);
        return Shorten(parsed as JsonObject ?? new JsonObject { ["items"] = parsed }, max)
            ?? Shorten(new JsonObject { ["text"] = json }, max)!; // no long list or text in it: its beginning, as text
    }

    /// <summary>The JSON of <paramref name="root"/> within <paramref name="max"/> characters, or null when nothing in it is long enough to cut.</summary>
    private static string? Shorten(JsonObject root, int max)
    {
        var text = Write(root);
        var cuts = new Dictionary<string, string>();
        var lengths = new Dictionary<string, int>();
        for (var round = 0; text.Length > (cuts.Count == 0 ? max : max - Reserve); round++)
        {
            if (round == MaxRounds || !Cut(root, string.Empty, text.Length - (max - Reserve), cuts, lengths))
            {
                return null;
            }

            text = Write(root);
        }

        if (cuts.Count == 0)
        {
            return text; // writing it again was enough (it had long escapes)
        }

        var what = string.Join("; ", cuts.Values.Take(3));
        root["truncated"] = true;
        root["size_limit"] = $"Shortened to {max} characters: {(what.Length > 300 ? what[..300] + "…" : what)}. To get the rest, ask for less at a time (smaller limit, fewer fields, a filter).";
        return Write(root);
    }

    /// <summary>Takes about <paramref name="excess"/> characters out of the longest part of <paramref name="node"/> that can be cut.</summary>
    private static bool Cut(JsonNode node, string path, int excess, Dictionary<string, string> cuts, Dictionary<string, int> lengths)
    {
        foreach (var (key, child, length) in Parts(node).OrderByDescending(p => p.Length).ToList())
        {
            if (length < MinPart)
            {
                return false;
            }

            var childPath = key is string name ? (path.Length == 0 ? name : $"{path}.{name}") : $"{path}[{key}]";
            if (child is JsonArray { Count: > 1 } list)
            {
                var before = list.Count;
                for (var removed = 0; list.Count > 1 && removed < excess; list.RemoveAt(list.Count - 1))
                {
                    removed += Write(list[^1]).Length + 1;
                }

                lengths.TryAdd(childPath, before);
                var next = CorrectCounters(node as JsonObject, before, list.Count);
                cuts[childPath] = $"{childPath} holds {list.Count} of {lengths[childPath]} items{(next is null ? string.Empty : $" (continue with offset {next})")}";
                return true;
            }

            if (child is JsonValue value && value.TryGetValue<string>(out var text))
            {
                var beginning = Beginning(text, length - excess - 1); // one for the ellipsis
                Set(node, key, beginning + "…");
                lengths.TryAdd(childPath, text.Length);
                cuts[childPath] = $"{childPath} was cut to {beginning.Length} of {lengths[childPath]} characters";
                return true;
            }

            if (child is JsonObject or JsonArray && Cut(child, childPath, excess, cuts, lengths))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The longest beginning of <paramref name="text"/> that takes at most <paramref name="max"/> characters as a JSON string (escapes make it longer).</summary>
    private static string Beginning(string text, int max)
    {
        var fits = 0;
        for (var tooMuch = Math.Clamp(max, 0, text.Length) + 1; tooMuch - fits > 1;)
        {
            var middle = (fits + tooMuch) / 2;
            if (Write(JsonValue.Create(text[..middle])).Length <= max)
            {
                fits = middle;
            }
            else
            {
                tooMuch = middle;
            }
        }

        return text[..(fits > 0 && char.IsHighSurrogate(text[fits - 1]) ? fits - 1 : fits)];
    }

    /// <summary>Corrects what <paramref name="owner"/> says about its shortened list; returns the offset of the next page when it has one.</summary>
    private static long? CorrectCounters(JsonObject? owner, int before, int now)
    {
        if (owner is null)
        {
            return null;
        }

        foreach (var (name, value) in owner.ToList())
        {
            if (name.StartsWith("returned", StringComparison.Ordinal) && Number(value) == before)
            {
                owner[name] = now;
            }
            else if (name == "truncated")
            {
                owner[name] = true;
            }
        }

        return Number(owner["offset"]) + now;
    }

    private static long? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;

    private static IEnumerable<(object Key, JsonNode? Child, int Length)> Parts(JsonNode node) => node is JsonObject obj
        ? obj.Select(p => ((object)p.Key, p.Value, Write(p.Value).Length))
        : ((JsonArray)node).Select((item, i) => ((object)i, item, Write(item).Length));

    private static void Set(JsonNode node, object key, string text)
    {
        if (key is string name)
        {
            node[name] = text;
        }
        else
        {
            node[(int)key] = text;
        }
    }

    private static string Write(JsonNode? node) => node is null ? "null" : node.ToJsonString(GatewayJson.Options);
}
