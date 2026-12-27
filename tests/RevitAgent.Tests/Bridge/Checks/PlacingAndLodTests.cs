using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Levels, walls and doors, requirement tables, grades, and the honest words of a result.</summary>
public class PlacingAndLodTests
{
    private const double M = 1 / 0.3048;

    [Theory]
    [InlineData(0.2, 3.1, null)] // stands on its level
    [InlineData(3.4, 3.5, null)] // a duct under the next floor
    [InlineData(0.1, 14, null)] // a riser through all storeys
    [InlineData(4.3, 5, null)] // a little into the next storey
    [InlineData(4.8, 5, 4.8)] // in the next storey
    [InlineData(-5, -4.2, -4.2)] // under the storey below
    public void FarFromLevel(double bottom, double top, double? expected)
    {
        double[] levels = [-3 * M, 0, 0.1 * M, 4 * M, 8 * M]; // 0.1: the finished floor of the same storey
        var far = Placing.FarFromLevel(bottom * M, top * M, 0, levels);
        Assert.Equal(expected, far is { } f ? Math.Round(f / M, 6) : null);
    }

    [Theory]
    [InlineData(0.2, 3.1, false)]
    [InlineData(3.9, 4.9, true)] // a box with a flow arrow on top: only the body tells whether it is far
    [InlineData(-3.8, 0.3, true)]
    [InlineData(4.8, 5, true)]
    public void OnlyWhatLeavesTheStoreyHasToBeMeasuredByItsBody(double bottom, double top, bool expected)
    {
        double[] levels = [-3 * M, 0, 0.1 * M, 4 * M, 8 * M];
        Assert.Equal(expected, Placing.MayBeFar(bottom * M, top * M, 0, levels));
        Assert.True(expected || Placing.FarFromLevel(bottom * M, top * M, 0, levels) == null);
    }

    [Fact]
    public void FarFromLevel_OfTheOnlyLevel_UsesAUsualStorey()
    {
        Assert.Null(Placing.FarFromLevel(4.2 * M, 5 * M, 0, [0]));
        Assert.NotNull(Placing.FarFromLevel(4.6 * M, 5 * M, 0, [0]));
    }

    [Fact]
    public void AWallReachesItsHeightWithinAFinger()
    {
        Assert.Null(Placing.Missing(0.005 * M));
        Assert.Null(Placing.Missing(-1));
        Assert.Equal(0.3 * M, Placing.Missing(0.3 * M));
    }

    [Theory]
    [InlineData(2, 0, 0, 2.1, "")]
    [InlineData(2, 0.5, 0, 2.1, "beside the wall")]
    [InlineData(0.3, 0, 0, 2.1, "past the end of the wall")]
    [InlineData(4.8, 0, 0, 2.1, "past the end of the wall")]
    [InlineData(2, 0, 1.5, 3.6, "above the top of the wall")]
    [InlineData(2, 0, -0.5, 1.6, "below the base of the wall")]
    public void ADoorStandsInItsWall(double x, double y, double bottom, double top, string expected)
    {
        var found = Placing.OutsideWall(new P3(x * M, y * M, 0), 0.9 * M, bottom * M, top * M, default, new P3(5 * M, 0, 0), 0.2 * M, 0, 3 * M);
        Assert.Equal(expected, string.Join(",", found.Select(f => f.What)));
    }

    [Theory]
    [InlineData("below the base of the wall", "", "it reaches 150 mm below the base of wall 7: it stands too low, or its sill or threshold is drawn lower than its base; the wall is high enough.")]
    [InlineData("below the base of the wall", "above the top of the wall", "it reaches 150 mm below the base of wall 7: it is higher than the wall.")]
    [InlineData("above the top of the wall", "", "it reaches 150 mm above the top of wall 7: make the wall higher")]
    [InlineData("past the end of the wall", "", "it reaches 150 mm past the end of wall 7: move it along the wall")]
    [InlineData("beside the wall", "", "it stands 150 mm beside wall 7:")]
    public void TheReasonNamesTheSide(string what, string other, string expected) =>
        Assert.StartsWith(expected, Placing.HowToGetInside(what, "150 mm", 7, [what, other]));

