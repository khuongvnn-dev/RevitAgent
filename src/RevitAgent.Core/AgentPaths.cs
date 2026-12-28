namespace RevitAgent.Core;

/// <summary>
/// Well-known folders of the gateway. Root defaults to <c>%LOCALAPPDATA%\RevitAgent</c> and can be
/// overridden with the <c>REVITAGENT_HOME</c> environment variable (tests use a temp folder so they
/// never touch the real user data).
/// </summary>
public sealed class AgentPaths
{
    public AgentPaths(string? root = null)
    {
        Root = root
            ?? Environment.GetEnvironmentVariable("REVITAGENT_HOME")
            ?? UsualRoot;
    }

    /// <summary>The data folder when nobody names one.</summary>
    public static string UsualRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitAgent");

    public string Root { get; }

    /// <summary>The data folder that the Shim names when it starts the dashboard (<see cref="Mcp.HostInstance.ArgumentsFor"/>), or null.</summary>
    public static string? HomeIn(string[] args) =>
        Array.IndexOf(args, "--home") is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;

    /// <summary>
    /// Holds runs\, scenarios\ and captures\: the folder the owner chose in Settings, else <see cref="Root"/>. Read on every use.
    /// </summary>
    public string DataDir => RunStore.RunStoreOptions.Load(this).GetEffectiveFolder(this) ?? Root;

    /// <summary>Daily JSONL audit of every tool call.</summary>
    public string AuditDir => Ensure(Path.Combine(Root, "audit"));

    /// <summary>Gateway diagnostic logs (full exception details live here, never in tool results).</summary>
    public string LogDir => Ensure(Path.Combine(Root, "logs"));

    /// <summary>
    /// Sandbox: every opened model copy and every scenario run lives under here (RUN_DIR): runs\ in the data folder the owner chose
    /// in Settings, else <see cref="DefaultRunsDir"/>; read on every use, because the owner can change it while the program runs.
    /// </summary>
    public string RunsDir => RunStore.RunStoreOptions.Load(this).GetEffectiveRoot(this);

    /// <summary>The runs folder when the owner chose none. Runs made before a change still lie here and stay usable.</summary>
    public string DefaultRunsDir => Ensure(Path.Combine(Root, "runs"));

    /// <summary>Screenshots and other evidence captured outside a scenario run.</summary>
    public string CapturesDir => EnsureWhenPossible(Path.Combine(DataDir, RunStore.DataFolderChoice.CapturesName));

    /// <summary>The captures folder of the home folder. Pictures made before a change still lie here and stay usable.</summary>
    public string DefaultCapturesDir => Ensure(Path.Combine(Root, RunStore.DataFolderChoice.CapturesName));

    /// <summary>
    /// Scenarios of the data folder. An older setup may read them from a folder of its own:
    /// <see cref="Scenario.ScenarioLibraryOptions.GetEffectiveLibraryDir"/>.
    /// </summary>
    public string ScenariosDir => Path.Combine(DataDir, RunStore.DataFolderChoice.ScenariosName);

    /// <summary>Problem reports (one ZIP each) the owner made.</summary>
    public string ReportsDir => Ensure(Path.Combine(Root, "reports"));

    /// <summary>User-editable rules (dialog rules, policy overrides).</summary>
    public string ConfigDir => Ensure(Path.Combine(Root, "config"));

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }

    // The data folder may be on a drive that is not connected: reading its path must not fail, what writes into it does.
    private static string EnsureWhenPossible(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return dir;
    }
}
