using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>"format": "table" of model_query_elements: plain cells, each unit once in the name of its column, nothing silently wrong.</summary>
public class QueryTableTests
{
    [Fact]
    public void ARun_IsOneShortRow()
    {
        var table = Table("@Location.Curve", "RBS_PIPE_DIAMETER_PARAM", "System Type");
        table.Add(17, "Steel", Values(("RBS_PIPE_DIAMETER_PARAM", Mm(100)), ("System Type", QueryValue.OfReference(5, "CW"))), Paths(("@Location.Curve", Value(Curve("Line", P(0, 0, 2700), P(5000.04, 0.06, 2700))))));

        var o = Wire(table);
        Assert.Equal("""["id","name","@Location.Curve [mm: start,end]","RBS_PIPE_DIAMETER_PARAM [mm]","System Type"]""", Json(o["columns"]));
        Assert.Equal("""[[17,"Steel",[[0,0,2700],[5000,0.1,2700]],100,"CW"]]""", Json(o["rows"]));
        Assert.Equal(QueryTable.Note, o["units_note"]);
        Assert.False(o.ContainsKey("errors"));
        Assert.False(o.ContainsKey("elements"));
        Assert.Empty(table.Notes(0));
    }

    [Fact]
    public void AThousandRuns_FitIntoOneAnswer()
    {
        // 1,155 pipes with both ends, diameter and system took 14 calls: a row has to stay under 120 characters.
        var table = Table("@Location.Curve", "RBS_PIPE_DIAMETER_PARAM", "RBS_PIPING_SYSTEM_TYPE_PARAM");
        for (var i = 0; i < 1000; i++)
        {
            table.Add(17293308 + i, "00_供給", _ => i % 2 == 0 ? Mm(100) : QueryValue.OfReference(690216, "P051_X屋内消火栓"),
                _ => Value(Curve("Line", P(102165.354 + i, 60062.336, -13280.84), P(102165.354 + i, 61556.956, -13280.84))));
        }

        var o = new WireObject { { "total", 1155 }, { "offset", 0 }, { "returned", table.Count }, { "truncated", true } };
        table.WriteTo(o);
        Assert.InRange(WireJson.Serialize(o).Length, 50_000, ToolResult.MaxTextChars);
    }

    [Fact]
    public void AnAnswerThatIsStillTooLong_LosesWholeRows_AndSaysWhereToGoOn()
    {
        var table = Table("Comments");
        for (var i = 0; i < 1000; i++)
        {
            table.Add(i, "W", _ => QueryValue.OfText(new string('x', 200)), NoPath);
        }

        var o = new WireObject { { "total", 1155 }, { "offset", 100 }, { "returned", table.Count }, { "truncated", true } };
        table.WriteTo(o);
        var answer = ToolResult.Json(JsonDocument.Parse(WireJson.Serialize(o)).RootElement);
        var cut = JsonNode.Parse(Assert.IsType<TextContent>(answer.Content[0]).Text)!;
        var rows = cut["rows"]!.AsArray();

        Assert.InRange(rows.Count, 500, 999);
        Assert.Equal(rows.Count, cut["returned"]!.GetValue<int>());
        Assert.Equal(3, cut["columns"]!.AsArray().Count);
        Assert.All(rows, r => Assert.Equal(3, r!.AsArray().Count));
        Assert.Contains((100 + rows.Count).ToString(), cut["size_limit"]!.GetValue<string>());
    }

    [Fact]
    public void AField_CanAskForItsUnit()
    {
        var table = Table("Length [m]", "Length", "Length[ft]");
        table.Add(1, "W", _ => QueryValue.OfNumber(10, 3048, "millimeters", 3048, "mm", new Lengths()), NoPath);

        var o = Wire(table);
        Assert.Equal("""["id","name","Length [m]","Length [mm]","Length [ft]"]""", Json(o["columns"]));
        Assert.Equal("""[[1,"W",3.048,3048,10]]""", Json(o["rows"]));
    }

    [Fact]
    public void AUnitThatDoesNotFit_IsRefusedWithTheOnesThatDo()
    {
        var error = Assert.Throws<BridgeToolException>(() => Table("Length [m2]").Add(1, "W", _ => QueryValue.OfNumber(10, 3048, "millimeters", 3048, "mm", new Lengths()), NoPath));

        Assert.Equal(GatewayErrorCodes.ValidationFailed, error.Code);
        Assert.Contains("mm, m, ft", error.Message);
        Assert.Contains("leave the brackets out", Assert.Throws<BridgeToolException>(() => Table("Factor [m]").Add(1, "W", _ => QueryValue.OfNumber(2, 2), NoPath)).Message);
    }

