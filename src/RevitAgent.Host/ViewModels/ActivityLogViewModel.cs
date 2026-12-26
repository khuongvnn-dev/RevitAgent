namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.ComponentModel;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using System.Windows.Data;
    using System.Windows.Threading;
    using CommunityToolkit.Mvvm.ComponentModel;
    using RevitAgent.Core.Audit;
    using RevitAgent.Core.Tools;
    using RevitAgent.Host.Models;
    using RevitAgent.Host.Services;

    /// <summary>One line of the log: a sentence for people, and the technical detail when it is opened.</summary>
    public sealed partial class ActivityLine : ObservableObject
    {
        private readonly Func<string> _sentence;
        private readonly ILocalizationService _localization;

        internal ActivityLine(DateTimeOffset at, ActivityLevel level, Func<string> sentence, string detail, ILocalizationService localization)
        {
            _at = at.ToLocalTime();
            Level = level;
            _sentence = sentence;
            Detail = detail;
            _localization = localization;
            _text = sentence();
        }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TimeText))]
        private DateTimeOffset _at;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayText))]
        private string _text;

        /// <summary>The same thing in a row is one line with a number.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayText))]
        private int _count = 1;

        [ObservableProperty]
        private string _detail = string.Empty;

        /// <summary>The name of the row for a screen reader.</summary>
        public override string ToString() => DisplayText;

        /// <summary>The detail is shown. Kept here because the list reuses its rows while scrolling.</summary>
        [ObservableProperty]
        private bool _isOpen;

        public ActivityLevel Level { get; }

        public bool IsProblem => Level == ActivityLevel.Problem;

        public string TimeText => At.Date == DateTime.Today ? At.ToString("HH:mm", CultureInfo.CurrentCulture) : At.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);

        public string DisplayText => Count == 1 ? Text : string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_TimesFmt"), Text, Count);

        internal void Again(DateTimeOffset at, string detail)
        {
            At = at.ToLocalTime();
            Detail = detail;
            Count++;
        }

        internal void Translate() => Text = _sentence();
    }

    /// <summary>
    /// The log page and "Just happened": every audited tool call plus what RevitAgent itself did (gateway, connections,
    /// settings, dialogs), newest first. Starts with the last entries on disk, so a restart does not empty it.
    /// </summary>
    public sealed partial class ActivityLogViewModel : ObservableObject
    {
        public const int MaxLines = 2000;
        public const int RecentLines = 5;
        private const int LinesFromDisk = 500;

        private readonly AuditLog _audit;
        private readonly ILocalizationService _localization;
        private readonly ActivityText _text;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

        /// <summary>Dashboard events ("CATEGORY/Action", or "CATEGORY") that have a sentence of their own. Others show as they are.</summary>
        private static readonly Dictionary<string, (string Key, ActivityLevel Level)> Known = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MCP/Client Connected"] = ("Str_LogAiConnected", ActivityLevel.Notable),
            ["MCP/Client Disconnected"] = ("Str_LogAiDisconnected", ActivityLevel.Notable),
            ["IPC/Gateway Started"] = ("Str_LogGateOpened", ActivityLevel.Notable),
            ["IPC/Gateway Stopped"] = ("Str_LogGateClosed", ActivityLevel.Notable),
            ["BRIDGE/Bridge Connected"] = ("Str_LogBridgeUp", ActivityLevel.Routine),
            ["BRIDGE/Bridge Disconnected"] = ("Str_LogBridgeDown", ActivityLevel.Routine),
            ["CONFIG/Save DPAPI"] = ("Str_LogSettingsSaved", ActivityLevel.Notable),
            ["CONFIG/Reload DPAPI"] = ("Str_LogSettingsDiscarded", ActivityLevel.Routine),
            ["CONFIG/Theme Changed"] = ("Str_LogTheme", ActivityLevel.Routine),
            ["CONFIG/Language Changed"] = ("Str_LogLanguage", ActivityLevel.Routine),
            ["CONFIG/Open Folder"] = ("Str_LogConfigFolder", ActivityLevel.Routine),
            ["CONFIG/Revit List"] = ("Str_LogRevitList", ActivityLevel.Notable),
            ["CONFIG/ConfigReset"] = ("Str_LogSettingsReset", ActivityLevel.Problem),
            ["SYSTEM/Dashboard Started"] = ("Str_LogStarted", ActivityLevel.Notable),
            ["TELEGRAM/Test Message"] = ("Str_LogTgTest", ActivityLevel.Notable),
            ["CAPTURE/Screenshot"] = ("Str_LogScreenshot", ActivityLevel.Routine),
            ["GRANT/Granted"] = ("Str_LogGranted", ActivityLevel.Notable),
            ["GRANT/Revoked"] = ("Str_LogRevoked", ActivityLevel.Notable),
            ["LEVEL/Auto On"] = ("Str_LogAutoOn", ActivityLevel.Notable),
            ["LEVEL/Safe On"] = ("Str_LogAutoOff", ActivityLevel.Notable),
            ["LEVEL/Auto Ended"] = ("Str_LogAutoEnded", ActivityLevel.Notable),
            ["APPROVAL/Asked"] = ("Str_LogAsked", ActivityLevel.Notable),
            ["dialog"] = ("Str_LogDialogAnswered", ActivityLevel.Notable),
            ["human_dialog"] = ("Str_LogDialogOwner", ActivityLevel.Notable),
            ["revit_watchdog"] = ("Str_LogRevitTrouble", ActivityLevel.Problem),
            ["revit_closed"] = ("Str_LogRevitClosed", ActivityLevel.Notable),
            ["revit"] = ("Str_LogRevitProcess", ActivityLevel.Routine), // the tool call says the same
        };

        /// <summary>Audit entries that are not tool calls: the sentence when it went well, and when it did not.</summary>
        private static readonly Dictionary<string, (string Ok, string Failed, ActivityLevel OkLevel, ActivityLevel FailedLevel)> KnownAudit = new(StringComparer.OrdinalIgnoreCase)
        {
            ["safe_dismiss"] = ("Str_LogDialogAnswered", "Str_LogDialogNotAnswered", ActivityLevel.Notable, ActivityLevel.Problem),
            ["addin_trust"] = ("Str_LogAddinPrompt", "Str_LogAddinPrompt", ActivityLevel.Notable, ActivityLevel.Notable),
            ["owner_approval"] = ("Str_LogApproved", "Str_LogDenied", ActivityLevel.Notable, ActivityLevel.Notable),
            ["telegram_notify"] = ("Str_LogTgSent", "Str_LogTgNotSent", ActivityLevel.Routine, ActivityLevel.Problem),
        };

        /// <summary>Events about something the audit log reports as well.</summary>
        private static bool IsInAuditLog(string category) => category == "dialog_click" || KnownAudit.ContainsKey(category);

        [ObservableProperty]
        private string _searchText = string.Empty;

        /// <summary>False: only what is worth knowing. True: reading and clicking too.</summary>
        [ObservableProperty]
        private bool _showEverything;

        [ObservableProperty]
        private bool _hasLines;

        [ObservableProperty]
        private bool _hasRecent;

        public ActivityLogViewModel(AuditLog audit, IAuditLogService events, ILocalizationService localization)
        {
            _audit = audit;
            _localization = localization;
            _text = new ActivityText(localization);
            LinesView = CollectionViewSource.GetDefaultView(Lines);
            LinesView.Filter = o => o is ActivityLine line && Matches(line);
            _audit.Recorded += e =>
            {
                if (!IsOwnLooking(e))
                {
                    OnUi(() => Add(FromAudit(e)));
                }
            };
            events.LogAdded += e => OnUi(() =>
            {
                if (!IsInAuditLog(e.Category))
                {
                    Add(FromEvent(e));
                }
            });
            _localization.LanguageChanged += _ => OnUi(Translate);
        }

        public ObservableCollection<ActivityLine> Lines { get; } = new();

        public ICollectionView LinesView { get; }

        /// <summary>The newest notable lines, for the first page.</summary>
        public ObservableCollection<ActivityLine> Recent { get; } = new();

        /// <summary>Reads the last entries of the audit files, below whatever happened since the start.</summary>
        public async Task LoadHistoryAsync()
        {
            var since = DateTimeOffset.Now;
            var old = await Task.Run(() => _audit.LoadRecent(LinesFromDisk).Where(e => e.At < since && !IsOwnLooking(e)).ToList()).ConfigureAwait(true);
            var live = Lines.Reverse().ToList();
            var oldest = live.Count > 0 ? live[0].At : DateTimeOffset.MaxValue;
            Lines.Clear();
            Recent.Clear();
            foreach (var entry in old.Where(e => e.At < oldest))
            {
                Add(FromAudit(entry), refresh: false);
            }

            foreach (var line in live)
            {
                Lines.Insert(0, line);
            }

            RebuildRecent();
            Refresh();
        }

        /// <summary>The dashboard reads the Revit list all the time by itself; that is nobody's action.</summary>
        private static bool IsOwnLooking(AuditEntry entry) =>
            entry.Ok && entry.SessionId == DashboardViewModel.SessionId && string.Equals(entry.Permission, nameof(ToolPermission.Read), StringComparison.OrdinalIgnoreCase);

        private ActivityLine FromAudit(AuditEntry entry) => KnownAudit.TryGetValue(entry.Tool, out var known)
            ? new(entry.At, entry.Ok ? known.OkLevel : known.FailedLevel, () => _localization.GetString(entry.Ok ? known.Ok : known.Failed), ActivityText.Detail(entry), _localization)
            : new(entry.At, ActivityText.LevelOf(entry), () => _text.Sentence(entry), ActivityText.Detail(entry), _localization);

        private ActivityLine FromEvent(LogEventItem item)
        {
            var known = Known.TryGetValue(item.Category + "/" + item.Action, out var exact) ? exact : Known.GetValueOrDefault(item.Category);
            var bad = item.Category.ToUpperInvariant() is "ERROR" or "WARN";
            var level = known.Key is not null ? known.Level : bad ? ActivityLevel.Problem : ActivityLevel.Routine;
            Func<string> sentence = known.Key is { } key ? () => _localization.GetString(key)
                : bad ? () => string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_LogTroubleFmt"), item.Details)
                : () => item.Action;
            return new ActivityLine(DateTimeOffset.Now, level, sentence, item.Action + "\n" + item.Details, _localization);
        }

        private void Add(ActivityLine line, bool refresh = true)
        {
            if (Lines.FirstOrDefault() is { } newest && newest.Level == line.Level && newest.Text == line.Text)
            {
                newest.Again(line.At, line.Detail);
                return;
            }

            Lines.Insert(0, line);
            while (Lines.Count > MaxLines)
            {
                Lines.RemoveAt(Lines.Count - 1);
            }

            if (line.Level != ActivityLevel.Routine)
            {
                RebuildRecent();
            }

            if (refresh)
            {
                UpdateHasLines();
            }
        }

        private void RebuildRecent()
        {
            var wanted = Lines.Where(l => l.Level != ActivityLevel.Routine).Take(RecentLines).ToList();
            if (!wanted.SequenceEqual(Recent))
            {
                Recent.Clear();
                foreach (var line in wanted)
                {
                    Recent.Add(line);
                }
            }

            HasRecent = Recent.Count > 0;
        }

        private bool Matches(ActivityLine line)
        {
            if (!ShowEverything && line.Level == ActivityLevel.Routine)
            {
                return false;
            }

            var search = SearchText.Trim();
            return search.Length == 0 || line.Text.Contains(search, StringComparison.CurrentCultureIgnoreCase) || line.Detail.Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        partial void OnSearchTextChanged(string value) => Refresh();

        partial void OnShowEverythingChanged(bool value) => Refresh();

        private void Refresh()
        {
            LinesView.Refresh();
            UpdateHasLines();
        }

        private void UpdateHasLines() => HasLines = !LinesView.IsEmpty;

        private void Translate()
        {
            foreach (var line in Lines)
            {
                line.Translate();
            }

            Refresh();
        }

        /// <summary>The list only takes changes from the thread that made its view; entries come from any gateway thread.</summary>
        private void OnUi(Action action)
        {
            var dispatcher = _dispatcher;
            if (dispatcher.CheckAccess())
            {
                action();
            }
            else if (!dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(action); // never block a gateway thread on the UI
            }
        }
    }
}