    [Theory]
    [InlineData(true, false, true, true, true)] // Revit calls it invisible
    [InlineData(true, false, false, false, true)] // nothing of it in the model
    [InlineData(false, true, false, true, true)] // it belongs to a railing type
    [InlineData(true, false, false, true, false)] // a baluster somebody left standing
    [InlineData(false, false, true, false, false)] // a chair without a body is no part of a railing
    public void OnlyWhatRevitKeepsForARailingTypeIsLeftOut(bool ofRailing, bool child, bool invisible, bool hasBody, bool expected) =>
        Assert.Equal(expected, Placing.IsKeptForARailing(ofRailing, child, invisible, () => hasBody));

    [Theory]
    [InlineData("""{"parameter":"Diameter","op":"gte","value":50,"unit":"mm"}""", "50 mm", 49.9999999, "Passed")]
    [InlineData("""{"parameter":"Diameter","op":"gte","value":50,"unit":"mm"}""", "40 mm", 40.0, "Failed")]
    [InlineData("""{"parameter":"Diameter","op":"gt","value":50}""", "50 mm", 50.0, "Failed")]
    [InlineData("""{"parameter":"Diameter","op":"gt","value":"50 mm"}""", "60 mm", 60.0, "Passed")]
    [InlineData("""{"parameter":"Slope","op":"between","value":[1,2],"unit":"%"}""", "1.5 %", 1.5, "Passed")]
    [InlineData("""{"parameter":"Slope","op":"between","value":[1,2],"unit":"%"}""", "3 %", 3.0, "Failed")]
    [InlineData("""{"parameter":"Fire Rating","op":"equals","value":"ei 60"}""", "EI 60", null, "Passed")]
    [InlineData("""{"parameter":"Fire Rating","op":"one_of","value":["EI 60","EI 90"]}""", "EI 30", null, "Failed")]
    [InlineData("""{"parameter":"Fire Rating"}""", "", null, "Failed")] // exists
    [InlineData("""{"parameter":"Fire Rating"}""", "EI 30", null, "Passed")]
    [InlineData("""{"parameter":"Mark","op":"not_equals","value":"A"}""", null, null, "Passed")]
    [InlineData("""{"parameter":"Mark","op":"equals","value":"A"}""", null, null, "Failed")]
    [InlineData("""{"parameter":"Mark","op":"lt","value":5}""", "A", null, "NotComparable")]
    [InlineData("""{"parameter":"Mark","op":"lt","value":5}""", null, null, "Failed")]
    [InlineData("""{"parameter":"Room Bounding","value":true}""", "Yes", 1.0, "Passed")]
    [InlineData("""{"parameter":"System Name","op":"contains","value":"chw"}""", "CHWS 1", null, "Passed")]
    [InlineData("""{"parameter":"Width","op":"equals","value":375}""", "375", 374.5, "Failed")] // Revit shows it rounded
    [InlineData("""{"parameter":"Width","op":"equals","value":"375 mm"}""", "375", 374.5, "Failed")]
    [InlineData("""{"parameter":"Width","op":"equals","value":"375 mm"}""", "375", 375.0000001, "Passed")]
    [InlineData("""{"parameter":"Width","op":"not_equals","value":375}""", "375", 374.5, "Passed")]
    [InlineData("""{"parameter":"Width","op":"not_equals","value":375}""", "375", 375.0, "Failed")]
    [InlineData("""{"parameter":"Width","op":"one_of","value":[300,375]}""", "375", 374.5, "Failed")]
    [InlineData("""{"parameter":"Width","op":"one_of","value":[300,375]}""", "300", 300.0, "Passed")]
    [InlineData("""{"parameter":"Usage","op":"equals","value":"Bearing"}""", "Bearing", 1.0, "Passed")] // a name with a number behind it
    [InlineData("""{"parameter":"Mark","op":"equals","value":12}""", "12", null, "Passed")]
    [InlineData("""{"parameter":"Width","op":"equals","value":100,"unit":"l/s"}""", "100", null, "NotComparable")] // 100 of something else
    [InlineData("""{"parameter":"Width","op":"not_equals","value":100,"unit":"l/s"}""", "100", null, "NotComparable")]
    [InlineData("""{"parameter":"Width","op":"one_of","value":[50,100],"unit":"l/s"}""", "100", null, "NotComparable")]
    [InlineData("""{"parameter":"Flow","op":"equals","value":100,"unit":"l/s"}""", "100 L/s", null, "Passed")] // a text
    public void Requirements_JudgeValues(string rule, string? text, double? number, string expected)
    {
        Assert.Empty(Requirement.Problems(rule));
        var requirement = Assert.Single(Requirement.Read(RevitAgent.Contracts.Bridge.Wire.WireJson.Parse(rule), []));
        Assert.Equal(expected, requirement.Judge(text, number).ToString());
    }

