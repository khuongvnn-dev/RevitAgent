namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core.Revit;
    using RevitAgent.Host.Automation;
    using RevitAgent.Host.Controls;
    using RevitAgent.Host.Models;
    using RevitAgent.Host.Services;

    /// <summary>One running Revit as a branch of the schematic on the first page.</summary>
    public sealed partial class RevitBranch : ObservableObject
    {
        public RevitBranch(int pid) => Pid = pid;

        public int Pid { get; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsOwners))]
        private RevitInstanceItem _item = new();

        [ObservableProperty]
        private string _title = string.Empty;

        [ObservableProperty]
        private string _document = string.Empty;

        /// <summary>Who opened it, and the last command or what is wrong.</summary>
        [ObservableProperty]
        private string _note = string.Empty;

        [ObservableProperty]
        private bool _isTrouble;

        [ObservableProperty]
        private PipeKind _pipe;

        [ObservableProperty]
        private string _pipeText = string.Empty;

        /// <summary>The permission of a Revit the owner opened; null for one the AI opened (it may always act there).</summary>
        [ObservableProperty]
        private GrantRow? _grant;

        public bool IsOwners => !Item.LaunchedByGateway;

        /// <summary>The name of the row for a screen reader.</summary>
        public override string ToString() => Title;
    }

    /// <summary>A Revit that stands still at a dialog until somebody answers it.</summary>
    public sealed partial class StuckRevit : ObservableObject
    {
        public StuckRevit(int pid) => Pid = pid;

        public int Pid { get; }

        /// <summary>The window to bring to the front: the dialog, or Revit's main window.</summary>
        public IntPtr Window { get; internal set; }

        [ObservableProperty]
        private string _title = string.Empty;

        [ObservableProperty]
        private string _text = string.Empty;

        /// <summary>The name of the row for a screen reader.</summary>
        public override string ToString() => Title;
    }

    /// <summary>
    /// The first page: one sentence about what is going on, whatever waits for the owner, and the schematic
    /// (AI, gateway, one branch per Revit). It reads; the actions belong to <see cref="DashboardViewModel"/>.
    /// </summary>
    public sealed partial class NowViewModel : ObservableObject
    {
        /// <summary>An AI often answers a dialog itself within seconds; only one that stays is worth a call to the owner.</summary>
        public static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(6);

        private const int MaxDialogText = 260;

        /// <summary>A message has a few lines. A window with more is a form, and a list of its labels tells nothing.</summary>
        private const int MaxMessageLines = 12;

        private readonly ActivityTracker _activity;
        private readonly ActivityText _phrases;
        private readonly ILocalizationService _localization;
        private readonly Func<int, bool, RevitState?> _readState;
        private readonly Func<bool> _desktopAvailable;
        private readonly Action<IntPtr, int> _bringToFront;
        private readonly Func<DateTimeOffset> _now;
        private readonly Dictionary<int, DateTimeOffset> _blockedSince = new();
        private readonly Dictionary<int, string> _shownDialog = new();
        private bool _readingDialogs;

        /// <summary>Revits that had a main window; without it such a Revit is closing, not starting.</summary>
        private readonly HashSet<int> _wasOpen = new();

        [ObservableProperty]
        private string _headline = string.Empty;

        [ObservableProperty]
        private string _headlineDetail = string.Empty;

        [ObservableProperty]
        private bool _isGateOpen;

        [ObservableProperty]
        private bool _isDesktopLocked;

        [ObservableProperty]
        private string _aiText = string.Empty;

        [ObservableProperty]
        private bool _hasAi;

        [ObservableProperty]
        private PipeKind _gatePipe;

        [ObservableProperty]
        private string _gateText = string.Empty;

        [ObservableProperty]
        private string _hubText = string.Empty;

        /// <summary>The last branch: "Another Revit", "No Revit open", or "Opening Revit 2024".</summary>
        [ObservableProperty]
        private string _openTitle = string.Empty;

        [ObservableProperty]
        private string _openText = string.Empty;

        [ObservableProperty]
        private bool _hasBranches;

        /// <summary>Things that wait for the owner; the amber number in the navigation.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasWaiting))]
        private int _waitingCount;

        public NowViewModel(
            DashboardViewModel dashboard,
            ActivityTracker activity,
            ILocalizationService localization,
            IRevitReadiness? readiness = null)
            : this(dashboard, activity, localization,
                (pid, details) => readiness?.GetState(pid, details),
                DesktopPreflight.IsDesktopAvailable,
                (window, pid) => RevitAgent.Core.Ui.InputSender.Activate(window, pid),
                () => DateTimeOffset.UtcNow)
        {
        }

        internal NowViewModel(
            DashboardViewModel dashboard,
            ActivityTracker activity,
            ILocalizationService localization,
            Func<int, bool, RevitState?> readState,
            Func<bool> desktopAvailable,
            Action<IntPtr, int> bringToFront,
            Func<DateTimeOffset> now)
        {
            Dashboard = dashboard;
            _activity = activity;
            _localization = localization;
            _phrases = new ActivityText(localization);
            _readState = readState;
            _desktopAvailable = desktopAvailable;
            _bringToFront = bringToFront;
            _now = now;

            Dashboard.Refreshed += OnRefreshed;
            Dashboard.PropertyChanged += (_, e) =>
            {
                // What the owner just pressed shows at once, not at the next tick.
                if (e.PropertyName is nameof(DashboardViewModel.IsServerRunning) or nameof(DashboardViewModel.LaunchingYear))
                {
                    Update();
                }
            };
            Dashboard.Grants.Changed += (_, _) => Update();
            if (Dashboard.Approvals is { } approvals)
            {
                approvals.Rows.CollectionChanged += (_, _) => Update();
            }

            _localization.LanguageChanged += _ =>
            {
                Dashboard.Grants.Update(Dashboard.RevitInstances);
                _shownDialog.Clear();
                Update();
            };
            Update();
        }

        public DashboardViewModel Dashboard { get; }

        public ObservableCollection<RevitBranch> Branches { get; } = new();

        public ObservableCollection<StuckRevit> Stuck { get; } = new();

        /// <summary>Requests for permission first, then every Revit in <see cref="Stuck"/>.</summary>
        public ObservableCollection<object> Waiting { get; } = new();

        public bool HasWaiting => WaitingCount > 0;

        /// <summary>The scenario that runs right now, or null (set by the shell).</summary>
        public string? RunningScenario { get; set; }

        /// <summary>1 s tick of the shell.</summary>
        public void OnTick() => Update();

        private async void OnRefreshed()
        {
            Update();
            try
            {
                await UpdateStuckAsync().ConfigureAwait(true);
            }
            catch (Exception)
            {
                // Reading a dialog of a Revit that is just closing may fail; the next pass looks again.
            }
        }

        /// <summary>Puts the current state into words and lines. Cheap: runs every second.</summary>
        public void Update()
        {
            IsGateOpen = Dashboard.IsServerRunning;
            IsDesktopLocked = !_desktopAvailable();
            HasAi = IsGateOpen && Dashboard.ActiveSessions > 0;
            AiText = !IsGateOpen ? L("Str_AiCutOff") : HasAi ? L("Str_AiCountFmt", Dashboard.ActiveSessions) : L("Str_AiNone");
            GatePipe = !HasAi ? PipeKind.Off : _activity.IsWorking && !IsDesktopLocked ? PipeKind.Flow : PipeKind.Thick;

            GateText = L(IsGateOpen ? "Str_GateIsOpen" : "Str_GateIsClosed");
            HubText = L(IsGateOpen ? "Str_HubRunning" : "Str_HubClosed");

            SyncBranches();
            OpenTitle = Dashboard.LaunchingYear is int year ? L("Str_OpeningFmt", year) : L(HasBranches ? "Str_AnotherRevit" : "Str_NoRevitOpen");
            OpenText = L(Dashboard.LaunchingYear is not null ? "Str_SayOpeningMore"
                : Dashboard.SelectedInstalled is { SupportsBridge: true, BridgeInstalled: false } ? "Str_OpenNoBridge"
                : "Str_AnotherRevitMore");

            SyncWaiting();
            (Headline, HeadlineDetail) = Describe();
        }

        private void SyncWaiting()
        {
            var wanted = (Dashboard.Approvals?.Rows ?? Enumerable.Empty<object>()).Concat(Stuck).ToList();
            foreach (var gone in Waiting.Except(wanted).ToList())
            {
                Waiting.Remove(gone);
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                if (!Waiting.Contains(wanted[i]))
                {
                    Waiting.Insert(Math.Min(i, Waiting.Count), wanted[i]);
                }
            }

            WaitingCount = Waiting.Count;
        }

        private void SyncBranches()
        {
            var items = Dashboard.RevitInstances;
            foreach (var gone in Branches.Where(b => items.All(i => i.Pid != b.Pid)).ToList())
            {
                Branches.Remove(gone);
                _wasOpen.Remove(gone.Pid);
            }

            for (var i = 0; i < items.Count; i++)
            {
                var branch = Branches.FirstOrDefault(b => b.Pid == items[i].Pid);
                if (branch is null)
                {
                    branch = new RevitBranch(items[i].Pid);
                    Branches.Insert(Math.Min(i, Branches.Count), branch);
                }

                Fill(branch, items[i]);
            }

            HasBranches = Branches.Count > 0;
        }

        private void Fill(RevitBranch branch, RevitInstanceItem item)
        {
            branch.Item = item;
            if (item.MainWindow != IntPtr.Zero)
            {
                _wasOpen.Add(item.Pid);
            }

            branch.Grant = item.LaunchedByGateway ? null : Dashboard.Grants.Rows.FirstOrDefault(r => r.Pid == item.Pid);
            branch.Title = "Revit " + item.YearText;
            branch.Document = item.HasDocument ? item.Title : L("Str_NoDocument");

            var isStuck = Stuck.Any(s => s.Pid == item.Pid);
            var mayAct = item.LaunchedByGateway || branch.Grant?.IsGranted == true;
            var trouble = isStuck ? L("Str_BranchStuck")
                : item.State == RevitStates.NotResponding ? L("Str_BranchHung")
                : !item.UacMatched ? L("Str_BranchElevated")
                : null;
            branch.IsTrouble = trouble is not null;

            var opened = L(item.LaunchedByGateway ? "Str_OpenedByAi" : "Str_OpenedByYou");
            var more = trouble
                ?? (item.MainWindow == IntPtr.Zero ? L(_wasOpen.Contains(item.Pid) ? "Str_BranchClosing" : "Str_BranchStarting")
                : !item.BridgeAvailable ? L(Dashboard.InstalledVersions.Any(v => v.BridgeInstalled && v.YearText == item.YearText) ? "Str_BranchBridgeOff" : "Str_BranchNoBridge")
                : item.LaunchedByGateway && _activity.LastTool(item.Pid) is { } tool ? L("Str_LastCommandFmt", _phrases.Phrase(tool))
                : null);
            branch.Note = more is null ? opened : opened.TrimEnd('.') + ". " + more;

            (branch.Pipe, branch.PipeText) =
                RunningScenario is not null && item.LaunchedByGateway && !branch.IsTrouble && !IsDesktopLocked ? (PipeKind.Flow, L("Str_PipeScenario"))
                : !HasAi ? (PipeKind.Off, L("Str_PipeOff"))
                : branch.IsTrouble ? (PipeKind.Blocked, L("Str_PipeBlocked"))
                : IsDesktopLocked && mayAct ? (PipeKind.Blocked, L("Str_PipeLocked"))
                : !mayAct ? (PipeKind.Thin, L("Str_PipeReadOnly"))
                : (_activity.IsWorking ? PipeKind.Flow : PipeKind.Thick, L("Str_PipeActs"));
        }

        private (string Headline, string Detail) Describe()
        {
            if (!IsGateOpen)
            {
                return (L("Str_SayGateClosed"), L("Str_SayGateClosedMore"));
            }

            if (IsDesktopLocked)
            {
                return (L("Str_SayLocked"), L("Str_SayLockedMore"));
            }

            if (WaitingCount > 0)
            {
                return (L("Str_SayWaitingFmt", WaitingCount), L("Str_SayWaitingMore"));
            }

            if (Dashboard.LaunchingYear is int year)
            {
                return (L("Str_SayOpeningFmt", year), L("Str_SayOpeningMore"));
            }

            if (RunningScenario is { Length: > 0 } scenario)
            {
                return (L("Str_SayScenarioFmt", scenario), L("Str_SayScenarioMore"));
            }

            if (!HasAi)
            {
                return (L("Str_SayNoAi"), L("Str_SayNoAiMore"));
            }

            if (_activity.IsAskingOwner)
            {
                return (L("Str_SayAsking"), L("Str_SayAskingMore"));
            }

            if (Branches.Count == 0)
            {
                return (L("Str_SayNoRevit"), L("Str_SayNoRevitMore"));
            }

            var acting = Branches.FirstOrDefault(b => !b.IsOwners) ?? Branches.FirstOrDefault(b => b.Grant?.IsGranted == true);
            if (acting is not null)
            {
                return (L(_activity.IsWorking ? "Str_SayWorkingFmt" : "Str_SayReadyFmt", acting.Item.YearText), L("Str_SayNothingWaits"));
            }

            return (L(_activity.IsWorking ? "Str_SayReading" : "Str_SayReadOnly"), L("Str_SayReadingMore"));
        }

        // ---------------------------------------------------------------- Revit standing still at a dialog

        /// <summary>
        /// Shows the dialogs that block a Revit the AI works on. The owner's own dialogs in the owner's own Revit are normal
        /// work and stay out of it. Reading the text happens off the UI thread, once per dialog.
        /// </summary>
        internal async Task UpdateStuckAsync()
        {
            if (_readingDialogs)
            {
                return;
            }

            _readingDialogs = true;
            try
            {
                var now = _now();
                var blocked = Dashboard.RevitInstances
                    .Where(i => i.State == RevitStates.Modal && (i.LaunchedByGateway || Dashboard.Grants.Rows.Any(r => r.Pid == i.Pid && r.IsGranted)))
                    .ToList();
                foreach (var pid in _blockedSince.Keys.Where(p => blocked.All(b => b.Pid != p)).ToList())
                {
                    _blockedSince.Remove(pid);
                    _shownDialog.Remove(pid);
                }

                foreach (var row in Stuck.Where(s => blocked.All(b => b.Pid != s.Pid)).ToList())
                {
                    Stuck.Remove(row);
                }

                foreach (var item in blocked)
                {
                    if (!_blockedSince.TryGetValue(item.Pid, out var since))
                    {
                        _blockedSince[item.Pid] = now;
                        continue;
                    }

                    if (now - since >= StuckAfter)
                    {
                        await ShowStuckAsync(item).ConfigureAwait(true);
                    }
                }
            }
            finally
            {
                _readingDialogs = false;
            }

            Update();
        }

        private async Task ShowStuckAsync(RevitInstanceItem item)
        {
            var quick = await Task.Run(() => _readState(item.Pid, false)).ConfigureAwait(true);
            if (quick is not { Blocked: true })
            {
                return;
            }

            var signature = string.Join("|", quick.Blockers.Select(b => b.Hwnd));
            if (_shownDialog.TryGetValue(item.Pid, out var shown) && shown == signature && Stuck.Any(s => s.Pid == item.Pid))
            {
                return;
            }

            var state = await Task.Run(() => _readState(item.Pid, true)).ConfigureAwait(true) ?? quick;
            var dialog = state.BlockingDialogs.FirstOrDefault();
            var row = Stuck.FirstOrDefault(s => s.Pid == item.Pid);
            var isNew = row is null;
            row ??= new StuckRevit(item.Pid);
            row.Window = RevitInstanceItem.ParseHwnd(dialog?.Hwnd ?? state.MainWindowHwnd);
            row.Title = dialog is { Title.Length: > 0 }
                ? L("Str_StuckTitleFmt", item.YearText, dialog.Title)
                : L("Str_StuckUntitledFmt", item.YearText);
            row.Text = MessageOf(dialog?.Text) is { Length: > 0 } message ? L("Str_StuckTextFmt", Shorten(message)) : L("Str_StuckNoText");
            _shownDialog[item.Pid] = signature;
            if (isNew)
            {
                Stuck.Add(row);
            }
        }

        /// <summary>Without the labels of input boxes ("File name:").</summary>
        private static string MessageOf(string? text)
        {
            var lines = (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.EndsWith(':')).ToList();
            return lines.Count <= MaxMessageLines ? string.Join(" ", lines) : string.Empty;
        }

        private static string Shorten(string text)
        {
            var line = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return line.Length <= MaxDialogText ? line : line[..(MaxDialogText - 1)] + "…";
        }

        /// <summary>Brings the waiting window to the front. RevitAgent never presses a button for the owner here.</summary>
        [RelayCommand]
        private async Task BringToFrontAsync(StuckRevit? row)
        {
            if (row is null || row.Window == IntPtr.Zero)
            {
                return;
            }

            await Task.Run(() => _bringToFront(row.Window, row.Pid)).ConfigureAwait(true);
        }

        private string L(string key) => _localization.GetString(key);

        private string L(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, _localization.GetString(key), args);
    }
}
