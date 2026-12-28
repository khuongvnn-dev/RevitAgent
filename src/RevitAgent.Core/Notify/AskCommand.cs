using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Notify;

/// <summary>Parsed command line of <c>RevitAgent.Shim.exe ask</c>.</summary>
public sealed record AskArguments(string From, string Title, string Text, IReadOnlyList<string> Options, string Safe)
{
    public int? TimeoutMinutes { get; init; }

    public string? ImagePath { get; init; }

    public int? Columns { get; init; }

    public bool? Confirm { get; init; }

    public string? PipeName { get; init; }

    public string? HostExe { get; init; }

    public bool Autostart { get; init; } = true;
}

/// <summary>
/// Exit code and the one JSON line the command prints. The line is plain ASCII (other letters as JSON escapes): Windows PowerShell 5.1
/// decodes the output of a program with the old console code page, and a Vietnamese choice would no longer equal the option.
/// </summary>
public sealed record AskOutcome
{
    public AskOutcome(int exitCode, string json)
    {
        ExitCode = exitCode;
        Json = string.Concat(json.Select(c => c < 128 ? c.ToString() : "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture)));
    }

    public int ExitCode { get; }

    public string Json { get; }
}

/// <summary>
/// <c>RevitAgent.Shim.exe ask</c>: asks the owner on Telegram from any script or agent, without an MCP connection of its own.
/// It is only a client of the running RevitAgent (tool human_ask): a bot has a single reader of answers, and the token stays in RevitAgent.
/// The server checks the values, so the command and the tool can never have different rules.
/// </summary>
public static class AskCommand
{
    public const string Verb = "ask";

    /// <summary>The owner pressed a button.</summary>
    public const int ExitAnswered = 0;

    /// <summary>Wrong arguments; nothing was sent.</summary>
    public const int ExitInvalid = 2;

    /// <summary>The owner got the question and did not answer in time: the safe option.</summary>
    public const int ExitTimedOut = 3;

    /// <summary>No answer could be obtained: RevitAgent not reachable, Telegram off or failing, call refused.</summary>
    public const int ExitUnavailable = 4;

    public const string Usage = """
        Ask the owner on Telegram and wait for the pressed button.

        RevitAgent.Shim.exe ask --from <job> --title <heading> --text <question> --options "A|B|C" --safe <one of them>
                                [--timeout <minutes 1-240>] [--image <png under REVITAGENT_HOME, the run folder or captures>]
                                [--columns <1-8>] [--confirm | --no-confirm]
                                [--pipe <name>] [--no-autostart] [--host-exe <path>]

        2-100 options, separated by |. --safe is used when nobody answers in time.
        Prints one JSON line: {choice, answered_by, timed_out, asked_at, answered_at, reason}, or {code, message} on an error.
        Read it with a JSON parser: letters outside ASCII are escaped.
        Exit code: 0 answered, 2 wrong arguments (nothing sent), 3 no answer in time (safe option), 4 no answer possible.
        """;

    private static readonly string[] ValueFlags =
        ["--from", "--title", "--text", "--options", "--safe", "--timeout", "--image", "--columns", "--pipe", "--host-exe"];

    private static readonly string[] SwitchFlags = ["--confirm", "--no-confirm", "--no-autostart"];

    /// <summary>Reads the arguments after <c>ask</c>; null with <paramref name="error"/> when one is unknown, missing or not a number.</summary>
    public static AskArguments? Parse(IReadOnlyList<string> args, out string? error)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var switches = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            var flag = args[i];
            if (SwitchFlags.Contains(flag))
            {
                switches.Add(flag);
            }
            else if (!ValueFlags.Contains(flag))
            {
                error = $"Unknown argument '{flag}'.";
                return null;
            }
            else if (i + 1 >= args.Count || ValueFlags.Contains(args[i + 1]) || SwitchFlags.Contains(args[i + 1]))
            {
                error = $"Argument '{flag}' needs a value.";
                return null;
            }
            else if (!values.TryAdd(flag, args[++i]))
            {
                error = $"Argument '{flag}' is given twice.";
                return null;
            }
        }

        var missing = new[] { "--from", "--title", "--text", "--options", "--safe" }
            .Where(f => !values.TryGetValue(f, out var v) || string.IsNullOrWhiteSpace(v)).ToArray();
        if (missing.Length > 0)
        {
            error = "Missing: " + string.Join(", ", missing) + ".";
            return null;
        }

        if (switches.Contains("--confirm") && switches.Contains("--no-confirm"))
        {
            error = "Use either --confirm or --no-confirm.";
            return null;
        }

        if (!TryNumber(values, "--timeout", out var timeout, out error) || !TryNumber(values, "--columns", out var columns, out error))
        {
            return null;
        }

        return new AskArguments(
            values["--from"], values["--title"], values["--text"],
            values["--options"].Split('|', StringSplitOptions.TrimEntries), values["--safe"].Trim())
        {
            TimeoutMinutes = timeout,
            Columns = columns,
            Confirm = switches.Contains("--confirm") ? true : switches.Contains("--no-confirm") ? false : null,
            ImagePath = values.TryGetValue("--image", out var image) ? Path.GetFullPath(image) : null, // relative to the caller, not to RevitAgent
            PipeName = values.GetValueOrDefault("--pipe"),
            HostExe = values.GetValueOrDefault("--host-exe"),
            Autostart = !switches.Contains("--no-autostart"),
        };
    }