    [Theory]
    [InlineData("[]", "rules must be a list of objects")]
    [InlineData("[5]", "rules[0] must be an object {category, parameter, op, value}")]
    [InlineData("""[{"category":"OST_Walls"}]""", "rules[0] needs parameter")]
    [InlineData("""[{"parameter":"A","op":"almost","value":1}]""", "rules[0].op must be one of equals, not_equals, contains, gt, gte, lt, lte, exists, one_of, between (got 'almost')")]
    [InlineData("""[{"parameter":"A","op":"gte","value":"big"}]""", "rules[0].value must be a number for gte (got 'big')")]
    [InlineData("""[{"parameter":"A","op":"between","value":5}]""", "rules[0].value must be [lowest, highest] for between")]
    [InlineData("""[{"parameter":"A","op":"gte","value":5,"unit":"furlong"}]""", "rules[0].unit must be one of mm, cm, m,")]
    [InlineData("""[{"parameter":"A","op":"gte","val":5}]""", "rules[0] has unknown val; allowed: name, category, filters, parameter, op, value, unit")]
    [InlineData("""[{"parameter":"A","filters":[{"op":"equals","value":5}]}]""", "rules[0].filters[0] needs name")]
    public void Requirements_NameEveryMistake(string rules, string expected) => Assert.Contains(expected, string.Join("; ", Requirement.Problems(rules)), StringComparison.Ordinal);

    [Theory]
    [InlineData("375", 374.5, "375 (exactly 374.5)")]
    [InlineData("375 mm", 374.5, "375 mm (exactly 374.5)")]
    [InlineData("374.5 mm", 374.5, "374.5 mm")]
    [InlineData("400", 400.0, "400")]
    [InlineData("375", null, "375")]
    [InlineData(null, null, null)]
    public void Requirements_ShowTheNumberThatTheTextHides(string? text, double? number, string? expected)
    {
        var rule = Assert.Single(Requirement.Read(RevitAgent.Contracts.Bridge.Wire.WireJson.Parse("""{"parameter":"Width","op":"equals","value":375}"""), []));
        Assert.Equal(expected, rule.Shown(text, number));
    }

    [Fact]
    public void Requirements_ReadFiltersAndNameThemselves()
    {
        var rule = Assert.Single(Requirement.Read(RevitAgent.Contracts.Bridge.Wire.WireJson.Parse("""{"category":"OST_PipeCurves","parameter":"Diameter","op":"gte","value":50,"unit":"MM","filters":[{"name":"System Type","op":"contains","value":"drain"}]}"""), []));
        Assert.Equal("Diameter gte 50 mm", rule.Name);
        Assert.Equal("OST_PipeCurves", rule.Category);
        Assert.Equal("System Type contains drain", Assert.Single(rule.Filters).Text);
        Assert.Equal(["Pipe Diameter", "Diameter"], Requirement.Closest("Pipe Diameters", ["Length", "Diameter", "Pipe Diameter", "Mark"]));
    }

    private static LodFacts Pipe(Action<LodFacts>? change = null)
    {
        var facts = new LodFacts { Group = LodRules.Run, Type = "Steel", SizeInTable = true, HasLevelOrHost = true, Ends = 2, JointsAgree = true };
        change?.Invoke(facts);
        return facts;
    }

    [Fact]
    public void Lod_OfAPipe()
    {
        Assert.Equal((350, ""), Of(Pipe()));
        Assert.Equal((300, "connected"), Of(Pipe(f => f.OpenEnds = 1)));
        Assert.Equal((300, "joints"), Of(Pipe(f => f.JointsAgree = false)));
        Assert.Equal((200, "size_in_table"), Of(Pipe(f => f.SizeInTable = false)));
        Assert.Equal((200, "real_type"), Of(Pipe(f => f.IsPlaceholder = true)));
        Assert.Equal((300, "requirements"), Of(Pipe(f => f.RequirementsFailed.Add("insulated"))));
        var unknown = LodRules.Grade(Pipe(f => f.SizeInTable = null));
        Assert.Equal(200, unknown.Level); // what could not be measured is not given
        Assert.Equal("size_in_table", Assert.Single(unknown.Unknown).Id);
    }

