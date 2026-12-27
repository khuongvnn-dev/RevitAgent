using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Families;

/// <summary>The families of an open model, and the journal file its Revit writes.</summary>
/// <param name="TellsValues">False for the Bridge of an older version, which knows only names.</param>
public sealed record OpenModelFamilies(IReadOnlyList<FamilyEntry> Families, string? Journal, bool TellsValues = true);

/// <summary>What is remembered of a model file.</summary>
/// <param name="Version">Version of the file on disk. At first it was the bare list of the families, with names only.</param>
/// <param name="Detailed">With part types, values, lookup tables and connectors.</param>
public sealed record FamilyIndex(int Version, bool Detailed, IReadOnlyList<FamilyEntry> Families)
{
    public const int Current = 4;
}

/// <summary>
/// Reads families through Revit: those of the open model, and those inside another model file. Such a file is never opened itself: a
/// copy is, in the background, and it is deleted again. What a file holds is remembered, and a family taken out of it is kept as an .rfa
/// file (both below runs\families), so a file is opened only once for each.
/// </summary>
public sealed class FamilyFiles
{
    private static readonly TimeSpan ReadTime = TimeSpan.FromSeconds(280);
    private static readonly TimeSpan LeftBehind = TimeSpan.FromMinutes(30);
    private const long SpareBytes = 1L << 30;
    private static readonly JsonSerializerOptions IndexFormat = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly AgentPaths _paths;
    private readonly IRevitProcessProbe _probe;
    private readonly BridgeForwardingTool _list;
    private readonly BridgeForwardingTool _open;

    public FamilyFiles(BridgeClient client, BridgeToolServices services, IRevitProcessProbe probe, IRevitReadiness? readiness = null)
    {
        _paths = services.Paths;
        _probe = probe;
        // Only opening a file may answer dialogs: a list of the open model has no business with what its user is asked.
        // Opening acts on the Revit of its user, so the grant and the ceiling are checked when it happens: a big file is copied for minutes before.
        BridgeForwardingTool Tool(bool opens) => new(
            new BridgeToolDefinition(BridgeToolNames.FamilyRead, opens ? ToolPermission.Write : ToolPermission.Read, string.Empty, s => s, (int)ReadTime.TotalSeconds, WatchDialogs: opens), client, services, readiness);
        _list = Tool(opens: false);
        _open = Tool(opens: true);
    }

    /// <summary>In the sandbox, the only place where a Revit of the gateway may save a file.</summary>
    private string Folder => Path.Combine(_paths.RunsDir, "families");

    public int YearOf(int pid) =>
        _probe.Get(pid) is { IsRevit: true, Year: { } year } ? year : throw GatewayException.NotFound($"No Revit runs with pid {pid} (revit_list_instances).");

    /// <summary>The loadable families of an open model.</summary>
    /// <param name="valuesOf">Only these families (<see cref="FamilyEntry.Id"/>), with their details; null = all, without.</param>
    public async Task<OpenModelFamilies> ReadOpenAsync(int pid, string? document, CancellationToken cancellationToken, IReadOnlyCollection<long>? valuesOf = null)
    {
        var args = new JsonObject { ["document"] = document };
        if (valuesOf is not null)
        {
            args["values"] = true;
            args["ids"] = new JsonArray(valuesOf.Select(id => (JsonNode)id).ToArray());
        }

        var result = await CallAsync(_list, pid, args, cancellationToken).ConfigureAwait(false);
        return new OpenModelFamilies(Families(result), result.TryGetProperty("journal", out var journal) ? journal.GetString() : null, result.TryGetProperty("with_values", out _));
    }

    /// <summary>
    /// The families of a model file that was read before and has not changed since; null = not read yet by this version of Revit. A file that
    /// an older version of the gateway read gives names only; one that a newer version wrote is read again.
    /// </summary>
    public FamilyIndex? Known(string model, int year)
    {
        var index = IndexFile(Key(model, year));
        try
        {
            if (!File.Exists(index))
            {
                return null;
            }

            var text = File.ReadAllText(index);
            if (text.TrimStart().StartsWith('['))
            {
                return new FamilyIndex(1, false, JsonSerializer.Deserialize<List<FamilyEntry>>(text)!);
            }

            return JsonSerializer.Deserialize<FamilyIndex>(text) is { Version: FamilyIndex.Current, Families: not null } known ? known : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null; // read it again
        }
    }

    /// <summary>Why this version of Revit could not read the file (too new, or too slow), so that it is not copied and opened for nothing each time.</summary>
    public string? Refused(string model, int year)
    {
        var file = RefusedFile(Key(model, year));
        return File.Exists(file) ? File.ReadAllText(file) : null;
    }

