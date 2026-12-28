using System.Text.Json;
using System.Text.Json.Nodes;

namespace RevitAgent.Core.RunStore;

/// <summary>
/// Persisted options for the run data store (%REVITAGENT_HOME%\config\run-store.json).
/// Default root is AgentPaths.DefaultRunsDir (%REVITAGENT_HOME%\runs); AgentPaths.RunsDir is the root in use.
/// <see cref="Folder"/> is the data folder of <see cref="DataFolderChoice"/>; when set, the runs folder is in it.
/// </summary>
public sealed record RunStoreOptions
{
    public const string FileName = "run-store.json";

    public string? Root { get; init; }

    /// <summary>The data folder the owner chose (the home folder = the defaults). It wins over <see cref="Root"/>.</summary>
    public string? Folder { get; init; }

    /// <summary>
    /// The chosen data folder, or null: none chosen, or one that is not allowed (<see cref="DataFolderChoice.Validate"/>).
    /// </summary>
    public string? GetEffectiveFolder(AgentPaths paths) =>
        string.IsNullOrWhiteSpace(Folder) || DataFolderChoice.IsDefault(Folder, paths) || DataFolderChoice.Validate(Folder, paths) is not null
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder.Trim()));

    /// <summary>
    /// The configured root, or the default runs folder when none is set OR the configured one is not allowed
    /// (<see cref="Validate"/>): the root is part of the gateway sandbox, so a hand-edited file must never widen it.
    /// </summary>
    public string GetEffectiveRoot(AgentPaths paths)
    {
        if (!string.IsNullOrWhiteSpace(Folder))
        {
            return GetEffectiveFolder(paths) is { } folder ? Path.Combine(folder, DataFolderChoice.RunsName) : paths.DefaultRunsDir;
        }

        return string.IsNullOrWhiteSpace(Root) || Validate(Root, paths) is not null ? paths.DefaultRunsDir : Path.GetFullPath(Root.Trim());
    }

    /// <summary>
    /// <see cref="Validate(string?)"/>, and the root must not hold the settings of RevitAgent: an AI may change what lies in it.
    /// Inside the home folder only the default runs folder is allowed.
    /// </summary>
    public static string? Validate(string? root, AgentPaths paths)
    {
        if (string.IsNullOrWhiteSpace(root) || Validate(root) is not null)
        {
            return Validate(root);
        }

        return !Policy.RealPath.IsInside(root, paths.DefaultRunsDir) && (Policy.RealPath.IsInside(root, paths.Root) || Policy.RealPath.IsInside(paths.Root, root))
            ? $"The folder holds the settings of RevitAgent ({paths.Root}): pick another one."
            : null;
    }

    /// <summary>
    /// Why the owner cannot pick <paramref name="root"/> as a new folder: what already lies in it would count as copies that an AI may
    /// change. A folder that RevitAgent used before is fine.
    /// </summary>
    public static string? ValidateNew(string? root, AgentPaths paths)
    {
        if (string.IsNullOrWhiteSpace(root) || Validate(root, paths) is not null)
        {
            return Validate(root, paths);
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Trim()));
        return string.Equals(full, Path.TrimEndingDirectorySeparator(Load(paths).GetEffectiveRoot(paths)), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(full, Path.TrimEndingDirectorySeparator(paths.DefaultRunsDir), StringComparison.OrdinalIgnoreCase) ||
               !Directory.Exists(full) || File.Exists(Path.Combine(full, "index.jsonl")) || !Directory.EnumerateFileSystemEntries(full).Any()
            ? null
            : "The folder is not empty, and an AI may change everything in the run folder: pick a new, empty one.";
    }

    /// <summary>
    /// Why <paramref name="root"/> cannot hold run data (null = allowed; empty = the default folder). The root becomes part of
    /// the gateway sandbox (models are opened only from inside it), so it must be a dedicated local folder: not relative,
    /// not a network path, not a drive root, not a system folder, not the whole user profile.
    /// </summary>
    public static string? Validate(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        var r = root.Trim();
        if (r.StartsWith(@"\\", StringComparison.Ordinal) || r.StartsWith("//", StringComparison.Ordinal))
        {
            return "Network (UNC) paths are not allowed: run data must live on this machine.";
        }

        if (!Path.IsPathFullyQualified(r))
        {
            return "A full path is required, e.g. D:\\RevitAgentRuns.";
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(r));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "The path is not valid.";
        }

        var driveRoot = Path.GetPathRoot(full) ?? string.Empty;
        if (string.Equals(full, Path.TrimEndingDirectorySeparator(driveRoot), StringComparison.OrdinalIgnoreCase))
        {
            return "A drive root is not allowed (the whole drive would become gateway sandbox): pick a dedicated folder.";
        }

        try
        {
            if (new DriveInfo(driveRoot).DriveType is DriveType.Network)
            {
                return "Network drives are not allowed: run data must live on this machine.";
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Unknown drive type: the checks below still apply.
        }

        foreach (var folder in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            var sys = Environment.GetFolderPath(folder);
            if (sys.Length > 0 && IsSameOrUnder(full, sys))
            {
                return $"System folders are not allowed ({sys}).";
            }
        }

        foreach (var broad in new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop) })
        {
            if (broad.Length > 0 && string.Equals(full, Path.TrimEndingDirectorySeparator(broad), StringComparison.OrdinalIgnoreCase))
            {
                return $"The folder is too broad ({broad}): pick a dedicated subfolder for run data.";
            }
        }

        return null;
    }

    private static bool IsSameOrUnder(string path, string folder)
    {
        var f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return string.Equals(path, f, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static RunStoreOptions Load(AgentPaths paths)
    {
        var file = Path.Combine(paths.ConfigDir, FileName);
        if (!File.Exists(file) || !Config.OwnerSeal.IsGenuine(file))
        {
            return new RunStoreOptions();
        }

        try
        {
            var json = File.ReadAllText(file);
            using var doc = JsonDocument.Parse(json);
            string? Text(string name) =>
                doc.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            return new RunStoreOptions { Root = Text("root"), Folder = Text("folder") };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new RunStoreOptions();
        }
    }

    public static void Save(AgentPaths paths, RunStoreOptions options)
    {
        var chosen = string.IsNullOrWhiteSpace(options.Folder) ? null : options.Folder.Trim();
        if ((chosen is null ? ValidateNew(options.Root, paths) : DataFolderChoice.ValidateNew(chosen, paths)) is { } invalid)
        {
            throw new ArgumentException(invalid, nameof(options));
        }

        Directory.CreateDirectory(paths.ConfigDir);
        var file = Path.Combine(paths.ConfigDir, FileName);
        var tmp = file + ".tmp";
        // With a data folder, "root" is only for older versions.
        var obj = new JsonObject
        {
            ["root"] = chosen is null ? options.Root : Path.Combine(chosen, DataFolderChoice.RunsName),
        };
        if (chosen is not null)
        {
            obj["folder"] = chosen;
        }

        var json = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var former = File.Exists(file) ? File.ReadAllBytes(file) : null;
        File.WriteAllText(tmp, json);
        File.Move(tmp, file, overwrite: true);
        try
        {
            Config.OwnerSeal.Write(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without its seal the new choice does not count; the former seal is still there and fits the former file.
            if (former is null)
            {
                File.Delete(file);
            }
            else
            {
                File.WriteAllBytes(file, former);
            }

            throw;
        }
    }
}
