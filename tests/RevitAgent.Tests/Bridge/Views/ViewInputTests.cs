using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Views;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.Views;

/// <summary>What the gateway and the Bridge read out of a call of view_change and of an item of the kind schedule.</summary>
public class ViewInputTests
{
    [Theory]
    [InlineData("""{"views":["A"],"crop":"on"}""", false)]
    [InlineData("""{"views":["A"],"crop":true}""", false)]
    [InlineData("""{"views":[12],"crop":"fit"}""", false)]
    [InlineData("""{"views":"A","crop":{"fit":["OST_Walls",12]}}""", false)]
    [InlineData("""{"views":["A"],"crop":{"fit":"all","margin":500}}""", true)]
    [InlineData("""{"views":["A"],"crop":{"min":[0,0],"max":[9,9]}}""", true)]
    [InlineData("""{"views":["A"],"section_box":{"min":[0,0,0],"max":[9,9,9]}}""", true)]
    [InlineData("""{"views":["A"],"section_box":"off","annotation_crop":false,"datums":true}""", false)]
    [InlineData("""{"views":["A"],"annotation_crop":10}""", true)]
    [InlineData("""{"views":["A"],"datums":-500}""", true)]
    [InlineData("""{"views":["A"],"hide":"imports","show":["Grids",5]}""", false)]
    [InlineData("""{"views":["A"],"place":{"title":false}}""", false)]
    [InlineData("""{"views":["A"],"place":{"at":[300,200],"title":"off"}}""", true)]
    [InlineData("""{"views":["A"],"set":{"scale":50,"template":null}}""", false)]
    public void AValidChange_HasNoProblem_AndSaysWhetherItHasLengths(string change, bool lengths)
    {
        Assert.Empty(ViewInput.ChangeProblems("[" + change + "]", out var needsUnits));
        Assert.Equal(lengths, needsUnits);
    }

    [Theory]
    [InlineData("""{"crop":"on"}""", "changes[0].views must list")]
    [InlineData("""{"views":[],"crop":"on"}""", "changes[0].views must list")]
    [InlineData("""{"views":["A"]}""", "changes nothing: pass one of set, crop")]
    [InlineData("""{"views":["A"],"scale":50}""", "unknown scale; allowed: views, set")]
    [InlineData("""{"views":["A"],"set":"scale"}""", ".set must be an object")]
    [InlineData("""{"views":["A"],"crop":"tight"}""", ".crop must be on, off, fit")]
    [InlineData("""{"views":["A"],"crop":{"min":[0,0]}}""", ".crop needs min and max")]
    [InlineData("""{"views":["A"],"crop":{"min":[0,0],"max":[1,1,1]}}""", ".crop needs min and max")]
    [InlineData("""{"views":["A"],"crop":{"min":[0,"a"],"max":[1,1]}}""", ".crop needs min and max")]
    [InlineData("""{"views":["A"],"crop":{"fit":["OST_Walls"],"min":[0,0],"max":[1,1]}}""", "not both")]
    [InlineData("""{"views":["A"],"crop":{"fit":[{"id":1}]}}""", ".crop needs in fit a list")]
    [InlineData("""{"views":["A"],"crop":{"around":[1]}}""", ".crop has unknown around")]
    [InlineData("""{"views":["A"],"crop":{"fit":[1],"margin":"wide"}}""", "margin that is no number")]
    [InlineData("""{"views":["A"],"section_box":{"min":[0,0],"max":[9,9]}}""", ".section_box needs min and max as [x, y, z]")]
    [InlineData("""{"views":["A"],"hide":["OST_Grids"],"show":["ost_grids"]}""", "hides and shows OST_Grids")]
    [InlineData("""{"views":["A"],"hide":[]}""", ".hide must list categories")]
    [InlineData("""{"views":["A"],"annotation_crop":"tight"}""", ".annotation_crop must be true, false or a number")]
    [InlineData("""{"views":["A"],"annotation_crop":-1}""", "cannot be negative")]
    [InlineData("""{"views":["A"],"place":{"middle":[1,2]}}""", ".place must be an object with at, title")]
    [InlineData("""{"views":["A"],"place":{"at":[1]}}""", ".place.at must be [x, y]")]
    public void AWrongChange_IsNamed_WithWhatToPass(string change, string expected) =>
        Assert.Contains(ViewInput.ChangeProblems("[" + change + "]", out _), p => p.Contains(expected, StringComparison.Ordinal));

