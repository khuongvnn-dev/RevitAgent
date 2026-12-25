namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.Linq;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core.Policy;
    using RevitAgent.Host.Models;
    using RevitAgent.Host.Services;

    /// <summary>A duration choice of the action-grant picker (null = until turned off).</summary>
    public sealed record GrantDurationOption(string Label, TimeSpan? Duration)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// The permission of one Revit the gateway did not launch. Reads its state from the <see cref="ActionGrantStore"/> on every tick.
    /// </summary>
    public sealed partial class GrantRow : ObservableObject
    {
        private readonly ActionGrantStore _store;
        private readonly Func<string, string> _l;
        private readonly Func<DateTimeOffset> _now;
        private readonly Action<GrantRow, bool>? _changed;

        public GrantRow(ActionGrantStore store, int pid, string label, IReadOnlyList<GrantDurationOption> options, Func<string, string> localize, Func<DateTimeOffset> now, Action<GrantRow, bool>? changed = null)
        {
            _store = store;
            Pid = pid;
            Label = label;
            Options = options;
            _selectedDuration = options[1];
            _l = localize;
            _now = now;
            _changed = changed;
            Refresh();
        }

        public int Pid { get; }

        public string Label { get; internal set; }

        public IReadOnlyList<GrantDurationOption> Options { get; }

        [ObservableProperty]
        private GrantDurationOption _selectedDuration;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsNotGranted))]
        private bool _isGranted;

        [ObservableProperty]
        private string _countdown = string.Empty;

        public bool IsNotGranted => !IsGranted;

        public ActionGrant? Current => _store.Active().FirstOrDefault(g => g.Scope == GrantScope.Pid && g.Pid == Pid);

        public void Refresh()
        {
            var grant = Current;
            IsGranted = grant is not null;
            Countdown = grant is null
                ? string.Empty
                : grant.ExpiresAt is not { } end
                    ? _l("Str_GrantUntilOff")
                    : string.Format(CultureInfo.CurrentCulture, _l("Str_GrantRemainingFmt"), FormatRemaining(end - _now()));
        }

        public static string FormatRemaining(TimeSpan t)
        {
            if (t < TimeSpan.Zero)
            {
                t = TimeSpan.Zero;
            }

            return t.TotalHours >= 1
                ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", t.Minutes, t.Seconds);
        }

        [RelayCommand]
        private void Grant()
        {
            _store.Grant(GrantScope.Pid, Pid, SelectedDuration.Duration);
            Refresh();
            _changed?.Invoke(this, true);
        }

        [RelayCommand]
        private void Revoke()
        {
            _store.Revoke(GrantScope.Pid, Pid);
            Refresh();
            _changed?.Invoke(this, false);
        }
    }

    /// <summary>
    /// Lets the owner allow agents to ACT (not just read) on Revit instances the gateway did not launch, one by one and
    /// for a limited time. Grants live in Host memory only (lost on restart).
    /// </summary>
    public sealed class ActionGrantViewModel : ObservableObject
    {
        private readonly ActionGrantStore _store;
        private readonly ILocalizationService _localization;
        private readonly Func<DateTimeOffset> _now;

        public ActionGrantViewModel(ActionGrantStore store, ILocalizationService localization, Func<DateTimeOffset>? now = null)
        {
            _store = store;
            _localization = localization;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            _store.Changed += () => Tick();
            _localization.LanguageChanged += _ => Rows.Clear(); // the durations carry text; the next Update builds them again
        }

        /// <summary>One row per Revit not launched by the gateway.</summary>
        public ObservableCollection<GrantRow> Rows { get; } = new();

        /// <summary>The owner granted (true) or took back (false) the permission of a Revit.</summary>
        public event Action<GrantRow, bool>? Changed;

        private IReadOnlyList<GrantDurationOption> Options() => new[]
        {
            new GrantDurationOption(_localization.GetString("Str_Grant15m"), TimeSpan.FromMinutes(15)),
            new GrantDurationOption(_localization.GetString("Str_Grant1h"), TimeSpan.FromHours(1)),
            new GrantDurationOption(_localization.GetString("Str_Grant4h"), TimeSpan.FromHours(4)),
            new GrantDurationOption(_localization.GetString("Str_GrantUntilOff"), null),
        };

        private GrantRow NewRow(int pid, string label) =>
            new(_store, pid, label, Options(), key => _localization.GetString(key), _now, (row, granted) => Changed?.Invoke(row, granted));

        /// <summary>Called with every instance snapshot: rebuilds the per-Revit rows and drops grants of Revit processes that are gone.</summary>
        public void Update(IReadOnlyList<RevitInstanceItem> instances)
        {
            var foreign = instances.Where(i => !i.LaunchedByGateway).OrderBy(i => i.Pid).ToList();
            var live = foreign.Select(i => i.Pid).ToHashSet();
            foreach (var grant in _store.Active().Where(g => g.Scope == GrantScope.Pid && g.Pid is int p && !live.Contains(p)).ToList())
            {
                _store.Revoke(GrantScope.Pid, grant.Pid);
            }

            var wanted = foreign.Select(i => (i.Pid, Label: string.Format(CultureInfo.CurrentCulture, "Revit {0}, {1}", i.YearText, i.Title).TrimEnd(',', ' '))).ToList();
            if (wanted.SequenceEqual(Rows.Select(r => (r.Pid, r.Label))))
            {
                return;
            }

            // Keep the row of a Revit that is still there: the owner may be choosing a duration in it.
            var keep = Rows.ToDictionary(r => r.Pid);
            Rows.Clear();
            foreach (var (pid, label) in wanted)
            {
                var row = keep.GetValueOrDefault(pid) ?? NewRow(pid, label);
                row.Label = label;
                Rows.Add(row);
            }
        }

        /// <summary>1 s tick: refreshes countdowns and expiry.</summary>
        public void Tick()
        {
            foreach (var row in Rows)
            {
                row.Refresh();
            }
        }
    }
}
