namespace RevitAgent.Bridge.Runtime
{
    using System;
    using System.Runtime.InteropServices;
    using System.Text;
    using RevitAgent.Contracts.Bridge;

    /// <summary>
    /// Finds the modal dialog that keeps Revit from running calls. It only looks at windows and sends them no message, so it may be
    /// asked from any thread and never waits for Revit's UI thread.
    /// </summary>
    internal static class ModalDialogs
    {
        private const int TextChars = 256;

        private delegate bool WindowVisitor(IntPtr hwnd, IntPtr state);

        /// <summary>
        /// The window that has disabled Revit's main window, or null when the main window takes input. A window with a progress bar does not
        /// count: Revit is working and goes on by itself. The bar of a WPF window is no window of its own and is not seen here; the gateway
        /// looks for it when a call comes back.
        /// </summary>
        public static (long Window, string Title)? Find(IntPtr mainWindow)
        {
            if (mainWindow == IntPtr.Zero || !IsWindow(mainWindow) || IsWindowEnabled(mainWindow))
            {
                return null;
            }

            var dialog = GetLastActivePopup(mainWindow);
            if (dialog == mainWindow || !IsWindowVisible(dialog))
            {
                dialog = OtherWindow(mainWindow); // not owned by the main window
            }

            if (dialog == IntPtr.Zero || HasProgressBar(dialog))
            {
                return null;
            }

            var title = new StringBuilder(TextChars);
            _ = InternalGetWindowText(dialog, title, TextChars);
            return (dialog.ToInt64(), title.Length > 0 ? title.ToString() : "(no title)");
        }

        /// <summary>The topmost window of Revit's UI thread that is open and takes input, except the main window.</summary>
        private static IntPtr OtherWindow(IntPtr mainWindow)
        {
            var found = IntPtr.Zero;
            EnumThreadWindows(
                GetWindowThreadProcessId(mainWindow, IntPtr.Zero),
                (hwnd, _) =>
                {
                    if (hwnd == mainWindow || !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd))
                    {
                        return true;
                    }

                    found = hwnd;
                    return false;
                },
                IntPtr.Zero);
            return found;
        }

        private static bool HasProgressBar(IntPtr dialog)
        {
            var found = false;
            EnumChildWindows(
                dialog,
                (hwnd, _) =>
                {
                    var name = new StringBuilder(TextChars);
                    found = IsWindowVisible(hwnd) && GetClassName(hwnd, name, TextChars) > 0 && WindowClasses.IsProgressBar(name.ToString());
                    return !found;
                },
                IntPtr.Zero);
            return found;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowEnabled(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetLastActivePopup(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumThreadWindows(uint threadId, WindowVisitor visitor, IntPtr state);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr parent, WindowVisitor visitor, IntPtr state);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

        // The text Windows keeps for the window. GetWindowText would send a message to a window of this process and wait for its thread.
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int InternalGetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
    }
}
