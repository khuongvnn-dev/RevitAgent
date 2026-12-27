using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>The measured rules of 350 of model_check lod: what holds, carries, hangs and passes, and which kind is asked what.</summary>
public class LodBearingTests
{
    private const double Mm = 1 / 304.8;

    private static TriMesh Block(double x0, double y0, double z0, double x1, double y1, double z1) => CheckGeometryTests.Cube(new P3(x0, y0, z0) * Mm, new P3(x1, y1, z1) * Mm);

    private static Neighbour Of(string category, TriMesh mesh, object? id = null) => new(id ?? category, category, mesh.Around!.Value, () => mesh);

    private static Neighbour Of(string category, double x0, double y0, double z0, double x1, double y1, double z1, object? id = null) => Of(category, Block(x0, y0, z0, x1, y1, z1), id);

    private static P3 P(double x, double y, double z) => new P3(x, y, z) * Mm;

    /// <summary>A member with a rectangular section, square to its line, that rises from x 0 to <paramref name="run"/>.</summary>
    private static TriMesh Rafter(double run, double rise, double width, double height)
    {
        var way = P(run, 0, rise).Unit();
        var up = new P3(-way.Z, 0, way.X);
        var (length, mesh) = (P(run, 0, rise).Length, new TriMesh());
        P3 At(int i) => (way * ((i & 1) == 0 ? 0 : length)) + (new P3(0, 1, 0) * ((i & 2) == 0 ? 0 : width * Mm)) + (up * ((i & 4) == 0 ? 0 : height * Mm));
        mesh.Add(Enumerable.Range(0, 8).Select(At), [(0, 1, 3), (0, 3, 2), (4, 5, 7), (4, 7, 6), (0, 1, 5), (0, 5, 4), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 3, 7), (1, 7, 5)]);
        return mesh;
    }

    private static (LodAnswer Start, LodAnswer End) Ends(TriMesh beam, P3 from, P3 to, params Neighbour[] near)
    {
        var (start, end) = LodBearing.Ends(beam, from, to, near, Contacts.Touch);
        return (start.Answer(Contacts.Touch), end.Answer(Contacts.Touch));
    }

    [Fact]
    public void ABeam_NeedsAContactAtBothEnds()
    {
        var beam = Block(200, 0, 2700, 5800, 200, 3000);
        var left = Of("OST_StructuralColumns", 0, 0, 0, 200, 200, 3000);
        var right = Of("OST_StructuralColumns", 5820, 0, 0, 6020, 200, 3000, 77L);
        Assert.Equal((LodAnswer.Yes, LodAnswer.No), Ends(beam, P(0, 100, 3000), P(6000, 100, 3000), left, right));

        var (_, end) = LodBearing.Ends(beam, P(0, 100, 3000), P(6000, 100, 3000), [left, right], Contacts.Touch);
        Assert.Equal((77L, 20.0), (end.By!.Id, Math.Round(end.Gap / Mm, 3))); // the gap is told
        Assert.Equal(LodAnswer.Yes, end.Answer(Contacts.SteelTouch)); // the cutback of a steel beam
        Assert.Equal((LodAnswer.Yes, LodAnswer.Yes), Ends(beam, P(0, 100, 3000), P(6000, 100, 3000), left, Of("OST_Walls", 5700, -2000, 0, 6065, 4000, 3500))); // it ends inside a wall
    }

    [Fact]
    public void WhatLiesOnABeam_DoesNotHoldIt()
    {
        var beam = Block(0, 0, 2700, 6000, 200, 3000);
        Neighbour[] onTop = [Of("OST_Walls", 0, 0, 3000, 6000, 200, 5000), Of("OST_StructuralFraming", 0, -500, 3000, 100, 700, 3200), Of("OST_StructuralFraming", 5900, -500, 3000, 6000, 700, 3200), Of("OST_Floors", 0, 0, 3000, 6000, 4000, 3200)];
        Assert.Equal((LodAnswer.No, LodAnswer.No), Ends(beam, P(0, 100, 3000), P(6000, 100, 3000), onTop));
        Assert.Equal((LodAnswer.Yes, LodAnswer.Yes), Ends(beam, P(0, 100, 3000), P(6000, 100, 3000), Of("OST_Walls", 0, 0, 0, 6000, 200, 2700))); // a ring beam on its wall
    }

    [Fact]
    public void ARafter_MayRunPastItsWallButNotPastNothing()
    {
        var rafter = Rafter(4000, 3000, 80, 200); // 5 m long
        var (from, to) = (P(0, 40, 0), P(4000, 40, 3000));
        var ridge = Of("OST_StructuralFraming", 3900, -1000, 2700, 4050, 1000, 3300);
        // The eaves reach 800 mm (in plan) past the wall plate.
        var plate = Of("OST_StructuralFraming", 800, -1000, 500, 900, 1000, 640);
        Assert.Equal((LodAnswer.Yes, LodAnswer.Yes), Ends(rafter, from, to, plate, ridge));
        Assert.Equal((LodAnswer.No, LodAnswer.Yes), Ends(rafter, from, to, ridge));

        // Purlins on the rafter lie on it, at its ends too.
        var up = new P3(-0.6, 0, 0.8);
        var top = (P(200, 0, 150) + (up * (200 * Mm))) * 304.8;
        Assert.Equal(LodAnswer.No, Ends(rafter, from, to, Of("OST_StructuralFraming", Turned(top)), ridge).Start);

        TriMesh Turned(P3 at)
        {
            var mesh = new TriMesh();
            P3 Corner(int i) => (at * Mm) + (new P3(0.8, 0, 0.6) * ((i & 1) * 60 * Mm)) + (new P3(0, 1, 0) * ((((i & 2) / 2 * 2000) - 1000) * Mm)) + (up * ((i & 4) / 4 * 60 * Mm));
            mesh.Add(Enumerable.Range(0, 8).Select(Corner), [(0, 1, 3), (0, 3, 2), (4, 5, 7), (4, 7, 6), (0, 1, 5), (0, 5, 4), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 3, 7), (1, 7, 5)]);
            return mesh;
        }
    }

    /// <summary>The box of a sloping member is far bigger than the member: a column in that box is only near.</summary>
    [Fact]
    public void ABoxThatOverlaps_IsNoContact()
    {
        var rafter = Rafter(4000, 3000, 80, 200);
        var post = Of("OST_StructuralColumns", 200, 0, 1000, 300, 80, 2500);
        Assert.True(post.Box.Overlaps(rafter.Around!.Value));
        Assert.Equal(LodAnswer.No, Ends(rafter, P(0, 40, 0), P(4000, 40, 3000), post).Start);

        // A small body in the box of a cut piece must not count as inside it, though the surface is open there.
        var part = Contacts.Slice(rafter, new P3(0.8, 0, 0.6), 0, 300 * Mm);
        Assert.True(part.Count > 0);
        var below = Contacts.Nearest(part, [Of("OST_StructuralFraming", 92, 5, 44, 95, 8, 46)]);
        Assert.InRange(below.Gap / Mm, 15, 21);
        Assert.Equal(LodAnswer.No, below.Answer(Contacts.Touch));
    }

    [Fact]
    public void AColumn_StandsOnSomethingAndCarriesSomething()
    {
        var column = Block(0, 0, 0, 300, 300, 3000);
        LodAnswer Stands(params Neighbour[] near) => LodBearing.StandsOn(column, near, Contacts.Touch).Answer(Contacts.Touch);
        LodAnswer Carries(params Neighbour[] near) => LodBearing.Carries(column, near, () => [], Contacts.Touch).Contact.Answer(Contacts.Touch);
        Assert.Equal(LodAnswer.Yes, Stands(Of("OST_Floors", -1000, -1000, -200, 5000, 5000, 0)));
        Assert.Equal(LodAnswer.No, Stands(Of("OST_Floors", -1000, -1000, -220, 5000, 5000, -20)));
        Assert.Equal(LodAnswer.No, Stands(Of("OST_Walls", 300, 0, 0, 5000, 300, 3000))); // the wall beside it
        Assert.Equal(LodAnswer.Yes, Carries(Of("OST_StructuralFraming", 300, 0, 2700, 5000, 300, 3000)));
        Assert.Equal(LodAnswer.Yes, Carries(Of("OST_Floors", -1000, -1000, 3000, 5000, 5000, 3200)));
        Assert.Equal(LodAnswer.No, Carries(Of("OST_Floors", -1000, -1000, -200, 5000, 5000, 0), Of("OST_Walls", 300, 0, 0, 5000, 300, 3000), Of("OST_StructuralFraming", 330, 0, 2700, 5000, 300, 3000)));
    }

    /// <summary>The trestles of a house: timber posts of 80 x 80 on the ceiling joists, round ducts on their tops, one of them with 50 mm of insulation.</summary>
    [Fact]
    public void APost_CarriesTheDuctThatLiesOnItsTop_AndNoneBesideIt()
    {
        var post = Block(2845, 1860, 5900, 2925, 1940, 6350);
        Neighbour[] joists = [Of("OST_StructuralFraming", 2845, 0, 5700, 2925, 6000, 5900), Of("OST_StructuralFraming", 2845, 0, 6900, 2925, 6000, 7100)];
        (Contact By, LodAnswer Answer) On(TriMesh body, double touch, params Neighbour[] runs)
        {
            var (contact, limit) = LodBearing.Carries(body, joists, () => runs, touch);
            return (contact, contact.Answer(limit));
        }

        LodAnswer Carries(params Neighbour[] runs) => On(post, Contacts.Touch, runs).Answer;
        var duct = Duct(2505, 5169.8, 1900, 6400, 50);
        Assert.Equal(LodAnswer.No, Carries());
        Assert.Equal(LodAnswer.Yes, Carries(duct));
        Assert.Same(duct, On(post, Contacts.Touch, duct).By.By);

        var low = Block(6845, 4460, 5900, 6925, 4540, 5976);
        Assert.Equal(LodAnswer.Yes, On(low, Contacts.Touch, Duct(6565, 9191, 4500, 6106, 130)).Answer); // 160 with its insulation
        var (bare, answer) = On(low, Contacts.Touch, Duct(6565, 9191, 4500, 6106, 80));
        Assert.Equal(LodAnswer.No, answer);
        Assert.InRange(bare.Gap / Mm, 49, 52); // and it is named with its distance

        Assert.Equal(LodAnswer.No, On(post, Contacts.SteelTouch, Duct(2505, 5169.8, 1900, 6410, 50)).Answer); // the gap at the end of a steel beam is none under a duct
        Assert.Equal(LodAnswer.No, Carries(Duct(2505, 5169.8, 1900, 6300, 50))); // through the post
        Assert.Equal(LodAnswer.No, Carries(Duct(2505, 5169.8, 1990, 6350, 50))); // along its side, at the height of its top
        Assert.Equal(LodAnswer.No, Carries(Of("OST_PipeCurves", 2925, 1880, 5000, 2965, 1920, 8000))); // a riser clamped to it
        Assert.Equal(LodAnswer.No, Carries(Of("OST_PipeCurves", 2865, 1880, 5000, 2905, 1920, 8000))); // and one inside it
        Assert.Equal(LodAnswer.Unknown, Carries(new Neighbour("bare", "OST_DuctCurves", duct.Box, () => new TriMesh())));
        Assert.Equal(LodAnswer.Yes, LodBearing.Carries(post, [Of("OST_StructuralFraming", 2000, 1860, 6350, 4000, 1940, 6500)], () => throw new InvalidOperationException("not needed"), Contacts.Touch).Contact.Answer(Contacts.Touch));
    }

    /// <summary>A beam at the top that cannot be measured leaves the answer open, unless a duct lies there.</summary>
    [Fact]
    public void APostUnderABeamWithoutASurface_HasNoAnswer()
    {
        var post = Block(2845, 1860, 5900, 2925, 1940, 6350);
        Neighbour beam = new("bare", "OST_StructuralFraming", new Box(P(2000, 1860, 6350), P(4000, 1940, 6500)), () => new TriMesh());
        LodAnswer Carries(params Neighbour[] runs)
        {
            var (contact, limit) = LodBearing.Carries(post, [beam], () => runs, Contacts.Touch);
            return contact.Answer(limit);
        }

        Assert.Equal(LodAnswer.Unknown, Carries());
        Assert.Equal(LodAnswer.Unknown, Carries(Duct(2505, 5169.8, 1900, 6430, 50)));
        Assert.Equal(LodAnswer.Yes, Carries(Duct(2505, 5169.8, 1900, 6400, 50)));
    }

    /// <summary>A round duct along x, its surface in flat strips as Revit gives it.</summary>
    private static Neighbour Duct(double x0, double x1, double y, double z, double radius)
    {
        const int Sides = 24;
        var points = Enumerable.Range(0, Sides).Select(i => (i + 0.5) * 2 * Math.PI / Sides).SelectMany(a => new[] { P(x0, y + (radius * Math.Cos(a)), z + (radius * Math.Sin(a))), P(x1, y + (radius * Math.Cos(a)), z + (radius * Math.Sin(a))) });
        var mesh = new TriMesh();
        mesh.Add(points, Enumerable.Range(0, Sides).SelectMany(i => (int[])[2 * i, 2 * ((i + 1) % Sides)], (_, k) => k).Chunk(2).SelectMany(s => new[] { (s[0], s[0] + 1, s[1]), (s[0] + 1, s[1] + 1, s[1]) }));
        return new Neighbour("duct", "OST_DuctCurves", mesh.Around!.Value, () => mesh);
    }

    [Fact]
    public void ASlab_IsCarriedFromBelow()
    {
        var slab = Block(0, 0, 3000, 5000, 4000, 3200);
        LodAnswer Carried(params Neighbour[] near) => LodBearing.CarriedBy(slab, false, near).Answer(Contacts.Touch);
        Assert.Equal(LodAnswer.Yes, Carried(Of("OST_Walls", 0, 0, 0, 5000, 200, 3000)));
        Assert.Equal(LodAnswer.No, Carried(Of("OST_Walls", 0, 0, 0, 5000, 200, 2990)));
        Assert.Equal(LodAnswer.No, Carried(Of("OST_Walls", 0, 0, 3200, 5000, 200, 6000), Of("OST_Furniture", 0, 0, 2000, 500, 500, 3000)));
        Assert.Equal(LodAnswer.Unknown, Carried(new Neighbour("curtain wall", "OST_Walls", new Box(P(0, 0, 0), P(5000, 200, 3000)), () => new TriMesh()))); // no surface to measure
    }

    [Fact]
    public void ACeiling_IsNotHeldByTheWallsAroundIt()
    {
        var ceiling = Block(0, 0, 2600, 4000, 3000, 2612);
        LodAnswer Hangs(params Neighbour[] near) => LodBearing.HungFrom(ceiling, near, n => Equals(n.Id, "hanger")).Answer(Contacts.Touch);
        Assert.Equal(LodAnswer.No, Hangs(Of("OST_Walls", -200, 0, 0, 0, 3000, 3000), Of("OST_Floors", 0, 0, 3000, 4000, 3000, 3200)));
        Assert.Equal(LodAnswer.Yes, Hangs(Of("OST_StructuralFraming", 0, 1000, 2612, 4000, 1050, 2662)));
        Assert.Equal(LodAnswer.Yes, Hangs(Of("OST_SpecialityEquipment", 1000, 1000, 2605, 1010, 1010, 3000, "hanger")));
        Assert.Equal(LodAnswer.Yes, Hangs(Of("OST_Floors", 0, 0, 2612, 4000, 3000, 2800))); // boards right under the slab
    }

    [Fact]
    public void Furniture_StandsOrHangsButDoesNotFloat()
    {
        var floor = Of("OST_Floors", 0, 0, -200, 5000, 4000, 0);
        var wall = Of("OST_Walls", 0, -200, -200, 5000, 0, 3000);
        LodAnswer Held(TriMesh body, params Neighbour[] near) => LodBearing.StandsOrHangs(body, near, Around(near)).Answer(Contacts.Touch);
        Assert.Equal(LodAnswer.Yes, Held(Block(100, 500, 0, 700, 1100, 800), floor, wall));
        Assert.Equal(LodAnswer.No, Held(Block(100, 10, 20, 700, 610, 870), floor, wall)); // 20 mm above the floor, 10 mm off the wall
        Assert.Equal(LodAnswer.No, Held(Block(100, 10, 20, 700, 610, 870), floor, wall, Of("OST_Furniture", 700, 10, 0, 1300, 610, 870))); // the cupboard beside it does not hold it
        Assert.Equal(LodAnswer.Yes, Held(Block(100, 0, 20, 700, 600, 870), floor, wall)); // fixed to the wall
        Assert.Equal(LodAnswer.Yes, Held(Block(100, 0, 1400, 700, 350, 2100), floor, wall)); // a wall cupboard
        Assert.Equal(LodAnswer.No, Held(Block(100, 50, 1400, 700, 400, 2100), floor, wall));
        Assert.Equal(LodAnswer.Yes, Held(Block(300, 700, 800, 400, 800, 1200), floor, Of("OST_Furniture", 100, 500, 0, 700, 1100, 800))); // a lamp on a table
    }

    private static Func<Neighbour, IReadOnlyCollection<Neighbour>> Around(Neighbour[] all) => n => all.Where(x => x != n).ToList();

    /// <summary>Two things that float side by side do not hold each other, whatever kind they are; a row that ends at a wall does.</summary>
    [Theory]
    [InlineData("OST_SpecialityEquipment")]
    [InlineData("OST_FoodServiceEquipment")]
    [InlineData("OST_MedicalEquipment")]
    [InlineData("OST_Casework")]
    public void ThingsThatFloatTogether_AreNotHeld(string category)
    {
        var floor = Of("OST_Floors", 0, 0, -200, 9000, 4000, 0);
        var wall = Of("OST_Walls", 1900, 0, 0, 2100, 4000, 3000);
        Contact Held(TriMesh body, params Neighbour[] near) => LodBearing.StandsOrHangs(body, near, Around(near));
        var (fridge, oven) = (Block(100, 100, 60, 700, 700, 1800), Of(category, 700, 100, 60, 1300, 700, 900));
        Assert.Equal(LodAnswer.No, Held(fridge, floor, oven).Answer(Contacts.Touch));

        var (high, beside) = (Block(100, 100, 1400, 700, 700, 1800), Of(category, 700, 100, 1400, 1300, 700, 1800, 5L)); // far above the floor
        var pair = Held(high, floor, beside);
        Assert.Equal((LodAnswer.No, 5L), (pair.Answer(Contacts.Touch), pair.OnlyTouches!.Id));
        Assert.Equal(LodAnswer.Yes, Held(high, floor, beside, Of(category, 1300, 100, 1400, 1900, 700, 1800), wall).Answer(Contacts.Touch)); // the third one hangs on the wall
        Assert.Equal(LodAnswer.Yes, Held(Block(200, 200, 900, 400, 400, 1200), floor, Of(category, 100, 100, 0, 700, 700, 900)).Answer(Contacts.Touch)); // on one that stands
        Assert.Equal(LodAnswer.No, Held(Block(800, 200, 900, 1000, 400, 1200), floor, oven).Answer(Contacts.Touch)); // on one that floats
    }

    /// <summary>What touches wins over a floor that is only near: a grate on the walls of its shaft, a gate leaf on its post.</summary>
    [Fact]
    public void AFloorBesideAThing_IsNotWhatItFloatsAbove()
    {
        var grate = Block(0, 0, -110, 1400, 600, -20);
        var paving = Of("OST_Floors", -3000, -2000, -200, -60, 2000, -30); // 60 mm beside it
        var shaft = Of("OST_Walls", 0, -100, -1500, 1400, 40, -110);
        Contact Held(TriMesh body, params Neighbour[] near) => LodBearing.StandsOrHangs(body, near, Around(near));
        Assert.Equal(("OST_Walls", LodAnswer.Yes), (Held(grate, paving, shaft).By!.Category, Held(grate, paving, shaft).Answer(Contacts.Touch)));
        Assert.Equal(LodAnswer.No, Held(grate, paving).Answer(Contacts.Touch));

        var (leaf, ground) = (Block(0, 0, 60, 1000, 40, 1000), Of("OST_Floors", -2000, -2000, -200, 3000, 2000, 0));
        Assert.Equal(LodAnswer.Yes, Held(leaf, ground, Of("OST_Site", -100, 0, 0, 0, 100, 1200)).Answer(Contacts.Touch));
        var floats = Held(leaf, ground);
        Assert.Equal((LodAnswer.No, 60.0), (floats.Answer(Contacts.Touch), Math.Round(floats.Gap / Mm, 3)));
        Assert.Equal(LodAnswer.Unknown, Held(leaf, ground, new Neighbour("curtain", "OST_Walls", new Box(P(-100, 0, 0), P(0, 100, 1200)), () => new TriMesh())).Answer(Contacts.Touch));
    }

    /// <summary>A house of 10 x 8 m with walls of 300 mm and eaves around it.</summary>
    [Fact]
    public void OnlyWhatStandsInsideTheHouse_NeedsARoom()
    {
        static PlanWall Wall(double x0, double y0, double x1, double y1, double low = 0, double high = 2700) => new(P(x0, y0, 0), P(x1, y1, 0), low * Mm, high * Mm, 150 * Mm);
        PlanWall[] house = [Wall(0, 0, 10000, 0), Wall(10000, 0, 10000, 8000), Wall(10000, 8000, 0, 8000), Wall(0, 8000, 0, 0)];
        var flat = Block(-800, -800, 2700, 10800, 8800, 2900);
        bool Inside(double x, double y, double z, IEnumerable<PlanWall> walls) => LodPlaces.IsInside(P(x, y, z), walls, [flat]);
        Assert.True(Inside(5000, 4000, 800, house)); // furniture where somebody forgot the room
        Assert.True(Inside(200, 200, 800, house)); // in a corner
        Assert.False(Inside(5000, -200, 1500, house)); // a shutter on the facade, a downpipe
        Assert.False(Inside(-200, -200, 1500, house)); // at the outer corner
        Assert.False(Inside(5000, 100, 1500, house)); // in an opening of the wall
        PlanWall[] angled = [.. house, Wall(10000, 0, 10000, -6000), Wall(10000, -6000, 14000, -6000)];
        Assert.False(Inside(9700, -300, 1500, angled)); // where two wings meet
        PlanWall[] shaft = [.. house, Wall(3000, 0, 3000, -900, -2500, -110), Wall(3000, -900, 4500, -900, -2500, -110), Wall(4500, -900, 4500, 0, -2500, -110)];
        Assert.False(LodPlaces.IsInside(P(3750, -450, -30), [.. shaft.Select(w => new PlanWall(w.From, w.To, -2500 * Mm, w.High, w.Half))], [flat])); // the grate on a light well
        Assert.False(LodPlaces.IsInside(P(5000, 4000, 800), [], [flat])); // a carport on posts
    }

    /// <summary>Under a pitched roof that comes down to the floor the slopes close two sides, and the gables the others.</summary>
    [Fact]
    public void AnAttic_IsClosedByItsRoof()
    {
        var roof = new TriMesh();
        roof.Add([P(-500, -500, -400), P(10500, -500, -400), P(10500, 4000, 4000), P(-500, 4000, 4000), P(10500, 8500, -400), P(-500, 8500, -400)], [(0, 1, 2), (0, 2, 3), (3, 2, 4), (3, 4, 5)]);
        PlanWall[] gables = [new(P(0, 0, 0), P(0, 8000, 0), 0, 4000 * Mm, 0.5), new(P(10000, 0, 0), P(10000, 8000, 0), 0, 4000 * Mm, 0.5)];
        Assert.True(LodPlaces.IsInside(P(5000, 4000, 800), gables, [roof]));
        Assert.False(LodPlaces.IsInside(P(5000, 4000, 800), gables, []));
    }

    [Fact]
    public void AStair_NeedsFloorsAnOpeningAndRailings()
    {
        // Ten treads of 270 x 180, one metre wide, along x.
        var stair = LodStairsMesh(10, 270, 180, 1000);
        P3[] path = [P(0, 500, 0), P(2700, 500, 0)];
        var (ground, first) = (Of("OST_Floors", -2000, -1000, -200, 6000, 3000, 0), Of("OST_Floors", 2700, -1000, 1700, 6000, 3000, 1980));
        var (foot, head) = LodStairs.Ends(stair, 180 * Mm, [ground, first]);
        Assert.Equal((LodAnswer.Yes, LodAnswer.Yes), (foot.Answer(Contacts.Touch), head.Answer(Contacts.Touch)));
        Assert.Equal(LodAnswer.No, LodStairs.Ends(stair, 180 * Mm, [ground, Of("OST_Floors", 2750, -1000, 1700, 6000, 3000, 1980)]).Head.Answer(Contacts.Touch));

        Assert.Empty(LodStairs.Blocking(stair, path, [ground, first, Of("OST_Floors", -2000, -1000, 4000, 6000, 3000, 4200)], out var isMeasured));
        Assert.True(isMeasured);
        var closed = Assert.Single(LodStairs.Blocking(stair, path, [Of("OST_Floors", -2000, -1000, 2700, 6000, 3000, 2900, 5L)], out _));
        Assert.Equal(5L, closed.Slab.Id);
        Assert.InRange(closed.Free / Mm, 800, 1100); // above the last tread

        LodAnswer Rail(params Neighbour[] near) =>
            LodStairs.Railing(stair, path, 1000 * Mm, 0, near.Where(n => n.Category == "OST_Walls").ToList(), near.Where(n => n.Category == "OST_StairsRailing").ToList(), out _);
        var (wallLeft, wallRight) = (Of("OST_Walls", -1000, -300, 0, 4000, 0, 4000), Of("OST_Walls", -1000, 1000, 0, 4000, 1300, 4000));
        var rail = Of("OST_StairsRailing", 0, 950, 0, 2700, 1000, 2900);
        Assert.Equal(LodAnswer.NotForThis, Rail(wallLeft, wallRight));
        Assert.Equal(LodAnswer.No, Rail(wallLeft));
        Assert.Equal(LodAnswer.Yes, Rail(wallLeft, rail));
        Assert.Equal(LodAnswer.No, Rail(rail)); // the other side is open
        Assert.Equal(LodAnswer.Unknown, LodStairs.Railing(stair, path, 0, 0, [], [], out _)); // a sketched run has no width
    }

    /// <summary>
    /// The upper stair of a house: 17 risers in 3 m, 16 treads of 270, its own railings 0.4 mm inside both edges. The place that was called open is
    /// the one that has to be named when that railing is away.
    /// </summary>
    [Fact]
    public void AStairWithItsOwnRailings_IsClosed_AndOpenWhereOneIsAway()
    {
        const double Rise = 3000.0 / 17;
        var stair = LodStairsMesh(16, 270, Rise, 1000).Moved(P(7600, 4635, 0));
        P3[] path = [P(7600, 5135, 0), P(11920, 5135, 0)];
        Neighbour Balusters(double y) => Together("OST_StairsRailing", Enumerable.Range(0, 32).Select(i => Block(7657 + (i * 135), y, ((i / 2) + 1) * Rise, 7677 + (i * 135), y + 20, (((i / 2) + 1) * Rise) + 850)));
        Neighbour TopRail(double y) => Together("OST_RailingTopRail", Enumerable.Range(0, 16).Select(i => Block(7600 + (i * 270), y, ((i + 1) * Rise) + 850, 7870 + (i * 270), y + 50, ((i + 1) * Rise) + 900)));
        (LodAnswer Answer, P3 At) Rail(params Neighbour[] rails) => (LodStairs.Railing(stair, path, 1000 * Mm, 0, [], rails, out var at), at);

        Assert.Equal(["OST_RailingHandRail", "OST_RailingTopRail", "OST_StairsRailing"], LodStairs.Rails.Order()); // what the Bridge reads for it, though no other check counts them as bodies
        var (right, left) = (Balusters(4663), Balusters(5587));
        Assert.Equal(LodAnswer.Yes, Rail(right, left).Answer);
        Assert.Equal(LodAnswer.Yes, Rail(TopRail(4648), TopRail(5572)).Answer); // one without balusters
        foreach (var rails in new Neighbour[][] { [], [left], [left, Balusters(4300)] })
        {
            var (answer, at) = Rail(rails);
            Assert.Equal(LodAnswer.No, answer);
            Assert.Equal((8896, 4635, 982.4), (Math.Round(at.X / Mm), Math.Round(at.Y / Mm), Math.Round(at.Z / Mm, 1)));
        }

        Assert.Equal(LodAnswer.No, Rail(right).Answer); // the other side
    }

    private static Neighbour Together(string category, IEnumerable<TriMesh> parts)
    {
        var mesh = new TriMesh();
        foreach (var part in parts)
        {
            mesh.Add(part.Points, Enumerable.Range(0, part.Count).Select(part.Corners).ToList());
        }

        return new Neighbour(category, category, mesh.Around!.Value, () => mesh);
    }

    /// <summary>A line that meets no tread, or a slab or wall without a surface, must not read as "nothing is in the way" or "nothing is there".</summary>
    [Fact]
    public void AStairThatWasNotMeasured_HasNoAnswer()
    {
        var stair = LodStairsMesh(10, 270, 180, 1000);
        P3[] path = [P(0, 500, 0), P(2700, 500, 0)];
        P3[] beside = [P(0, 5000, 0), P(2700, 5000, 0)];
        Neighbour Bare(string category, double z0, double z1) => new("bare", category, new Box(P(-1000, -300, z0), P(4000, 0, z1)), () => new TriMesh());
        Assert.Empty(LodStairs.Blocking(stair, beside, [], out var isMeasured));
        Assert.False(isMeasured);
        Assert.Empty(LodStairs.Blocking(stair, path, [new("glass", "OST_Roofs", new Box(P(-1000, 0, 2500), P(4000, 1000, 2600)), () => new TriMesh())], out isMeasured));
        Assert.False(isMeasured);
        Assert.Empty(LodStairs.Blocking(stair, [], [], out isMeasured));
        Assert.False(isMeasured);

        Assert.Equal(LodAnswer.Unknown, LodStairs.Railing(stair, beside, 1000 * Mm, 0, [], [], out _));
        var right = Of("OST_Walls", -1000, 1000, 0, 4000, 1300, 4000);
        Assert.Equal(LodAnswer.No, LodStairs.Railing(stair, path, 1000 * Mm, 0, [right], [], out _));
        Assert.Equal(LodAnswer.Unknown, LodStairs.Railing(stair, path, 1000 * Mm, 0, [right, Bare("OST_Walls", 0, 4000)], [], out _)); // a curtain wall
    }

    private static TriMesh LodStairsMesh(int treads, double going, double rise, double width)
    {
        var mesh = new TriMesh();
        for (var i = 0; i < treads; i++)
        {
            var step = Block(i * going, 0, i * rise, (i + 1) * going, width, (i + 1) * rise);
            mesh.Add(step.Points, Enumerable.Range(0, step.Count).Select(step.Corners));
        }

        return mesh;
    }

    [Theory]
    [InlineData("OST_StructuralFraming", "Beam", "ends_bear,openings,dowels,steel_connections,clash_free")]
    [InlineData("OST_StructuralColumns", "Column", "stands_on,carries,dowels,steel_connections,clash_free")]
    [InlineData("OST_Ceilings", "Compound Ceiling", "suspension,openings,clash_free")]
    [InlineData("OST_Furniture", "Chair", "supported,clash_free,in_room")]
    [InlineData("OST_LightingFixtures", "Downlight", "supported,service_connector,circuit,clash_free")]
    [InlineData("OST_SpecialityEquipment", "Trapeze Hanger", "holds_run,hangs_on,clash_free")]
    [InlineData("OST_PipeAccessory", "Giá treo ống", "holds_run,hangs_on,clash_free")]
    [InlineData("OST_SpecialityEquipment", "スリーブ", "sleeve_fits,clash_free")]
    [InlineData("OST_SpecialityEquipment", "Shelving", "supported,clash_free,in_room")]
    [InlineData("OST_PipeCurves", "Pipe", "run_support,clash_free")]
    [InlineData("OST_FlexDuctCurves", "Flex", "run_support,clash_free")]
    [InlineData("OST_DuctFitting", "Elbow", "clash_free")]
    [InlineData("OST_Doors", "Door", "clash_free")]
    [InlineData("OST_Planting", "Shrub", "")]
    public void EachKind_IsAskedItsRules(string category, string family, string rules) =>
        Assert.Equal(rules, string.Join(",", LodQuestions.Of(category, family, null, hasEnds: false, isHosted: false)));

    [Fact]
    public void AValveNamedLikeAHanger_StaysAPartOfItsRun() => Assert.Equal(["clash_free"], LodQuestions.Of("OST_PipeAccessory", "Hanger Valve", null, hasEnds: true, isHosted: false));

    [Fact]
    public void ALooseGenericModel_IsNotDefined_ATrimOnAWallIs()
    {
        Assert.True(LodQuestions.IsUndefined("OST_GenericModel", LodQuestions.Of("OST_GenericModel", "Box", null, false, isHosted: false)));
        Assert.Equal(["supported", "clash_free"], LodQuestions.Of("OST_GenericModel", "Trim", null, false, isHosted: true));
        Assert.False(LodQuestions.IsUndefined("OST_PipeCurves", []));
    }

    [Fact]
    public void EveryRuleThatIsAsked_IsInTheTable()
    {
        var ids = typeof(LodQuestions).GetFields().Where(f => f.IsLiteral && f.Name != nameof(LodQuestions.Undefined)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(21, ids.Count);
        Assert.All(ids, id => Assert.Contains("LOD 350", Assert.Single(LodRules.Table, r => r.Id == id && r.Level == 350).Missing, StringComparison.Ordinal));
    }

    private static LodFacts Thing(params (string Rule, LodAnswer Answer)[] answers)
    {
        var facts = new LodFacts { Family = "Oak", Type = "80 x 200", HasMaterial = true, HasLevelOrHost = true };
        foreach (var (rule, answer) in answers)
        {
            facts.Measured[rule] = answer;
        }

        return facts;
    }

    [Fact]
    public void Lod350_NeedsEveryAskedRuleMeasured()
    {
        Assert.Equal(350, LodRules.Grade(Thing((LodQuestions.EndsBear, LodAnswer.Yes), (LodQuestions.Dowels, LodAnswer.NotForThis))).Level);
        var concrete = LodRules.Grade(Thing((LodQuestions.EndsBear, LodAnswer.Yes), (LodQuestions.Dowels, LodAnswer.No)));
        Assert.Equal((300, "dowels", false), (concrete.Level, Assert.Single(concrete.Missing).Id, concrete.NoHigherRule));
        var late = LodRules.Grade(Thing((LodQuestions.EndsBear, LodAnswer.Yes), (LodQuestions.Openings, LodAnswer.Unknown)));
        Assert.Equal((300, "openings"), (late.Level, Assert.Single(late.Unknown).Id));
        Assert.Equal((300, true), (LodRules.Grade(Thing((LodQuestions.Openings, LodAnswer.NotForThis))).Level, LodRules.Grade(Thing()).NoHigherRule));
    }

    [Fact]
    public void AKindWithout350_NeverPasses()
    {
        var tree = Thing((LodQuestions.Supported, LodAnswer.Yes));
        tree.Has350Undefined = true;
        var grade = LodRules.Grade(tree);
        Assert.Equal((300, true, false), (grade.Level, grade.IsUndefined, grade.NoHigherRule));
    }

    /// <summary>An RPC tree has no solid and names no material to Revit: the rule can say nothing about it, and it still gets no 350.</summary>
    [Fact]
    public void RenderContent_IsNotAskedForAMaterial()
    {
        var tree = new LodFacts { Family = "RPC Tree", Type = "Beech", HasLevelOrHost = true, Has350Undefined = true };
        Assert.Equal((200, "material"), (LodRules.Grade(tree).Level, Assert.Single(LodRules.Grade(tree).Missing).Id)); // one with a body and no material
        tree.CarriesItsOwnLook = true;
        var grade = LodRules.Grade(tree);
        Assert.Equal((300, true), (grade.Level, grade.IsUndefined));
        Assert.Empty(grade.Missing);
    }

    [Theory]
    [InlineData("Concrete", null, "C30/37", "Wood", "concrete")]
    [InlineData("Wood", "Wood", "Beam finish", "Concrete", "other")] // a rafter drawn with a family for concrete
    [InlineData("Metal", null, "Paint", null, "steel")]
    [InlineData(null, "Metal", null, "Concrete", "steel")]
    [InlineData("", null, null, "Concrete", "concrete")]
    [InlineData(null, null, null, "Steel", "steel")]
    [InlineData(null, null, null, "Other", null)]
    // A material that a script made has no class: its name decides, still before the family.
    [InlineData("Unassigned", null, "Gỗ thông xẻ", "Concrete", "other")]
    [InlineData("", null, "Kiefernholz sägerau", "Concrete", "other")]
    [InlineData("Generic", "Generic", "Softwood, Lumber", "Concrete", "other")]
    [InlineData("Unassigned", null, "Glulam GL24h", "Steel", "other")]
    [InlineData("Unassigned", null, "木材", "Concrete", "other")]
    [InlineData("Unassigned", null, "Stahl S235", "Concrete", "steel")]
    [InlineData("Unassigned", null, "Bê tông cốt thép C25/30", "Wood", "concrete")]
    [InlineData("Unassigned", null, "Stahlbeton C30/37", "Steel", "concrete")]
    [InlineData("Unassigned", null, "Concrete, board formed (wood)", "Concrete", "concrete")]
    [InlineData("Unassigned", null, "Cloak grey", "Concrete", "concrete")] // no word in it: the family is all there is
    public void TheMaterialDecidesBeforeTheFamily(string? materialClass, string? asset, string? name, string? behaves, string? expected) =>
        Assert.Equal(expected, LodMaterials.Of(name == null && materialClass == null && asset == null ? null : OuterFaces.IsConcrete(materialClass, asset, name), materialClass, asset, name, behaves));

    /// <summary>A lintel that lies wholly inside its wall touches none of its faces, and the wall still holds both ends.</summary>
    [Fact]
    public void ALintelInsideAWall_IsHeldByIt()
    {
        var lintel = Block(1000, 100, 2400, 2300, 250, 2600);
        Assert.Equal((LodAnswer.Yes, LodAnswer.Yes), Ends(lintel, P(1000, 175, 2600), P(2300, 175, 2600), Of("OST_Walls", 0, 0, 0, 6000, 350, 3000)));
    }

    [Fact]
    public void AnUnknownContact_SaysWhy()
    {
        var slab = Block(0, 0, 3000, 5000, 4000, 3200);
        var bare = LodBearing.CarriedBy(slab, false, [new Neighbour(42L, "OST_Walls", new Box(P(0, 0, 0), P(5000, 200, 3000)), () => new TriMesh())]);
        Assert.StartsWith("42 beside it has no surface", bare.WhyUnclear, StringComparison.Ordinal);
        slab.IsPartial = true;
        Assert.StartsWith("its own body could not", LodBearing.CarriedBy(slab, false, []).WhyUnclear, StringComparison.Ordinal);

        var told = new CheckResult(CheckVocabulary.Penetrations);
        told.NotChecked("Revit cannot mesh its solid", 7L);
        Assert.Equal(("Revit cannot mesh its solid", null), (told.WhyNotChecked(7L), told.WhyNotChecked(8L)));
        Assert.All(LodRules.Table, r => Assert.NotEmpty(LodRules.WhyNotMeasured(r.Id)));
    }

    /// <summary>A beam of 6 m from a column at its start; its other end is free.</summary>
    [Theory]
    [InlineData(30, 5970, 100, true, false)] // reinforcement inside
    [InlineData(30, 6300, 100, false, false)] // it sticks out of the free end: that leaves the box of the beam, and ties nothing
    [InlineData(-300, 5970, 100, true, true)] // into the column
    [InlineData(-30, 5970, 100, true, false)] // only 30 mm into it
    [InlineData(-300, 6300, 100, false, true)] // tied at one end, in the air at the other
    [InlineData(30, 5970, 360, false, false)] // the set stands 60 mm beside the beam
    [InlineData(-700, -350, 100, false, false)] // wholly in and behind the column
    public void ABar_TiesTwoThingsOnlyWhenItLiesInBoth(double from, double to, double y, bool lies, bool ties)
    {
        var beam = Block(0, 0, 2700, 6000, 300, 3000);
        var course = LodBars.Follow([P(from, y, 2750), P(to, y, 2750)], beam, [Of("OST_StructuralColumns", -400, 0, 0, 0, 300, 3000)]);
        Assert.Equal((lies, ties), (course.Lies, course.Ties));
        Assert.Equal(to - from, (course.Inside + course.InAir + course.Into.Values.Sum()) / Mm, 3); // nothing of it is lost
    }

    [Fact]
    public void ABarIsFollowedAlongItsBends_AndIntoMasonryToo()
    {
        var beam = Block(0, 0, 2700, 6000, 300, 3000);
        var wall = Of("OST_Walls", 0, 0, 0, 6000, 300, 2700); // of brick: an anchor in it ties the beam as well
        P3[] anchor = [P(100, 40, 2960), P(100, 40, 2400), P(300, 40, 2400)];
        var course = LodBars.Follow(anchor, beam, [wall]);
        Assert.True(course.Ties && course.Lies);
        Assert.Equal((260.0, 500.0), (Math.Round(course.Inside / Mm, 3), Math.Round(course.Into[wall] / Mm, 3)));

        var air = LodBars.Follow(anchor, beam, []);
        Assert.False(air.Ties || air.Lies);
        Assert.Equal(2700 - 150, air.AirAt.Z / Mm, 3); // the middle of the first piece that is in nothing

        var bare = LodBars.Follow(anchor, beam, [new Neighbour(9L, "OST_Walls", wall.Box, () => new TriMesh())]);
        Assert.Equal((false, 9L), (bare.Ties, bare.Unclear)); // the wall has no surface: not known
        Assert.Empty(LodBars.Follow(anchor, new TriMesh(), [wall]).Into);
    }

    /// <summary>
    /// A bent bar carries over its bends whether it is inside, so that is not asked again for each piece. Against asking for every point of a wave that
    /// goes in and out of a slab with holes, also where a bend lies exactly in a face.
    /// </summary>
    [Fact]
    public void ABentBar_IsFollowedAsIfEveryPieceWasAsked()
    {
        var slab = new TriMesh();
        foreach (var part in new[] { Block(0, 0, 0, 900, 1000, 200), Block(1300, 0, 0, 3000, 1000, 200) })
        {
            slab.Add(part.Points, Enumerable.Range(0, part.Count).Select(part.Corners));
        }

        var random = new Random(5);
        for (var round = 0; round < 50; round++)
        {
            double[] heights = [-60, 0, 40, 100, 160, 200, 260];
            var bar = Enumerable.Range(0, 30).Select(i => P(-100 + (i * 110), 300 + random.Next(400), heights[random.Next(heights.Length)])).ToList();
            double Asked(P3 a, P3 b) => Enumerable.Range(0, 400).Count(k => slab.Contains(a + ((b - a) * ((k + 0.5) / 400)))) / 400.0 * a.DistanceTo(b);
            var expected = Enumerable.Range(1, bar.Count - 1).Sum(i => Asked(bar[i - 1], bar[i]));
            var course = LodBars.Follow(bar, slab, []);
            Assert.InRange((course.Inside - expected) / Mm, -12, 12);
        }
    }

    /// <summary>The box of a sloping member holds bars that are nowhere near it.</summary>
    [Fact]
    public void ABarInTheBoxOfASlopingMember_IsNotInIt()
    {
        var rafter = Rafter(4000, 3000, 80, 200);
        Assert.True(rafter.Around!.Value.Contains(P(400, 40, 2000)));
        var beside = LodBars.Follow([P(200, 40, 1500), P(800, 40, 2100)], rafter, []);
        Assert.Equal((0.0, false), (beside.Inside, beside.Lies));
        var along = LodBars.Follow([P(200 - 60, 40, 150 + 80), P(1800 - 60, 40, 1350 + 80)], rafter, []);
        Assert.Equal((2000.0, true), (Math.Round(along.Inside / Mm, 3), along.Lies));
    }

    /// <summary>A flexible duct has no straight body, so no way through a wall is found for it. That must not read as "nothing goes through".</summary>
    [Fact]
    public void ARunThatWasNotFollowed_LeavesItsHostOpen()
    {
        var wall = Block(0, 0, 0, 5000, 200, 3000);
        Assert.StartsWith("run 7 touches it or goes through it", LodOpenings.NotFollowed(wall, [Of("OST_FlexDuctCurves", 1000, -500, 2000, 1160, 700, 2160, 7L)]), StringComparison.Ordinal);
        Assert.Null(LodOpenings.NotFollowed(wall, []));
        Assert.Null(LodOpenings.NotFollowed(wall, [Of("OST_FlexDuctCurves", 1000, 250, 2000, 1160, 700, 2160, 7L)])); // it ends before the wall
        var holed = new TriMesh();
        foreach (var part in new[] { Block(0, 0, 0, 900, 200, 3000), Block(1300, 0, 0, 5000, 200, 3000), Block(900, 0, 0, 1300, 200, 1900), Block(900, 0, 2300, 1300, 200, 3000) })
        {
            holed.Add(part.Points, Enumerable.Range(0, part.Count).Select(part.Corners));
        }

        Assert.Null(LodOpenings.NotFollowed(holed, [Of("OST_FlexDuctCurves", 1000, -500, 2000, 1160, 700, 2160, 7L)])); // through a hole, free of its edge
        Assert.Contains("has no surface", LodOpenings.NotFollowed(wall, [new Neighbour(8L, "OST_FlexDuctCurves", new Box(P(0, 0, 0), P(100, 100, 100)), () => new TriMesh())]), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyOneBoard_CanBeTheFirst()
    {
        LodAnswer Of(bool isFed, bool feeds, params long[] others) => LodSupply.Circuit(isFed, feeds, false, isFed, others, [], out _);
        Assert.Equal(LodAnswer.Yes, Of(isFed: false, feeds: true)); // the main board of a house
        Assert.Equal(LodAnswer.Yes, Of(isFed: true, feeds: true, 5L)); // a sub-board on a circuit of the main one
        Assert.Equal(LodAnswer.Unknown, Of(isFed: false, feeds: true, 5L)); // two boards, and no circuit from one to the other
        Assert.Equal(LodAnswer.No, Of(isFed: false, feeds: false));
        LodSupply.Circuit(false, true, false, false, [5L], [], out var why);
        Assert.Contains("board 5", why, StringComparison.Ordinal);
        LodSupply.Circuit(false, false, false, true, [], [], out why);
        Assert.Equal("its circuit has no panel", why);
        Assert.Equal(LodAnswer.Yes, LodSupply.Circuit(false, false, isSwitched: true, false, [], [], out _));
    }

    [Fact]
    public void ARule_StopsAtItsShareOfTheTime()
    {
        var now = 0.0;
        var clock = new RuleClock(new CheckClock(100, () => now));
        LodAnswer? Take(string rule, double seconds) => clock.Measure(rule, () => { now += seconds; return LodAnswer.Yes; });
        Assert.Equal(LodAnswer.Yes, Take("openings", 39));
        Assert.Equal(LodAnswer.Yes, Take("openings", 3)); // what has begun ends
        Assert.Null(Take("openings", 1));
        Assert.Equal(LodAnswer.Yes, Take("carried", 1));
        Assert.Equal(42, clock.Used["openings"], 9);
        now = 91;
        Assert.Null(Take("supported", 1)); // the rest is for the rules that cost nothing
    }
}
