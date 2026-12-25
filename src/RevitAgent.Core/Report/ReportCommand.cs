namespace RevitAgent.Core.Report;

using System.Text.Json;

/// <summary>
/// <c>RevitAgent.Shim.exe report</c>: makes the same ZIP as the dashboard's "Report a problem", for when the dashboard does not open.
/// Prints one JSON line of plain ASCII (other letters escaped), like <see cref="Notify.AskCommand"/>.
/// </summary>
public static class ReportCommand
{
    public const string Verb = "report";

    public const int ExitMade = 0;
    public const int ExitFailed = 1;
    public const int ExitInvalid = 2;

    public const string Usage = """
        Gather logs, versions and errors into one ZIP. Nothing is sent anywhere.

        RevitAgent.Shim.exe report [--text <what happened>] [--file <path to add>]... [--no-logs] [--no-run]

        --no-logs leaves out the full logs, --no-run the last failed scenario run: both hold file and project names.
        Prints one JSON line: {file, bytes, left_out}, or {error}.
        Exit code: 0 made, 1 could not be made, 2 wrong arguments.
        """;

    /// <param name="args">What follows the word report.</param>
    public static int Run(IReadOnlyList<string> args, ProblemReport report, TextWriter output)
    {
        var request = new ReportRequest();
        var files = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--help" or "-h":
                    output.WriteLine(Usage);
                    return ExitMade;
                case "--text" when i + 1 < args.Count:
                    request = request with { Text = args[++i] };
                    break;
                case "--file" when i + 1 < args.Count && args[i + 1].Length > 0:
                    files.Add(Path.GetFullPath(args[++i]));
                    break;
                case "--no-logs":
                    request = request with { Logs = false };
                    break;
                case "--no-run":
                    request = request with { FailedRun = false };
                    break;
                default:
                    return Print(ExitInvalid, new { error = $"Unknown or incomplete argument '{args[i]}'. See: RevitAgent.Shim.exe report --help" });
            }
        }

        try
        {
            var made = report.Create(request with { Files = files });
            return Print(ExitMade, new { file = made.File, bytes = made.Bytes, left_out = made.LeftOut.Select(l => l.ToString()) });
        }
        catch (Exception ex)
        {
            return Print(ExitFailed, new { error = ex.Message });
        }

        int Print(int exitCode, object result)
        {
            output.WriteLine(JsonSerializer.Serialize(result));
            return exitCode;
        }
    }
}
