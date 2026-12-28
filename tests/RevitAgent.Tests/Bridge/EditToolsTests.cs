using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// The general editing tools as the gateway exposes them: model_set_values, model_create_elements, model_transform_elements,
/// project_set_position, doc_save, doc_export. Schemas, the argument checks that need no Revit, the sandbox check of the target
/// document and what reaches the Bridge. The Revit side needs a live Revit.
/// </summary>
public class EditToolsTests
{
    private const int Pid = 616161; // the fake Revit of BridgeGatewayToolsTests.BuildGateway

    private static readonly string[] WriteTools =
    {
        "model_set_values", "model_create_elements", "model_transform_elements", "project_set_position", "doc_save", "view_change",
    };

    /// <summary>One valid call of each write tool.</summary>
    private static readonly Dictionary<string, string> ValidCalls = new()
    {
        ["model_set_values"] = """{"changes":[{"ids":[12],"set":{"Comments":"A"}}]}""",
        ["model_create_elements"] = """{"units":"mm","items":[{"kind":"grid","points":[[0,0],[0,5000]]}]}""",
        ["model_transform_elements"] = """{"action":"delete","ids":[12]}""",
        ["project_set_position"] = """{"true_north_angle":30}""",
        ["doc_save"] = """{}""",
        ["view_change"] = """{"changes":[{"views":["Level 1"],"hide":["OST_Grids"]}]}""",
    };

    [Fact]
    public async Task EditTools_AreInTheCoreProfile_AndTheirWordsMatchTheBridge()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var registry = sp.GetRequiredService<ToolRegistry>();
        foreach (var name in WriteTools.Append("doc_export"))
        {
            Assert.Contains(name, ToolProfiles.CoreTools);
            Assert.True(registry.TryGet(name, out _), $"{name} missing");
        }

        JsonElement Props(string tool) => registry.TryGet(tool, out var t) ? t.InputSchema.GetProperty("properties") : throw new KeyNotFoundException(tool);
        static string?[] Words(JsonElement property) => property.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();

        var item = Props("model_create_elements").GetProperty("items").GetProperty("items").GetProperty("properties");
        Assert.Equal(EditVocabulary.CreateKinds, Words(item.GetProperty("kind")));
        Assert.Equal(EditVocabulary.CreateViewTypes, Words(item.GetProperty("view_type")));
        Assert.Equal(EditVocabulary.TransformActions, Words(Props("model_transform_elements").GetProperty("action")));
        Assert.Equal(EditVocabulary.ExportFormats, Words(Props("doc_export").GetProperty("format")));
        foreach (var tool in new[] { "model_create_elements", "model_transform_elements", "project_set_position", "view_change" })
        {
            Assert.Equal(EditVocabulary.LengthUnits, Words(Props(tool).GetProperty("units")));
        }

