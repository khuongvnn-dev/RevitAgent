using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>What the check design says about an element beside its item, and how it counts items.</summary>
public class DesignReportTests
{
    private const double Mm = 1 / 304.8;

    [Fact]
    public void ADifferenceSaysWhatWasDesignedWhatIsThereAndByHowMuch()
    {
        var check = Design();
        check.Length("Width", 650 * Mm, 700 * Mm);
        check.Length("Height", 2000 * Mm, 2000.8 * Mm); // within 1 mm
        check.Text("type", "Single: 650", "Single: 700");
        check.Quantity("risers", 16, 15, 0, null);
        check.Length("sill (z)", 900 * Mm, null);

        Assert.Equal(
            """[{"what":"Width","design":650,"model":700,"by":50,"unit":"mm"},{"what":"type","design":"Single: 650","model":"Single: 700"},{"what":"risers","design":16,"model":15,"by":-1},{"what":"sill (z)","design":900,"model":null,"by":null,"unit":"mm"}]""",
            WireJson.Serialize(check.AsDesign()));
    }

    [Fact]
    public void APlaceMayBeOffByFiveMillimetres_AndASizeByOne()
    {
        var check = Design();
        Assert.True(check.Point("point", [0, 0], [4 * Mm, 2 * Mm]));
        Assert.False(check.Point("point", [0, 0], [4 * Mm, 4 * Mm]));
        Assert.False(check.Length("height", 0, 1.2 * Mm));
        Assert.True(check.Angle("slope", 30, 30.09));
        Assert.False(check.Angle("slope", 30, 30.2));
    }

    [Fact]
    public void WhenAllPointsAreOffTheSameWay_TheElementIsMoved()
    {
        var moved = Design();
        DesignLine.Compare(moved, P(0, 0), P(8000, 0), [new DesignPiece(P(8000, 120), P(0, 120))]); // drawn the other way round
        Assert.Equal(120.0, moved.MovedBy());

        var longer = Design();
        DesignLine.Compare(longer, P(0, 0), P(8000, 0), [new DesignPiece(P(0, 0), P(8300, 0))]);
        Assert.Null(longer.MovedBy());
        Assert.Equal(["end", "length"], longer.AsDesign().Select(d => d["what"]));
        Assert.Equal(300.0, longer.AsDesign()[1]["by"]);
    }

    [Fact]
    public void TwoPiecesOnTheLine_AreTheWall_WhenNothingIsBetweenThem()
    {
        var whole = Design();
        DesignLine.Compare(whole, P(0, 0), P(8000, 0), [new DesignPiece(P(3000, 0), P(8000, 0)), new DesignPiece(P(3000, 0), P(0, 0))]);
        Assert.Empty(whole.Differs);

        var gap = Design();
        DesignLine.Compare(gap, P(0, 0), P(8000, 0), [new DesignPiece(P(0, 0), P(3000, 0)), new DesignPiece(P(3900, 0), P(8000, 0))]);
        Assert.Equal(("gap between its pieces", 900.0), (gap.AsDesign().Single()["what"], gap.AsDesign().Single()["by"]));
    }

    [Fact]
    public void AnEndThatRevitJoinedToAnotherWall_MayLieInThatWall_ButNotBesideTheLine()
    {
        var joined = Design();
        DesignLine.Compare(joined, P(0, 0), P(8000, 0), [new DesignPiece(P(-100, 0), P(8000, 0), giveFrom: 150 * Mm)]);
        Assert.Empty(joined.Differs);

        var beside = Design();
        DesignLine.Compare(beside, P(0, 0), P(8000, 0), [new DesignPiece(P(-100, 40), P(8000, 0), giveFrom: 150 * Mm)]);
        Assert.Equal("start", beside.Differs.First()["what"]);
        Assert.Equal(40.0, beside.Differs.First()["off_by"]);
    }

