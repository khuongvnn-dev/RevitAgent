using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core.Families;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Families;

/// <summary>Part types, sizes in the languages of Revit, and the nearest type to a needed size: all of it without Revit.</summary>
public class FamilySizeTests
{
    private const string Elevation = "<Default_Elevation displayName=\"Default Elevation\" type=\"system\" typeOfParameter=\"Length\" units=\"mm\">0</Default_Elevation>";

    private static readonly SizeUnit Mm = new("mm");
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static IReadOnlyList<SizeNeed> Needs(string json, string unit = "mm") => SizeNeed.Parse(JsonDocument.Parse(json).RootElement, new SizeUnit(unit));

    private static string Json(object? value) => JsonSerializer.Serialize(value, Readable);

    [Theory]
    [InlineData("762.00", "mm", 762.0)]
    [InlineData("9 cm", "cm", 90.0)]
    [InlineData("-4 см", "см", -40.0)]
    [InlineData("550.000 мм", "мм", 550.0)]
    [InlineData("1,764", "mm", 1764.0)]
    [InlineData("0,5", "mm", 0.5)]
    [InlineData("3.937\"", "\"", 99.9998)]
    [InlineData("2' - 6\"", null, 762.0)]
    [InlineData("0' - 11 13/16\"", null, 300.0375)]
    [InlineData("-1' - 0\"", null, -304.8)]
    [InlineData("2 1/2\"", null, 63.5)]
    [InlineData("6'", null, 1828.8)]
    public void SizeText_ReadsLengths_InMillimetres(string text, string? unit, double millimeters)
    {
        var size = SizeText.Read(text, unit);
        Assert.Equal(FamilyFacts.Length, size?.Kind);
        Assert.Equal(millimeters, size!.Value.Number, 4);
    }

    [Theory]
    [InlineData("842000.0 mm³", "mm³")]
    [InlineData("1348 W", "W")]
    [InlineData("5", null)]
    [InlineData("Wood", null)]
    [InlineData("Player's desk", null)]
    [InlineData("", "mm")]
    public void SizeText_LeavesOutWhatIsNoSize(string text, string? unit) => Assert.Null(SizeText.Read(text, unit));

    [Fact]
    public void SizeText_ReadsAngles() => Assert.Equal((FamilyFacts.Angle, 9.46), SizeText.Read("9.46°", "°"));

    [Theory]
    [InlineData("Breite", "width")]
    [InlineData("幅", "width")]
    [InlineData("Szerokość", "width")]
    [InlineData("chiều cao", "height")]
    [InlineData("Nominal Diameter", "diameter")]
    [InlineData("呼び径", "diameter")]
    [InlineData("Rough Width", null)]
    public void Concept_IsTheSameInEveryLanguage(string name, string? concept) => Assert.Equal(concept, SizeNames.Concept(name));

    [Theory]
    [InlineData("tee", "Tee", true)]
    [InlineData("Tee", "LateralTee", true)]
    [InlineData("tee", "Elbow", false)]
    [InlineData("ladder cable tray tee", "LadderCableTrayTee", true)]
    [InlineData("ladder cable tray tee", "Tee", false)]
    [InlineData("valve", "ValveNormal", true)]
    [InlineData("TapPerpendicular", "TapPerpendicular", true)]
    [InlineData("tap - perpendicular", "TapAdjustable", false)]
    [InlineData("reducer", "Transition", true)]
    [InlineData("coupling", "PipeMechanicalCoupling", true)]
    [InlineData("panelboard", "PanelBoard", true)]
    public void PartTypes_AWordMeansEveryPartThatHasIt(string part, string name, bool means) => Assert.Equal(means, PartTypes.Meaning(part).Contains(name));

    [Theory]
    [InlineData("doorknob")]
    [InlineData("normal")]
    [InlineData("-")]
    public void PartTypes_AnUnknownWordMeansNothing(string part) => Assert.Empty(PartTypes.Meaning(part));

