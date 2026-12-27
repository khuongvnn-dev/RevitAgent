using RevitAgent.Contracts.Bridge.Views;

namespace RevitAgent.Tests.Bridge.Views;

/// <summary>A filter by a type name that several families have, whichever way Revit compares: the type that the filter holds, or its name.</summary>
public class SameNameFilterTests
{
    private const string Name = "900 x 2100";

    private static readonly (string Type, int Elements)[] Doors = [("Single: 900 x 2100", 7), ("Fire Door: 900 x 2100", 4)];

    [Fact]
    public void Equals_WhenRevitComparesTheName_IsAsAsked()
    {
        var (note, instead) = Judge("equals", Doors, held: 1, byName: true);
        Assert.Null(note);
        Assert.Null(instead);
    }

    [Fact]
    public void Equals_WhenRevitComparesTheType_NamesTheOneTakenAndWhatIsMissing()
    {
        var (note, instead) = Judge("equals", Doors, held: 1, byName: false);
        Assert.Contains("holds one, 'Single: 900 x 2100': not in the table are 4 of 'Fire Door: 900 x 2100'.", note, StringComparison.Ordinal);
        Assert.Equal("only 'Single: 900 x 2100'", instead);
    }

    [Fact]
    public void Equals_BesideAnotherFilter_IsNotCertain()
    {
        var (note, instead) = Judge("equals", Doors, held: 1, byName: false, alone: false);
        Assert.Contains("4 of 'Fire Door: 900 x 2100' (this filter or another one leaves them out)", note, StringComparison.Ordinal);
        Assert.Null(instead);
    }

    [Fact]
    public void Equals_WhenTheOtherTypesHaveNoElement_OnlyTellsWhichOneTheFilterHolds()
    {
        var (note, instead) = Judge("equals", [("Single: 900 x 2100", 7), ("Fire Door: 900 x 2100", 0)], held: 1, byName: false);
        Assert.StartsWith("2 types are named '900 x 2100': the filter on Type holds 'Single: 900 x 2100'", note, StringComparison.Ordinal);
        Assert.Null(instead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NotEquals_WithAFilterForEveryType_IsAsAskedInBothCases(bool byName)
    {
        var (note, instead) = Judge("not_equals", Doors, held: 2, byName);
        Assert.Null(note);
        Assert.Null(instead);
    }

    [Fact]
    public void NotEquals_WhenATypeGotNoFilter_TellsWhatIsStillThere()
    {
        var (note, instead) = Judge("not_equals", Doors, held: 1, byName: false, alone: false);
        Assert.Contains("the table still has 4 of 'Fire Door: 900 x 2100'.", note, StringComparison.Ordinal);
        Assert.Equal("still has 4 of 'Fire Door: 900 x 2100'", instead);
    }

    [Fact]
    public void ANameThatOneTypeHas_OrThatNoFilterHolds_IsNotJudged()
    {
        Assert.Equal((null, null), Judge("equals", [("Single: 900 x 2100", 7)], held: 1, byName: false));
        Assert.Equal((null, null), Judge("equals", Doors, held: 0, byName: false)); // a width of 900, not the type of this name
    }

    /// <summary>The table of a Revit that compares in the one way or the other; filters hold the first <paramref name="held"/> types.</summary>
    private static (string? Note, string? Instead) Judge(string op, (string Type, int Elements)[] types, int held, bool byName, bool alone = true)
    {
        bool Meets(int i) => i < held || (byName && held > 0);
        return SameNameFilter.Judge("Type", op, Name, types.Select((t, i) => (t.Type, i < held, t.Elements, held == 0 || Meets(i) == (op == "equals") ? t.Elements : 0)).ToList(), alone);
    }
}