    [Fact]
    public void BracketsThatAreNoUnit_BelongToTheName()
    {
        var asked = new List<string>();
        Table("Width [typ]", "Depth [mm]").Add(1, "W", n => Answer(asked, n), NoPath);

        // A parameter whose own name ends with a unit is found too.
        Assert.Equal(["Width [typ]", "Depth", "Depth [mm]"], asked);
    }

    [Fact]
    public void EveryKindOfParameter_IsAPlainCell()
    {
        var values = new[]
        {
            null, QueryValue.Nothing, QueryValue.OfText("300x200"), QueryValue.OfText(""), QueryValue.OfYesNo(true, "Ja"), QueryValue.OfInteger(16, "16"), QueryValue.OfInteger(3, "Fine"),
            QueryValue.OfReference(null, null), QueryValue.OfReference(null, "Unconnected"), QueryValue.OfReference(9, null), QueryValue.OfNumber(1.5, 1.5),
            QueryValue.OfNumber(0, 0, "squareMeters", 0, "m2", shown: () => "Not Enclosed"), QueryValue.OfNumber(1, 12.3456784, "someUnit"),
        };
        var table = Table(values.Select((_, i) => "f" + i).ToArray());
        table.Add(1, null, n => values[int.Parse(n[1..])], NoPath);

        var o = Wire(table);
        Assert.Equal("""[[1,null,null,null,"300x200",null,true,16,"Fine",null,"Unconnected","id 9",1.5,"Not Enclosed",12.345678]]""", Json(o["rows"]));
        Assert.Equal("""["id","name","f0","f1","f2","f3","f4","f5","f6","f7","f8","f9","f10","f11","f12 [someUnit]"]""", Json(o["columns"]));
        Assert.Contains("'f0'", Assert.Single(table.Notes(0))); // empty is not missing
    }

    [Theory]
    [InlineData("general", 0.8, "Factor")]
    [InlineData("fixed", 0.8, "Factor")]
    [InlineData("percentage", 80, "Factor [percentage]")] // the project shows Number as a percentage
    public void APlainNumber_KeepsItsValue(string projectUnit, double number, string column)
    {
        var table = Table("Factor");
        table.Add(1, "W", _ => QueryValue.OfNumber(0.8, number, projectUnit), NoPath);

        Assert.Equal(column, ((List<object?>)Wire(table)["columns"]!)[2]);
        Assert.Equal(number, ((List<object?>)((List<object?>)Wire(table)["rows"]!)[0]!)[2]);
    }

    [Fact]
    public void Connectors_AreAListOfPositionSizeAndState()
    {
        var table = Table("@ConnectorManager.Connectors");
        table.Add(1, "Duct", NoValue, _ => Value(Items(2,
            new WireObject { { "id", 0 }, { "kind", "End" }, { "domain", "DomainHvac" }, { "connected", true }, { "diameter_mm", 100.04 }, { "origin", P(1, 2, 3) } },
            new WireObject { { "id", 1 }, { "kind", "End" }, { "domain", "DomainHvac" }, { "connected", false }, { "width_mm", 400d }, { "height_mm", 200d }, { "origin", P(4, 5, 6) } })));
        table.Add(2, "Panel", NoValue, _ => Value(Items(1, new WireObject { { "id", 1 }, { "kind", "Logical" }, { "domain", "DomainElectrical" } })));
        table.Add(3, "Box", NoValue, _ => Value(Items(0)));

        var o = Wire(table);
        Assert.Equal("@ConnectorManager.Connectors [mm: x,y,z,size,connected]", ((List<object?>)o["columns"]!)[2]);
        Assert.Equal("""[[1,"Duct",[[1,2,3,100,true],[4,5,6,[400,200],false]]],[2,"Panel",[[null,null,null,null,null]]],[3,"Box",[]]]""", Json(o["rows"]));
    }

    [Fact]
    public void AListThatIsNotWhole_IsNoted()
    {
        var table = Table("@GetMaterialIds");
        var list = Items(60, new WireObject { { "id", 7L }, { "name", "Steel" } });
        list["truncated"] = true;
        table.Add(1, "W", NoValue, _ => Value(list));

        Assert.Equal("""[[1,"W",["Steel"]]]""", Json(Wire(table)["rows"]));
        Assert.Contains("element 1 has 60", Assert.Single(table.Notes(0)));
    }

