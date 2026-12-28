using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Notify.Tools;

/// <summary>
/// MCP tool allowing an AI agent to ask the human owner a decision question with button options via Telegram.
/// </summary>
public sealed class HumanAskTool : GatewayTool
{
    private readonly IHumanEscalation _escalation;
    private readonly AgentPaths _paths;

    public HumanAskTool(IHumanEscalation escalation, AgentPaths paths)
    {
        _escalation = escalation ?? throw new ArgumentNullException(nameof(escalation));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public override string Name => "human_ask";

    public override string Description =>
        "Ask the owner on Telegram with 2-100 buttons and wait. ONLY when a human must decide (forbidden dialog, risky step, ambiguity). " +
        "Returns the choice, or safe_option on timeout or without Telegram.";

    public override ToolPermission Permission => ToolPermission.Interact;

    // The longest question (timeout_minutes 240) plus time to send it, so that its own timeout ends it, with the safe option.
    public override TimeSpan Timeout => TimeSpan.FromHours(4) + TimeSpan.FromMinutes(5);

    protected override Schema BuildSchema() => Schema.Object()
        .String("question", "Question.", required: true)
        .StringArray("options", "2-100 short choices.", required: true)
        .String("safe_option", "Used on timeout; one of options.", required: true)
        .Integer("timeout_minutes", "Minutes before safe_option.", required: false, minimum: 1, maximum: 240)
        .String("screenshot_path", "PNG of a run or capture to attach.", required: false)
        .String("title", "Heading.")
        .String("from", "Job or project asking.")
        .Integer("columns", "Buttons per row (default: auto).", minimum: 1, maximum: HumanQuestionKeyboard.MaxColumns)
        .Boolean("confirm", "Ask \"is that right?\" (default: over 20 options).");

    public override async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var question = call.RequireString("question");
        CheckLength("question", question, HumanQuestionForm.MaxTextChars);
        var title = call.GetString("title");
        CheckLength("title", title, HumanQuestionForm.MaxTitleChars);
        var from = call.GetString("from");
        CheckLength("from", from, HumanQuestionForm.MaxFromChars);
        if (from?.Replace(" ", string.Empty).Contains("RevitAgent", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw GatewayException.Validation("Argument 'from' cannot be RevitAgent: that is the sender of its own approval questions, which this one must not look like. Name the job or project.");
        }


        var options = call.GetStringList("options");
        if (options.Count is < HumanQuestionKeyboard.MinOptions or > HumanQuestionKeyboard.MaxOptions)
        {
            throw GatewayException.Validation(
                $"Argument 'options' must contain between {HumanQuestionKeyboard.MinOptions} and {HumanQuestionKeyboard.MaxOptions} choices (got {options.Count}).");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            if (string.IsNullOrWhiteSpace(option))
            {
                throw GatewayException.Validation("Argument 'options' has an empty choice.");
            }

            CheckLength("options", option, HumanQuestionForm.MaxOptionChars);
            if (!seen.Add(option.Trim()))
            {
                throw GatewayException.Validation($"Argument 'options' has the choice '{option}' twice: the owner could not tell the buttons apart.");
            }
        }

        var safeOption = call.RequireString("safe_option");
        if (!options.Contains(safeOption))
        {
            throw GatewayException.Validation($"Argument 'safe_option' ('{safeOption}') is not one of the provided options: [{string.Join(", ", options)}].");
        }

        var timeoutMinutes = call.GetInt("timeout_minutes");
        if (timeoutMinutes.HasValue && (timeoutMinutes.Value <= 0 || timeoutMinutes.Value > 240))
        {
            throw GatewayException.Validation($"Argument 'timeout_minutes' must be between 1 and 240 (got {timeoutMinutes.Value}).");
        }

        var columns = call.GetInt("columns");
        if (columns is < 1 or > HumanQuestionKeyboard.MaxColumns)
        {
            throw GatewayException.Validation($"Argument 'columns' must be between 1 and {HumanQuestionKeyboard.MaxColumns} (got {columns}).");
        }

        bool? confirm = call.Has("confirm") ? call.GetBool("confirm") : null;

        string? screenshotPath = call.GetString("screenshot_path");
        if (!string.IsNullOrWhiteSpace(screenshotPath))
        {
            var fullScreenshot = Path.GetFullPath(screenshotPath);
            if (!fullScreenshot.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                throw GatewayException.Validation($"Argument 'screenshot_path' must be a .png file ('{screenshotPath}').");
            }

            if (!File.Exists(fullScreenshot))
            {
                throw GatewayException.Validation($"Screenshot file '{screenshotPath}' does not exist.");
            }

            // Pictures of a run and captures lie outside the home folder when the owner chose another data folder.
            var root = Path.GetFullPath(new[] { _paths.RunsDir, _paths.CapturesDir }.FirstOrDefault(d => Ui.UiPaths.IsUnder(fullScreenshot, d)) ?? _paths.Root);
            // Compare with a trailing separator: a sibling such as "<root>X\a.png" must not pass.
            var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullScreenshot.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !RealPath.IsInside(fullScreenshot, root))
            {
                throw GatewayException.Validation($"Argument 'screenshot_path' must be under REVITAGENT_HOME ('{root}') or in the run or captures folder.");
            }

            screenshotPath = fullScreenshot;
        }
        else
        {
            screenshotPath = null;
        }

        var humanQuestion = new HumanQuestion(
            Title: title ?? string.Empty, // empty = the form's own heading
            Text: question,
            ScreenshotPath: screenshotPath,
            Options: options,
            SafeOption: safeOption,
            Timeout: timeoutMinutes.HasValue ? TimeSpan.FromMinutes(timeoutMinutes.Value) : null)
        {
            From = from,
            Columns = columns,
            Confirm = confirm,
        };

        // Questions are asked one at a time: one whose asker is gone would block every later question until it times out.
        using var asking = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, call.ClientGone);
        try
        {
            return ToolResult.Json(await _escalation.AskAsync(humanQuestion, asking.Token));
        }
        catch (OperationCanceledException) when (call.ClientGone.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new GatewayException(GatewayErrorCodes.Timeout, "The client disconnected or cancelled before the owner answered; the question was withdrawn.");
        }
    }

    private static void CheckLength(string argument, string? value, int max)
    {
        if (value is not null && value.Length > max)
        {
            throw GatewayException.Validation($"Argument '{argument}' is too long: {value.Length} characters, at most {max}. Nothing was sent.");
        }
    }
}
