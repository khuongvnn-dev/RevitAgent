namespace RevitAgent.Core.Mcp;

using System.Runtime.InteropServices;

/// <summary>
/// Starts a program the way a double click on the desktop does. An AI program may keep its MCP servers in a job that Windows ends
/// together with it (Grok Build, formerly Cursor, does): what such a server starts itself would end too, and with the dashboard the
/// Revit that was opened from it.
/// </summary>
public static class DesktopShell
{
    private const int DesktopWindow = 8; // SWC_DESKTOP
    private const int NeedDispatch = 1; // SWFO_NEEDDISPATCH
    private const int ShowNormal = 1;

    private static readonly Guid ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

    /// <summary>Whether this process belongs to a job, whatever that job does at its end: with nested jobs Windows does not tell.</summary>
    public static bool InJob => IsProcessInJob(new IntPtr(-1), IntPtr.Zero, out var inJob) && inJob;

    /// <summary>
    /// False when the desktop does not do it. Also for an administrator: the desktop would start the program without those rights,
    /// and then the two could not reach each other.
    /// </summary>
    public static bool TryStart(string exe, string arguments, Action<string> log)
    {
        if (Environment.IsPrivilegedProcess)
        {
            return false;
        }

        try
        {
            if (Task.Run(() => Start(exe, arguments)).Wait(TimeSpan.FromSeconds(5)))
            {
                return true;
            }

            log("the desktop did not answer");
        }
        catch (AggregateException ex)
        {
            log($"the desktop could not start it: {ex.InnerException?.Message}");
        }

        return false;
    }

    private static void Start(string exe, string arguments)
    {
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindows, throwOnError: true)!)!;
        var handle = 0;
        dynamic desktop = windows.FindWindowSW(0, null, DesktopWindow, ref handle, NeedDispatch)
            ?? throw new InvalidOperationException("there is no desktop (Explorer does not run)");
        desktop.Document.Application.ShellExecute(exe, arguments, Path.GetDirectoryName(exe), "open", ShowNormal);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);
}
