using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Composition;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Families;

/// <summary>
/// family_search: finds families that exist, so that an agent does not draw what it could load, and shows their sizes, so that it does not
/// take one that does not fit.
/// </summary>
public sealed class FamilySearchTool : GatewayTool
{
    private const int MaxTypes = 8;

    /// <summary>For each family when many are shown with their sizes.</summary>
    private const int MaxTypesOfMany = 3;

    /// <summary>So few hits are shown with their sizes without being asked.</summary>
    private const int FewHits = 5;

    /// <summary>So many families are measured against needs in one call.</summary>
    private const int MaxMeasured = 300;

    private static readonly TimeSpan HeaderTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DetailTime = TimeSpan.FromSeconds(30);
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
        "Find families (doors, furniture, lamps, fittings...) and their sizes in the open model, the family folders of this machine and the sample models of Revit. " +
        "Use it before you draw an object as a solid. Load a hit: model_create_elements kind family.";

    public override ToolPermission Permission => ToolPermission.Read;

    public override TimeSpan Timeout => TimeSpan.FromSeconds(600);

    protected override Schema BuildSchema() => Schema.Object()
        .Pid()
        .StringArray("words", "Any of them: synonyms, also in other languages, e.g. [sliding door, shoji].")
        .String("category", "Doors or OST_Doors.")
        .String("part", "Part type, in any language: elbow, tee, cross, transition, tap, union, cap, valve...")
        .AnyObject("needs", "Sizes a type must have, e.g. {Width: 900} or {Diameter: 100, Branch: 40}: gives nearest types and difference.")
        .String("units", "Of needs and answer.", enumValues: EditVocabulary.LengthUnits)
        .Boolean("values", "Show sizes; default: up to 5 hits.")
        .StringArray("places", "More folders or .rvt files.")
        .Boolean("read_models", "Also open copies of the model files in not_read: about a minute each, once.", defaultValue: false)
        .Integer("limit", "Max items.", defaultValue: 40, minimum: 1, maximum: 200);

    private sealed record Hit(int Score, int Order, string Where, string? Path, FamilyEntry Family, SizeFit? Fit = null);

    public override async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var pid = call.RequireInt("pid");
        var query = new FamilyQuery(call.GetStringList("words"), call.GetString("category"), Parts(call.GetString("part")));
        if (query.IsEmpty)
        {
            throw GatewayException.Validation("Pass words, e.g. [\"sliding door\", \"shoji\"], a category, e.g. Doors, or a part, e.g. tee.");
        }

