using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Which type a door or window of an asked size gets: one that has it, a copy, or an error; never one that is only near.</summary>
public class OpeningSizesTests
{
    private const double Mm = 1 / 304.8;

    private static readonly SizedType[] Single = [Type(1, "700 x 2000", 700, 2000), Type(2, "800 x 2000", 800, 2000), Type(3, "900 x 2100", 900, 2100)];

    [Theory]
    [InlineData("[[650,2000]]", true)]
    [InlineData("[650,2000]", true)]
    [InlineData("""[["650","2000"]]""", true)]
    [InlineData("[[650]]", false)]
    [InlineData("[650]", false)]
    [InlineData("[[650,2000],[700,2000]]", false)]
    [InlineData("[[650,0]]", false)]
    [InlineData("[[-650,2000]]", false)]
    [InlineData("[[650,null]]", false)]
    [InlineData("""[["wide",2000]]""", false)]
    [InlineData("[[true,2000]]", false)]
    [InlineData("650", false)]
    [InlineData("[]", false)]
    public void ASizeIsAWidthAndAHeight(string json, bool right) => Assert.Equal(right ? null : OpeningSizes.Shape, OpeningSizes.Problem(json));

    [Fact]
    public void ATypeThatHasTheSizeIsTaken_WhicheverWasNamed()
    {
        Assert.Equal(2, OpeningSizes.OfFamily(Single, 1, 800 * Mm, 2000 * Mm).Exact?.Id);
        Assert.Equal(3, OpeningSizes.OfFamily(Single, null, 900.3 * Mm, 2100 * Mm).Exact?.Id);
        SizedType[] twice = [.. Single, Type(4, "800 x 2000 glazed", 800, 2000)];
        Assert.Equal(4, OpeningSizes.OfFamily(twice, 4, 800 * Mm, 2000 * Mm).Exact?.Id); // both have it: the named one
        Assert.Equal(2, OpeningSizes.OfFamily(twice, 1, 800 * Mm, 2000 * Mm).Exact?.Id);
    }

    /// <summary>A type called "800 x 2100" that is 700 x 2000: an agent that got it did not believe the size and changed the type.</summary>
    [Fact]
    public void OfSeveralWithTheSize_OneWhoseNameSaysAnotherIsTheLastChoice()
    {
        var lying = Type(1, "800 x 2100", 700, 2000);
        Assert.Equal(2, OpeningSizes.OfFamily([lying, Type(2, "Hinged door 700 x 2000", 700, 2000)], null, 700 * Mm, 2000 * Mm).Exact?.Id);
        Assert.Equal(3, OpeningSizes.OfFamily([lying, Type(3, "Hinged door", 700, 2000)], null, 700 * Mm, 2000 * Mm).Exact?.Id);
        Assert.Equal(1, OpeningSizes.OfFamily([lying, Type(4, "700 x 2000", 800, 2100)], null, 700 * Mm, 2000 * Mm).Exact?.Id); // the parameters count, never the name
        Assert.Equal(1, OpeningSizes.OfFamily([lying, Type(2, "700 x 2000", 700, 2000)], 1, 700 * Mm, 2000 * Mm).Exact?.Id); // named by the caller, and it has the size
        Assert.Equal(5, OpeningSizes.OfCategory([lying, Type(5, "D1", 700, 2000, "Z")], "OST_Doors", 700 * Mm, 2000 * Mm, f => $"{f}").Exact?.Id);
        Assert.Equal(1, OpeningSizes.OfFamily([Type(1, "900 x 2100", 640, 2000), Type(2, "700 x 2000", 700, 2000)], null, 650 * Mm, 2000 * Mm).CopyOf?.Id); // for a copy the nearest size counts first
    }

    [Theory]
    [InlineData("800 x 2100", "800 x 2100")]
    [InlineData("Door 0800x2100mm EI30", "0800x2100mm")]
    [InlineData("36\" x 84\"", "36\" x 84\"")]
    [InlineData("700 x 2100", "700 x 2100")] // one of both is enough to mislead
    [InlineData("700 x 2000", null)]
    [InlineData("2000x700 glazed", null)]
    [InlineData("40 x 700 x 2000", null)]
    [InlineData("70 x 200 cm", null)]
    [InlineData("0,70 x 2,00 m", null)]
    [InlineData("27.56\" x 78.74\"", null)]
    [InlineData("Standard", null)]
    [InlineData("D-01 EI30", null)]
    [InlineData("Window 2 x 4", null)]
    [InlineData("3'-0\" x 7'-0\"", null)] // feet and fractions are not read, so nothing is said about them
    [InlineData("27 1/2\" x 78\"", null)]
    public void TheSizeInANameIsToldOnlyWhenItIsAnotherOne(string name, string? said)
    {
        Assert.Equal(said, OpeningSizes.OtherSize(name, 700 * Mm, 2000 * Mm));
        Assert.Equal(said == null ? "" : "; its name says " + said + ", its parameters 700 x 2000 mm", OpeningSizes.NameNote(name, 700 * Mm, 2000 * Mm, "mm", f => $"{Math.Round(f / Mm)}"));
    }

