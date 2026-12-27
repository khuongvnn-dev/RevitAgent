using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Which type of the model a wrong name means, and what is told about the layers of a copied type.</summary>
public class NearestNamesTests
{
    private static readonly string[] Model =
    [
        "Basic Wall: Generic - 200mm", "Basic Wall: Generic - 300mm", "Basic Wall: Interior - Partition", "Curtain Wall: Storefront", "Basic Wall: WT-IN-L1 Inside wall, ground floor",
        "Basic Wall: WT-OUT-L1 Outside wall, ground floor", "Basic Wall: WT-OUT-L10 Outside wall, tower", "Basic Wall: WT-OUT-L2 Outside wall, upper floor", "Basic Wall: 200mm",
    ];

    [Theory]
    [InlineData("PH WT-OUT-L1", "Basic Wall: WT-OUT-L1 Outside wall, ground floor")] // a drawing puts the name of the project before the code
    [InlineData("wt_out_l1", "Basic Wall: WT-OUT-L1 Outside wall, ground floor")]
    [InlineData("Basic Wall: PH WT-OUT-L2", "Basic Wall: WT-OUT-L2 Outside wall, upper floor")]
    [InlineData("Generic 200", "Basic Wall: Generic - 200mm")]
    [InlineData("Generic 90", "")] // the size is another one
    [InlineData("Brick wall", "")] // "wall" says nothing
    [InlineData("Brick 200", "")]
    [InlineData("???", "")]
    public void AWrongName_IsAnsweredWithTheTypeThatSharesItsCode(string asked, string expected) => Assert.Equal(expected, string.Join("|", NearestNames.Of(asked, Model)));

    [Fact]
    public void SeveralThatFitAlike_AreAllNamed() =>
        Assert.Equal(["Basic Wall: W1 Brick", "Basic Wall: W1 Concrete"], NearestNames.Of("PH W1", ["Basic Wall: W1 Concrete", "Basic Wall: W1 Brick", "Basic Wall: W2 Brick"]));

    /// <summary>An empty list made an exact copy, and the check of the design then said that the layers differ.</summary>
    [Fact]
    public void AnEmptyListOfLayers_IsNone_ForCreatingAndForChecking()
    {
        Assert.False(LayerWords.AreGiven(null));
        Assert.False(LayerWords.AreGiven(new List<object?>()));
        Assert.True(LayerWords.AreGiven(new List<object?> { new RevitAgent.Contracts.Bridge.Wire.WireObject() }));
        Assert.True(LayerWords.AreGiven(new RevitAgent.Contracts.Bridge.Wire.WireObject()));
    }

    [Fact]
    public void TheLayersThatANewTypeLoses_AreNamed()
    {
        string[] four = ["Cedar 18 mm", "Air 25 mm", "Insulation 100 mm", "Concrete 150 mm"];
        Assert.Equal("copied 'Basic Wall: A' with its 4 layers: Cedar 18 mm, Air 25 mm, Insulation 100 mm, Concrete 150 mm.", LayerWords.Copied("Basic Wall: A", four));
        Assert.Equal("the 4 layers of 'A' (Cedar 18 mm, Air 25 mm, Insulation 100 mm, Concrete 150 mm) were replaced by 1. For an exact copy leave out 'layers'.", LayerWords.Replaced("A", four, ["Concrete 200 mm"]));
        Assert.Equal("3 of the 4 layers of 'A' are not in the new type: Cedar 18 mm, Air 25 mm, Insulation 100 mm. For an exact copy leave out 'layers'.", LayerWords.Replaced("A", four, ["Concrete 150 mm", "Plaster 10 mm"]));
        Assert.Null(LayerWords.Replaced("A", four, [.. four, "Plaster 10 mm"]));
        Assert.Equal("a, a and 1 more", LayerWords.List(["a", "a", "b"], 2));
        Assert.StartsWith("1 of the 2 layers of 'A'", LayerWords.Replaced("A", ["Board 12 mm", "Board 12 mm"], ["Board 12 mm"]));
    }
}
