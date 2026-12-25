using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// The parts of a solid (model_create_elements, kind "solid") as the gateway and the Bridge read them: where a part is, how large, how it
/// is turned, and what an agent is told about a wrong one. Building the shapes needs a live Revit.
/// </summary>
public class SolidPartTests
{
    private const double Mm = 1 / 304.8; // feet
    private const double Shortest = 0.00256026455729167; // Revit's Application.ShortCurveTolerance, feet: 0.78 mm

    // ---- where a part is ----

    [Theory]
    [InlineData("""{"shape":"box","size":[600,400,750]}""", 600, 400, 750)]
    [InlineData("""{"shape":"cylinder","size":[380,480,400]}""", 380, 480, 400)]
    [InlineData("""{"shape":"cylinder","radius":10,"height":130,"axis":"x"}""", 130, 20, 20)]
    [InlineData("""{"shape":"cylinder","radius":10,"height":130,"axis":"y"}""", 20, 130, 20)]
    [InlineData("""{"shape":"cylinder","radius":10,"height":130}""", 20, 20, 130)]
    [InlineData("""{"shape":"cone","radius":70,"top_radius":35,"height":90}""", 140, 140, 90)]
    [InlineData("""{"shape":"cone","radius":0,"top_radius":35,"height":90,"axis":"x"}""", 90, 70, 70)]
    [InlineData("""{"shape":"sphere","size":[1250,1400,1050]}""", 1250, 1400, 1050)]
    [InlineData("""{"shape":"sphere","radius":25}""", 50, 50, 50)]
    public void CenterBaseAndCorner_NameTheSamePlace_ForEveryShape(string part, double x, double y, double z)
    {
        string At(string place, double px, double py, double pz) => FormattableString.Invariant($"{part[..^1]},\"{place}\":[{px},{py},{pz}]}}");
        foreach (var json in new[] { At("center", 1000, -200, 300), At("base", 1000, -200, 300 - (z / 2)), At("corner", 1000 - (x / 2), -200 - (y / 2), 300 - (z / 2)) })
        {
            var read = One(json);
            AssertPoint([x * Mm, y * Mm, z * Mm], read.Size);
            AssertPoint([1000 * Mm, -200 * Mm, 300 * Mm], read.Center);
        }

        AssertPoint([0, 0, z / 2 * Mm], One(part).Center); // without a place it stands on the point of the item
    }

    [Fact]
    public void AnExtrusion_KeepsItsPlaceInThePlan_AndStandsOnZ()
    {
        var part = One("""{"shape":"extrusion","points":[[300,300],[5200,300],[5200,800],[300,800],[300,300]],"z":100,"height":1100}""");
        AssertPoint([4900 * Mm, 500 * Mm, 1100 * Mm], part.Size);
        AssertPoint([2750 * Mm, 550 * Mm, 650 * Mm], part.Center);
        Assert.Equal(4, part.Outline!.Count); // the repeated first corner is left out
        AssertPoint([-2450 * Mm, -250 * Mm], part.Outline[0]);
        AssertPoint([2450 * Mm, 250 * Mm], part.Outline[2]);

        AssertPoint([0, 0, 2 * Mm], One("""{"shape":"extrusion","points":[[-40,-40],[40,-40],[0,40]],"height":4}""").Center);
    }

    [Fact]
    public void ABox_HasTheOutlineOfItsPlan_AndRoundShapesHaveNone()
    {
        var outline = One("""{"shape":"box","size":[600,400,750],"corner":[5,5,5]}""").Outline!;
        Assert.Equal(4, outline.Count);
        AssertPoint([-300 * Mm, -200 * Mm], outline[0]);
        AssertPoint([300 * Mm, 200 * Mm], outline[2]);
        Assert.Null(One("""{"shape":"cylinder","size":[380,480,400]}""").Outline);
        Assert.Null(One("""{"shape":"sphere","radius":25}""").Outline);
    }

    // ---- sizes ----

    [Theory]
    [InlineData("[660,45,660]", null, 1, true)] // a wheel
    [InlineData("[45,660,660]", null, 0, true)]
    [InlineData("[60,60,900]", null, 2, false)]
    [InlineData("[300,300,300]", null, 2, false)] // round in every direction: z
    [InlineData("[380,480,400]", null, 2, false)] // round in none: an oval column
    [InlineData("[660,45,660]", "z", 2, false)] // what the caller says wins
    [InlineData("[60,60,900]", " X ", 0, false)]
    public void ACylinderWithSize_LiesAlongItsRoundDirection_UnlessTheCallerSaysOtherwise(string size, string? axis, int expected, bool fromSize)
    {
        var part = One($$"""{"shape":"cylinder","size":{{size}}{{(axis == null ? "" : $",\"axis\":\"{axis}\"")}}}""");
        Assert.Equal(expected, part.Axis);
        Assert.Equal(fromSize, part.AxisFromSize);
    }

