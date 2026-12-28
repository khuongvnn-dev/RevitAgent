using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Which element of a model answers for which item of a design: a small house of 8 x 6 m with two storeys, made up for these tests.</summary>
public class DesignMatchTests
{
    private const double Mm = 1 / 304.8;
    private const string Wall = "OST_Walls";
    private const string Door = "OST_Doors";
    private const string Window = "OST_Windows";
    private const string Pipe = "OST_PipeCurves";

    [Fact]
    public void EveryItemFindsItsElement_AndWhatNobodyAskedForIsExtra()
    {
        DesignPart[] parts = [Asked(0, 0, 0, 8000, 0), Asked(1, 8000, 0, 8000, 6000), Point(2, Door, 2000, 0), Point(3, Window, 5000, 0, 900)];
        DesignThing[] things = [Built(11, 0, 0, 8000, 0), Built(12, 8000, 6000, 8000, 0), At(13, Door, 2000, 0), At(14, Window, 5000, 0, 900), At(15, Window, 7000, 0, 900), Built(16, 0, 3000, 8000, 3000)];

        var match = DesignMatcher.Run(parts, things);

        Assert.Equal([11, 12, 13, 14], parts.Select(p => match.Of(p).Single().Id));
        Assert.Equal([15, 16], match.Extras.Select(e => e.Id).Order());
        Assert.DoesNotContain(parts, match.IsWrongKind);
    }

    [Fact]
    public void AWindowWhereADoorWasAsked_IsAnotherKind_NotMissingPlusExtra()
    {
        DesignPart[] parts = [Point(0, Door, 2000, 0), Point(1, Window, 5000, 0)];
        DesignThing[] things = [At(11, Window, 2030, 0), At(12, Window, 5000, 0)];

        var match = DesignMatcher.Run(parts, things);

        Assert.Equal(11, match.Of(parts[0]).Single().Id);
        Assert.True(match.IsWrongKind(parts[0]));
        Assert.False(match.IsWrongKind(parts[1]));
        Assert.Empty(match.Extras);
    }

    [Theory]
    [InlineData("OST_StructuralColumns", "OST_Columns", 0, true)]
    [InlineData("OST_Doors", "OST_GenericModel", 0, true)]
    [InlineData("OST_Furniture", "OST_Casework", 100, true)]
    [InlineData("OST_Furniture", "OST_Casework", 450, false)] // only its neighbour
    [InlineData("OST_Doors", "OST_Furniture", 0, false)]
    public void OnlyARelatedKindAtThePlace_StandsInsteadOfTheAskedOne(string asked, string there, double beside, bool answers)
    {
        DesignPart[] parts = [Point(0, asked, 1000, 1000)];
        var match = DesignMatcher.Run(parts, [At(11, there, 1000 + beside, 1000)]);
        Assert.Equal(answers, match.IsWrongKind(parts[0]));
        Assert.Equal(answers ? 1 : 0, match.Of(parts[0]).Count);
    }

    [Fact]
    public void ASolidInTheRightCategory_IsAnotherKind_UnlessTheItemAsksForASolid()
    {
        var family = Point(0, "OST_Furniture", 1000, 1000);
        var solid = new DesignPart(1, 0, "solid", DesignForm.Area, P(3000, 1000), P(4000, 2000)) { Low = 0, Solid = true };
        solid.Categories.Add("OST_Furniture");
        DesignThing Body(long id, double x) => new(id, "OST_Furniture", DesignForm.Area, P(x, 500), P(x + 1000, 1500)) { Solid = true, Low = 0, High = 800 * Mm };

        var match = DesignMatcher.Run([family, solid], [Body(11, 500), new DesignThing(12, "OST_Furniture", DesignForm.Area, P(3000, 1000), P(4000, 2000)) { Solid = true }]);

        Assert.True(match.IsWrongKind(family));
        Assert.Equal(11, match.Of(family).Single().Id);
        Assert.False(match.IsWrongKind(solid));
        Assert.Equal(12, match.Of(solid).Single().Id);
    }

