using System.Text.Json;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Families;

/// <summary>A size that a type must have. The number counts in millimetres for a length, else as it was given.</summary>
public sealed record SizeNeed(string Name, double Number, double Millimeters, bool IsFlag)
{
    private const int Max = 8;

    /// <summary>The needs of a call: {"Width": 900, "Swing": 90, "Has frame": true, "Diameter": "2 1/2\""}.</summary>
    public static IReadOnlyList<SizeNeed> Parse(JsonElement needs, SizeUnit unit)
    {
        var all = needs.ValueKind == JsonValueKind.Object ? needs.EnumerateObject().ToList() : [];
        if (all.Count is 0 or > Max)
        {
            throw GatewayException.Validation($"needs must name 1 to {Max} sizes with their numbers, e.g. {{\"Width\": 900}}.");
        }

        return all.Select(p => p.Value.ValueKind switch
        {
            JsonValueKind.Number => new SizeNeed(p.Name, p.Value.GetDouble(), unit.ToMillimeters(p.Value.GetDouble()), false),
            JsonValueKind.True or JsonValueKind.False => new SizeNeed(p.Name, p.Value.GetBoolean() ? 1 : 0, 0, true),
            JsonValueKind.String when SizeText.Read(p.Value.GetString(), unit.Word) is { } size => new SizeNeed(p.Name, size.Number, size.Number, false),
            _ => throw GatewayException.Validation($"needs: '{p.Name}' must be a number in units, a text like \"65 mm\", or true/false; got {p.Value.GetRawText()}."),
        }).ToList();
    }

    public bool Fits(string kind) => IsFlag == (kind == FamilyFacts.YesNo) && kind != FamilyFacts.Text;

    /// <summary>How much more than needed <paramref name="has"/> is.</summary>
    public double Difference(double has, string kind) => has - (kind == FamilyFacts.Length ? Millimeters : Number);
}

/// <summary>A type of a family, or a row of a lookup table, against the needs.</summary>
/// <param name="Values">Name, kind, the value it has and how much more than needed that is.</param>
public sealed record SizeCandidate(string Name, IReadOnlyList<(string Name, string Kind, double Has, double Difference)> Values)
{
    /// <summary>What still counts as equal: values are stored in feet and written with few digits.</summary>
    private const double Same = 0.1;

    public double Distance => Values.Sum(v => Math.Abs(v.Difference) / Math.Max(Math.Abs(v.Has - v.Difference), 1));

    public bool Fits => Values.All(v => Math.Abs(v.Difference) < Same);

    public Dictionary<string, object?> Show(string what, SizeUnit unit)
    {
        var view = new Dictionary<string, object?>
        {
            [what] = Name,
            ["has"] = Values.GroupBy(v => unit.Label(v.Name, v.Kind)).ToDictionary(g => g.Key, g => unit.Show(g.First().Has, g.First().Kind)),
        };
        if (!Fits)
        {
            view["difference"] = Values.Where(v => Math.Abs(v.Difference) >= Same && v.Kind != FamilyFacts.YesNo).GroupBy(v => v.Name).ToDictionary(g => g.Key, g => unit.Show(g.First().Difference, g.First().Kind));
        }

        return view;
    }
}

/// <summary>How well a family meets the needs.</summary>
/// <param name="Types">The nearest types first; empty when the sizes are not on the types.</param>
/// <param name="TableRow">The nearest row of a lookup table for needs that no type parameter has: a pipe fitting gets its size from the pipe.</param>
/// <param name="Unknown">Needs that the family has no parameter and no table for.</param>
public sealed record SizeFit(IReadOnlyList<SizeCandidate> Types, SizeCandidate? TableRow, IReadOnlyList<string> Unknown)
{
    public double Distance => (Types.Count > 0 ? Types[0].Distance : 0) + (TableRow?.Distance ?? 0);

    public bool Fits => Unknown.Count == 0 && (Types.Count == 0 || Types[0].Fits) && TableRow?.Fits != false;
}

/// <summary>Finds the types that come nearest to the needed sizes.</summary>
public static class SizeFinder
{
    private const int Nearest = 3;

    /// <summary>Null when the family has none of the sizes.</summary>
    public static SizeFit? Find(FamilyEntry family, IReadOnlyList<SizeNeed> needs)
    {
        if (family.Details is not { } details)
        {
            return null;
        }

        var onTypes = needs.Select(n => (Need: n, Parameter: SizeNames.Find(details.Parameters, n.Name, n.Fits))).Where(x => x.Parameter is not null).ToList();
        var types = onTypes.Count == 0 ? [] : family.Types
            .Select((type, i) => new SizeCandidate(type, onTypes.Where(x => x.Parameter!.Numbers!.ElementAtOrDefault(i) is not null).Select(x =>
            {
                var has = x.Parameter!.Numbers![i]!.Value;
                return (x.Parameter.Name, x.Parameter.Kind, has, x.Need.Difference(has, x.Parameter.Kind));
            }).ToList()))
            .Where(c => c.Values.Count == onTypes.Count) // a type without the value says nothing about it
            .OrderBy(c => c.Distance).Take(Nearest).ToList();
        var left = types.Count == 0 ? needs : needs.Except(onTypes.Select(x => x.Need)).ToList();
        var row = left.Count == 0 ? null : details.Tables.Select(t => InTable(t, left)).OfType<(SizeCandidate Row, List<SizeNeed> Met)>()
            .OrderByDescending(x => x.Met.Count).ThenBy(x => x.Row.Distance).Select(x => ((SizeCandidate, List<SizeNeed>)?)x).FirstOrDefault();
        return types.Count == 0 && row is null ? null : new SizeFit(types, row?.Item1, left.Except(row?.Item2 ?? []).Select(n => n.Name).ToList());
    }

    private static (SizeCandidate Row, List<SizeNeed> Met)? InTable(FamilySizeTable table, IReadOnlyList<SizeNeed> needs)
    {
        var free = Enumerable.Range(0, table.Keys.Count).ToList();
        var met = new List<(SizeNeed Need, int Key)>();
        foreach (var need in needs)
        {
            // A diameter is the first length the table is searched by, whatever its heading is: ND, NomDiam, d1.
            var concept = SizeNames.Concept(need.Name);
            var fitting = free.Where(k => need.Fits(table.Keys[k].Kind)).ToList();
            var key = fitting.Cast<int?>().FirstOrDefault(k => SizeNames.Same(table.Keys[k!.Value].Name, need.Name))
                ?? fitting.Cast<int?>().FirstOrDefault(k => concept is not null && SizeNames.Concept(table.Keys[k!.Value].Name) == concept)
                ?? (concept == "diameter" ? fitting.Cast<int?>().FirstOrDefault(k => table.Keys[k!.Value].Kind == FamilyFacts.Length && SizeNames.Concept(table.Keys[k.Value].Name) is null) : null);
            if (key is not null)
            {
                free.Remove(key.Value);
                met.Add((need, key.Value));
            }
        }

        var nearest = met.Count == 0 ? null : table.Rows
            .Select(r => new SizeCandidate(table.Name, met.Select(m => (table.Keys[m.Key].Name, table.Keys[m.Key].Kind, r[m.Key], m.Need.Difference(r[m.Key], table.Keys[m.Key].Kind))).ToList()))
            .MinBy(c => c.Distance);
        return nearest is null ? null : (nearest, met.Select(m => m.Need).ToList());
    }
}
