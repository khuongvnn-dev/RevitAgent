using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>model_query_elements as the gateway exposes it: still a Read tool, and its arguments arrive as QueryRequest reads them.</summary>
public class QueryElementsToolTests
{
    private const int Pid = 616161; // the fake Revit of BridgeGatewayToolsTests.BuildGateway

    [Fact]
    public async Task GroupsTotalsAndUnits_ReachTheBridge_AndCanBeRead()
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new ConcurrentQueue<(string Tool, JsonElement Args)>();
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 1, (_, _) => """{"total":3,"summary":{"elements":3}}""", requests);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _, pipe);
        var registry = sp.GetRequiredService<ToolRegistry>();
        Assert.True(registry.TryGet("model_query_elements", out var tool));
        Assert.Equal(ToolPermission.Read, tool.Permission);

        const string Args = """{"category":"OST_PipeCurves","group_by":["system","@GetTypeId"],"totals":["CURVE_ELEM_LENGTH"],"filters":[{"name":"RBS_PIPE_DIAMETER_PARAM","op":"gte","value":0.1,"units":"m"}]}""";
        var args = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Args)!;
        args["pid"] = JsonSerializer.SerializeToElement(Pid);
        var r = await registry.InvokeAsync("model_query_elements", JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
        await server;

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        var forwarded = Assert.Single(requests.ToArray()).Args.GetRawText();
        var request = QueryRequest.Read(Assert.IsType<WireObject>(WireJson.Parse(forwarded)));
        Assert.Equal(["system", "@GetTypeId"], request.GroupBy);
        Assert.Equal(["CURVE_ELEM_LENGTH"], request.Totals);
        Assert.True(Assert.Single(request.Filters).Matches(QueryValue.OfNumber(0.1 / 0.3048, 100, "millimeters", 100, "mm", new Metres())));
    }

    [Fact]
    public async Task Format_IsTableOrLeftOut()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(
            "model_query_elements", JsonSerializer.SerializeToElement(new { pid = Pid, category = "OST_Walls", format = "csv" }), "t", CancellationToken.None);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        Assert.Contains("table", (r.Content[0] as TextContent)?.Text);
    }

    [Theory]
    [InlineData("groupby")]
    [InlineData("total")]
    [InlineData("sum")]
    public async Task AMisspeltArgument_IsRefused_NotIgnored(string name)
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var args = new Dictionary<string, object> { ["pid"] = Pid, ["category"] = "OST_Walls", [name] = new[] { "type" } };
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("model_query_elements", JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);

        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
    }

    private sealed class Metres : IQuantity
    {
        public IReadOnlyList<string> Units => ["meters", "millimeters"];

        public bool DecimalComma => false;

        public double FromInternal(double raw, string unit) => raw * (unit == "meters" ? 0.3048 : 304.8);

        public double? Parse(string text) => null;
    }
}
