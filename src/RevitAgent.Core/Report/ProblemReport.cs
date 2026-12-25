namespace RevitAgent.Core.Report;

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Install;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.Tools;

/// <summary>What a problem report is made of. The owner can leave out everything but the facts.</summary>
public enum ReportPart
{
    /// <summary>Versions, names of the calls that failed, error codes, times. No file or project names.</summary>
    Facts,

    /// <summary>The logs of the last days: error texts, with file and project names.</summary>
    Logs,

    /// <summary>The newest scenario run that did not pass: scenario, results, pictures of Revit.</summary>
    FailedRun,

    /// <summary>Files the owner added.</summary>
    Files,
}

/// <param name="Text">What the owner writes about the problem.</param>
/// <param name="Files">Files the owner adds.</param>
/// <param name="Run">The run that the owner was shown; null = the newest that failed.</param>
public sealed record ReportRequest(string Text = "", IReadOnlyList<string>? Files = null, bool Logs = true, bool FailedRun = true, RunSummary? Run = null);

/// <summary>Why something is not in the ZIP.</summary>
public enum LeftOutReason
{
    NotThere,
    CannotBeRead,

    /// <summary>The older pictures of a long run; the newest ones are in it.</summary>
    TooManyPictures,

    /// <summary>Revit's own log, copied by a run in which Revit crashed. It names the computer, its network and other models.</summary>
    RevitJournal,
}

/// <param name="What">The name it would have in the ZIP, or how many.</param>
public sealed record LeftOut(string What, LeftOutReason Reason)
{
    /// <summary>For the developer who reads the ZIP; the dashboard has its own words in the owner's language.</summary>
    public override string ToString() => Reason switch
    {
        LeftOutReason.NotThere => $"{What} (not there)",
        LeftOutReason.TooManyPictures => $"{What} older pictures of the run",
        LeftOutReason.RevitJournal => $"{What} (Revit's own log: it names the computer, its network and other models)",
        _ => $"{What} (cannot be read)",
    };
}

/// <param name="File">The finished ZIP.</param>
/// <param name="LeftOut">What could be in it and is not.</param>
/// <param name="HasNames">Logs or a run are in it, and with them names of files and projects.</param>
public sealed record ReportResult(string File, long Bytes, IReadOnlyList<LeftOut> LeftOut, bool HasNames = false)
{
    /// <summary>GitHub Issues takes ZIP files up to this size.</summary>
    public const long GithubLimit = 25 * 1024 * 1024;

    public bool FitsGithub => Bytes <= GithubLimit;

    /// <summary>Opens its folder with the file picked. Here, not in the dashboard, so that a dashboard that cannot start can do it too.</summary>
    public static void ShowInFolder(string file) => Process.Start("explorer.exe", $"/select,\"{file}\"").Dispose();
}

/// <summary>
/// Gathers what a developer needs to understand a problem into one ZIP under <see cref="AgentPaths.ReportsDir"/>. It reads files and
/// sends nothing. Never in it: models, settings, bot tokens (see <see cref="ReportMask"/>), unless the owner adds such a file.
/// </summary>
public sealed class ProblemReport
{
    private const int LogDays = 3;
    private const int BridgeLogs = 6;
    private const int MaxFailedCalls = 2_000;
    private const int ListedFailures = 20;
    private const long MaxLogBytes = 20 * 1024 * 1024;
    private const long MaxPictureBytes = 12 * 1024 * 1024;
    private const int MaxNameChars = 120;
    private const int MaxExtensionChars = 12;

    private static readonly string[] TextTypes = { ".json", ".jsonl", ".md", ".html", ".txt", ".log", ".yaml", ".yml", ".csv" };
    private static readonly string[] PictureTypes = { ".png", ".jpg", ".jpeg" };

    private readonly AgentPaths _paths;
    private readonly BridgeInstaller? _bridges;
    private readonly Func<DateTimeOffset> _now;
    private readonly ReportMask _mask;
    private readonly DateTimeOffset _allRunsBegan;