    [Fact]
    public void APipeCutByAValve_IsRight_AndAPipeThatEndsHalfwayAtAFitting_IsNot()
    {
        var (from, to) = (P(0, 0, 2800), P(6000, 0, 2800));
        var valve = Design();
        DesignLine.Uncovered(valve, from, to, [(P(3100, 0, 2800), P(6000, 0, 2800), true, false), (P(2900, 0, 2800), P(0, 0, 2800), true, false)], 350 * Mm);
        Assert.Empty(valve.Differs);

        var half = Design();
        DesignLine.Uncovered(half, from, to, [(P(0, 0, 2800), P(4000, 0, 2800), false, true)], 350 * Mm);
        Assert.Equal(("missing at its end", 2000.0), (half.AsDesign().Single()["what"], half.AsDesign().Single()["by"]));
    }

    [Fact]
    public void TheReadBackOfARoute_TakesTheTolerancesOfADesign()
    {
        MepPiece Piece(double z1) => new(1, new Vec(0, 0, 0), new Vec(6000 * Mm, 0, z1 * Mm), false, false, MepProfile.Round(100 * Mm));
        var asked = new MepAsked([new Vec(0, 0, 0), new Vec(6000 * Mm, 0, -60 * Mm)], [MepProfile.Round(100 * Mm)], 1);
        List<WireObject> Told(double z1, Comparison check)
        {
            MepCompare.Segment(asked, 0, [Piece(z1)], 0, true, new MepUnits("mm"), _ => check);
            return check.AsDesign();
        }

        Assert.Empty(Told(-63, Design())); // 3 mm lower
        Assert.Equal("end", Told(-63, new Comparison("mm")).First()["what"]);
        Assert.Equal("end", Told(-80, Design()).First()["what"]);
    }

    [Fact]
    public void ItemsAreCounted_TheWorstPartDecides_AndWhatCannotBeJudgedIsNotRight()
    {
        var result = new CheckResult(CheckVocabulary.Design) { InScope = 6, Of = "items" };
        var report = new DesignReport(result);
        var width = Design();
        width.Length("Width", 650 * Mm, 700 * Mm);
        report.Item(0, "wall", "a", [Right(11)]);
        report.Item(1, "door", "b", [DesignVerdict.Of(width, 0, [12])], new DesignGaps("family_instance", ["kind", "type", "points", "text"]));
        report.Item(2, "door", "c", [new DesignVerdict(DesignReport.WrongKind) { Design = "door", Model = "window", Ids = { 13 } }]);
        report.Item(3, "room", "d", [new DesignVerdict(DesignReport.Missing)], new DesignGaps("room", ["kind", "points", "rotation"])); // nobody misses it of a room that is not there
        report.Item(4, "pipe", "e", [Right(14), new DesignVerdict(DesignReport.Missing, 1), DesignVerdict.Of(width, 2, [15])]);
        report.NotJudged(5, "opening", "a hole");
        report.ExtraElement(16, "Walls", () => new WireObject { { "id", 16L } }, "stands where element 11 is");
        report.Finish();

        Assert.Equal("""{"items":6,"right":1,"right_as_far_as_compared":0,"differs":1,"differs_only_in_constraint":0,"wrong_kind":1,"missing":2,"extra":1,"not_checked":1}""", WireJson.Serialize(result.Summary["summary"]));
        Assert.Equal([11, 12, 13, 14, 15], report.Compared.Order());
        Assert.Equal([12, 13, 15], report.Differing.Order());
        Assert.False(result.Complete);
        Assert.Contains("'text' (items 1)", result.Notes.Single());

        var o = result.ToWire(new CheckClock(10), 0, 20);
        var items = ((IEnumerable<WireObject>)o["items"]!).ToList();
        Assert.Equal(["missing", "missing", "wrong_kind", "differs", "extra"], items.Select(i => i["problem"]));
        Assert.Equal("""{"problem":"missing","item":4,"asked":"pipe","segments":3,"not_right":[{"segment":1,"problem":"missing"},{"segment":2,"problem":"differs","ids":[15],"differences":[{"what":"Width","design":650,"model":700,"by":50,"unit":"mm"}]}]}""", WireJson.Serialize(items[1]));
        Assert.Equal("""{"problem":"wrong_kind","item":2,"asked":"door","ids":[13],"design":"door","model":"window"}""", WireJson.Serialize(items[2]));
        Assert.Contains("items[5] (opening)", WireJson.Serialize(o["not_checked"]));
    }

