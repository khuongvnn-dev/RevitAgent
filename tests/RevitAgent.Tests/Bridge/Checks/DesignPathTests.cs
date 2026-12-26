using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>A railing around three sides of a balcony, 4000 x 1500: one element for all segments, or several.</summary>
public class DesignPathTests
{
    private const double Mm = 1 / 304.8;

    private static readonly P3[] Balcony = Path(0, 0, 0, -1500, 4000, -1500, 4000, 0);

    [Fact]
    public void ARailingIsFoundByItsPath_WhicheverWayItIsDrawn_AndInPieces()
    {
        DesignPart[] parts = [Asked(0, Balcony), Asked(1, Path(0, 0, 0, -1500, 4000, -1500, 4000, 0), level: "Level 2")];
        DesignThing[] things = [Built(11, [.. Balcony.Reverse()]), Built(12, Path(0, 0, 0, -1500, 2000, -1500), "Level 2"), Built(13, Path(4000, 0, 4000, -1500, 2000, -1500), "Level 2"), Built(14, Path(6000, 0, 9000, 0))];
        var match = DesignMatcher.Run(parts, things);
        Assert.Equal(11, match.Of(parts[0]).Single().Id);
        Assert.Equal([12, 13], match.Of(parts[1]).Select(t => t.Id).Order());
        Assert.DoesNotContain(match.Extras, e => e.Id != 14);
    }

    [Fact]
    public void ADoubledRailingIsNoSecondPiece_AndOneAcrossTheCornerIsAnotherOne()
    {
        DesignPart[] parts = [Asked(0, Balcony)];
        var match = DesignMatcher.Run(parts, [Built(11, Balcony), Built(12, Balcony), Built(13, Path(4000, 0, 4600, 0))]);
        Assert.Equal(11, match.Of(parts[0]).Single().Id);
        Assert.Contains(12, match.Extras.Select(e => e.Id));

        var other = DesignMatcher.Run(parts, [Built(13, Path(4000, 0, 4900, 0))]);
        Assert.Empty(other.Of(parts[0]));
    }

    [Fact]
    public void APathWithinFiveMillimetres_IsRight()
    {
        Assert.Empty(Compare(Balcony, [.. Balcony.Reverse()]));
        Assert.Empty(Compare(Balcony, Path(3, 0, 3, -1497, 4000, -1500, 4000, 0)));
        Assert.Empty(Compare(Balcony, Path(0, 0, 0, -1500, 2500, -1500), Path(2500, -1500, 4000, -1500, 4000, 0))); // two pieces
        P3[] ring = [.. Balcony, Balcony[0]];
        Assert.Empty(Compare(ring, [ring[2], ring[3], ring[0], ring[1], ring[2]])); // closed: begun at another corner
    }

    [Theory]
    [InlineData("corner", "0 0 0 -1400 4000 -1500 4000 0")]
    [InlineData("end", "0 0 0 -1500 4000 -1500 4000 -300")]
    [InlineData("start", "0 -200 0 -1500 4000 -1500 4000 0")]
    public void ADifferenceIsToldWhereItIs(string what, string built) => Assert.Equal(what, Compare(Balcony, Path([.. built.Split(' ').Select(double.Parse)])).First());

    [Fact]
    public void AGapBetweenPieces_AndABulge_AreDifferences()
    {
        Assert.Equal(["path length"], Compare(Balcony, Path(0, 0, 0, -1500, 1800, -1500), Path(2700, -1500, 4000, -1500, 4000, 0)));
        Assert.NotEmpty(Compare(Path(0, 0, 4000, 0), Path(0, 0, 2000, 20, 4000, 0)));
    }

    [Fact]
    public void AMovedRailing_IsToldOnceAsMoved()
    {
        var check = DesignKinds.Compare("mm");
        DesignPath.Compare(check, Path(0, 0, 4000, 0), [Path(0, 60, 4000, 60)]);
        Assert.Equal(60.0, check.MovedBy());
    }

    private static List<object?> Compare(P3[] asked, params P3[][] pieces)
    {
        var check = DesignKinds.Compare("mm");
        DesignPath.Compare(check, asked, pieces);
        return check.Differs.Select(d => d["what"]).ToList();
    }

    private static DesignPart Asked(int item, P3[] path, string level = "Level 1")
    {
        var part = new DesignPart(item, 0, "railing " + item, DesignForm.Area, Low(path), High(path)) { Path = path, InPieces = true, Level = level };
        part.Categories.Add("OST_StairsRailing");
        return part;
    }

    private static DesignThing Built(long id, P3[] path, string level = "Level 1") => new(id, "OST_StairsRailing", DesignForm.Area, Low(path), High(path)) { Path = path, Level = () => level };

    private static P3 Low(P3[] path) => new(path.Min(p => p.X), path.Min(p => p.Y), 0);

    private static P3 High(P3[] path) => new(path.Max(p => p.X), path.Max(p => p.Y), 0);

    private static P3[] Path(params double[] xy) => Enumerable.Range(0, xy.Length / 2).Select(i => new P3(xy[2 * i] * Mm, xy[(2 * i) + 1] * Mm, 0)).ToArray();
}
