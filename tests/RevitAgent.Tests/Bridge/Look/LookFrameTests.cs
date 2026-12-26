using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Look;

namespace RevitAgent.Tests.Bridge;

/// <summary>The arithmetic of a close look: directions, the frame, the heights of a plan, the size of the picture. Lengths in mm here.</summary>
public class LookFrameTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static Box B(double x0, double y0, double z0, double x1, double y1, double z1) => new(P(x0, y0, z0), P(x1, y1, z1));

    private static void Same(P3 expected, P3 actual) => Assert.True(expected.DistanceTo(actual) < 1e-6, $"expected {expected}, got {actual}");

    private static void SameMm(double expected, double feet) => Assert.Equal(expected, feet / Mm, 3);

    // ---- directions ----

    [Theory]
    [InlineData("plan", 0, 0, -1, 1, 0, 0, 0, 1, 0)]
    [InlineData("top", 0, 0, -1, 1, 0, 0, 0, 1, 0)]
    [InlineData("front", 0, 1, 0, 1, 0, 0, 0, 0, 1)]
    [InlineData("back", 0, -1, 0, -1, 0, 0, 0, 0, 1)]
    [InlineData("left", 1, 0, 0, 0, -1, 0, 0, 0, 1)]
    [InlineData("right", -1, 0, 0, 0, 1, 0, 0, 0, 1)]
    public void EachWord_LooksItsWay_WithRightAndUpAsOnADrawing(string from, double lx, double ly, double lz, double rx, double ry, double rz, double ux, double uy, double uz)
    {
        var eye = Eye.Of(from);
        Same(new P3(lx, ly, lz), eye.Look);
        Same(new P3(rx, ry, rz), eye.Right);
        Same(new P3(ux, uy, uz), eye.Up);
    }

    [Fact]
    public void ThreeD_LooksDownFromTheSouthEast_WithTheVerticalUpright()
    {
        var eye = Eye.Of("3d");
        Same(new P3(-1, 1, -1).Unit(), eye.Look);
        Assert.True(eye.Up.Z > 0.8);
        Assert.Equal(0, eye.Right.Z, 9);
        foreach (var (a, b) in new[] { (eye.Look, eye.Right), (eye.Look, eye.Up), (eye.Right, eye.Up) })
        {
            Assert.Equal(0, a.Dot(b), 9);
        }

        Same(eye.Up, eye.Right.Cross(eye.Look));
    }

    [Theory]
    [InlineData(1, 0, 0, 1)] // a run to the east is drawn from left to right, seen to the north
    [InlineData(-1, 0, 0, 1)] // whichever way it was drawn
    [InlineData(0, 1, -1, 0)]
    [InlineData(0, -1, -1, 0)]
    [InlineData(1, 1, -1, 1)]
    public void ASectionAcross_LooksSquareToTheRun(double x, double y, double lookX, double lookY)
    {
        var look = Eye.SectionLook("across", null, [new P3(x, y, 0)]);
        Same(new P3(lookX, lookY, 0).Unit(), look);
        Assert.Equal(1, Math.Abs(Eye.Along(look).Right.Dot(new P3(x, y, 0).Unit())), 9);
    }

    [Theory]
    [InlineData(1, 0, 1, 0)]
    [InlineData(-1, 0, 1, 0)]
    [InlineData(0, -1, 0, 1)]
    [InlineData(1, -1, -1, 1)]
    public void ASectionAlong_LooksDownTheRun(double x, double y, double lookX, double lookY) =>
        Same(new P3(lookX, lookY, 0).Unit(), Eye.SectionLook("along", null, [new P3(x, y, 0)]));

    [Fact]
    public void TheFirstElementWithADirectionDecides_AndANamedDirectionWins()
    {
        Same(new P3(-1, 0, 0), Eye.SectionLook(null, null, [null, new P3(0, 5, 0), new P3(5, 0, 0)]));
        Same(new P3(1, 0, 0), Eye.SectionLook("across", new P3(7, 0, 3), [new P3(5, 0, 0)]));
        Same(new P3(0, 1, 0), Eye.SectionLook(null, null, [null]));
        Same(new P3(0, 1, 0), Eye.SectionLook("across", null, [new P3(0, 0, 3)]));
        Same(new P3(0, 1, 0), Eye.SectionLook("across", null, [new P3(3, 0, 1)])); // a sloped run counts by its level part
    }

    [Theory]
    [InlineData("along", 0, 0, 1, false, "from top")]
    [InlineData("along", 0, 0, 0, true, "[x,y]")]
    public void ALookThatHasNoMeaning_SaysWhatToPass(string word, double x, double y, double z, bool noAxis, string expected) =>
        Assert.Contains(expected, Assert.Throws<FormatException>(() => Eye.SectionLook(word, null, [noAxis ? null : new P3(x, y, z)])).Message);

    [Fact]
    public void AVerticalDirection_IsNoSection() =>
        Assert.Contains("vertical cut", Assert.Throws<FormatException>(() => Eye.SectionLook(null, new P3(0, 0, 1), [])).Message);

    // ---- the frame ----

    [Fact]
    public void AFrame_IsTheElementsWithTheMargin_AndStartsJustBeforeThem()
    {
        var frame = LookFrame.Around(Eye.Of("front"), [B(1000, 200, 0, 2000, 300, 2100)], 500 * Mm);
        SameMm(2000, frame.Width);
        SameMm(3100, frame.Height);
        Same(P(1500, 170, 1050), frame.Middle);
        SameMm(30 + 100 + 500, frame.Depth);
        Assert.Null(frame.Room);
    }

    [Fact]
    public void TheFrameOfALongRun_IsAtLeastAThirdAsHigh()
    {
        var frame = LookFrame.Around(Eye.Of("plan"), [B(0, 0, 0, 30000, 100, 100)], 500 * Mm);
        SameMm(31000, frame.Width);
        SameMm(31000 / 3.0, frame.Height);
        SameMm(50, frame.Middle.Y);
    }

    [Fact]
    public void ACut_StartsInItsPlane_AndReachesTheLastElement()
    {
        // a sleeve in the middle of a beam that runs east, and a second element 2 m behind
        var frame = LookFrame.Cut(Eye.Along(new P3(0, 1, 0)), [B(0, -200, 2600, 6000, 200, 3000), B(2900, 2000, 2700, 3100, 2200, 2900)], 500 * Mm, P(3000, 0, 2800));
        SameMm(0, frame.Middle.Y);
        SameMm(2200 + 500, frame.Depth);
        SameMm(7000, frame.Width);
    }

    [Fact]
    public void TheRegion_HoldsWhatThePictureCanShow()
    {
        var front = LookFrame.Around(Eye.Of("front"), [B(1000, 200, 0, 2000, 300, 2100)], 500 * Mm).Region();
        Same(P(500, 170, -500), front.Min);
        Same(P(2500, 800, 2600), front.Max);
        var plan = LookFrame.Around(Eye.Of("plan"), [B(1000, 200, 0, 2000, 1200, 2100)], 500 * Mm).Region(PlanCut.Of(0, [Part(0, 2100, true)]));
        Same(P(500, -300, -100), plan.Min);
        Same(P(2500, 1700, 2200), plan.Max);
        var solid = LookFrame.Solid(Eye.Of("3d"), [B(0, 0, 0, 1000, 1000, 1000)], 500 * Mm);
        Same(solid.Room!.Value.Max, solid.Region().Max);
    }

    [Fact]
    public void TheMargin_IsATenthOfTheSize_ButNeverLessThanHalfAMeter()
    {
        SameMm(500, LookFrame.DefaultMargin([B(0, 0, 0, 900, 100, 2100)]));
        SameMm(1200, LookFrame.DefaultMargin([B(0, 0, 0, 5000, 100, 2100), B(8000, 0, 0, 12000, 100, 2100)]));
    }

    [Fact]
    public void NothingToLookAt_IsSaid() => Assert.Throws<FormatException>(() => LookFrame.DefaultMargin([]));

    [Fact]
    public void ASectionBox_IsTightWhereTheEyeLooksIn()
    {
        var room = LookFrame.Solid(Eye.Of("3d"), [B(0, 0, 0, 1000, 1000, 1000)], 500 * Mm).Room!.Value;
        Same(P(-500, -30, -500), room.Min); // seen from the south-east above: open to the east, south and top
        Same(P(1030, 1500, 1030), room.Max);
    }

    [Fact]
    public void ThePictureOfASectionBox_HoldsAllItsCorners()
    {
        var frame = LookFrame.Solid(Eye.Of("3d"), [B(0, 0, 0, 4000, 1000, 2500)], 500 * Mm);
        var corner = frame.Middle - (frame.Eye.Right * (frame.Width / 2)) - (frame.Eye.Up * (frame.Height / 2));
        var (u0, v0, u1, v1) = LookFrame.InPicture(frame.Room!.Value, corner, frame.Eye.Right, frame.Eye.Up);
        Assert.True(u0 > 0 && v0 > 0 && u1 < frame.Width && v1 < frame.Height);
        Assert.True(u1 - u0 > 0.94 * frame.Width);
    }

    [Fact]
    public void SeenFromTheTop_TheSectionBoxFillsThePicture_AlsoBesideALongRun()
    {
        var frame = LookFrame.Solid(Eye.Of("top"), [B(0, 0, 2700, 12000, 100, 2800)], 500 * Mm);
        var room = frame.Room!.Value;
        SameMm(13000, frame.Width);
        SameMm(13000 / 3.0, frame.Height);
        SameMm(13000, room.Max.X - room.Min.X);
        SameMm(13000 / 3.0, room.Max.Y - room.Min.Y);
        SameMm(2830, room.Max.Z);
        SameMm(2200, room.Min.Z);
    }

    [Fact]
    public void ABox_IsFoundInThePicture_FromItsLeftBottomCorner()
    {
        var eye = Eye.Of("back"); // the picture's right is west
        var (u0, v0, u1, v1) = LookFrame.InPicture(B(1000, 0, 200, 2000, 100, 900), P(5000, 0, 0), eye.Right, eye.Up);
        SameMm(3000, u0);
        SameMm(4000, u1);
        SameMm(200, v0);
        SameMm(900, v1);
    }

    // ---- the heights of a plan ----

    private static PlanCut.Part Part(double low, double high, bool isCut) => new(low * Mm, high * Mm, isCut);

    [Fact]
    public void Doors_AreCutAtTheUsualHeight()
    {
        var cut = PlanCut.Of(3000 * Mm, [Part(3000, 5100, true), Part(3000, 5200, true)]);
        SameMm(4200, cut.Cut);
        Assert.True(cut.Top > 5200 * Mm && cut.Bottom < 3000 * Mm);
    }

    [Fact]
    public void AHighWindow_IsCutThroughItsMiddle() => SameMm(2100, PlanCut.Of(0, [Part(1800, 2400, true)]).Cut);

    [Fact]
    public void ADuctUnderTheCeiling_IsSeenFromJustAboveIt()
    {
        var cut = PlanCut.Of(0, [Part(2700, 3000, false)]);
        SameMm(3100, cut.Cut);
        Assert.True(cut.Top >= cut.Cut && cut.Bottom < 0);
    }

    [Fact]
    public void AFootingUnderTheLevel_IsInsideTheRange()
    {
        var cut = PlanCut.Of(0, [Part(-1500, -900, false)]);
        SameMm(-800, cut.Cut);
        Assert.True(cut.Bottom < -1500 * Mm && cut.Top > cut.Cut);
    }

    [Fact]
    public void TheCutThatMeetsMostElementsWins() => SameMm(2100, PlanCut.Of(0, [Part(1800, 2400, true), Part(1900, 2300, true), Part(0, 1300, true)]).Cut);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2999, 2)]
    [InlineData(2400, 1)]
    [InlineData(2600, 2)] // a slab that hangs under its level belongs to it
    [InlineData(-9000, 0)]
    public void TheLevelUnderTheElements(double low, int expected) => Assert.Equal(expected, PlanCut.LevelUnder([-3000 * Mm, 0, 3000 * Mm], low * Mm));

    [Fact]
    public void LevelsInAnyOrder_AndNone()
    {
        Assert.Equal(2, PlanCut.LevelUnder([6000 * Mm, 3000 * Mm, 0], 100 * Mm));
        Assert.Equal(-1, PlanCut.LevelUnder([], 0));
    }

    // ---- the picture ----

    [Theory]
    [InlineData(4000, 2000, 1200, 1200, false, 20)]
    [InlineData(2000, 4000, 1200, 1200, true, 20)]
    [InlineData(200000, 100000, 1200, 1200, false, 985)]
    [InlineData(100, 100, 4096, 4096, false, 1)]
    [InlineData(4000, 2000, 10, 64, false, 370)]
    [InlineData(4000, 2000, 9999, 4096, false, 6)]
    public void ThePictureHasItsPixelsOnTheLongSide_AndAScaleWithThinLines(double width, double height, int asked, int pixels, bool upright, int scale)
    {
        var size = PictureSize.Of(width * Mm, height * Mm, asked);
        Assert.Equal((pixels, upright, scale), (size.Pixels, size.IsUpright, size.Scale));
    }

    // ---- the reasons ----

    [Fact]
    public void TheReasonNamesWhatToDo()
    {
        Assert.Contains("above the cut", new WhyHidden { Near = -900 * Mm, Far = -100 * Mm, Depth = 1 }.Text());
        Assert.Contains("in front of the cut", new WhyHidden { From = "section", Near = -900 * Mm, Far = -100 * Mm, Depth = 1 }.Text());
        Assert.Contains("larger margin", new WhyHidden { From = "section", Near = 9, Far = 10, Depth = 5 }.Text());
        Assert.Contains("try another from", new WhyHidden { Near = 1, Far = 2, Depth = 5 }.Text());
        Assert.Contains("annotations true", new WhyHidden { IsLeftOutAnnotation = true }.Text());
        Assert.Contains("'Level 1'", new WhyHidden { OwnerView = "Level 1", HasBody = false }.Text());
        Assert.Contains("no shape", new WhyHidden { HasBody = false }.Text());
        Assert.Contains("closed", new WhyHidden { WorksetIsClosed = true, HasBody = false }.Text());
        Assert.Contains("'Option 2'", new WhyHidden { OtherOption = "Option 2" }.Text());
        Assert.Contains("Pipes is hidden", new WhyHidden { HiddenCategory = "Pipes" }.Text());
    }

    [Theory]
    [InlineData("Demolished", "demolished")]
    [InlineData("Past", "demolished")]
    [InlineData("Future", "not built yet")]
    [InlineData("New", "try another from")]
    [InlineData("None", "try another from")]
    public void OnlyAPhaseThatHidesIsAReason(string phase, string expected) => Assert.Contains(expected, new WhyHidden { Phase = phase, Near = 1, Far = 2, Depth = 5 }.Text());

    // ---- the words ----

    [Theory]
    [InlineData("3D", "3d")]
    [InlineData(" Section ", "section")]
    [InlineData("north", null)]
    [InlineData(null, null)]
    public void WordsAreForgiving(string? given, string? expected) => Assert.Equal(expected, LookWords.Word(LookWords.From, given));

    /// <summary>The highlight can only be looked for in a style that draws lines, so the default of every direction must be one.</summary>
    [Fact]
    public void EveryDefaultStyleExists_AndDrawsEdges() => Assert.All(LookWords.From, f =>
    {
        Assert.Contains(RevitAgent.Contracts.Bridge.EditVocabulary.VisualStyles, s => s.Style == LookWords.DefaultStyle(f));
        Assert.True(LookWords.DrawsEdges(LookWords.DefaultStyle(f)));
    });
}
