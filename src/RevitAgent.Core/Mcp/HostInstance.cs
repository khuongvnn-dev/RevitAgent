namespace RevitAgent.Core.Mcp;

using System.Security.Cryptography;
using System.Text;
using System.Threading;
using RevitAgent.Contracts.Protocol;

/// <summary>
/// Whether the dashboard runs in this Windows session. The Shim asks: when the dashboard runs but its pipe is closed, the owner
/// closed the gate, and starting a gateway of its own would go around them.
/// One dashboard per data folder: with a REVITAGENT_HOME of its own, a second one runs beside the first, on a pipe of its own.
/// </summary>
public static class HostInstance
{
    private static readonly string? Home = Environment.GetEnvironmentVariable("REVITAGENT_HOME");

    public static string MutexName { get; } = NameFor(@"Local\RevitAgent.Host.SingleInstance", Home);

    /// <summary>The pipe for AI clients, unless the owner set another name.</summary>
    public static string PipeName { get; } = NameFor(IpcConstants.DefaultMcpPipeName, Home);

    /// <summary>
    /// Held by a dashboard and by a Shim that runs the gateway itself, one name per program folder: an update of that folder
    /// stops them all.
    /// </summary>
    public static string WorkName { get; } = NameFor(@"Local\RevitAgent.Working", AppContext.BaseDirectory);

    /// <param name="folder">Null for the usual data folder.</param>
    public static string NameFor(string name, string? folder) => string.IsNullOrEmpty(folder)
        ? name
        : name + "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant())))[..16];

    /// <summary>How the Shim starts the dashboard.</summary>
    public static string StartArguments { get; } = ArgumentsFor(Home);

    /// <param name="folder">Null for the usual data folder. Another one is named: a program that the desktop starts does not get the environment of the one that asked for it.</param>
    public static string ArgumentsFor(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return "--minimized";
        }

        var full = Path.GetFullPath(folder);
        return $"--minimized --home \"{full}{(full.EndsWith('\\') ? "\\" : string.Empty)}\"";
    }

    public static bool IsRunning(string? mutexName = null)
    {
        try
        {
            var running = Mutex.TryOpenExisting(mutexName ?? MutexName, out var mutex);
            mutex?.Dispose();
            return running;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // it runs as administrator and this one does not
        }
    }
}