        // Every kind has its list of required properties, all of them in the schema; the description names every kind.
        Assert.Equal(EditVocabulary.CreateKinds.Order(), EditToolSupport.RequiredByKind.Keys.Order());
        Assert.All(EditToolSupport.RequiredByKind.Values.SelectMany(v => v), p => Assert.True(item.TryGetProperty(p, out _), p));
        Assert.True(registry.TryGet("model_create_elements", out var create));
        Assert.All(EditVocabulary.CreateKinds, k => Assert.Contains(k, create.Description));
    }

    [Theory]
    [InlineData("mm", 304.8)]
    [InlineData("cm", 30.48)]
    [InlineData("m", 0.3048)]
    [InlineData("in", 12)]
    [InlineData("ft", 1)]
    public void FeetPer_ConvertsEveryUnitOfTheSchema(string unit, double unitsPerFoot)
    {
        Assert.Contains(unit, EditVocabulary.LengthUnits);
        Assert.Equal(1, EditVocabulary.FeetPer(unit)!.Value * unitsPerFoot, 9);
        Assert.Null(EditVocabulary.FeetPer("yard"));
        Assert.Null(EditVocabulary.FeetPer(null));
    }

    [Theory]
    [InlineData("Wireframe", "Wireframe")]
    [InlineData("Hidden Line", "HLR")]
    [InlineData("hidden_line", "HLR")]
    [InlineData("HLR", "HLR")]
    [InlineData("Shaded", "Shading")]
    [InlineData(" shaded with edges ", "ShadingWithEdges")]
    [InlineData("Consistent Colors", "FlatColors")]
    [InlineData("Consistent Colours", "FlatColors")] // Revit in British English
    [InlineData("consistent-colors", "FlatColors")]
    [InlineData("Textures", "Textures")]
    [InlineData("Realistic", "Realistic")]
    [InlineData("RealisticWithEdges", "RealisticWithEdges")]
    [InlineData("Ray Trace", null)]
    [InlineData("Undefined", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void VisualStyle_IsFoundByTheWordOfRevit_InAnySpelling(string? word, string? style) =>
        Assert.Equal(style, EditVocabulary.VisualStyle(word));

    [Fact]
    public void VisualStyles_HaveOneWordForEachStyle_AndTheWordFindsItAgain()
    {
        Assert.Equal(EditVocabulary.VisualStyles.Length, EditVocabulary.VisualStyles.Select(s => s.Style).Distinct().Count());
        Assert.All(EditVocabulary.VisualStyles, s => Assert.Equal(s.Style, EditVocabulary.VisualStyle(s.Word)));
        Assert.All(EditVocabulary.VisualStyles, s => Assert.Equal(s.Style, EditVocabulary.VisualStyle(s.Style)));
    }

    /// <summary>Tool, arguments, and what the error must say so the agent can correct the call.</summary>
    public static TheoryData<string, string, string> InvalidArguments => new()
    {
        { "model_set_values", """{}""", "'changes' must be a list" },
        { "model_set_values", """{"changes":[]}""", "'changes' must be a list" },
        { "model_set_values", """{"changes":["x"]}""", "'changes' must be a list" },
        { "model_set_values", """{"changes":[{"set":{"Comments":"A"}}]}""", "changes[0].ids" },
        { "model_set_values", """{"changes":[{"ids":["Wall"],"set":{"Comments":"A"}}]}""", "changes[0].ids" },
        { "model_set_values", """{"changes":[{"ids":[1],"set":{}}]}""", "changes[0].set" },
        { "model_set_values", """{"changes":[{"ids":[1],"set":{"A":1}},{"ids":[2],"parameters":{"A":1}}]}""", "changes[1] has unknown parameters; allowed: ids, set" },
        { "model_set_values", """{"changes":[{"ids":[1],"source":" "}]}""", "changes[0]: source must be a text" },
        { "model_set_values", """{"changes":[{"ids":[1],"set":"x","source":"row 4"}]}""", "changes[0].set must be an object" },
        { "model_create_elements", """{"items":[]}""", "'items' must be a list" },
        { "model_create_elements", """{"items":[{"points":[[0,0]]}]}""", "items[0].kind must be one of wall, pipe" },
        { "model_create_elements", """{"items":[{"kind":"carpet"}]}""", "(got 'carpet')" },
        { "model_create_elements", """{"items":[{"kind":"floor"},{"kind":"stair","points":[[0,0],[3000,0]]}]}""", "items[0] (floor) needs points; items[1] (stair) needs top_level" },
        { "model_create_elements", """{"items":[{"kind":"layered_type","name":"A","type":"B","layers":[{"material":"C","thickness":10}]}]}""", "units must say" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"wall","start":[0,0],"end":[1,1]}]}""", "unknown start, end; allowed: kind, points" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"family_instance","category":"OST_Doors","points":[[0,0]]}]}""", "items[0] (family_instance) needs type (or category and sizes" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"family_instance","type":"Door","points":[[0,0]],"sizes":[[650]]}]}""", "items[0] (family_instance): sizes of a door, window or other family must be [[width, height]]" },
        { "model_create_elements", """{"items":[{"kind":"family_instance","type":"Door","points":[[0,0]],"sizes":[[650,2000]]}]}""", "units must say" },
        { "model_create_elements", """{"items":[{"kind":"tag"},{"kind":"viewport","sheet":"A1"}]}""", "items[0] (tag) needs view, element; items[1] (viewport) needs view" },
        { "model_create_elements", """{"items":[{"kind":"pipe","points":[[0,0,0],[1,0,0]]}]}""", "units must say" },
        { "model_create_elements", """{"items":[{"kind":"level","elevation":3}]}""", "units must say" },
        { "model_create_elements", """{"units":"yard","items":[{"kind":"sheet"}]}""", "mm, cm, m, in, ft" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"wall","points":[[0,0],[1,0]],"location_line":"outside"}]}""", "items[0] (wall).location_line must be one of center, core_center, exterior, interior, core_exterior, core_interior" },
        { "model_create_elements", """{"items":[{"kind":"sheet","source":["row 4"]}]}""", "items[0] (sheet): source must be a text" },
        { "model_create_elements", """{"items":[{"kind":"sheet","opens_to":[0,1]}]}""", "units must say" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"level","units":"m","elevation":3}]}""", "use one unit for all items" },
        { "model_create_elements", """{"items":[{"kind":"view","view_type":"axonometric"}]}""", "view_type must be one of floor_plan" },
        { "model_create_elements", """{"items":[{"kind":"sheet","set":"x"}]}""", "set must be an object" },
        { "model_create_elements", """{"items":[{"kind":"solid"},{"kind":"family_type","type":"Desk"}]}""", "items[0] (solid) needs parts; items[1] (family_type) needs name" },
        { "model_create_elements", """{"items":[{"kind":"solid","parts":[{"shape":"box","size":[600,400,750]}]}]}""", "units must say" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"sheet"},{"kind":"solid","parts":[{"shape":"box","size":[600,400,750]},{"shape":"cylinder","radius":20}]}]}""", "items[1] (solid): parts[1] (cylinder): needs height" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"solid","parts":"none"}]}""", "items[0] (solid): 'parts' must list 1 to 200 shapes" },
        { "model_create_elements", """{"items":[{"kind":"fitting"},{"kind":"inline_part","type":"Valve","element":7}]}""", "items[0] (fitting) needs element; items[1] (inline_part) needs points" },
        { "model_create_elements", """{"items":[{"kind":"insulation","element":[7]},{"kind":"mep_type","type":"Standard"}]}""", "items[0] (insulation) needs thickness; items[1] (mep_type) needs name" },
        { "model_create_elements", """{"items":[{"kind":"insulation","element":[7],"thickness":25}]}""", "units must say" },
        { "model_create_elements", """{"items":[{"kind":"fitting","element":[7,8],"tolerance":25}]}""", "units must say" },
        { "model_create_elements", """{"items":[{"kind":"fitting","element":[7,8],"junction":"wye"}]}""", "items[0] (fitting).junction must be one of tee, takeoff" },
        { "model_create_elements", """{"items":[{"kind":"fitting","element":[7,8],"toward":"east"}]}""", "items[0] (fitting).toward must be the id of one element, or a point [x, y, z]" },
        { "model_create_elements", """{"items":[{"kind":"fitting","element":[7,8],"toward":[1000,0,3000]}]}""", "units must say" },
        { "model_create_elements", """{"items":[{"kind":"mep_type","type":"Standard","name":"PVC","routing":{"bend":"Elbow: Standard"}}]}""", "routing has unknown bend; it is {part: type name or id} with the parts segment, elbow, tee" },
        { "model_create_elements", """{"items":[{"kind":"mep_type","type":"Standard","name":"PVC","routing":"Elbow"}]}""", "items[0] (mep_type): routing must be an object" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"sleeve","category":"OST_PipeCurves"},{"kind":"hanger","type":"Clevis","element":[1]}]}""", "items[0] (sleeve) needs type, rule; items[1] (hanger) needs rule" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"sleeve","type":"S","rule":{"clearance":25,"sizes":[100]}}]}""", "items[0] (sleeve): needs the runs: element [ids] or category" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"sleeve","type":"S","element":[1],"points":[[0,0]],"rule":{"clearance":25,"sizes":[100]}}]}""", "takes no points" },
        { "model_create_elements", """{"items":[{"kind":"sleeve","type":"S","element":[1],"rule":{"clearance":25,"sizes":[100]}}]}""", "units must say" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"sleeve","type":"S","element":[1],"rule":{"clearance":25,"diameters":[100]}}]}""", "rule has unknown diameters; allowed: clearance, sizes" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"hanger","type":"stand-in","category":"OST_DuctCurves","rule":{"from_end":300}}]}""", "rule.spacing must be the largest distance" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","element":[7]},{"kind":"opening","points":[[0,0,0],[1,0,0],[1,1,0]]}]}""", "items[0] (opening): needs 1 point (the middle) and sizes" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","points":[[0,0],[900,0],[900,900]]}]}""", "needs element (the floor, roof or ceiling)" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","points":[[0,0]],"sizes":[[900,600]],"top_level":"L3"}]}""", "it needs level, where it starts" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","for":[7]}]}""", "for needs rule: {" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","for":[7],"sizes":[[300]],"rule":{"clearance":50,"shape":"oval"}}]}""", "leave out points and sizes; items[0] (opening): rule.shape must be one of rect, round" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","element":[7],"points":[[0,0,0]],"sizes":[[300]],"rule":{"clearance":50}}]}""", "rule goes with for" },
        { "model_create_elements", """{"items":[{"kind":"opening","element":[7],"points":[[0,0,0]],"sizes":[[300]]}]}""", "units must say" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"dimension","refs":[1,2]}]}""", "items[0] (dimension) needs view, points" },
        { "model_create_elements", """{"items":[{"kind":"circuit","element":[7]},{"kind":"circuit","element":[8],"panel":"DB1","rating":-1}]}""", "items[0] (circuit): needs panel (id or Panel Name of the board that feeds it), or circuit: the id of one to add to; items[1] (circuit): rating must be the amperes" },
        { "model_create_elements", """{"items":[{"kind":"distribution_system"},{"kind":"distribution_system","volts":[230,300],"panel":"DB1"}]}""", "items[1] (distribution_system): no net has 230 V to ground and 300 V between two lines" },
        { "model_create_elements", """{"items":[{"kind":"circuit","element":[7]}]}""", """Example: [{\"kind\":\"distribution_system\",\"volts\":[230,400]""" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"dimension","view":"L1","refs":["1:outside",2],"points":[[0,0],[9,9]]}]}""", "the face must be one of exterior, interior, core_exterior, core_interior, core_center, center, left, right, front, back, top, bottom; items[0] (dimension): takes 1 point" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"room"},{"kind":"space","all":true}]}""", "items[0] (room): needs 1 point inside closed walls, or all: true with level; items[1] (space): with all needs level" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"room","all":true,"level":"L1","number":"101"}]}""", "with all takes no points and no number" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","element":[7],"points":[[0,0,0]],"sizes":[[900]],"rule":{"shape":"rect"}}]}""", "sizes [[diameter]] is a round hole; a rectangular one is [[width, height]]" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","element":[7],"points":[[0,0,0]],"sizes":[[900,900]],"rule":{"shape":"round"}}]}""", "sizes [[width, height]] is a rectangular hole; a round one is [[diameter]], also in a wall" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"opening","element":[7],"points":[[0,0,0]],"sizes":[[900]],"rule":{"shape":"oval"}}]}""", "rule.shape must be one of rect, round" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"railing","level":"L1"},{"kind":"railing","points":[[0,0]]}]}""", "items[0-1] (railing): needs points, the path (2 and more), or element: a stair or ramp without railings" },
        { "model_create_elements", """{"items":[{"kind":"railing","element":[7]}]}""", "units must say" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"room_separation"},{"kind":"room_separation","points":[[0,0]]}]}""", "items[0] (room_separation) needs points; items[1] (room_separation): needs points, 2 and more" },
        { "model_create_elements", """{"units":"mm","items":[{"kind":"wall","points":[[0,0],[6000,0]],"level":"L1","top_offset":3000}]}""", "items[0] (wall): top_offset counts from top_level, which is missing: pass top_level too, or for a height of its own leave out top_offset and pass set {" },
        { "model_transform_elements", """{"action":"scale","ids":[1]}""", "'action' must be one of move, copy, rotate, delete" },
        { "model_transform_elements", """{"action":"delete","ids":[]}""", "ids must list" },
        { "model_transform_elements", """{"action":"move","ids":[1]}""", "move needs vector" },
        { "model_transform_elements", """{"action":"move","ids":[1],"vector":[1,0,0]}""", "units must say" },
        { "model_transform_elements", """{"action":"rotate","ids":[1]}""", "rotate needs angle" },
        { "model_transform_elements", """{"action":"attach_top","ids":[1]}""", "attach_top needs target" },
        { "model_transform_elements", """{"action":"flip_facing","ids":[1],"angle":180}""", "flip_facing takes ids only" },
        { "model_transform_elements", """{"action":"join","ids":[1]}""", "join needs target" },
        { "model_transform_elements", """{"action":"cut_joined","ids":[1],"vector":[0,0,1],"units":"mm"}""", "cut_joined takes ids and target only" },
        { "model_transform_elements", """{"action":"attach_base","ids":[1],"target":"Roof"}""", "'target' must be an integer" },
        { "model_transform_elements", """{"action":"detach","ids":[1],"target":[2,3]}""", "'target' must be an integer" },
        { "model_create_elements", """{"items":[{"kind":"schedule","category":"OST_Doors"}]}""", "items[0] (schedule) needs fields" },
        { "model_create_elements", """{"items":[{"kind":"schedule","category":"OST_Doors","fields":["Type"],"totals":["Count"]}]}""", "items[0] (schedule): totals 'Count' must be in fields" },
        { "view_change", """{}""", "'changes' must be a list" },
        { "view_change", """{"changes":[{"views":["Level 1"]}]}""", "changes[0] changes nothing: pass one of set, crop" },
        { "view_change", """{"changes":[{"views":["Level 1"],"crop":{"fit":["OST_Walls"],"margin":500}}]}""", "units must say" },
        { "view_change", """{"units":"mm","changes":[{"views":["Level 1"],"crop":"tight","hide":[]}]}""", "changes[0].crop must be on, off, fit" },
        { "project_set_position", """{"east_west":10}""", "units must say" },
        { "project_set_position", """{"true_north_angle":"north"}""", "'true_north_angle' must be a number" },
        { "doc_save", """{"save_as":"copy.rvt"}""", "absolute file path" },
        { "doc_save", """{"save_as":"C:\\x\\copy.dwg"}""", ".rvt" },
        { "doc_export", """{}""", "'format' must be one of pdf, dwg, ifc" },
        { "doc_export", """{"format":"pdf"}""", "pdf needs 'views'" },
        { "doc_export", """{"format":"dwg","views":[]}""", "dwg needs 'views'" },
    };

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public async Task InvalidArguments_AreRefusedBeforeReachingRevit_WithTheFix(string tool, string json, string expected)
    {
        // No fake Bridge listens on this pipe: reaching it would be DEPENDENCY_FAILED, not VALIDATION_FAILED.
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await Invoke(sp, tool, json);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains(expected, Text(r));
    }

    public static TheoryData<string> WriteToolNames => new(WriteTools);

    [Theory]
    [MemberData(nameof(WriteToolNames))]
    public async Task ADocumentOutsideTheSandbox_IsRefused_AndNeverChanged(string tool)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        using var stop = new CancellationTokenSource();
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 2, (_, _) => """{"title":"original","path":"C:\\Projects\\original.rvt","is_active":true}""", requests, stop.Token);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _, pipe);
        var r = await Invoke(sp, tool, ValidCalls[tool]);
        stop.Cancel();
        await Task.WhenAny(server, Task.Delay(2000));

        Assert.Equal(GatewayErrorCodes.SandboxViolation, r.ErrorCode);
        Assert.Equal("doc_info", Assert.Single(requests.ToArray()).Tool);
    }

    [Theory]
    [MemberData(nameof(WriteToolNames))]
    public async Task ASandboxCopy_IsForwarded_WithTheDocumentPinnedToItsVerifiedPath(string tool)
    {
        string? copy = null;
        var (r, forwarded) = await Forward(tool, ValidCalls[tool], paths => copy = Path.Combine(paths.RunsDir, "r1", "sub", "..", "model.rvt"));
        Assert.False(r.IsError, Text(r));
        Assert.Equal(Path.GetFullPath(copy!), forwarded.GetProperty("document").GetString());
        Assert.False(forwarded.TryGetProperty("pid", out _));
    }

    [Fact]
    public async Task SetValues_AcceptsOneChange_OneId_AndJsonSentAsText()
    {
        var expected = """[{"ids":[12],"set":{"Comments":"A"}}]""";
        foreach (var json in new[]
        {
            """{"changes":{"ids":12,"set":{"Comments":"A"}}}""",
            """{"changes":[{"id":12,"set":{"Comments":"A"}}]}""",
            """{"changes":"[{\"ids\":[12],\"set\":{\"Comments\":\"A\"}}]"}""",
            """{"changes":[{"ids":"[12]","set":"{\"Comments\":\"A\"}"}]}""",
        })
        {
            var (r, forwarded) = await Forward("model_set_values", json);
            Assert.False(r.IsError, Text(r));
            var change = Assert.Single(forwarded.GetProperty("changes").EnumerateArray());
            Assert.Equal(12, change.GetProperty("ids")[0].GetInt64());
            Assert.Equal("A", change.GetProperty("set").GetProperty("Comments").GetString());
            Assert.Equal(JsonDocument.Parse(expected).RootElement[0].EnumerateObject().Count(), change.EnumerateObject().Count());
        }
    }

    [Fact]
    public async Task Create_NormalizesTheWordsOfTheSchema()
    {
        var (r, forwarded) = await Forward("model_create_elements", """{"units":"MM","items":[{"kind":"Cable Tray","points":"[[0,0],[1000,0]]"},{"kind":"view","view_type":"Floor-Plan","level":"L1"}]}""");
        Assert.False(r.IsError, Text(r));
        Assert.Equal("mm", forwarded.GetProperty("units").GetString());
        var items = forwarded.GetProperty("items");
        Assert.Equal("cable_tray", items[0].GetProperty("kind").GetString());
        Assert.Equal(1000, items[0].GetProperty("points")[1][0].GetDouble());
        Assert.Equal("floor_plan", items[1].GetProperty("view_type").GetString());
    }

    [Fact]
    public async Task Create_ForwardsAPipeSystem_WithEarlierItemsByIndex_AndListsSentAsText()
    {
        var (r, forwarded) = await Forward("model_create_elements", """
            {"units":"mm","items":[
              {"kind":"mep type","type":"Standard","name":"Steel","junction":"Takeoff","routing":"{\"elbow\":\"Elbow: Standard\",\"tee\":[11,12]}"},
              {"kind":"pipe","type":"Steel","points":[[0,0,3000],[4000,0,3000],[8000,0,3000]],"sizes":"[[100],[80]]","slope":1,"any_size":true},
              {"kind":"pipe","type":"Steel","points":[[2000,0,3000],[2000,3000,3000]],"element":"[77]"},
              {"kind":"fitting","element_items":"[1,2]","tolerance":20},
              {"kind":"inline_part","type":"Valve: 100","element_items":1,"points":[[1000,0]],"rotation":90},
              {"kind":"insulation","element_items":[1,2],"thickness":25},
              {"kind":"cap","element_items":[2]},
              {"kind":"fitting","element":[5,6,7],"toward":"[9000,0,3000]"},
              {"kind":"fitting","element":[5,6,7],"toward":6}]}
            """);
        Assert.False(r.IsError, Text(r));
        var items = forwarded.GetProperty("items");
        Assert.Equal("mep_type", items[0].GetProperty("kind").GetString());
        Assert.Equal("takeoff", items[0].GetProperty("junction").GetString());
        Assert.Equal(12, items[0].GetProperty("routing").GetProperty("tee")[1].GetInt32());
        Assert.Equal(80, items[1].GetProperty("sizes")[1][0].GetInt32());
        Assert.Equal(77, items[2].GetProperty("element")[0].GetInt32());
        Assert.Equal(2, items[3].GetProperty("element_items")[1].GetInt32());
        Assert.Equal(1, items[4].GetProperty("element_items").GetInt32());
        Assert.Equal(9000, items[7].GetProperty("toward")[0].GetInt32());
        Assert.Equal(6, items[8].GetProperty("toward").GetInt32());
    }

    [Fact]
    public async Task Create_ForwardsHowAWallLiesAndADoorOpens()
    {
        var (r, forwarded) = await Forward("model_create_elements", """
            {"units":"mm","items":[
              {"kind":"wall","points":[[0,0],[5000,0]],"location_line":"Core-Exterior","top_level":"Level 2","top_offset":-250,"flip":true,"source":"plan A-101"},
              {"kind":"family_instance","type":"Door","points":[[1000,0]],"opens_to":"[1000,900]","hinge_at":[600,0]}
            ]}
            """);
        Assert.False(r.IsError, Text(r));
        var items = forwarded.GetProperty("items");
        Assert.Equal("core_exterior", items[0].GetProperty("location_line").GetString());
        Assert.Equal(-250, items[0].GetProperty("top_offset").GetDouble());
        Assert.True(items[0].GetProperty("flip").GetBoolean());
        Assert.Equal("plan A-101", items[0].GetProperty("source").GetString());
        Assert.Equal(900, items[1].GetProperty("opens_to")[1].GetDouble());
        Assert.Equal(600, items[1].GetProperty("hinge_at")[0].GetDouble());
    }

    [Fact]
    public async Task SetValues_TakesASourceWithOrWithoutValues()
    {
        var (r, forwarded) = await Forward("model_set_values", """{"changes":[{"ids":[12],"source":"client, 26 Dec"},{"ids":[13],"set":{"Width":900},"source":"door schedule row 4"}]}""");
        Assert.False(r.IsError, Text(r));
        var changes = forwarded.GetProperty("changes");
        Assert.Equal("client, 26 Dec", changes[0].GetProperty("source").GetString());
        Assert.False(changes[0].TryGetProperty("set", out _));
        Assert.Equal("door schedule row 4", changes[1].GetProperty("source").GetString());
    }

    [Fact]
    public async Task Create_AcceptsHolesLayersEdgesAndColorSentAsText()
    {
        var (r, forwarded) = await Forward("model_create_elements", """
            {"units":"mm","items":[
              {"kind":"material","name":"Clay","color":"[201,167,108]"},
              {"kind":"layered_type","name":"Clay wall","type":"Generic - 200mm","layers":"[{\"material\":\"Clay\",\"thickness\":150}]"},
              {"kind":"Floor","points":[[0,0],[4000,0],[4000,3000]],"holes":"[[[2000,500],[3000,500],[3000,1000]]]"},
              {"kind":"roof","points":[[0,0],[4000,0],[4000,3000]],"slope_edges":"[0,2]"}
            ]}
            """);
        Assert.False(r.IsError, Text(r));
        var items = forwarded.GetProperty("items");
        Assert.Equal(201, items[0].GetProperty("color")[0].GetInt32());
        Assert.Equal(150, items[1].GetProperty("layers")[0].GetProperty("thickness").GetDouble());
        Assert.Equal("floor", items[2].GetProperty("kind").GetString());
        Assert.Equal(3000, items[2].GetProperty("holes")[0][1][0].GetDouble());
        Assert.Equal(2, items[3].GetProperty("slope_edges")[1].GetInt32());
    }

    [Fact]
    public async Task Create_ForwardsTheTurnAndPartsOfASolid_AsTheyAre_AlsoWhenSentAsText()
    {
        const string part = """{"shape":"cylinder","center":[0,0,330],"size":[660,45,660],"material":"Rubber"}""";
        foreach (var parts in new[] { $"[{part}]", JsonSerializer.Serialize($"[{part}]") })
        {
            var (r, forwarded) = await Forward("model_create_elements", $$"""
                {"units":"mm","items":[{"kind":"Solid","name":"Wheel","category":"Entourage","points":[[1000,2000,0]],"rotation":-45,"material":"Steel","parts":{{parts}}}]}
                """);
            Assert.False(r.IsError, Text(r));
            var item = forwarded.GetProperty("items")[0];
            Assert.Equal("solid", item.GetProperty("kind").GetString());
            Assert.Equal(-45, item.GetProperty("rotation").GetDouble());
            Assert.Equal("Entourage", item.GetProperty("category").GetString());
            Assert.Equal("Steel", item.GetProperty("material").GetString());
            Assert.Equal(part, Assert.Single(item.GetProperty("parts").EnumerateArray()).GetRawText());
        }
    }

    [Fact]
    public async Task Create_ForwardsSleevesAndHangers_WithTheirRule_AlsoWhenSentAsText()
    {
        const string rule = """{"clearance":25,"sizes":[[90,100],[130,150]],"params":{"diameter":"スリーブ径"}}""";
        foreach (var sent in new[] { rule, JsonSerializer.Serialize(rule) })
        {
            var (r, forwarded) = await Forward("model_create_elements", $$"""
                {"units":"mm","items":[
                  {"kind":"Sleeve","type":"Sleeve: Round","element":"[11,12]","hosts":"[\"OST_Walls\"]","rule":{{sent}} },
                  {"kind":"hanger","type":"stand-in","category":"OST_PipeCurves","level":"L1","rule":{"spacing":2000} }
                ]}
                """);
            Assert.False(r.IsError, Text(r));
            var items = forwarded.GetProperty("items");
            Assert.Equal("sleeve", items[0].GetProperty("kind").GetString());
            Assert.Equal(12, items[0].GetProperty("element")[1].GetInt32());
            Assert.Equal("OST_Walls", items[0].GetProperty("hosts")[0].GetString());
            Assert.Equal(130, items[0].GetProperty("rule").GetProperty("sizes")[1][0].GetInt32());
            Assert.Equal("スリーブ径", items[0].GetProperty("rule").GetProperty("params").GetProperty("diameter").GetString());
            Assert.Equal(2000, items[1].GetProperty("rule").GetProperty("spacing").GetInt32());
        }
    }

    [Fact]
    public async Task Create_ForwardsTheKindsOfAShopDrawing_AlsoWhenListsComeAsText()
    {
        var (r, forwarded) = await Forward("model_create_elements", """
            {"units":"mm","items":[
              {"kind":"opening","for":"[11,12]","rule":"{\"clearance\":50,\"step\":50}"},
              {"kind":"opening","element":7,"points":[4000,0,1200],"sizes":[[400,200]]},
              {"kind":"opening","level":"L1","top_level":"L3","points":[[0,0],[900,0],[900,900]]},
              {"kind":"Dimension","view":"L1","refs":"[\"1:exterior\",2]","points":[[0,-1500]]},
              {"kind":"room","points":[[1000,1000]],"level":"L1","name":"Office","number":"101","top_offset":2700},
              {"kind":"space","all":true,"level":"L1"}
            ]}
            """);
        Assert.False(r.IsError, Text(r));
        var items = forwarded.GetProperty("items");
        Assert.Equal(12, items[0].GetProperty("for")[1].GetInt32());
        Assert.Equal(50, items[0].GetProperty("rule").GetProperty("step").GetInt32());
        Assert.Equal("dimension", items[3].GetProperty("kind").GetString());
        Assert.Equal("1:exterior", items[3].GetProperty("refs")[0].GetString());
    }

    [Fact]
    public async Task Create_ForwardsRailings_SeparationLines_AndTheShapeOfAHoleAtAPoint()
    {
        var (r, forwarded) = await Forward("model_create_elements", """
            {"units":"mm","items":[
              {"kind":"railing","level":"L1","elevation":100,"points":[[0,0],[3000,0],[3000,2000]],"type":"Railing 1000"},
              {"kind":"Railing","element":7},
              {"kind":"Room Separation","level":"L1","points":[[0,0],[3000,0]]},
              {"kind":"opening","element":7,"points":[4000,0,1200],"sizes":[[900]],"rule":{"shape":"Round"}},
              {"kind":"opening","element":7,"points":[4000,0,1200],"sizes":[700,2000],"rule":"{\"shape\":\"rect\"}"},
              {"kind":"wall","points":[[0,0],[6000,0]],"level":"L1","top_offset":0},
              {"kind":"wall","points":[[0,0],[6000,0]],"level":"L1","top_level":"L2","top_offset":-300}
            ]}
            """);
        Assert.False(r.IsError, Text(r));
        var items = forwarded.GetProperty("items");
        Assert.Equal("railing", items[1].GetProperty("kind").GetString());
        Assert.Equal("room_separation", items[2].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task TheSchema_SaysThatARoundHoleAtAPoint_IsADiameter()
    {
        // An agent read "shape: rect|round" of the rule, was refused, and took wall openings for rectangular only.
        await using var sp = TestGateway.BuildProvider(out _);
        Assert.True(sp.GetRequiredService<ToolRegistry>().TryGet("model_create_elements", out var tool));
        var item = tool.InputSchema.GetProperty("properties").GetProperty("items").GetProperty("items").GetProperty("properties");
        Assert.Contains("round", item.GetProperty("sizes").GetProperty("description").GetString());
        Assert.Contains("wall", item.GetProperty("sizes").GetProperty("description").GetString());
        Assert.Contains("middle", item.GetProperty("parts").GetProperty("description").GetString()!.Split("tilt")[1]);
    }

    [Fact]
    public async Task Create_ForwardsAFamilyType_WithoutUnits_WhenNoLengthOfTheCallNeedsThem()
    {
        var (r, forwarded) = await Forward("model_create_elements", """{"items":[{"kind":"Family Type","type":"Desk: Small","name":"Large","set":{"Width":"1600 mm"}}]}""");
        Assert.False(r.IsError, Text(r));
        var item = forwarded.GetProperty("items")[0];
        Assert.Equal("family_type", item.GetProperty("kind").GetString());
        Assert.Equal("1600 mm", item.GetProperty("set").GetProperty("Width").GetString());
        Assert.False(forwarded.TryGetProperty("units", out _));
    }

    [Fact]
    public async Task ViewChange_ForwardsListsAndObjectsThatCameAsText_AndNeedsNoUnitsWithoutALength()
    {
        var (r, forwarded) = await Forward("view_change", """{"units":"MM","changes":"[{\"views\":[\"Level 1\",12],\"crop\":{\"fit\":[\"OST_Walls\"],\"margin\":500}}]"}""");
        Assert.False(r.IsError, Text(r));
        Assert.Equal("mm", forwarded.GetProperty("units").GetString());
        Assert.Equal(500, forwarded.GetProperty("changes")[0].GetProperty("crop").GetProperty("margin").GetInt32());

        (r, forwarded) = await Forward("view_change", """{"changes":[{"views":"[\"A-101\"]","set":"{\"template\":\"none\"}","crop":"fit"}]}""");
        Assert.False(r.IsError, Text(r));
        var change = forwarded.GetProperty("changes")[0];
        Assert.Equal("A-101", Assert.Single(change.GetProperty("views").EnumerateArray()).GetString());
        Assert.Equal("none", change.GetProperty("set").GetProperty("template").GetString());
        Assert.Equal("fit", change.GetProperty("crop").GetString());
        Assert.False(forwarded.TryGetProperty("units", out _));
    }

    [Fact]
    public async Task Create_ForwardsASchedule_AndAsksForUnitsOnlyForItsPlaceOnASheet()
    {
        var (r, forwarded) = await Forward("model_create_elements", """{"items":[{"kind":"Schedule","category":"OST_Doors","fields":"[\"Type\",\"Width\"]","filters":[{"name":"Width","op":"gt","value":900,"units":"mm"}],"group_by":["Type"]}]}""");
        Assert.False(r.IsError, Text(r));
        var item = forwarded.GetProperty("items")[0];
        Assert.Equal("schedule", item.GetProperty("kind").GetString());
        Assert.Equal(["Type", "Width"], Words(item, "fields"));
        Assert.Equal(["Type"], Words(item, "group_by"));

        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var placed = await Invoke(sp, "model_create_elements", """{"items":[{"kind":"schedule","category":"OST_Doors","fields":["Type"],"sheet":"A-101","points":[[20,270]]}]}""");
        Assert.Contains("units must say", Text(placed));

        static IEnumerable<string?> Words(JsonElement of, string name) => of.GetProperty(name).EnumerateArray().Select(w => w.GetString());
    }

    [Theory]
    [InlineData("""{"action":"Attach Top","ids":[12,13],"target":40}""", "attach_top", 40L)]
    [InlineData("""{"action":"attach-base","ids":[12],"target":"40"}""", "attach_base", 40L)]
    [InlineData("""{"action":"detach","ids":[12],"target":40}""", "detach", 40L)]
    [InlineData("""{"action":"detach","ids":[12]}""", "detach", null)]
    [InlineData("""{"action":"join","ids":[12],"target":40}""", "join", 40L)]
    [InlineData("""{"action":"unjoin","ids":[12]}""", "unjoin", null)]
    [InlineData("""{"action":"Cut Joined","ids":[12,13]}""", "cut_joined", null)]
    [InlineData("""{"action":"cut-joined","ids":[12],"target":"40"}""", "cut_joined", 40L)]
    public async Task Transform_ForwardsAttachmentsAndJoins_WithoutAskingForUnits(string json, string action, long? target)
    {
        var (r, forwarded) = await Forward("model_transform_elements", json);
        Assert.False(r.IsError, Text(r));
        Assert.Equal(action, forwarded.GetProperty("action").GetString());
        Assert.Equal(target, forwarded.TryGetProperty("target", out var id) ? long.Parse(id.ToString()) : null);
        Assert.False(forwarded.TryGetProperty("units", out _));
    }

    [Fact]
    public async Task Create_AcceptsTheUnitInTheItems_WhenItIsTheSameForAll()
    {
        var (r, forwarded) = await Forward("model_create_elements", """{"items":[{"kind":"pipe","units":"mm","points":[[0,0],[1000,0]]},{"kind":"level","units":"MM","elevation":3000}]}""");
        Assert.False(r.IsError, Text(r));
        Assert.Equal("mm", forwarded.GetProperty("units").GetString());
        Assert.All(forwarded.GetProperty("items").EnumerateArray(), i => Assert.False(i.TryGetProperty("units", out _)));
    }

    [Fact]
    public async Task Create_ForwardsThatTheBeamsCutTheWall()
    {
        var (r, forwarded) = await Forward("model_create_elements", """{"items":[{"kind":"wall","units":"mm","points":[[0,0],[1000,0]],"beams_cut":true}]}""");
        Assert.False(r.IsError, Text(r));
        Assert.True(forwarded.GetProperty("items")[0].GetProperty("beams_cut").GetBoolean());
    }

    [Fact]
    public async Task Save_AsANewFile_StaysInTheSandbox_AndNeverReplacesAFile()
    {
        await using (var sp = BridgeGatewayToolsTests.BuildGateway(out var paths))
        {
            var outside = await Invoke(sp, "doc_save", JsonSerializer.Serialize(new { save_as = @"C:\Projects\original.rvt" }));
            Assert.Equal(GatewayErrorCodes.SandboxViolation, outside.ErrorCode);

            var taken = Path.Combine(paths.RunsDir, "taken.rvt");
            await File.WriteAllTextAsync(taken, "model");
            var conflict = await Invoke(sp, "doc_save", JsonSerializer.Serialize(new { save_as = taken }));
            Assert.Equal(GatewayErrorCodes.Conflict, conflict.ErrorCode);
        }

        string? target = null;
        var (r, forwarded) = await Forward("doc_save", null, paths => target = Path.Combine(paths.RunsDir, "r1", "model.rvt"), paths => JsonSerializer.Serialize(new { save_as = Path.Combine(paths.RunsDir, "r1", "x", "..", "edited.rvt") }));
        Assert.False(r.IsError, Text(r));
        Assert.Equal(Path.Combine(Path.GetDirectoryName(target)!, "edited.rvt"), forwarded.GetProperty("save_as").GetString());
    }

    [Fact]
    public async Task Export_WritesIntoTheRunsEvidence_AndRecordsTheFiles_WithoutASandboxProbe()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        string? pdf = null;
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 1, (_, args) =>
        {
            pdf = Path.Combine(args.GetProperty("folder").GetString()!, "A-101.pdf");
            File.WriteAllText(pdf, "%PDF");
            return JsonSerializer.Serialize(new { format = "pdf", files = new[] { new { path = pdf, bytes = 4 } }, count = 1 });
        }, requests);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe);
        var run = Directory.CreateDirectory(Path.Combine(paths.RunsDir, "2026-12", "run1")).FullName;
        await File.WriteAllTextAsync(Path.Combine(run, "run.json"), "{}");
        sp.GetRequiredService<RevitAgent.Core.Sandbox.EvidenceService>().SetPidRun(Pid, run);

        var r = await Invoke(sp, "doc_export", """{"format":"PDF","views":["A-101"]}""");
        await server;

        Assert.False(r.IsError, Text(r));
        var call = Assert.Single(requests.ToArray()); // a read tool: no doc_info probe
        Assert.Equal("doc_export", call.Tool);
        Assert.Equal("pdf", call.Args.GetProperty("format").GetString());
        Assert.Equal(Path.Combine(run, "evidence", "exports"), call.Args.GetProperty("folder").GetString());
        var index = await File.ReadAllLinesAsync(Path.Combine(run, "evidence", "index.jsonl"));
        var line = JsonDocument.Parse(Assert.Single(index)).RootElement;
        Assert.Equal(pdf, line.GetProperty("file").GetString());
        Assert.Equal("export", line.GetProperty("kind").GetString());
        Assert.Equal("doc_export", line.GetProperty("tool").GetString());
    }

    [Fact]
    public async Task Export_ToAFolderOutsideRunsAndCaptures_IsRefused()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await Invoke(sp, "doc_export", JsonSerializer.Serialize(new { format = "ifc", folder = @"C:\Projects\out" }));
        Assert.Equal(GatewayErrorCodes.SandboxViolation, r.ErrorCode);
        Assert.False(Directory.Exists(@"C:\Projects\out"));
    }

    private static string? Text(ToolResult r) => (r.Content[0] as TextContent)?.Text;

    private static Task<ToolResult> Invoke(ServiceProvider sp, string tool, string json)
    {
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        args["pid"] = JsonSerializer.SerializeToElement(Pid);
        return sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
    }

    /// <summary>Calls <paramref name="tool"/> on an open sandbox copy and returns the arguments the Bridge received after the doc_info probe.</summary>
    private static async Task<(ToolResult Result, JsonElement Forwarded)> Forward(string tool, string? json, Func<AgentPaths, string>? copy = null, Func<AgentPaths, string>? jsonFor = null)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        string? path = null;
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 2, (name, _) => name == "doc_info"
            ? JsonSerializer.Serialize(new { title = "model", path, is_active = true })
            : """{"done":true}""", requests);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe);
        path = copy?.Invoke(paths) ?? Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var r = await Invoke(sp, tool, json ?? jsonFor!(paths));
        Assert.False(r.IsError, Text(r));
        await server;
        var calls = requests.ToArray();
        Assert.Equal(new[] { "doc_info", tool }, calls.Select(c => c.Tool));
        return (r, calls[1].Args);
    }
}
