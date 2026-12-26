using System.IO;
using System.Text;
using RevitAgent.Core.Families;

namespace RevitAgent.Tests.Families;

/// <summary>What needs no Revit: matching a search, Revit's own library folders, and what an .rfa file says about itself.</summary>
public class FamilyCatalogTests
{
    internal static FamilyEntry Family(string name, string? category = null, string? builtin = null, params string[] types) => new(name, category, builtin, types, types.Length);

    [Theory]
    [InlineData("M_Door-Double_Sliding", "sliding door", 2)]
    [InlineData("M_Door-Double_Sliding", "Sliding", 2)]
    [InlineData("Slider", "sliding door", 0)]
    [InlineData("M_Panel", "door", 1)] // only its category says door
    [InlineData("木製_引違い2枚_障子", "障子", 2)]
    public void Score_AWordOfTheName_CountsMoreThanOneOfTheCategory(string name, string word, int score) =>
        Assert.Equal(score, new FamilyQuery([word], null).Score(Family(name, "Doors", "OST_Doors")));

    [Fact]
    public void Score_WordsAreAlternatives_AndTypesAndFoldersCountToo()
    {
        var query = new FamilyQuery(["shoji", "sliding door", "900 x 2100"], null);
        Assert.Equal(3, query.Score(Family("Shoji screen", null, null, "900 x 2100")));
        Assert.Equal(1, query.Score(Family("Screen"), @"Doors\Sliding"));
        Assert.Equal(0, query.Score(Family("Chair")));
    }

    [Theory]
    [InlineData("Doors")]
    [InlineData("OST_Doors")]
    [InlineData("door")]
    public void Score_TheCategory_IsFoundInAnySpelling_AndByTheFolderOfAFileInAnotherLanguage(string category)
    {
        var query = new FamilyQuery([], category);
        Assert.Equal(1, query.Score(Family("A", "Doors", "OST_Doors")));
        Assert.Equal(1, query.Score(Family("A", "Türen", "OST_Doors")));
        Assert.Equal(1, query.Score(Family("A", "Türen"), @"US\Doors"));
        Assert.Equal(0, query.Score(Family("A door", "Windows", "OST_Windows"), "Doors"));
        Assert.False(query.IsEmpty);
        Assert.True(new FamilyQuery([" "], " ").IsEmpty);
    }

    [Fact]
    public void FromRevitIni_TakesTheLibrariesFolder_AndPathsWithCommas()
    {
        const string ini = "[Directories]\r\nProjectPath=C:\\X\r\nDataLibraryLocations=Imperial Library=D:\\RVT 2024\\Libraries\\English-Imperial\\US\\, " +
            "Metric Library=D:\\RVT 2024\\Libraries\\English\\US\\, Office=E:\\Doors, windows\\Families\r\nOther=1\r\n";
        Assert.Equal([@"D:\RVT 2024\Libraries", @"E:\Doors, windows\Families"], FamilyFolders.FromRevitIni(ini));
        Assert.Empty(FamilyFolders.FromRevitIni("[Directories]\r\n"));
    }

    [Fact]
    public void WithoutNested_DropsRepeats_AndFoldersInsideAnother() =>
        Assert.Equal([@"D:\Lib", @"D:\Library"], FamilyFolders.WithoutNested([@"D:\Lib\", @"d:\lib\Doors", @"D:\Library", @"D:\Lib"]));

    [Fact]
    public void Read_FindsCategoryTypesAndVersion_InTheFile()
    {
        var dir = TestGateway.NewTempDir("revitagent_families_");
        var file = WriteFamily(Path.Combine(dir, "Doors", "Shoji.rfa"), "Türen", 2023, "900 x 2100", "1800 x 2100");
        WriteFamily(Path.Combine(dir, "Doors", "Shoji.0001.rfa"), "Türen", 2023); // an older save beside it
        File.WriteAllText(Path.Combine(dir, "Old.rfa"), "no summary inside");

        Assert.Equal(["Old.rfa", "Shoji.rfa"], FamilyFolders.Files(dir).Select(Path.GetFileName).Order());
        var family = FamilyFolders.Read(file, 2024)!;
        Assert.Equal(("Shoji", "Türen", 2), (family.Name, family.Category, family.TypeCount));
        Assert.Equal(["900 x 2100", "1800 x 2100"], family.Types);
        Assert.Null(FamilyFolders.Read(file, 2022)); // this Revit cannot load it
        Assert.Null(FamilyFolders.Read(Path.Combine(dir, "Old.rfa"), 2024)!.Category);
        Assert.Equal("Normal", family.Part);
        Assert.Null(FamilyFolders.Read(Path.Combine(dir, "Old.rfa"), 2024)!.Part);
        var unread = WriteFamily(Path.Combine(dir, "New.rfa"), "Türen", 2024);
        Assert.Null(FamilyFolders.Read(unread, 2024, mayRead: false)!.Category);
        Assert.Equal("Türen", FamilyFolders.Read(unread, 2024)!.Category); // not remembered as unknown
    }

    /// <summary>A file with the summary Revit writes into an .rfa, between other bytes.</summary>
    internal static string WriteFamily(string path, string category, int year, params string[] types) =>
        WriteFamilyWithValues(path, category, year, "Part Type", "Normal", types.Select(t => (t, string.Empty)).ToArray());

    /// <param name="types">The values are the XML elements behind the name of the type.</param>
    internal static string WriteFamilyWithValues(string path, string category, int year, string partLabel, string part, params (string Name, string Values)[] types)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var parts = string.Concat(types.Select(t => $"<A:part type=\"user\"><title>{t.Name}</title>{t.Values}</A:part>"));
        var xml = "<entry xmlns=\"http://www.w3.org/2005/Atom\" xmlns:A=\"urn:schemas-autodesk-com:partatom\"><title>x</title>" +
            $"<category><term>{category}</term><scheme>adsk:revit:grouping</scheme></category><link><A:design-file><A:product-version>{year}</A:product-version></A:design-file></link>" +
            $"<A:features><A:feature><A:title>x</A:title><A:group><A:title>x</A:title><Part_Type displayName=\"{partLabel}\" type=\"system\">{part}</Part_Type></A:group></A:feature></A:features>" +
            $"<A:family type=\"user\"><A:variationCount>{types.Length}</A:variationCount>{parts}</A:family></entry>";
        File.WriteAllBytes(path, [0xD0, 0xCF, 0x11, 0xE0, .. Encoding.UTF8.GetBytes(xml), 0, 1, 2]);
        return path;
    }
}