    [Theory]
    [InlineData("Tap - Perpendicular", "TapPerpendicular")]
    [InlineData("Valve - Breaks Into", "ValveBreaksInto")]
    [InlineData("標準", "Normal")]
    [InlineData("Bogen", "Bogen")]
    public void PartTypes_FromFile_GivesTheNameOfRevit_ElseTheTextOfTheFile(string text, string part) => Assert.Equal(part, PartTypes.FromFile(text));

    [Fact]
    public void Query_ByPart_FindsAFittingInAnyLanguage_AndSaysWhichItCannotJudge()
    {
        var query = new FamilyQuery([], null, PartTypes.Meaning("tee"));
        Assert.False(query.IsEmpty);
        Assert.Equal(1, query.Score(FamilyCatalogTests.Family("011_チーズ") with { Part = "Tee" }));
        Assert.Equal(0, query.Score(FamilyCatalogTests.Family("Tee shirt") with { Part = "Normal" }));
        Assert.False(query.MissesPart(FamilyCatalogTests.Family("Chair") with { Part = "Normal" }));
        Assert.True(query.MissesPart(FamilyCatalogTests.Family("T-Stück") with { Part = "T-Stück" }));
        Assert.True(query.MissesPart(FamilyCatalogTests.Family("Old")));
    }

    [Fact]
    public void ReadDetails_TakesSizesSwitchesAndMaker_InTheLanguageOfTheFile()
    {
        var file = WriteFamily(
            "Teiletyp", "Normal",
            ("885 x 2010", Elevation + Length("Breite", "885.00") + Length("Höhe", "201 cm", "cm") + Switch("Mit Zarge", "Ja/Nein", "Ja") + Text("Hersteller", "Muster") + "<Material type=\"custom\" typeOfParameter=\"Material\">Holz</Material>"),
            ("1010 x 2010", Elevation + Length("Breite", "1010.00") + Length("Höhe", "201 cm", "cm") + Switch("Mit Zarge", "Ja/Nein", "Nein") + Text("Hersteller", "Muster")));

        var family = FamilyFolders.Read(file, 2024)!;
        Assert.Equal("Normal", family.Part);
        var details = FamilyFolders.ReadDetails(file)!;
        Assert.Equal(["Default Elevation", "Breite", "Höhe", "Mit Zarge", "Hersteller"], details.Parameters.Select(p => p.Name));
        Assert.Equal([885, 1010], details.Parameters[1].Numbers!);
        Assert.Equal([2010, 2010], details.Parameters[2].Numbers!);
        Assert.Equal([1, 0], details.Parameters[3].Numbers!);
        Assert.Equal(
            """{"all_types":{"Höhe mm":2010,"Hersteller":"Muster"},"columns":["type","Breite mm","Mit Zarge"],"rows":[["885 x 2010",885,true],["1010 x 2010",1010,false]]}""",
            Json(SizeView.Parameters(family with { Details = details }, Mm, 8)));
    }

    [Fact]
    public void ReadDetails_OfAFileWithoutASummary_IsNull()
    {
        var file = Path.Combine(TestGateway.NewTempDir("revitagent_families_"), "Old.rfa");
        File.WriteAllText(file, "no summary inside");
        Assert.Null(FamilyFolders.ReadDetails(file));
    }

    [Fact]
    public void Find_TheNearestTypeComesFirst_WithTheDifference()
    {
        var door = Door(("0762 x 2134", 762, 2134), ("0915 x 2134", 915, 2134), ("0864 x 2032", 864, 2032));
        var fit = SizeFinder.Find(door, Needs("""{"Width":900,"Height":2100}"""))!;
        Assert.False(fit.Fits);
        Assert.Equal("""{"type":"0915 x 2134","has":{"Breite mm":915,"Höhe mm":2134},"difference":{"Breite":15,"Höhe":34}}""", Json(fit.Types[0].Show("type", Mm)));
        Assert.Equal(["0915 x 2134", "0864 x 2032", "0762 x 2134"], fit.Types.Select(t => t.Name));

        var exact = SizeFinder.Find(door, Needs("""{"width":"91.5 cm"}"""))!;
        Assert.True(exact.Fits);
        Assert.Equal("""{"type":"0915 x 2134","has":{"Breite cm":91.5}}""", Json(exact.Types[0].Show("type", new SizeUnit("cm"))));
    }

