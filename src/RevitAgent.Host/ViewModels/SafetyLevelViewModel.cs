namespace RevitAgent.Host.ViewModels;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RevitAgent.Core.Policy;
using RevitAgent.Host.Services;

/// <summary>
/// The two levels on the first page: Safe, and Auto for a limited time. The only place that switches level Auto on; no AI can
/// reach it, because input never goes to RevitAgent's own windows (<see cref="InputTargetGuard"/>).
/// </summary>
public sealed partial class SafetyLevelViewModel : ObservableObject
{
    private readonly GatewayPolicy _policy;
    private readonly IAuditLogService _log;
    private readonly ILocalizationService _localization;
    private readonly INotificationService? _notifications;
    private readonly Func<DateTimeOffset> _now;

    [ObservableProperty]
    private bool _isAuto;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _detail = string.Empty;

    /// <summary>Whether the tools may edit original files in level Auto (a switch in the settings).</summary>
    [ObservableProperty]
    private string _copiesText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<GrantDurationOption> _options = [];

    [ObservableProperty]
    private GrantDurationOption? _selectedDuration;

    public SafetyLevelViewModel(GatewayPolicy policy, IAuditLogService log, ILocalizationService localization, INotificationService? notifications = null)
        : this(policy, log, localization, notifications, () => DateTimeOffset.UtcNow)
    {
    }

    internal SafetyLevelViewModel(GatewayPolicy policy, IAuditLogService log, ILocalizationService localization, INotificationService? notifications, Func<DateTimeOffset> now)
    {
        _policy = policy;
        _log = log;
        _localization = localization;
        _notifications = notifications;
        _now = now;
        _localization.LanguageChanged += _ => FillTexts();
        FillTexts();
    }

    /// <summary>The owner switched level Auto on: the box closes.</summary>
    public event Action? SwitchedOn;

    /// <summary>1 s tick: the countdown, and the end of level Auto.</summary>
    public void OnTick()
    {
        var wasAuto = IsAuto;
        Update();
        if (wasAuto && !IsAuto)
        {
            _log.AddLog("LEVEL", "Auto Ended", "The time of level Auto is over; level Safe again.");
            _notifications?.ShowInfo(L("Str_SafeLevel"), L("Str_LogAutoEnded"));
        }
    }

    [RelayCommand]
    private void SwitchOn()
    {
        if (SelectedDuration?.Duration is not { } duration)
        {
            return;
        }

        _policy.AllowAuto(duration);
        _log.AddLog("LEVEL", "Auto On", $"Until {_policy.AutoUntil?.ToLocalTime():yyyy-MM-dd HH:mm}");
        Update();
        SwitchedOn?.Invoke();
    }

    [RelayCommand]
    private void BackToSafe()
    {
        _policy.BackToSafe();
        _log.AddLog("LEVEL", "Safe On", "The owner ended level Auto.");
        Update();
    }

    private void FillTexts()
    {
        var chosen = SelectedDuration?.Duration ?? TimeSpan.FromHours(1);
        Options =
        [
            new GrantDurationOption(L("Str_Grant1h"), TimeSpan.FromHours(1)),
            new GrantDurationOption(L("Str_Grant4h"), TimeSpan.FromHours(4)),
            new GrantDurationOption(L("Str_Grant12h"), TimeSpan.FromHours(12)),
        ];
        SelectedDuration = Options.First(o => o.Duration == chosen);
        Update();
    }

    private void Update()
    {
        var until = _policy.AutoUntil;
        IsAuto = until is not null;
        Title = until is { } end
            ? string.Format(CultureInfo.CurrentCulture, L("Str_AutoLevelFmt"), GrantRow.FormatRemaining(end - _now()))
            : L("Str_SafeLevel");
        Detail = L(IsAuto ? "Str_AutoLevelMore" : "Str_SafeLevelMore");
        CopiesText = L(_policy.EnforceSandbox ? "Str_AutoCopies" : "Str_AutoOriginals");
    }

    private string L(string key) => _localization.GetString(key);
}
