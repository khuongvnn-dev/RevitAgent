using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>An item that gave a property for nothing is not "as asked".</summary>
public class LeftOutTests
{
    [Fact]
    public void AnElementMadeWithoutAGivenProperty_IsNotAsAsked()
    {
        var check = new Comparison("mm");
        check.Point("point", [1, 2], [1, 2]);
        LeftOut.Compare(check, [new LeftOut("rotation", 270L, "ignored: this chair has no use for it")]);
        var result = new WireObject { { "elements", new List<object?> { new WireObject { { "id", 5L } } } } };
        ReadBackReport.Attach(result, [(5, check)]);

        Assert.Equal("1 of 1 differ from what was asked: see 'differs'", result[ReadBackReport.Line]);
        var differs = Assert.Single(check.Differs);
        Assert.Equal("rotation", differs["what"]);
        Assert.Equal(270L, differs["asked"]);
        Assert.Null(differs["got"]);
        Assert.StartsWith("ignored", (string)differs["because"]!);
    }

    [Fact]
    public void AnItemWithoutAnElement_IsToldInTheLine()
    {
        LeftOut[] set = [new("set", null, "x"), new("set", null, "y"), new("color", null, "z")];
        Assert.Equal("3 of 3 as asked", LeftOut.Line("3 of 3 as asked", [(0, [])]));
        Assert.Equal("3 of 3 as asked; given but not used, so not as asked: items[2] ('set', 'color')", LeftOut.Line("3 of 3 as asked", [(0, []), (2, set)]));
        Assert.Equal("given but not used, so not as asked: items[2] ('set', 'color')", LeftOut.Line(null, [(2, set)]));
        Assert.Null(LeftOut.Line(null, []));
    }

    [Theory]
    [InlineData("rotation", 270L, true)]
    [InlineData("rotation", 0L, false)]
    [InlineData("rotation", "north", true)]
    [InlineData("color", "red", true)]
    [InlineData("flip", true, true)]
    [InlineData("flip", false, false)]
    [InlineData("tolerance", 50L, false)] // a limit that was not needed
    [InlineData("any_size", true, false)] // a permission that was not needed
    [InlineData("source", "door schedule row 4", false)] // says nothing about the element
    [InlineData("units", "mm", false)]
    [InlineData("kind", "wall", false)]
    [InlineData("name", null, false)]
    public void OnlyAWish_IsMissed(string name, object? value, bool asks) => Assert.Equal(asks, LeftOut.Asks(name, value));

    [Fact]
    public void WhetherABeamIsJoined_IsHowItIsMade_SoADesignDoesNotMissIt() => Assert.Empty(DesignKinds.NotLookedAt("family_instance", ["kind", "type", "points", "join", "beams_cut"]));

    [Fact]
    public void ALongValue_IsCut()
    {
        Assert.Equal(true, LeftOut.Shown(true));
        Assert.Null(LeftOut.Shown(null));
        Assert.Equal("[1,2]", LeftOut.Shown(new List<object?> { 1L, 2L }));
        Assert.Equal(63, ((string)LeftOut.Shown(new string('x', 500))!).Length);
    }
}
