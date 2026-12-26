using System.Text.Json;
using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Families;

/// <summary>
/// One parameter of the types of a family, with a value for each type in the order of <see cref="FamilyEntry.Types"/>. The kinds are those of
/// <see cref="FamilyFacts"/>: lengths in millimetres, angles in degrees, yes_no as 1 and 0. Null = this type has no value.
/// </summary>
/// <param name="Builtin">Name of the BuiltInParameter, which is the same in every language; null for a parameter of the family and for a file.</param>
public sealed record FamilyParameter(string Name, string Kind, string? Builtin, IReadOnlyList<double?>? Numbers, IReadOnlyList<string?>? Texts = null);

/// <summary>A column a lookup table is searched by.</summary>
public sealed record SizeKey(string Name, string Kind);

/// <summary>The sizes in a lookup table of a fitting: one row per combination, in the units of <see cref="FamilyParameter"/>.</summary>
/// <param name="RowCount">Rows of the table in Revit; not all of a very long one are read.</param>
public sealed record FamilySizeTable(string Name, IReadOnlyList<SizeKey> Keys, IReadOnlyList<IReadOnlyList<double>> Rows, int RowCount)
{
    /// <summary>Its first headings when none of them looks like a size, so there are no keys.</summary>
    public IReadOnlyList<string>? Columns { get; init; }
}

/// <summary>A size or switch that each instance has for itself.</summary>
/// <param name="Values">Those most instances have, at most 8.</param>
/// <param name="Distinct">How many different values are in use.</param>
public sealed record InstanceParameter(string Name, string Kind, IReadOnlyList<double> Values, int Distinct);

/// <summary>What a family is besides its names. The connectors are known only when an instance of it stands in the model that was read.</summary>
public sealed record FamilyDetails(IReadOnlyList<FamilyParameter> Parameters, IReadOnlyList<FamilySizeTable> Tables, IReadOnlyList<string> Connectors)
{
    /// <summary>What Revit refused to tell, or null.</summary>
    public string? Error { get; init; }

    /// <summary>What was left out, e.g. "5000 of 7200 rows of table X read".</summary>
    public IReadOnlyList<string> NotAll { get; init; } = [];

    /// <summary>How often it is placed in the model that was read; null for an .rfa file, which tells nothing about tables and instances.</summary>
    public int? Instances { get; init; }

    /// <summary>What can be set on each instance; empty when none is placed.</summary>
    public IReadOnlyList<InstanceParameter> OnInstances { get; init; } = [];

    /// <summary>One family of family_read; null when it was read without values.</summary>
    public static FamilyDetails? FromBridge(JsonElement family)
    {
        if (!family.TryGetProperty("parameters", out var parameters))
        {
            return null;
        }

        return new FamilyDetails(
            parameters.EnumerateArray().Select(Parameter).ToList(),
            List(family, "tables").Select(Table).ToList(),
            List(family, "connectors").Select(c => c.GetString()!).ToList())
        {
            Error = family.TryGetProperty("details_error", out var error) ? error.GetString() : null,
            NotAll = List(family, "not_all").Select(c => c.GetString()!).ToList(),
            Instances = family.TryGetProperty("instances", out var count) ? count.GetInt32() : null,
            OnInstances = List(family, "on_instances").Select(p => new InstanceParameter(
                p.GetProperty("name").GetString()!, p.GetProperty("kind").GetString()!, List(p, "values").Select(v => v.GetDouble()).ToList(), p.GetProperty("distinct").GetInt32())).ToList(),
        };
    }

    private static FamilyParameter Parameter(JsonElement p)
    {
        var kind = p.GetProperty("kind").GetString()!;
        var values = List(p, "values");
        var builtin = p.TryGetProperty("builtin", out var b) ? b.GetString() : null;
        return kind == FamilyFacts.Text
            ? new FamilyParameter(p.GetProperty("name").GetString()!, kind, builtin, null, values.Select(v => v.GetString()).ToList())
            : new FamilyParameter(p.GetProperty("name").GetString()!, kind, builtin, values.Select(Number).ToList());
    }

    private static double? Number(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        _ => null,
    };

    private static FamilySizeTable Table(JsonElement t) => new(
        t.GetProperty("name").GetString()!,
        List(t, "keys").Select(k => new SizeKey(k.GetProperty("name").GetString()!, k.GetProperty("kind").GetString()!)).ToList(),
        List(t, "rows").Select(r => (IReadOnlyList<double>)r.EnumerateArray().Select(v => v.GetDouble()).ToList()).ToList(),
        t.GetProperty("row_count").GetInt32())
    {
        Columns = t.TryGetProperty("columns", out _) ? List(t, "columns").Select(c => c.GetString() ?? string.Empty).ToList() : null,
    };

    private static IEnumerable<JsonElement> List(JsonElement o, string name) =>
        o.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
}

/// <summary>The unit of the lengths in one call, against the millimetres families are kept in.</summary>
public sealed class SizeUnit
{
    private readonly double _millimeters;
    private readonly int _digits;

    /// <param name="word">One of <see cref="EditVocabulary.LengthUnits"/>.</param>
    public SizeUnit(string word)
    {
        Word = word.Trim().ToLowerInvariant();
        _millimeters = (EditVocabulary.FeetPer(Word) ?? throw new ArgumentException($"Unknown unit '{word}'.", nameof(word))) * 304.8;
        _digits = Word switch { "mm" => 1, "cm" => 2, "in" => 3, _ => 4 };
    }

    public string Word { get; }

    public double ToMillimeters(double value) => value * _millimeters;