    [Theory]
    [InlineData("""{"shape":"sphere","radius":25}""", 2)]
    [InlineData("""{"shape":"sphere","size":[3800,3800,3300]}""", 2)]
    [InlineData("""{"shape":"sphere","size":[50,60,60]}""", 0)]
    [InlineData("""{"shape":"sphere","size":[60,50,60]}""", 1)]
    [InlineData("""{"shape":"sphere","size":[1250,1400,1050]}""", -1)]
    public void ASphere_KnowsTheDirectionAroundWhichItIsRound(string json, int axis)
    {
        Assert.Equal(axis, One(json).Axis);
        Assert.False(One(json).AxisFromSize);
    }

    [Fact]
    public void ACone_KeepsBothRadii_AndEitherCanBeAPoint()
    {
        var lampshade = One("""{"shape":"cone","radius":70,"top_radius":35,"height":90}""");
        Assert.Equal((70 * Mm, 35 * Mm), (lampshade.Radius, lampshade.TopRadius));
        var spire = One("""{"shape":"cone","radius":70,"height":90}""");
        Assert.Equal((70 * Mm, 0), (spire.Radius, spire.TopRadius));
        var funnel = One("""{"shape":"cone","radius":0,"top_radius":70,"height":90}""");
        Assert.Equal((0, 70 * Mm), (funnel.Radius, funnel.TopRadius));
    }

    [Fact]
    public void TheSamePart_InEveryUnit_HasTheSameFeet()
    {
        foreach (var (unit, json) in new[]
        {
            ("ft", """{"shape":"cylinder","center":[10,20,5],"radius":1,"height":2}"""),
            ("in", """{"shape":"cylinder","center":[120,240,60],"radius":12,"height":24}"""),
            ("m", """{"shape":"cylinder","center":[3.048,6.096,1.524],"radius":0.3048,"height":0.6096}"""),
            ("cm", """{"shape":"cylinder","center":[304.8,609.6,152.4],"radius":30.48,"height":60.96}"""),
            ("mm", """{"shape":"cylinder","center":["3048",6096,1524],"radius":"304.8","height":609.6}"""), // numbers as text are accepted, as everywhere
        })
        {
            var part = One(json, unit);
            AssertPoint([10, 20, 5], part.Center);
            AssertPoint([2, 2, 2], part.Size);
        }
    }

    // ---- turning ----

    [Fact]
    public void Tilt_LiftsTheEndAtPlusX_AndRotation_IsCounterClockwiseFromAbove()
    {
        var tilted = One("""{"shape":"box","size":[100,10,10],"tilt":30}""");
        AssertPoint([Math.Cos(Math.PI / 6), 0, 0.5], tilted.Direction(0, 0));
        AssertPoint([0, 1, 0], tilted.Direction(1, 0));
        AssertPoint([-0.5, 0, Math.Cos(Math.PI / 6)], tilted.Direction(2, 0));

        var turned = One("""{"shape":"box","size":[100,10,10],"rotation":90}""");
        AssertPoint([0, 1, 0], turned.Direction(0, 0)); // from east to north
        AssertPoint([-1, 0, 0], turned.Direction(1, 0));
        AssertPoint([0, 0, 1], turned.Direction(2, 0));
    }

