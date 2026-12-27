using System.Text;
using System.Text.RegularExpressions;

namespace RevitAgent.Core.Revit;

/// <summary>
/// Decides whether the gateway itself may press a "safe dismiss" button on a dialog that blocks one of its own operations.
/// Pure (no window is touched here); <see cref="RevitReadiness.TrySafeDismiss"/> acts on the decision. ALL of these must hold,
/// otherwise nothing is pressed and the dialog keeps today's handling (MODAL_BLOCKED; forbidden ones: refusal / Telegram escalation):
/// <list type="number">
/// <item>The Revit was launched by this gateway (<see cref="LaunchedProcessRegistry.IsOwned"/>).</item>
/// <item>The dialog blocks a gateway operation in progress: revit_close, the doc_open dialog watch, or the readiness wait of
/// revit_launch / revit_wait_ready.</item>
/// <item>The dialog was read completely, shows no progress bar, and its title, texts and ENABLED buttons carry no forbidden meaning
/// (<see cref="DialogSafety.ClassifyDialog"/>, save prompts included) and no destructive one (discard, remove, erase, lose, ...).</item>
/// <item>An enabled button has a safe-dismiss label (exact, first line): Later / Để sau / Remind me later / Not now /
/// Không phải bây giờ, then Close / Đóng, then Cancel / Hủy / Huỷ. The first tier with a hit wins; two hits in one tier
/// are ambiguous and press nothing.</item>
/// </list>
/// OK, Yes, No, Apply, Update / Cập nhật and every other label are never pressed, with two exceptions: while doc_open waits,
/// Revit's own warnings window (<see cref="WarningsWindowOk"/>) gets OK, because its Cancel cancels the open; and while a family is only
/// read, so does a known warning about it (<see cref="FamilyWarningOk"/>).
/// </summary>
public static class SafeDismissPolicy
{
    private static readonly string[][] Tiers =
    {
        new[] { "later", "để sau", "de sau", "remind me later", "not now", "không phải bây giờ", "khong phai bay gio" },
        new[] { "close", "đóng", "dong" },
        new[] { "cancel", "hủy", "huỷ", "huy" },
    };

    private const int CancelTier = 2;

    /// <summary>
    /// Warnings about a family that have a button of their own to change it, as they begin (English Revit). The Bridge dismisses them before a window
    /// opens; this is for one that opens all the same.
    /// </summary>
    private static readonly string[] FamilyWarnings =
    {
        "Constraints between geometry in the family can behave unpredictably on parameter modification.",
        "A dimension labeled by a parameter is being deleted, but the elements will still be constrained.",
        "A dimension that has EQ constraints is being deleted, but the elements will still be constrained.",
        "A dimension that has lock constraints is being deleted, but the elements will still be constrained.",
    };

    /// <summary>What these buttons change is never wanted; that they are there does not keep OK from being pressed.</summary>
    private static readonly string[] ConstraintButtons = { "remove constraints", "unconstrain" };

