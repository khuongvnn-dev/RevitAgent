namespace RevitAgent.Contracts.Bridge
{
    using System.Text.RegularExpressions;

    /// <summary>
    /// The commands that lead from Revit to code an AI brings along: Dynamo, Dynamo Player and Generative Design (which runs Dynamo
    /// graphs), macros, Python shells and the Add-In Manager. Shared (linked source) by the gateway, which refuses them in level Safe,
    /// and the Bridge, which looks at the id that Revit resolved: "AnalyticalAutomation" is ID_ANALYTICAL_AUTOMATION_PLAYLIST_DYNAMO.
    /// </summary>
    public static class ScriptCommands
    {
        /// <summary>Argument of command_post, set by the gateway in level Safe; what the agent passes under this name is overwritten.</summary>
        public const string RefuseArgument = "refuse_script_tools";

        private static readonly Regex Pattern = new Regex(
            @"dynamo(?!meter)|visual_?programming|generative[\s_-]*design|(?:analytical|steel[\s_-]*connection)[\s_-]*automation|(?<![a-z])ma[ck]ro(?!lon)|python|pyrevit|add-?ins?[\s_-]*manager|journal_playback|grasshopper|rhino\.?inside",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>True for a command id, a PostableCommand name, a ribbon AutomationId or a button name that leads to a script tool.</summary>
        public static bool IsScriptTool(string? idOrName) => !string.IsNullOrEmpty(idOrName) && Pattern.IsMatch(idOrName!);
    }
}