    [Fact]
    public void Find_ASizeTheFamilyDoesNotHave_IsNamed()
    {
        var door = Door(("A", 900, 2100));
        var fit = SizeFinder.Find(door, Needs("""{"Width":900,"Depth":50}"""))!;
        Assert.Equal(["Depth"], fit.Unknown);
        Assert.False(fit.Fits);
        Assert.Null(SizeFinder.Find(door, Needs("""{"Diameter":65}""")));
        Assert.Null(SizeFinder.Find(FamilyCatalogTests.Family("Unread"), Needs("""{"Width":900}""")));
    }

    [Fact]
    public void Find_TheParameterOfRevit_GoesBeforeOneOfTheFamilyWithTheSameMeaning()
    {
        var details = new FamilyDetails([new("Breite", FamilyFacts.Length, null, [800]), new("Largeur", FamilyFacts.Length, "FURNITURE_WIDTH", [900])], [], []);
        var fit = SizeFinder.Find(FamilyCatalogTests.Family("Table", null, null, "A") with { Details = details }, Needs("""{"Width":900}"""))!;
        Assert.True(fit.Fits);
        Assert.Equal("Largeur", fit.Types[0].Values[0].Name);
    }

    [Fact]
    public void Find_APipeFitting_IsMeasuredByItsLookupTable()
    {
        var tee = FamilyCatalogTests.Family("Tee", null, null, "Standard") with
        {
            Details = new FamilyDetails([], [new FamilySizeTable("Tee - Generic", [new("ND1", FamilyFacts.Length), new("ND2", FamilyFacts.Length)], [[50, 50], [65, 50], [65, 65], [80, 65]], 4)], []),
        };
        var dn65 = SizeFinder.Find(tee, Needs("""{"Diameter":65}"""))!;
        Assert.True(dn65.Fits);
        Assert.Empty(dn65.Types);
        Assert.Equal("Tee - Generic", dn65.TableRow!.Name);

        Assert.True(SizeFinder.Find(tee, Needs("""{"ND1":65,"ND2":50}"""))!.Fits);
        Assert.False(SizeFinder.Find(tee, Needs("""{"ND1":80,"ND2":50}"""))!.Fits); // both sizes are in the table, but not together

        var dn37 = SizeFinder.Find(tee, Needs("""{"DN":37}"""))!;
        Assert.Equal("""{"table":"Tee - Generic","has":{"ND1 mm":50},"difference":{"ND1":13},"row":{"ND1 mm":50,"ND2 mm":50}}""", Json(dn37.TableRow!.Show("table", Mm)));
        Assert.Equal("""[{"table":"Tee - Generic","sizes":{"ND1 mm":[50,65,80],"ND2 mm":[50,65]},"in_needs":"ND1, ND2; Diameter means ND1, Branch ND2","rows":4}]""", Json(SizeView.Tables(tee.Details!, Mm)));
    }

    [Theory]
    [InlineData("""{"Diameter":100,"Branch":40}""", true, "100,100,40")]
    [InlineData("""{"ND1":100,"ND3":40}""", true, "100,100,40")]
    [InlineData("""{"呼び径":100,"枝管":50}""", true, "100,100,50")] // not the row with the smaller run
    [InlineData("""{"ND1":100,"ND2":80,"ND3":50}""", true, null)]
    [InlineData("""{"Diameter":100,"Branch":65}""", false, "100,100,50")]
    public void Find_AReducingTee_AnswersWhetherTheRowExists(string needs, bool exists, string? row)
    {
        FamilySizeTable table = new("T", [new("ND1", FamilyFacts.Length), new("ND2", FamilyFacts.Length), new("ND3", FamilyFacts.Length)], [[100, 80, 40], [100, 80, 50], [100, 100, 40], [100, 100, 50], [125, 125, 65]], 5);
        var fit = SizeFinder.Find(Fitting("Tee") with { Details = Placed(new FamilyDetails([], [table], [])) }, Needs(needs))!;
        Assert.Equal(exists, fit.Fits);
        Assert.Empty(fit.Unknown);
        Assert.Empty(fit.Joined);
        Assert.Equal(row ?? string.Empty, string.Join(",", fit.TableRow!.Row.Select(v => v.Has)));
    }