    [Fact]
    public void MemberValues_LoseTheirKeys_NotTheirMeaning()
    {
        object?[] values =
        [
            0.656, 100, "End", new WireObject { { "id", -1L }, { "name", null } }, new WireObject { { "id", 311L }, { "name", "L1" } }, P(1.26, 2, -0.01), new WireObject { { "x", 0d }, { "y", 0d }, { "z", 1d } },
            new WireObject { { "min", P(0, 0, 0) }, { "max", P(10, 20, 30) }, { "size", P(10, 20, 30) } }, Curve("Arc", P(0, 0, 0), P(1, 1, 0)),
            new WireObject { { "value", 0.1 }, { "display", "30" }, { "storage", "double" }, { "display_number", 30.48 }, { "unit_id", "millimeters" } },
            new WireObject { { "value", 0.1 }, { "storage", "double" }, { "display_number", 0.1 }, { "unit_id", "feet" }, { "metric", 30.48 }, { "metric_unit", "mm" } },
            new WireObject { { "value", 0 }, { "storage", "integer" }, { "has_value", false } }, new WireObject { { "value", 1 }, { "display", "Ja" }, { "storage", "integer" }, { "yes_no", true } },
        ];
        var table = Table(values.Select((_, i) => "@M" + i).ToArray());
        table.Add(1, "W", NoValue, n => Value(values[int.Parse(n[2..])]));

        var o = Wire(table);
        Assert.Equal("""[[1,"W",0.656,100,"End",null,"L1",[1.3,2,0],[0,0,1],[[0,0,0],[10,20,30]],[[0,0,0],[1,1,0],"Arc"],30.48,30.48,null,true]]""", Json(o["rows"]));
        Assert.Equal(
            """["id","name","@M0 [internal (ft, ft2, ft3, rad)]","@M1","@M2","@M3","@M4","@M5 [mm]","@M6","@M7 [mm: min,max]","@M8 [mm: start,end]","@M9 [mm]","@M10 [mm]","@M11","@M12"]""",
            Json(o["columns"]));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1000, 0, true)]
    [InlineData(0, 30, true)]
    public void ABoxInItsOwnCoordinates_IsNoted(double originX, double turned, bool noted)
    {
        var box = new WireObject
        {
            { "min", P(0, 0, 0) }, { "max", P(1, 1, 1) },
            { "transform", new WireObject { { "origin", P(originX, 0, 0) }, { "basis_x", new WireObject { { "x", 1d }, { "y", 0d }, { "z", 0d } } }, { "rotation_deg", turned } } },
        };
        var table = Table("@ViewId.CropBox");
        table.Add(1, "V", NoValue, _ => Value(box));

        Assert.Equal(noted, table.Notes(0).Any(n => n.Contains("own moved or turned coordinates")));
    }

    [Fact]
    public void WhatCannotBeRead_IsAShortText_ExplainedOnce()
    {
        var table = Table("@A", "@B", "@C");
        for (var i = 1; i <= 20; i++)
        {
            table.Add(i, "W", NoValue, Paths(
                ("@A", Error(MemberPathErrors.Threw, "'@A' threw for " + i)),
                ("@B", Error(MemberPathErrors.Null, "nothing there")),
                ("@C", Value(new WireObject { { "class", "Transform2" }, { "hint", "append .*" } }))));
        }

        var o = Wire(table);
        Assert.Equal("""[1,"W","error: threw",null,"error: object"]""", Json(((List<object?>)o["rows"]!)[0]));
        var errors = Assert.IsType<List<object?>>(o["errors"]).Cast<WireObject>().ToList();
        Assert.Equal(2, errors.Count);
        Assert.Equal("""{"column":"@A","error":"threw","cells":20,"ids":[1,2,3,4,5],"message":"'@A' threw for 1"}""", Json(errors[0]));
        Assert.Contains("Transform2", (string?)errors[1]["message"]);
        Assert.Empty(table.Notes(0));
    }

    [Fact]
    public void ANumberInAnotherUnit_IsAnError_NotAWrongNumber()
    {
        var table = Table("Size");
        table.Add(1, "A", _ => Mm(100), NoPath);
        table.Add(2, "B", _ => QueryValue.OfNumber(1, 0.09, "squareMeters", 0.09, "m2"), NoPath);

        var o = Wire(table);
        Assert.Equal("""[[1,"A",100],[2,"B","error: other_unit"]]""", Json(o["rows"]));
        Assert.Contains("0.09 is in 'm2', the column in 'mm'", Json(o["errors"]));
    }

    [Fact]
    public void WhenTheTimeIsUp_TheRowsSoFarAreComplete()
    {
        var table = Table("Length", "@A");
        table.Add(1, "W", _ => Mm(1), _ => Value(1));
        Assert.False(table.Stopped);
        table.Add(2, "W", _ => Mm(2), _ => Error(MemberPathErrors.BudgetExceeded, "used up"));

        Assert.True(table.Stopped);
        Assert.Equal(1, table.Count);
        Assert.Contains("go on with offset 301", Assert.Single(table.Notes(300)));
    }

    [Theory]
    [InlineData("@*", "Leave format out")]
    [InlineData("@ViewId.*", "Leave format out")]
    [InlineData("@Width [mm]", "only parameters can be asked for in a unit")]
    [InlineData("@Location.Curve.GetEndPoint(0)", "Both ends are in the cell of the curve itself")]
    public void FieldsThatAreNoCell_AreRefusedAtOnce(string field, string message)
    {
        var error = Assert.Throws<BridgeToolException>(() => Table(field));

        Assert.Equal(GatewayErrorCodes.ValidationFailed, error.Code);
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public void OnlyTableIsAFormat_AndWithoutOneNothingChanges()
    {
        Assert.Null(QueryTable.For(null, ["@*"]));
        Assert.NotNull(QueryTable.For("Table", []));
        Assert.Throws<BridgeToolException>(() => QueryTable.For("csv", []));
        Assert.Throws<BridgeToolException>(() => QueryTable.For(1L, []));
    }

    private static readonly Func<string, WireObject> NoPath = _ => throw new InvalidOperationException("no member path was asked for");
    private static readonly Func<string, QueryValue?> NoValue = _ => throw new InvalidOperationException("no parameter was asked for");

    private static QueryTable Table(params string[] fields) => QueryTable.For("table", fields)!;

    private static WireObject Wire(QueryTable table)
    {
        var o = new WireObject();
        table.WriteTo(o);
        return o;
    }

    private static string Json(object? value) => WireJson.Serialize(value);

    private static QueryValue Mm(double mm) => QueryValue.OfNumber(mm / 304.8, mm, "millimeters", mm, "mm", new Lengths());

    private static QueryValue? Answer(List<string> asked, string name)
    {
        asked.Add(name);
        return name == "Depth" ? null : Mm(1);
    }

    private static Func<string, QueryValue?> Values(params (string Name, QueryValue Value)[] values) => name => values.Single(v => v.Name == name).Value;

    private static Func<string, WireObject> Paths(params (string Name, WireObject Read)[] reads) => name => reads.Single(r => r.Name == name).Read;

    private static WireObject Value(object? value) => new() { { "value", value }, { "type", "T" } };

    private static WireObject Error(string code, string message) => new() { { "error", new WireObject { { "code", code }, { "message", message } } } };

    private static WireObject Items(int count, params WireObject[] items) => new() { { "items", items.Cast<object?>().ToList() }, { "count", count }, { "truncated", false } };

    private static WireObject Curve(string type, WireObject start, WireObject end) => new() { { "class", type }, { "is_bound", true }, { "start", start }, { "end", end }, { "length", 1d } };

    /// <summary>A point as MemberReader gives it: feet, and millimetres next to them.</summary>
    private static WireObject P(double x, double y, double z) => new()
    {
        { "x", MemberUnits.Feet(x / 304.8) }, { "y", MemberUnits.Feet(y / 304.8) }, { "z", MemberUnits.Feet(z / 304.8) },
        { "mm", new WireObject { { "x", MemberUnits.Mm(x / 304.8) }, { "y", MemberUnits.Mm(y / 304.8) }, { "z", MemberUnits.Mm(z / 304.8) } } },
    };

    private sealed class Lengths : IQuantity
    {
        public IReadOnlyList<string> Units => ["millimeters", "meters", "feet"];

        public bool DecimalComma => false;

        public double FromInternal(double raw, string unit) => raw * (unit == "meters" ? 0.3048 : unit == "feet" ? 1 : 304.8);

        public double? Parse(string text) => null;
    }
}