    [Theory]
    [InlineData(3L, 650, 2000, 3L)] // the named one, though another is nearer
    [InlineData(null, 650, 2000, 1L)]
    [InlineData(null, 840, 2000, 2L)]
    [InlineData(null, 700.8, 2000, 1L)] // near is not the same
    public void WhenNoneHasTheSize_TheNamedTypeIsCopied_ElseTheNearest(long? named, double width, double height, long source)
    {
        var choice = OpeningSizes.OfFamily(Single, named, width * Mm, height * Mm);
        Assert.Null(choice.Exact);
        Assert.Equal(source, choice.CopyOf?.Id);
    }

    [Fact]
    public void WhatTheTypeDoesNotDecide_DoesNotKeepItFromBeingTaken()
    {
        SizedType[] free = [Type(1, "Standard", null, null)];
        Assert.Equal(1, OpeningSizes.OfFamily(free, 1, 1200 * Mm, 900 * Mm).Exact?.Id);
        SizedType[] fixedWidth = [Type(1, "A", 800, null), Type(2, "B", 1200, null)];
        Assert.Equal(2, OpeningSizes.OfFamily(fixedWidth, 1, 1200 * Mm, 900 * Mm).Exact?.Id);
        Assert.NotNull(OpeningSizes.OfFamily([], null, 1, 1).Refusal);
    }

    [Fact]
    public void WithACategoryAlone_OnlyAnExactTypeIsTaken_AndTheErrorSaysWhichFamiliesCanBeSized()
    {
        SizedType[] doors = [.. Single, Type(7, "D1", 900, 2100, "Double"), Type(8, "Any", null, null, "Free")];
        string Number(double feet) => Math.Round(feet / Mm).ToString();
        Assert.Equal("Double", OpeningSizes.OfCategory(doors, "OST_Doors", 900 * Mm, 2100 * Mm, Number).Exact?.Family);

        var none = OpeningSizes.OfCategory(doors, "OST_Doors", 650 * Mm, 2000 * Mm, Number);
        Assert.Null(none.Exact ?? none.CopyOf);
        Assert.Equal(
            "no type of category 'OST_Doors' is 650 x 2000. Pass one of these families as 'type', and the size is made: Double (900 x 2100); Free (size on the instance); Single (700 x 2000, 800 x 2000, 900 x 2100)",
            none.Refusal);
        Assert.Contains("family_search", OpeningSizes.OfCategory([], "OST_Doors", 1, 1, Number).Refusal);
    }