    [Theory]
    [InlineData(400, 600, 1100)]
    [InlineData(-400, 250, 90)]
    [InlineData(-50, -700, 310)]
    [InlineData(700, -700, 300)]
    public void ARodFromAToB_IsItsMiddleLengthDirectionAndSlope(double x, double y, double z)
    {
        double[] a = [100, 200, 300], b = [x, y, z];
        double[] d = [x - 100, y - 200, z - 300];
        var length = Math.Sqrt(d.Sum(v => v * v));
        var rotation = Math.Atan2(d[1], d[0]) * 180 / Math.PI;
        var tilt = Math.Asin(d[2] / length) * 180 / Math.PI;
        var rod = One(FormattableString.Invariant($$"""
            {"shape":"cylinder","axis":"x","radius":5,"height":{{length:R}},"rotation":{{rotation:R}},"tilt":{{tilt:R}},
             "center":[{{(a[0] + b[0]) / 2:R}},{{(a[1] + b[1]) / 2:R}},{{(a[2] + b[2]) / 2:R}}]}
            """));

        double[] End(double side, double itemRotation) =>
            rod.Middle(itemRotation).Zip(rod.Direction(0, itemRotation), (m, v) => (m + (side * v * rod.Size[0] / 2)) / Mm).ToArray();
        AssertPoint(a, End(-1, 0), 6);
        AssertPoint(b, End(1, 0), 6);

        // The item turns all its parts together around its point: a quarter turn takes [x, y] to [-y, x].
        AssertPoint([-a[1], a[0], a[2]], End(-1, 90), 6);
        AssertPoint([-b[1], b[0], b[2]], End(1, 90), 6);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(37, -70, 0)]
    [InlineData(510, 174, 90)]
    [InlineData(-90, 90, 355)]
    public void TheAxesOfAPart_StayARightHandedFrame(double rotation, double tilt, double itemRotation)
    {
        var part = One(FormattableString.Invariant($$"""{"shape":"box","size":[10,20,30],"rotation":{{rotation}},"tilt":{{tilt}}}"""));
        var (x, y, z) = (part.Direction(0, itemRotation), part.Direction(1, itemRotation), part.Direction(2, itemRotation));
        Assert.All(new[] { x, y, z }, v => Assert.Equal(1, Dot(v, v), 12));
        AssertPoint(z, Cross(x, y));
    }

    [Fact]
    public void ATurn_LeavesTheMiddleOfThePartWhereItWas()
    {
        const string at = "\"center\":[500,600,700],\"size\":[100,10,10]";
        AssertPoint(One($$"""{"shape":"box",{{at}}}""").Middle(0), One($$"""{"shape":"box",{{at}},"rotation":33,"tilt":-20}""").Middle(0));
    }

    // ---- wrong parts ----

    /// <summary>A part and what the error must say, so that the agent can correct it.</summary>
    public static TheoryData<string, string> WrongParts => new()
    {
        { """5""", "parts[0]: must be an object with 'shape'" },
        { """{"size":[1,1,1]}""", "parts[0]: shape must be one of box, cylinder, cone, sphere, extrusion" },
        { """{"shape":"pyramid"}""", "sphere, extrusion (got 'pyramid')" },
        { """{"shape":"box"}""", "parts[0] (box): needs size" },
        { """{"shape":"box","size":[600,400]}""", "size must be [x, y, z], 3 numbers" },
        { """{"shape":"box","size":600}""", "size must be [x, y, z], 3 numbers" },
        { """{"shape":"box","size":[600,"wide",750]}""", "size[1] must be a number" },
        { """{"shape":"box","size":[600,"NaN",750]}""", "size[1] must be a number" },
        { """{"shape":"box","size":[600,400,0]}""", "size[2] must be at least 0.79 mm" },
        { """{"shape":"box","size":[600,-400,750]}""", "size[1] must be at least 0.79 mm" },
        { """{"shape":"box","size":[600,400,0.7]}""", "size[2] must be at least 0.79 mm, the shortest edge Revit can make" },
        { """{"shape":"box","size":[600,400,750],"radius":5}""", "unknown radius; allowed: shape, size, center, base, corner, rotation, tilt, material" },
        { """{"shape":"box","size":[600,400,750],"dx":5,"at":[0,0,0]}""", "unknown dx, at; allowed: shape, size" },
        { """{"shape":"box","size":[600,400,750],"center":[0,0,0],"base":[0,0,0]}""", "pass only one of center, base, corner (got center and base)" },
        { """{"shape":"box","size":[600,400,750],"center":[0,0]}""", "center must be [x, y, z], 3 numbers" },
        { """{"shape":"box","size":[600,400,750],"center":{"x":0,"y":0}}""", "center must be [x, y, z], 3 numbers" },
        { """{"shape":"box","size":[600,400,750],"rotation":"north"}""", "rotation must be a number" },
        { """{"shape":"box","size":[600,400,750],"tilt":[5]}""", "tilt must be a number" },
        { """{"shape":"cylinder"}""", "parts[0] (cylinder): needs radius, height (or size)" },
        { """{"shape":"cylinder","height":5}""", "needs radius (or size)" },
        { """{"shape":"cylinder","size":[5,5,5],"height":5}""", "pass size or radius and height, not both" },
        { """{"shape":"cylinder","radius":0,"height":5}""", "radius must be at least" },
        { """{"shape":"cylinder","radius":5,"height":-5}""", "height must be at least" },
        { """{"shape":"cylinder","radius":5,"height":5,"axis":"up"}""", "axis must be x, y or z" },
        { """{"shape":"cone","size":[5,5,5]}""", "unknown size; allowed: shape, radius, top_radius, height, axis" },
        { """{"shape":"cone","height":5}""", "needs radius" },
        { """{"shape":"cone","radius":0,"height":5}""", "radius and top_radius cannot both be 0" },
        { """{"shape":"cone","radius":5,"top_radius":0.1,"height":5}""", "top_radius must be at least" },
        { """{"shape":"cone","radius":-5,"height":5}""", "radius must be at least" },
        { """{"shape":"sphere"}""", "parts[0] (sphere): needs radius (or size)" },
        { """{"shape":"sphere","radius":5,"size":[1,1,1]}""", "pass size or radius, not both" },
        { """{"shape":"sphere","radius":5,"height":5}""", "unknown height" },
        { """{"shape":"extrusion","height":5}""", "parts[0] (extrusion): needs points" },
        { """{"shape":"extrusion","points":[[0,0],[9,0],[9,9]]}""", "needs height" },
        { """{"shape":"extrusion","points":[[0,0],[9,0],[0,0]],"height":5}""", "3 or more different corners [x, y] (got 2)" },
        { """{"shape":"extrusion","points":[[0,0,0],[9,0,0],[9,9,0]],"height":5}""", "points[0] must be [x, y], 2 numbers" },
        { """{"shape":"extrusion","points":[{"x":0,"z":0},[9,0],[9,9]],"height":5}""", "points[0][1] must be a number" },
        { """{"shape":"extrusion","points":[[0,0],[9,0],[9,9]],"height":0}""", "height must be at least" },
        { """{"shape":"extrusion","points":[[0,0],[9,0],[9,9]],"height":5,"base":[0,0,0]}""", "unknown base; allowed: shape, points, z, height, rotation, tilt, material" },
    };

