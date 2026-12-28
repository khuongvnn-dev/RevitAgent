using RevitAgent.Core.Policy;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Schedule;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.RunStore;

/// <summary>
/// The one folder the owner can choose for what RevitAgent makes: &lt;data&gt;\scenarios, &lt;data&gt;\runs and &lt;data&gt;\captures.
/// Settings, audit and logs stay in the home folder. Of the data folder only &lt;data&gt;\runs is part of the sandbox.
/// </summary>
public static class DataFolderChoice
{
    public const string RunsName = "runs";
    public const string ScenariosName = "scenarios";
    public const string CapturesName = "captures";

    /// <summary>The end of the name of a scenario copy that is not complete yet.</summary>
    public const string CopyingSuffix = ".copying";

    private const string InUse = "The folder is used for runs or captures, or lies in such a folder: pick the folder above it, or another one.";

    /// <summary>An empty text and the home folder itself both mean: no folder of the owner's own.</summary>
    public static bool IsDefault(string? folder, AgentPaths paths) => string.IsNullOrWhiteSpace(folder) || Same(folder, paths.Root);

    /// <summary>Why <paramref name="folder"/> can never be the data folder, or null. Also checked on every read of the stored choice.</summary>
    public static string? Validate(string? folder, AgentPaths paths)
    {
        if (IsDefault(folder, paths))
        {
            return null;
        }

        if (RunStoreOptions.Validate(folder) is { } invalid)
        {
            return invalid;
        }

        var full = Full(folder!);
        if (RealPath.IsInside(full, paths.DefaultRunsDir) || RealPath.IsInside(full, paths.DefaultCapturesDir))
        {
            return InUse;
        }

        return RealPath.IsInside(full, paths.Root) || RealPath.IsInside(paths.Root, full)
            ? $"The folder holds the settings of RevitAgent ({paths.Root}): pick another one."
            : null;
    }

