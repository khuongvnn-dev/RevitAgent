using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.ShopDrawing;

/// <summary>Chains of dimensions without Revit: direction, order, the line, what is refused, and the comparison with what Revit measures.</summary>
public class DimensionPlanTests
{
    private const double Mm = 1 / 304.8;

    private static readonly P3 X = new(1, 0, 0);
    private static readonly P3 Y = new(0, 1, 0);
    private static readonly P3 Z = new(0, 0, 1);

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static DimensionRef Plane(long id, string face, P3 at, P3 normal, bool exact = true) => new(id, [DimensionOption.Plane(face, at, normal, exact)]);

    private static DimensionRef Line(long id, P3 at, P3 along) => new(id, [DimensionOption.Line("center", at, along)]);

    private static DimensionPlan Plan(params DimensionRef[] refs)
    {
        var problems = new List<string>();
        var plan = DimensionPlan.Make(refs, X, Y, problems);
        Assert.Empty(problems);
        return plan!;
    }

    private static string Problem(P3 right, P3 up, params DimensionRef[] refs)
    {
        var problems = new List<string>();
        Assert.Null(DimensionPlan.Make(refs, right, up, problems));
        return string.Join("; ", problems);
    }

    [Fact]
    public void TheChain_RunsFromLeftToRight_WhateverTheOrderAndTheSideOfTheFaces()
    {
        var plan = Plan(Plane(3, "interior", P(6000, 0, 0), X * -1), Line(1, P(0, 900, 0), Y), Plane(2, "exterior", P(5800, 0, 0), X), Line(4, P(6400, 0, 500), Y));
        Assert.Equal(["1:center", "2:exterior", "3:interior", "4:center"], plan.Stops.Select(s => s.Name));
        Assert.Equal([1, 2, 0, 3], plan.Stops.Select(s => s.Index));
        Assert.Equal((1.0, 0.0), (plan.Direction.X, plan.Direction.Y));
        Assert.Equal(5800, DimensionPlan.Expected(plan.Stops[0], plan.Stops[1])!.Value / Mm, 6);
        var (from, to) = plan.LineThrough(P(2000, -1500, 0));
        Assert.Equal((-1500.0, -1500.0), (Math.Round(from.Y / Mm, 6), Math.Round(to.Y / Mm, 6)));
        Assert.True(from.X < 0 && to.X > 6400 * Mm);
    }

    [Fact]
    public void AVerticalChain_RunsUpward_AlsoInASection()
    {
        Assert.Equal([1L, 2L], Plan(Plane(2, "top", P(0, 400, 0), Y * -1), Plane(1, "top", P(0, 100, 0), Y * -1)).Stops.Select(s => s.Ref.Id));
        var problems = new List<string>();
        var section = DimensionPlan.Make([Plane(8, "center", P(0, 0, 3000), Z), Plane(7, "center", P(0, 0, 0), Z), Plane(9, "top", P(0, 0, 200), Z)], X, Z, problems)!;
        Assert.Equal([7L, 9, 8], section.Stops.Select(s => s.Ref.Id));
        Assert.Equal((0.0, 0.0, 1.0), (section.Direction.X, section.Direction.Y, section.Direction.Z));
    }

    [Fact]
    public void AnEntryWithTwoDirections_FollowsTheOthers()
    {
        DimensionRef Column(long id, double x, double y) => new(id, [DimensionOption.Plane("center", P(x, y, 0), X, false), DimensionOption.Plane("center", P(x, y, 0), Y, false)]);
        Assert.Equal(1, Plan(Column(1, 0, 0), Line(2, P(0, 700, 0), X)).Direction.Y, 9); // the pipe runs along x
        Assert.Equal(1, Plan(Column(1, 0, 0), Column(2, 6000, 0)).Direction.X, 9); // the direction in which they are apart
        var alongY = Plan(Column(1, 0, 0), Column(2, 0, 6000));
        Assert.Equal((0.0, 1.0), (alongY.Direction.X, alongY.Direction.Y));
        Assert.Null(DimensionPlan.Expected(alongY.Stops[0], alongY.Stops[1])); // planes inside families are only known roughly
    }

    [Fact]
    public void ReferencesThatAreNotParallel_AreNamed()
    {
        var turned = new P3(Math.Cos(0.0349066), Math.Sin(0.0349066), 0); // 2 degrees
        Assert.Equal(
            "the references are not parallel: 1:exterior, 3:center run one way, but 2:exterior is turned by 2 degrees. Make one dimension per direction",
            Problem(X, Y, Plane(1, "exterior", P(0, 0, 0), X), Plane(2, "exterior", P(500, 0, 0), turned), Line(3, P(900, 0, 0), Y)));
        Assert.Contains("2:center is turned by 90 degrees", Problem(X, Y, Line(1, P(0, 0, 0), Y), Line(2, P(500, 0, 0), X)));
    }

