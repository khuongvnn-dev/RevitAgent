using System.Globalization;
using System.Text;

namespace RevitAgent.Core.Notify;

/// <summary>A formatted question: the Telegram HTML and the number of characters the owner sees (what Telegram's limits count).</summary>
public sealed record HumanQuestionMessage(string Html, int Length);

/// <summary>
/// The one form every question to the owner has, whoever asks (human_ask, the Shim's ask command, owner approvals, Revit dialogs):
/// title, who asks, text, deadline and what happens without an answer. English, or Vietnamese when the dashboard is Vietnamese.
/// </summary>
public sealed class HumanQuestionForm
{
    // Together with the fixed words these stay under Telegram's 4,096 characters per message.
    public const int MaxTitleChars = 200;
    public const int MaxFromChars = 100;
    public const int MaxTextChars = 3_500;
    public const int MaxOptionChars = 64;

    /// <summary>Telegram's limit for the text under a photo; a longer question goes in its own message after the photo.</summary>
    public const int MaxCaptionChars = 1_024;

    /// <summary>Telegram's limit for the short notice shown when a button is pressed.</summary>
    private const int MaxNoticeChars = 200;

    private readonly bool _vi;

    public HumanQuestionForm(string? culture = null) => _vi = culture?.StartsWith("vi", StringComparison.OrdinalIgnoreCase) == true;

    public string Previous => _vi ? "‹ Trước" : "‹ Previous";

    public string Next => _vi ? "Sau ›" : "Next ›";

    public string Back => _vi ? "‹ Quay lại" : "‹ Go back";

    public string Cancelled => _vi ? "Câu hỏi đã được hủy." : "The question was cancelled.";

    /// <summary>Told once to an owner who types an answer.</summary>
    public string UseTheButtons => _vi ? "Hãy bấm nút dưới câu hỏi: trả lời bằng chữ không được tính." : "Please use the buttons under the question: a typed reply does not count.";

    public string ConfirmQuestion(string choice) => Clip(_vi ? $"Bạn chọn {choice}, đúng không?" : $"You chose {choice}. Is that right?", MaxNoticeChars);

    public string ConfirmYes(string choice) => _vi ? $"✔ Đúng, chọn: {choice}" : $"✔ Yes, choose: {choice}";

    public string Selected(string choice) => _vi ? $"Đã chọn: {choice}" : $"Selected: {choice}";

    public string SelectedNotice(string choice) => Clip(Selected(choice), MaxNoticeChars);

    /// <summary>Told to the owner when no answer was read; <paramref name="unreadable"/> = polling failed, not the owner's silence.</summary>
    public string NotAnswered(string safeOption, bool unreadable)
    {
        var why = unreadable
            ? _vi ? "Không đọc được câu trả lời" : "Could not read your answer"
            : _vi ? "Hết hạn trả lời" : "Timed out";
        return string.IsNullOrEmpty(safeOption)
            ? why + (_vi ? " - không chọn gì" : " - nothing was chosen")
            : why + (_vi ? $" - đã tự chọn: {safeOption}" : $" - safe option chosen: {safeOption}");
    }

    public HumanQuestionMessage Compose(HumanQuestion q, DateTimeOffset deadline, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(q);
        var html = new StringBuilder("❓ <b>");
        var plain = new StringBuilder("❓ ");

        void Add(string text)
        {
            html.Append(Escape(text));
            plain.Append(text);
        }

        // The tool refuses texts over these limits; cutting is the safety net for window titles and dialog texts.
        Add(Clip(string.IsNullOrWhiteSpace(q.Title) ? (_vi ? "Agent cần bạn quyết định" : "The agent needs your decision") : q.Title.Trim(), MaxTitleChars));
        html.Append("</b>");
        if (!string.IsNullOrWhiteSpace(q.From))
        {
            Add((_vi ? "\nTừ: " : "\nFrom: ") + Clip(q.From.Trim(), MaxFromChars));
        }

        Add("\n" + Clip((q.Text ?? string.Empty).Trim(), MaxTextChars));

        var due = deadline.ToLocalTime();
        var today = (now ?? DateTimeOffset.Now).ToLocalTime().Date;
        Add((_vi ? "\nHạn: " : "\nDue: ") + due.ToString(due.Date == today ? "HH:mm" : "HH:mm dd/MM", CultureInfo.InvariantCulture) + ".");
        if (!string.IsNullOrEmpty(q.SafeOption))
        {
            Add((_vi ? " Không trả lời thì chọn: " : " Without an answer: ") + Clip(q.SafeOption, MaxOptionChars));
        }

        return new HumanQuestionMessage(html.ToString(), plain.Length);
    }

    /// <summary>Telegram HTML needs only these three replaced; other characters stay readable in logs and tests.</summary>
    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Clip(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var keep = max - 1;
        if (char.IsHighSurrogate(text[keep - 1]))
        {
            keep--; // never half an emoji
        }

        return text[..keep] + "…";
    }
}