    /// <summary>The value as it is shown: a length in this unit, rounded; an angle in degrees; yes_no as true and false.</summary>
    public object Show(double value, string kind) => kind switch
    {
        FamilyFacts.Length => Math.Round(value / _millimeters, _digits),
        FamilyFacts.YesNo => value != 0,
        _ => Math.Round(value, 3),
    };

    /// <summary>"Width mm", "Swing deg", "Has frame".</summary>
    public string Label(string name, string kind) => kind switch
    {
        FamilyFacts.Length => $"{name} {Word}",
        FamilyFacts.Angle => $"{name} deg",
        _ => name,
    };
}

/// <summary>Writes the sizes of a family into a search result, short enough to read: what all types share once, the rest as a table.</summary>
public static class SizeView
{
    private const int MaxParameters = 12;
    private const int MaxOtherNames = 20;
    private const int MaxSizes = 40;

    /// <summary>
    /// The parameters of the family: <c>all_types</c> what does not differ, <c>columns</c> and <c>rows</c> the rest for the first
    /// <paramref name="maxTypes"/> types, <c>other_parameters</c> the names of what was left out. Null when the types have none.
    /// </summary>
    public static Dictionary<string, object?>? Parameters(FamilyEntry family, SizeUnit unit, int maxTypes)
    {
        var ranked = (family.Details?.Parameters ?? []).Where(p => !SizeNames.IsNoise(p)).Select((p, i) => (Parameter: p, Same: IsSame(p), Index: i))
            .OrderBy(x => Rank(x.Parameter, x.Same)).ThenBy(x => x.Index).ToList();
        if (ranked.Count == 0)
        {
            return null;
        }

        var shown = ranked.Take(MaxParameters).ToList();
        var view = new Dictionary<string, object?>();
        var same = shown.Where(x => x.Same).ToList();
        if (same.Count > 0)
        {
            view["all_types"] = same.GroupBy(x => unit.Label(x.Parameter.Name, x.Parameter.Kind)).ToDictionary(g => g.Key, g => Value(g.First().Parameter, 0, unit));
        }

        var different = shown.Where(x => !x.Same).Select(x => x.Parameter).ToList();
        if (different.Count > 0)
        {
            view["columns"] = different.Select(p => unit.Label(p.Name, p.Kind)).Prepend("type").ToList();
            view["rows"] = family.Types.Take(maxTypes).Select((type, i) => different.Select(p => Value(p, i, unit)).Prepend(type).ToList()).ToList();
        }

        if (ranked.Count > shown.Count)
        {
            view["other_parameters"] = ranked.Skip(MaxParameters).Take(MaxOtherNames).Select(x => x.Parameter.Name).ToList();
        }

        return view;
    }

    /// <summary>The sizes each lookup table knows, per key.</summary>
    public static List<Dictionary<string, object?>> Tables(FamilyDetails details, SizeUnit unit) => details.Tables.Select(table =>
    {
        var view = new Dictionary<string, object?> { ["table"] = table.Name };
        if (table.Keys.Count > 0)
        {
            view["sizes"] = table.Keys.Select((key, i) => (Label: unit.Label(key.Name, key.Kind), Values: table.Rows.Select(r => r[i]).Distinct().Order().Select(v => unit.Show(v, key.Kind)).ToList()))
                .GroupBy(k => k.Label).ToDictionary(g => g.Key, g => (object?)g.First().Values.Take(MaxSizes).ToList());
            if (SizeFinder.DiameterAndBranch(table) is { Diameter: { } diameter, Branch: { } branch })
            {
                view["in_needs"] = $"{string.Join(", ", table.Keys.Select(k => k.Name))}; Diameter means {table.Keys[diameter].Name}, Branch {table.Keys[branch].Name}";
            }
        }
        else if (table.Columns is { } columns)
        {
            view["columns"] = columns;
        }

        view["rows"] = table.RowCount;
        return view;
    }).ToList();

    /// <summary>What can be set on each instance, with the values in use.</summary>
    public static Dictionary<string, List<object>> Instances(FamilyDetails details, SizeUnit unit) =>
        details.OnInstances.GroupBy(p => unit.Label(p.Name, p.Kind)).ToDictionary(g => g.Key, g =>
        {
            var p = g.First();
            var values = p.Values.Select(v => unit.Show(v, p.Kind)).Distinct().ToList();
            return p.Distinct > p.Values.Count ? [.. values, $"+{p.Distinct - p.Values.Count} more"] : values;
        });

    /// <summary>Instead of the sizes of a family whose types have none.</summary>
    public static string WithoutTypeSizes(FamilyEntry family) => family.Details switch
    {
        { OnInstances.Count: > 0 } => "none on the types: set on each instance, see instance_sizes",
        { Instances: > 0 } => PartTypes.IsFitting(family.Part) ? "none to set: taken from what it joins" : "none to set: fixed",
        _ => "none on the types. What each instance has for itself is only seen after placing one.",
    };

    private static object? Value(FamilyParameter p, int type, SizeUnit unit) =>
        p.Texts is { } texts ? texts.ElementAtOrDefault(type) : p.Numbers?.ElementAtOrDefault(type) is { } number ? unit.Show(number, p.Kind) : null;

    private static bool IsSame(FamilyParameter p) =>
        p.Texts is { } texts ? texts.Distinct().Count() <= 1 : (p.Numbers ?? []).Distinct().Count() <= 1;

    private static int Rank(FamilyParameter p, bool same)
    {
        if (p.Kind == FamilyFacts.Text)
        {
            return 3;
        }

        if (SizeNames.Concept(p) is not null)
        {
            return 0;
        }

        return !same ? 1 : p.Numbers![0] is null or 0 ? 5 : p.Kind == FamilyFacts.YesNo ? 4 : 2;
    }
}
