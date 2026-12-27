using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Families;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;
using RevitAgent.Tests.Bridge;

namespace RevitAgent.Tests.Families;

/// <summary>family_search, the kind family of model_create_elements with a model file, and what guards family_load_online. The Bridge is scripted.</summary>
public class FamilyToolTests
{
    private const int Pid = 616161; // the fake Revit 2024 of BridgeGatewayToolsTests.BuildGateway

    internal sealed record Places(IReadOnlyList<string> Rfa, IReadOnlyList<string> Rvt) : IFamilyPlaces
    {
        public IReadOnlyList<string> Folders(int year) => Rfa;

        public IReadOnlyList<string> Models(int year) => Rvt;
    }

    private static object Row(string name, string category, params string[] types) => new { name, category, builtin = "OST_" + category, types, type_count = types.Length };

    private static string OpenModel(params object[] families) => JsonSerializer.Serialize(new { title = "model", families, journal = (string?)null });

    [Fact]
    public async Task Search_FindsFamiliesOfTheModelAndOfFolders_AndSaysWhichModelFilesItDidNotRead()
    {
        var dir = TestGateway.NewTempDir("revitagent_families_");
        var file = FamilyCatalogTests.WriteFamily(Path.Combine(dir, "Doors", "M_Sliding Door.rfa"), "Doors", 2024, "900 x 2100");
        FamilyCatalogTests.WriteFamily(Path.Combine(dir, "Doors", "M_Sliding Door New.rfa"), "Doors", 2026);
        FamilyCatalogTests.WriteFamily(Path.Combine(dir, "Doors", "door-sliding.rfa"), "Doors", 2024); // the open model has it: not listed again
        var model = Model(dir);
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = Build(out _, new Places([dir], [model]), 1, (_, _) => OpenModel(Row("Door-Sliding", "Doors", "36\" x 84\""), Row("Chair", "Furniture")), requests, out var bridge);

        var result = Json(await Invoke(sp, "family_search", new { words = new[] { "sliding door" } }));
        await bridge;

        Assert.Equal("family_read", Assert.Single(requests).Tool);
        var rows = result.GetProperty("families").EnumerateArray().ToArray();
        Assert.Equal(["Door-Sliding", "M_Sliding Door"], rows.Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(["model", "file"], rows.Select(r => r.GetProperty("where").GetString()));
        Assert.Equal(file, rows[1].GetProperty("path").GetString());
        Assert.Equal(model, Assert.Single(result.GetProperty("not_read").EnumerateArray()).GetString());
        var next = result.GetProperty("next").GetString();
        Assert.Contains("read_models=true", next);
        Assert.Contains("switched off", next);
        Assert.Contains("solid", next);
    }

    [Fact]
    public async Task Search_WithReadModels_OpensACopyOnce_AndRemembersTheFamilies()
    {
        var model = Model(TestGateway.NewTempDir("revitagent_families_"));
        File.SetAttributes(model, FileAttributes.ReadOnly); // as the sample models are
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = Build(out var paths, new Places([], [model]), 3, (_, args) =>
        {
            if (args.TryGetProperty("file", out var f))
            {
                Assert.True(File.Exists(f.GetString()));
                return OpenModel(Row("木製_引違い2枚_障子", "Windows"));
            }

            return OpenModel();
        }, requests, out var bridge);

        var first = Json(await Invoke(sp, "family_search", new { words = "障子", read_models = true }));
        var second = Json(await Invoke(sp, "family_search", new { words = "障子" }));
        await bridge;

        foreach (var result in new[] { first, second })
        {
            var hit = Assert.Single(result.GetProperty("families").EnumerateArray());
            Assert.Equal(("model_file", model), (hit.GetProperty("where").GetString(), hit.GetProperty("path").GetString()));
            Assert.False(result.TryGetProperty("not_read", out _));
        }

        var opened = Assert.Single(requests, r => r.Args.TryGetProperty("file", out _)).Args.GetProperty("file").GetString()!;
        Assert.StartsWith(Path.Combine(paths.RunsDir, "families"), opened);
        Assert.False(File.Exists(opened)); // the copy is gone, the original is as it was
        Assert.Equal("model bytes", File.ReadAllText(model));
        File.SetAttributes(model, FileAttributes.Normal);
    }

    [Fact]
    public async Task Search_AModelFileThatCannotBeCopied_IsNamed_AndTheOthersAreRead()
    {
        var locked = Model(TestGateway.NewTempDir("revitagent_families_"));
        var good = Model(TestGateway.NewTempDir("revitagent_families_"));
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = Build(out _, new Places([], [locked, good]), 2, (_, args) => args.TryGetProperty("file", out var file) && File.Exists(file.GetString()) ? OpenModel(Row("Shoji", "Doors")) : OpenModel(), requests, out var bridge);

        var result = Json(await Invoke(sp, "family_search", new { words = "shoji", read_models = true }));
        await bridge;

        Assert.StartsWith(locked, Assert.Single(result.GetProperty("not_readable").EnumerateArray()).GetString());
        Assert.Equal(good, Assert.Single(result.GetProperty("families").EnumerateArray()).GetProperty("path").GetString());
    }

    [Fact]
    public async Task Search_WithReadModels_NeedsThePermissionToOpenFiles()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        sp.GetRequiredService<GatewayPolicy>().MaxPermission = ToolPermission.Read;
        var r = await Invoke(sp, "family_search", new { words = "shoji", read_models = true });
        Assert.Equal(GatewayErrorCodes.PermissionDenied, r.ErrorCode);
        Assert.Contains("read_models", Text(r));
    }