    /// <param name="bridges">Tells which Revit and Bridge versions are here; null = the ones of this computer.</param>
    /// <param name="allRunsBegan">A run that began before this and has no result was cut off; null = the start of this program, which runs them.</param>
    public ProblemReport(AgentPaths paths, BridgeInstaller? bridges = null, Func<DateTimeOffset>? now = null, DateTimeOffset? allRunsBegan = null)
    {
        _allRunsBegan = allRunsBegan ?? Process.GetCurrentProcess().StartTime;
        _paths = paths;
        _bridges = bridges;
        _now = now ?? (() => DateTimeOffset.Now);
        _mask = ReportMask.ForThisUser();
    }

    /// <summary>One file of the ZIP. A source that cannot be opened is left out and named.</summary>
    /// <param name="Text">A log: goes line by line through <see cref="ReportMask"/>.</param>
    private sealed record Item(ReportPart Part, string Name, Func<Stream> Open, bool Text = false);

    /// <summary>Writes the ZIP and reads it back before it gets its name, so a file with that name is always a whole one.</summary>
    /// <exception cref="IOException">The ZIP could not be written or read back.</exception>
    public ReportResult Create(ReportRequest request)
    {
        var leftOut = new List<LeftOut>();
        var items = Facts().ToList();
        if (request.Logs)
        {
            items.AddRange(Logs());
        }

        if (request.FailedRun && (request.Run ?? LastFailedRun()) is { } run)
        {
            items.AddRange(FailedRun(run, leftOut));
        }

        items.AddRange(OwnerFiles(request.Files ?? Array.Empty<string>()));

        var file = NewName();
        var unfinished = file + ".part";
        Dictionary<string, byte[]> written;
        try
        {
            using (var stream = new FileStream(unfinished, FileMode.Create, FileAccess.Write))
            {
                written = WriteZip(stream, items, leftOut, (names, left) => Summary(request.Text, names, left));
            }

            ReadBack(unfinished, written);
            System.IO.File.Move(unfinished, file);
        }
        finally
        {
            System.IO.File.Delete(unfinished); // still there only when something went wrong
        }

        return new ReportResult(file, new FileInfo(file).Length, leftOut, items.Any(i => i.Part is ReportPart.Logs or ReportPart.FailedRun && written.ContainsKey(i.Name)));
    }

    /// <summary>How large a part becomes in the ZIP; 0 = there is nothing of it.</summary>
    public long Measure(ReportPart part)
    {
        var items = (part switch
        {
            ReportPart.Facts => Facts(),
            ReportPart.Logs => Logs(),
            ReportPart.FailedRun when LastFailedRun() is { } run => FailedRun(run, new List<LeftOut>()),
            _ => Array.Empty<Item>(),
        }).ToList();
        if (items.Count == 0)
        {
            return 0;
        }

        using var stream = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        WriteZip(stream, items, new List<LeftOut>());
        return stream.Length;
    }

