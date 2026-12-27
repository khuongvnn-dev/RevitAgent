namespace RevitAgent.Contracts.Bridge
{
    using System;

    /// <summary>What an element of a window is and can do, in one number (<see cref="WindowTreeWire.Flags"/>).</summary>
    [Flags]
    public enum WindowTreeFlags
    {
        None = 0,
        Offscreen = 1,
        Disabled = 2,
        Focused = 4,
        Focusable = 8,
        Password = 16,
        Invoke = 32,
        Value = 64,
        Toggle = 128,
        Expand = 256,
        Select = 512,
        Scroll = 1024,
        Text = 2048,
        Range = 4096,
        ReadOnly = 8192,
        Selected = 16384,

        /// <summary>Not in the control view of UI Automation: what is in it counts as being in its parent.</summary>
        NotControl = 32768,

        /// <summary>What is in it was not read: offscreen, a pane or list that can be huge, or the limit was reached.</summary>
        NotRead = 65536,
    }

    /// <summary>What to read of a window.</summary>
    public sealed class WindowTreeRequest
    {
        /// <summary>The panes, trees, lists and tables too, which can be huge (<see cref="WindowTreeWire.IsLeftOut"/>).</summary>
        public bool Everything { get; set; }

        public bool IncludeOffscreen { get; set; }

        /// <summary>The raw view of UI Automation: also the pictures and texts that a button is made of.</summary>
        public bool Raw { get; set; }

        /// <summary>Only this element (<see cref="WindowTreeWire.Runtime"/>) and what is in it; it is the first node then. Null: the window.</summary>
        public int? From { get; set; }
    }

    /// <summary>
    /// The internal Bridge tool window_tree: the elements of a WPF window as UI Automation would tell them, read on the thread of the window.
    /// From outside each property of each element is a message of its own to that thread, and Revit does its idle work (2 to 3 ms with a model
    /// open) after each one: a snapshot of the main window took 15 to 47 s (measured 2026-12-27).
    /// The elements are a flat list in document order, the window (or the element that was asked for) first. A field that says nothing is left out.
    /// </summary>
    public static class WindowTreeWire
    {
        // Arguments
        public const string Window = "window";
        public const string Everything = "everything";
        public const string IncludeOffscreen = "include_offscreen";
        public const string Raw = "raw";
        public const string From = "from";
        public const string WaitMs = "wait_ms";

        // Answer
        public const string Nodes = "nodes";
        public const string Box = "box";
        public const string ElapsedMs = "elapsed_ms";

        // Element
        public const string Parent = "p";
        public const string Type = "t";
        public const string Flags = "f";
        public const string Name = "n";
        public const string Id = "i";
        public const string Class = "c";
        public const string Bounds = "b";
        public const string Value = "v";
        public const string ToggleState = "g";
        public const string ExpandState = "e";

        /// <summary>The visible text of an element whose name is empty or only the type of a class.</summary>
        public const string Label = "l";

        /// <summary>The last part of the runtime id of UI Automation, which for WPF is 7, process, this.</summary>
        public const string Runtime = "r";

        /// <summary>The window in a HwndHost: what is in it is not WPF, so UI Automation has to be asked.</summary>
        public const string Hosted = "h";

        /// <summary>First part of the runtime id of a WPF element.</summary>
        public const int WpfRuntimeId = 7;

        /// <summary>Control type ids of UI Automation begin here, in the order of WPF's AutomationControlType.</summary>
        public const int FirstControlType = 50000;

        /// <summary>The panels of the tab that is active; the id starts with that of the tab.</summary>
        public const string ActivePanelSuffix = "_PanelBarScrollViewer";

        private const int List = 50008;
        private const int MenuBar = 50010;
        private const int StatusBar = 50017;
        private const int ToolBar = 50021;
        private const int Tree = 50023;
        private const int Custom = 50025;
        private const int Group = 50026;
        private const int DataGrid = 50028;
        private const int Pane = 50033;
        private const int Table = 50036;
        private const int TitleBar = 50037;

        /// <summary>Properties, Project Browser and the panes of add-ins are items of a tab control, next to those of the views.</summary>
        public static bool IsDockedPane(string name, string className) =>
            name.IndexOf("LayoutAnchorable", StringComparison.Ordinal) >= 0 || className.IndexOf("LayoutAnchorable", StringComparison.Ordinal) >= 0;

        public static bool IsActivePanel(string id) => id.EndsWith(ActivePanelSuffix, StringComparison.Ordinal);

        public static bool IsRibbon(int controlType, string id, string name, string className)
        {
            return Says(id) || Says(className) || (Says(name) && controlType is Pane or Custom or Group);

            static bool Says(string s) => s.IndexOf("Ribbon", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Small enough, and known to be, to ask for all that is in it at once. A list in it is read too.</summary>
        public static bool IsReadWhole(int controlType, string id, string name, string className) =>
            IsActivePanel(id) || IsRibbon(controlType, id, name, className) || controlType is ToolBar or StatusBar or TitleBar or MenuBar;

        /// <summary>Can hold thousands of elements, so it is named and not read.</summary>
        public static bool IsLeftOut(int controlType, string name, string className) =>
            controlType is List or Tree or DataGrid or Table || IsDockedPane(name, className);
    }
}
