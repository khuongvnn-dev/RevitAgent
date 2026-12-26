using System.Text;
using System.Xml;
using System.Xml.Linq;
using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Families;

/// <summary>
/// The summary that Revit writes into every .rfa as plain XML (an Atom entry): category, part type, version, and each type with the values
/// of its parameters, all in the language of the file. It has no lookup tables and no connectors.
/// </summary>
internal sealed class FamilySummary
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom", Part = "urn:schemas-autodesk-com:partatom";

    private readonly XElement _entry;

    private FamilySummary(XElement entry) => _entry = entry;

    public string? Category =>
        _entry.Elements(Atom + "category").FirstOrDefault(c => (string?)c.Element(Atom + "scheme") == "adsk:revit:grouping")?.Element(Atom + "term")?.Value;

    public IReadOnlyList<string> Types => Parts.Select(p => (string)p.Element(Atom + "title")!).ToList();

    public int? Year => int.TryParse(_entry.Descendants(Part + "product-version").FirstOrDefault()?.Value, out var year) ? year : null;

    /// <summary>The part type as <see cref="PartTypes"/> names it, else as the file does.</summary>
    public string PartType =>
        _entry.Descendants(Part + "group").Elements().FirstOrDefault(e => PartTypes.IsLabel(NameOf(e)))?.Value is { Length: > 0 } text ? PartTypes.FromFile(text) : PartTypes.None;

    private IEnumerable<XElement> Parts => _entry.Elements(Part + "family").Elements(Part + "part").Where(p => p.Element(Atom + "title") is not null);

    /// <summary>Null when the summary is not there or is cut into pieces.</summary>
    public static FamilySummary? Read(byte[] file)
    {
        var start = file.AsSpan().IndexOf("<entry"u8);
        var length = start < 0 ? -1 : file.AsSpan(start).IndexOf("</entry>"u8);
        if (length < 0)
        {
            return null;
        }

        try
        {
            return new FamilySummary(XElement.Parse(Encoding.UTF8.GetString(file, start, length + "</entry>".Length)));
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The sizes, switches and maker of each type; materials, numbers without a unit and other texts are left out.</summary>
    public FamilyDetails Details()
    {
        var types = Parts.ToList();
        var parameters = new List<FamilyParameter>();
        for (var i = 0; i < types.Count; i++)
        {
            foreach (var element in types[i].Elements().Where(e => e.Name != Atom + "title"))
            {
                if (Value(element) is not { } value)
                {
                    continue;
                }

                var name = NameOf(element);
                var parameter = parameters.Find(p => p.Name == name);
                if (parameter is null)
                {
                    parameters.Add(parameter = value.Text is null
                        ? new FamilyParameter(name, value.Kind, null, new double?[types.Count])
                        : new FamilyParameter(name, value.Kind, null, null, new string?[types.Count]));
                }

                if (parameter.Kind != value.Kind)
                {
                    continue;
                }

                if (value.Text is null)
                {
                    ((double?[])parameter.Numbers!)[i] = value.Number;
                }
                else
                {
                    ((string?[])parameter.Texts!)[i] = value.Text;
                }
            }
        }

        return new FamilyDetails(parameters, [], []);
    }

    private static (string Kind, double? Number, string? Text)? Value(XElement element)
    {
        var text = element.Value.Trim();
        var unit = (string?)element.Attribute("units");
        if (text.Length == 0)
        {
            return null;
        }

        if (SizeText.Read(text, unit) is { } size)
        {
            return (size.Kind, size.Number, null);
        }

        // "Yes/No" is written in the language of the file, like the value: Ja/Nein, はい/いいえ.
        var type = ((string?)element.Attribute("typeOfParameter"))?.Split('/') ?? [];
        if (unit is null && type.Length == 2 && type[0] == text)
        {
            return (FamilyFacts.YesNo, 1, null);
        }

        if (unit is null && type.Length == 2 && type[1] == text)
        {
            return (FamilyFacts.YesNo, 0, null);
        }

        return (string?)element.Attribute("type") == "system" && SizeNames.IsIdentity(NameOf(element)) ? (FamilyFacts.Text, null, text) : null;
    }

    private static string NameOf(XElement element) => (string?)element.Attribute("displayName") ?? element.Name.LocalName;
}
