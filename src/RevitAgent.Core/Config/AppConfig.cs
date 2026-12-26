namespace RevitAgent.Core.Config;

using System.Globalization;
using System.Runtime.InteropServices;
using RevitAgent.Core.Mcp;

/// <summary>
/// Application configuration settings for RevitAgent.
/// </summary>
public sealed class AppConfig
{
    private string _language = DefaultLanguage;
    private string _themeMode = "System";

    /// <summary>
    /// UI Language culture code (e.g. "vi-VN" or "en-US"). Defaults to <see cref="DefaultLanguage"/>.
    /// </summary>
    public string Language
    {
        get => string.IsNullOrWhiteSpace(_language) ? DefaultLanguage : _language;
        set => _language = string.IsNullOrWhiteSpace(value) ? DefaultLanguage : value;
    }

    /// <summary>English-first: "vi-VN" only when the OS UI culture is Vietnamese, otherwise "en-US".</summary>
    public static string DefaultLanguage => DefaultLanguageFor(new CultureInfo(GetUserDefaultUILanguage()));

    /// <summary>Asked of Windows: the culture of .NET is already the one that this program has set for its own texts.</summary>
    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    public static string DefaultLanguageFor(CultureInfo culture) =>
        string.Equals(culture.TwoLetterISOLanguageName, "vi", StringComparison.OrdinalIgnoreCase) ? "vi-VN" : "en-US";

    /// <summary>
    /// UI Theme Mode ("System", "Dark", "Light"). Defaults to "System".
    /// </summary>
    public string ThemeMode
    {
        get => string.IsNullOrWhiteSpace(_themeMode) ? "System" : _themeMode;
        set => _themeMode = string.IsNullOrWhiteSpace(value) ? "System" : value;
    }

    private int _notificationDurationSeconds = 3;

    /// <summary>
    /// Duration in seconds before in-app toast notifications auto-dismiss (default: 3).
    /// </summary>
    public int NotificationDurationSeconds
    {
        get => _notificationDurationSeconds <= 0 ? 3 : _notificationDurationSeconds;
        set => _notificationDurationSeconds = value <= 0 ? 3 : value;
    }

    /// <summary>
    /// Highest tool permission the gateway lets AI clients use: Read, Interact, Write or Admin (default Admin: the user's own tool).
    /// Applied to <c>GatewayPolicy.MaxPermission</c> at startup and when saved from Settings.
    /// </summary>
    public string GatewayMaxPermission { get; set; } = "Admin";

    /// <summary>When true, Write tools may only touch documents inside the sandbox (runs folder). Applied to <c>GatewayPolicy.EnforceSandbox</c>.</summary>
    public bool GatewayEnforceSandbox { get; set; } = true;

    /// <summary>
    /// Process names besides Revit that ui_* input may reach (default empty = Revit only). Applied to
    /// <c>GatewayPolicy.AllowedInputProcesses</c>; the gateway's own processes stay unreachable whatever is listed.
    /// </summary>
    public List<string> GatewayAllowedInputProcesses { get; set; } = new();

    /// <summary>Folders of .rfa files and model files (.rvt) that family_search looks through first. Applied to <c>GatewayPolicy.FamilyPlaces</c>.</summary>
    public List<string> GatewayFamilyPlaces { get; set; } = new();

    /// <summary>The AI may use Autodesk's online family library (default: no). Applied to <c>GatewayPolicy.AllowOnlineFamilies</c>.</summary>
    public bool GatewayAllowOnlineFamilies { get; set; }

    /// <summary>
    /// Also take the Pre releases (branch uat), which come before the Stable ones (default: no). Switched in the About box.
    /// The name is the one from before they were called Pre: it stands in the settings files.
    /// </summary>
    public bool EarlyAccess { get; set; }

    /// <summary>
    /// The owner closed the AI gate (button on the page Now). It stays closed after a restart, and a gateway without the dashboard
    /// obeys it too (<see cref="OwnerSettings"/>), until the owner opens it again.
    /// </summary>
    public bool GateClosed { get; set; }

    public string IpcPipeName { get; set; } = HostInstance.PipeName;
}