    [Fact]
    public void AMovedElementIsStillTheSameOne_ButNotTheOneOfTheNextRoom()
    {
        DesignPart[] parts = [Point(0, Door, 2000, 0), Point(1, Door, 6000, 0)];
        var match = DesignMatcher.Run(parts, [At(11, Door, 2400, 0), At(12, Door, 6000, 700)]);
        Assert.Equal(11, match.Of(parts[0]).Single().Id);
        Assert.Empty(match.Of(parts[1]));
        Assert.Equal(12, match.Extras.Single().Id);
    }

    [Fact]
    public void TheBestPairIsTakenFirst_AndTheTypeDecidesBetweenNeighbours()
    {
        DesignPart[] parts = [Point(0, Door, 1000, 0, type: "Single: 780"), Point(1, Door, 1300, 0, type: "Single: 650")];
        DesignThing[] things = [At(11, Door, 1020, 0, type: "650"), At(12, Door, 1290, 0, type: "650"), At(13, Door, 1020, 0, type: "780")];
        var match = DesignMatcher.Run(parts, things);
        Assert.Equal([13, 12], parts.Select(p => match.Of(p).Single().Id));
        Assert.Equal(11, match.Extras.Single().Id);
        Assert.Equal(parts[0], match.PlaceOf(match.Extras.Single()));
    }

    [Fact]
    public void AWallInTwoPieces_AnswersTogether_AndADoubledOneIsExtra()
    {
        DesignPart[] parts = [Asked(0, 0, 0, 8000, 0), Asked(1, 0, 400, 8000, 400)];
        DesignThing[] things = [Built(12, 3000, 0, 8000, 0), Built(11, 0, 0, 3000, 0), Built(13, 0, 0, 8000, 0, type: "Other")];
        parts[0].Type = "Basic Wall: Other";

        var one = DesignMatcher.Run(parts, things[..2]);
        Assert.Equal([11, 12], one.Of(parts[0]).Select(t => t.Id)); // in the order of the line, though the second wall is missing 400 mm beside it
        Assert.Empty(one.Of(parts[1]));
        Assert.Empty(one.Extras);

        var doubled = DesignMatcher.Run([parts[0]], things);
        Assert.Equal([13], doubled.Of(parts[0]).Select(t => t.Id));
        Assert.Equal([11, 12], doubled.Extras.Select(t => t.Id).Order());
        Assert.All(doubled.Extras, e => Assert.Equal(parts[0], doubled.PlaceOf(e)));
    }

    /// <summary>From a real model: a plinth of 450 x 430 mm, and 2.6 m above it, 7.5 mm off its line, a moulding of 6040 mm of another type.</summary>
    [Fact]
    public void AMouldingAboveAPlinth_IsNoSecondPieceOfIt()
    {
        var plinth = Asked(0, -12.5, 3650, -12.5, 4100, low: -130);
        plinth.Type = "Plinth 25";
        DesignThing Of(long id, double x, double y0, double y1, string type, double low, double height) => Built(id, x, y0, x, y1, type, low: low, height: height);
        var built = Of(11, -12.5, 3650, 4100, "Plinth 25", -130, 430);
        var moulding = Of(12, -20, -20, 6020, "Moulding 40", 2600, 280);

        var match = DesignMatcher.Run([plinth], [built, moulding]);
        Assert.Equal([11], match.Of(plinth).Select(t => t.Id));
        Assert.Equal([12], match.Extras.Select(t => t.Id)); // on the same level, and not in the list
        Assert.Null(match.PlaceOf(match.Extras.Single())); // but not doubled: it stands somewhere else

        Assert.Empty(DesignMatcher.Run([plinth], [moulding]).Of(plinth)); // without the plinth the item is missing, not 2.7 m too high
        moulding.Type = "Plinth 25";
        Assert.Equal([11], DesignMatcher.Run([plinth], [built, moulding]).Of(plinth).Select(t => t.Id)); // the same type up there is another one, too
    }