    public async Task<IReadOnlyList<FamilyEntry>> ReadAsync(int pid, string model, CancellationToken cancellationToken)
    {
        var key = Key(model, YearOf(pid));
        try
        {
            return Families(await OpenCopyAsync(pid, model, key, [], cancellationToken).ConfigureAwait(false));
        }
        catch (GatewayException ex) when (ex.Code is GatewayErrorCodes.ValidationFailed or GatewayErrorCodes.Timeout)
        {
            await File.WriteAllTextAsync(RefusedFile(key), ex.Message, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// model_create_elements, kind family: takes the family <c>name</c> out of the model file in <c>path</c> and puts the .rfa file it became
    /// into the item, which the Bridge then loads as any other.
    /// </summary>
    public async Task ResolveAsync(int pid, JsonObject args, CancellationToken cancellationToken)
    {
        var items = (args["items"] as JsonArray)?.OfType<JsonObject>().Where(i => Text(i, "kind") == "family" && Text(i, "path") is { } p && FamilyFolders.IsModel(p)).ToList();
        foreach (var file in (items ?? []).GroupBy(i => Text(i, "path")!, StringComparer.OrdinalIgnoreCase))
        {
            if (!Path.IsPathFullyQualified(file.Key) || !File.Exists(file.Key))
            {
                throw GatewayException.Validation($"There is no file '{file.Key}'. Pass the full path of an .rfa file, or of an .rvt file and the name of a family in it (family_search lists both).");
            }

            var key = Key(file.Key, YearOf(pid));
            var folder = Path.Combine(Folder, key);
            string Target(string name) => Path.Combine(folder, string.Join("_", name.Split(Path.GetInvalidFileNameChars())) + ".rfa");
            var missing = file.Select(i => Text(i, "name")!).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !File.Exists(Target(n))).ToList();
            if (missing.Count > 0)
            {
                var result = await OpenCopyAsync(pid, file.Key, key, missing, cancellationToken).ConfigureAwait(false);
                var failed = result.GetProperty("exported").EnumerateArray().Where(e => e.TryGetProperty("error", out _))
                    .Select(e => $"'{e.GetProperty("name").GetString()}': {e.GetProperty("error").GetString()}").ToList();
                if (failed.Count > 0)
                {
                    throw GatewayException.Validation($"Nothing was created. '{file.Key}' gave no family for {string.Join("; ", failed)}. family_search lists the families of the file.");
                }
            }

            foreach (var item in file)
            {
                item["path"] = Target(Text(item, "name")!);
                item.Remove("name");
            }
        }
    }

    /// <param name="key">Of the file before it is copied: what comes from an older content must not be kept under a newer key.</param>
    private async Task<JsonElement> OpenCopyAsync(int pid, string model, string key, IReadOnlyList<string> export, CancellationToken cancellationToken)
    {
        var index = IndexFile(key);
        var copy = Path.Combine(Folder, $"copy-{Guid.NewGuid():N}.rvt");
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        foreach (var old in Directory.EnumerateFiles(Folder, "copy-*").Where(f => DateTime.UtcNow - File.GetCreationTimeUtc(f) > LeftBehind))
        {
            Delete(old); // Revit still held it when its call ran out of time
        }

        if (new DriveInfo(Path.GetPathRoot(copy)!).AvailableFreeSpace < new FileInfo(model).Length + SpareBytes)
        {
            throw new GatewayException(GatewayErrorCodes.Conflict, $"There is not enough free space on {Path.GetPathRoot(copy)} for a copy of '{model}'.");
        }

        try
        {
            try
            {
                await Task.Run(() => File.Copy(model, copy), cancellationToken).ConfigureAwait(false);
                File.SetAttributes(copy, FileAttributes.Normal); // the sample models are read-only
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new GatewayException(GatewayErrorCodes.Conflict, $"'{model}' cannot be copied: {ex.Message}", null, ex);
            }

            var args = new JsonObject { ["file"] = copy, ["values"] = true };
            if (export.Count > 0)
            {
                args["export"] = new JsonArray(export.Select(n => (JsonNode)n).ToArray());
                args["folder"] = Path.Combine(Folder, key);
            }

            var result = await CallAsync(_open, pid, args, cancellationToken).ConfigureAwait(false);
            var known = new FamilyIndex(FamilyIndex.Current, WithValues(result), Families(result));
            await File.WriteAllTextAsync(index, JsonSerializer.Serialize(known, IndexFormat), CancellationToken.None).ConfigureAwait(false);
            Delete(RefusedFile(key));
            return result;
        }
        finally
        {
            Delete(copy);
        }
    }

    private static async Task<JsonElement> CallAsync(BridgeForwardingTool tool, int pid, JsonObject args, CancellationToken cancellationToken)
    {
        args["pid"] = pid;
        var result = await tool.ExecuteAsync(new ToolCall(tool.Name, JsonSerializer.SerializeToElement(args)), cancellationToken).ConfigureAwait(false);
        return result.Structured!.Value;
    }

    private static List<FamilyEntry> Families(JsonElement result) =>
        result.GetProperty("families").EnumerateArray().Select(f => new FamilyEntry(
            f.GetProperty("name").GetString()!,
            f.GetProperty("category").GetString(),
            f.GetProperty("builtin").GetString(),
            f.GetProperty("types").EnumerateArray().Select(t => t.GetString()!).ToList(),
            f.GetProperty("type_count").GetInt32())
        {
            Id = f.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : null,
            Part = f.TryGetProperty("part", out var part) ? part.GetString() ?? PartTypes.None : null,
            Details = FamilyDetails.FromBridge(f),
        }).ToList();

    private static bool WithValues(JsonElement result) => result.TryGetProperty("with_values", out var with) && with.GetBoolean();

    private string IndexFile(string key) => Path.Combine(Folder, "index", key + ".json");

    private string RefusedFile(string key) => Path.Combine(Folder, "index", key + ".refused.txt");

    /// <summary>The same file under the same path, for one version of Revit; another size or date is another file.</summary>
    private static string Key(string model, int year)
    {
        var info = new FileInfo(model);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"));
        return $"{Path.GetFileNameWithoutExtension(model)}-{Convert.ToHexString(hash)[..8]}-R{year}";
    }

    private static string? Text(JsonObject item, string name) => item[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Revit still holds it, e.g. after a timeout: it stays in the sandbox folder.
        }
    }
}
