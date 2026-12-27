using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>A wall given by the corners of its face: when points mean that, the plane of the wall and its outer side.</summary>
public class WallOutlineTests
{
    private const double Mm = 1 / 304.8;

    /// <summary>A gable over a base of 6 m that runs along +y at x = 1 m: its outer side is on the left, towards -x.</summary>
    private static readonly double[][] Gable = [At(1000, 0, 2800), At(1000, 6000, 2800), At(1000, 6000, 3500), At(1000, 3000, 5232), At(1000, 0, 3500)];

    [Fact]
    public void IsOne_WhenThreeOrMorePointsHaveDifferentHeights()
    {
        Assert.True(WallOutline.IsOne(Gable));
        Assert.True(WallOutline.IsOne([At(0, 0, 0), At(4000, 0, 0), At(2000, 0, 1.5)]));
    }

    [Fact]
    public void IsNotOne_ForARoute_SoThatRoutesOfWallsStayWhatTheyWere()
    {
        Assert.False(WallOutline.IsOne([At(0, 0, 0), At(0, 6000, 0), At(8000, 6000, 0), At(0, 0, 0)]));
        Assert.False(WallOutline.IsOne([At(0, 0, 2800), At(0, 6000, 2800.9), At(8000, 6000, 2799.1)])); // rounding, not a gable
        Assert.False(WallOutline.IsOne([At(0, 0, 0), At(5000, 0, 300)])); // two points are never a face: the Bridge refuses the slope
    }

