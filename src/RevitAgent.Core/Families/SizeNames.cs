using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Families;

/// <summary>
/// Which parameter is meant by "Width": families call it Breite, 幅 or b. The words are those of the languages Revit is translated into, plus
/// Vietnamese; a whole name must be equal, so "Rough Width" is another parameter.
/// </summary>
public static class SizeNames
{
    /// <summary>The smaller size of a tee or a reducer.</summary>
    public const string Branch = "branch";

    private static readonly Regex BuiltinSize = new("^(?:DOOR|WINDOW|FURNITURE|CASEWORK|GENERIC|FAMILY|CURTAIN_WALL_PANELS|STRUCTURAL_SECTION_COMMON)_(WIDTH|HEIGHT|DEPTH|THICKNESS|LENGTH)(?:_PARAM)?$");

    private static readonly Dictionary<string, string> Concepts = Words(
        ("width", "Width, Breite, Largeur, Larghezza, Anchura, Ancho, Largura, Szerokość, Šířka, Ширина, 幅, 폭, 너비, 宽度, 寬度, 宽, 寬, Chiều rộng, Rộng, b, w"),
        ("height", "Height, Höhe, Hauteur, Altezza, Altura, Wysokość, Výška, Высота, 高さ, 높이, 高度, Chiều cao, Cao, h"),
        ("length", "Length, Länge, Longueur, Lunghezza, Longitud, Comprimento, Długość, Délka, Длина, 長さ, 길이, 长度, 長度, Chiều dài, Dài, l"),
        ("depth", "Depth, Tiefe, Profondeur, Profondità, Profundidad, Profundidade, Głębokość, Hloubka, Глубина, 奥行き, 奥行, 깊이, 深度, Chiều sâu, Sâu"),
        ("thickness", "Thickness, Dicke, Stärke, Épaisseur, Epaisseur, Spessore, Grosor, Espesor, Espessura, Grubość, Tloušťka, Толщина, 厚さ, 厚み, 두께, 厚度, Chiều dày, Dày"),
        ("diameter", "Diameter, Nominal Diameter, Nominal Size, DN, ND, Durchmesser, Nenndurchmesser, Nennweite, Diamètre, Diamètre nominal, Diametro, Diametro nominale, Diámetro, " +
            "Diámetro nominal, Diâmetro, Diâmetro nominal, Średnica, Średnica nominalna, Průměr, Jmenovitý průměr, Диаметр, Условный диаметр, 直径, 呼び径, 公称直径, 직경, 지름, 공칭 지름, 공칭 직경, 直徑, 公稱直徑, Đường kính"),
        (Branch, "Branch, Branch Diameter, Branch Size, Abzweig, Abzweigdurchmesser, Diramazione, Ответвление, 枝, 枝管, 枝径, 枝管径, 分岐, 分岐径, 支管, 支管直径, 支管直徑, 분기, Nhánh, Đường kính nhánh"),
        ("radius", "Radius, Nominal Radius, Rayon, Raggio, Radio, Raio, Promień, Poloměr, Радиус, 半径, 반지름, 半徑, Bán kính"),
        ("angle", "Angle, Winkel, Angolo, Ángulo, Ângulo, Kąt, Úhel, Угол, 角度, 각도, Góc"));

    /// <summary>What a fitting gets from the pipe or duct it joins.</summary>
    private static readonly HashSet<string> OfTheJoined = ["diameter", "radius", "width", "height", Branch];

    /// <summary>"Default Elevation" stands in every family and says nothing about its size. As the family files of Revit 2024 write it.</summary>
    private static readonly HashSet<string> Noise = new(
        Split("Default Elevation, Vorgabe-Ansicht, Elévation par défaut, Prospetto di default, Elevación por defecto, Elevação-padrão, Elevação padrão, Domyślna rzędna, Výchozí výška, " +
            "Отметка по умолчанию, 既定の高さ, 기본 높이, 默认高程, 預設高程"));

    /// <summary>The names of the texts worth showing, as Revit writes them into a family file.</summary>
    private static readonly HashSet<string> Identity = new(
        Split("Manufacturer, Hersteller, Fabricant, Produttore, Fabricante, Producent, Výrobce, Изготовитель, 製造元, 제조업체, 制造商, 製造商, Model, Modell, Modèle, Modello, Modelo, Модель, モデル, 모델, 型号, 型號, " +
            "URL, Description, Beschreibung, Descrizione, Descripción, Descrição, Opis, Popis, Описание, 説明, 설명, 说明, 描述"));

    public static bool IsOfTheJoined(string name) => Concept(name) is { } concept && OfTheJoined.Contains(concept);

