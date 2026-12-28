using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>The read-back of new and changed elements: what counts as a difference and how it is told.</summary>
public class ComparisonTests
{
    private const double Mm = 1 / 304.8;

    [Theory]
    [InlineData(0.49, true)]
    [InlineData(-0.49, true)]
    [InlineData(0.51, false)]
    public void Length_ToleratesHalfAMillimetre(double off, bool same)
    {
        var check = new Comparison("mm");

        Assert.Equal(same, check.Length("height", 3000 * Mm, (3000 + off) * Mm));
        Assert.Equal(1, check.Count);
        Assert.Equal(same ? 0 : 1, check.Differs.Count);
    }

    [Fact]
    public void Length_IsToldInTheUnitOfTheCall()
    {
        var check = new Comparison("mm");
        check.Length("length", 5000 * Mm, 4900.123456 * Mm);

        Assert.Equal("""{"what":"length","asked":5000,"got":4900.12,"unit":"mm"}""", WireJson.Serialize(check.Differs[0]));
    }

    [Fact]
    public void WithoutUnit_LengthsAreFeet()
    {
        var check = new Comparison(null);
        check.Length("length", 10, 9.5);

        Assert.Equal("""{"what":"length","asked":10,"got":9.5,"unit":"ft"}""", WireJson.Serialize(check.Differs[0]));
    }

    [Fact]
    public void Length_ThatRevitDoesNotHave_Differs()
    {
        var check = new Comparison("m");
        check.Length("height", 1, null);

        Assert.Equal("""{"what":"height","asked":0.3048,"got":null,"unit":"m"}""", WireJson.Serialize(check.Differs[0]));
    }

    [Fact]
    public void Point_SaysHowFarOff_AndTheReason()
    {
        var check = new Comparison("mm");
        check.Point("end", [3000 * Mm, 0, 0], [3000 * Mm, 40 * Mm, 30 * Mm]);
        check.Because("joined to wall 12 (items[3])");

        Assert.Equal(
            """{"what":"end","asked":[3000,0,0],"got":[3000,40,30],"unit":"mm","off_by":50,"because":"joined to wall 12 (items[3])"}""",
            WireJson.Serialize(check.Differs[0]));
    }

    [Fact]
    public void Point_LeavesOutWhatIsNotKnown()
    {
        var check = new Comparison("mm");

        Assert.True(check.Point("point", [1, 2, double.NaN], [1, 2, 99]));
        Assert.True(check.Point("point", [1, 2], [1, 2, 99]));
        Assert.False(check.Point("point", [1, 2, double.NaN], [1, 3, 99]));
        Assert.Equal(2, ((List<object?>)check.Differs[0]["got"]!).Count);
    }

    [Theory]
    [InlineData(0, 359.995, 360, true)]
    [InlineData(10, 370, 360, true)]
    [InlineData(0, 180, 360, false)]
    [InlineData(0, 180, 180, true)]
    [InlineData(45, 45.02, 360, false)]
    public void Angle_GoesAround(double asked, double got, double period, bool same) =>
        Assert.Equal(same, new Comparison("mm").Angle("rotation", asked, got, period));

    [Fact]
    public void Area_ToleratesWhatHalfAMillimetreOnEveryEdgeMakes()
    {
        var check = new Comparison("mm");
        var (area, around) = (10000 * Mm * 5000 * Mm, 30000 * Mm);

        Assert.True(check.Area("area", area, (9999.6 * Mm) * (4999.7 * Mm), around));
        Assert.False(check.Area("area", area, 9900 * Mm * 5000 * Mm, around));
        Assert.Equal("""{"what":"area","asked":50,"got":49.5,"unit":"m2"}""", WireJson.Serialize(check.Differs[0]));
    }

    [Theory]
    [InlineData("Level 1", " level 1 ", true)]
    [InlineData("50", "1:50", true)]
    [InlineData("a\nb", "a\r\nb", true)]
    [InlineData("a\nb", "a\rb", true)]
    [InlineData("Level 1", "Level 2", false)]
    [InlineData(null, "", true)]
    public void Text_IgnoresCaseSpacesAndLineEnds(string? asked, string? got, bool same) =>
        Assert.Equal(same, new Comparison("mm").Text("name", asked, got));

    [Fact]
    public void Side_ComparesTheHalfOfThePlane()
    {
        var check = new Comparison("mm");

        Assert.True(check.Side("opens_to", [0, 1], [0.1, 0.9]));
        Assert.False(check.Side("opens_to", [0, 1], [0, -1]));
        Assert.Equal("""{"what":"opens_to","asked":[0,1],"got":[0,-1]}""", WireJson.Serialize(check.Differs[0]));
    }

