using System.IO;
using RevitAgent.Core.Revit;

namespace RevitAgent.Tests.Revit;

public class RevitListStoreTests
{
    private static RevitListStore New(out string dir, int? year = 2027)
    {
        dir = TestGateway.NewTempDir("revitlist_");
        return new RevitListStore(Path.Combine(dir, "config", "revit-list.json"), _ => year);
    }

    private static string Exe(string dir, string name = "Revit.exe")
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "stub");
        return path;
    }

    [Fact]
    public void HideAndShow_SurviveARestart()
    {
        var store = New(out _);
        Assert.Empty(store.Load().Hidden);
        store.Hide(2022);
        store.Hide(2027);
        store.Hide(2022);
        Assert.Equal(new[] { 2022, 2027 }, new RevitListStore(store.FilePath).Load().Hidden);
        store.Show(2022);
        Assert.Equal(new[] { 2027 }, store.Load().Hidden);
    }

    [Fact]
    public void AddExecutable_KeepsThePathOnce_AndPutsTheReleaseBackOnTheList()
    {
        var store = New(out var dir);
        var exe = Exe(dir);
        store.Hide(2027);
        Assert.Equal(2027, store.AddExecutable(exe));
        Assert.Equal(2027, store.AddExecutable(exe.ToUpperInvariant().Replace("REVIT.EXE", "revit.exe")));
        Assert.Single(store.Load().Executables);
        Assert.Empty(store.Load().Hidden);
    }

    [Theory]
    [InlineData("Setup.exe", 2027)]
    [InlineData("Revit.exe", null)] // no version in the file
    [InlineData("Revit.exe", 1999)]
    public void AddExecutable_RefusesWhatIsNotRevit(string name, int? year)
    {
        var store = New(out var dir, year);
        Assert.Null(store.AddExecutable(Exe(dir, name)));
        Assert.Null(store.AddExecutable(Path.Combine(dir, "missing", "Revit.exe")));
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void ADamagedFile_MeansNoEdits()
    {
        var store = New(out _);
        store.Hide(2022);
        File.WriteAllText(store.FilePath, "{ nope");
        Assert.Empty(store.Load().Hidden);
    }
}