    [Theory]
    [InlineData("{}", "Pass words")]
    [InlineData("""{"words":["x"],"places":["Doors"]}""", "'Doors' in places")]
    public async Task Search_WithWrongArguments_SaysWhatToPass(string json, string expected)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await Invoke(sp, "family_search", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains(expected, Text(r));
    }

    [Fact]
    public async Task Create_AFamilyOutOfAModelFile_LoadsTheRfaThatRevitMadeOfIt()
    {
        var model = Model(TestGateway.NewTempDir("revitagent_families_"));
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = Build(out var paths, new Places([], []), 5, (tool, args) => Answer(tool, args, name => new { name, path = "x" }), requests, out var bridge);
        _copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");

        object call = new { items = new object[] { new { kind = "family", path = model, name = "Low/Table" }, new { kind = "family", path = @"C:\F\Chair.rfa" }, new { kind = "family", path = model, name = "Aux" } } };
        Assert.False((await Invoke(sp, "model_create_elements", call)).IsError);
        Assert.False((await Invoke(sp, "model_create_elements", call)).IsError);
        await bridge;

        Assert.Equal(["doc_info", "family_read", "model_create_elements", "doc_info", "model_create_elements"], requests.Select(r => r.Tool)); // taken out once
        var read = requests.ElementAt(1).Args;
        Assert.Equal(["Low/Table", "Aux"], read.GetProperty("export").EnumerateArray().Select(e => e.GetString()));
        foreach (var create in requests.Where(r => r.Tool == "model_create_elements"))
        {
            var items = create.Args.GetProperty("items");
            Assert.Equal(Path.Combine(read.GetProperty("folder").GetString()!, "Low_Table.rfa"), items[0].GetProperty("path").GetString());
            Assert.False(items[0].TryGetProperty("name", out _));
            Assert.Equal(@"C:\F\Chair.rfa", items[1].GetProperty("path").GetString());
            Assert.Equal("_Aux.rfa", Path.GetFileName(items[2].GetProperty("path").GetString())); // Aux.rfa would be a device of Windows
        }
    }

