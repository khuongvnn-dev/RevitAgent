using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Which template doc_new starts from, and what it says when there is none like that.</summary>
public class ProjectTemplatesTests
{
    private const string Default = @"D:\Office\Templates\English\Default_Metric.rte";
    private static readonly string[] Found =
    [
        Default, @"D:\Office\Templates\English\Systems-Default_Metric.rte", @"D:\Office\Templates\Deutsch\Default_M_DEU.rte", @"C:\ProgramData\Autodesk\RVT 2024\Templates\English\Default_Metric.rte",
    ];

    [Fact]
    public void Folders_AreTheWholeTemplatesTreeOfTheDefault_AndWhereRevitInstallsItsOwn()
    {
        const string installed = @"C:\ProgramData\Autodesk\RVT 2024\Templates";
        Assert.Equal([@"D:\Office\Templates", installed], ProjectTemplates.Folders(Default, @"C:\ProgramData", "2024"));
        Assert.Equal([@"D:\Office\Start", installed], ProjectTemplates.Folders(@"D:\Office\Start\Ours.rte", @"C:\ProgramData", "2024"));
        Assert.Equal([installed], ProjectTemplates.Folders(installed + @"\English\Default_Metric.rte", @"C:\ProgramData", "2024"));
        Assert.Equal([installed], ProjectTemplates.Folders("", @"C:\ProgramData", "2024"));
        Assert.Equal([installed], ProjectTemplates.Folders(null, @"C:\ProgramData", "2024"));
    }

    [Theory]
    [InlineData(null, Default)]
    [InlineData("  ", Default)]
    [InlineData(@"D:\Office\Templates\Deutsch\Default_M_DEU.rte", @"D:\Office\Templates\Deutsch\Default_M_DEU.rte")]
    [InlineData("\"D:\\Office\\Templates\\Deutsch\\Default_M_DEU.rte\"", @"D:\Office\Templates\Deutsch\Default_M_DEU.rte")]
    [InlineData("systems-default_metric", @"D:\Office\Templates\English\Systems-Default_Metric.rte")]
    [InlineData("Default_M_DEU.RTE", @"D:\Office\Templates\Deutsch\Default_M_DEU.rte")]
    public void Choose_TakesTheDefault_APath_OrAName(string? wanted, string expected)
    {
        Assert.Equal(expected, ProjectTemplates.Choose(wanted, Default, Found, _ => true, out var refusal));
        Assert.Null(refusal);
    }

    [Theory]
    [InlineData("Electrical", "no template named 'Electrical'", "Default_M_DEU.rte")]
    [InlineData(@"D:\Office\Templates\None.rte", "no template 'D:", "Default_M_DEU.rte")]
    [InlineData("Default_Metric", "2 templates are named", @"C:\ProgramData\Autodesk\RVT 2024\Templates\English\Default_Metric.rte")]
    [InlineData(@"English\Default_Metric.rte", "full path or the name", "Default_M_DEU.rte")]
    [InlineData(@"C:Default_Metric.rte", "full path or the name", "Default_M_DEU.rte")]
    [InlineData(@"D:\Office\House.rvt", "is a project", "sandbox_copy_model")]
    [InlineData(@"D:\Office\Door.rfa", "must be an .rte file", "Default_M_DEU.rte")]
    public void Choose_SaysWhatIsWrong_AndWhatThereIs(string wanted, string says, string names)
    {
        Assert.Null(ProjectTemplates.Choose(wanted, Default, Found, f => !f.EndsWith("None.rte", StringComparison.Ordinal), out var refusal));
        Assert.Contains(says, refusal);
        Assert.Contains(names, refusal);
    }

    [Fact]
    public void Choose_WithoutADefault_AsksForOne()
    {
        Assert.Null(ProjectTemplates.Choose(null, "", Found, _ => true, out var none));
        Assert.Contains("has no default template", none);
        Assert.Contains("Pass 'template'", none);
        Assert.Null(ProjectTemplates.Choose(null, Default, [], _ => false, out var gone));
        Assert.Contains("is not there", gone);
        Assert.Contains("No template was found", gone);
    }

    [Fact]
    public void TheListInARefusal_IsShort_WithTheLikelyOnesFirst()
    {
        var many = Enumerable.Range(1, 200).Select(n => $@"D:\T\Sheet{n}.rte").Append(@"D:\T\Plumbing-Default.rte").ToArray();
        Assert.Null(ProjectTemplates.Choose("Plumbing", null, many, _ => true, out var refusal));
        Assert.Contains("Templates of this Revit: Plumbing-Default.rte, Sheet1.rte", refusal);
        Assert.DoesNotContain(@"D:\T", refusal);
        Assert.Contains("189 more", refusal);
        Assert.True(refusal!.Length < 500, refusal);
    }

    [Fact]
    public void Told_AreFileNames_WithTheFolderOnlyWhereTwoHaveOneName()
    {
        Assert.Equal(
            [Default, "Systems-Default_Metric.rte", "Default_M_DEU.rte", @"C:\ProgramData\Autodesk\RVT 2024\Templates\English\Default_Metric.rte"],
            ProjectTemplates.Told(Found));
        Assert.Equal(40, ProjectTemplates.Told([.. Enumerable.Range(1, 200).Select(n => $@"D:\T\Sheet{n}.rte")]).Count);
    }

    [Theory]
    [InlineData(@"D:\Office\Templates", true)]
    [InlineData(@"C:\ProgramData\Autodesk\RVT 2024\templates\English", true)]
    [InlineData(@"D:\Projects", false)] // a default template beside the projects: only its own folder
    [InlineData(@"D:\Our Templates Of 2019", false)]
    [InlineData(@"\\server\share\Start", false)]
    public void OnlyAFolderOfTemplates_IsSearchedWithItsSubfolders(string folder, bool below) => Assert.Equal(below, ProjectTemplates.SearchesBelow(folder));

    [Theory]
    [InlineData(null, true)]
    [InlineData(@"D:\Else\Ours.rte", true)]
    [InlineData(@"D:\Else\Gone.rte", false)]
    [InlineData(@"D:\Else\House.rvt", false)]
    [InlineData("Ours", false)]
    public void ThePathOfOneFile_NeedsNoSearch(string? wanted, bool one)
    {
        bool Exists(string f) => !f.Contains("Gone", StringComparison.Ordinal);
        Assert.Equal(one, ProjectTemplates.IsOneFile(wanted, Default, Exists));
        if (one)
        {
            Assert.Equal(wanted ?? Default, ProjectTemplates.Choose(wanted, Default, [], Exists, out _));
        }
    }

    [Fact]
    public void TheHeader_RefusesProjectsWithTheNameOfATemplate_AndNewerFiles()
    {
        Assert.Null(ProjectTemplates.HeaderRefusal(Default, isWorkshared: false, savedInLaterVersion: false, "2022", "2024"));
        Assert.Contains("workshared", ProjectTemplates.HeaderRefusal(Default, isWorkshared: true, savedInLaterVersion: false, "2024", "2024"));
        Assert.Contains("saved by Revit 2026", ProjectTemplates.HeaderRefusal(Default, isWorkshared: true, savedInLaterVersion: true, "2026", "2024"));
    }
}
