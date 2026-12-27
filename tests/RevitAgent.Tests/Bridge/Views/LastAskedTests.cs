using RevitAgent.Contracts.Bridge.Views;

namespace RevitAgent.Tests.Bridge.Views;

/// <summary>Several entries of view_change for one view: what a later one decides is not compared for the earlier one.</summary>
public class LastAskedTests
{
    private static readonly AskedKey Grids = new("category 'Grids'", "annotations");
    private static readonly AskedKey Crop = new("crop");

    /// <summary>Views 1, 2, 3 hide the grids and get a crop; view 2 shows them again, then gets another scale.</summary>
    private static readonly (long View, IReadOnlyCollection<AskedKey> Keys)[] Entries =
    [
        (1, [Grids, Crop]), (2, [Grids, Crop]), (3, [Grids, Crop]), (2, [Grids]), (2, [new("VIEW_SCALE")]),
    ];

    [Fact]
    public void OnlyTheLastEntryOfAView_CountsForWhatItAsksAgain()
    {
        Assert.Equal([Grids.Key], LastAsked.Overruled(Entries, 1)); // its crop still counts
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
    [InlineData("annotations", true)] // the class of the grids
    [InlineData("model", false)]
    [InlineData("crop", false)]
    public void ALaterClass_DecidesItsCategories(string later, bool overruled) =>
        Assert.Equal(overruled ? [Grids.Key] : [], LastAsked.Overruled([(1, [Grids]), (1, [new AskedKey(later)])], 0));

    [Theory]
    [InlineData("VIEW_TEMPLATE", "VIEW_SCALE")] // locks the scale only
    [InlineData("apply_template", "VIEW_SCALE", "VIEW_DETAIL_LEVEL")]
    public void ALaterTemplate_DecidesTheSettingsUnderIt(string later, params string[] overruled) =>
        Assert.Equal(overruled, LastAsked.Overruled([(1, [new("VIEW_SCALE", "apply_template", "VIEW_TEMPLATE"), new("VIEW_DETAIL_LEVEL", "apply_template"), Crop]), (1, [new AskedKey(later)])], 0));

    /// <summary>Hide all annotations, then show the grids: they stay hidden, and that is a difference somebody has to see.</summary>
    [Fact]
    public void ALaterCategory_ChangesNothingForItsClass()
    {
        (long, IReadOnlyCollection<AskedKey>)[] entries = [(1, [new AskedKey("annotations")]), (1, [Grids])];

        Assert.Empty(LastAsked.Overruled(entries, 0));
        Assert.Empty(LastAsked.Overruled(entries, 1));
    }

    [Theory]
    [InlineData("VIEW_SCALE", "VIEW_SCALE", "VIEW_SCALE")]
    [InlineData("VIEW_SCALE_PULLDOWN_METRIC", "View Scale", "VIEW_SCALE")]
    [InlineData("VIEW_DETAIL_LEVEL", "Detail Level", "VIEW_DETAIL_LEVEL")]
    [InlineData(null, " Sheet Note ", "Sheet Note")]
    public void ASetting_HasOneKey_WhateverItWasCalled(string? builtIn, string name, string expected) => Assert.Equal(expected, LastAsked.Setting(builtIn, name));

    [Fact]
    public void TheNote_NamesWhatALaterEntryDecides() =>
        Assert.Equal("a later entry also decides crop, category 'Grids': the last one counts, and only that one is compared", LastAsked.Note(["crop", Grids.Key]));
}
