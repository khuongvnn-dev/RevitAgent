using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Look;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;

namespace RevitAgent.Core.Bridge;

/// <summary>
/// Gateway side of view_export_image: where the PNG may be written, the mistakes that need no Revit, and for a close look (ids or points)
/// the scale and the places of the elements, measured in the picture itself.
/// </summary>
public static class ViewExportImageSupport
{
    public const int DefaultPixelWidth = 1600;
    public const int MaxPixelWidth = PictureSize.Most;

    private const string Example = """{"ids":[123],"from":"section","look":"across"}""";
    private const string NotSeen = "nothing of its colour is in the picture: something stands before it, or it is too small here";

    // The tool is in the core profile, where every character counts: the answer explains itself, the rest is in tool-catalog.md.
    internal const string Description =
        "PNG of a view (default: active), or LOOK closely at what you made: ids, or points of an area, cropped, highlighted and to scale (sandbox copies only). Tells what is not visible and why.";

    internal static Schema Arguments(Schema s) => s
        .Raw("document", Plain("string"))
        .Raw("view_id", Plain("integer"))
        .Raw("name", Plain("string"))
        .Raw("ids", List(Plain("integer")))
        .Raw("points", List(List(Plain("number"))))
        .Raw("from", new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. LookWords.From.Select(f => (JsonNode)f)]) })
        .String("look", "Section: across or along the run, or [x,y].")
        .Raw("margin", Plain("number"))
        .Raw("units", Plain("string"))
        .Raw("detail", Plain("string"))
        .Raw("style", Plain("string"))
        .Raw("links", Plain("boolean"))
        .Raw("highlight", Plain("boolean"))
        .Raw("annotations", Plain("boolean"))
        .Raw("pixel_width", Plain("integer"))
        .Raw("save_path", Plain("string"));

    /// <summary>
    /// Resolves <c>save_path</c> inside the captures or runs folder (SANDBOX_VIOLATION otherwise; default: a new file in captures)
    /// and bounds <c>pixel_width</c>. The Bridge receives an absolute path it can write to directly.
    /// </summary>
    public static JsonObject Prepare(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var isLook = PrepareLook(args);
        args["save_path"] = ResolveSavePath(services.Paths, call.GetString("save_path"), services.Evidence, call.SessionId, call.GetInt("pid"));
        var usual = isLook ? PictureSize.Usual : DefaultPixelWidth;
        args["pixel_width"] = Math.Clamp(call.GetInt("pixel_width", usual) ?? usual, PictureSize.Fewest, MaxPixelWidth);
        return args;
    }

    public static string ResolveSavePath(AgentPaths paths, string? requested, Sandbox.EvidenceService? evidence = null, string? sessionId = null, int? pid = null)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            // The current run's evidence folder (session, then pid), else the captures folder.
            return evidence is not null && evidence.EvidenceDirFor(sessionId, pid) is { } dir
                ? evidence.DefaultPath(sessionId, pid, "view_export_image", null, ".png", dir)
                : Path.Combine(paths.CapturesDir, $"view_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
        }

        try
        {
            return UiPaths.NewImageFile(paths, requested, paths.CapturesDir); // a new .png only (CONFLICT when it exists)
        }
        catch (GatewayException ex) when (ex.Code == Contracts.Protocol.GatewayErrorCodes.PermissionDenied)
        {
            throw new GatewayException(Contracts.Protocol.GatewayErrorCodes.SandboxViolation, ex.Message, ex.Details);
        }
    }

    /// <summary>
    /// The call makes a temporary view, so its document must be a sandbox copy like that of a changing tool. A view as it is only gets
    /// exported, from any model.
    /// </summary>
    internal static bool IsLook(JsonObject prepared) => prepared.ContainsKey("ids") || prepared.ContainsKey("points");

    /// <summary>Checks the arguments of a close look. False when the call has none of them: it exports a view as it is.</summary>
    private static bool PrepareLook(JsonObject args)
    {
        foreach (var name in LookWords.Arguments.Where(a => args.ContainsKey(a) && !Given(a)).ToList())
        {
            args.Remove(name); // null, "" and [] mean "not given"
        }

        var used = LookWords.Arguments.Where(args.ContainsKey).ToList();
        if (used.Count == 0)
        {
            return false;
        }

        var problems = new List<string>();
        if (!Given("ids") && !Given("points"))
        {
            problems.Add($"{string.Join(", ", used)} only {(used.Count == 1 ? "goes" : "go")} with ids (elements to look at) or points (an area); a view named by view_id or name is exported as it is");
        }
        else if (Given("view_id") || Given("name"))
        {
            problems.Add("pass ids or points for a close look in a view of its own, or view_id or name for a view as it is, not both");
        }

        Numbers("ids", "element ids, e.g. [123,124]", n => n.GetValueKind() == JsonValueKind.Number || long.TryParse(n.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _));
        if (EditToolSupport.Parsed(args["points"]) is { } points)
        {
            var list = points as JsonArray ?? [];
            list = list is [JsonValue, ..] ? [list.DeepClone()] : (JsonArray)list.DeepClone(); // one point without the outer brackets
            args["points"] = list;
            if (list.Count == 0 || list.Any(p => p is not (JsonArray { Count: 2 or 3 } or JsonObject)))
            {
                problems.Add("points must be a list of [x,y,z], e.g. two corners of the area: [[0,0,0],[4000,3000,0]]");
            }
        }

        var from = Word("from", LookWords.From) ?? LookWords.Plan;
        args["from"] = from;
        Word("detail", LookWords.Details);
        if (Given("style") && EditVocabulary.VisualStyle(args["style"]!.ToString()) is null)
        {
            problems.Add($"style must be one of {string.Join(", ", EditVocabulary.VisualStyles.Select(s => s.Word))}");
        }

        if (Given("look"))
        {
            args["look"] = EditToolSupport.Parsed(args["look"])!.DeepClone();
            if (args["look"] is JsonValue && Word("look", [LookWords.Across, LookWords.Along]) is null)
            {
                problems.Add("or a direction [x,y] to look in, e.g. [0,1] = north");
            }

            if (from != LookWords.Section)
            {
                problems.Add("look only goes with from section");
            }
        }

        if (Given("units") && EditVocabulary.FeetPer(args["units"]!.ToString()) is null)
        {
            problems.Add($"units must be one of {string.Join(", ", EditVocabulary.LengthUnits)}");
        }
        else if (!Given("units") && (Given("points") || Given("margin")))
        {
            problems.Add($"units is required with points and margin ({string.Join(", ", EditVocabulary.LengthUnits)})");
        }

        return problems.Count == 0 ? true : throw GatewayException.Validation($"{string.Join("; ", problems)}. Nothing was exported. Example: {Example}");

        bool Given(string name) => args[name] is { } node && node is not JsonArray { Count: 0 } && node.ToString().Trim().Length > 0;

        string? Word(string name, string[] words)
        {
            if (!Given(name))
            {
                return null;
            }

            if (LookWords.Word(words, args[name]!.ToString()) is { } word)
            {
                args[name] = word;
                return word;
            }

            problems.Add($"{name} must be one of {string.Join(", ", words)}");
            return null;
        }

        void Numbers(string name, string what, Func<JsonNode, bool> isRight)
        {
            if (EditToolSupport.Parsed(args[name]) is { } node)
            {
                var list = node as JsonArray ?? [node.DeepClone()];
                args[name] = list.DeepClone();
                if (list.Any(i => i is not JsonValue v || !isRight(v)))
                {
                    problems.Add($"{name} must be a list of {what}");
                }
            }
        }
    }

    // ---- the answer ----

    /// <summary>
    /// Adds to the answer of a close look what only the picture tells: millimeters per pixel, where each element is (<c>at</c>), and which of
    /// them cannot be seen although Revit counts them as visible. An answer without a frame, of a view as it is, stays as it is.
    /// </summary>
    internal static JsonElement After(int pid, JsonElement result)
    {
        if (JsonNode.Parse(result.GetRawText()) is not JsonObject answer || answer["frame"] is not JsonObject frame || PathOf(result) is not { } path)
        {
            return result;
        }

        PixelMap map;
        try
        {
            map = PixelMap.Read(path);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Note(answer, $"the picture could not be read back ({ex.Message}), so its scale is not known");
            return JsonSerializer.SerializeToElement(answer);
        }

        Measure(answer, frame, map);
        return JsonSerializer.SerializeToElement(answer);
    }

    /// <summary>The picture of a close look, for the agent to see at once; null for a view as it is, whose answer only names the file.</summary>
    internal static byte[]? Picture(JsonElement result)
    {
        try
        {
            return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("frame", out _) && PathOf(result) is { } path ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // the answer names the file
        }
    }

    internal static void Measure(JsonObject answer, JsonObject frame, PixelMap map)
    {
        var (width, height) = (frame["width"]!.GetValue<double>(), frame["height"]!.GetValue<double>());
        var visible = answer["visible"] as JsonArray ?? [];
        var found = PictureFrame.Find(map, width, height);
        if (found is null)
        {
            Note(answer, "the frame was not found in the picture: do not measure in it");
        }
        else
        {
            var millimeters = (EditVocabulary.FeetPer(frame["units"]?.ToString()) ?? 1) * 304.8;
            frame["mm_per_pixel"] = Math.Round(found.MillimetersPerPixel(width * millimeters), 4);
            frame["pixels"] = Ints([(int)Math.Round(found.Left), (int)Math.Round(found.Top), (int)Math.Round(found.Right), (int)Math.Round(found.Bottom)]);
            if (!found.IsMeasured)
            {
                Note(answer, "the border of the frame is not in the picture; the scale takes the whole picture as the frame, which has the same sides");
            }
        }

        var color = (answer["highlight"] as JsonArray)?.Select(c => c!.GetValue<int>()).ToArray() is [var r, var g, var b] ? Color.FromArgb(r, g, b) : (Color?)null;
        var behind = new List<JsonNode>();
        foreach (var row in visible.OfType<JsonObject>().ToList())
        {
            var isHighlighted = row["highlighted"]?.GetValue<bool>() == true;
            var box = (row["box"] as JsonArray)?.Select(v => v!.GetValue<double>()).ToArray();
            row.Remove("highlighted");
            row.Remove("box");
            if (found is null || box is not { Length: 4 })
            {
                continue;
            }

            var pixels = found.Pixels(box, width, height, map);
            row["at"] = Ints(pixels);
            if (isHighlighted && color is { } ink && !PictureFrame.Has(map, pixels, ink))
            {
                visible.Remove(row);
                behind.Add(row["id"]!.DeepClone());
            }
        }

        if (answer["area"] is JsonObject area)
        {
            if (found is not null && (area["box"] as JsonArray)?.Select(v => v!.GetValue<double>()).ToArray() is { Length: 4 } place)
            {
                area.Remove("box");
                area["at"] = Ints(found.Pixels(place, width, height, map));
            }
            else
            {
                answer.Remove("area");
            }
        }

        if (behind.Count > 0)
        {
            var hidden = answer["not_visible"] as JsonArray ?? [];
            answer["not_visible"] = hidden.Parent is null ? hidden : hidden.DeepClone();
            ((JsonArray)answer["not_visible"]!).Add(new JsonObject { ["ids"] = new JsonArray([.. behind]), ["reason"] = NotSeen });
        }
    }

    private static void Note(JsonObject answer, string text)
    {
        if (answer["notes"] is not JsonArray notes)
        {
            answer["notes"] = notes = [];
        }

        notes.Add(text);
    }

    private static string? PathOf(JsonElement result) => result.TryGetProperty("path", out var path) && path.GetString() is { Length: > 0 } text && File.Exists(text) ? text : null;

    private static JsonArray Ints(int[] values) => new([.. values.Select(v => (JsonNode)v)]);

    private static JsonObject Plain(string type) => new() { ["type"] = type };

    private static JsonObject List(JsonObject items) => new() { ["type"] = "array", ["items"] = items };
}
