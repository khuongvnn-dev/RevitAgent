using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Families;

namespace RevitAgent.Tests.Families;

/// <summary>family_search with part, needs and values, and what it does with an index of an older version. The Bridge is scripted.</summary>
public class FamilySearchSizeTests
{
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Door = """{"id":11,"name":"Tür","category":"Türen","builtin":"OST_Doors","part":"Normal","types":["885 x 2010","1010 x 2010"],"type_count":2DETAILS}""";
    private const string Tee = """{"id":12,"name":"チーズ","category":"管継手","builtin":"OST_PipeFitting","part":"Tee","types":["標準"],"type_count":1DETAILS}""";
    private const string DoorSizes = ""","parameters":[{"name":"Breite","kind":"length","builtin":"DOOR_WIDTH","values":[885,1010]},{"name":"Mit Zarge","kind":"yes_no","values":[true,null]}],"tables":[],"instances":3,"on_instances":[{"name":"Brüstung","kind":"length","values":[0,20],"distinct":2}]""";
    private const string DuctTee = """{"id":13,"name":"022_丸型 T 型","category":"ダクト継手","builtin":"OST_DuctFitting","part":"Tee","types":["標準"],"type_count":1DETAILS}""";
    private const string DuctTeeSizes = ""","parameters":[{"name":"フランジ","kind":"length","values":[20]}],"tables":[],"instances":75,"on_instances":[]""";
    private const string TeeSizes = ""","parameters":[],"tables":[{"name":"Tee","keys":[{"name":"ND","kind":"length"}],"rows":[[50],[65]],"row_count":2}],"connectors":["3 x pipe round"]""";