    [Fact]
    public void EveryProblemOfEveryChange_IsTold()
    {
        var problems = ViewInput.ChangeProblems("""[{"views":["A"],"crop":"x","datums":"y"},{"views":["B"]}]""", out _);

        Assert.Equal(3, problems.Count);
        Assert.StartsWith("changes[1]", problems[2]);
    }

    [Fact]
    public void ABoxGivenTheWrongWayRound_IsTurned_AndTheMarginGoesAllAround()
    {
        var crop = Read("""{"views":["A"],"crop":{"min":[10,0],"max":[0,20],"margin":2}}""", feet: 0.5).Crop!;

        Assert.Equal(BoxMode.Box, crop.Mode);
        Assert.Equal([-1, -1], crop.Min);
        Assert.Equal([6, 11], crop.Max);
    }

    [Fact]
    public void ANumberInText_IsAnElement_ButTheNumberOfASheetStaysAName()
    {
        var change = Read("""{"views":["101",101],"hide":["12","OST_Grids"],"crop":{"fit":["77"]}}""");

        Assert.Equal(["101", 101L], change.Views);
        Assert.Equal([12L, "OST_Grids"], change.Hide);
        Assert.Equal([77L], change.Crop!.Fit);
    }

    [Fact]
    public void FitWithoutElements_IsTheWholeBuilding()
    {
        Assert.Empty(Read("""{"views":["A"],"crop":"fit"}""").Crop!.Fit);
        Assert.Empty(Read("""{"views":["A"],"crop":{"fit":[],"margin":1}}""").Crop!.Fit);
        Assert.Empty(Read("""{"views":["A"],"crop":{"fit":true}}""").Crop!.Fit);
        Assert.Empty(Read("""{"views":["A"],"crop":{"fit":"all"}}""").Crop!.Fit);
    }

    [Fact]
    public void DatumsAndAnnotationCrop_AreSwitchesOrLengths()
    {
        var change = Read("""{"views":["A"],"datums":true,"annotation_crop":"off"}""");
        Assert.Equal(0, change.Datums);
        Assert.False(change.AnnotationCrop);
        Assert.Null(change.AnnotationOffset);

        change = Read("""{"views":["A"],"datums":3,"annotation_crop":4}""", feet: 2);
        Assert.Equal(6, change.Datums);
        Assert.True(change.AnnotationCrop);
        Assert.Equal(8, change.AnnotationOffset);
        Assert.Null(Read("""{"views":["A"],"datums":false}""").Datums);
    }

    [Theory]
    [InlineData("scale", "VIEW_SCALE")]
    [InlineData("Detail Level", "VIEW_DETAIL_LEVEL")]
    [InlineData("view_template", "VIEW_TEMPLATE")]
    [InlineData("underlay", "VIEW_UNDERLAY_BOTTOM_ID")]
    [InlineData("Sheet Note", "Sheet Note")]
    public void ShortWords_AreTheParametersOfRevit_InEveryLanguage(string key, string parameter) => Assert.Equal(parameter, ViewWords.Parameter(key));

    [Fact]
    public void ADetailLevel_IsANumber_AndATemplateComesFirst()
    {
        Assert.Equal(3L, ViewWords.Value("detail_level", "Fine"));
        Assert.Equal("Fine", ViewWords.Value("Comments", "Fine"));
        Assert.Equal("Mittel", ViewWords.Value("detail_level", "Mittel")); // the word of a German Revit goes on as it is
        Assert.Equal(["template", "apply_template", "scale", "name"], ViewWords.InOrder(["scale", "apply_template", "name", "template"]));
    }

    [Theory]
    [InlineData("annotations", "annotations")]
    [InlineData("Annotation", "annotations")]
    [InlineData("import", "imports")]
    [InlineData("model", "model")]
    [InlineData("OST_Grids", null)]
    [InlineData("Walls", null)]
    public void Classes_AreKnownWithAndWithoutS(string word, string? expected) => Assert.Equal(expected, ViewWords.Class(word));

