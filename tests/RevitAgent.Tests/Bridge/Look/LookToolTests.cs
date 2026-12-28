using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Look;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Mcp;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>view_export_image as the gateway exposes it: a view as it is (unchanged), and a close look at elements.</summary>
public class LookToolTests
{
    private const int Pid = 616161;

    [Fact]
    public async Task IsAReadToolOfTheCoreProfile_WhoseWordsMatchTheBridge()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        Assert.True(sp.GetRequiredService<ToolRegistry>().TryGet("view_export_image", out var tool));
        Assert.Equal(ToolPermission.Read, tool.Permission);
        Assert.Contains("view_export_image", ToolProfiles.CoreTools);
        var properties = tool.InputSchema.GetProperty("properties");
        Assert.Equal(LookWords.From, properties.GetProperty("from").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.All(LookWords.Arguments, a => Assert.True(properties.TryGetProperty(a, out _), a));
    }

    [Theory]
    [InlineData("""{"from":"section"}""", "from only goes with ids")]
    [InlineData("""{"ids":[],"detail":"fine","style":"shaded"}""", "detail, style only go with ids")]
    [InlineData("""{"ids":[5],"view_id":7}""", "not both")]
    [InlineData("""{"ids":["door"]}""", "'ids' must be a list of integers")]
    [InlineData("""{"ids":[5],"from":"north"}""", "'from' must be one of plan, top, front, back, left, right, 3d, section")]
    [InlineData("""{"ids":[5],"detail":"high"}""", "detail must be one of coarse, medium, fine")]
    [InlineData("""{"ids":[5],"style":"pretty"}""", "style must be one of")]
    [InlineData("""{"ids":[5],"from":"section","look":"sideways"}""", "look must be one of across, along; or a direction [x,y]")]
    [InlineData("""{"ids":[5],"from":"section","look":[0,1]}""", "'look' must be a string")]
    [InlineData("""{"ids":[5],"from":"front","look":"along"}""", "look only goes with from section")]
    [InlineData("""{"ids":[5],"margin":200}""", "units is required with points and margin (mm, cm, m, in, ft)")]
    [InlineData("""{"ids":[5],"margin":200,"units":"yard"}""", "units must be one of mm, cm, m, in, ft")]
    [InlineData("""{"points":[[1],[2,3]],"units":"mm"}""", "points must be a list of [x,y,z]")]
    [InlineData("""{"ids":[5],"element_ids":[6]}""", "ids")]
    public async Task Mistakes_AreAnsweredWithoutRevit(string arguments, string expected)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await Call(sp, arguments);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains(expected, r.Structured!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AViewAsItIs_GoesToTheBridgeAndComesBackAsBefore()
    {
        var (args, r, _) = await Export("""{"view_id":7}""", (g, _) => PictureFrameTests.Border(g, 0, 0, 100, 100, 2), "\"view_id\":7,\"view_name\":\"Level 1\"");
        Assert.Equal(["pixel_width", "save_path", "view_id"], args.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(1600, args.GetProperty("pixel_width").GetInt32());
        Assert.False(r.IsError);
        Assert.Empty(r.Content.OfType<ImageContent>());
        Assert.Equal(["path", "view_id", "view_name"], r.Structured!.Value.EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public async Task ValuesSentAsText_ReachTheBridgeAsTheyAreMeant()
    {
        var (args, _, _) = await Export("""{"ids":"[5,6]","from":"Section","look":"[0,1]","margin":300,"units":"mm","detail":"Coarse","name":""}""", (_, _) => { }, "\"x\":1");
        Assert.Equal("[5,6]", args.GetProperty("ids").GetRawText());
        Assert.Equal("[0,1]", args.GetProperty("look").GetRawText());
        Assert.Equal(("section", "coarse"), (args.GetProperty("from").GetString(), args.GetProperty("detail").GetString()));
        Assert.Equal(1200, args.GetProperty("pixel_width").GetInt32());
        (args, _, _) = await Export("""{"points":[0,0,3000],"units":"mm"}""", (_, _) => { }, "\"x\":1");
        Assert.Equal("[[0,0,3000]]", args.GetProperty("points").GetRawText());
        Assert.Equal("plan", args.GetProperty("from").GetString());
    }

    [Fact]
    public async Task ACloseLook_ShowsThePicture_ItsScale_AndWhatIsHiddenInIt()
    {
        // 4 x 2 m in 1000 x 500 pixels: element 5 is drawn in the colour of the highlight, 6 stands behind something grey, 7 is a room
        const string Answer = """"
            "from":"front","frame":{"left_bottom":[0,0,0],"right_top":[4000,0,2000],"width":4000,"height":2000,"units":"mm"},"highlight":[230,0,150],
            "visible":[{"id":5,"category":"Doors","box":[400,400,1200,1600],"highlighted":true},{"id":6,"category":"Pipes","box":[2000,400,2400,800],"highlighted":true},{"id":7,"category":"Rooms","box":[2800,400,3600,800],"highlighted":false}],
            "not_visible":[{"ids":[8],"reason":"it lies above the cut"}],"model_unchanged":true
            """";
        var (_, r, png) = await Export("""{"ids":[5,6,7,8],"from":"front"}""", (g, ink) =>
        {
            PictureFrameTests.Border(g, 20, 30, 1000, 500, 2);
            g.DrawRectangle(ink, 120, 130, 200, 300);
            g.FillRectangle(Brushes.Gray, 500, 300, 200, 150);
        }, Answer);
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal(png, Assert.Single(r.Content.OfType<ImageContent>()).Data);
        var answer = r.Structured!.Value;
        Assert.InRange(answer.GetProperty("frame").GetProperty("mm_per_pixel").GetDouble(), 3.98, 4.02);
        var visible = answer.GetProperty("visible").EnumerateArray().ToList();
        Assert.Equal([5, 7], visible.Select(v => v.GetProperty("id").GetInt32()));
        Assert.All(visible[0].GetProperty("at").EnumerateArray().Select(v => v.GetInt32()).Zip([120, 130, 320, 430]), p => Assert.InRange(p.First, p.Second - 1, p.Second + 1));
        Assert.False(visible[0].TryGetProperty("box", out _));
        var hidden = answer.GetProperty("not_visible").EnumerateArray().ToList();
        Assert.Equal([8, 6], hidden.Select(h => h.GetProperty("ids")[0].GetInt32()));
        Assert.Contains("something stands before it", hidden[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.False(answer.TryGetProperty("notes", out _));
    }

    /// <summary>With ids and points the answer shows that the points counted: where their area is in the picture.</summary>
    [Fact]
    public async Task TheAreaOfThePoints_HasItsPlaceInThePicture()
    {
        const string Answer = """"
            "frame":{"width":4000,"height":2000,"units":"mm"},"visible":[],"not_visible":[],"area":{"box":[400,400,1200,1600]}
            """";
        var (_, r, _) = await Export("""{"ids":[5],"points":[[0,0,0],[800,1200,0]],"units":"mm"}""", (g, _) => PictureFrameTests.Border(g, 20, 30, 1000, 500, 2), Answer);
        var area = r.Structured!.Value.GetProperty("area");
        Assert.False(area.TryGetProperty("box", out _));
        Assert.All(area.GetProperty("at").EnumerateArray().Select(v => v.GetInt32()).Zip([120, 130, 320, 430]), p => Assert.InRange(p.First, p.Second - 1, p.Second + 1));

        (_, r, _) = await Export("""{"ids":[5],"points":[[0,0,0],[800,1200,0]],"units":"mm"}""", (_, _) => { }, Answer);
        Assert.False(r.Structured!.Value.TryGetProperty("area", out _)); // no frame in the picture: no place
    }

    [Fact]
    public async Task WithoutAFrameInThePicture_NoScaleIsGiven_AndNothingIsCalledHidden()
    {
        const string Answer = """"
            "frame":{"width":4000,"height":2000,"units":"mm"},"highlight":[230,0,150],"visible":[{"id":5,"box":[400,400,1200,1600],"highlighted":true}],"not_visible":[]
            """";
        var (_, r, _) = await Export("""{"ids":[5]}""", (g, _) => g.FillRectangle(Brushes.Gray, 500, 300, 200, 150), Answer);
        var answer = r.Structured!.Value;
        Assert.False(answer.GetProperty("frame").TryGetProperty("mm_per_pixel", out _));
        Assert.Contains("do not measure", answer.GetProperty("notes")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(5, Assert.Single(answer.GetProperty("visible").EnumerateArray()).GetProperty("id").GetInt32());
    }

    // ---- which models ----

    /// <summary>An original gets no transaction, not even one that is rolled back: the call ends at the gateway, after it asked which file it is.</summary>
    [Theory]
    [InlineData("""{"ids":[5],"document":"model"}""", """{"title":"model","path":"C:\\Projects\\model.rvt","is_active":true}""")]
    [InlineData("""{"points":[[0,0,0],[4000,3000,0]],"units":"mm","document":"model"}""", """{"title":"model","path":"\\\\server\\share\\model.rvt"}""")]
    [InlineData("""{"ids":[5],"from":"3d","document":"model"}""", """{"title":"Project1","path":""}""")] // never saved
    public async Task ACloseLook_AtAnOriginal_IsRefused_AndNeverReachesRevit(string arguments, string docInfo)
    {
        var (r, calls) = await Ask(arguments, _ => docInfo);
        Assert.Equal(GatewayErrorCodes.SandboxViolation, r.ErrorCode);
        var message = r.Structured!.Value.GetProperty("message").GetString();
        Assert.Contains("sandbox copies only", message, StringComparison.Ordinal);
        Assert.EndsWith(LookWords.WayOut, message, StringComparison.Ordinal);
        var call = Assert.Single(calls);
        Assert.Equal("doc_info", call.Tool);
        Assert.Equal("model", call.Args.GetProperty("document").GetString());
    }

    [Fact]
    public async Task ACloseLook_AtACopy_IsPinnedToTheFileThatWasChecked()
    {
        string? copy = null;
        var (r, calls) = await Ask("""{"ids":[5],"document":"model"}""", paths => JsonSerializer.Serialize(new { title = "model", path = copy = Path.Combine(paths.RunsDir, "r1", "model.rvt") }));
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal(["doc_info", "view_export_image"], calls.Select(c => c.Tool));
        Assert.Equal(copy, calls[1].Args.GetProperty("document").GetString());
    }

    /// <summary>Exporting a view that exists only reads, so every model may be looked at, without asking which file it is.</summary>
    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"view_id":7,"document":"model"}""")]
    [InlineData("""{"name":"Level 1","ids":[],"points":null}""")]
    public async Task AViewAsItIs_IsExportedFromEveryModel(string arguments)
    {
        var (r, calls) = await Ask(arguments, _ => """{"title":"model","path":"C:\\Projects\\model.rvt"}""");
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal("view_export_image", Assert.Single(calls).Tool);
    }

    /// <summary>The owner's switch "Edit copies only" is about the changing tools: a tool that reads gets no transaction in an original without it either.</summary>
    [Fact]
    public async Task TheOwnersSwitch_DoesNotLetALookIntoAnOriginal()
    {
        var (r, calls) = await Ask("""{"ids":[5]}""", _ => """{"title":"model","path":"C:\\Projects\\model.rvt"}""", sp =>
        {
            var policy = sp.GetRequiredService<RevitAgent.Core.Policy.GatewayPolicy>();
            policy.EnforceSandbox = false;
            policy.AllowAuto(TimeSpan.FromHours(1));
        });
        Assert.Equal(GatewayErrorCodes.SandboxViolation, r.ErrorCode);
        Assert.Equal("doc_info", Assert.Single(calls).Tool);
    }

    /// <summary>What the Bridge checks once more in a Revit that the gateway launched.</summary>
    [Theory]
    [InlineData(@"C:\Data\runs\r1\copy.rvt", null)]
    [InlineData(@"C:\Projects\Tower\central.rvt", "outside the gateway sandbox")]
    [InlineData(@"C:\Data\runs\..\original.rvt", "outside the gateway sandbox")]
    [InlineData("", "no file path")]
    [InlineData(null, "no file path")]
    public void TheBridge_KnowsTheSandboxToo(string? file, string? refusal)
    {
        var guard = SandboxSaveGuard.FromEnvironment(n => n == SandboxSaveGuard.LaunchedVariable ? "1" : @"C:\Data\runs")!;
        if (refusal is null)
        {
            Assert.Null(guard.ChangeRefusal(file));
        }
        else
        {
            Assert.Contains(refusal, guard.ChangeRefusal(file), StringComparison.Ordinal);
        }
    }

    /// <summary>A copy detached from its central model has no file until it is saved; the file it was opened from says what it is.</summary>
    [Theory]
    [InlineData("", @"C:\Data\runs\r1\copy.rvt", true)]
    [InlineData(null, @"C:\Projects\Tower\central.rvt", false)]
    [InlineData(@"C:\Projects\Tower\central.rvt", @"C:\Data\runs\r1\copy.rvt", false)] // its own file counts
    [InlineData("", null, false)]
    public void ForADetachedCopy_TheFileItWasOpenedFromCounts(string? file, string? openedFrom, bool mayChange)
    {
        var refusal = new SandboxSaveGuard([@"C:\Data\runs"]).ChangeRefusal(file, openedFrom);
        Assert.Equal(mayChange, refusal is null);
        if (refusal is not null)
        {
            var error = SandboxSaveGuard.ChangeError("model_set_values", "Tower", refusal);
            Assert.Contains("nothing was changed", error, StringComparison.Ordinal);
            Assert.Contains(refusal, error, StringComparison.Ordinal);
            Assert.Contains("sandbox_copy_model", error, StringComparison.Ordinal); // the way out
        }
    }

    /// <summary>Calls the tool with a Bridge that has the document <paramref name="docInfo"/> open, and returns every request it got.</summary>
    private static async Task<(ToolResult Result, List<(string Tool, JsonElement Args)> Calls)> Ask(string arguments, Func<AgentPaths, string> docInfo, Action<IServiceProvider>? setUp = null, Func<JsonElement, string>? export = null)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        AgentPaths? paths = null;
        using var stop = new CancellationTokenSource();
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 2, (tool, args) => tool == "doc_info" ? docInfo(paths!) : export?.Invoke(args) ?? """{"x":1}""", requests, stop.Token);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out paths, pipe);
        setUp?.Invoke(sp);
        var result = await Call(sp, arguments);
        stop.Cancel();
        await Task.WhenAny(server, Task.Delay(2000));
        return (result, requests.ToList());
    }

    /// <summary>Runs the tool on a sandbox copy with a Bridge that writes a picture of 1040 x 560 pixels to save_path and answers with the path and <paramref name="answer"/>.</summary>
    private static async Task<(JsonElement Args, ToolResult Result, byte[] Png)> Export(string arguments, Action<Graphics, Pen> draw, string answer)
    {
        using var ink = new Pen(Color.FromArgb(230, 0, 150), 2);
        var png = PictureFrameTests.Png(1040, 560, g => draw(g, ink));
        var (result, calls) = await Ask(arguments, paths => JsonSerializer.Serialize(new { title = "model", path = Path.Combine(paths.RunsDir, "r1", "model.rvt") }), export: args =>
        {
            var path = args.GetProperty("save_path").GetString()!;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, png);
            return "{\"path\":" + JsonSerializer.Serialize(path) + "," + answer.ReplaceLineEndings(string.Empty) + "}";
        });
        Assert.True(calls.Count > 0 && calls[^1].Tool == "view_export_image", result.Structured?.GetRawText());
        return (calls[^1].Args, result, png);
    }

    private static Task<ToolResult> Call(IServiceProvider sp, string arguments)
    {
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!;
        args["pid"] = JsonSerializer.SerializeToElement(Pid);
        return sp.GetRequiredService<ToolRegistry>().InvokeAsync("view_export_image", JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
    }
}
