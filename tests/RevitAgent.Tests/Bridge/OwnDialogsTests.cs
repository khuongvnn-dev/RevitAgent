using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Which dialogs of Revit the Bridge answers while a transaction of its own runs. The event itself needs a live Revit.</summary>
public class OwnDialogsTests
{
    private const string LevelRename = "TaskDialog_Confirm_Level_Rename";
    private const string OpenFailed = "Failed to open document.";

    /// <summary>Stands in for DialogBoxShowingEventArgs.OverrideResult: notes the results it is given and accepts <paramref name="accepted"/>.</summary>
    private static (string? Button, List<int> Results) Show(string? id, string? message, params int[] accepted)
    {
        var results = new List<int>();
        var button = OwnDialogs.Answer(id, message, r =>
        {
            results.Add(r);
            return accepted.Contains(r);
        });
        return (button, results);
    }

    [Theory]
    [InlineData(LevelRename, "Would you like to rename corresponding views?", "views of the renamed level")]
    [InlineData(LevelRename, "Sollen die entsprechenden Ansichten umbenannt werden?", "views of the renamed level")] // by id: the language does not matter
    [InlineData(LevelRename, null, "views of the renamed level")]
    [InlineData("TaskDialog_Confirm_Plan_View_Rename", "Would you like to rename corresponding level and views?", "the level and the other views")]
    public void RenameQuestion_IsAnsweredNo_AndTheResultSaysSo(string id, string? message, string note)
    {
        using var transaction = new OwnDialogs();

        var (button, results) = Show(id, message, 6, 7);

        Assert.Equal("No", button);
        Assert.Equal(new[] { 7 }, results);
        var said = Assert.Single(OwnDialogs.TakeNotes());
        Assert.Contains(note, said);
        Assert.Contains("answered No", said);
    }

    [Theory]
    [InlineData(OpenFailed)]
    [InlineData("  Failed to open document.\r\n")]
    [InlineData("Dokument nelze otevřít.")]
    [InlineData("Fehler beim Öffnen des Dokuments.")]
    [InlineData("Error al abrir el documento.")]
    [InlineData("L'ouverture du document a échoué.")]
    [InlineData("Impossibile aprire il documento.")]
    [InlineData("ドキュメントを開くことに失敗しました。")]
    [InlineData("문서를 여는 데 실패했습니다.")]
    [InlineData("Otworzenie dokumentu nie powiodło się.")]
    [InlineData("Falha ao abrir documento.")]
    [InlineData("Не удалось открыть документ.")]
    [InlineData("打开文档失败。")]
    [InlineData("無法開啟文件。")]
    public void MessageThatAFileCannotBeOpened_IsClosed_AndItsTextIsKept(string message)
    {
        using var transaction = new OwnDialogs();
        foreach (var id in new[] { null, string.Empty, " " })
        {
            var (button, results) = Show(id, message, 8);
            Assert.Equal("Close", button);
            Assert.Equal(new[] { 8 }, results);
            Assert.Equal("Revit said: " + message.Trim(), Assert.Single(OwnDialogs.TakeNotes()));
        }
    }

    [Fact]
    public void MessageAboutADamagedFile_IsKnownByItsId_AndItsTextIsKept()
    {
        using var transaction = new OwnDialogs();
        var (button, results) = Show("TaskDialog_Revit_File_Unknown_Error", "An unknown error occurred while accessing Door.rfa.", 8);
        Assert.Equal("Close", button);
        Assert.Equal(new[] { 8 }, results);
        Assert.Equal("Revit said: An unknown error occurred while accessing Door.rfa.", Assert.Single(OwnDialogs.TakeNotes()));
    }

    [Fact]
    public void ClassicMessageBox_ThatKnowsNoClose_GetsItsOnlyButton()
    {
        using var transaction = new OwnDialogs();
        var (button, results) = Show(string.Empty, OpenFailed, 1);
        Assert.Equal("OK", button);
        Assert.Equal(new[] { 8, 1 }, results);
        Assert.Single(OwnDialogs.TakeNotes());
    }

