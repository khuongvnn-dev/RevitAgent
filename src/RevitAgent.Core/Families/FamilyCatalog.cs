using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;

namespace RevitAgent.Core.Families;

/// <summary>A loadable family: its name, its category as the file or Revit writes it, the OST_ name when known, and its types.</summary>
public sealed record FamilyEntry(string Name, string? Category, string? Builtin, IReadOnlyList<string> Types, int TypeCount)
{
    /// <summary>In the open model.</summary>
    public long? Id { get; init; }

    /// <summary>The part type (<see cref="PartTypes"/>), or the text of a file in another language; null when it is not known.</summary>
    public string? Part { get; init; }

    /// <summary>Null until they are read.</summary>
    public FamilyDetails? Details { get; init; }
}

/// <summary>What a family_search looks for. Words are alternatives; all parts of one ("sliding door") must occur, in any order.</summary>
public sealed class FamilyQuery
{
    private readonly string[][] _words;
    private readonly string? _category;
    private readonly IReadOnlySet<string>? _parts;

    /// <param name="parts">The part types that fit (<see cref="PartTypes.Meaning"/>); null = any.</param>
    public FamilyQuery(IEnumerable<string> words, string? category, IReadOnlySet<string>? parts = null)
    {
        _parts = parts;
        _words = words.Select(w => Plain(w).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(w => w.Length > 0).ToArray();
        _category = string.IsNullOrWhiteSpace(category) ? null : Category(category);
    }

    public bool IsEmpty => _words.Length == 0 && _category is null && _parts is null;

    public bool NeedsPart => _parts is not null;

    /// <summary>0 = no match. A word found in the name counts more than one found in the category, a type or the folder.</summary>
    /// <param name="folder">Folder names of the file; also stand for the category when the file does not say it.</param>
    public int Score(FamilyEntry family, string? folder = null) => _parts?.Contains(family.Part ?? string.Empty) == false ? 0 : ScoreOfAnyPart(family, folder);

    /// <summary>It would match, but nothing tells its part type: it was not read, or its file has it in another language.</summary>
    public bool MissesPart(FamilyEntry family, string? folder = null) => _parts is not null && !PartTypes.IsKnown(family.Part) && ScoreOfAnyPart(family, folder) > 0;

    private int ScoreOfAnyPart(FamilyEntry family, string? folder)
    {
        if (_category is not null && !IsCategory(family, folder))
        {
            return 0;
        }

        if (_words.Length == 0)
        {
            return 1;
        }

        var name = Plain(family.Name);
        var all = string.Join(' ', family.Types.Prepend(family.Category).Prepend(folder).Select(Plain).Prepend(name));
        return _words.Sum(w => w.All(name.Contains) ? 2 : w.All(all.Contains) ? 1 : 0);
    }

    private bool IsCategory(FamilyEntry family, string? folder) =>
        Category(family.Builtin) == _category || Category(family.Category) == _category ||
        (family.Builtin is null && Plain(folder).Split(' ').Any(f => Category(f) == _category)); // a file names its category in its own language

    /// <summary>"OST_Doors", "Doors" and "door" are the same.</summary>
    private static string Category(string? name) =>
        Plain(name?.Trim().StartsWith("OST_", StringComparison.OrdinalIgnoreCase) == true ? name.Trim()[4..] : name).Replace(" ", string.Empty).TrimEnd('s');

    private static string Plain(string? text) => Regex.Replace(text ?? string.Empty, @"[\s_\-./\\,()]+", " ").Trim().ToLowerInvariant();
}

/// <summary>Where families can lie on this machine besides the open model.</summary>
public interface IFamilyPlaces
{
    /// <summary>Folders with .rfa files that Revit <paramref name="year"/> can load.</summary>
    IReadOnlyList<string> Folders(int year);

    /// <summary>Model files (.rvt) whose families can be taken over.</summary>
    IReadOnlyList<string> Models(int year);
}

/// <summary>
/// The owner's folders and model files (<see cref="GatewayPolicy.FamilyPlaces"/>), the library folders of Revit's own settings
/// (Revit.ini, DataLibraryLocations) and the sample models that were installed with Revit.
/// </summary>
public sealed class SystemFamilyPlaces : IFamilyPlaces
{
    private readonly GatewayPolicy _policy;

    public SystemFamilyPlaces(GatewayPolicy policy) => _policy = policy;

