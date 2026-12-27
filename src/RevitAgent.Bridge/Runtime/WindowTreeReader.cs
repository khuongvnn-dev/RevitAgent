namespace RevitAgent.Bridge.Runtime
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Automation.Provider;
    using System.Windows.Interop;
    using System.Windows.Threading;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// Reads the elements of a WPF window from the same automation peers that UI Automation asks, but on the thread of the window and in one
    /// go (why: <see cref="WindowTreeWire"/>). It only reads, and uses nothing of the Revit API, so it does not wait for an idle Revit.
    /// </summary>
    internal static class WindowTreeReader
    {
        private const int MaxNodes = 6000;
        private const int MaxText = 1000;
        private static readonly TimeSpan Budget = TimeSpan.FromSeconds(1.5);

        /// <summary>On any thread. TARGET_NOT_READY when the thread of the window is busy for longer than <paramref name="wait"/>.</summary>
        public static WireObject Read(Dispatcher ui, IntPtr window, WindowTreeRequest request, TimeSpan wait)
        {
            WireObject? tree = null;
            try
            {
                ui.Invoke(() => { tree = ReadHere(window, request); }, DispatcherPriority.Send, CancellationToken.None, wait);
            }
            catch (TimeoutException)
            {
            }

            return tree ?? throw new BridgeToolException(GatewayErrorCodes.TargetNotReady, "Revit is busy: its window did not answer within " + (int)wait.TotalMilliseconds + " ms.");
        }

        /// <summary>On the thread of the window.</summary>
        public static WireObject ReadHere(IntPtr window, WindowTreeRequest request)
        {
            var clock = Stopwatch.StartNew();
            if (!(HwndSource.FromHwnd(window)?.RootVisual is UIElement root) || !(UIElementAutomationPeer.CreatePeerForElement(root) is { } peer))
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "This is no WPF window of this process.");
            }

            if (request.From is { } runtime)
            {
                peer = Find(peer, runtime) ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "The element is no longer in the window.");
            }

            var walk = new Walk(request);
            walk.Add(peer, -1);
            GetWindowRect(window, out var box);
            return new WireObject
            {
                { WindowTreeWire.Nodes, walk.Nodes },
                { WindowTreeWire.Box, new List<object?> { box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top } },
                { WindowTreeWire.ElapsedMs, clock.ElapsedMilliseconds },
            };
        }

        /// <summary>Level by level. Only the tree is asked for, no property: that is fast also for the whole window.</summary>
        private static AutomationPeer? Find(AutomationPeer top, int runtime)
        {
            var clock = Stopwatch.StartNew();
            for (var level = new List<AutomationPeer> { top }; level.Count > 0 && clock.Elapsed < Budget; level = level.Where(p => HostOf(p) is null).SelectMany(Children).ToList())
            {
                if (level.FirstOrDefault(p => p.GetHashCode() == runtime) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        private static HwndHost? HostOf(AutomationPeer peer) => (peer as UIElementAutomationPeer)?.Owner as HwndHost;

        private static List<AutomationPeer> Children(AutomationPeer peer) => Ask<List<AutomationPeer>?>(peer.GetChildren, null) ?? new List<AutomationPeer>();

        /// <summary>The peers are code of Revit and of add-ins, and an element may be gone by now: what fails is not told.</summary>
        private static T Ask<T>(Func<T> question, T otherwise)
        {
            try
            {
                return question();
            }
            catch (Exception)
            {
                return otherwise;
            }
        }

        private sealed class Walk
        {
            private const int Button = 50000;
            private const int ListItem = 50007;
            private const int MenuItem = 50011;
            private const int TabItem = 50019;
            private const int TreeItem = 50024;
            private const int DataItem = 50029;
            private const int SplitButton = 50031;
            private const int HeaderItem = 50035;

            private readonly WindowTreeRequest _request;
            private readonly Stopwatch _clock = Stopwatch.StartNew();

            public Walk(WindowTreeRequest request) => _request = request;

            public List<object?> Nodes { get; } = new List<object?>();

            /// <param name="whole">It stands in a part of the window that is read whole (<see cref="WindowTreeWire.IsReadWhole"/>).</param>
            public void Add(AutomationPeer peer, int parent, bool whole = false)
            {
                var index = Nodes.Count;
                var node = new WireObject();
                Nodes.Add(node);
                if (parent >= 0)
                {
                    node[WindowTreeWire.Parent] = parent;
                }

                var type = WindowTreeWire.FirstControlType + (int)Ask(peer.GetAutomationControlType, AutomationControlType.Custom);
                var name = Ask(peer.GetName, string.Empty) ?? string.Empty;
                var className = Ask(peer.GetClassName, string.Empty) ?? string.Empty;
                var id = Ask(peer.GetAutomationId, string.Empty) ?? string.Empty;
                var control = _request.Raw || index == 0 || Ask(peer.IsControlElement, true);
                var hidden = control && index > 0 && Ask(peer.IsOffscreen, false);
                var flags = (control ? WindowTreeFlags.None : WindowTreeFlags.NotControl) | (hidden ? WindowTreeFlags.Offscreen : WindowTreeFlags.None);
                node[WindowTreeWire.Type] = type;
                node[WindowTreeWire.Runtime] = peer.GetHashCode();
                if (control)
                {
                    Text(node, WindowTreeWire.Name, name);
                    Text(node, WindowTreeWire.Id, id);
                    Text(node, WindowTreeWire.Class, className);
                }

                if (hidden && !_request.IncludeOffscreen)
                {
                    node[WindowTreeWire.Flags] = (int)(flags | WindowTreeFlags.NotRead);
                    return;
                }

                if (control)
                {
                    flags |= Details(peer, node);
                    if (MayNeedLabel(type, name))
                    {
                        Text(node, WindowTreeWire.Label, VisibleText(peer, isTab: type == TabItem));
                    }
                }

                if (HostOf(peer) is { } host)
                {
                    node[WindowTreeWire.Hosted] = host.Handle.ToInt64();
                }
                else if (control && !whole && !_request.Everything && WindowTreeWire.IsLeftOut(type, name, className))
                {
                    flags |= WindowTreeFlags.NotRead;
                }
                else
                {
                    var children = Children(peer);
                    if (children.Count > 0 && (children.Count + Nodes.Count > MaxNodes || _clock.Elapsed > Budget))
                    {
                        flags |= WindowTreeFlags.NotRead;
                    }
                    else
                    {
                        whole |= control && index > 0 && WindowTreeWire.IsReadWhole(type, id, name, className);
                        foreach (var child in children)
                        {
                            Add(child, index, whole);
                        }

                        if (!control && Nodes.Count == index + 1)
                        {
                            Nodes.RemoveAt(index); // the text or the picture in a button: not in the control view, and nothing below it
                            return;
                        }
                    }
                }

                node[WindowTreeWire.Flags] = (int)flags;
            }

            private static WindowTreeFlags Details(AutomationPeer peer, WireObject node)
            {
                var flags = WindowTreeFlags.None;
                void Set(bool on, WindowTreeFlags flag) => flags |= on ? flag : WindowTreeFlags.None;

                var password = Ask(peer.IsPassword, true); // not known: then its value is not told either
                Set(!Ask(peer.IsEnabled, true), WindowTreeFlags.Disabled);
                Set(Ask(peer.HasKeyboardFocus, false), WindowTreeFlags.Focused);
                Set(Ask(peer.IsKeyboardFocusable, false), WindowTreeFlags.Focusable);
                Set(password, WindowTreeFlags.Password);

                var box = Ask(peer.GetBoundingRectangle, Rect.Empty);
                if (!box.IsEmpty && box.Width > 0 && box.Height > 0)
                {
                    node[WindowTreeWire.Bounds] = new[] { box.X, box.Y, box.Width, box.Height }.Select(v => (object?)(int)Math.Round(v)).ToList();
                }

                Set(Pattern<IInvokeProvider>(peer, PatternInterface.Invoke) != null, WindowTreeFlags.Invoke);
                Set(Pattern<IScrollProvider>(peer, PatternInterface.Scroll) != null, WindowTreeFlags.Scroll);
                Set(Pattern<ITextProvider>(peer, PatternInterface.Text) != null, WindowTreeFlags.Text);
                Set(Pattern<IRangeValueProvider>(peer, PatternInterface.RangeValue) != null, WindowTreeFlags.Range);
                if (Pattern<IToggleProvider>(peer, PatternInterface.Toggle) is { } toggle)
                {
                    Set(true, WindowTreeFlags.Toggle);
                    node[WindowTreeWire.ToggleState] = (int)Ask(() => toggle.ToggleState, ToggleState.Indeterminate);
                }

                if (Pattern<IExpandCollapseProvider>(peer, PatternInterface.ExpandCollapse) is { } expand)
                {
                    Set(true, WindowTreeFlags.Expand);
                    node[WindowTreeWire.ExpandState] = (int)Ask(() => expand.ExpandCollapseState, ExpandCollapseState.LeafNode);
                }

                if (Pattern<ISelectionItemProvider>(peer, PatternInterface.SelectionItem) is { } item)
                {
                    Set(true, WindowTreeFlags.Select);
                    Set(Ask(() => item.IsSelected, false), WindowTreeFlags.Selected);
                }

                if (Pattern<IValueProvider>(peer, PatternInterface.Value) is { } value)
                {
                    Set(true, WindowTreeFlags.Value);
                    Set(Ask(() => value.IsReadOnly, true), WindowTreeFlags.ReadOnly);
                    if (!password)
                    {
                        Text(node, WindowTreeWire.Value, Ask(() => value.Value, string.Empty));
                    }
                }

                return flags;
            }

            /// <summary>The name is missing, or it may be the type of a class; the gateway decides whether it shows the text.</summary>
            private static bool MayNeedLabel(int type, string name) =>
                (name.Length == 0 || name.IndexOf('.') > 0) && type is Button or ListItem or MenuItem or TabItem or TreeItem or DataItem or SplitButton or HeaderItem;

            /// <summary>The texts that an element shows, in their order. Of a tab only the first one directly below it: the whole page is in it.</summary>
            private static string VisibleText(AutomationPeer top, bool isTab)
            {
                var (levels, most, seen) = (isTab ? 1 : 4, isTab ? 1 : 6, 0);
                var parts = new List<string>();
                Look(top, 0);
                return string.Join(" · ", parts);

                void Look(AutomationPeer peer, int level)
                {
                    if (seen++ >= 60 || parts.Count >= most)
                    {
                        return;
                    }

                    if (level > 0 && Ask(peer.GetAutomationControlType, AutomationControlType.Custom) == AutomationControlType.Text && !Ask(peer.IsOffscreen, false) &&
                        (Ask(peer.GetName, string.Empty) ?? string.Empty).Trim() is { Length: > 0 } text)
                    {
                        parts.Add(text);
                    }

                    if (level < levels)
                    {
                        Children(peer).ForEach(child => Look(child, level + 1));
                    }
                }
            }

            private static T? Pattern<T>(AutomationPeer peer, PatternInterface pattern)
                where T : class => Ask(() => peer.GetPattern(pattern) as T, null);

            private static void Text(WireObject node, string field, string? text)
            {
                if (!string.IsNullOrEmpty(text))
                {
                    node[field] = text!.Length > MaxText ? text.Substring(0, MaxText) : text;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Box
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out Box box);
    }
}
