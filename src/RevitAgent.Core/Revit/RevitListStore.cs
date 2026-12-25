using System.Text.Json;

namespace RevitAgent.Core.Revit;

/// <summary>What the owner changed about the Revit list of the dashboard.</summary>
public sealed record RevitListOptions
{
    /// <summary>Releases the owner took off the list. They stay installed; the dashboard only stops offering them.</summary>
    public IReadOnlyList<int> Hidden { get; init; } = Array.Empty<int>();

    /// <summary>Revit.exe files in folders <see cref="RevitInstallations.Discover"/> does not find by itself.</summary>
    public IReadOnlyList<string> Executables { get; init; } = Array.Empty<string>();
}

/// <summary>
/// The owner's edits to the Revit list (<c>&lt;root&gt;\config\revit-list.json</c>). Only the dashboard writes it.
/// Thread-safe; a missing or damaged file means "no edits".
/// </summary>
public sealed class RevitListStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly object _gate = new();
    private readonly Func<string, int?> _yearOf;

    public RevitListStore(AgentPaths paths)
        : this(Path.Combine(paths.ConfigDir, "revit-list.json"))
    {
    }

    public RevitListStore(string filePath, Func<string, int?>? yearOf = null)
    {
        FilePath = filePath;
        _yearOf = yearOf ?? RevitInstallations.YearOfExecutable;
    }

    public string FilePath { get; }

    public RevitListOptions Load()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(FilePath) ? JsonSerializer.Deserialize<RevitListOptions>(File.ReadAllText(FilePath), Json) ?? new() : new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new();
            }
        }
    }

    /// <summary>Takes a release off the list. Nothing is uninstalled.</summary>
    public void Hide(int year) => Change(o => o with { Hidden = o.Hidden.Append(year).Distinct().Order().ToArray() });

    /// <summary>Puts a release back on the list.</summary>
    public void Show(int year) => Change(o => o with { Hidden = o.Hidden.Where(y => y != year).ToArray() });

    /// <summary>
    /// Adds a Revit.exe from an unusual folder and puts its release on the list. Returns the release, or null when the
    /// file is not a Revit.exe (its year is read from the file version).
    /// </summary>
    public int? AddExecutable(string exePath)
    {
        if (!string.Equals(Path.GetFileName(exePath), "Revit.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exePath) ||
            _yearOf(exePath) is not int year || year is < RevitInstallations.MinYear or > RevitInstallations.MaxYear)
        {
            return null;
        }

        var full = Path.GetFullPath(exePath);
        Change(o => o with
        {
            Hidden = o.Hidden.Where(y => y != year).ToArray(),
            Executables = o.Executables.Where(e => !string.Equals(e, full, StringComparison.OrdinalIgnoreCase)).Append(full).ToArray(),
        });
        return year;
    }

    private void Change(Func<RevitListOptions, RevitListOptions> edit)
    {
        lock (_gate)
        {
            var next = edit(Load());
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
    }
}
