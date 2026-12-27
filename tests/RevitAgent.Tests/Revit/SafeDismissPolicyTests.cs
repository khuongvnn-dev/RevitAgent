using System.Text;
using RevitAgent.Core.Revit;

namespace RevitAgent.Tests.Revit;

/// <summary>
/// The safe-dismiss decision (pure): dialog model + owned + blocking-operation flags → the button the gateway may press, or null.
/// Cases from the live run on Revit 2024 (2026-11-26): Review Warnings blocked revit_close, the MyAddin update prompt appeared on close.
/// </summary>
public class SafeDismissPolicyTests
{
    private const string AddinTitle = "MyAddin.App - MyProject";

    private static DialogButton B(string text, bool enabled = true, string? id = null) => new() { Text = text, Enabled = enabled, Id = id };

    private static DialogDetails D(string[] texts, params DialogButton[] buttons) => new() { Texts = texts, Buttons = buttons };

    /// <summary>The add-in's update TaskDialog: command links "Cập nhật" (update) and "Để sau" (later, CommandLink_1002).</summary>
    private static DialogDetails AddinDialog() => new()
    {
        IsTaskDialog = true,
        Source = "win32+uia",
        Texts = new[] { "Đã có phiên bản mới của MyProject", "Phiên bản hiện tại 1.2.0.0, phiên bản mới 1.2.0.1. Bạn có muốn cập nhật không?" },
        Buttons = new[]
        {
            B("Cập nhật", id: "CommandLink_1001") with { Kind = DialogButtonKind.TaskDialog, NumericId = 1001 },
            B("Để sau", id: "CommandLink_1002") with { Kind = DialogButtonKind.TaskDialog, NumericId = 1002 },
        },
    };

    /// <summary>Manage &gt; Review Warnings: "Delete Checked..." is disabled until a warning is checked.</summary>
    private static DialogDetails ReviewWarnings(bool deleteEnabled = false) => D(
        new[] { "Highlighted walls overlap. One of them may be ignored when Revit finds room boundaries." },
        B("Show"), B("More Info"), B("Delete Checked...", enabled: deleteEnabled), B("Expand"), B("Export..."), B("Close"));

    private static DialogButton? Pick(string title, DialogDetails details, bool owned = true, bool blocking = true, bool allowCancel = true) =>
        SafeDismissPolicy.Pick(title, details, owned, blocking, allowCancel);

    /// <summary>What somebody typed does not lock the window for an answer the agent asks for. The gateway itself still leaves it alone.</summary>
    [Fact]
    public void ForbiddenWordInATypedText_StopsOnlyTheAutomaticAnswer()
    {
        static DialogDetails Form(string typed) => D(new[] { "Note:", typed }, B("Close")) with { Typed = new[] { typed } };

        Assert.False(DialogSafety.ClassifyDialog("Edit Text", Form("Delete the old pipe")).IsForbidden);
        Assert.Null(Pick("Edit Text", Form("Delete the old pipe")));
        Assert.Equal("Close", Pick("Edit Text", Form("Mount the new pipe"))?.Text);
        Assert.True(DialogSafety.ClassifyDialog("Edit Text", D(new[] { "Delete the old pipe" }, B("Close"))).IsForbidden); // the dialog says it itself
    }

    [Fact]
    public void MyAddinUpdatePrompt_PressesDeSau()
    {
        var picked = Pick(AddinTitle, AddinDialog());
        Assert.Equal("Để sau", picked?.Text);
        Assert.Equal("CommandLink_1002", picked?.Id);
    }

    [Fact]
    public void MyAddinUpdatePrompt_DuringClose_StillPressesDeSau() =>
        Assert.Equal("Để sau", Pick(AddinTitle, AddinDialog(), allowCancel: false)?.Text);

    [Fact]
    public void ReviewWarnings_WithDisabledDeleteChecked_PressesClose() =>
        Assert.Equal("Close", Pick("Warnings", ReviewWarnings())?.Text);

    [Fact]
    public void ReviewWarnings_WithDeleteCheckedEnabled_PressesNothing() =>
        Assert.Null(Pick("Warnings", ReviewWarnings(deleteEnabled: true)));