    [Fact]
    public void APieceOfAnotherType_IsTakenOnlyWhereNoneOfTheRightTypeStands()
    {
        var wall = Asked(0, 0, 0, 8000, 0);
        wall.Type = "200";
        DesignThing left = Built(11, 0, 0, 3000, 0), right = Built(12, 3000, 0, 8000, 0), painted = Built(13, 3000, 0, 8000, 0, type: "150");
        Assert.Equal([11, 12], DesignMatcher.Run([wall], [painted, left, right]).Of(wall).Select(t => t.Id));
        Assert.Equal([11, 13], DesignMatcher.Run([wall], [painted, left]).Of(wall).Select(t => t.Id)); // better told as a wrong type than as a gap and an extra wall
    }

    [Theory]
    [InlineData(0, 2700, true)]
    [InlineData(-300, 2700, true)] // a step in the foundation
    [InlineData(2100, 600, true)] // over an opening
    [InlineData(2700, 2700, false)] // the wall of the next storey
    [InlineData(3300, 300, false)]
    public void APieceOfAWall_StandsAtItsHeight(double low, double height, bool isPiece)
    {
        var wall = Asked(0, 0, 0, 8000, 0);
        var match = DesignMatcher.Run([wall], [Built(11, 0, 0, 5000, 0), Built(12, 5000, 0, 8000, 0, low: low, height: height)]);
        Assert.Equal(isPiece ? [11, 12] : [11], match.Of(wall).Select(t => t.Id));
    }

    [Theory]
    [InlineData(-3000, 6000, true)] // one wall over two storeys: its base differs, it is there
    [InlineData(-1500, 4200, true)]
    [InlineData(-3000, 3050, false)] // the wall below, which only touches the floor
    [InlineData(1500, 1200, false)]
    [InlineData(1000, 1700, true)]
    public void OfAWallWithoutATop_TheBaseDecides(double low, double height, bool answers)
    {
        var wall = Asked(0, 0, 0, 8000, 0);
        Assert.Equal(answers ? 1 : 0, DesignMatcher.Run([wall], [Built(11, 0, 0, 8000, 0, low: low, height: height)]).Of(wall).Count);
    }

    [Fact]
    public void OneWallBuiltForTwoItems_AnswersForOne_AndTheOtherIsToldWhereItIs()
    {
        DesignPart[] parts = [Asked(0, 0, 0, 5000, 0), Asked(1, 5000, 0, 8000, 0)];
        var match = DesignMatcher.Run(parts, [Built(11, 0, 0, 8000, 0)]);
        Assert.Equal(11, match.Of(parts[0]).Single().Id);
        Assert.Equal((11, parts[0]), match.TakenBy(parts[1]) is { } taken ? (taken.Thing.Id, taken.For) : default);
    }

    [Fact]
    public void APipeCutByAValve_IsOnePipe_AlsoWhenItRises()
    {
        DesignPart[] parts = [Run(0, P(0, 0, 2800), P(6000, 0, 2800)), Run(0, P(6000, 0, 2800), P(6000, 0, 5800), segment: 1)];
        DesignThing[] things = [Piece(11, P(0, 0, 2800), P(2900, 0, 2800)), Piece(12, P(5900, 0, 2800), P(3100, 0, 2800)), Piece(13, P(6000, 0, 2900), P(6000, 0, 5800)), Piece(14, P(0, 0, 3400), P(6000, 0, 3400))];
        var match = DesignMatcher.Run(parts, things);
        Assert.Equal([11, 12], match.Of(parts[0]).Select(t => t.Id));
        Assert.Equal([13], match.Of(parts[1]).Select(t => t.Id));
        Assert.Equal([14], match.Extras.Select(t => t.Id)); // another pipe above it, inside the box of the design and some more
    }

    [Fact]
    public void ARunOutsideTheBoxOfTheDesign_IsNotExtra_AndNoOtherCategoryIs()
    {
        var match = DesignMatcher.Run([Run(0, P(0, 0, 2800), P(6000, 0, 2800))], [Piece(11, P(0, 0, 2800), P(6000, 0, 2800)), Piece(12, P(0, 9000, 2800), P(6000, 9000, 2800)), At(13, Door, 3000, 0)]);
        Assert.Empty(match.Extras);
    }