    [Fact]
    public void AnotherLevelAtTheSameHeight_IsOnlyADifferenceOfTheConstraint()
    {
        var wall = Design();
        wall.Length("base (z)", 0, 0);
        wall.Text("top_level", "Floor 2", "unconnected");
        wall.Length("top (z)", 3000 * Mm, 3000 * Mm);
        var verdict = DesignVerdict.Of(wall, 0, [21]);
        Assert.Equal(DesignReport.OnlyConstraint, verdict.Problem);
        Assert.Equal("""[{"what":"top_level","design":"Floor 2","model":"unconnected","same_height":true}]""", WireJson.Serialize(verdict.Differences));

        var lower = Design();
        lower.Text("top_level", "Floor 2", "unconnected");
        lower.Length("top (z)", 3000 * Mm, 2700 * Mm);
        Assert.Equal(DesignReport.Differs, DesignVerdict.Of(lower, 0, [22]).Problem);
        Assert.DoesNotContain("same_height", WireJson.Serialize(DesignVerdict.Of(lower, 0, [22]).Differences));

        var thicker = Design();
        thicker.Text("top_level", "Floor 2", "unconnected");
        thicker.Length("top (z)", 3000 * Mm, 3000 * Mm);
        thicker.Length("thickness", 200 * Mm, 100 * Mm);
        Assert.Equal(DesignReport.Differs, DesignVerdict.Of(thicker, 0, [23]).Problem);

        var untold = Design(); // no height was compared
        untold.Text("level", "Floor 1", "Floor 2");
        Assert.Equal(DesignReport.Differs, DesignVerdict.Of(untold, 0, [24]).Problem);

        var result = new CheckResult(CheckVocabulary.Design) { InScope = 1, Of = "items" };
        var report = new DesignReport(result);
        report.Item(0, "wall", "a", [verdict]);
        report.Finish();
        Assert.Empty(report.Differing); // the grade of the wall stays
        Assert.Equal("""{"items":1,"right":0,"right_as_far_as_compared":0,"differs":0,"differs_only_in_constraint":1,"wrong_kind":0,"missing":0,"extra":0,"not_checked":0}""", WireJson.Serialize(result.Summary["summary"]));
    }

    /// <summary>Three windows with a wrong hinge_at that nothing could be compared with were "right", and the reason stood beside the summary only.</summary>
    [Fact]
    public void AnItemOfWhichSomethingAskedWasNotCompared_IsNotRight_AndTheResultNotClean()
    {
        var result = new CheckResult(CheckVocabulary.Design) { InScope = 5, Of = "items" };
        var report = new DesignReport(result);
        string[] window = ["kind", "type", "points", "opens_to", "hinge_at"];
        foreach (var i in new[] { 0, 1, 2 })
        {
            var gaps = new DesignGaps("family_instance", window);
            gaps.Add(DoorSwing.NoPlanShowsIt("Floor 2"), "opens_to", "hinge_at");
            report.Item(i, "window", "w" + i, [Right(30 + i)], gaps);
        }

        report.Item(3, "wall", "a", [Right(40)], new DesignGaps("wall", ["kind", "points", "flip", "units"]));
        var nobodyAsked = new DesignGaps("family_instance", ["kind", "type", "points"]);
        nobodyAsked.Add("no parameter says its width", "sizes");
        report.Item(4, "door", "d", [Right(41)], nobodyAsked);
        report.Finish();

        Assert.Equal("""{"items":5,"right":2,"right_as_far_as_compared":3,"differs":0,"differs_only_in_constraint":0,"wrong_kind":0,"missing":0,"extra":0,"not_checked":0}""", WireJson.Serialize(result.Summary["summary"]));
        Assert.Equal((CheckResult.Incomplete, false, 5), (result.Result, result.Complete, result.Checked));
        Assert.Equal([30, 31, 32], report.ComparedInPart.Order());
        Assert.Empty(report.Differing); // lod keeps its grade and tells
        Assert.Contains("'hinge_at' (items 0, 1, 2); 'opens_to' (items 0, 1, 2)", Assert.Single(result.Notes));
        var reasons = WireJson.Serialize(result.ToWire(new CheckClock(10), 0, 20)["not_checked"]);
        Assert.Contains("'opens_to' and 'hinge_at' not compared: no plan of level 'Floor 2' shows a swing", reasons);
        Assert.Contains("items[2] (family_instance)", reasons);
        Assert.DoesNotContain("width", reasons);
    }

