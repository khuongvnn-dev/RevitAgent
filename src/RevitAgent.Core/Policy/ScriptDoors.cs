using System.Text.RegularExpressions;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Policy;

/// <summary>
/// The known ways from Revit to code that the AI brings along: Dynamo, Dynamo Player and Generative Design, the Macro Manager, pyRevit,
/// RevitPythonShell and the Add-In Manager. Level Safe refuses them (<see cref="SafetyLevel"/>): a script runs with the Windows
/// rights of the user, outside every rule of the gateway. A list of names, so an add-in that is not on it can have a script box of its own.
/// </summary>
public static partial class ScriptDoors
{
    private const int MaxOwners = 64; // only against a circle

    /// <summary>Titles of the windows. Whole titles for Dynamo: a view, a family or a model may have that name.</summary>
    [GeneratedRegex(@"^dynamo(?:$|\s+(?:player|revit|core|sandbox|\d|プレーヤ|플레이어|播放器))|^(?:lecteur|reproductor\s+de|lettore|odtwarzacz|reprodutor\s+do|проигрыватель|přehrávač\s+skriptů)\s+dynamo$|^grasshopper\b|python\s*(?:script|shell|console|editor)|\bpyrevit\b|\bma[ck]ros?[\s-]*manager\b|\b(?:gestionnaire|administrador|gerenciador)\s+de\s+macros\b|^диспетчер\s+макросов$|^宏管理器$|\bsharpdevelop\b|\badd-?ins?\s*manager\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Title();

    /// <summary>
    /// Whole titles without the word Dynamo: Dynamo Player opened for steel or for the analytical model, and Generative Design, which runs Dynamo
    /// graphs. From the resources of the two add-ins in Revit 2024, in every language Revit has.
    /// </summary>
    private static readonly HashSet<string> OtherTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Steel Connection Automation", "Automatizace ocelových přípojů", "Automatisierung von Stahlverbindungen", "Automatización de la conexión de acero",
        "Automatisation des assemblages en acier", "Automazione connessioni in acciaio", "鉄骨接合の自動化", "철골 연결 자동화", "Automatyzacja połączeń stalowych",
        "Automação da conexão de aço", "Автоматизация стальных соединений", "钢连接自动化", "鋼構接頭自動化",
        "Analytical Automation", "Analytická automatizace", "Analytische Automatisierung", "Automatización analítica", "Automatisation analytique", "Automazione analitico",
        "解析の自動化", "해석 자동화", "Automatyzacja analityczna", "Automação analítica", "Автоматизация аналитических моделей", "分析自动化", "分析自動化",
        "Generative Design", "Generativní návrh", "Diseño generativo", "Conception générative", "Progettazione generativa", "ジェネレーティブ デザイン", "제너레이티브 디자인",
        "Projektowanie generatywne", "Projeto generativo", "Генеративное проектирование", "衍生式设计", "衍生式設計",
    };

    /// <summary>True for a command id, a PostableCommand name, a ribbon AutomationId or a button name that leads to a script tool.</summary>
    public static bool IsCommand(string? idOrName) => Contracts.Bridge.ScriptCommands.IsScriptTool(idOrName);

    /// <summary>
    /// True for the window title of a script tool. Revit's own main window never counts: its title holds the name of the model.
    /// </summary>
    public static bool IsTitle(string? title) =>
        title?.Trim() is { Length: > 0 } t && !t.StartsWith("Autodesk Revit", StringComparison.OrdinalIgnoreCase) &&
        !t.Contains(".rvt - ", StringComparison.OrdinalIgnoreCase) && !t.Contains(".rfa - ", StringComparison.OrdinalIgnoreCase) && // a view in a window of its own
        (OtherTitles.Contains(t) || Title().IsMatch(t));

    /// <summary>The title of the script tool that a window belongs to: the window itself, or one that owns it (a prompt or a menu of Dynamo). Null for any other window.</summary>
    /// <param name="title">The title of the window.</param>
    /// <param name="owner">Its owner, 0 for none.</param>
    /// <param name="describe">Title and owner of a window by its handle; null when it is gone.</param>
    public static string? ToolOf(string? title, long owner, Func<long, (string? Title, long Owner)?> describe)
    {
        for (var i = 0; i < MaxOwners; i++)
        {
            if (IsTitle(title))
            {
                return title;
            }

            if (owner == 0 || describe(owner) is not { } next)
            {
                return null;
            }

            (title, owner) = next;
        }

        return null;
    }

    /// <summary>Throws PERMISSION_DENIED in level Safe when a command leads to a script tool.</summary>
    public static void EnsureCommandAllowed(GatewayPolicy policy, string? idOrName)
    {
        if (policy.Level == SafetyLevel.Safe && IsCommand(idOrName))
        {
            throw Refusal(idOrName!);
        }
    }

    public static GatewayException Refusal(string what) =>
        GatewayException.Denied(
            $"Refused: \"{what}\" is a script tool (Dynamo, macros, Python, Add-In Manager), and RevitAgent is in level Safe. Do not look for another way to run a script. " +
            "Use the tools of RevitAgent; when none of them can do the job, stop and tell the user which function is missing. " +
            "Only the owner can switch on level Auto (dashboard, page Now). Read-only tools still work.");
}