    [Fact]
    public void ExtrasAreLookedForOnTheLevelsOfTheirOwnCategoryOnly_AndInTheScope()
    {
        DesignPart[] parts = [Asked(0, 0, 0, 8000, 0)];
        DesignThing upstairs = Built(12, 0, 3000, 8000, 3000, level: "Upper", low: 3000), hidden = Built(13, 0, 3000, 8000, 3000), far = Built(14, 90000, 0, 98000, 0);
        hidden.InScope = false;
        var match = DesignMatcher.Run(parts, [Built(11, 0, 0, 8000, 0), upstairs, hidden, far]);
        Assert.Equal([14], match.Extras.Select(e => e.Id)); // far away, but on the level of the design
    }

    [Fact]
    public void TheSameWallOnTheNextStorey_IsAnotherOne()
    {
        var ground = Asked(0, 0, 0, 8000, 0);
        var upper = Asked(1, 0, 0, 8000, 0, level: "Upper", low: 3000);
        var match = DesignMatcher.Run([ground, upper], [Built(11, 0, 0, 8000, 0, level: "Upper", low: 3000)]);
        Assert.Empty(match.Of(ground));
        Assert.Equal(11, match.Of(upper).Single().Id);
    }

    [Fact]
    public void ARoomIsFoundByAPointInIt_ElseByItsNumber()
    {
        DesignPart Room(int item, double x, double y, string number) => Of(new DesignPart(item, 0, "room " + item, DesignForm.Point, P(x, y), P(x, y)) { Level = "Ground", Name = number }, "OST_Rooms");
        DesignThing Made(long id, double x0, double x1, string number) => new(id, "OST_Rooms", DesignForm.Area, P(x0, 0), P(x1, 6000))
        {
            Name = number,
            Level = () => "Ground",
            Outline = () => [[x0 * Mm, 0], [x1 * Mm, 0], [x1 * Mm, 6000 * Mm], [x0 * Mm, 6000 * Mm]],
        };
        DesignPart[] parts = [Room(0, 1000, 5500, "1"), Room(1, 12000, 1000, "2"), Room(2, 7000, 1000, "3")];
        var match = DesignMatcher.Run(parts, [Made(11, 0, 4000, "9"), Made(12, 4000, 6000, "2")]);
        Assert.Equal(11, match.Of(parts[0]).Single().Id);
        Assert.Equal(12, match.Of(parts[1]).Single().Id);
        Assert.Empty(match.Of(parts[2]));
    }

    [Fact]
    public void ALevelAndAGridAreFoundByTheirNameFirst()
    {
        var level = Of(new DesignPart(0, 0, "level", DesignForm.Point, P(0, 0, 3000), P(0, 0, 3000)) { Name = "Upper", ByName = true, Low = 3000 * Mm }, "OST_Levels");
        DesignThing Level(long id, double z, string name) => new(id, "OST_Levels", DesignForm.Point, P(0, 0, z), P(0, 0, z)) { Name = name };
        Assert.Equal(12, DesignMatcher.Run([level], [Level(11, 3000, "Level 2"), Level(12, 3900, "upper")]).Of(level).Single().Id);
        Assert.Equal(11, DesignMatcher.Run([level], [Level(11, 3100, "Level 2"), Level(12, 6000, "Level 3")]).Of(level).Single().Id);
    }

