using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Composition;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Families;

/// <summary>family_search: finds families that exist, so that an agent does not draw what it could load.</summary>
public sealed class FamilySearchTool : GatewayTool
{
    private const int MaxTypes = 8;
    private static readonly TimeSpan HeaderTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ModelTime = TimeSpan.FromSeconds(240);

    private readonly FamilyFiles _files;
    private readonly IFamilyPlaces _places;
    private readonly ActionGuard _guard;
    private readonly GatewayPolicy _policy;

    public FamilySearchTool(FamilyFiles files, IFamilyPlaces places, ActionGuard guard, GatewayPolicy policy)
    {
        _files = files;
        _places = places;
        _guard = guard;
        _policy = policy;
    }

    public override string Name => "family_search";

    public override string Description =>
        "Find families (doors, furniture, lamps, fittings...) in the open model, the family folders of this machine and the sample models of Revit. " +
        "Use it before you draw an object as a solid. Load a hit with model_create_elements kind family.";

    public override ToolPermission Permission => ToolPermission.Read;

    public override TimeSpan Timeout => TimeSpan.FromSeconds(600);

    protected override Schema BuildSchema() => Schema.Object()
        .Pid()
        .StringArray("words", "Any of them: synonyms, also in other languages, e.g. [sliding door, shoji].")
        .String("category", "Doors or OST_Doors.")
        .StringArray("places", "More folders or .rvt files.")
        .Boolean("read_models", "Also open copies of the model files in not_read: about a minute each, once.", defaultValue: false)
        .Integer("limit", "Max items.", defaultValue: 40, minimum: 1, maximum: 200);

    private sealed record Hit(int Score, int Order, string Where, string? Path, FamilyEntry Family);

    public override async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var pid = call.RequireInt("pid");
        var query = new FamilyQuery(call.GetStringList("words"), call.GetString("category"));
        if (query.IsEmpty)
        {
            throw GatewayException.Validation("Pass words, e.g. [\"sliding door\", \"shoji\"], or a category, e.g. Doors.");
        }

        var limit = call.GetLimit(defaultValue: 40, max: 200);
        var more = call.GetStringList("places");
        if (more.FirstOrDefault(p => !Path.IsPathFullyQualified(p) || !(FamilyFolders.IsModel(p) ? File.Exists(p) : Directory.Exists(p))) is { } wrong)
        {
            throw GatewayException.Validation($"'{wrong}' in places is not the full path of a folder or an .rvt file.");
        }

        void EnsureMayOpenModels()
        {
            if (_policy.MaxPermission < ToolPermission.Write)
            {
                throw GatewayException.Denied($"read_models opens copies of model files in Revit, which needs permission '{ToolPermission.Write}'; the gateway currently allows up to '{_policy.MaxPermission}'. Search without it, or ask the owner.");
            }
        }

        var readable = call.GetBool("read_models");
        if (readable)
        {
            EnsureMayOpenModels();
        }

        var year = _files.YearOf(pid);
        var hits = new List<Hit>();
        void Add(int order, string where, string? path, FamilyEntry family, string? folder = null)
        {
            var here = where != "model" && hits.Exists(h => h.Where == "model" && string.Equals(h.Family.Name, family.Name, StringComparison.OrdinalIgnoreCase)); // loaded already
            if (!here && query.Score(family, folder) is > 0 and var score)
            {
                hits.Add(new Hit(score, order, where, path, family));
            }
        }

        var open = await _files.ReadOpenAsync(pid, null, cancellationToken).ConfigureAwait(false);
        foreach (var family in open.Families)
        {
            Add(0, "model", null, family);
        }

