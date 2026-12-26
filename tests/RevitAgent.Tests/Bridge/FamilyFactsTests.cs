using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>What the Bridge makes of lookup tables and connectors, without Revit.</summary>
public class FamilyFactsTests
{
    [Theory]
    [InlineData("65", 65.0)]
    [InlineData("65.000000", 65.0)]
    [InlineData("2,5 mm", 2.5)]
    [InlineData("2 1/2\"", 2.5)]
    [InlineData("11/16\"", 0.6875)]
    [InlineData("-3", -3.0)]
    [InlineData("15 x 20", null)]
    [InlineData("DN65", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void CellNumber_ReadsOneNumber_AndNoText(string? cell, double? number) => Assert.Equal(number, FamilyFacts.CellNumber(cell));

    [Fact]
    public void SizeTable_OfAnElbow_IsLookedUpByItsFirstSize()
    {
        var table = FamilyFacts.SizeTable("Elbow", Columns("", "ND", "FOD"), [[1, 50, 60.3], [2, 65, 76.1], [3, 80, 88.9]], 3);
        Assert.Equal("""{"name":"Elbow","keys":[{"name":"ND","kind":"length"}],"rows":[[50],[65],[80]],"row_count":3}""", WireJson.Serialize(table));
    }

    [Fact]
    public void SizeTable_OfATee_IsLookedUpByBothSizes()
    {
        var table = FamilyFacts.SizeTable("Tee", Columns("", "ND1", "ND2", "CtE"), [[null, 50, 50, 64], [null, 65, 50, 70], [null, 65, 65, 76]], 3);
        Assert.Equal("""[{"name":"ND1","kind":"length"},{"name":"ND2","kind":"length"}]""", WireJson.Serialize(table["keys"]));
        Assert.Equal("[[50,50],[65,50],[65,65]]", WireJson.Serialize(table["rows"]));
    }

    [Fact]
    public void SizeTable_ARowThatStandsThereTwice_DoesNotMakeMoreColumnsAKey()
    {
        var table = FamilyFacts.SizeTable("Cap", Columns("ND", "L"), [[50, 30], [50, 30], [65, 38]], 900);
        Assert.Equal("[[50],[65]]", WireJson.Serialize(table["rows"]));
        Assert.Equal(900, table["row_count"]);
    }

    [Fact]
    public void SizeTable_EmptyRowsAndTextsInFront_DoNotHideTheSizes()
    {
        var table = FamilyFacts.SizeTable(
            "Reducing tee", Columns("", "Code", "ND1", "ND2", "ND3", "CtE"),
            [[1, null, 100, 100, 40, 90], [2, null, 100, 100, 50, 95], [3, null, 100, 80, 50, 95], [null, null, null, null, null, null], [5, null, 125, 125, null, 99]], 755);
        Assert.Equal(["ND1", "ND2", "ND3"], ((List<object?>)table["keys"]!).Select(k => ((WireObject)k!)["name"]));
        Assert.Equal("[[100,100,40],[100,100,50],[100,80,50]]", WireJson.Serialize(table["rows"]));
        Assert.Null(table["columns"]);
    }

    [Fact]
    public void InUse_KeepsTheValuesOfMostInstances_InTheirOrder()
    {
        var values = Enumerable.Range(1, 10).SelectMany(v => Enumerable.Repeat(v * 50.0, v == 1 ? 1 : v == 2 ? 2 : 20 - v));
        Assert.Equal("""{"name":"スリーブ径","kind":"length","values":[150,200,250,300,350,400,450,500],"distinct":10}""", WireJson.Serialize(FamilyFacts.InUse("スリーブ径", "length", values)));
    }

    [Fact]
    public void SizeTable_WithoutNumbers_OrRows_HasNoKeys_ButItsHeadings()
    {
        Assert.Equal("""["","Code"]""", WireJson.Serialize(FamilyFacts.SizeTable("Texts", Columns("", "Code"), [[null, null]], 1)["columns"]));
        Assert.Equal("[]", WireJson.Serialize(FamilyFacts.SizeTable("Texts", Columns("", "Code"), [[null, null]], 1)["keys"]));
        Assert.Equal("[]", WireJson.Serialize(FamilyFacts.SizeTable("Empty", Columns("", "ND"), [], 0)["rows"]));
    }

    [Fact]
    public void Connectors_AreCountedByWhatTheyConnectTo() =>
        Assert.Equal(
            ["2 x pipe round", "1 x pipe rectangular", "1 x electrical", "1 x cable tray or conduit rectangular"],
            FamilyFacts.Connectors([("DomainPiping", "Round"), ("DomainPiping", "Round"), ("DomainPiping", "Rectangular"), ("DomainElectrical", "Invalid"), ("DomainCableTrayConduit", "Rectangular")]));

    private static List<(string? Name, string Kind)> Columns(params string[] names) => names.Select(n => ((string?)n, FamilyFacts.Length)).ToList();
}