    [Fact]
    public async Task FewHits_ComeWithTheirSizes_ReadForTheseFamiliesOnly()
    {
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), 2, (_, args) => Open(args), requests, out var bridge);

        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { part = "tee", category = "OST_PipeFitting" }));
        await bridge;

        var hit = Assert.Single(result.GetProperty("families").EnumerateArray());
        Assert.Equal("Tee", hit.GetProperty("part").GetString());
        Assert.Equal("3 x pipe round", Assert.Single(hit.GetProperty("connectors").EnumerateArray()).GetString());
        Assert.Equal("[50,65]", hit.GetProperty("size_tables")[0].GetProperty("sizes").GetProperty("ND mm").GetRawText());
        Assert.False(requests.First().Args.TryGetProperty("values", out _));
        Assert.Equal("[12]", requests.Last().Args.GetProperty("ids").GetRawText());
        Assert.True(requests.Last().Args.GetProperty("values").GetBoolean());
    }

    [Theory]
    [InlineData(null, "[\"700 x 2000\",\"800 x 2010\"]")]
    [InlineData(false, null)]
    public async Task ManyDoors_ShowWidthAndHeightOfTheirTypes_AndNothingElse(bool? values, string? expected)
    {
        string Family(int id, bool sized) => $$"""{"id":{{id}},"name":"Door {{id}}","category":"ドア","builtin":"OST_Doors","part":"Normal","types":["A","B"],"type_count":2""" +
            (sized ? ""","parameters":[{"name":"枠幅","kind":"length","values":[40,40]},{"name":"幅","kind":"length","builtin":"DOOR_WIDTH","values":[700,800]},{"name":"高さ","kind":"length","builtin":"GENERIC_HEIGHT","values":[2000,2010]}],"tables":[],"instances":0""" : string.Empty) + "}";
        string All(JsonElement args) => $$"""{"title":"m","with_values":true,"families":[{{string.Join(",", Enumerable.Range(1, 7).Select(i => Family(i, args.TryGetProperty("values", out var v) && v.GetBoolean())))}}]}""";
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), values is null ? 2 : 1, (_, args) => All(args), new(), out var bridge);

        var arguments = new Dictionary<string, object> { ["category"] = "Doors" };
        if (values is { } asked)
        {
            arguments["values"] = asked;
        }

        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", arguments));
        await bridge;
        Assert.All(result.GetProperty("families").EnumerateArray(), hit =>
        {
            Assert.False(hit.TryGetProperty("sizes", out _));
            Assert.Equal(expected, hit.TryGetProperty("width_x_height_mm", out var sizes) ? sizes.GetRawText() : null);
        });
    }

    [Fact]
    public void AZeroOnTheType_IsNoSize()
    {
        List<string>? Sizes(double?[] widths, double?[] heights) => OpeningTypes.Sizes(
            new FamilyEntry("x", "Doors", "OST_Doors", ["A", "B"], 2) { Details = new FamilyDetails([new FamilyParameter("Width", "length", "DOOR_WIDTH", widths), new FamilyParameter("Height", "length", "DOOR_HEIGHT", heights)], [], []) },
            new SizeUnit("mm"), 8);
        Assert.Null(Sizes([0, 0], [0, null]));
        Assert.Equal(["780 x ?", "880 x ?"], Sizes([780, 880], [0, 0]));
    }

    [Theory]
    [InlineData("Türen", null, true)]
    [InlineData("창", null, true)]
    [InlineData("ドア", "OST_Doors", true)]
    [InlineData("Furniture", "OST_Furniture", false)]
    [InlineData(null, null, false)]
    public void ADoorOrWindowIsKnownInEveryLanguage(string? category, string? builtin, bool expected) => Assert.Equal(expected, OpeningTypes.Is(new FamilyEntry("x", category, builtin, [], 0)));

    [Fact]
    public async Task ValuesFalse_AsksForNoSizes()
    {
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), 1, (_, args) => Open(args), requests, out var bridge);
        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors", values = false }));
        await bridge;
        Assert.False(Assert.Single(result.GetProperty("families").EnumerateArray()).TryGetProperty("sizes", out _));
        Assert.Single(requests);
    }

    [Fact]
    public async Task Needs_RankTheNearestTypeOfModelAndFilesFirst()
    {
        var dir = TestGateway.NewTempDir("revitagent_families_");
        FamilyCatalogTests.WriteFamilyWithValues(Path.Combine(dir, "Doors", "Shoji.rfa"), "Doors", 2024, "Part Type", "Normal", ("wide", """<Width type="system" typeOfParameter="Length" units="mm">900.00</Width>"""));
        FamilyCatalogTests.WriteFamilyWithValues(Path.Combine(dir, "Doors", "Gate.rfa"), "Doors", 2024, "Part Type", "Normal", ("one", """<Opening type="custom" typeOfParameter="Length" units="mm">3000.00</Opening>"""));
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([dir], []), 2, (_, args) => Open(args), new(), out var bridge);

        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors", needs = new { Width = 90 }, units = "cm" }));
        await bridge;

        var hits = result.GetProperty("families").EnumerateArray().ToArray();
        Assert.Equal(["Shoji", "Tür"], hits.Select(h => h.GetProperty("name").GetString()));
        Assert.True(hits[0].GetProperty("fits").GetBoolean());
        Assert.False(hits[1].GetProperty("fits").GetBoolean());
        var nearest = hits[1].GetProperty("nearest")[0];
        Assert.Equal("885 x 2010", nearest.GetProperty("type").GetString());
        Assert.Equal(88.5, nearest.GetProperty("has").GetProperty("Breite cm").GetDouble());
        Assert.Equal(-1.5, nearest.GetProperty("difference").GetProperty("Breite").GetDouble());
        Assert.Contains("their sizes are called Opening", Assert.Single(result.GetProperty("notes").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Needs_FittingsOfAnySize_StandBehindThoseThatFitExactly()
    {
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), 4, (_, args) => Open(args), new(), out var bridge);
        var both = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { part = "tee", needs = new { Diameter = 65 }, units = "mm" }));
        var other = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { part = "tee", needs = new { Diameter = 200 }, units = "mm" }));
        await bridge;

        var exact = both.GetProperty("families").EnumerateArray().ToArray();
        Assert.Equal(["チーズ", "022_丸型 T 型"], exact.Select(h => h.GetProperty("name").GetString()));
        Assert.True(exact[0].GetProperty("fits").GetBoolean());
        Assert.Equal("any size, taken from what it joins", exact[1].GetProperty("fits").GetString());
        Assert.Equal("[\"フランジ\"]", JsonSerializer.Serialize(exact[1].GetProperty("sizes_on_types"), Readable));

        Assert.Equal(["022_丸型 T 型", "チーズ"], other.GetProperty("families").EnumerateArray().Select(h => h.GetProperty("name").GetString())); // 65 is far from 200
        Assert.DoesNotContain("No type has exactly", other.GetProperty("next").GetString());
    }

    [Theory]
    [InlineData(280, 330, true)] // the wanted size is type 230 of 280
    [InlineData(280, 331.5, false)] // all were measured: there is none
    [InlineData(200, 330, null)] // only 200 of 280 were read: nobody knows
    public async Task Needs_AreComparedWithEveryType_AndNothingIsSaidAboutTypesThatWereNotRead(int read, double wanted, bool? fits)
    {
        var types = JsonSerializer.Serialize(Enumerable.Range(1, read).Select(i => $"W {i:000}"));
        var depths = JsonSerializer.Serialize(Enumerable.Range(1, read).Select(i => 100 + i));
        var steel = $$"""{"title":"m","with_values":true,"families":[{"id":1,"name":"W Shapes","category":"Structural Framing","builtin":"OST_StructuralFraming","part":null,"types":{{types}},"type_count":280,"parameters":[{"name":"d","kind":"length","values":{{depths}}}],"tables":[],"instances":0,"not_all":[]}]}""";
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), 1, (_, _) => steel, new(), out var bridge);

        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { words = "w shapes", needs = new { d = wanted }, units = "mm" }));
        await bridge;

        var hit = Assert.Single(result.GetProperty("families").EnumerateArray());
        var next = result.GetProperty("next").GetString();
        Assert.Equal(8, hit.GetProperty("types").GetArrayLength()); // the answer stays short
        Assert.Equal(fits == false, next!.Contains("No type has exactly these sizes"));
        Assert.Equal(fits is null, next.Contains("one may exist"));
        if (fits is { } known)
        {
            Assert.Equal(known, hit.GetProperty("fits").GetBoolean());
            Assert.StartsWith("W 23", hit.GetProperty("nearest")[0].GetProperty("type").GetString());
            Assert.False(result.TryGetProperty("notes", out _));
        }
        else
        {
            Assert.Equal("not in what was read: 200 of 280 types read", hit.GetProperty("fits").GetString());
            Assert.Contains("W Shapes (200 of 280 types read)", Assert.Single(result.GetProperty("notes").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public async Task Needs_WithAModelFileThatWasNotRead_DoNotSayThatNoneFits()
    {
        var model = Path.Combine(TestGateway.NewTempDir("revitagent_families_"), "Sample.rvt");
        File.WriteAllText(model, "model bytes");
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], [model]), 2, (_, args) => Open(args), new(), out var bridge);
        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors", needs = new { Width = 900 }, units = "mm" }));
        await bridge;
        Assert.False(Assert.Single(result.GetProperty("families").EnumerateArray()).GetProperty("fits").GetBoolean()); // this family was measured to the end
        Assert.Contains("one may exist", result.GetProperty("next").GetString());
    }

    [Fact]
    public async Task SizesThatCannotBeRead_DoNotHideTheNames()
    {
        await using var sp = FamilyToolTests.Build(
            out _, new FamilyToolTests.Places([], []), 2, (_, args) => args.TryGetProperty("ids", out JsonElement _) ? "null,\"ok\":false,\"error\":{\"code\":\"INTERNAL\",\"message\":\"broken\"}" : Open(args), new(), out var bridge);
        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors" }));
        await bridge;
        Assert.Equal("Tür", Assert.Single(result.GetProperty("families").EnumerateArray()).GetProperty("name").GetString());
        Assert.Contains("broken", Assert.Single(result.GetProperty("notes").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task TheBridgeOfAnOlderVersion_IsNamed_WhenPartTypesAreAsked()
    {
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), 1, (_, _) => """{"title":"m","families":[{"id":1,"name":"Elbow","category":"x","builtin":null,"types":[],"type_count":0}]}""", new(), out var bridge);
        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { part = "elbow" }));
        await bridge;
        Assert.Equal(0, result.GetProperty("found").GetInt32());
        var notes = string.Join(" ", result.GetProperty("notes").EnumerateArray().Select(n => n.GetString()));
        Assert.Contains("update the Bridge", notes);
        Assert.Contains("The part type of 1 more families", notes);
    }

    [Theory]
    [InlineData("""[{"Name":"Tür","Category":"Türen","Builtin":"OST_Doors","Types":["885 x 2010"],"TypeCount":1}]""", true)] // before 2026-12-27
    [InlineData("""{"Version":2,"Detailed":true,"Families":[]}""", false)] // of a day in development
    [InlineData("""{"Version":99,"Detailed":true,"Families":[]}""", false)] // of a newer version
    [InlineData("""{"Version":4,"Fam""", false)] // cut off
    public async Task AnIndexOfAnotherVersion_GivesItsNames_AndIsReadAgainForSizes(string old, bool hasNames)
    {
        var model = Path.Combine(TestGateway.NewTempDir("revitagent_families_"), "Sample.rvt");
        File.WriteAllText(model, "model bytes");
        await using var sp = FamilyToolTests.Build(
            out var paths, new FamilyToolTests.Places([], [model]), 6, (_, args) => args.TryGetProperty("file", out JsonElement _) ? Open(args) : """{"title":"m","with_values":false,"families":[]}""", new(), out var bridge);

        await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors", read_models = true }); // to learn the name of the index
        var index = Assert.Single(Directory.GetFiles(Path.Combine(paths.RunsDir, "families", "index")));
        Assert.StartsWith("""{"Version":4,"Detailed":true""", File.ReadAllText(index));
        File.WriteAllText(index, old);

        var byName = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors" }));
        Assert.Equal(hasNames ? 1 : 0, byName.GetProperty("found").GetInt32());
        Assert.Equal(!hasNames, byName.TryGetProperty("not_read", out _));

        var bySize = new { category = "Doors", needs = new { Width = 885 }, units = "mm", read_models = true };
        var measured = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", bySize));
        Assert.True(Assert.Single(measured.GetProperty("families").EnumerateArray()).GetProperty("fits").GetBoolean());
        Assert.StartsWith("""{"Version":4,"Detailed":true""", File.ReadAllText(index));

        var remembered = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors", values = true }));
        await bridge;
        var row = Assert.Single(remembered.GetProperty("families").EnumerateArray());
        Assert.Equal("[0,20]", row.GetProperty("instance_sizes").GetProperty("Brüstung mm").GetRawText());
        Assert.Equal(3, row.GetProperty("placed").GetInt32());
    }

    [Theory]
    [InlineData("""{"part":"doorknob"}""", "Use one of: elbow, tee")]
    [InlineData("""{"words":["x"],"needs":{"Width":900}}""", "Pass units: mm")]
    [InlineData("""{"words":["x"],"needs":{"Width":900},"units":"yard"}""", "'yard'")]
    [InlineData("""{"words":["x"],"needs":{},"units":"mm"}""", "needs must name")]
    [InlineData("""{"needs":{"Width":900},"units":"mm"}""", "a part")]
    public async Task WrongArguments_SayWhatIsValid(string json, string expected)
    {
        await using var sp = Bridge.BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await FamilyToolTests.Invoke(sp, "family_search", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains(expected, FamilyToolTests.Text(r));
    }

    /// <summary>A model with a door and a tee, as family_read of this version tells it.</summary>
    private static string Open(JsonElement args)
    {
        var values = args.TryGetProperty("values", out var v) && v.GetBoolean();
        var ids = args.TryGetProperty("ids", out var list) ? list.EnumerateArray().Select(i => i.GetInt64()).ToList() : [11, 12, 13];
        var families = new[] { (Id: 11L, Json: Door, Sizes: DoorSizes), (Id: 12L, Json: Tee, Sizes: TeeSizes), (Id: 13L, Json: DuctTee, Sizes: DuctTeeSizes) }
            .Where(f => ids.Contains(f.Id)).Select(f => f.Json.Replace("DETAILS", values ? f.Sizes : string.Empty));
        return $$"""{"title":"m","with_values":{{(values ? "true" : "false")}},"families":[{{string.Join(",", families)}}]}""";
    }
}