    /// <summary>A flow that Revit still calculates was told in not_checked, and its item was counted as right all the same.</summary>
    [Fact]
    public void AValueInSetThatRevitDoesNotGive_KeepsItsItemFromBeingRight()
    {
        var result = new CheckResult(CheckVocabulary.Design) { InScope = 1, Of = "items" };
        var report = new DesignReport(result);
        var gaps = new DesignGaps("pipe", ["kind", "points", "set"]);
        gaps.AddSet("Flow", "not calculated");
        gaps.AddSet("Flow", "not calculated");
        report.Item(0, "pipe", "p", [Right(50)], gaps);
        report.Finish();

        var summary = WireJson.Serialize(result.Summary["summary"]);
        Assert.Contains("\"right\":0,\"right_as_far_as_compared\":1", summary);
        Assert.Equal(CheckResult.Incomplete, result.Result);
        Assert.Equal(["'set: Flow' not compared: not calculated"], gaps.Reasons);
        Assert.Contains("'set: Flow' (items 0)", Assert.Single(result.Notes));
    }

    /// <summary>The source of a copy was renamed or purged: a copied system type was looked for among doors and railings only, and "missing".</summary>
    [Theory]
    [InlineData("Curtain Wall: Storefront", "Curtain Wall", false, false, 0)]
    [InlineData("curtain wall: Storefront", "Curtain Wall", false, false, 0)]
    [InlineData("Curtain Wall: Storefront", "Curtain Wall Panel", true, false, 1)]
    [InlineData("Storefront", "Single-Flush", true, false, 1)]
    [InlineData("Storefront", "Railing", false, true, 2)]
    [InlineData("Storefront", "Curtain Wall", false, false, 3)]
    [InlineData(null, "Curtain Wall", false, false, 3)]
    public void ACopyWithoutItsSource_IsLookedForInEveryFamily_InThisOrder(string? source, string family, bool loadable, bool railing, int rank) =>
        Assert.Equal(rank, DesignNames.CopyRank(source, family, loadable, railing));

    [Theory]
    [InlineData("family_instance", "kind,type,points,text", "text")] // nothing in this check looks at it
    [InlineData("family_instance", "kind,type,points,rotation", "")]
    [InlineData("room", "kind,points,level,type", "type")]
    [InlineData("inline_part", "kind,type,points,element,level", "level")]
    [InlineData("wall", "kind,points,level,location_line,flip,source,tolerance", "")]
    [InlineData("solid", "kind,parts,points,level,material", "")]
    public void AnAskedPropertyThatNothingLooksAt_IsAGap(string kind, string asked, string open)
    {
        var gaps = new DesignGaps(kind, asked.Split(','));
        Assert.Equal(open, string.Join(",", gaps.Properties));
        Assert.Equal(gaps.Properties.Count, gaps.Reasons.Count);
    }

    [Fact]
    public void AReasonNamesOnlyWhatTheItemHas_AndOneAboutNothingAskedIsOnlyTold()
    {
        var gaps = new DesignGaps("roof", ["kind", "points", "slope", DesignGaps.Z]);
        gaps.Add("a slope arrow", "slope", "slope_edges");
        gaps.Add("a value in 'set' decides the height", "elevation", DesignGaps.Z);
        gaps.Add("no level", "level");
        gaps.Add("the railing 5 has no top rail");
        Assert.Equal(["slope", DesignGaps.Z], gaps.Properties);
        Assert.Equal(["'slope' not compared: a slope arrow", "'z of points' not compared: a value in 'set' decides the height", "the railing 5 has no top rail"], gaps.Reasons);
    }

