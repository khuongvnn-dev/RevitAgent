using System.Globalization;
using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Families;

/// <summary>Doors and windows: width x height decide which type is meant, so a hit shows them also in a long list without the other sizes.</summary>
public static class OpeningTypes
{
    /// <summary>A family file names its category in the language it was saved in. The languages Revit is translated into, plus Vietnamese.</summary>
    private static readonly HashSet<string> Categories = [.. SizeWords.Split(
        "OST_Doors, Doors, Türen, Portes, Porte, Puertas, Portas, Drzwi, Dveře, Двери, ドア, 문, 门, 門, Cửa đi, " +
        "OST_Windows, Windows, Fenster, Fenêtres, Finestre, Ventanas, Janelas, Okna, Окна, 窓, 창, 窗, 窗户, 窗戶, Cửa sổ")];

    public static bool Is(FamilyEntry family) => (family.Builtin ?? family.Category) is { } category && Categories.Contains(SizeWords.Plain(category));

    /// <summary>"900 x 2100" for each of the first types, "?" for what the type does not decide; null when that is both for all of them.</summary>
    public static List<string>? Sizes(FamilyEntry family, SizeUnit unit, int max)
    {
        FamilyParameter? Find(string name) => SizeNames.Find(family.Details?.Parameters ?? [], name, k => k == FamilyFacts.Length);
        var (width, height) = (Find("Width"), Find("Height"));
        bool Has(FamilyParameter? p) => p?.Numbers?.Any(n => n > 0) == true; // 0 on the type: the family keeps its size on the instance
        if (!Has(width) && !Has(height))
        {
            return null;
        }

        string Show(FamilyParameter? p, int type) =>
            p?.Numbers is { } numbers && type < numbers.Count && numbers[type] is > 0 and { } value ? Convert.ToString(unit.Show(value, FamilyFacts.Length), CultureInfo.InvariantCulture)! : "?";
        return family.Types.Take(max).Select((_, i) => $"{Show(width, i)} x {Show(height, i)}").ToList();
    }
}