    /// <summary>Sends the question over an open connection to RevitAgent and waits for the answer.</summary>
    public static async Task<AskOutcome> RunAsync(Stream pipe, AskArguments a, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(a);
        try
        {
            var options = new McpClientOptions { ClientInfo = new Implementation { Name = "revitagent-ask", Version = "1.0" } };
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(pipe, pipe), options, cancellationToken: ct).ConfigureAwait(false);

            // An older RevitAgent would drop --title and --from without a word and send a different form.
            var tool = (await client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false)).FirstOrDefault(t => t.Name == "human_ask");
            if (tool is null || !tool.JsonSchema.TryGetProperty("properties", out var known) || !known.TryGetProperty("from", out _))
            {
                return Error(ExitUnavailable, GatewayErrorCodes.DependencyFailed, "The running RevitAgent is older than this command. Restart or update RevitAgent. Nothing was sent.");
            }

            var arguments = new Dictionary<string, object?>
            {
                ["question"] = a.Text,
                ["options"] = a.Options,
                ["safe_option"] = a.Safe,
                ["title"] = a.Title,
                ["from"] = a.From,
            };
            AddIfSet("timeout_minutes", a.TimeoutMinutes);
            AddIfSet("screenshot_path", a.ImagePath);
            AddIfSet("columns", a.Columns);
            AddIfSet("confirm", a.Confirm);

            var result = await client.CallToolAsync("human_ask", arguments, cancellationToken: ct).ConfigureAwait(false);
            return Read(result);

            void AddIfSet(string name, object? value)
            {
                if (value is not null)
                {
                    arguments[name] = value;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Error(ExitUnavailable, GatewayErrorCodes.Timeout, "Stopped before the owner answered.");
        }
        catch (Exception ex) when (ex is IOException or McpException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or JsonException)
        {
            return Error(ExitUnavailable, GatewayErrorCodes.DependencyFailed, "The connection to RevitAgent failed before an answer came: " + ex.Message);
        }
    }

    public static AskOutcome Error(int exitCode, string code, string message) => new(exitCode, GatewayJson.Serialize(new { code, message }));

    private static AskOutcome Read(CallToolResult result)
    {
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? string.Empty;
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (result.IsError == true)
        {
            var invalid = root.TryGetProperty("code", out var code) && code.GetString() == GatewayErrorCodes.ValidationFailed;
            return new AskOutcome(invalid ? ExitInvalid : ExitUnavailable, GatewayJson.Serialize(root));
        }

        // timed_out is also true when the question never reached the owner; only this reason means the owner stayed silent.
        var exit = !root.GetProperty("timed_out").GetBoolean() ? ExitAnswered
            : root.TryGetProperty("reason", out var reason) && reason.GetString() == HumanAnswerReasons.Timeout ? ExitTimedOut
            : ExitUnavailable;
        return new AskOutcome(exit, GatewayJson.Serialize(root));
    }

    private static bool TryNumber(Dictionary<string, string> values, string flag, out int? number, out string? error)
    {
        number = null;
        error = null;
        if (!values.TryGetValue(flag, out var text))
        {
            return true;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
            return true;
        }

        error = $"Argument '{flag}' must be a whole number (got '{text}').";
        return false;
    }
}
