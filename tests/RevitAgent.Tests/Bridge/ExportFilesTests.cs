using System.IO;
using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Which file of an earlier export a new one may share: only one with the same bytes, everything else is somebody's file.</summary>
public sealed class ExportFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("revitagent-export-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Make(string name, params byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void ThePictureOfAnEarlierExport_IsTheSame_AndStaysAsItIs()
    {
        var bytes = Enumerable.Range(0, 100_000).Select(i => (byte)(i * 7)).ToArray();
        var made = Make("new.png", bytes);
        var target = Make("Logo-1.png", bytes);
        var time = File.GetLastWriteTimeUtc(target);

        Assert.True(ExportFiles.IsSame(made, target));
        Assert.Equal(time, File.GetLastWriteTimeUtc(target));
        Assert.True(ExportFiles.IsSame(Make("empty1"), Make("empty2")));
    }

    /// <summary>Seen live on 2026-12-25: the picture of a sheet with a long name was made and then not found, because its path had more than 259 characters.</summary>
    [Fact]
    public void AFileWithAVeryLongPath_IsMoved_AndNothingIsReplaced()
    {
        var made = Make("view - Sheet - " + new string('x', 230) + ".png", 1, 2, 3);
        Assert.True(made.Length > ExportFiles.LongestPath);
        var target = Path.Combine(_dir, "picture.png");

        ExportFiles.Move(made, target);

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
        Assert.False(File.Exists(made));
        var other = Make("other.png", 9);
        var error = Assert.Throws<IOException>(() => ExportFiles.Move(other, target));
        Assert.Contains("picture.png", error.Message);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
        Assert.True(File.Exists(other));
        Assert.Throws<IOException>(() => ExportFiles.Move(Path.Combine(_dir, "none.png"), Path.Combine(_dir, "new.png")));
    }

    [Theory]
    [InlineData(60, 100)] // room enough: as long as wished
    [InlineData(146, 73)] // a run folder in the user's profile, for a model with a long name
    [InlineData(219, 0)]
    public void NamesAreShorterInADeepFolder(int folder, int expected) =>
        Assert.Equal(expected, ExportFiles.NameLength(new string('f', folder), 100));

    [Theory]
    [InlineData(null, "A101 - Ground floor", 40, "A101 - Ground floor")]
    [InlineData("Tender", "A101 - Ground floor", 40, "Tender - A101 - Ground floor")]
    [InlineData("Tender of the north building", "A101 - Ground floor", 30, "Tender o - A101 - Ground floor")] // the title stays whole
    [InlineData("Tender", "A101 - Ground floor", 22, "A101 - Ground floor")] // no room for the name
    [InlineData("Tender", "A101 - Ground floor", 9, "A101 - Gr")]
    [InlineData("a/b", "A:1 - {3D}", 40, "a_b - A_1 - _3D_")]
    public void LongNames_AreCutBeforeTheTitleOfTheSheet(string? name, string title, int length, string expected) =>
        Assert.Equal(expected, ExportFiles.FileName(name, title, length));

    [Fact]
    public void AnotherContent_IsNotTheSame()
    {
        var made = Make("new.png", 1, 2, 3);
        Assert.False(ExportFiles.IsSame(made, Make("last.png", 1, 2, 4)));
        Assert.False(ExportFiles.IsSame(made, Make("first.png", 9, 2, 3)));
        Assert.False(ExportFiles.IsSame(made, Make("shorter.png", 1, 2)));
        Assert.False(ExportFiles.IsSame(made, Make("longer.png", 1, 2, 3, 4)));
        Assert.False(ExportFiles.IsSame(made, Make("empty.png")));
    }

    [Fact]
    public void MissingOrLocked_IsNotTheSame()
    {
        var made = Make("new.png", 1);
        Assert.False(ExportFiles.IsSame(made, Path.Combine(_dir, "none.png")));
        var locked = Make("locked.png", 1);
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(ExportFiles.IsSame(made, locked)); // the export then refuses instead of failing half way
        }

        Assert.True(ExportFiles.IsSame(made, locked));
    }
}