    [Theory]
    [InlineData("TaskDialog_Save_File", "Do you want to save changes to Project1.rvt?")]
    [InlineData("TaskDialog_Unsigned_Addin", OpenFailed)] // an id wins: the text of a dialog with another id says nothing
    [InlineData("TaskDialog_Confirm_Level_Rename_2", "Would you like to rename corresponding views?")]
    [InlineData("taskdialog_confirm_level_rename", null)]
    [InlineData("Dialog_Revit_DocWarnDialog", null)]
    [InlineData("", "Would you like to rename corresponding views?")] // the question is known by its id only
    [InlineData("", "Failed to open document. Delete it?")]
    [InlineData("", "failed to open document.")]
    [InlineData("", "Failed to save document.")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void AnyOtherDialog_IsShown(string? id, string? message)
    {
        using var transaction = new OwnDialogs();
        var (button, results) = Show(id, message, 1, 2, 6, 7, 8);
        Assert.Null(button);
        Assert.Empty(results);
        Assert.Empty(OwnDialogs.TakeNotes());
    }

    [Theory]
    [InlineData(LevelRename, "Would you like to rename corresponding views?")]
    [InlineData("", OpenFailed)]
    public void OutsideATransactionOfTheBridge_NothingIsAnswered(string id, string message)
    {
        void IsShown()
        {
            var (button, results) = Show(id, message, 1, 7, 8);
            Assert.Null(button);
            Assert.Empty(results);
            Assert.Empty(OwnDialogs.TakeNotes());
        }

        IsShown();
        using (new OwnDialogs())
        {
            Assert.NotNull(Show(id, message, 1, 7, 8).Button);
            Exception? failure = null;
            var other = new Thread(() => failure = Record.Exception(IsShown)); // the transaction belongs to the thread that runs it
            other.Start();
            other.Join();
            Assert.Null(failure);
        }

        IsShown(); // and what was answered inside is gone with it
    }

    [Fact]
    public void SaveReminder_IsCancelled_WhileACallRuns_AlsoWithoutATransaction()
    {
        static (string? Button, List<int> Results) ShowDuring(bool call, string id)
        {
            var results = new List<int>();
            return (OwnDialogs.Answer(id, null, r => { results.Add(r); return true; }, call), results);
        }

        var (button, results) = ShowDuring(call: true, OwnDialogs.SaveReminder);
        Assert.Equal("Cancel", button);
        Assert.Equal(new[] { 2 }, results); // no other button: they save, or open the next dialog
        Assert.Null(ShowDuring(call: false, OwnDialogs.SaveReminder).Button); // the user works alone: it is his reminder
        Assert.Empty(ShowDuring(call: true, LevelRename).Results); // the others still need a transaction
        Assert.Empty(ShowDuring(call: true, "TaskDialog_Save_File").Results);
    }

    [Fact]
    public void AResultThatRevitRefuses_LeavesTheDialogOpen_AndIsNotReported()
    {
        using var transaction = new OwnDialogs();
        Assert.Null(Show(LevelRename, null).Button);
        Assert.Null(Show(null, OpenFailed).Button);
        Assert.Empty(OwnDialogs.TakeNotes());
    }

    [Fact]
    public void Notes_AreTakenOnce_TheSameOneIsNotRepeated_AndATransactionInsideKeepsItsOwn()
    {
        using var outer = new OwnDialogs();
        Show(LevelRename, null, 7);
        Show(LevelRename, null, 7); // a second level of the same call
        Assert.Single(OwnDialogs.TakeNotes());
        Assert.Empty(OwnDialogs.TakeNotes());

        Show(LevelRename, null, 7);
        using (new OwnDialogs())
        {
            Assert.Empty(OwnDialogs.TakeNotes());
            Show(null, OpenFailed, 8);
        }

        Assert.Contains("renamed level", Assert.Single(OwnDialogs.TakeNotes()));
        Assert.Equal("No", Show(LevelRename, null, 7).Button); // still running
    }
}