    [Theory]
    [InlineData(0, false, "it is a view template; no view uses it, so no view has changed")]
    [InlineData(1, false, "it is a view template, and what it controls has changed in the 1 view that uses it ('L1')")]
    [InlineData(2, true, "no view has this name, it is a view template, and what it controls has changed in all 2 views that use it ('L1', 'L2'); if a view was meant, change it back and pass its exact name or id")]
    [InlineData(7, false, "it is a view template, and what it controls has changed in all 7 views that use it ('L1', 'L2', 'L3', 'L4', 'L5', ...)")]
    public void AChangedTemplate_SaysWhichViewsFollow_AndThatNoViewWasFound(int views, bool takenForView, string expected) =>
        Assert.Equal(expected, ViewWords.TemplateNote(Enumerable.Range(1, views).Reverse().Select(i => "L" + i).ToList(), takenForView));

    // ---- schedule ----

    [Fact]
    public void ASchedule_NeedsAHiddenField_ForWhatItFiltersOrSortsWithoutAColumn()
    {
        var problems = new List<string>();
        var item = WireJson.ParseObject("""
            {"fields":["Type","Area"],"filters":[{"name":"Level","value":"L1"},{"name":"Area","op":"gt","value":2,"units":"m2"}],"group_by":["Type"],"sort_by":["Mark desc"],"totals":["area"],"itemized":false}
            """);
        var spec = ScheduleSpec.Read(k => item[k], problems);

        Assert.Empty(problems);
        Assert.Equal(["Level", "Mark"], spec.Hidden);
        Assert.Equal([("Mark", true)], spec.SortBy);
        Assert.Equal("equals", spec.Filters[0].Op);
        Assert.Equal("m2", spec.Filters[1].Unit);
        Assert.False(spec.Itemized);
    }

    [Theory]
    [InlineData("""{}""", "needs fields")]
    [InlineData("""{"fields":[1]}""", "fields must list names")]
    [InlineData("""{"fields":["A","a"]}""", "twice in fields")]
    [InlineData("""{"fields":["A"],"group_by":["B"],"sort_by":["b desc"]}""", "twice in group_by and sort_by")]
    [InlineData("""{"fields":["A"],"sort_by":["B","C","D"],"group_by":["E","F"]}""", "take 4 fields together")]
    [InlineData("""{"fields":["A"],"totals":["B"]}""", "totals 'B' must be in fields")]
    [InlineData("""{"fields":["A"],"itemized":"maybe"}""", "itemized must be")]
    [InlineData("""{"fields":["A"],"filters":[{"value":1}]}""", "filters[0] must be {name, op, value}")]
    [InlineData("""{"fields":["A"],"filters":[{"name":"A","op":"like","value":1}]}""", "filters[0].op must be one of equals")]
    [InlineData("""{"fields":["A"],"filters":[{"name":"A","op":"gt"}]}""", "filters[0] needs value")]
    [InlineData("""{"fields":["A"],"filters":[{"name":"A","unit":"mm","value":1}]}""", "filters[0] has unknown unit")]
    public void AWrongSchedule_IsNamed(string item, string expected) => Assert.Contains(ViewInput.ScheduleProblems(item), p => p.Contains(expected, StringComparison.Ordinal));

    /// <summary>The same units and texts as in model_query_elements, in a project that shows metres.</summary>
    [Theory]
    [InlineData("""{"name":"Width","op":"gte","value":800,"units":"mm"}""", 800)]
    [InlineData("""{"name":"Width","op":"gte","value":"800 mm"}""", 800)]
    [InlineData("""{"name":"Width","op":"gte","value":"800","units":"MM"}""", 800)]
    [InlineData("""{"name":"Width","op":"lt","value":80,"units":"cm"}""", 800)]
    [InlineData("""{"name":"Width","value":0.8,"units":"m"}""", 800)]
    [InlineData("""{"name":"Width","value":0.8}""", 800)]
    [InlineData("""{"name":"Width","value":"0.8"}""", 800)]
    [InlineData("""{"name":"Width","value":800,"units":"millimeters"}""", 800)]
    [InlineData("""{"name":"Width","value":2,"units":"ft"}""", 609.6)]
    [InlineData("""{"name":"Width","value":24,"units":"in"}""", 609.6)]
    [InlineData("""{"name":"Width","value":"24\""}""", 609.6)]
    [InlineData("""{"name":"Width","value":"2' 0\""}""", 609.6)]
    public void AFilterValue_IsReadAsInModelQueryElements(string filter, double millimetres) =>
        Assert.Equal(millimetres / 304.8, Condition(filter).Raw(new Lengths(), "meters"), 9);