    [Fact]
    public void Find_AFittingWithoutATable_TakesItsSizeFromWhatItJoins()
    {
        var bare = Placed(new FamilyDetails([], [], []));
        var needs = Needs("""{"Diameter":200,"Branch":100}""");
        var fit = SizeFinder.Find(Fitting("Tee") with { Details = bare }, needs)!;
        Assert.True(fit.Fits);
        Assert.Equal(["Diameter", "Branch"], fit.Joined);

        Assert.Null(SizeFinder.Find(Fitting("ValveNormal") with { Details = bare }, needs)); // made in its own sizes
        Assert.Null(SizeFinder.Find(Fitting("Tee") with { Details = bare with { Instances = null } }, needs)); // an .rfa file does not tell its tables
        Assert.Null(SizeFinder.Find(Fitting("Tee") with { Details = bare with { Error = "x" } }, needs));
        Assert.Null(SizeFinder.Find(Fitting("Tee") with { Details = bare }, Needs("""{"Thickness":3}""")));
        Assert.Equal(["Thickness"], SizeFinder.Find(Fitting("Tee") with { Details = bare }, Needs("""{"Diameter":200,"Thickness":3}"""))!.Unknown);
    }

    [Theory]
    [InlineData("Tee", true)]
    [InlineData("LateralCross", true)]
    [InlineData("TapAdjustable", true)]
    [InlineData("LadderCableTrayOffset", true)]
    [InlineData("Cap", true)]
    [InlineData("EndCap", false)]
    [InlineData("JunctionBoxTee", false)]
    [InlineData("Damper", false)]
    [InlineData("Normal", false)]
    [InlineData("T-Stück", false)]
    [InlineData(null, false)]
    public void PartTypes_OnlyFittingsTakeTheirSizeFromWhatTheyJoin(string? part, bool fitting) => Assert.Equal(fitting, PartTypes.IsFitting(part));

    [Fact]
    public void Instances_AreShownWithTheValuesInUse_AndTheTextSaysWhatToDo()
    {
        var sleeve = Fitting("Normal") with
        {
            Details = new FamilyDetails([], [], []) { Instances = 152, OnInstances = [new("スリーブ径", FamilyFacts.Length, [100, 150], 2), new("長さ", FamilyFacts.Length, [300, 600], 11), new("表示", FamilyFacts.YesNo, [0, 1], 2)] },
        };
        Assert.Equal("""{"スリーブ径 mm":[100,150],"長さ mm":[300,600,"+9 more"],"表示":[false,true]}""", Json(SizeView.Instances(sleeve.Details, Mm)));
        Assert.Contains("instance_sizes", SizeView.WithoutTypeSizes(sleeve));
        Assert.Contains("fixed", SizeView.WithoutTypeSizes(sleeve with { Details = Placed(new FamilyDetails([], [], [])) }));
        Assert.Contains("joins", SizeView.WithoutTypeSizes(Fitting("Tee") with { Details = Placed(new FamilyDetails([], [], [])) }));
        Assert.Contains("only seen after placing one", SizeView.WithoutTypeSizes(sleeve with { Details = new FamilyDetails([], [], []) }));
        Assert.Contains("only seen after placing one", SizeView.WithoutTypeSizes(sleeve with { Details = new FamilyDetails([], [], []) { Instances = 0 } }));
    }

    [Fact]
    public void Parameters_AreCutToTheTellingOnes_AndTheRestIsNamed()
    {
        var many = Enumerable.Range(1, 20).Select(i => new FamilyParameter($"Offset {i}", FamilyFacts.Length, null, [i == 3 ? 0 : i]));
        var family = FamilyCatalogTests.Family("Desk", null, null, "A") with { Details = new FamilyDetails([.. many, new("Width", FamilyFacts.Length, null, [1200])], [], []) };
        var view = SizeView.Parameters(family, new SizeUnit("m"), 8)!;
        var shown = (Dictionary<string, object?>)view["all_types"]!;
        Assert.Equal(12, shown.Count);
        Assert.Equal("Width m", shown.Keys.First());
        Assert.Equal(1.2, shown["Width m"]);
        Assert.Equal("Offset 3", ((List<string>)view["other_parameters"]!)[^1]); // 0 says least
        Assert.Null(SizeView.Parameters(FamilyCatalogTests.Family("Bare", null, null, "A") with { Details = new FamilyDetails([], [], []) }, Mm, 8));
    }