        var clock = Stopwatch.StartNew();
        var folders = FamilyFolders.WithoutNested(more.Where(p => !FamilyFolders.IsModel(p)).Concat(_places.Folders(year)));
        var files = 0;
        foreach (var folder in folders)
        {
            foreach (var file in FamilyFolders.Files(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                files++;
                if (FamilyFolders.Read(file, year, mayRead: clock.Elapsed < HeaderTime) is { } family)
                {
                    Add(1, "file", file, family, Path.GetDirectoryName(Path.GetRelativePath(folder, file)));
                }
            }
        }

        var models = more.Where(FamilyFolders.IsModel).Concat(_places.Models(year)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var notRead = new List<string>();
        var failed = new List<string>();
        clock.Restart();
        foreach (var model in models)
        {
            var families = _files.Known(model, year);
            if (families is null && !more.Contains(model, StringComparer.OrdinalIgnoreCase) && _files.Refused(model, year) is { } refused)
            {
                failed.Add($"{model}: {refused} (Not tried again unless you pass it in places.)");
                continue;
            }

            if (families is null && readable && clock.Elapsed < ModelTime)
            {
                EnsureMayOpenModels(); // the owner may have lowered the ceiling since the last model
                _guard.EnsureGrant(Name, pid); // a Revit of the user is busy for minutes
                try
                {
                    families = await _files.ReadAsync(pid, model, cancellationToken).ConfigureAwait(false);
                }
                catch (GatewayException ex)
                {
                    failed.Add($"{model}: {ex.Message}");
                    readable = ex.Code is GatewayErrorCodes.ValidationFailed or GatewayErrorCodes.Conflict or GatewayErrorCodes.Internal; // else it is Revit, not this file: keep what was found
                    continue;
                }
            }

            if (families is null)
            {
                notRead.Add(model);
                continue;
            }

            foreach (var family in families)
            {
                Add(2, "model_file", model, family);
            }
        }

        var shown = hits.OrderByDescending(h => h.Score).ThenBy(h => h.Order).ThenBy(h => h.Family.Name, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
        var result = new Dictionary<string, object?>
        {
            ["found"] = hits.Count,
            ["families"] = shown.Select(h => Row(h)).ToList(),
            ["searched"] = new { families_in_model = open.Families.Count, rfa_files = files, folders, model_files = models.Count - notRead.Count - failed.Count },
        };
        if (notRead.Count > 0)
        {
            result["not_read"] = notRead;
        }

        if (failed.Count > 0)
        {
            result["not_readable"] = failed;
        }

        result["next"] = Next(shown.Exists(h => h.Path is not null), notRead.Count, _policy.AllowOnlineFamilies);
        return ToolResult.Json(result);
    }

    private static Dictionary<string, object?> Row(Hit hit)
    {
        var row = new Dictionary<string, object?> { ["name"] = hit.Family.Name };
        if (hit.Family.Category is not null)
        {
            row["category"] = hit.Family.Category;
        }

        row["where"] = hit.Where;
        if (hit.Path is not null)
        {
            row["path"] = hit.Path;
        }

        if (hit.Family.Types.Count > 0)
        {
            row["types"] = hit.Family.Types.Take(MaxTypes).ToList();
            row["type_count"] = hit.Family.TypeCount;
        }

        return row;
    }

    /// <summary>The steps left, in their order: load a hit, read the other model files, Autodesk's library, simple shapes last.</summary>
    internal static string Next(bool loadable, int notRead, bool online) =>
        (loadable ? "Load a hit that is not in the model: model_create_elements item {kind: family, path, name}; place it with kind family_instance, other sizes with kind family_type. " : string.Empty) +
        "If nothing fits: " +
        (notRead > 0 ? $"call again with read_models=true ({notRead} model files were not read yet); " : string.Empty) +
        (online ? "then family_load_online; " : "Autodesk's online library is switched off (the owner can switch it on in Settings); ") +
        "last of all kind solid, and name in your report every object that is only made of simple shapes.";
}

/// <summary>Registers what the family tools share.</summary>
public sealed class FamilyModule : IGatewayModule
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddSingleton<IFamilyPlaces, SystemFamilyPlaces>();
        services.TryAddSingleton<FamilyFiles>();
    }
}
