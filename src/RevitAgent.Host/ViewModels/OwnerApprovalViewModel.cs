namespace RevitAgent.Host.ViewModels
{
    using System;
    using System.Collections.ObjectModel;
    using System.Globalization;
    using System.Linq;
    using System.Windows;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using RevitAgent.Core.Policy;
    using RevitAgent.Host.Services;

    /// <summary>One request waiting for the owner: "AI asks to install the Bridge", Allow / Refuse.</summary>
    public sealed partial class ApprovalRow : ObservableObject
    {
        /// <summary>"Refused by itself in 4 min 12 s if you do not answer."</summary>
        [ObservableProperty]
        private string _countdown = string.Empty;

        public ApprovalRow(PendingApproval item, string text, Action<PendingApproval, bool> resolve)
        {
            Item = item;
            Text = text;
            ApproveCommand = new RelayCommand(() => resolve(item, true));
            DenyCommand = new RelayCommand(() => resolve(item, false));
        }

        public PendingApproval Item { get; }

        public string Text { get; }

        public IRelayCommand ApproveCommand { get; }

        public IRelayCommand DenyCommand { get; }

        /// <summary>The name of the row for a screen reader.</summary>
        public override string ToString() => Text;
    }

    /// <summary>
    /// What an agent may only do with the owner's permission (bridge_install, bridge_uninstall, revit_close of the owner's
    /// Revit). Requests wait under the status sentence (plus a toast) and are refused after 5 minutes. Attaching marks the
    /// dashboard channel available.
    /// </summary>
    public sealed partial class OwnerApprovalViewModel : ObservableObject
    {
        private readonly DashboardApprovalChannel _channel;
        private readonly ILocalizationService _localization;
        private readonly INotificationService? _notifications;
        private readonly IAuditLogService? _log;

        [ObservableProperty]
        private bool _hasPending;

        public OwnerApprovalViewModel(DashboardApprovalChannel channel, ILocalizationService localization, INotificationService? notifications = null, IAuditLogService? log = null)
        {
            _log = log;
            _channel = channel;
            _localization = localization;
            _notifications = notifications;
            _channel.Changed += () => OnUi(Refresh);
            _channel.Attach();
        }

        public ObservableCollection<ApprovalRow> Rows { get; } = new();

        private void Refresh()
        {
            var pending = _channel.Pending;
            var added = pending.Where(p => Rows.All(r => r.Item != p)).ToList();
            foreach (var gone in Rows.Where(r => !pending.Contains(r.Item)).ToList())
            {
                Rows.Remove(gone);
            }

            foreach (var item in added)
            {
                var text = Describe(item.Request);
                Rows.Add(new ApprovalRow(item, text, Resolve));
                _log?.AddLog("APPROVAL", "Asked", text);
                _notifications?.ShowWarning(_localization.GetString("Str_ToastApproval"), text);
            }

            HasPending = Rows.Count > 0;
            Tick();
        }

        private void Resolve(PendingApproval item, bool approved) => _channel.Resolve(item, approved);

        /// <summary>1 s tick: the time left to answer.</summary>
        public void Tick()
        {
            foreach (var row in Rows)
            {
                var left = row.Item.AskedAt + row.Item.Request.Timeout - DateTimeOffset.UtcNow;
                row.Countdown = string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_ApprovalCountdownFmt"), GrantRow.FormatRemaining(left));
            }
        }

        private string Describe(OwnerApprovalRequest request)
        {
            switch (request.Tool)
            {
                case "bridge_install":
                    return string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_ApprovalInstallFmt"), request.YearsText);
                case "bridge_uninstall":
                    return string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_ApprovalUninstallFmt"), request.YearsText);
                case "revit_close":
                    return string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_ApprovalCloseRevitFmt"), request.Detail);
                default:
                    return request.Describe() + "."; // never shown as another request (an unknown tool must not read as "install")
            }
        }

        private static void OnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.BeginInvoke(action);
            }
        }
    }
}