    [Theory]
    [InlineData("WALL_BASE_OFFSET", true)]
    [InlineData("WALL_HEIGHT_TYPE", true)]
    [InlineData("INSTANCE_SILL_HEIGHT_PARAM", true)]
    [InlineData("RBS_PIPE_DIAMETER_PARAM", false)]
    [InlineData("ALL_MODEL_INSTANCE_COMMENTS", false)]
    [InlineData(null, false)]
    public void MovesUpOrDown_KnowsTheParametersThatReplaceTheHeightOfThePoints(string? parameter, bool moves) =>
        Assert.Equal(moves, Comparison.MovesUpOrDown(parameter));

    [Fact]
    public void AnElevationInSet_LeavesOutTheHeight_AndNothingElse()
    {
        var ways = Comparison.WaysOf(["INSTANCE_ELEVATION_PARAM", "ALL_MODEL_INSTANCE_COMMENTS"], [0, 0, 1]);
        var check = new Comparison("mm");

        Assert.True(check.Point("point", [1000 * Mm, 2000 * Mm, 0], [1000 * Mm, 2000 * Mm, 750 * Mm], ways));
        Assert.False(check.Point("point", [1000 * Mm, 2000 * Mm, 0], [1040 * Mm, 2030 * Mm, 750 * Mm], ways));
        Assert.Equal("""{"what":"point","asked":[1000,2000],"got":[1040,2030],"unit":"mm","off_by":50}""", WireJson.Serialize(check.Differs[0]));
    }

    [Fact]
    public void WithoutAHeightInSet_TheWholePointIsCompared()
    {
        var ways = Comparison.WaysOf(["ALL_MODEL_INSTANCE_COMMENTS", null], [0, 0, 1]);

        Assert.Empty(ways);
        Assert.False(new Comparison("mm").Point("point", [0, 0, 0], [0, 0, 750 * Mm], ways));
    }

    [Fact]
    public void AnOffsetInSet_OnTheFaceOfAWall_GoesSidewaysAndNotUp()
    {
        var check = new Comparison("mm");
        var ways = Comparison.WaysOf(["INSTANCE_FREE_HOST_OFFSET_PARAM"], [0, -1, 0]);
        Assert.True(check.Point("point", [1000 * Mm, 0, 1500 * Mm], [1000 * Mm, -100 * Mm, 1500 * Mm], ways));
        Assert.False(check.Point("point", [1000 * Mm, 0, 1500 * Mm], [1000 * Mm, -100 * Mm, 1200 * Mm], ways)); // nobody asked it to go down
        Assert.Equal(300.0, check.Differs[0]["off_by"]);

        // A wall at 45 degrees: 100 mm off its face is as asked, 50 mm along it is not. With an elevation in 'set' too the height is free.
        var slant = Math.Sqrt(0.5);
        ways = Comparison.WaysOf(["INSTANCE_FREE_HOST_OFFSET_PARAM", "INSTANCE_ELEVATION_PARAM"], [slant, slant, 0]);
        double[] At(double off, double along, double up) => [((off * slant) - (along * slant)) * Mm, ((off * slant) + (along * slant)) * Mm, up * Mm];
        Assert.True(check.Point("point", At(0, 0, 0), At(100, 0, 900), ways));
        Assert.Equal(50, Comparison.Distance(At(0, 0, 0), At(100, 50, 900), ways) / Mm, 6);
        Assert.False(check.Point("point", At(0, 0, 0), At(100, 50, 900), ways));
        Assert.Equal(50.0, check.Differs[1]["off_by"]);
    }

    [Fact]
    public void AsChanges_TellsWasAndNow()
    {
        var check = new Comparison("mm");
        check.Length("length", 1000 * Mm, 900 * Mm);

        Assert.Equal("""[{"what":"length","was":1000,"now":900,"unit":"mm"}]""", WireJson.Serialize(check.AsChanges()));
    }

    [Fact]
    public void AsChanges_KeepsTheReason()
    {
        var check = new Comparison(null);
        check.Value("shape", false, "a", "b");
        check.Because("wall 100 holds it");

        Assert.Equal("""[{"what":"shape","was":"a","now":"b","because":"wall 100 holds it"}]""", WireJson.Serialize(check.AsChanges()));
    }
}