    [Fact]
    public void Lod_OfWallsDoorsAndSolids()
    {
        LodFacts Wall(Action<LodFacts>? change = null)
        {
            var facts = new LodFacts { Group = LodRules.Layered, Family = "Basic Wall", Type = "Brick 220", Layers = 3, HasMaterial = true, HasLevelOrHost = true, ReachesTop = LodAnswer.Yes };
            change?.Invoke(facts);
            return facts;
        }

        Assert.Equal((350, ""), Of(Wall()));
        Assert.Equal((300, "reaches_top"), Of(Wall(f => f.ReachesTop = LodAnswer.No)));
        Assert.Equal((200, "layers"), Of(Wall(f => f.ZeroLayers = 1)));
        Assert.Equal((200, "material"), Of(Wall(f => f.LayersWithoutMaterial = 1)));
        Assert.Equal((200, "real_type"), Of(Wall(f => f.Type = "Generic - 200mm")));

        var door = new LodFacts { Group = LodRules.Insert, Family = "Door Single", Type = "900 x 2100", HasMaterial = true, HasLevelOrHost = true, InWall = LodAnswer.Yes };
        Assert.Equal((350, ""), Of(door));
        door.InWall = LodAnswer.No;
        Assert.Equal((300, "in_wall"), Of(door));

        var solid = new LodFacts { IsSolid = true, NoCategoryMeaning = true };
        Assert.Equal((200, "own_family,category,material,level"), Of(solid));

        // A chair passes everything, but nothing measures 350 for it; meeting the caller's rules does not prove it either.
        var chair = new LodFacts { Family = "Chair", Type = "Oak", HasMaterial = true, HasLevelOrHost = true, RequirementsMet = 3 };
        var grade = LodRules.Grade(chair);
        Assert.Equal((300, true), (grade.Level, grade.NoHigherRule));
    }

    private static (int, string) Of(LodFacts facts)
    {
        var grade = LodRules.Grade(facts);
        Assert.Empty(grade.Unknown);
        return (grade.Level, string.Join(",", grade.Missing.Select(m => m.Id)));
    }

    [Theory]
    [InlineData("Generic - 200mm", true)]
    [InlineData("Default", true)]
    [InlineData("Default Wall Tile", false)]
    [InlineData("Pump_Placeholder", true)]
    [InlineData("Temperature Sensor", false)]
    [InlineData("Brick 220", false)]
    [InlineData(null, false)]
    public void Lod_KnowsGenericNames(string? name, bool expected) => Assert.Equal(expected, LodRules.IsGeneric(name));

    [Fact]
    public void Lod_EveryRuleNamesWhatIsMissing()
    {
        Assert.Equal(LodRules.Table.Count, LodRules.Table.Select(r => r.Id).Distinct().Count());
        Assert.All(LodRules.Table, r => Assert.True(r.Level is 300 or 350 && r.Missing.Length > 10));
        Assert.Contains("no certificate", LodRules.Basis, StringComparison.Ordinal);
    }

    [Fact]
    public void Result_NeverSaysCleanForWhatWasNotLookedAt()
    {
        var elapsed = 0.0;
        var clock = new CheckClock(100, () => elapsed);
        Assert.Equal("nothing to check", new CheckResult("clash").Result);
        Assert.Equal("clean", new CheckResult("clash") { InScope = 5, Checked = 5 }.Result);

        var unread = new CheckResult("clash") { InScope = 5, Checked = 4 };
        unread.NotChecked("has no solid", 7L);
        Assert.Equal("incomplete", unread.Result);
        var wire = RevitAgent.Contracts.Bridge.Wire.WireJson.Serialize(unread.ToWire(clock, 0, 20));
        Assert.Contains("has no solid", wire, StringComparison.Ordinal);

        var late = new CheckResult("clash") { InScope = 5 };
        clock.Next(2); // two checks: 50 s each
        elapsed = 49;
        Assert.False(late.StopIfOver(clock));
        elapsed = 51;
        Assert.True(late.StopIfOver(clock));
        Assert.Equal("incomplete", late.Result);
        clock.Next(1); // the last one gets all that is left
        elapsed = 99;
        Assert.False(clock.IsOver);
        late.Add(0, "a", () => []);
        Assert.Equal("problems", late.Result);
        Assert.False(late.Complete);
    }