    /// <summary>
    /// Why the owner cannot pick <paramref name="folder"/> now (null = allowed). The data folder may hold other files; what lies
    /// in its runs folder would count as copies that an AI may change, so that one must be new or RevitAgent's own.
    /// </summary>
    public static string? ValidateNew(string? folder, AgentPaths paths)
    {
        if (Validate(folder, paths) is { } invalid)
        {
            return invalid;
        }

        if (IsDefault(folder, paths))
        {
            return null;
        }

        var full = Full(folder!);
        var currentRuns = paths.RunsDir;
        var currentCaptures = Path.Combine(paths.DataDir, CapturesName);
        if (RealPath.IsInside(full, currentRuns) || RealPath.IsInside(full, currentCaptures))
        {
            return InUse;
        }

        if (File.Exists(full))
        {
            return "That is a file: pick a folder.";
        }

        var runs = Path.Combine(full, RunsName);
        var captures = Path.Combine(full, CapturesName);
        try
        {
            foreach (var sub in new[] { runs, captures, Path.Combine(full, ScenariosName) })
            {
                if (File.Exists(sub))
                {
                    return $"'{sub}' is a file, and RevitAgent needs a folder of that name: pick another folder.";
                }

                if (Directory.Exists(sub) && File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint))
                {
                    return $"'{sub}' is a link (junction or symlink): pick another folder.";
                }
            }

            if (File.Exists(Path.Combine(runs, RunStore.IndexJsonlFile)))
            {
                return null; // RevitAgent used this folder before
            }

            if (!Same(runs, currentRuns) && HasEntries(runs))
            {
                return $"The folder '{runs}' is not empty, and an AI may change everything in the run folder: pick another folder.";
            }

            return !Same(captures, currentCaptures) && HasEntries(captures)
                ? $"The folder '{captures}' is not empty, and RevitAgent keeps its own pictures there: pick another folder."
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The folder cannot be read: " + ex.Message;
        }
    }

    /// <summary>The error for a call while the drive of the data folder or the run folder is not there, or null.</summary>
    public static GatewayException? Unavailable(AgentPaths paths) =>
        new[] { paths.DataDir, paths.RunsDir }.FirstOrDefault(f => Path.GetPathRoot(f) is { Length: > 0 } drive && !Directory.Exists(drive)) is { } missing
            ? GatewayException.Dependency($"The data folder {missing} is not available: connect the drive, or choose another folder in Settings.")
            : null;

    /// <summary>
    /// Makes <paramref name="folder"/> (empty = the home folder) the data folder. Nothing is moved or deleted: the scenarios are
    /// copied into it. The choice is saved last, so that a failure changes no setting. Returns the names of the scenarios that
    /// were not copied because something else has that name there.
    /// </summary>
    public static IReadOnlyList<string> Choose(string? folder, AgentPaths paths)
    {
        if (ValidateNew(folder, paths) is { } invalid)
        {
            throw new ArgumentException(invalid, nameof(folder));
        }

        var chosen = IsDefault(folder, paths) ? paths.Root : Full(folder!);
        var library = ScenarioLibraryOptions.GetEffectiveLibraryDir(paths);
        var runs = Path.Combine(chosen, RunsName);
        var scenarios = Path.Combine(chosen, ScenariosName);
        var runsWereEmpty = !HasEntries(runs);
        Directory.CreateDirectory(runs);
        Directory.CreateDirectory(scenarios);
        Directory.CreateDirectory(Path.Combine(chosen, CapturesName));
        if (runsWereEmpty)
        {
            // By this file the folder is recognised when it is chosen again.
            File.AppendAllText(Path.Combine(runs, RunStore.IndexJsonlFile), string.Empty);
        }

        var (copies, skipped) = CopyScenarios(library, scenarios);
        var store = new ScheduleConfigStore(paths);
        var schedule = store.Load();
        var before = schedule.Scenarios;
        schedule.Scenarios = before.Select(s => !string.IsNullOrWhiteSpace(s) && copies.TryGetValue(Full(s), out var copy) ? copy : s).ToList();
        var moved = !schedule.Scenarios.SequenceEqual(before);
        if (moved)
        {
            store.Save(schedule);
        }

        try
        {
            RunStoreOptions.Save(paths, new RunStoreOptions { Folder = chosen });
        }
        catch when (moved)
        {
            schedule.Scenarios = before;
            store.Save(schedule);
            throw;
        }

        return skipped;
    }

    /// <summary>
    /// An older version had two folders. When they are &lt;x&gt;\runs and &lt;x&gt;\scenarios, &lt;x&gt; is the data folder and nothing has
    /// to move. Called at every start; every other setup stays as it is.
    /// </summary>
    public static void TakeOverOld(AgentPaths paths)
    {
        try
        {
            var options = RunStoreOptions.Load(paths); // empty for a file without a genuine seal
            if (!string.IsNullOrWhiteSpace(options.Folder) || string.IsNullOrWhiteSpace(options.Root) || RunStoreOptions.Validate(options.Root, paths) is not null)
            {
                return;
            }

            var root = Full(options.Root);
            if (Path.GetDirectoryName(root) is { } parent && !IsDefault(parent, paths)
                && string.Equals(Path.GetFileName(root), RunsName, StringComparison.OrdinalIgnoreCase)
                && ScenarioLibraryOptions.Load(paths).LibraryDir is { Length: > 0 } library && Same(library, Path.Combine(parent, ScenariosName))
                // scenarios.json has no seal: it must not turn pictures of the owner into evidence of RevitAgent.
                && !HasEntries(Path.Combine(parent, CapturesName))
                && ValidateNew(parent, paths) is null)
            {
                RunStoreOptions.Save(paths, new RunStoreOptions { Folder = parent });
            }
        }
        catch (Exception)
        {
            // It must not stop the start: the two folders stay in use, and Settings says so.
        }
    }

    /// <summary>The two folders of an older setup that are not one data folder, or null.</summary>
    public static (string Scenarios, string Runs)? SeparateFolders(AgentPaths paths)
    {
        if (!string.IsNullOrWhiteSpace(RunStoreOptions.Load(paths).Folder))
        {
            return null;
        }

        var scenarios = ScenarioLibraryOptions.GetEffectiveLibraryDir(paths);
        var runs = paths.RunsDir;
        return Same(scenarios, paths.ScenariosDir) && Same(runs, paths.DefaultRunsDir) ? null : (scenarios, runs);
    }

    /// <summary>
    /// Copies every scenario that is not there yet. Returns where each one of <paramref name="from"/> now is in
    /// <paramref name="to"/>, and the names of those that are not there because something else has the name.
    /// </summary>
    private static (Dictionary<string, string> Copies, List<string> Skipped) CopyScenarios(string from, string to)
    {
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        if (!Directory.Exists(from) || Same(from, to))
        {
            return (copies, skipped);
        }

        foreach (var source in Directory.GetDirectories(from))
        {
            var name = Path.GetFileName(source);
            var target = Path.Combine(to, name);
            if (!File.Exists(Path.Combine(source, ScenarioDefinition.FileName)) || name.EndsWith(CopyingSuffix, StringComparison.OrdinalIgnoreCase)
                || RealPath.IsInside(target, source))
            {
                continue;
            }

            if (!Directory.Exists(target) && !File.Exists(target))
            {
                Copy(source, target);
            }
            else if (!Directory.Exists(target) || !SameFiles(source, target))
            {
                skipped.Add(name); // it is not overwritten, and the schedule keeps the old one
                continue;
            }

            copies[Full(source)] = target;
        }

        return (copies, skipped);
    }

    // Under another name until it is complete: a copy that was cut short is made again.
    private static void Copy(string source, string target)
    {
        var part = target + CopyingSuffix;
        if (Directory.Exists(part))
        {
            Directory.Delete(part, recursive: true); // left by an earlier try
        }

        try
        {
            foreach (var file in FilesIn(source).OrderBy(f => string.Equals(f, ScenarioDefinition.FileName, StringComparison.OrdinalIgnoreCase)))
            {
                var copy = Path.Combine(part, file);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(Path.Combine(source, file), copy);
            }

            Directory.Move(part, target);
        }
        catch
        {
            if (Directory.Exists(part))
            {
                Directory.Delete(part, recursive: true); // made just above
            }

            throw;
        }
    }

    private static bool SameFiles(string a, string b)
    {
        var files = FilesIn(a).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return files.SequenceEqual(FilesIn(b).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)
            && files.All(f => File.ReadAllBytes(Path.Combine(a, f)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(b, f))));
    }

    // The files of a scenario, as paths inside it. A linked folder is not followed.
    private static IEnumerable<string> FilesIn(string folder, string inside = "")
    {
        var at = Path.Combine(folder, inside);
        return Directory.GetFiles(at).Select(f => Path.Combine(inside, Path.GetFileName(f)))
            .Concat(Directory.GetDirectories(at).Where(d => new DirectoryInfo(d).LinkTarget is null)
                .SelectMany(d => FilesIn(folder, Path.Combine(inside, Path.GetFileName(d)))));
    }

    private static bool HasEntries(string folder) => Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    private static bool Same(string a, string b)
    {
        try
        {
            return string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
