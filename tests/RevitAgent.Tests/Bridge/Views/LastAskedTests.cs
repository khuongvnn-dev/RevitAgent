using RevitAgent.Contracts.Bridge.Views;

namespace RevitAgent.Tests.Bridge.Views;

/// <summary>Two entries of view_change for one view: what the later one asks again is not compared for the earlier one.</summary>
public class LastAskedTests
{
    private const string Grids = "category 'Grids'";

    /// <summary>Views 1, 2, 3 hide the grids and get a crop; view 2 shows them again, then gets another scale.</summary>
    private static readonly (long View, IReadOnlyCollection<string> Keys)[] Entries =
    [
        (1, [Grids, "crop"]), (2, [Grids, "crop"]), (3, [Grids, "crop"]), (2, [Grids]), (2, ["VIEW_SCALE"]),
    ];

    [Fact]
    public void OnlyTheLastEntryOfAView_CountsForWhatItAsksAgain()
    {
        Assert.Equal([Grids], LastAsked.Overruled(Entries, 1)); // its crop still counts
        Assert.Empty(LastAsked.Overruled(Entries, 3));
        Assert.Empty(LastAsked.Overruled(Entries, 4));
    }

    [Fact]
    public void AnotherView_IsNotTouched()
    {
        Assert.Empty(LastAsked.Overruled(Entries, 0));
        Assert.Empty(LastAsked.Overruled(Entries, 2));
    }

    [Theory]
    [InlineData("VIEW_SCALE", "VIEW_SCALE", "VIEW_SCALE")]
    [InlineData("VIEW_SCALE_PULLDOWN_METRIC", "View Scale", "VIEW_SCALE")]
    [InlineData("VIEW_DETAIL_LEVEL", "Detail Level", "VIEW_DETAIL_LEVEL")]
    [InlineData(null, " Sheet Note ", "Sheet Note")]
    public void ASetting_HasOneKey_WhateverItWasCalled(string? builtIn, string name, string expected) => Assert.Equal(expected, LastAsked.Setting(builtIn, name));

    [Fact]
    public void TheNote_NamesWhatWasAskedTwice() =>
        Assert.Equal("several entries ask for crop, category 'Grids': the last one counts, and only that one is compared", LastAsked.Note(["crop", Grids]));
}