    [Fact]
    public void Gable_KeepsItsCorners_AndIsMeasuredAlongTheWall()
    {
        var wall = new WallOutline(Gable);

        Assert.Equal(-1, wall.Off);
        Assert.Equal(5, wall.Corners.Count);
        for (var i = 0; i < Gable.Length; i++)
        {
            Near(Gable[i], wall.Corners[i]);
        }

        Near([0, 6000, 6000, 3000, 0], wall.Face.Select(p => p[0] / Mm).ToArray());
        Assert.All(Gable.Zip(wall.Face), x => Near(x.Second, wall.On(x.First))); // a body is measured where the corners are
        Near([2800, 2800, 3500, 5232, 3500], wall.Face.Select(p => p[1] / Mm).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // starts with a vertical edge
    [InlineData(2)]
    [InlineData(3)] // starts at the ridge
    [InlineData(4)]
    public void Outside_IsOnTheLeftOfTheBase_WhicheverCornerComesFirst(int first)
    {
        var corners = Gable.Skip(first).Concat(Gable.Take(first)).ToList();

        Near([-1, 0, 0], new WallOutline(corners).Outside);
        Near([1, 0, 0], new WallOutline(Enumerable.Reverse(corners).ToList()).Outside); // the base now runs along -y
    }

    [Theory]
    [InlineData(0, 1, 0, 0, 1)]
    [InlineData(90, 0, 1, -1, 0)]
    [InlineData(180, -1, 0, 0, -1)]
    [InlineData(270, 0, -1, 1, 0)]
    [InlineData(37, 0.798636, 0.601815, -0.601815, 0.798636)]
    public void Outside_IsAQuarterTurnLeftOfTheBase_InEveryDirection(double degrees, double alongX, double alongY, double outX, double outY)
    {
        var turn = degrees * Math.PI / 180;
        double[] On(double along, double z) => At(500 + (along * Math.Cos(turn)), -700 + (along * Math.Sin(turn)), z);

        var wall = new WallOutline([On(0, 0), On(6000, 0), On(3000, 2000)]);

        Assert.Equal(-1, wall.Off);
        Near([alongX * 6000 * Mm, alongY * 6000 * Mm, 0], [wall.Corners[1][0] - wall.Corners[0][0], wall.Corners[1][1] - wall.Corners[0][1], 0], 0.01);
        Near([outX, outY, 0], wall.Outside);
        Assert.Equal(1, Math.Sqrt(wall.Outside.Sum(v => v * v)), 9);
    }

    [Fact]
    public void CornersRoundedToMillimetres_AreAccepted_AndMovedIntoOnePlane()
    {
        for (var degrees = 1; degrees < 360; degrees += 7)
        {
            var turn = degrees * Math.PI / 180;
            double[] On(double along, double z) => At(Math.Round(12345.6 + (along * Math.Cos(turn))), Math.Round(-6543.2 + (along * Math.Sin(turn))), z);
            double[][] given = [On(0, 3300), On(7280, 3300), On(7280, 5900), On(3640, 7538), On(0, 5900)];

            var wall = new WallOutline(given);

            Assert.Equal(-1, wall.Off);
            for (var i = 0; i < given.Length; i++)
            {
                Assert.InRange(Math.Sqrt(given[i].Zip(wall.Corners[i], (a, b) => (a - b) * (a - b)).Sum()) / Mm, 0, 1.5);
                var toPlane = ((wall.Corners[i][0] - wall.Corners[0][0]) * wall.Outside[0]) + ((wall.Corners[i][1] - wall.Corners[0][1]) * wall.Outside[1]);
                Assert.Equal(0, toPlane, 9); // Revit takes only a profile that is exactly plane
            }
        }
    }

    [Theory]
    [InlineData(1001.9, -1, 1.9)] // rounding
    [InlineData(1002.1, 3, 2.1)]
    [InlineData(940, 3, 60)]
    public void ACornerBesideThePlane_IsNamedWithItsDistance(double x, int off, double distance)
    {
        double[][] points = [Gable[0], Gable[1], Gable[2], At(x, 3000, 5232), Gable[4]];

        var wall = new WallOutline(points);

        Assert.Equal(1, wall.Far);
        Assert.Equal(off, wall.Off);
        Assert.Equal(distance, wall.Distance / Mm, 3);
    }

    [Fact]
    public void ACornerFarAway_BecomesTheEndOfThePlane_AndTheNextOnesAreNamedBesideIt()
    {
        var wall = new WallOutline([Gable[0], Gable[1], At(5000, 6000, 3500), Gable[3], Gable[4]]);

        Assert.Equal(2, wall.Far);
        Assert.Equal(1, wall.Off);
        Assert.Equal(6000 * Math.Sin(Math.Atan2(4000, 6000)), wall.Distance / Mm, 3);
    }

    [Fact]
    public void ARouteWithOneWrongHeight_IsNotTakenForAFace()
    {
        var wall = new WallOutline([At(0, 0, 0), At(0, 6000, 0), At(8000, 6000, 30), At(8000, 0, 0)]);

        Assert.True(wall.Off > 0);
        Assert.True(wall.Distance > 1000 * Mm);
    }

    [Fact]
    public void AShortFirstEdge_DoesNotDecideThePlane()
    {
        // 100 mm of base with 1 mm of rounding, then 12 m of wall: along the first edge alone the far end would be 120 mm beside it.
        var wall = new WallOutline([At(0, 0, 0), At(100, 1, 0), At(12000, 0, 0), At(6000, 0, 3000)]);

        Assert.Equal(-1, wall.Off);
        Assert.Equal(2, wall.Far);
    }

    [Fact]
    public void ALastPointThatRepeatsTheFirst_IsLeftOut()
    {
        Assert.Equal(5, new WallOutline([.. Gable, Gable[0]]).Corners.Count);
    }

    [Fact]
    public void PointsAboveEachOther_GiveAFaceWithoutWidth_ForTheOutlineCheckToRefuse()
    {
        var wall = new WallOutline([At(5, 5, 0), At(5, 5, 1000), At(5, 5, 2000)]);

        Assert.All(wall.Face, p => Assert.Equal(0, p[0]));
        Assert.All(wall.Outside, v => Assert.False(double.IsNaN(v)));
    }

    private static double[] At(double x, double y, double z) => [x * Mm, y * Mm, z * Mm];

    private static void Near(double[] expected, double[] actual, double within = 1e-6)
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.All(expected.Zip(actual), p => Assert.InRange(p.Second, p.First - within, p.First + within));
    }
}
