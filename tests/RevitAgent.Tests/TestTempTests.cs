using System.Diagnostics;
using System.IO;

namespace RevitAgent.Tests;

public class TestTempTests
{
    [Fact]
    public void DeadRuns_AreDeleted_LivingAndForeignFolders_Stay()
    {
        var parent = TestGateway.NewTempDir("revitagent_testtemp_");
        using var me = Process.GetCurrentProcess();
        var living = Folder(parent, TestTemp.NameOf(me.Id, me.StartTime));
        var numberTakenAgain = Folder(parent, TestTemp.NameOf(me.Id, me.StartTime.AddDays(-1)));
        var dead = Folder(parent, TestTemp.NameOf(int.MaxValue, DateTime.Now));
        var foreign = Folder(parent, "2026-12-28");
        var target = Folder(TestGateway.NewTempDir("revitagent_testtemp_"), "kept");
        TestGateway.Junction(Path.Combine(dead, "link"), target);

        TestTemp.DeleteDeadRuns(parent, own: Path.Combine(parent, "own"));

        Assert.True(File.Exists(Path.Combine(living, "x.txt")));
        Assert.True(File.Exists(Path.Combine(foreign, "x.txt")));
        Assert.False(Directory.Exists(dead));
        Assert.False(Directory.Exists(numberTakenAgain));
        Assert.True(File.Exists(Path.Combine(target, "x.txt")), "the target of a junction must stay");
    }

    [Fact]
    public void NewTempDir_IsInTheFolderOfThisRun() =>
        Assert.StartsWith(TestTemp.Root + Path.DirectorySeparatorChar, TestGateway.NewTempDir("revitagent_testtemp_"));

    private static string Folder(string parent, string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
        return dir;
    }
}
