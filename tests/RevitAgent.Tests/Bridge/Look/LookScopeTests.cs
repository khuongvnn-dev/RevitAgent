using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Look;

namespace RevitAgent.Tests.Bridge;

/// <summary>ids and points in one call: the picture holds both, and the answer says when the points did not do what one would expect. Lengths in mm.</summary>
public class LookScopeTests
{
    private const double Mm = 1 / 304.8;
    private const double Margin = 400 * Mm;

    // The live call of 2026-12-27: a sliding door in a wall of 23 m, and points around the door.
    private static readonly (long, Box)[] DoorAndLongWall = [(1080308, B(22000, -60, 500, 24600, 60, 2500)), (1072733, B(20200, -50, 0, 43400, 50, 3000))];
    private static readonly Box AroundTheDoor = B(21500, -500, 400, 25100, 500, 2700);

    [Fact]
    public void TheFrame_HoldsTheIdsAndThePoints()
    {
        var beside = B(10000, -3000, 0, 12000, -1000, 3000);
        Holds(Look("plan", DoorAndLongWall, AroundTheDoor).Frame, DoorAndLongWall[1].Item2, AroundTheDoor);
        foreach (var from in new[] { "plan", "top", "front", "right", "3d" })
        {
            var (frame, note, shows) = Look(from, DoorAndLongWall, beside);
            Holds(frame, DoorAndLongWall[0].Item2, DoorAndLongWall[1].Item2, beside);
            Assert.True(shows, from);
            Assert.True(note is null, from + ": " + note);
        }
    }

    [Fact]
    public void PointsInsideWhatTheIdsNeed_AreSaidToMakeThePictureNoCloser()
    {
        var (_, note, shows) = Look("plan", DoorAndLongWall, AroundTheDoor);
        Assert.True(shows);
        Assert.Contains("no closer", note, StringComparison.Ordinal);
        Assert.Contains("1072733", note, StringComparison.Ordinal); // the element that makes it so wide
        Assert.Contains("23200", note, StringComparison.Ordinal);
        Assert.Contains("points without ids", note, StringComparison.Ordinal);
    }

    [Fact]
    public void PointsThatFillThePicture_NeedNoWord()
    {
        Assert.Null(Look("plan", [DoorAndLongWall[0]], AroundTheDoor).Note); // the door alone: the area is the larger one
        Assert.Null(Look("plan", [(7, B(21500, -500, 0, 25100, 500, 2700))], AroundTheDoor).Note); // as large as the element
        Assert.Null(Look("plan", [], AroundTheDoor).Note);
        Assert.Null(Look("plan", DoorAndLongWall, null).Note);
    }

    [Fact]
    public void PointsAboveTheCutOfThePlan_AreSaidToBeLeftOut()
    {
        var upstairs = B(21500, -500, 3400, 25100, 500, 5700);
        var (frame, note, shows) = Look("plan", DoorAndLongWall, upstairs, PlanCut.Of(0, [new PlanCut.Part(0, 2500 * Mm, true), new PlanCut.Part(upstairs.Min.Z, upstairs.Max.Z, true)]));
        Holds(frame, upstairs);
        Assert.False(shows);
        Assert.Contains("not in the picture", note, StringComparison.Ordinal);
        Assert.Contains("above the cut of the plan", note, StringComparison.Ordinal);
        Assert.True(Look("top", DoorAndLongWall, upstairs).Shows);
    }

    [Fact]
    public void PointsBeforeTheCutOfASection_AreSaidToBeLeftOut()
    {
        var before = B(22000, -2000, 0, 24000, -1000, 3000);
        var behind = B(22000, 1000, 0, 24000, 2000, 3000);
        (long, Box)[] door = [DoorAndLongWall[0]];
        var (_, note, shows) = Look("section", door, before);
        Assert.False(shows);
        Assert.Contains("in front of the cut", note, StringComparison.Ordinal);
        Assert.True(Look("section", door, behind).Shows);
        Assert.True(Look("section", door, B(22000, -2000, 0, 24000, 2000, 3000)).Shows); // cut in two: its farther half is there
    }

    private static Box B(double x0, double y0, double z0, double x1, double y1, double z1) => new(new P3(x0 * Mm, y0 * Mm, z0 * Mm), new P3(x1 * Mm, y1 * Mm, z1 * Mm));

    /// <summary>The frame as the Bridge makes it; a section looks north through the first element.</summary>
    private static (LookFrame Frame, string? Note, bool Shows) Look(string from, (long Id, Box Box)[] asked, Box? area, PlanCut? cut = null)
    {
        var scope = new LookScope(asked, area);
        var frame = from switch
        {
            "top" or "3d" => LookFrame.Solid(Eye.Of(from), scope.Boxes, Margin),
            "section" => LookFrame.Cut(Eye.Along(new P3(0, 1, 0)), scope.Boxes, Margin, asked[0].Box.Middle),
            _ => LookFrame.Around(Eye.Of(from), scope.Boxes, Margin),
        };
        cut ??= from == "plan" ? PlanCut.Of(0, scope.Boxes.Select(b => new PlanCut.Part(b.Min.Z, b.Max.Z, true)).ToList()) : null;
        return (frame, scope.Note(frame, cut, Margin, feet => Math.Round(feet / Mm).ToString(System.Globalization.CultureInfo.InvariantCulture) + " mm"), scope.ShowsArea(frame, cut));
    }

    private static void Holds(LookFrame frame, params Box[] boxes)
    {
        var corner = frame.Middle - (frame.Eye.Right * (frame.Width / 2)) - (frame.Eye.Up * (frame.Height / 2));
        Assert.All(boxes, b =>
        {
            var (u0, v0, u1, v1) = LookFrame.InPicture(b, corner, frame.Eye.Right, frame.Eye.Up);
            Assert.True(u0 >= 0 && v0 >= 0 && u1 <= frame.Width && v1 <= frame.Height, $"{b.Min} {b.Max} is outside the frame");
        });
    }
}
