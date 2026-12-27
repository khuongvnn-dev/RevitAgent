using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Several parameters of one element with the same name: the filled one is read.</summary>
public class NamesakesTests
{
    private const long SheetNumber = -1007401; // SHEET_NUMBER
    private const long ViewerSheetNumber = -1006601; // VIEWER_SHEET_NUMBER: "" on a sheet, and read-only

    [Fact]
    public void TheNumberOfASheet_IsNotTheEmptyOneOfAViewer()
    {
        Assert.Equal(1, Namesakes.Best([(ViewerSheetNumber, string.Empty), (SheetNumber, "A101")]));
        Assert.Equal(0, Namesakes.Best([(SheetNumber, "A101"), (ViewerSheetNumber, string.Empty)]));
        Assert.False(Namesakes.Differ([string.Empty, "A101", null, " "])); // nothing to choose between, so no note
    }

    [Fact]
    public void AFilledOneComesFirst_ThenABuiltInOne_ThenTheLowestId()
    {
        Assert.Equal(1, Namesakes.Best([(-1010106, null), (901, "from the project")]));
        Assert.Equal(1, Namesakes.Best([(901, "from the project"), (-1010106, "built in")]));
        Assert.Equal(2, Namesakes.Best([(902, 1.5), (903, 2.5), (901, 0)])); // 0 is a value
        Assert.Equal(0, Namesakes.Best([(-1010106, null), (901, null)]));
        Assert.Equal(-1, Namesakes.Best([]));
        Assert.True(Namesakes.Differ([1L, 2L]));
        Assert.False(Namesakes.Differ([1L, 1L]));
    }

    [Fact]
    public void ForWriting_TheValuesDoNotCount()
    {
        const long mark = -1001203, shared = 5001;
        (long, object?)[] empty = [(shared, "D-07"), (mark, null)], filled = [(shared, null), (mark, "D-08")]; // two doors of one call
        Assert.NotEqual(Namesakes.Best(empty), Namesakes.Best(filled)); // read: each one's own filled one
        Assert.Equal(1, Namesakes.ToWrite([(shared, true), (mark, true)])); // written: the built-in one on both
        Assert.Equal(0, Namesakes.ToWrite([(shared, true), (mark, false)])); // unless it cannot be written
        Assert.Equal(1, Namesakes.ToWrite([(ViewerSheetNumber, false), (SheetNumber, true)]));
        Assert.Equal(1, Namesakes.ToWrite([(5002, true), (shared, true)]));
        Assert.Equal(1, Namesakes.ToWrite([(shared, false), (mark, false)]));
        Assert.Equal(-1, Namesakes.ToWrite([]));
    }
}
