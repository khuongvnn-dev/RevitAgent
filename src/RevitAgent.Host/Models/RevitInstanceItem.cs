namespace RevitAgent.Host.Models
{
    using System;
    using System.Globalization;
    using RevitAgent.Core.Revit;

    /// <summary>One running Revit shown in the dashboard list (a snapshot of <see cref="RevitInstance"/>).</summary>
    public sealed class RevitInstanceItem
    {
        public int Pid { get; init; }

        public string YearText { get; init; } = "-";

        /// <summary>The active document as far as the window title tells, or the window title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>A model or family is open (Revit's start page is not one).</summary>
        public bool HasDocument { get; init; }

        /// <summary>ready | busy | modal | not_responding.</summary>
        public string State { get; init; } = "ready";

        public bool BridgeAvailable { get; init; }

        public bool LaunchedByGateway { get; init; }

        /// <summary>Main window handle, or <see cref="IntPtr.Zero"/> when Revit has no main window yet.</summary>
        public IntPtr MainWindow { get; init; }

        /// <summary>True when the Host and this Revit share the same elevation (UI automation needs parity).</summary>
        public bool UacMatched { get; init; } = true;

        /// <summary>Identity of everything displayed; the list is only rebuilt when it changes.</summary>
        public string Signature => string.Join("|", Pid, YearText, Title, State, BridgeAvailable, LaunchedByGateway, MainWindow, UacMatched);

        public static RevitInstanceItem From(RevitInstance instance, bool uacMatched) => new()
        {
            Pid = instance.Pid,
            YearText = instance.Year?.ToString(CultureInfo.InvariantCulture) ?? "-",
            Title = FirstNonEmpty(instance.ActiveDocumentGuess, instance.MainWindowTitle),
            HasDocument = !string.IsNullOrWhiteSpace(instance.ActiveDocumentGuess) && !string.Equals(instance.ActiveDocumentGuess, "Home", StringComparison.OrdinalIgnoreCase),
            State = string.IsNullOrWhiteSpace(instance.State) ? "ready" : instance.State,
            BridgeAvailable = instance.BridgePipeAvailable == true,
            LaunchedByGateway = instance.LaunchedByGateway,
            MainWindow = ParseHwnd(instance.MainWindowHwnd),
            UacMatched = uacMatched,
        };

        public static IntPtr ParseHwnd(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                return IntPtr.Zero;
            }

            var text = hex.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                text = text[2..];
            }

            return long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? new IntPtr(value) : IntPtr.Zero;
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v))
                {
                    return v!;
                }
            }

            return string.Empty;
        }
    }

    /// <summary>An installed Revit release (from the revit_list_installed tool).</summary>
    public sealed class InstalledRevitItem
    {
        /// <summary>The Bridge is built for these releases (docs/components/bridge-v2.md).</summary>
        public const int FirstBridgeYear = 2022;
        public const int LastBridgeYear = 2026;

        public int Year { get; init; }

        public string ExePath { get; init; } = string.Empty;

        public bool BridgeInstalled { get; init; }

        /// <summary>The version of the Bridge in this Revit, when there is one.</summary>
        public string? BridgeVersion { get; init; }

        /// <summary>It is not the build that came with this RevitAgent.</summary>
        public bool BridgeOutdated { get; init; }

        public string YearText => Year.ToString(CultureInfo.InvariantCulture);

        public bool SupportsBridge => Year is >= FirstBridgeYear and <= LastBridgeYear;

        /// <summary>To install it, or to bring it up to date.</summary>
        public bool CanInstallBridge => SupportsBridge && (!BridgeInstalled || BridgeOutdated);

        public override string ToString() => $"Revit {Year}";
    }
}