    /// <summary>As in a sample window (0 x 0 on the type) and a sliding door (width on the type, height on the instance).</summary>
    [Theory]
    [InlineData("i:Width=400 t*:Width=0", "i:Width=400")]
    [InlineData("i:Breite=0 t*:Breite=780", "t*:Breite=780")]
    [InlineData("i*:Width=900 i:Width=400 t*:Width=780", "i*:Width=900")]
    [InlineData("i:Width=400 t*:Width=780", "i:Width=400")]
    [InlineData("i-:Width=900 t*:Width=780", "t*:Width=780")] // only shown on the instance, the type decides
    [InlineData("i-:Width=900 t*:Width=0", "i-:Width=900")]
    [InlineData("i:h=100 t*:Height=2000", "t*:Height=2000")]
    [InlineData("i:h=100 t*:Height=0", "i:h=100")]
    [InlineData("i:Width=0 t*:Width=0", null)]
    [InlineData("", null)]
    public void TheSizeIsReadWhereItIs_AndZeroIsNoSize(string slots, string? expected)
    {
        var all = slots.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s =>
        {
            var (owner, name, value) = (s.Split(':')[0], s.Split(':', '=')[1], double.Parse(s.Split('=')[1]));
            return (Text: s, Slot: new SizeSlot(name, value * Mm, owner[0] == 'i', owner.EndsWith('*'), owner.EndsWith('-')));
        }).ToList();
        var holder = OpeningSizes.Holder(all.Select(s => s.Slot));
        Assert.Equal(expected, all.Where(s => s.Slot == holder).Select(s => s.Text).FirstOrDefault());
    }

    [Fact]
    public void ASizeOnTheInstance_IsNeverShownAsZero_NorPartOfTheNameOfAType()
    {
        string Number(double feet) => Math.Round(feet / Mm).ToString();
        Assert.Equal("size on the instance, width 780, height on the instance", OpeningSizes.SizesOf([Type(1, "A", 780, null), Type(2, "B", null, null), Type(3, "C", null, null)], Number));
        Assert.Equal("650", OpeningSizes.NameFor(Type(1, "Sliding", 780, null), 650 * Mm, 2100 * Mm, "mm", []));
        Assert.Equal("DR 650", OpeningSizes.NameFor(Type(1, "DR 780", 780, null), 650 * Mm, 2100 * Mm, "mm", []));
        Assert.Equal("650", OpeningSizes.NameFor(Type(1, "780 x 2000", 780, null), 650 * Mm, 2100 * Mm, "mm", [])); // 2000 is not what the instance gets
    }

    [Theory]
    [InlineData("700 x 2000", 700, 2000, "650 x 2100")]
    [InlineData("0700 x 2000mm", 700, 2000, "0650 x 2100mm")]
    [InlineData("70 x 200 cm", 700, 2000, "65 x 210 cm")]
    [InlineData("0,70 x 2,00 m", 700, 2000, "0,65 x 2,10 m")]
    [InlineData("T2 H2000 B700", 700, 2000, "T2 H2100 B650")]
    [InlineData("28\" x 80\"", 711.2, 2032, "25.591\" x 82.677\"")]
    [InlineData("700", 700, 2000, "650 x 2100")] // would hide the height
    [InlineData("Standard", 700, 2000, "650 x 2100")]
    [InlineData("D-01 EI30", 700, 2000, "650 x 2100")]
    [InlineData("2000 x 2000", 2000, 2000, "650 x 2100")]
    public void ANewTypeIsNamedLikeTheOneItComesFrom(string source, double width, double height, string expected) =>
        Assert.Equal(expected, OpeningSizes.NameFor(Type(1, source, width, height), 650 * Mm, 2100 * Mm, "mm", [source]));

    [Fact]
    public void ANameWithOtherValues_IsNotUsedAgain_AndTheUnitIsTold()
    {
        Assert.Equal("650 x 2100 (3)", OpeningSizes.NameFor(Single[0], 650 * Mm, 2100 * Mm, "mm", ["700 x 2000", "650 X 2100", "650 x 2100 (2)"]));
        Assert.Equal("0.65 x 2.1 m", OpeningSizes.NameFor(Type(1, "Standard", 700, 2000), 650 * Mm, 2100 * Mm, "m", []));
    }

    [Theory]
    [InlineData(-50, SizeEffect.Follows, 800, 750, 700, 650)] // the frame and the leaf
    [InlineData(-50, SizeEffect.Follows, 1000, 1000, 700, 650)] // a trim that stays
    [InlineData(-50, SizeEffect.Ignores, 800, 800, 700, 700)]
    [InlineData(-50, SizeEffect.Ignores, 800, 830)] // the wrong way
    [InlineData(500, SizeEffect.Less, 800, 1000, 700, 900)]
    [InlineData(100, SizeEffect.More, 1600, 1800)]
    [InlineData(-50, SizeEffect.Follows, 800, 749)]
    public void TheBodyHasToFollowTheSize(double asked, SizeEffect expected, params int[] beforeAndAfter)
    {
        var bodies = beforeAndAfter.Chunk(2).Select(b => (b[0] * Mm, b[1] * Mm)).ToList();
        Assert.Equal(expected, OpeningSizes.Effect(asked * Mm, bodies, out _));
    }

    [Theory]
    [InlineData("Width", true, false)]
    [InlineData("Breite", true, false)]
    [InlineData("HÖHE", false, true)]
    [InlineData("幅", true, false)]
    [InlineData("高さ", false, true)]
    [InlineData("Rough Width", false, false)]
    [InlineData(null, false, false)]
    public void WidthAndHeightAreKnownInEveryLanguageOfRevit(string? name, bool width, bool height) => Assert.Equal((width, height), (SizeWords.IsWidth(name), SizeWords.IsHeight(name)));

    private static SizedType Type(long id, string name, double? width, double? height, string family = "Single") => new(id, family, name, width * Mm, height * Mm);
}