    private string NewName()
    {
        var name = "revitagent-report-" + _now().ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture);
        for (var n = 1; ; n++)
        {
            var file = Path.Combine(_paths.ReportsDir, name + (n == 1 ? string.Empty : "-" + n) + ".zip");
            if (!System.IO.File.Exists(file))
            {
                return file;
            }
        }
    }

    // ---------------------------------------------------------------- what goes in

    private IEnumerable<Item> Facts()
    {
        yield return Generated("versions.json", () => JsonSerializer.Serialize(Versions(), new JsonSerializerOptions(GatewayJson.Options) { WriteIndented = true }));
        yield return Generated("failed-calls.jsonl", () => string.Join("\n", FailedCalls().TakeLast(MaxFailedCalls).Select(c => JsonSerializer.Serialize(c, GatewayJson.Options))));
        yield return Generated("exceptions.txt", () => string.Join("\n", Exceptions()));
    }

    private static Item Generated(string name, Func<string> text) =>
        new(ReportPart.Facts, name, () => new MemoryStream(Encoding.UTF8.GetBytes(text())));

    private IEnumerable<Item> Logs()
    {
        foreach (var file in RecentLogs())
        {
            var folder = Path.GetFileName(Path.GetDirectoryName(file)!);
            yield return new Item(ReportPart.Logs, folder + "/" + Path.GetFileName(file), () => OpenEnd(file), Text: true);
        }
    }

    private IEnumerable<string> RecentLogs()
    {
        // The updater keeps its own log.
        var updater = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack"));
        return AuditFiles()
            .Concat(Newest(_paths.LogDir, "gateway-*.log", LogDays))
            .Concat(Newest(_paths.LogDir, "shim-*.log", LogDays))
            .Concat(Newest(_paths.LogDir, "bridge-*.log", BridgeLogs))
            .Concat(ProgramInfo.IsInstalled && updater.Exists ? Newest(updater.FullName, "velopack_RevitAgentApp*.log", 1) : Array.Empty<string>());
    }

    private string[] AuditFiles() => Newest(_paths.AuditDir, "*.jsonl", LogDays);

    private static string[] Newest(string dir, string pattern, int count) =>
        Directory.EnumerateFiles(dir, pattern).OrderByDescending(System.IO.File.GetLastWriteTimeUtc).Take(count).ToArray();

    /// <summary>
    /// The newest scenario run that failed. One that never got a verdict failed too when the program that ran it is gone. (A folder an
    /// AI made for free work has no scenario.)
    /// </summary>
    public RunSummary? LastFailedRun() => new RunStore(_paths, new GatewayPolicy()).ListRuns(new RunFilter { Limit = 500 }).FirstOrDefault(r =>
        Directory.Exists(r.RunDir) &&
        (r.Verdict is "FAIL" or "ERROR" or "BLOCKED" ||
         (r.Verdict == "RUNNING" && r.StartedAt < _allRunsBegan && System.IO.File.Exists(Path.Combine(r.RunDir, "scenario", Scenario.ScenarioDefinition.FileName)))));

    private IEnumerable<Item> FailedRun(RunSummary run, List<LeftOut> leftOut)
    {
        var files = new DirectoryInfo(run.RunDir).GetFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => Is(f, TextTypes)))
        {
            var name = NameOf(file);
            if (file.Name.StartsWith("journal.", StringComparison.OrdinalIgnoreCase))
            {
                leftOut.Add(new LeftOut(name, LeftOutReason.RevitJournal));
                continue;
            }

            // Older runs hold a copy of the whole audit log.
            var open = file.Name == "audit.jsonl" && run.EndedAt is { } ended
                ? () => new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", RunStore.AuditLinesDuring(file.FullName, run.StartedAt, ended))))
                : (Func<Stream>)(() => OpenEnd(file.FullName));
            yield return new Item(ReportPart.FailedRun, name, open, Text: true);
        }

        long pictures = 0;
        var skipped = 0;
        foreach (var file in files.Where(f => Is(f, PictureTypes)).OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if ((pictures += file.Length) > MaxPictureBytes)
            {
                skipped++;
                continue;
            }

            yield return new Item(ReportPart.FailedRun, NameOf(file), () => LogFiles.OpenShared(file.FullName));
        }

        if (skipped > 0)
        {
            leftOut.Add(new LeftOut(skipped.ToString(CultureInfo.InvariantCulture), LeftOutReason.TooManyPictures));
        }

        string NameOf(FileInfo file) => "run/" + ShortName(_mask.Line(Path.GetRelativePath(run.RunDir, file.FullName)), names);
    }

    private static bool Is(FileInfo file, string[] types) => types.Contains(file.Extension, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<Item> OwnerFiles(IReadOnlyList<string> files)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return files.Select(file => new Item(ReportPart.Files, "files/" + ShortName(Path.GetFileName(file), names), () => LogFiles.OpenShared(file))).ToArray();
    }

    /// <summary>Windows PowerShell cannot unpack long names, and no two may be the same.</summary>
    private static string ShortName(string name, HashSet<string> taken)
    {
        name = name.Replace('\\', '/');
        var extension = Path.GetExtension(name) is { Length: <= MaxExtensionChars } usual ? usual : string.Empty; // "Error at 10.35 in the …" has none
        if (name.Length > MaxNameChars)
        {
            var end = MaxNameChars - extension.Length;
            name = name[..(char.IsHighSurrogate(name[end - 1]) ? end - 1 : end)] + extension; // half an emoji is no valid name
        }

        for (var n = 2; !taken.Add(name); n++)
        {
            name = name[..^extension.Length].TrimEnd() + "-" + n + extension;
        }

        return name;
    }

    /// <summary>The end of a log, from the start of a line on. The program that writes it is not disturbed.</summary>
    private static Stream OpenEnd(string file)
    {
        var stream = LogFiles.OpenShared(file);
        if (stream.Length > MaxLogBytes)
        {
            stream.Seek(-MaxLogBytes, SeekOrigin.End);
            while (stream.ReadByte() is not ('\n' or -1))
            {
            }
        }

        return stream;
    }

    // ---------------------------------------------------------------- the facts

    private object Versions() => new
    {
        made_at = _now(),
        revitagent = ProgramInfo.FullVersion,
        installed = ProgramInfo.IsInstalled,
        windows = RuntimeInformation.OSDescription,
        dotnet = RuntimeInformation.FrameworkDescription,
        language = CultureInfo.CurrentUICulture.Name,
        revit = Revits(),
    };

    private object[] Revits()
    {
        try
        {
            var bridges = _bridges ?? new BridgeInstaller(BridgeInstallEnvironment.ForCurrentUser(_paths, new Bridge.SystemRevitProcessProbe()));
            return bridges.Environment.Installations().Join(bridges.States(), r => r.Year, b => b.Year, (r, b) => (object)new
            {
                year = r.Year,
                build = r.ProductVersion,
                bridge = b.Version,
                bridge_up_to_date = b.Installed ? b.UpToDate : (bool?)null,
            }).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new object[] { new { error = ex.GetType().Name } };
        }
    }

    private sealed record FailedCall(DateTimeOffset At, string Tool, string? ErrorCode, long DurationMs);

    private IReadOnlyList<FailedCall> FailedCalls()
    {
        var calls = new List<FailedCall>();
        foreach (var file in AuditFiles())
        {
            foreach (var line in ReadLines(file).Where(l => l.Contains("\"ok\":false", StringComparison.Ordinal)))
            {
                try
                {
                    if (JsonSerializer.Deserialize<AuditEntry>(line, GatewayJson.Options) is { } call)
                    {
                        // The name of a tool that does not exist is free text of an AI.
                        calls.Add(new FailedCall(call.At, call.Permission == ToolRegistry.UnknownPermission ? "(unknown tool)" : call.Tool, call.ErrorCode, call.DurationMs));
                    }
                }
                catch (JsonException)
                {
                    // a half-written line
                }
            }
        }

        return calls.OrderBy(c => c.At).ToArray();
    }

    /// <summary>What kind of exception, when and where in the code. Not its message, which can hold a file or project name.</summary>
    private IEnumerable<string> Exceptions()
    {
        foreach (var file in RecentLogs().Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)))
        {
            var time = string.Empty;
            var name = Path.GetFileNameWithoutExtension(file) + " ";
            foreach (var line in ReadLines(file))
            {
                if (TimeAtStart.Match(line) is { Success: true } at)
                {
                    time = name + at.Value.Trim('[', ']') + " ";
                }

                if (ExceptionName.Match(line) is { Success: true } exception)
                {
                    yield return time + exception.Groups[1].Value;
                }
                else if (StackLine.Match(line) is { Success: true } stack)
                {
                    yield return "   " + BuildFolder.Replace(stack.Value.Trim(), " in $1");
                }
            }
        }
    }

    private static readonly Regex TimeAtStart = new(@"^\[?\d{4}-\d\d-\d\d[T ][\d:.+-]+\]?", RegexOptions.CultureInvariant);
    private static readonly Regex ExceptionName = new(@"(?:^|\| | ---> )((?:[A-Za-z_]\w*\.)+\w*Exception(?: \(0x[0-9A-Fa-f]+\))?)(?=:|$)", RegexOptions.CultureInvariant);
    private static readonly Regex StackLine = new(@"^\s+at [\w<].*", RegexOptions.CultureInvariant);
    private static readonly Regex BuildFolder = new(@" in .*[\\/]([^\\/]+:line \d+)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking); // a log line can be very long

    private static IEnumerable<string> ReadLines(string file)
    {
        StreamReader reader;
        try
        {
            reader = new StreamReader(OpenEnd(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        using (reader)
        {
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
        }
    }

    private string Summary(string text, IReadOnlyList<string> names, IReadOnlyList<LeftOut> leftOut)
    {
        var failures = FailedCalls();
        var s = new StringBuilder();
        s.AppendLine("RevitAgent problem report, " + _now().ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
        s.AppendLine("RevitAgent " + ProgramInfo.FullVersion + (ProgramInfo.IsInstalled ? string.Empty : " (build folder)") + ", " + RuntimeInformation.OSDescription);
        s.AppendLine().AppendLine("WHAT THE USER WROTE").AppendLine(string.IsNullOrWhiteSpace(text) ? "(nothing)" : text.Trim());
        s.AppendLine().AppendLine($"LAST FAILED CALLS ({failures.Count} in the last {LogDays} days of use)");
        foreach (var call in failures.TakeLast(ListedFailures).Reverse())
        {
            s.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{call.At:yyyy-MM-dd HH:mm:ss}  {call.Tool}  {call.ErrorCode}  {call.DurationMs} ms"));
        }

        s.AppendLine().AppendLine("FILES").AppendJoin(Environment.NewLine, names).AppendLine();
        if (leftOut.Count > 0)
        {
            s.AppendLine().AppendLine("LEFT OUT").AppendJoin(Environment.NewLine, leftOut).AppendLine();
        }

        return s.ToString();
    }

    // ---------------------------------------------------------------- the ZIP

    /// <summary>Returns the SHA-256 of every file as it was written.</summary>
    /// <param name="summary">Makes the first file to read from what went in and what did not.</param>
    private Dictionary<string, byte[]> WriteZip(Stream target, IEnumerable<Item> items, List<LeftOut> leftOut, Func<IReadOnlyList<string>, IReadOnlyList<LeftOut>, string>? summary = null)
    {
        var written = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
        foreach (var item in items)
        {
            try
            {
                using var source = item.Open();
                written[item.Name] = WriteEntry(zip, item.Name, to => Copy(source, to, item.Text));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !IsDiskFull(ex))
            {
                leftOut.Add(new LeftOut(item.Name, ex is FileNotFoundException or DirectoryNotFoundException ? LeftOutReason.NotThere : LeftOutReason.CannotBeRead));
            }
        }

        if (summary is not null)
        {
            var text = Encoding.UTF8.GetBytes(summary(written.Keys.ToArray(), leftOut));
            written["summary.txt"] = WriteEntry(zip, "summary.txt", to => to.Write(text));
        }

        return written;
    }

    private static byte[] WriteEntry(ZipArchive zip, string name, Action<Stream> write)
    {
        using var sha = SHA256.Create();
        using (var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
        using (var both = new CryptoStream(entry, sha, CryptoStreamMode.Write))
        {
            write(both);
        }

        return sha.Hash!;
    }

    private void Copy(Stream source, Stream target, bool text)
    {
        if (!text)
        {
            source.CopyTo(target);
            return;
        }

        using var reader = new StreamReader(source);
        using var writer = new StreamWriter(target, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        while (reader.ReadLine() is { } line)
        {
            writer.WriteLine(_mask.Line(line));
        }
    }

    private const int DiskFull = unchecked((int)0x80070070);

    private static bool IsDiskFull(Exception ex) => ex.HResult == DiskFull;

    private static void ReadBack(string file, Dictionary<string, byte[]> written)
    {
        using var zip = ZipFile.OpenRead(file);
        foreach (var (name, hash) in written)
        {
            using var content = zip.GetEntry(name)?.Open() ?? throw new IOException($"'{name}' is missing in the ZIP.");
            if (!SHA256.HashData(content).AsSpan().SequenceEqual(hash))
            {
                throw new IOException($"'{name}' cannot be read back from the ZIP.");
            }
        }
    }
}
