using System.Globalization;
using System.Text;

namespace RevitAgent.Core.Audit;

/// <summary>
/// The files under <c>audit</c> and <c>logs</c>. Text logs are named after the program that writes them (<c>gateway</c>, <c>shim</c>)
/// and the day. Writing never throws: a log must not break the work it describes.
/// </summary>
public static class LogFiles
{
    /// <summary>Logs, audit files and problem reports nobody wrote to for this long are deleted. Run folders never are.</summary>
    public const int KeepDays = 90;

    private const int Attempts = 5;

    /// <summary>Adds a line, with the full exception, to <c>logs\&lt;program&gt;-yyyyMMdd.log</c>.</summary>
    public static void Write(AgentPaths paths, string program, string message, Exception? ex = null)
    {
        try
        {
            var now = DateTimeOffset.Now;
            var file = Path.Combine(paths.LogDir, program + "-" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");
            Append(file, $"[{now:O}] {message}{(ex is null ? string.Empty : Environment.NewLine + ex)}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Appends to a file that another program may hold for a moment (a reader, a second gateway): a line is worth waiting for.</summary>
    internal static void Append(string file, string text)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.AppendAllText(file, text, new UTF8Encoding(false));
                return;
            }
            catch (IOException) when (attempt < Attempts)
            {
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>Opens a log for reading without getting in the way of the program that writes it.</summary>
    internal static FileStream OpenShared(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Deletes what is older than <see cref="KeepDays"/>. The Bridge cleans its own logs. Returns how many files went.</summary>
    public static int DeleteOld(AgentPaths paths, DateTime nowUtc)
    {
        var deleted = 0;
        foreach (var (dir, pattern) in new[] { (paths.AuditDir, "*.jsonl"), (paths.LogDir, "gateway-*.log"), (paths.LogDir, "shim-*.log"), (paths.ReportsDir, "revitagent-report-*") })
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, pattern).Where(f => File.GetLastWriteTimeUtc(f) < nowUtc.AddDays(-KeepDays)).ToArray())
                {
                    File.Delete(file);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Tried again at the next start.
            }
        }

        return deleted;
    }
}