    [Fact]
    public void ASegmentWithoutLength_IsRefusedWithBothIds()
    {
        Assert.Equal(
            "1:exterior and 2:center lie on one line: the segment between them would have no length. Leave one of them out",
            Problem(X, Y, Plane(1, "exterior", P(500, 0, 0), X), Line(2, P(500.05, 3000, 0), Y), Line(3, P(900, 0, 0), Y)));
        Assert.Contains("are the same reference", Problem(X, Y, Plane(1, "left", P(0, 0, 0), X, false), Plane(1, "left", P(0, 0, 0), X, false)));
        Assert.Equal(2, Plan(Plane(1, "exterior", P(500, 0, 0), X), Line(2, P(500.2, 3000, 0), Y)).Stops.Count);
    }

    [Fact]
    public void WhatTheViewDoesNotShowAsALine_IsRefusedWithTheRightView()
    {
        Assert.Contains("no dimension can go to it: 7:center", Problem(X, Y, Plane(7, "center", P(0, 0, 0), Z), Line(1, P(0, 0, 0), Y)));
        Assert.Contains("a section for levels", Problem(X, Y, Plane(7, "center", P(0, 0, 0), Z), Line(1, P(0, 0, 0), Y)));
        Assert.Contains("5:center", Problem(X, Y, Line(5, P(0, 0, 0), Z), Line(1, P(0, 0, 0), Y))); // a riser is a dot in a plan
    }

    [Fact]
    public void EachSegment_HasTheValueOfRevit_AndTheCoordinatesOnlyWhenTheyDiffer()
    {
        var plan = Plan(Line(1, P(0, 0, 0), Y), Plane(2, "exterior", P(1500, 0, 0), X), Plane(3, "center", P(2000, 0, 0), X, false));
        var rows = DimensionPlan.Rows([(plan.Stops[0], plan.Stops[1], 1512.5 * Mm, "1513"), (plan.Stops[1], plan.Stops[2], 800 * Mm, "800")], "mm", out var differing);
        Assert.Equal(1, differing);
        Assert.Equal(("1:center", "2:exterior", 1512.5, "1513", 1500.0), (rows[0]["from"], rows[0]["to"], rows[0]["value"], rows[0]["text"], rows[0]["by_coordinates"]));
        Assert.False(rows[1].ContainsKey("by_coordinates"));
        DimensionPlan.Rows([(plan.Stops[0], plan.Stops[1], 1500.09 * Mm, "1500")], "mm", out differing);
        Assert.Equal(0, differing);
    }

    [Fact]
    public void TheReferencesOfTheFinishedDimension_AreNamed_AlsoTwoFacesOfOneWall()
    {
        var plan = Plan(Line(1, P(0, 0, 0), Y), Plane(2, "exterior", P(1500, 0, 0), X), Plane(2, "interior", P(1700, 0, 0), X), Line(3, P(4000, 0, 0), Y));
        var keys = plan.Stops.ToDictionary(s => s, s => (string?)(s.Name + "/key"));
        List<string?> Names((long, string?)[] listed) => [.. plan.InOrder(listed, keys).Select(s => s?.Name)];
        Assert.Equal(["1:center", "2:exterior", "2:interior", "3:center"], Names([(1, null), (2, null), (2, null), (3, null)]));
        Assert.Equal(["3:center", "2:interior", "2:exterior", "1:center"], Names([(3, null), (2, null), (2, null), (1, null)]));
        Assert.Equal(["1:center", "2:interior", "2:exterior", "3:center"], Names([(1, null), (2, "2:interior/key"), (2, null), (3, null)]));
        Assert.Equal(["1:center", null], Names([(1, null), (9, null)]));
    }

    [Theory]
    [InlineData("""["123:exterior", 456, "7: Core Center"]""", "")]
    [InlineData("""["123:outside", 456]""", "the face must be one of exterior, interior, core_exterior")]
    [InlineData("""["wall", 456]""", "refs has 'wall': write an element id, or id:face")]
    [InlineData("""[123]""", "refs must list at least 2 references")]
    [InlineData("123", "refs must list at least 2 references")]
    public void TheListOfReferences_IsCheckedBeforeRevit(string json, string expected)
    {
        var problems = string.Join("; ", DimensionWords.Problems(json));
        Assert.Contains(expected, problems);
        Assert.Equal(expected.Length == 0, problems.Length == 0);
    }

    [Fact]
    public void AnEntry_HasAnIdAndMaybeAFace()
    {
        Assert.Equal((123L, "core_center"), DimensionWords.Read("123: Core Center", out _));
        Assert.Equal((456L, null), DimensionWords.Read(456L, out _));
        Assert.Null(DimensionWords.Read("-5", out var problem));
        Assert.NotNull(problem);
    }
}