    /// <summary>Texts and buttons as read from Revit 2024. The other buttons save the project or open the reminder settings.</summary>
    [Fact]
    public void SaveReminder_PressesCancel()
    {
        var dialog = D(
            new[] { "You have not saved your project recently.  What do you want to do?" },
            B("Save the project", id: "CommandLink_1001"),
            B("Save the project and set reminder intervals", id: "CommandLink_1002"),
            B("Do not save and set reminder intervals", id: "CommandLink_1003"),
            B("Cancel", id: "CommandButton_2")) with { IsTaskDialog = true };
        Assert.Equal("CommandButton_2", Pick("Project Not Saved Recently", dialog)?.Id);
        Assert.Null(Pick("Project Not Saved Recently", dialog, owned: false));
    }

    [Theory]
    [InlineData("Project Not Saved Recently", true)]
    [InlineData("Save File", false)]
    [InlineData("Project Not Saved", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheSaveReminder_IsDismissedForEveryTool(string? title, bool expected) => Assert.Equal(expected, SafeDismissPolicy.IsSaveReminder(title));

    [Fact]
    public void OkOnly_PressesNothing() => Assert.Null(Pick("Autodesk Revit 2024", D(new[] { "Something happened." }, B("OK"))));

    [Fact]
    public void NotLaunchedByTheGateway_PressesNothing()
    {
        Assert.Null(Pick(AddinTitle, AddinDialog(), owned: false));
        Assert.Null(Pick("Warnings", ReviewWarnings(), owned: false));
    }

    [Fact]
    public void NoGatewayOperationBlocked_PressesNothing() => Assert.Null(Pick(AddinTitle, AddinDialog(), blocking: false));

    [Fact]
    public void SecurityDialog_PressesNothing()
    {
        Assert.Null(Pick("Security - Unsigned Add-In", D(new[] { "The publisher of this add-in could not be verified." }, B("Always Load"), B("Load Once"), B("Do Not Load"), B("Cancel"))));
        Assert.Null(Pick("Revit", D(new[] { "This file is digitally signed by an unknown publisher." }, B("Close"))));
    }

    [Theory]
    [InlineData("Autodesk Licensing", "Your license expires in 3 days.")]
    [InlineData("Sign In", "Please sign in to Autodesk.")]
    [InlineData("File Recovery", "Revit found backup files.")]
    [InlineData("Revit", "Overwrite the existing file?")]
    [InlineData("Revit", "Replace the existing family?")]
    [InlineData("Autodesk Revit 2024", "Do you want to save changes to Project1.rvt?")] // save prompts as today
    public void ForbiddenCategories_PressNothing(string title, string text) =>
        Assert.Null(Pick(title, D(new[] { text }, B("OK"), B("Cancel"), B("Close"), B("Later"))));

    [Theory]
    [InlineData("This will delete 3 elements.")]
    [InlineData("Bạn có muốn xóa phần tử?")]
    [InlineData("Unsaved changes will be lost.")]
    [InlineData("Discard the local changes?")]
    [InlineData("The elements will be removed from the group.")]
    [InlineData("Erase the cache now?")]
    [InlineData("Purge unused families?")]
    [InlineData("Uninstall the old version first?")]
    [InlineData("Bạn sẽ mất dữ liệu chưa lưu.")]
    [InlineData("Gỡ bỏ phiên bản cũ?")]
    public void DestructiveMessageText_IsNeverAutoDismissed(string text) =>
        Assert.Null(Pick("MyAddin.App", D(new[] { text }, B("Close"), B("Cancel"), B("Later"))));

    [Theory]
    [InlineData("Discard")]
    [InlineData("Remove all")]
    [InlineData("Delete")]
    public void EnabledDestructiveButton_PressesNothing(string label) =>
        Assert.Null(Pick("MyAddin.App", D(new[] { "A new version is available." }, B(label), B("Later"))));

    [Fact]
    public void DisabledDestructiveButton_DoesNotBlockTheDismiss() =>
        Assert.Equal("Later", Pick("MyAddin.App", D(new[] { "A new version is available." }, B("Remove old version", enabled: false), B("Later")))?.Text);

    [Theory]
    [InlineData("OK")]
    [InlineData("Yes")]
    [InlineData("No")]
    [InlineData("Apply")]
    [InlineData("Update")]
    [InlineData("Cập nhật")]
    [InlineData("Continue")]
    [InlineData("Ignore")]
    [InlineData("Retry")]
    public void OtherLabels_AreNeverPressed(string label) =>
        Assert.Null(Pick("MyAddin.App", D(new[] { "A new version is available." }, B(label))));

    [Theory]
    [InlineData("Later")]
    [InlineData("Remind me later")]
    [InlineData("Remind Me Later...")]
    [InlineData("Not now")]
    [InlineData("Không phải bây giờ")]
    [InlineData("Để sau")]
    [InlineData("Close")]
    [InlineData("&Close")]
    [InlineData("Đóng")]
    [InlineData("Cancel")]
    [InlineData("Hủy")]
    [InlineData("Huỷ")]
    public void SafeDismissLabels_ArePressed(string label) =>
        Assert.Equal(label, Pick("MyAddin.App", D(new[] { "A new version is available." }, B("Update"), B(label)))?.Text);

    [Fact]
    public void DecomposedVietnamese_IsNormalized()
    {
        var label = "Để sau".Normalize(NormalizationForm.FormD);
        Assert.Equal(label, Pick(AddinTitle, D(new[] { "Có bản mới." }, B("Cập nhật"), B(label)))?.Text);
    }

    [Fact]
    public void CommandLinkWithNoteLine_MatchesOnItsFirstLine() =>
        Assert.Equal("CommandLink_1002", Pick(AddinTitle, D(new[] { "Có bản mới." }, B("Cập nhật", id: "CommandLink_1001"), B("Để sau\nNhắc lại vào lần mở Revit sau", id: "CommandLink_1002")))?.Id);

    [Theory]
    [InlineData("Later|Close|Cancel", "Later")]       // postpone first
    [InlineData("Close|Cancel", "Close")]
    [InlineData("OK|Cancel", "Cancel")]
    [InlineData("Close|Close", null)]                 // ambiguous: fail closed
    [InlineData("Later|Not now", null)]
    public void Tiers_PostponeThenCloseThenCancel(string labels, string? expected) =>
        Assert.Equal(expected, Pick("Add-in", D(new[] { "Information." }, labels.Split('|').Select(l => B(l)).ToArray()))?.Text);

    [Fact]
    public void WithoutCancel_RevitCloseNeverPressesCancel()
    {
        Assert.Null(Pick("Add-in", D(new[] { "Synchronize before closing?" }, B("Yes"), B("No"), B("Cancel")), allowCancel: false));
        Assert.Equal("Close", Pick("Add-in", D(new[] { "Information." }, B("Close"), B("Cancel")), allowCancel: false)?.Text);
    }

    /// <summary>What the gateway read from Revit's warnings window while it opened a model with 39 warnings (Revit 2024, 2026-12-23).</summary>
    private static DialogDetails OpeningWarnings(bool ok = true, params DialogButton[] more) => D(
        new[] { "Space is not in a properly enclosed region\n1 of 39" },
        new[]
        {
            B("OK", ok, "1"), B("Cancel", id: "3"), B(">>", id: "2218"), B("<<", enabled: false, id: "2219"),
            B("Show", enabled: false, id: "2178"), B("More Info", enabled: false, id: "2172"), B("Expand >>", id: "2185"),
        }.Concat(more).ToArray());

    /// <summary>Cancel on this window cancels the open ("Opening was canceled"): 4 of 4 opens failed that way before the fix.</summary>
    [Fact]
    public void OpeningWarnings_DuringDocOpen_PressesOk() =>
        Assert.Equal("1", SafeDismissPolicy.Pick("Autodesk Revit 2024", OpeningWarnings(), owned: true, blocksGatewayOperation: true, opensDocument: true)?.Id);

    [Fact]
    public void OpeningWarnings_OkIsPressedForDocOpenOnly_AndOnlyInAnOwnedRevit()
    {
        Assert.NotEqual("OK", Pick("Autodesk Revit 2024", OpeningWarnings())?.Text);
        Assert.Null(SafeDismissPolicy.Pick("Autodesk Revit 2024", OpeningWarnings(), owned: false, blocksGatewayOperation: true, opensDocument: true));
    }

    [Fact]
    public void OpeningErrors_NeverPressOk()
    {
        DialogButton? Open(DialogDetails d) => SafeDismissPolicy.Pick("Autodesk Revit 2024", d, owned: true, blocksGatewayOperation: true, opensDocument: true);
        Assert.NotEqual("OK", Open(OpeningWarnings(ok: false))?.Text);
        Assert.NotEqual("OK", Open(OpeningWarnings(more: B("Unjoin Elements")))?.Text);
        Assert.Null(Open(OpeningWarnings(more: B("Delete Element(s)"))));
    }

    /// <summary>The window that held up the reading of a family for 80 s (Revit 2024): OK keeps the constraints, the third button changes the family.</summary>
    private static DialogDetails UnstableConstraints(string text = "Constraints between geometry in the family can behave unpredictably on parameter modification.  To make the family reliable, constrain geometry to levels, reference planes, or reference lines.", params DialogButton[] more) =>
        D(new[] { text }, [B("OK"), B("Cancel"), B("Remove Constraints"), .. more]);

    private static DialogButton? PickReading(DialogDetails details, bool readsFamily = true, bool owned = true) =>
        SafeDismissPolicy.Pick("Autodesk Revit 2024", details, owned, blocksGatewayOperation: true, opensDocument: true, readsFamily: readsFamily);

    [Fact]
    public void WarningAboutConstraints_WhileAFamilyIsRead_GetsOk_NeverRemoveConstraints()
    {
        Assert.Equal("OK", PickReading(UnstableConstraints())?.Text);
        Assert.Equal("OK", PickReading(UnstableConstraints("Constraints between geometry in the family can behave unpredictably on parameter modification.\n1 of 3", B("Show"), B("More Info"), B("Expand >>"), B("<<")))?.Text);
        Assert.Null(PickReading(UnstableConstraints() with { Buttons = [B("OK", enabled: false), B("Cancel"), B("Remove Constraints")] }));
    }

    [Fact]
    public void WarningAboutConstraints_InAnyOtherCase_IsLeftToTheUser()
    {
        Assert.Null(PickReading(UnstableConstraints(), readsFamily: false)); // doc_open: the document stays open, so its user decides
        Assert.Null(PickReading(UnstableConstraints(), owned: false));
        Assert.Null(PickReading(UnstableConstraints(more: B("Delete Element(s)"))));
        Assert.Null(PickReading(UnstableConstraints("The constraints of 3 dimensions will be removed.")));
        Assert.Null(PickReading(UnstableConstraints() with { IsTaskDialog = true }));
        Assert.Null(PickReading(UnstableConstraints() with { Complete = false }));
    }

    [Fact]
    public void OtherDialogs_DuringDocOpen_NeverPressOk() =>
        Assert.Equal("Cancel", SafeDismissPolicy.Pick("Add-in", D(new[] { "Information." }, B("OK"), B("Cancel")), owned: true, blocksGatewayOperation: true, opensDocument: true)?.Text);

    [Fact]
    public void DisabledSafeButton_IsNotPressed() =>
        Assert.Null(Pick("Add-in", D(new[] { "Information." }, B("OK"), B("Close", enabled: false))));

    [Fact]
    public void IncompleteOrUnreadDialog_PressesNothing()
    {
        Assert.Null(SafeDismissPolicy.Pick("Warnings", null, owned: true, blocksGatewayOperation: true));
        Assert.Null(Pick("Warnings", ReviewWarnings() with { Complete = false }));
        Assert.Null(Pick("Warnings", new DialogDetails { Source = "title_only", Complete = false }));
    }

    [Fact]
    public void ProgressDialog_PressesNothing() =>
        Assert.Null(Pick("Loading links", D(new[] { "Loading linked models..." }, B("Cancel")) with { HasProgressBar = true }));

    [Fact]
    public void Labels_AreTheApprovedSet_Only()
    {
        Assert.Equal(
            new[] { "later", "để sau", "de sau", "remind me later", "not now", "không phải bây giờ", "khong phai bay gio", "close", "đóng", "dong", "cancel", "hủy", "huỷ", "huy" },
            SafeDismissPolicy.Labels);
    }
}