    /// <summary>Destructive meaning beyond the forbidden categories of <see cref="DialogSafety"/> (which already has delete / overwrite / replace).</summary>
    private static readonly Regex Destructive = new(
        @"\bdiscard|\bremov|\berase|\bpurge|\buninstall|\blose\b|\blost\b|\bloss\b|\bgỡ\s+bỏ|\bgo\s+bo\b|\bloại\s+bỏ|\bloai\s+bo\b|" +
        @"\bmất\s+(dữ\s+liệu|các\s+thay\s+đổi|thay\s+đổi)|\bmat\s+(du\s+lieu|cac\s+thay\s+doi|thay\s+doi)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    /// <summary>Every safe-dismiss label, in tier order (documentation and tests).</summary>
    public static IReadOnlyList<string> Labels { get; } = Tiers.SelectMany(t => t).ToArray();

    /// <summary>
    /// Revit's reminder that a document was not saved for a while (English Revit). It can open just after a call has ended, and then any later
    /// call to the Bridge finds it in its way; the Bridge itself answers it, by its id, only while it is about to open.
    /// </summary>
    public static bool IsSaveReminder(string? title) => string.Equals(title?.Trim(), "Project Not Saved Recently", StringComparison.OrdinalIgnoreCase);

    /// <summary>The button the gateway may press, or null when any condition fails.</summary>
    /// <param name="title">Window title of the dialog.</param>
    /// <param name="details">What was read from the dialog (texts, buttons with their enabled state).</param>
    /// <param name="owned">The Revit was launched by this gateway.</param>
    /// <param name="blocksGatewayOperation">The dialog blocks a gateway operation in progress (revit_close, doc_open, revit_launch, revit_wait_ready).</param>
    /// <param name="allowCancel">False skips the Cancel tier (revit_close: Cancel on a closing question cancels the close).</param>
    /// <param name="opensDocument">The blocked operation is doc_open: Revit's own warnings window gets OK instead of Cancel.</param>
    /// <param name="readsFamily">The blocked operation is family_read, which closes everything it opened without saving: a known warning about a family gets OK.</param>
    public static DialogButton? Pick(
        string? title, DialogDetails? details, bool owned, bool blocksGatewayOperation, bool allowCancel = true, bool opensDocument = false, bool readsFamily = false)
    {
        if (!owned || !blocksGatewayOperation || details is not { Complete: true } || details.HasProgressBar || details.Buttons.Count == 0)
        {
            return null;
        }

        if (DialogSafety.ClassifyDialog(title, details, typedTextCounts: true).IsForbidden)
        {
            return null;
        }

        if (readsFamily && FamilyWarningOk(details) is { } keep)
        {
            return keep;
        }

        var enabled = details.Buttons.Where(b => b.Enabled).ToList();
        var everything = string.Join("\n", new[] { title ?? string.Empty }.Concat(details.Texts).Concat(enabled.Select(b => Win32Windows.StripMnemonic(b.Text))));
        if (IsDestructive(everything))
        {
            return null;
        }

        if (opensDocument && WarningsWindowOk(details) is { } ok)
        {
            return ok;
        }

        for (var tier = 0; tier < Tiers.Length; tier++)
        {
            if (tier == CancelTier && !allowCancel)
            {
                continue;
            }

            var hits = enabled.Where(b => Tiers[tier].Contains(Label(b.Text))).ToList();
            if (hits.Count == 1)
            {
                return hits[0];
            }

            if (hits.Count > 1)
            {
                return null; // ambiguous: fail closed
            }
        }

        return null;
    }

    /// <summary>
    /// The OK button of Revit's own failure window when that window holds warnings only, else null. Revit lists there what it
    /// found while opening a model ("1 of 39"): OK keeps the warnings and finishes the open, Cancel cancels the open (seen live
    /// on Revit 2024). Recognised by its Show / More Info / Expand buttons. An unresolved error disables OK or adds a button that
    /// resolves it (Delete Element(s), Unjoin Elements, ...), so any other enabled button means: not this case.
    /// </summary>
    private static DialogButton? WarningsWindowOk(DialogDetails details)
    {
        var labels = details.Buttons.Select(b => Label(b.Text)).ToList();
        if (details.IsTaskDialog || !labels.Contains("show") || !labels.Contains("more info") || !labels.Any(Expands))
        {
            return null;
        }

        return OkAmong(details, []);
    }

    /// <summary>
    /// The OK button of a warning about a family that Revit is known to raise while it is read, else null. OK leaves the family as it is. Any button
    /// besides those of Revit's failure window and the one that takes constraints away means: not this case.
    /// </summary>
    private static DialogButton? FamilyWarningOk(DialogDetails details) =>
        !details.IsTaskDialog && details.Texts.Any(t => FamilyWarnings.Any(w => t.Trim().StartsWith(w, StringComparison.Ordinal))) ? OkAmong(details, ConstraintButtons) : null;

    private static bool Expands(string label) => label.Contains("expand", StringComparison.Ordinal) || label.Contains("collapse", StringComparison.Ordinal);

    /// <summary>The one OK that can be pressed, when every other enabled button belongs to Revit's failure window or is one of <paramref name="also"/>.</summary>
    private static DialogButton? OkAmong(DialogDetails details, string[] also)
    {
        var enabled = details.Buttons.Where(b => b.Enabled).ToList();
        var onlyKnown = enabled.Select(b => Label(b.Text)).All(l => l is "ok" or "cancel" or "show" or "more info" || Expands(l) || !l.Any(char.IsLetter) || also.Contains(l));
        var ok = enabled.Where(b => Label(b.Text) == "ok").ToList();
        return onlyKnown && ok.Count == 1 ? ok[0] : null;
    }

    /// <summary>Normalized first line of a label (a command link's note line is ignored for matching; it is still scanned above).</summary>
    private static string Label(string? text) => SafeButtonPolicy.Normalize((text ?? string.Empty).Split('\n')[0]);

    private static bool IsDestructive(string text)
    {
        try
        {
            return Destructive.IsMatch(text.Normalize(NormalizationForm.FormC).Replace(' ', ' '));
        }
        catch (RegexMatchTimeoutException)
        {
            return true; // fail closed
        }
    }
}
