using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>How high a family stands when Revit says z = 0, and the columns of a design that are found by it. Lengths in mm.</summary>
public class StandingTests
{
    private const double Mm = 1 / 304.8;
    private const string Column = "OST_StructuralColumns";

    [Theory]
    [InlineData(0, 5400.0, null, 5400.0, 5600.0, 5400)] // a structural column: base level 3000 + base offset 2400
    [InlineData(3000, 5400.0, null, 5400.0, 5600.0, 5400)] // an architectural one, whose point lies on its level
    [InlineData(0, 0.0, null, 0.0, 3000.0, 0)]
    [InlineData(0, null, 3000.0, 3000.0, 3800.0, 3000)] // any other family with the same zero
    [InlineData(0, null, 3000.0, -50.0, 100.0, 0)] // it stands on a face at 0 and only belongs to a higher level
    [InlineData(0, null, 3000.0, 200.0, 400.0, 0)] // the same with a body that begins above its point
    [InlineData(0, null, 0.0, 2400.0, 2500.0, 0)] // on the ground floor, with a body that hangs
    [InlineData(2700, null, 3000.0, 2600.0, 2700.0, 2700)] // a lamp below the floor of its level
    [InlineData(0, null, null, 3000.0, 3800.0, 0)] // nothing to compare with
    [InlineData(0, null, 3000.0, null, null, 0)]
    public void AZeroThatNothingElseSays_IsNotBelieved(double z, double? foot, double? onLevel, double? low, double? high, double expected)
    {
        double? Feet(double? mm) => mm * Mm;
        Assert.Equal(expected, Math.Round(Standing.Height(z * Mm, Feet(foot), Feet(onLevel), low == null ? null : (low.Value * Mm, high!.Value * Mm)) / Mm, 6));
    }

    [Fact]
    public void FourColumnsOnAWall_AnswerForTheirItems_ByTheirFoot()
    {
        var parts = new[] { (270, 270), (7730, 270), (7730, 5730), (270, 5730) }.Select((p, i) => Asked(i, p.Item1, p.Item2, 5400)).ToArray();
        DesignThing Built(long id, DesignPart part, double z) => new(id, Column, DesignForm.Point, new P3(part.From.X, part.From.Y, z), new P3(part.From.X, part.From.Y, z)) { Low = z, High = 5600 * Mm, Level = () => "Upper" };

        var real = DesignMatcher.Run(parts, [.. parts.Select((p, i) => Built(11 + i, p, Standing.Height(0, 5400 * Mm, null, null)))]);
        Assert.Equal([11, 12, 13, 14], parts.Select(p => real.Of(p).Single().Id));
        Assert.Empty(real.Extras);

        var raw = DesignMatcher.Run(parts, [.. parts.Select((p, i) => Built(11 + i, p, 0))]); // what was reported: each one missing and extra at once
        Assert.All(parts, p => Assert.Empty(raw.Of(p)));
        Assert.Equal(4, raw.Extras.Count);
    }

    [Fact]
    public void ASlantedColumn_IsFoundByThePointItStandsOn()
    {
        P3 foot = new(1000 * Mm, 1000 * Mm, 0), head = new(3000 * Mm, 1000 * Mm, 3000 * Mm);
        var slanted = new DesignThing(11, Column, DesignForm.Line, foot, head) { Low = 0, High = 3000 * Mm, Foot = foot, Level = () => "Ground" };
        var part = Asked(0, 1000, 1000, 0);
        Assert.Equal(11, DesignMatcher.Run([part], [slanted]).Of(part).Single().Id);
        var beside = Asked(0, 2000, 1000, 0); // the middle of its body lies here
        Assert.Empty(DesignMatcher.Run([beside], [slanted]).Of(beside));
    }

    private static DesignPart Asked(int item, double x, double y, double z)
    {
        var at = new P3(x * Mm, y * Mm, z * Mm);
        var part = new DesignPart(item, 0, "column " + x + " " + y, DesignForm.Point, at, at) { Level = "Upper", Low = z * Mm };
        part.Categories.Add(Column);
        return part;
    }
}
