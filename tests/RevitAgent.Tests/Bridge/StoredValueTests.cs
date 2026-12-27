using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// What a call stored beside what the element has at the end, per kind of storage. Seen live on 2026-12-27: yes/no values of placed windows
/// were set to false and kept, and the answer said "asked Yes, got No".
/// </summary>
public class StoredValueTests
{
    [Theory]
    [InlineData(false)]
    [InlineData("false")]
    [InlineData("No")]
    [InlineData("Nein")]
    [InlineData("0")]
    public void No_ThatIsKept_IsAsAsked(object sent) => Assert.Empty(Compare(sent, StoredValue.YesNo(false), StoredValue.YesNo(false)));

    [Fact]
    public void Zero_AsNumber_ThatIsKept_IsAsAsked()
    {
        Assert.Empty(Compare(0L, StoredValue.YesNo(false), StoredValue.YesNo(false)));
        Assert.Empty(Compare(0L, StoredValue.Whole(0), StoredValue.Whole(0, "None")));
        Assert.Empty(Compare(0L, StoredValue.Whole(0), StoredValue.Whole(0, "0")));
    }

    [Fact]
    public void YesNo_ThatIsNotKept_IsToldAsTrueAndFalse()
    {
        Assert.Equal("""[{"what":"Swing","asked":true,"got":false}]""", Compare("Yes", StoredValue.YesNo(true), StoredValue.YesNo(false)));
        Assert.Equal("""[{"what":"Swing","asked":false,"got":true}]""", Compare(false, StoredValue.YesNo(false), StoredValue.YesNo(true)));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", null)]
    [InlineData("", "")]
    [InlineData("a\nb", "a\r\nb")]
    [InlineData("0", "0")]
    [InlineData("false", "false")]
    public void Text_EmptyIsNull(string? asked, string? now) => Assert.Empty(Compare(asked, StoredValue.Text(asked), StoredValue.Text(now)));

    [Fact]
    public void Text_ThatIsNotKept_Differs()
    {
        Assert.Equal("""[{"what":"Swing","asked":"A1","got":"A1 (2)"}]""", Compare("A1", StoredValue.Text("A1"), StoredValue.Text("A1 (2)")));
        Assert.Equal("""[{"what":"Swing","asked":"A1","got":null}]""", Compare("A1", StoredValue.Text("A1"), StoredValue.Text(null)));
    }

    [Theory]
    [InlineData("None")]
    [InlineData("Fine")]
    [InlineData("3")]
    [InlineData(3L)]
    public void Choice_WithTheSameNumber_IsAsAsked_WhateverItsTextIs(object sent) =>
        Assert.Empty(Compare(sent, StoredValue.Whole(3), StoredValue.Whole(3, "Hoch")));

    [Fact]
    public void Choice_IsToldAsTextOrAsNumber_LikeTheCallerDid()
    {
        Assert.Equal("""[{"what":"Swing","asked":"None","got":"Medium"}]""", Compare("None", StoredValue.Whole(0), StoredValue.Whole(2, "Medium")));
        Assert.Equal("""[{"what":"Swing","asked":0,"got":2}]""", Compare(0L, StoredValue.Whole(0), StoredValue.Whole(2, "Medium")));
        Assert.Equal("""[{"what":"Swing","asked":0,"got":2}]""", Compare("0", StoredValue.Whole(0), StoredValue.Whole(2, "Medium")));
        Assert.Equal("""[{"what":"Swing","asked":"1:100","got":"1:50"}]""", Compare("1:100", StoredValue.Whole(100, "1:100"), StoredValue.Whole(50, "1:50")));
    }

    [Fact]
    public void Choice_WithAnotherNumberButTheTextOfTheCaller_IsAsAsked() =>
        Assert.Empty(Compare("Fine", StoredValue.Whole(3), StoredValue.Whole(4, "fine")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("-1")]
    [InlineData("<By Category>")]
    public void Reference_ToNothing_IsAsAsked_WhateverRevitShowsForIt(string? sent) =>
        Assert.Empty(Compare(sent, StoredValue.Element(null, null), StoredValue.Element(null, "<By Category>")));

    [Fact]
    public void Reference_WithTheSameId_IsAsAsked_WhateverItsTextIs()
    {
        Assert.Empty(Compare(311L, StoredValue.Element(311, "Level 2"), StoredValue.Element(311, "Up to level: Level 2")));
        Assert.Empty(Compare("Steel", StoredValue.Element(-3000010, null), StoredValue.Element(-3000010, "Solid")));
    }

    [Fact]
    public void Reference_ThatIsNotKept_IsToldByName()
    {
        Assert.Equal("""[{"what":"Swing","asked":"Steel","got":"Wood"}]""", Compare(5L, StoredValue.Element(5, "Steel"), StoredValue.Element(6, "Wood")));
        Assert.Equal("""[{"what":"Swing","asked":"none","got":"Wood"}]""", Compare(null, StoredValue.Element(null, null), StoredValue.Element(6, "Wood")));
        Assert.Equal("""[{"what":"Swing","asked":"Steel","got":"none"}]""", Compare("5", StoredValue.Element(5, "Steel"), StoredValue.Element(null, "")));
        Assert.Equal("""[{"what":"Swing","asked":"-3000010","got":"Dash"}]""", Compare(-3000010L, StoredValue.Element(-3000010, null), StoredValue.Element(7, "Dash")));
    }

    [Fact]
    public void Reference_ToANamesake_IsToldWithTheIds() =>
        Assert.Equal("""[{"what":"Swing","asked":"Steel (5)","got":"Steel (6)"}]""", Compare(5L, StoredValue.Element(5, "Steel"), StoredValue.Element(6, "Steel")));

    [Fact]
    public void AValueThatIsGone_Differs() =>
        Assert.Equal("""[{"what":"Swing","asked":false,"got":null}]""", Compare(false, StoredValue.YesNo(false), null));

    private static string Compare(object? sent, StoredValue asked, StoredValue? now)
    {
        var check = new Comparison(null);
        asked.Compare(check, "Swing", sent, now);
        Assert.Equal(1, check.Count);
        return check.Differs.Count == 0 ? string.Empty : WireJson.Serialize(check.Differs);
    }
}
