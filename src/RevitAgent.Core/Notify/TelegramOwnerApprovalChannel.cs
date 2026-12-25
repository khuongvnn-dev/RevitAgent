using RevitAgent.Core.Policy;

namespace RevitAgent.Core.Notify;

/// <summary>
/// Owner approval over Telegram: an Approve / Deny question to the configured (owner-only) chat, through the
/// same <see cref="IHumanEscalation"/> as human_ask. Unavailable until Telegram is enabled and configured.
/// </summary>
public sealed class TelegramOwnerApprovalChannel : IOwnerApprovalChannel
{
    private readonly IHumanEscalation _escalation;
    private readonly TelegramConfigStore _config;
    private readonly OwnerLanguage _language;

    public TelegramOwnerApprovalChannel(IHumanEscalation escalation, TelegramConfigStore config, OwnerLanguage? language = null)
    {
        _escalation = escalation;
        _config = config;
        _language = language ?? new OwnerLanguage();
    }

    public string Name => "telegram";

    public bool IsAvailable => _config.Load() is { Enabled: true, IsConfigured: true };

    public async Task<OwnerDecision> AskAsync(OwnerApprovalRequest request, CancellationToken cancellationToken)
    {
        // Kept for the comparison below: the language can change while the question is open.
        var approve = _language.Say("Approve", "Cho phép");
        var deny = _language.Say("Deny", "Từ chối");
        var question = new HumanQuestion(
            _language.Say("Owner approval required", "AI xin phép bạn"),
            request.Describe(_language) + (request.Tool.StartsWith("bridge_", StringComparison.Ordinal)
                ? _language.Say(". It changes the shared Revit add-ins folder of this machine", ". Việc này thay đổi thư mục add-in Revit dùng chung của máy này")
                : string.Empty) + ".",
            null,
            new[] { approve, deny },
            deny,
            request.Timeout)
        {
            From = "RevitAgent",
            CancelNote = () => _language.Say("Request closed (answered on another channel or cancelled).", "Yêu cầu đã đóng (đã trả lời ở nơi khác hoặc đã hủy)."),
            BypassQueue = true,
        };

        var answer = await _escalation.AskAsync(question, cancellationToken).ConfigureAwait(false);
        if (!answer.TimedOut && string.Equals(answer.Choice, approve, StringComparison.Ordinal))
        {
            return OwnerDecision.Approve(Name, "owner (telegram: " + answer.AnsweredBy + ")");
        }

        return answer.TimedOut
            ? OwnerDecision.Deny(Name, answer.AnsweredBy, answer.Reason ?? "no answer in time", isExplicit: false)
            : OwnerDecision.Deny(Name, "owner (telegram: " + answer.AnsweredBy + ")", "denied by the owner");
    }
}
