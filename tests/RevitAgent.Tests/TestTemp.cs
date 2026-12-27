using System.Diagnostics;
using System.IO;

namespace RevitAgent.Tests;

/// <summary>
/// One folder in %TEMP% for all temporary folders of one test run. A run makes thousands of them and most tests
/// leave theirs behind, so the whole folder goes when the run ends; what a killed run left goes at the next one.
/// </summary>
internal static class TestTemp
{
    private static readonly string Parent = Path.Combine(Path.GetTempPath(), "ra-tests");
    private static readonly Lazy<string> Run = new(Start);

    public static string Root => Run.Value;

    private static string Start()
    {
        using var me = Process.GetCurrentProcess();
        var root = Path.Combine(Parent, NameOf(me.Id, me.StartTime));
        Directory.CreateDirectory(root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete(root);
        _ = Task.Run(() => DeleteDeadRuns(Parent, root));
        return root;
    }

    /// <summary>The start time is in the name: Windows gives the number of a dead process to a new one.</summary>
    internal static string NameOf(int pid, DateTime started) => $"{pid}-{started:MMddHHmmss}";

    internal static void DeleteDeadRuns(string parent, string own)
    {
        foreach (var dir in Directory.GetDirectories(parent))
        {
            if (!string.Equals(dir, own, StringComparison.OrdinalIgnoreCase) && !IsAlive(Path.GetFileName(dir)))
                Delete(dir);
        }
    }

    internal static bool IsAlive(string name)
    {
        // A name that this class did not give is not its to delete.
        var parts = System.Text.RegularExpressions.Regex.Match(name, @"^(\d+)-\d{10}$");
        if (!parts.Success || !int.TryParse(parts.Groups[1].Value, out var pid)) return true;
        try
        {
            using var process = Process.GetProcessById(pid);
            return NameOf(pid, process.StartTime) == name;
        }
        catch (ArgumentException) { return false; }              // no such process
        catch (InvalidOperationException) { return false; }      // it has just ended
        catch (System.ComponentModel.Win32Exception) { return true; } // it may not be asked: leave the folder
    }

    // Directory.Delete takes a junction away and leaves what it points to.
    private static void Delete(string dir)
    {
        foreach (var sub in Entries(dir))
        {
            try { Directory.Delete(sub, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string[] Entries(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