    [Theory]
    [MemberData(nameof(WrongParts))]
    public void AWrongPart_IsNamed_WithWhatToPassInstead(string part, string expected)
    {
        var (parts, problems) = Read($"[{part}]", "mm");
        Assert.Contains(expected, Assert.Single(problems));
        Assert.Empty(parts);
    }

    [Fact]
    public void EveryWrongPart_IsNamedInOneAnswer_AndTheOthersAreRead()
    {
        var (parts, problems) = Read("""[{"shape":"box","size":[1,1,1]},{"shape":"box"},{"shape":"sphere","radius":5},{"shape":"cone","radius":5}]""", "mm");
        Assert.Equal(["parts[1] (box): needs size", "parts[3] (cone): needs height"], problems);
        Assert.Equal(["box", "sphere"], parts.Select(p => p.Shape));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(SolidPart.MaxParts, true)]
    [InlineData(SolidPart.MaxParts + 1, false)]
    public void ASolid_HasOneToTwoHundredParts(int count, bool accepted)
    {
        var (parts, problems) = Read("[" + string.Join(",", Enumerable.Repeat("""{"shape":"sphere","radius":5}""", count)) + "]", "mm");
        Assert.Equal(accepted ? count : 0, parts.Count);
        Assert.Equal(accepted ? [] : new[] { $"'parts' must list 1 to 200 shapes (got {count}), e.g. [{{\"shape\":\"box\",\"size\":[600,400,750]}}]" }, problems);
    }

    [Fact]
    public void TheShortestEdgeOfRevit_IsJustAccepted()
    {
        var (parts, problems) = Read(FormattableString.Invariant($$"""[{"shape":"box","size":[1,1,{{Shortest:R}}]},{"shape":"box","size":[1,1,{{Shortest * 0.999:R}}]}]"""), "ft");
        Assert.Single(parts);
        Assert.StartsWith("parts[1] (box): size[2] must be at least 0.79 mm", Assert.Single(problems));
    }

    [Fact]
    public void ShapesInCapitals_OnePartWithoutTheList_AndEmptyKeys_AreAccepted()
    {
        var part = One("""{"shape":" Box ","size":{"x":600,"y":400,"z":750},"radius":null,"center":null,"material":"Oak"}""", list: false);
        Assert.Equal(SolidPart.Box, part.Shape);
        AssertPoint([600 * Mm, 400 * Mm, 750 * Mm], part.Size);
        Assert.Equal("Oak", part.Material);
        Assert.Null(One("""{"shape":"sphere","radius":25}""").Material);
    }

