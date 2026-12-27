using RevitAgent.Contracts.Bridge.AlongRuns;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>Which hanger types of a model are measured when the one asked for is too narrow, and what the note says when none is wide enough.</summary>
public class HangerTypesTests
{
    private static List<(string Family, string Type)> Types(params (string Family, int Count)[] families) =>
        families.SelectMany(f => Enumerable.Range(1, f.Count).Select(i => (f.Family, $"{i:00}"))).ToList();

    private static (List<string> Tried, int Left) Try(List<(string Family, string Type)> types, string asked, bool isRing, Func<string, bool> goesOn)
    {
        var (tried, left) = HangerTypes.Try(types, asked, isRing, i => goesOn(types[i].Family));
        return (tried.Select(i => types[i].Family + " " + types[i].Type).ToList(), left);
    }

    [Fact] // a clevis with a type for each pipe size used up all tries, and the trapeze was never looked at
    public void ARingAskedFor_LeavesTheTriesToOtherFamilies() =>
        Assert.Equal(["Trapeze 01"], Try(Types(("Clevis", 20), ("Trapeze", 1)), "Clevis", isRing: true, _ => true).Tried);

    [Fact]
    public void EachFamilyHasOneTry_BeforeAnyHasTwo()
    {
        var (tried, left) = Try(Types(("Bar", 20), ("Trapeze", 2), ("Angle", 1)), "Bar", isRing: false, _ => true);
        Assert.Equal(["Bar 01", "Angle 01", "Trapeze 01", "Bar 02", "Trapeze 02", "Bar 03"], tried.Take(6));
        Assert.Equal((HangerTypes.Most, 11), (tried.Count, left));
    }

    [Fact] // a ring has no bar in its other sizes either, and a width that can be set needs no other type
    public void AFamilyThatIsKnownAfterOneType_IsNotTriedAgain()
    {
        var (tried, left) = Try(Types(("Bar", 3), ("Clevis", 30), ("Rail", 30)), "Bar", isRing: false, f => f == "Bar");
        Assert.Equal(["Bar 01", "Clevis 01", "Rail 01", "Bar 02", "Bar 03"], tried);
        Assert.Equal(0, left);
    }

    [Fact]
    public void WithoutOtherTypes_NothingIsTried() => Assert.Equal(0, Try([], "Bar", false, _ => true).Tried.Count);

    [Fact]
    public void TheNote_AdvisesOnlyWhatHelps()
    {
        Assert.Contains("no hanger family of the model is wider, so stand-ins are there: load or make a wider type", HangerTypes.NoneWider(3, 0, 0));
        var cut = HangerTypes.NoneWider(12, 5, 0);
        Assert.Contains("none of the 12 other hanger types that were measured is wider", cut);
        Assert.Contains("pass a wide one as 'type'", cut);
        Assert.Contains("5 more hanger type(s) of the model were not measured", cut);
        Assert.DoesNotContain("load or make", cut); // a new one would not be reached either
        Assert.Contains("2 hanger type(s) stand on a ceiling, wall or face", HangerTypes.NoneWider(0, 0, 2));
        Assert.DoesNotContain("no hanger family of the model is wider", HangerTypes.NoneWider(0, 0, 2));
    }

    [Theory] // a trapeze family that carried all runs was deleted for stand-ins, because the type asked for was too narrow
    [InlineData(false, false, false)]
    [InlineData(false, true, true)] // stand-ins make room for a wider family
    [InlineData(true, false, true)] // the type asked for fits: that is what replace means
    [InlineData(true, true, true)]
    public void AHangerThatHoldsAllRuns_GoesOnlyForTheTypeAskedFor(bool madeIsAsked, bool standIn, bool goes) => Assert.Equal(goes, HangerNames.GivesWay(madeIsAsked, standIn));
}