    [Fact]
    public void TheOrderOfItemsAndElementsDoesNotMatter()
    {
        var random = new Random(7);
        var parts = new List<DesignPart>();
        var things = new List<DesignThing>();
        for (var i = 0; i < 60; i++)
        {
            var (x, y) = (random.Next(0, 9000), random.Next(0, 6000));
            parts.Add(i % 3 == 0 ? Asked(i, x, y, x + 3000, y) : Point(i, i % 3 == 1 ? Door : Window, x, y));
            things.Add(i % 3 == 0 ? Built(100 + i, x + random.Next(0, 300), y, x + 3000, y) : At(100 + i, random.Next(0, 4) == 0 ? Window : Door, x + random.Next(-300, 300), y));
        }

        string Told(IReadOnlyList<DesignPart> p, IReadOnlyList<DesignThing> t)
        {
            var match = DesignMatcher.Run(p, t);
            return string.Join(" ", parts.Select(part => part.Item + ":" + string.Join("+", match.Of(part).Select(e => e.Id)) + (match.IsWrongKind(part) ? "!" : string.Empty))) + " | " + string.Join(" ", match.Extras.Select(e => e.Id).Order());
        }

        var expected = Told(parts, things);
        Assert.Equal(expected, Told(parts.AsEnumerable().Reverse().ToList(), things));
        Assert.Equal(expected, Told(parts, things.AsEnumerable().Reverse().ToList()));
        Assert.Equal(expected, Told(parts.OrderBy(_ => random.Next()).ToList(), things.OrderBy(_ => random.Next()).ToList()));
    }

    [Fact]
    public void AThousandItemsAndTwentyThousandElements_TakeAMoment()
    {
        var things = Enumerable.Range(0, 20_000).Select(i => At(i, i % 2 == 0 ? Door : Window, i % 200 * 1500, i / 200 * 1500)).ToList();
        var parts = Enumerable.Range(0, 1_000).Select(i => Point(i, Door, i % 100 * 3000, i / 100 * 1500)).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var match = DesignMatcher.Run(parts, things);
        Assert.All(parts, p => Assert.Single(match.Of(p)));
        Assert.Equal(9_000, match.Extras.Count); // the other doors on this level
        Assert.True(watch.Elapsed.TotalSeconds < 10, watch.Elapsed.ToString());
    }

    [Fact]
    public void WhenTheTimeIsOver_NothingIsClaimed()
    {
        var things = Enumerable.Range(0, 2_000).Select(i => At(i, Door, i, 0)).ToList();
        var part = Point(0, Door, 1000, 0);
        var match = DesignMatcher.Run([part], things, () => true);
        Assert.True(match.Stopped);
        Assert.Empty(match.Of(part));
        Assert.Empty(match.Extras);
    }

    // ---- the small house ----

    private static P3 P(double x, double y, double z = 0) => new(x * Mm, y * Mm, z * Mm);

    private static DesignPart Of(DesignPart part, string category)
    {
        part.Categories.Add(category);
        return part;
    }

    private static DesignPart Asked(int item, double x0, double y0, double x1, double y1, string level = "Ground", double low = 0) =>
        Of(new DesignPart(item, 0, $"wall {x0} {y0} {x1} {y1} {level}", DesignForm.Line, P(x0, y0), P(x1, y1)) { InPlan = true, InPieces = true, Level = level, Low = low * Mm }, Wall);

    private static DesignPart Point(int item, string category, double x, double y, double z = 0, string? type = null) =>
        Of(new DesignPart(item, 0, $"{category} {x} {y} {z}", DesignForm.Point, P(x, y, z), P(x, y, z)) { Level = "Ground", Low = z * Mm, Type = type }, category);

    private static DesignPart Run(int item, P3 from, P3 to, int segment = 0) => Of(new DesignPart(item, segment, "pipe", DesignForm.Line, from, to) { InPieces = true, Level = "Ground" }, Pipe);

    private static DesignThing Built(long id, double x0, double y0, double x1, double y1, string type = "200", string level = "Ground", double low = 0, double height = 2700) =>
        new(id, Wall, DesignForm.Line, P(x0, y0, level == "Upper" ? 3000 : 0), P(x1, y1, level == "Upper" ? 3000 : 0)) // Revit's line of a wall lies on its level
        {
            Family = "Basic Wall", Type = type, Level = () => level, Low = low * Mm, High = (low + height) * Mm,
        };

    private static DesignThing At(long id, string category, double x, double y, double z = 0, string? type = null) =>
        new(id, category, DesignForm.Point, P(x, y, z), P(x, y, z)) { Family = "Single", Type = type, Level = () => "Ground", High = (z + 2000) * Mm };

    private static DesignThing Piece(long id, P3 from, P3 to) => new(id, Pipe, DesignForm.Line, from, to) { Level = () => "Somewhere" };
}