    [Fact]
    public void AFilterOfATemperature_CountsFromItsOwnZero() =>
        Assert.Equal(293.15, Condition("""{"name":"Temperature","value":20,"units":"C"}""").Raw(new Temperatures(), "fahrenheit"), 9);

    [Theory]
    [InlineData("""{"name":"Width","op":"gt","value":800,"units":"m2"}""", "Units of it: mm, cm, m, in, ft; or a plain number in meters")]
    [InlineData("""{"name":"Width","value":"wide"}""", "needs a number in meters or a text with a unit")]
    public void AFilterValueThatIsNoLength_IsToldWithTheUnitsThatFit(string filter, string expected) =>
        Assert.Contains(expected, Assert.Throws<BridgeToolException>(() => Condition(filter).Raw(new Lengths(), "meters")).Message);

    [Theory]
    [InlineData("""{"name":"Width","op":"gt","value":800,"units":"stones"}""", "filters[0]: Filter 'gt' on 'Width' does not know the unit 'stones'")]
    [InlineData("""{"name":"Width","value":"800 mm","units":"cm"}""", "names two units")]
    [InlineData("""{"name":"Width","op":"gt","value":"wide"}""", "needs a numeric value")]
    public void AFilterThatCannotBeRight_IsRefusedByTheGateway(string filter, string expected) =>
        Assert.Contains(ViewInput.ScheduleProblems("""{"fields":["Width"],"filters":[""" + filter + "]}"), p => p.Contains(expected, StringComparison.Ordinal));

    [Fact]
    public void AFilterWithoutAValue_AsksWhetherThereIsOne()
    {
        var item = WireJson.ParseObject("""{"fields":"Mark","filters":{"name":"Mark"}}""");
        var spec = ScheduleSpec.Read(k => item[k], []);

        Assert.Equal(["Mark"], spec.Fields);
        Assert.Equal("exists", Assert.Single(spec.Filters).Op);
    }

    private static ScheduleCondition Condition(string filter)
    {
        var problems = new List<string>();
        var item = WireJson.ParseObject("""{"fields":["Mark"],"filters":[""" + filter + "]}");
        var spec = ScheduleSpec.Read(k => item[k], problems);
        Assert.Empty(problems);
        return Assert.Single(spec.Filters);
    }

    private sealed class Lengths : IQuantity
    {
        private static readonly Dictionary<string, double> PerFoot = new() { ["millimeters"] = 304.8, ["centimeters"] = 30.48, ["meters"] = 0.3048, ["inches"] = 12, ["feet"] = 1 };

        public IReadOnlyList<string> Units => [.. PerFoot.Keys];

        public bool DecimalComma => false;

        public double FromInternal(double raw, string unit) => raw * PerFoot[unit];

        public double? Parse(string text) => text == "2' 0\"" ? 2 : null;
    }

    /// <summary>Revit keeps a temperature in kelvin.</summary>
    private sealed class Temperatures : IQuantity
    {
        public IReadOnlyList<string> Units => ["celsius", "fahrenheit"];

        public bool DecimalComma => false;

        public double FromInternal(double raw, string unit) => unit == "celsius" ? raw - 273.15 : (raw * 1.8) - 459.67;

        public double? Parse(string text) => null;
    }

    private static ViewChange Read(string json, double feet = 1)
    {
        var problems = new List<string>();
        var lengths = false;
        var change = ViewChange.Read(WireJson.Parse(json), "change", feet, problems, ref lengths);
        Assert.Empty(problems);
        return change;
    }
}