    public IReadOnlyList<string> Folders(int year)
    {
        var ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "Revit", $"Autodesk Revit {year}", "Revit.ini");
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", $"RVT {year}", "Libraries");
        return FamilyFolders.WithoutNested(_policy.FamilyPlaces.Concat(FamilyFolders.FromRevitIni(ReadText(ini))).Append(standard).Where(Directory.Exists));
    }

    public IReadOnlyList<string> Models(int year)
    {
        var samples = RevitInstallations.Discover().FirstOrDefault(i => i.Year == year)?.SamplesDir;
        return _policy.FamilyPlaces.Where(p => FamilyFolders.IsModel(p) && File.Exists(p))
            .Concat(samples is not null && Directory.Exists(samples) ? Directory.EnumerateFiles(samples, "*.rvt").Order(StringComparer.OrdinalIgnoreCase) : [])
            .ToList();
    }

    private static string ReadText(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : string.Empty; // UTF-16 with a byte order mark
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }
}

/// <summary>Folders of .rfa files, and what such a file says about itself without Revit.</summary>
public static class FamilyFolders
{
    private static readonly Regex Libraries = new(@"^\s*DataLibraryLocations\s*=(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex Location = new(@"[^=,]+=\s*(.*?)\s*(?=,[^=,]+=|$)");
    private static readonly Regex Backup = new(@"\.\d{4}\.rfa$", RegexOptions.IgnoreCase); // Chair.0001.rfa: an older save of Chair.rfa
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), Header?> Headers = new();
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), FamilyDetails?> Values = new();

    private sealed record Header(FamilyEntry Family, int? Year);

    public static bool IsModel(string path) => path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The folders of "Metric Library=C:\...\Libraries\English\US\, ..." in Revit.ini. Each language has its own folder below Libraries, and
    /// a family of another language is as good, so Libraries itself is taken.
    /// </summary>
    public static IReadOnlyList<string> FromRevitIni(string text) =>
        Libraries.Matches(text).SelectMany(m => Location.Matches(m.Groups[1].Value.Trim())).Select(m => m.Groups[1].Value)
            .Where(p => p.Length > 0)
            .Select(p => p.IndexOf(@"\Libraries\", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? p[..(at + @"\Libraries".Length)] : p)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The folders without repeats and without those that lie in another one of the list.</summary>
    public static IReadOnlyList<string> WithoutNested(IEnumerable<string> folders)
    {
        var all = folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Where(f => !all.Any(o => f.Length > o.Length && f.StartsWith(Path.TrimEndingDirectorySeparator(o) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*.rfa", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(f => !Backup.IsMatch(f));

    /// <summary>The family in <paramref name="file"/>; null when a newer Revit than <paramref name="year"/> saved it.</summary>
    /// <param name="mayRead">False: only what the file name says (the time for reading files is over).</param>
    public static FamilyEntry? Read(string file, int year, bool mayRead = true)
    {
        var byName = new FamilyEntry(Path.GetFileNameWithoutExtension(file), null, null, [], 0);
        try
        {
            var info = new FileInfo(file);
            var key = (file, info.Length, info.LastWriteTimeUtc);
            if (!Headers.TryGetValue(key, out var header))
            {
                if (!mayRead)
                {
                    return byName;
                }

                header = Headers[key] = ParseHeader(byName, File.ReadAllBytes(file));
            }

            return header is null ? byName : header.Year > year ? null : header.Family;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return byName;
        }
    }

    /// <summary>The values of each type of the family in <paramref name="file"/>; null when the file does not tell them.</summary>
    public static FamilyDetails? ReadDetails(string file)
    {
        try
        {
            var info = new FileInfo(file);
            var details = Values.GetOrAdd((file, info.Length, info.LastWriteTimeUtc), _ => FamilySummary.Read(File.ReadAllBytes(file))?.Details());
            return details is not null && File.Exists(Path.ChangeExtension(file, ".txt")) ? details with { NotAll = ["the type catalogue beside it (.txt) is not read"] } : details;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static Header? ParseHeader(FamilyEntry byName, byte[] file) =>
        FamilySummary.Read(file) is { } summary
            ? new Header(byName with { Category = summary.Category, Types = summary.Types, TypeCount = summary.Types.Count, Part = summary.PartType }, summary.Year)
            : null;
}