    [Fact]
    public void TheGateway_NamesWhatIsWrongWithoutRevit_AndLeavesRevitsLimitToTheBridge()
    {
        Assert.Empty(SolidPart.Problems("""[{"shape":"box","size":[600,400,0.1]}]""", "mm"));
        Assert.Empty(SolidPart.Problems("""[{"shape":"box","size":[600,400,750]}]""", null)); // the missing unit is reported once for the call
        Assert.Equal("parts[0] (box): size[2] must be greater than 0", Assert.Single(SolidPart.Problems("""[{"shape":"box","size":[600,400,0]}]""", "mm")));
        Assert.Equal("parts[0] (cone): needs radius, height", Assert.Single(SolidPart.Problems("""[{"shape":"cone"}]""", "mm")));
    }

    // ---- a sphere of flat faces ----

    [Theory]
    [InlineData(1250, 1400, 1050, 288)]
    [InlineData(3000, 60, 500, 288)]
    [InlineData(10, 12, 8, 72)] // small: fewer faces, or their edges would be too short for Revit
    [InlineData(3, 4, 5, 32)]
    public void TheFlatFacesOfASphere_CloseIt_FaceOutward_AndHaveNoEdgeTooShortForRevit(double x, double y, double z, int count)
    {
        var part = One(FormattableString.Invariant($$"""{"shape":"sphere","size":[{{x}},{{y}},{{z}}]}"""));
        var faces = part.Faces(Shortest);
        Assert.Equal(count, faces.Count);

        // Closed, and all faces turned the same way: every edge belongs to two faces, which run along it in opposite directions.
        static string Key(double[] p) => string.Join(";", p.Select(v => (Math.Round(v, 9) + 0.0).ToString("R", System.Globalization.CultureInfo.InvariantCulture))); // a test of the dashboard may change the culture of every thread
        var edges = faces.SelectMany(f => f.Select((p, i) => Key(p) + ">" + Key(f[(i + 1) % f.Length]))).ToList();
        Assert.Equal(edges.Count, edges.Distinct().Count());
        Assert.All(edges, e => Assert.Contains(string.Join(">", e.Split('>').Reverse()), edges));

        // Outward: the volume is positive, and a little smaller than that of the round body.
        var volume = faces.Sum(f => Enumerable.Range(1, f.Length - 2).Sum(i => Dot(f[0], Cross(f[i], f[i + 1])) / 6));
        Assert.InRange(volume / (Math.PI / 6 * part.Size[0] * part.Size[1] * part.Size[2]), 0.5, 1);

        // Flat, exactly as large as asked, and no edge below the limit.
        Assert.All(faces, f => Assert.All(f, p => Assert.Equal(0, Dot(Minus(p, f[0]), Cross(Minus(f[1], f[0]), Minus(f[2], f[0]))), 12)));
        Assert.All(Enumerable.Range(0, 3), i => Assert.Equal((-part.Size[i] / 2, part.Size[i] / 2), (faces.SelectMany(f => f).Min(p => p[i]), faces.SelectMany(f => f).Max(p => p[i]))));
        Assert.All(faces, f => Assert.All(f.Select((p, i) => Minus(p, f[(i + 1) % f.Length])), e => Assert.True(Math.Sqrt(Dot(e, e)) >= Shortest)));
    }

    // ---- helpers ----

    private static SolidPart One(string json, string unit = "mm", bool list = true)
    {
        var (parts, problems) = Read(list ? $"[{json}]" : json, unit);
        Assert.Empty(problems);
        return Assert.Single(parts);
    }

    private static (List<SolidPart> Parts, List<string> Problems) Read(string json, string unit)
    {
        var problems = new List<string>();
        return (SolidPart.Read(WireJson.Parse(json), EditVocabulary.FeetPer(unit)!.Value, Shortest, problems), problems);
    }

    private static void AssertPoint(double[] expected, double[] actual, int digits = 9)
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.All(expected.Zip(actual), p => Assert.Equal(p.First, p.Second, digits));
    }

    private static double Dot(double[] a, double[] b) => a.Zip(b, (p, q) => p * q).Sum();

    private static double[] Minus(double[] a, double[] b) => a.Zip(b, (p, q) => p - q).ToArray();

    private static double[] Cross(double[] a, double[] b) => [(a[1] * b[2]) - (a[2] * b[1]), (a[2] * b[0]) - (a[0] * b[2]), (a[0] * b[1]) - (a[1] * b[0])];
}
