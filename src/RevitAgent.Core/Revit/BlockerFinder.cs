namespace RevitAgent.Core.Revit;

/// <summary>
/// Picks the windows that block a Revit out of its visible top-level windows. No window is touched here: what <see cref="WindowInfo"/>
/// does not hold comes in as a delegate, so every rule can be tested without a desktop.
/// </summary>
public static class BlockerFinder
{
    /// <summary>
    /// Every <c>#32770</c> dialog. Without one, a disabled main window means that a WPF / WinForms window of an add-in is modal: then
    /// each window that can be it (<see cref="CanBeModal"/>), the most likely first, or the main window itself when none can.
    /// </summary>
    /// <param name="lastActivePopup">GetLastActivePopup: the window itself when it owns no active popup.</param>
    /// <param name="hostsWpfChild">True when the window has a WPF child window.</param>
    public static IReadOnlyList<RawBlocker> Find(
        IReadOnlyList<WindowInfo> windows, WindowInfo? main, Func<IntPtr, IntPtr> lastActivePopup, Func<IntPtr, bool> hostsWpfChild)
    {
        var blockers = windows.Where(w => w.IsDialogClass && !Win32Windows.IsNoise(w)).Select(w => new RawBlocker(w, BlockerKinds.Dialog)).ToList();
        if (main is { Enabled: false } && blockers.Count == 0)
        {
            var popup = lastActivePopup(main.Hwnd);
            blockers.AddRange(windows
                .Where(w => w.Hwnd != main.Hwnd && CanBeModal(w, main, popup) && !IsFloatingPane(w, main, hostsWpfChild))
                .OrderByDescending(w => w.Hwnd == popup)
                .ThenByDescending(w => w.ThreadId == main.ThreadId)
                .Select(w => new RawBlocker(w, BlockerKinds.ModalWindow)));
            if (blockers.Count == 0)
            {
                blockers.Add(new RawBlocker(main, BlockerKinds.Disabled));
            }
        }

        if (main is { Hung: true })
        {
            blockers.Add(new RawBlocker(main, BlockerKinds.Hung));
        }

        return blockers;
    }

    private static bool CanBeModal(WindowInfo w, WindowInfo main, IntPtr popup)
    {
        if (!w.Enabled || w.Minimized || w.NeverActivates || w.IsDialogClass || Win32Windows.IsNoise(w))
        {
            return false;
        }

        var active = w.Hwnd == popup;
        if (w.IsPopupStyle && !w.HasCaption)
        {
            // A menu, a drop-down, a splash screen or a torn-off ribbon panel. Only a native box that Revit's main window owns can look like that.
            return active && !w.IsWpf && !(w.IsToolWindow && w.Title.Length == 0);
        }

        if (w.Title.Length > 0)
        {
            return true;
        }

        if (active)
        {
            return !w.IsToolWindow;
        }

        // Neither a title nor the main window as owner: the message box of an add-in that called ShowDialog without an owner. It runs on
        // Revit's UI thread, because ShowDialog disables the windows of its own thread only. What the main window owns is part of Revit.
        return !w.IsPopupStyle && w.Owner != main.Hwnd && w.ThreadId == main.ThreadId && (!w.IsToolWindow || w.HasCaption);
    }

    /// <summary>
    /// A dockable pane that floats (Properties, Project Browser, a pane of an add-in). Its style is that of a dialog, but Revit's docking
    /// library keeps the content of every floating pane in a WPF child window, which a WPF dialog does not have.
    /// </summary>
    private static bool IsFloatingPane(WindowInfo w, WindowInfo main, Func<IntPtr, bool> hostsWpfChild) =>
        w.IsWpf && w.Owner == main.Hwnd && hostsWpfChild(w.Hwnd);
}