    [Fact]
    public void AFindingKeepsItsKey_WhereverTheItemStandsInTheList()
    {
        List<string> Keys(params (int Index, string Item)[] items)
        {
            var result = new CheckResult(CheckVocabulary.Design);
            var report = new DesignReport(result);
            foreach (var (index, item) in items)
            {
                report.Item(index, item, item, [new DesignVerdict(DesignReport.Missing)]);
            }

            return result.Keys.Order(StringComparer.Ordinal).ToList();
        }

        Assert.Equal(Keys((0, "a"), (1, "b")), Keys((0, "b"), (1, "a")));
        Assert.Equal(3, Keys((0, "a"), (1, "a"), (2, "b")).Distinct().Count()); // twice the same item: two findings
    }

    [Theory]
    [InlineData("Single: 650", true)]
    [InlineData("single: 650 ", true)]
    [InlineData("650", true)]
    [InlineData("Single", true)]
    [InlineData("77", true)]
    [InlineData("Double: 650", false)]
    [InlineData("", false)]
    public void ATypeIsNamedTheWayCreateFindsIt(string asked, bool expected) => Assert.Equal(expected, DesignNames.Answers(asked, "Single", "650", 77));

    [Theory]
    [InlineData("true", true, "Yes", 1, true)]
    [InlineData(false, true, "Yes", 1, false)]
    [InlineData("A-12", false, "a-12", "A-12", true)]
    [InlineData("A-12", false, null, null, false)]
    [InlineData(null, false, null, null, true)]
    [InlineData("none", false, "Unconnected", -1, true)]
    [InlineData(2, false, "Exterior", 2, true)]
    [InlineData("Exterior", false, "Exterior", 2, true)]
    public void AValueThatIsNoNumber_IsComparedAsTheCallerWritesIt(object? asked, bool yesNo, string? shown, object? raw, bool expected) =>
        Assert.Equal(expected, DesignNames.SameValue(asked, yesNo, shown, raw is int i ? (long)i : raw));

    [Theory]
    [InlineData("OST_StructuralColumns", "structural column")]
    [InlineData("OST_Doors", "door")]
    [InlineData("OST_GenericModel", "generic model")]
    [InlineData("OST_MEPSpaces", "mep space")]
    [InlineData("OST_StairsRailing", "stairs railing")]
    [InlineData(null, "")]
    public void ACategoryHasTheSameWordInEveryLanguage(string? category, string word) => Assert.Equal(word, DesignKinds.Word(category));

    [Fact]
    public void EveryKindOfCreateIsComparedOrSaidToBeNot()
    {
        foreach (var kind in EditVocabulary.CreateKinds)
        {
            Assert.True(DesignKinds.Judged.ContainsKey(kind) != DesignKinds.NotCompared.ContainsKey(kind), kind);
        }

        Assert.Equal(["text"], DesignKinds.NotLookedAt("family_instance", ["kind", "type", "points", "source", "text", "rotation", "set"]));
        Assert.Empty(DesignKinds.NotLookedAt("wall", ["kind", "points", "location_line", "flip", "top_level", "set"]));
    }

    [Fact]
    public void AnElementThatDiffersFromItsItem_GetsNo300_AndNothingElseChanges()
    {
        LodFacts Facts(LodAnswer asDesigned) => new() { Group = LodRules.Layered, Family = "Basic Wall", Type = "200 mm", Layers = 1, HasMaterial = true, HasLevelOrHost = true, ReachesTop = LodAnswer.Yes, AsDesigned = asDesigned };
        Assert.Equal(350, LodRules.Grade(Facts(LodAnswer.NotForThis)).Level);
        Assert.Equal(350, LodRules.Grade(Facts(LodAnswer.Yes)).Level);
        var differs = LodRules.Grade(Facts(LodAnswer.No));
        Assert.Equal((200, "as_designed"), (differs.Level, differs.Missing.Single().Id));
    }

    private static Comparison Design() => DesignKinds.Compare("mm");

    private static DesignVerdict Right(long id) => DesignVerdict.Of(Design(), 0, [id]);

    private static P3 P(double x, double y, double z = 0) => new(x * Mm, y * Mm, z * Mm);
}
