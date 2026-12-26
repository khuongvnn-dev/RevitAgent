using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;

namespace RevitAgent.Tests.Families;

/// <summary>family_search with part, needs and values, and what it does with an index of an older version. The Bridge is scripted.</summary>
public class FamilySearchSizeTests
{
    private const string Door = """{"id":11,"name":"Tür","category":"Türen","builtin":"OST_Doors","part":"Normal","types":["885 x 2010","1010 x 2010"],"type_count":2DETAILS}""";
    private const string Tee = """{"id":12,"name":"チーズ","category":"管継手","builtin":"OST_PipeFitting","part":"Tee","types":["標準"],"type_count":1DETAILS}""";
    private const string DoorSizes = ""","parameters":[{"name":"Breite","kind":"length","builtin":"DOOR_WIDTH","values":[885,1010]},{"name":"Mit Zarge","kind":"yes_no","values":[true,null]}],"tables":[]""";
    private const string TeeSizes = ""","parameters":[],"tables":[{"name":"Tee","keys":[{"name":"ND","kind":"length"}],"rows":[[50],[65]],"row_count":2}],"connectors":["3 x pipe round"]""";

    [Fact]
    public async Task FewHits_ComeWithTheirSizes_ReadForTheseFamiliesOnly()
    {
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = FamilyToolTests.Build(out _, new FamilyToolTests.Places([], []), 2, (_, args) => Open(args), requests, out var bridge);

        var result = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { part = "tee" }));
        await bridge;

        var hit = Assert.Single(result.GetProperty("families").EnumerateArray());
        Assert.Equal("Tee", hit.GetProperty("part").GetString());
        Assert.Equal("3 x pipe round", Assert.Single(hit.GetProperty("connectors").EnumerateArray()).GetString());
        Assert.Equal("[50,65]", hit.GetProperty("size_tables")[0].GetProperty("sizes").GetProperty("ND mm").GetRawText());
        Assert.False(requests.First().Args.TryGetProperty("values", out _));
        Assert.Equal("[12]", requests.Last().Args.GetProperty("ids").GetRawText());
        Assert.True(requests.Last().Args.GetProperty("values").GetBoolean());
    }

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
    [InlineData("""{"Version":99,"Detailed":true,"Families":[]}""", false)] // of a newer version
    [InlineData("""{"Version":2,"Fam""", false)] // cut off
    public async Task AnIndexOfAnotherVersion_GivesItsNames_AndIsReadAgainForSizes(string old, bool hasNames)
    {
        var model = Path.Combine(TestGateway.NewTempDir("revitagent_families_"), "Sample.rvt");
        File.WriteAllText(model, "model bytes");
        await using var sp = FamilyToolTests.Build(
            out var paths, new FamilyToolTests.Places([], [model]), 5, (_, args) => args.TryGetProperty("file", out JsonElement _) ? Open(args) : """{"title":"m","with_values":false,"families":[]}""", new(), out var bridge);

        await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors", read_models = true }); // to learn the name of the index
        var index = Assert.Single(Directory.GetFiles(Path.Combine(paths.RunsDir, "families", "index")));
        Assert.StartsWith("""{"Version":2,"Detailed":true""", File.ReadAllText(index));
        File.WriteAllText(index, old);

        var byName = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", new { category = "Doors" }));
        Assert.Equal(hasNames ? 1 : 0, byName.GetProperty("found").GetInt32());
        Assert.Equal(!hasNames, byName.TryGetProperty("not_read", out _));

        var bySize = new { category = "Doors", needs = new { Width = 885 }, units = "mm", read_models = true };
        var measured = FamilyToolTests.Json(await FamilyToolTests.Invoke(sp, "family_search", bySize));
        await bridge;
        Assert.True(Assert.Single(measured.GetProperty("families").EnumerateArray()).GetProperty("fits").GetBoolean());
        Assert.StartsWith("""{"Version":2,"Detailed":true""", File.ReadAllText(index));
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
        var ids = args.TryGetProperty("ids", out var list) ? list.EnumerateArray().Select(i => i.GetInt64()).ToList() : [11, 12];
        var families = new[] { (Id: 11L, Json: Door, Sizes: DoorSizes), (Id: 12L, Json: Tee, Sizes: TeeSizes) }
            .Where(f => ids.Contains(f.Id)).Select(f => f.Json.Replace("DETAILS", values ? f.Sizes : string.Empty));
        return $$"""{"title":"m","with_values":{{(values ? "true" : "false")}},"families":[{{string.Join(",", families)}}]}""";
    }
}