    [Theory]
    [InlineData("{}", "1 to 8 sizes")]
    [InlineData("[900]", "1 to 8 sizes")]
    [InlineData("""{"Width":"wide"}""", "'Width' must be a number")]
    [InlineData("""{"Width":null}""", "'Width' must be a number")]
    public void Needs_ThatAreNoSizes_AreRefused(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<GatewayException>(() => Needs(json)).Message);

    [Fact]
    public void Gaps_AreTypesTablesAndErrors_AndAFamilyThatWasNotRead()
    {
        var whole = Door(("A", 900, 2100));
        Assert.Empty(SizeGaps.Of(whole));
        Assert.Null(SizeGaps.Describe([whole]));
        Assert.Equal(["1 of 280 types read"], SizeGaps.Of(whole with { TypeCount = 280 }));
        Assert.Equal(["x", "5000 of 7200 rows of table T read"], SizeGaps.Of(whole with { Details = whole.Details! with { Error = "x", NotAll = [FamilyFacts.Cut("rows of table T", 5000, 7200)!] } }));
        Assert.NotEmpty(SizeGaps.Of(whole with { Details = null }));
        Assert.EndsWith("; and 2 more families", SizeGaps.Describe(Enumerable.Repeat(whole with { TypeCount = 2 }, 7).ToList()));
        Assert.Null(FamilyFacts.Cut("types", 280, 280));
    }

    [Fact]
    public void ReadDetails_OfAFileWithATypeCatalogue_SaysThatItHasMoreTypes()
    {
        var file = WriteFamily("Teiletyp", "Normal", ("A", Length("Breite", "885.00")));
        Assert.Empty(SizeGaps.Of(FamilyFolders.Read(file, 2024)! with { Details = FamilyFolders.ReadDetails(file) }));
        File.WriteAllText(Path.ChangeExtension(file, ".txt"), ",Breite##LENGTH##MILLIMETERS");
        Assert.Contains("catalogue", Assert.Single(SizeGaps.Of(FamilyFolders.Read(file, 2024)! with { Details = FamilyFolders.ReadDetails(file) })));
    }

    private static FamilyEntry Fitting(string? part) => FamilyCatalogTests.Family("F", null, null, "標準") with { Part = part };

    private static FamilyDetails Placed(FamilyDetails details) => details with { Instances = 1 };

    private static FamilyEntry Door(params (string Name, double Width, double Height)[] types) => FamilyCatalogTests.Family("Tür", "Türen", "OST_Doors", types.Select(t => t.Name).ToArray()) with
    {
        Details = new FamilyDetails([new("Breite", FamilyFacts.Length, "DOOR_WIDTH", types.Select(t => (double?)t.Width).ToList()), new("Höhe", FamilyFacts.Length, null, types.Select(t => (double?)t.Height).ToList())], [], []),
    };

    private static string Length(string name, string value, string unit = "mm") => $"<{name} type=\"system\" typeOfParameter=\"Länge\" units=\"{unit}\">{value}</{name}>";

    private static string Switch(string name, string type, string value) => $"<{name.Replace(' ', '_')} displayName=\"{name}\" type=\"custom\" typeOfParameter=\"{type}\">{value}</{name.Replace(' ', '_')}>";

    private static string Text(string name, string value) => $"<{name} type=\"system\" typeOfParameter=\"Text\">{value}</{name}>";

    private static string WriteFamily(string partLabel, string part, params (string Name, string Values)[] types) =>
        FamilyCatalogTests.WriteFamilyWithValues(Path.Combine(TestGateway.NewTempDir("revitagent_families_"), "Tür.rfa"), "Türen", 2024, partLabel, part, types);
}