        var unit = Unit(call);
        var needs = call.Raw("needs") is { } wanted ? SizeNeed.Parse(wanted, unit) : [];
        var values = call.Has("values") ? call.GetBool("values") : (bool?)null;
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
        var partless = 0;
        void Add(int order, string where, string? path, FamilyEntry family, string? folder = null)
        {
            var here = where != "model" && hits.Exists(h => h.Where == "model" && string.Equals(h.Family.Name, family.Name, StringComparison.OrdinalIgnoreCase)); // loaded already
            if (!here && query.Score(family, folder) is > 0 and var score)
            {
                hits.Add(new Hit(score, order, where, path, family));
            }
            else if (!here && query.MissesPart(family, folder))
            {
                partless++;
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
        var late = 0;
        foreach (var folder in folders)
        {
            foreach (var file in FamilyFolders.Files(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                files++;
                var inTime = clock.Elapsed < HeaderTime;
                if (FamilyFolders.Read(file, year, mayRead: inTime) is { } family)
                {
                    late += !inTime && family is { Category: null, Types.Count: 0 } ? 1 : 0;
                    Add(1, "file", file, family, Path.GetDirectoryName(Path.GetRelativePath(folder, file)));
                }
            }
        }

        var models = more.Where(FamilyFolders.IsModel).Concat(_places.Models(year)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var notRead = new List<string>();
        var failed = new List<string>();
        var namesDo = !query.NeedsPart && needs.Count == 0;
        clock.Restart();
        foreach (var model in models)
        {
            // A file that was read before part types and values were kept is enough for a search by name, else it is read once more.
            var known = _files.Known(model, year);
            var outdated = known is { Detailed: false } && open.TellsValues && (!namesDo || values == true);
            var families = outdated ? null : known?.Families;
            var problem = families is null && !more.Contains(model, StringComparer.OrdinalIgnoreCase) && _files.Refused(model, year) is { } refused
                ? $"{refused} (Not tried again unless you pass it in places.)"
                : null;
            if (families is null && problem is null && readable && clock.Elapsed < ModelTime)
            {
                EnsureMayOpenModels(); // the owner may have lowered the ceiling since the last model
                _guard.EnsureGrant(Name, pid); // a Revit of the user is busy for minutes
                try
                {
                    families = await _files.ReadAsync(pid, model, cancellationToken).ConfigureAwait(false);
                }
                catch (GatewayException ex)
                {
                    problem = ex.Message;
                    readable = ex.Code is GatewayErrorCodes.ValidationFailed or GatewayErrorCodes.Conflict or GatewayErrorCodes.Internal; // else it is Revit, not this file: keep what was found
                }
            }

            if (problem is not null)
            {
                failed.Add($"{model}: {problem}");
            }
            else if (families is null)
            {
                notRead.Add(model);
            }

            foreach (var family in families ?? (namesDo ? known?.Families : null) ?? [])
            {
                Add(2, "model_file", model, family);
            }
        }

        var notes = new List<string>();
        if (!open.TellsValues && (!namesDo || values == true))
        {
            notes.Add("The Bridge in this Revit is older than the gateway: it tells no part types and sizes. Ask the user to update the Bridge and restart Revit.");
        }

        if (partless > 0)
        {
            notes.Add($"The part type of {partless} more families is not known (not read, or written in another language): search them by words.");
        }

        if (late > 0)
        {
            notes.Add($"{late} family files were not read in time, only their names: call again, what was read is remembered.");
        }

        hits = hits.OrderByDescending(h => h.Score).ThenBy(h => h.Order).ThenBy(h => h.Family.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var allMeasured = partless + late + notRead.Count + failed.Count == 0;
        if (needs.Count > 0)
        {
            (hits, var complete) = await MeasureAsync(pid, hits, needs, open.TellsValues, notes, cancellationToken).ConfigureAwait(false);
            allMeasured &= complete;
        }

        var shown = hits.Take(limit).ToList();
        var withSizes = values ?? hits.Count <= FewHits;
        if (withSizes)
        {
            shown = await WithDetailsAsync(pid, shown, open.TellsValues, notes, cancellationToken).ConfigureAwait(false);
        }
        else if (values is null && shown.Exists(h => OpeningTypes.Is(h.Family)))
        {
            var read = new Queue<Hit>(await WithDetailsAsync(pid, shown.Where(h => OpeningTypes.Is(h.Family)).ToList(), open.TellsValues, notes, cancellationToken).ConfigureAwait(false));
            shown = shown.Select(h => OpeningTypes.Is(h.Family) ? read.Dequeue() : h).ToList();
        }

        var result = new Dictionary<string, object?>
        {
            ["found"] = hits.Count,
            ["families"] = shown.Select(h => Row(h, unit, withSizes, shown.Count > 2 * FewHits ? MaxTypesOfMany : MaxTypes)).ToList(),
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

        if (notes.Count > 0)
        {
            result["notes"] = notes;
        }

        var noneFits = needs.Count > 0 && !hits.Exists(h => h.Fit!.Fits);
        result["next"] = (noneFits ? SizeGaps.NoneFits(allMeasured) : string.Empty) + Next(shown.Exists(h => h.Path is not null), notRead.Count, _policy.AllowOnlineFamilies);
        return ToolResult.Json(result);
    }

    private static IReadOnlySet<string>? Parts(string? part)
    {
        if (string.IsNullOrWhiteSpace(part))
        {
            return null;
        }

        return PartTypes.Meaning(part) is { Count: > 0 } parts ? parts : throw GatewayException.Validation($"Unknown part '{part}'. Use one of: {PartTypes.Examples}.");
    }

    private static SizeUnit Unit(ToolCall call)
    {
        var word = call.GetString("units");
        if (string.IsNullOrWhiteSpace(word) && call.Has("needs"))
        {
            throw GatewayException.Validation($"needs is given without units. Pass units: {string.Join(", ", EditVocabulary.LengthUnits)}.");
        }

        return string.IsNullOrWhiteSpace(word) ? new SizeUnit("mm")
            : EditVocabulary.FeetPer(word) is not null ? new SizeUnit(word)
            : throw GatewayException.Validation($"Unknown units '{word}'. Use one of: {string.Join(", ", EditVocabulary.LengthUnits)}.");
    }

    /// <summary>
    /// The families that have the needed sizes, the nearest first. Those that call them otherwise or have none are only counted. Complete:
    /// every type of every hit was measured.
    /// </summary>
    private async Task<(List<Hit> Hits, bool Complete)> MeasureAsync(int pid, List<Hit> hits, IReadOnlyList<SizeNeed> needs, bool ofModel, List<string> notes, CancellationToken cancellationToken)
    {
        if (hits.Count > MaxMeasured)
        {
            notes.Add($"Only the first {MaxMeasured} of {hits.Count} families were measured: pass a category, a part or other words.");
        }

        var measured = await WithDetailsAsync(pid, hits.Take(MaxMeasured).ToList(), ofModel, notes, cancellationToken).ConfigureAwait(false);
        var fitted = measured.Select(h => h with { Fit = SizeFinder.Find(h.Family, needs) }).ToList();
        var gaps = SizeGaps.Describe(fitted.Where(h => h.Fit?.Fits != true).Select(h => h.Family).ToList());
        if (gaps is not null)
        {
            notes.Add($"Not all sizes were measured: {gaps}.");
        }

        var without = fitted.Where(h => h.Fit is null && SizeGaps.Of(h.Family).Count == 0).ToList();
        if (without.Count > 0)
        {
            var names = without.SelectMany(h => LengthsOf(h.Family.Details!).Concat(h.Family.Details!.OnInstances.Where(p => p.Kind == FamilyFacts.Length).Select(p => p.Name + " (on each instance)")))
                .GroupBy(n => n).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Key).ToList();
            notes.Add($"{without.Count} more families have no {string.Join(", ", needs.Select(n => n.Name))} on their types or in a table"
                + (names.Count > 0 ? "; their sizes are called " + string.Join(", ", names) + "." : " (the size is fixed, or each instance has its own)."));
        }

        var ranked = fitted.Where(h => h.Fit is not null).OrderBy(h => !h.Fit!.Fits ? 2 : h.Fit.Joined.Count > 0 ? 1 : 0).ThenBy(h => h.Fit!.Unknown.Count).ThenBy(h => Math.Round(h.Fit!.Distance, 4)).ThenByDescending(h => h.Score).ThenBy(h => h.Order).ToList();
        return (ranked, gaps is null && hits.Count <= MaxMeasured);
    }

    private static IEnumerable<string> LengthsOf(FamilyDetails details) => details.Parameters.Where(p => p.Kind == FamilyFacts.Length && !SizeNames.IsNoise(p)).Select(p => p.Name);

    /// <summary>The hits with the values of their types. What cannot be read stays without them.</summary>
    /// <param name="ofModel">False when the Bridge cannot tell those of the open model.</param>
    private async Task<List<Hit>> WithDetailsAsync(int pid, List<Hit> hits, bool ofModel, List<string> notes, CancellationToken cancellationToken)
    {
        var ids = hits.Where(h => ofModel && h.Family is { Details: null, Id: not null } && h.Where == "model").Select(h => h.Family.Id!.Value).ToList();
        var inModel = new Dictionary<long, FamilyEntry>();
        if (ids.Count > 0)
        {
            try
            {
                var open = await _files.ReadOpenAsync(pid, null, cancellationToken, ids).ConfigureAwait(false);
                inModel = open.Families.Where(f => f is { Id: not null, Details: not null }).ToDictionary(f => f.Id!.Value);
            }
            catch (GatewayException ex)
            {
                notes.Add($"The sizes of the families in the model could not be read: {ex.Message}"); // the names are an answer too
            }
        }

        var clock = Stopwatch.StartNew();
        var late = 0;
        var result = hits.Select(h =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (h.Family.Details is not null)
            {
                return h;
            }

            if (h.Where == "model")
            {
                return h.Family.Id is { } id && inModel.TryGetValue(id, out var read) ? h with { Family = read } : h;
            }

            if (h.Where != "file")
            {
                return h;
            }

            if (clock.Elapsed > DetailTime)
            {
                late++;
                return h;
            }

            return h with { Family = h.Family with { Details = FamilyFolders.ReadDetails(h.Path!) } };
        }).ToList();
        if (late > 0)
        {
            notes.Add($"The sizes of {late} files were not read in time: call again, what was read is remembered.");
        }

        return result;
    }

    private static Dictionary<string, object?> Row(Hit hit, SizeUnit unit, bool withSizes, int maxTypes)
    {
        var row = new Dictionary<string, object?> { ["name"] = hit.Family.Name };
        if (hit.Family.Category is not null)
        {
            row["category"] = hit.Family.Category;
        }

        if (PartTypes.IsTelling(hit.Family.Part))
        {
            row["part"] = hit.Family.Part;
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
            if (!withSizes && OpeningTypes.Is(hit.Family) && OpeningTypes.Sizes(hit.Family, unit, MaxTypes) is { } sizes)
            {
                row["width_x_height_" + unit.Word] = sizes; // in the order of types
            }
        }

        if (hit.Fit is { } fit)
        {
            row["fits"] = SizeGaps.Fits(hit.Family, fit);
            if (fit.Joined.Count > 0)
            {
                if (!fit.Fits)
                {
                    row["taken_from_what_it_joins"] = fit.Joined;
                }

                if (LengthsOf(hit.Family.Details!).Take(MaxTypes).ToList() is { Count: > 0 } others)
                {
                    row["sizes_on_types"] = others; // one of them may be the needed size under a name of its own
                }
            }

            if (fit.Types.Count > 0)
            {
                row["nearest"] = fit.Types.Select(t => t.Show("type", unit)).ToList();
            }

            if (fit.TableRow is not null)
            {
                row["nearest_in_table"] = fit.TableRow.Show("table", unit);
            }

            if (fit.Unknown.Count > 0)
            {
                row["has_no"] = fit.Unknown;
            }
        }

        if (withSizes && hit.Family.Details is { } details)
        {
            row["sizes"] = (object?)SizeView.Parameters(hit.Family, unit, maxTypes) ?? SizeView.WithoutTypeSizes(hit.Family);
            if (details.OnInstances.Count > 0)
            {
                row["instance_sizes"] = SizeView.Instances(details, unit);
            }

            if (details.Instances > 0)
            {
                row["placed"] = details.Instances;
            }

            if (details.Tables.Count > 0)
            {
                row["size_tables"] = SizeView.Tables(details, unit);
            }

            if (details.Connectors.Count > 0)
            {
                row["connectors"] = details.Connectors;
            }

            if (details.Error is not null)
            {
                row["not_all_read"] = details.Error;
            }
        }
        else if (withSizes && hit.Where == "model_file")
        {
            row["sizes"] = "not read yet: values=true with read_models=true";
        }

        return row;
    }

    /// <summary>The steps left, in their order: load a hit, read the other model files, Autodesk's library, simple shapes last.</summary>
    internal static string Next(bool loadable, int notRead, bool online) =>
        (loadable ? "Load a hit that is not in the model: model_create_elements item {kind: family, path, name}; place it with kind family_instance (sizes [[width, height]] makes a missing type of a door or window), other sizes with kind family_type. " : string.Empty) +
        "If nothing fits: " +
        (notRead > 0 ? $"call again with read_models=true ({notRead} model files were not read yet, or only their names); " : string.Empty) +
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