    /// <summary>"ND" for ND1, ND2 and ND3.</summary>
    public static string WithoutNumber(string name) => Regex.Replace(Plain(name), @"\d+$", string.Empty);

    public static bool IsNoise(FamilyParameter p) => Noise.Contains(Plain(p.Name));

    public static bool IsIdentity(string name) => Identity.Contains(Plain(name));

    /// <summary>width, height, length, depth, thickness, diameter, branch, radius or angle; null when the name says something else.</summary>
    public static string? Concept(string name) => Concepts.GetValueOrDefault(Plain(name));

    public static string? Concept(FamilyParameter p) =>
        p.Builtin is not null && BuiltinSize.Match(p.Builtin) is { Success: true } match ? match.Groups[1].Value.ToLowerInvariant() : Concept(p.Name);

    /// <summary>
    /// The parameter that <paramref name="name"/> means among those of the wanted kinds: the one of that name or BuiltInParameter name, else
    /// the one Revit itself has for this size, else one whose name means it in another language.
    /// </summary>
    public static FamilyParameter? Find(IReadOnlyList<FamilyParameter> parameters, string name, Func<string, bool> kind)
    {
        var fitting = parameters.Where(p => kind(p.Kind)).ToList();
        var concept = Concept(name);
        return fitting.Find(p => Same(p.Name, name) || string.Equals(p.Builtin, name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? (concept is null ? null : fitting.Where(p => Concept(p) == concept).OrderBy(p => p.Builtin is null).FirstOrDefault());
    }

    public static bool Same(string a, string b) => Plain(a) == Plain(b);

    private static Dictionary<string, string> Words(params (string Concept, string Names)[] concepts) =>
        concepts.SelectMany(c => Split(c.Names).Select(n => (Name: n, c.Concept))).ToDictionary(x => x.Name, x => x.Concept);

    private static IEnumerable<string> Split(string names) => names.Split(',').Select(Plain).Distinct();

    private static string Plain(string name) => Regex.Replace(name.Normalize(NormalizationForm.FormKC), @"[\s_\-]+", string.Empty).ToLowerInvariant();
}

/// <summary>Reads a size out of a text: as a family file writes it, or as somebody gives it.</summary>
public static class SizeText
{
    private static readonly Regex FeetAndInches = new(@"^(-)?\s*(?:(\d+(?:\.\d+)?)\s*')?\s*-?\s*(?:(?:(\d+(?:\.\d+)?)(?=[\s""]))?\s*(?:(\d+)/(\d+))?\s*"")?$");
    private static readonly Regex Metric = new(@"^(-?\d[\d\s.,]*?)\s*([^\d\s.,]\S*)?$");

    /// <summary>
    /// "762.00" with the unit mm, "9 cm", "550.000 мм", "2' - 6 1/2""", "9.46°": the kind of <see cref="FamilyFacts"/> and the number in
    /// millimetres or degrees. Null for a text, for a number without a unit and for another unit.
    /// </summary>
    /// <param name="unit">The unit when the text does not name one.</param>
    public static (string Kind, double Number)? Read(string? text, string? unit = null)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.IndexOfAny(['\'', '"']) >= 0)
        {
            var match = FeetAndInches.Match(text);
            if (!match.Success)
            {
                return null;
            }

            double Part(int group) => match.Groups[group].Success ? double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
            var inches = (Part(2) * 12) + Part(3) + (Part(5) > 0 ? Part(4) / Part(5) : 0);
            return (FamilyFacts.Length, (match.Groups[1].Success ? -inches : inches) * 25.4);
        }

        var metric = Metric.Match(text);
        if (!metric.Success || Number(metric.Groups[1].Value) is not { } number)
        {
            return null;
        }

        var word = metric.Groups[2].Success ? metric.Groups[2].Value : unit;
        return word is "°" or "deg" ? (FamilyFacts.Angle, number) : Millimeters(word) is { } factor ? (FamilyFacts.Length, number * factor) : null;
    }

    private static double? Millimeters(string? unit) => unit?.ToLowerInvariant() switch
    {
        "mm" or "мм" => 1,
        "cm" or "см" => 10,
        "m" or "м" => 1000,
        "in" or "\"" => 25.4,
        "ft" or "'" => 304.8,
        _ => null,
    };

    /// <summary>Family files have a decimal dot in every language. A comma before three digits groups them, any other one is a decimal comma.</summary>
    private static double? Number(string text)
    {
        text = Regex.Replace(text, @"\s", string.Empty);
        text = text.Contains('.') || Regex.IsMatch(text, @"^-?[1-9]\d{0,2}(,\d{3})+$") ? text.Replace(",", string.Empty) : text.Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    }
}