    [Fact]
    public async Task Create_AFamilyThatTheModelFileDoesNotHave_CreatesNothing()
    {
        var model = Model(TestGateway.NewTempDir("revitagent_families_"));
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = Build(out var paths, new Places([], []), 2, (tool, args) => Answer(tool, args, name => new { name, error = "there is no loadable family of this name" }), requests, out var bridge);
        _copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");

        var r = await Invoke(sp, "model_create_elements", new { items = new[] { new { kind = "family", path = model, name = "Tabel" } } });
        await bridge;

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("'Tabel': there is no loadable family", Text(r));
        Assert.DoesNotContain(requests, q => q.Tool == "model_create_elements");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Create_AFamilyOutOfAModelFile_NeedsItsName(string? name)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await Invoke(sp, "model_create_elements", new { items = new[] { new { kind = "family", path = @"C:\Samples\House.rvt", name } } });
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("items[0] (family) needs name", Text(r));
    }

    [Fact]
    public async Task LoadOnline_IsOffUntilTheOwnerAllowsIt_AndThenWorksOnCopiesOnly()
    {
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        await using var sp = Build(out _, new Places([], []), 1, (_, _) => JsonSerializer.Serialize(new { title = "House", path = @"C:\Projects\House.rvt" }), requests, out var bridge);
        var policy = sp.GetRequiredService<GatewayPolicy>();
        Assert.False(policy.AllowOnlineFamilies);

        var off = await Invoke(sp, "family_load_online", new { text = "sliding door" });
        Assert.Equal(GatewayErrorCodes.PermissionDenied, off.ErrorCode);
        Assert.Contains("owner", Text(off));
        Assert.Empty(requests);

        policy.AllowOnlineFamilies = true;
        var original = await Invoke(sp, "family_load_online", new { text = "sliding door" });
        await bridge;
        Assert.Equal(GatewayErrorCodes.SandboxViolation, original.ErrorCode);
        Assert.Equal("doc_info", Assert.Single(requests).Tool);
    }

    private string? _copy;

    /// <summary>A sandbox copy is open; family_read writes the .rfa files it is asked for.</summary>
    private string Answer(string tool, JsonElement args, Func<string, object> exported)
    {
        if (tool == "doc_info")
        {
            return JsonSerializer.Serialize(new { title = "model", path = _copy });
        }

        if (tool != "family_read")
        {
            return """{"created":[]}""";
        }

        var folder = Directory.CreateDirectory(args.GetProperty("folder").GetString()!).FullName;
        var rows = args.GetProperty("export").EnumerateArray().Select(n => exported(n.GetString()!)).ToArray();
        foreach (var name in new[] { "Low_Table.rfa", "_Aux.rfa" })
        {
            File.WriteAllText(Path.Combine(folder, name), "family");
        }

        return JsonSerializer.Serialize(new { title = "copy", families = Array.Empty<object>(), exported = rows });
    }

    private static string Model(string dir)
    {
        var model = Path.Combine(dir, "Sample.rvt");
        File.WriteAllText(model, "model bytes");
        return model;
    }

    internal static ServiceProvider Build(
        out AgentPaths paths, IFamilyPlaces places, int calls, Func<string, JsonElement, string> answer, ConcurrentQueue<(string Tool, JsonElement Args)> requests, out Task bridge)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        bridge = ScheduleCreateToolTests.RunScriptedBridge(pipe, calls, answer, requests);
        return BridgeGatewayToolsTests.BuildGateway(out paths, pipe, configure: s => s.AddSingleton(places));
    }

    internal static Task<ToolResult> Invoke(ServiceProvider sp, string tool, object args)
    {
        var all = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args))!;
        all["pid"] = JsonSerializer.SerializeToElement(Pid);
        return sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(all), "t", CancellationToken.None);
    }

    internal static string Text(ToolResult r) => ((TextContent)r.Content[0]).Text;

    internal static JsonElement Json(ToolResult r)
    {
        Assert.False(r.IsError, Text(r));
        return r.Structured!.Value;
    }
}