    [Fact]
    public void Result_ShowsOnePageWithTheWorstFirst()
    {
        var made = 0;
        var result = new CheckResult("clash") { InScope = 50, Checked = 50 };
        for (var i = 0; i < 50; i++)
        {
            var n = i;
            result.Add(-i, "finding " + i, () => { made++; return new RevitAgent.Contracts.Bridge.Wire.WireObject { { "n", n } }; });
        }

        var wire = RevitAgent.Contracts.Bridge.Wire.WireJson.Serialize(result.ToWire(new CheckClock(10), 10, 2));
        Assert.Contains("""{"n":39},{"n":38}""", wire, StringComparison.Ordinal);
        Assert.Equal(2, made); // the others are only counted
        Assert.Contains("50", wire, StringComparison.Ordinal);
    }

    /// <summary>Before and after a change: what is new comes first and is marked, also on the next page.</summary>
    [Fact]
    public void ASecondCall_SaysWhatIsNew()
    {
        var memory = new CheckMemory();
        CheckResult Ask(string question, double now, bool nextPage, params int[] findings)
        {
            var result = new CheckResult("clash") { InScope = 9, Checked = 9 };
            foreach (var n in findings)
            {
                result.Add(n, "clash " + n, () => new RevitAgent.Contracts.Bridge.Wire.WireObject { { "n", n } });
            }

            result.Add(0, "fine", () => [], problem: false);
            result.Change = memory.Compare(question, result.Keys, nextPage, now);
            return result;
        }

        string Page(CheckResult result, int offset, int limit) => RevitAgent.Contracts.Bridge.Wire.WireJson.Serialize(result.ToWire(new CheckClock(10), offset, limit));

        Assert.Null(Ask("model A", 0, false, 1, 2, 3).Change);
        Assert.Null(Ask("model B", 5, false, 1).Change); // another question is not compared
        var second = Ask("model A", 60, false, 1, 3, 7, 8);
        Assert.Contains("""{"seconds_ago":60,"new":2,"gone":1}""", Page(second, 0, 0), StringComparison.Ordinal);
        Assert.Contains("""[{"n":7,"new":true},{"n":8,"new":true}]""", Page(second, 0, 2), StringComparison.Ordinal);
        var next = Ask("model A", 70, true, 1, 3, 7, 8); // reads on: still compared with the first call
        Assert.Contains("""[{"n":1},{"n":3}]""", Page(next, 2, 2), StringComparison.Ordinal);
        Assert.Equal((0, 0), Ask("model A", 80, false, 1, 3, 7, 8).Change is { } c ? (c.Added.Count, c.Gone) : (-1, -1));
    }

    [Fact]
    public void ALimitOfZero_GivesOnlyTheCounts()
    {
        var result = new CheckResult("clash") { InScope = 5, Checked = 5 };
        result.Add(0, "a", () => throw new InvalidOperationException("nobody asked for it"));
        var wire = RevitAgent.Contracts.Bridge.Wire.WireJson.Serialize(result.ToWire(new CheckClock(10), 0, 0));
        Assert.Contains("\"found\":1", wire, StringComparison.Ordinal);
        Assert.Contains("\"truncated\":true", wire, StringComparison.Ordinal);
    }

    [Fact]
    public void Units_RoundToWhatAMeasurementIsWorth()
    {
        var mm = CheckUnit.Of("MM")!;
        Assert.Equal(100.1, mm.Length(100.123 / 304.8));
        Assert.Equal("300 x 200 mm", mm.Size(false, 300 / 304.8, 200 / 304.8));
        Assert.Equal("100 mm", mm.Size(true, 100 / 304.8, 0));
        Assert.Equal(1000000, mm.Volume(1000000 / Math.Pow(304.8, 3)));
        Assert.Null(CheckUnit.Of("furlong"));
        Assert.Equal("open_ends", CheckVocabulary.Check("Open ends"));
        Assert.Null(CheckVocabulary.Check("everything"));
    }
}
