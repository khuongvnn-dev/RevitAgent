namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What carries what, for the rules of 350 of model_check lod. Each method gets the measured body and its neighbours and gives the contact
    /// that decides; the direction counts, because a wall that stands on a beam does not carry it. Lengths are feet.
    /// </summary>
    internal static class LodBearing
    {
        /// <summary>An end of a beam is at least this long: a seat on a wall or a beam does not reach farther.</summary>
        public const double EndZone = 300 / 304.8;

        /// <summary>Furniture that ends this little above the floor was meant to stand on it.</summary>
        public const double Floating = Contacts.Look;

        private const double Foot = 10 / 304.8;

        private static readonly P3 Up = new P3(0, 0, 1);

        private static readonly HashSet<string> Beside = new HashSet<string>
        {
            "OST_Walls", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralFoundation", "OST_StructuralTruss",
        };

        private static readonly HashSet<string> Below = new HashSet<string>
        {
            "OST_Walls", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralFoundation", "OST_StructuralTruss", "OST_Floors", "OST_Toposolid", "OST_Topography", "OST_Stairs", "OST_StructConnections",
        };

        private static readonly HashSet<string> Loads = new HashSet<string>
        {
            "OST_Walls", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralTruss", "OST_Floors", "OST_Roofs", "OST_Stairs",
        };

        private static readonly HashSet<string> Ground = new HashSet<string> { "OST_Floors", "OST_StructuralFoundation", "OST_Toposolid", "OST_Topography", "OST_Stairs", "OST_Ramps", "OST_Roofs" };

        /// <summary>What can be moved: it holds something only when it is held itself.</summary>
        private static readonly HashSet<string> Loose = new HashSet<string>
        {
            "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_FoodServiceEquipment", "OST_MedicalEquipment",
        };

        /// <summary>
        /// The contacts that hold the start and the end of a beam or rafter. An end is held by what it touches there, except by what only lies on
        /// top of it. An end that runs past its support (eaves, a balcony) is held by what is under the outer third of the member.
        /// </summary>
        public static (Contact Start, Contact End) Ends(TriMesh beam, P3 from, P3 to, IReadOnlyCollection<Neighbour> near, double touch)
        {
            var way = (to - from).Unit();
            var up = Upward(way);
            var (low, high) = Contacts.Extent(beam, way);
            var (under, over) = up is { } u ? Contacts.Extent(beam, u) : (0, 0);
            var length = high - low;
            var zone = Math.Min(Math.Max(EndZone, over - under), length / 3);
            var holders = near.Where(n => Beside.Contains(n.Category) || (n.Category == "OST_Floors" && n.Box.Max.Z <= (beam.Around?.Min.Z ?? 0) + touch)).ToList();
            var beside = holders.Where(n => !(up is { } v && Contacts.Extent(n.Mesh, v).Low >= over - touch)).ToList();
            var below = holders.Where(n => up is { } v && Contacts.Extent(n.Mesh, v) is var (l, h) && l < under - touch && (h <= under + ((over - under) / 2) || n.Category == "OST_Walls")).ToList();

            Contact At(double a, double b, double outerA, double outerB)
            {
                var end = Contacts.Nearest(Contacts.Slice(beam, way, a, b), beside, touch);
                if (end.Gap <= touch)
                {
                    return end;
                }

                var outer = Contacts.Nearest(Contacts.Slice(beam, way, outerA, outerB), below, touch);
                return outer.Gap <= touch ? outer : end;
            }

            return (At(low, low + zone, low, low + (length / 3)), At(high - zone, high, high - (length / 3), high));
        }

        /// <summary>What a column stands on: it touches its foot and goes on below it. A slab around the shaft does not count.</summary>
        public static Contact StandsOn(TriMesh column, IEnumerable<Neighbour> near, double touch)
        {
            var (low, _) = Contacts.Extent(column, Up);
            return Contacts.Nearest(Contacts.Slice(column, Up, low, low + Foot), near.Where(n => Below.Contains(n.Category) && n.Box.Min.Z < low - touch), touch);
        }

        /// <summary>
        /// What a column or a foundation carries: a part of the structure that touches its upper half and does not begin as low as itself, or else a
        /// pipe, duct, tray or conduit that lies on its top. A run that only passes beside it, stands there or is clamped to its side is not carried.
        /// </summary>
        /// <param name="runs">Read only when no part of the structure is carried.</param>
        /// <param name="touch">For the structure; a run has to lie on it, whatever the material.</param>
        /// <returns>The contact, and how near it has to be.</returns>
        public static (Contact Contact, double Touch) Carries(TriMesh body, IEnumerable<Neighbour> near, Func<IEnumerable<Neighbour>> runs, double touch)
        {
            var (low, high) = Contacts.Extent(body, Up);
            var built = Contacts.Nearest(Contacts.Slice(body, Up, (low + high) / 2, high), near.Where(n => Loads.Contains(n.Category) && n.Box.Min.Z > low + touch && n.Box.Max.Z > (low + high) / 2), touch);
            var top = Contacts.Slice(body, Up, high - Foot, high);
            if (built.Gap <= touch || !(top.Around is { } head))
            {
                return (built, touch);
            }

            var run = Contacts.Nearest(top, runs().Where(n => n.Box.Overlaps(head.Grown(Contacts.Look)) && IsOver(n.Mesh, head)));
            if (run.Gap > Contacts.Touch && (built.Unclear ??= run.Unclear) != null)
            {
                return (built, touch);
            }

            return run.Gap < built.Gap ? (run, Contacts.Touch) : (built, touch);
        }

        /// <summary>Straight above the head nothing of the run is lower than it. A run whose surface is not whole is kept, so that the answer is not a no.</summary>
        private static bool IsOver(TriMesh run, Box head)
        {
            var above = Contacts.Slice(Contacts.Slice(run, new P3(1, 0, 0), head.Min.X, head.Max.X), new P3(0, 1, 0), head.Min.Y, head.Max.Y);
            return above.Count == 0 ? run.Count == 0 || run.IsPartial : Contacts.Extent(above, Up).Low >= head.Max.Z - Contacts.Touch;
        }

        /// <summary>What a floor or roof lies on: a wall, beam, column, foundation, the ground or another slab that begins lower.</summary>
        public static Contact CarriedBy(TriMesh slab, bool isRoof, IEnumerable<Neighbour> near)
        {
            var (low, high) = Contacts.Extent(slab, Up);
            return Contacts.Nearest(slab, near.Where(n => Below.Contains(n.Category) && n.Box.Min.Z < (isRoof ? high : low) - Contacts.Touch));
        }

        /// <summary>What a ceiling hangs on or is fixed to: framing, a hanger, a slab or a roof that goes on above it. The walls around it are only its edge.</summary>
        public static Contact HungFrom(TriMesh ceiling, IEnumerable<Neighbour> near, Func<Neighbour, bool> isHanger)
        {
            var (_, high) = Contacts.Extent(ceiling, Up);
            return Contacts.Nearest(ceiling, near.Where(n => n.Box.Max.Z > high + Contacts.Touch && (n.Category is "OST_StructuralFraming" or "OST_StructuralTruss" or "OST_Floors" or "OST_Roofs" || isHanger(n))));
        }

        /// <summary>
        /// What holds a piece of furniture or equipment. A wall, a post or a floor that touches it holds it, wherever that is. Else one that ends just
        /// above a floor was meant to stand on it and floats. Else another piece of furniture or equipment that touches it holds it, when that one is held.
        /// </summary>
        /// <param name="around">What is near a neighbour, without the thing itself: two things that float side by side do not hold each other.</param>
        public static Contact StandsOrHangs(TriMesh body, IReadOnlyCollection<Neighbour> near, Func<Neighbour, IReadOnlyCollection<Neighbour>> around) =>
            Held(body, near, around, new HashSet<Neighbour>());

        private static Contact Held(TriMesh body, IReadOnlyCollection<Neighbour> near, Func<Neighbour, IReadOnlyCollection<Neighbour>> around, HashSet<Neighbour> seen)
        {
            var firm = Contacts.Nearest(body, near.Where(n => !Loose.Contains(n.Category)));
            if (firm.Gap <= Contacts.Touch)
            {
                return firm;
            }

            var floats = FloorBelow(body, near);
            if (floats.By != null)
            {
                floats.Unclear = firm.Unclear;
                return floats;
            }

            var (unclear, touched) = (firm.Unclear, (Neighbour?)null);
            foreach (var n in near.Where(n => Loose.Contains(n.Category) && !seen.Contains(n)).ToList())
            {
                var contact = Contacts.Nearest(body, new[] { n });
                if (contact.Gap > Contacts.Touch)
                {
                    unclear ??= contact.Unclear;
                    continue;
                }

                seen.Add(n);
                var holder = Held(n.Mesh, around(n).Where(x => !seen.Contains(x)).ToList(), around, seen);
                if (holder.Gap <= Contacts.Touch)
                {
                    return contact;
                }

                unclear ??= holder.Unclear;
                touched ??= n;
            }

            var nearest = Contacts.Nearest(body, near.Where(n => !seen.Contains(n)));
            (nearest.Unclear, nearest.OnlyTouches) = (unclear, touched);
            return nearest;
        }

        /// <summary>The floor that a body ends just above, straight below it: a floor beside a grate is no floor of the grate.</summary>
        private static Contact FloorBelow(TriMesh body, IEnumerable<Neighbour> near)
        {
            var (low, _) = Contacts.Extent(body, Up);
            var foot = Contacts.Slice(body, Up, low, low + Foot);
            var below = new Contact();
            foreach (var floor in near.Where(n => Ground.Contains(n.Category) && n.Box.Min.Z < low))
            {
                foreach (var p in foot.Points.Concat(new[] { foot.Around?.Middle ?? default }).Select(p => new P3(p.X, p.Y, low)))
                {
                    if (Contacts.FirstBelow(floor.Mesh, p) is { } z && low - z <= Floating && low - z < below.Gap)
                    {
                        (below.By, below.Gap, below.At) = (floor, low - z, new P3(p.X, p.Y, z));
                    }
                }
            }

            return below;
        }

        /// <summary>Square to a member, in the upright plane through it; null for one that stands upright, which has no upper side.</summary>
        internal static P3? Upward(P3 way) => Math.Abs(way.Z) > 0.95 ? (P3?)null : (Up - (way * way.Z)).Unit();
    }

    /// <summary>The rules of 350 for a stair, measured on one run and its neighbours.</summary>
    internal static class LodStairs
    {
        /// <summary>A person is this high: less than that above a tread means that there is no opening.</summary>
        public const double Head = 1800 / 304.8;

        /// <summary>A side lower than this above the foot of the stair needs no railing.</summary>
        public const double Drop = 500 / 304.8;

        /// <summary>A railing stands at most this far beside the edge of the treads.</summary>
        public const double RailNear = 300 / 304.8;

        /// <summary>A railing and its rails, each an element of its own. Revit counts no material for them, so they are not among the bodies that the checks look at.</summary>
        public static readonly IReadOnlyList<string> Rails = new[] { "OST_StairsRailing", "OST_RailingTopRail", "OST_RailingHandRail" };

        /// <summary>A wall this near to the edge of the treads closes that side.</summary>
        public const double WallNear = 150 / 304.8;

        private const double Foot = 10 / 304.8;
        private const double FinishedFloor = 100 / 304.8;

        private static readonly P3 Up = new P3(0, 0, 1);
        private static readonly double[] Steps = { 0.05, 0.15, 0.25, 0.35, 0.45, 0.55, 0.65, 0.75, 0.85, 0.95 };

        /// <summary>The floors at the foot and at the head of a stair: the lowest edge touches one that goes on below it, the last tread one that is at most a riser higher.</summary>
        public static (Contact Foot, Contact Head) Ends(TriMesh stair, double riser, IReadOnlyCollection<Neighbour> near)
        {
            var (low, high) = Contacts.Extent(stair, Up);
            bool Is(Neighbour n, params string[] kinds) => kinds.Contains(n.Category);
            var foot = Contacts.Nearest(Contacts.Slice(stair, Up, low, low + Foot),
                near.Where(n => Is(n, "OST_Floors", "OST_StructuralFoundation", "OST_Toposolid", "OST_Topography", "OST_StructuralFraming") && n.Box.Min.Z < low - Contacts.Touch));
            var head = Contacts.Nearest(Contacts.Slice(stair, Up, high - riser - Contacts.Touch, high),
                near.Where(n => Is(n, "OST_Floors", "OST_StructuralFraming", "OST_Roofs") && n.Box.Max.Z >= high - Contacts.Touch && n.Box.Max.Z <= high + riser + FinishedFloor));
            return (foot, head);
        }

        /// <summary>The slabs that are closer above the treads than a person is high, each with the free height.</summary>
        /// <param name="path">The walking line in plan.</param>
        /// <param name="isMeasured">False when most of the line meets no tread, or when a slab above it has no surface to measure: then an empty list proves nothing.</param>
        public static List<(Neighbour Slab, double Free, P3 At)> Blocking(TriMesh run, IReadOnlyList<P3> path, IEnumerable<Neighbour> slabs, out bool isMeasured)
        {
            var above = slabs.ToList();
            var found = new List<(Neighbour Slab, double Free, P3 At)>();
            var treads = path.Count < 2 ? new List<P3>()
                : Steps.Select(s => On(path, s).At).Select(p => (P: p, Z: Contacts.TopAt(run, p.X, p.Y))).Where(t => t.Z != null).Select(t => new P3(t.P.X, t.P.Y, t.Z!.Value + Contacts.Touch)).ToList();
            isMeasured = treads.Count * 2 > Steps.Length && !run.IsPartial;
            foreach (var tread in treads)
            {
                foreach (var slab in above.Where(s => s.Box.Grown(Contacts.Touch).Touches(tread, tread + (Up * Head))))
                {
                    isMeasured &= slab.Mesh.Count > 0 && !slab.Mesh.IsPartial;
                    if (Contacts.FirstAbove(slab.Mesh, tread) is { } z && z - tread.Z < Head)
                    {
                        found.Add((slab, z - tread.Z, tread));
                    }
                }
            }

            return found.GroupBy(f => f.Slab).Select(g => g.OrderBy(f => f.Free).First()).ToList();
        }

        /// <summary>Whether every side of a run that has no wall beside it has a railing; the place of the first one that has none.</summary>
        /// <param name="foot">The lowest height of the stair.</param>
        /// <returns>NotForThis when every side has a wall, so no railing is asked for; Unknown when too few treads were met, or what stands beside one has no surface.</returns>
        public static LodAnswer Railing(TriMesh run, IReadOnlyList<P3> path, double width, double foot, IReadOnlyCollection<Neighbour> walls, IReadOnlyCollection<Neighbour> rails, out P3 at)
        {
            at = default;
            if (width <= 0 || path.Count < 2)
            {
                return LodAnswer.Unknown;
            }

            var (answer, met, isUnclear) = (LodAnswer.NotForThis, 0, false);
            foreach (var share in new[] { 0.3, 0.5, 0.7, 0.9 })
            {
                var (p, way) = On(path, share);
                if (!(Contacts.TopAt(run, p.X, p.Y) is { } z))
                {
                    continue;
                }

                met++;
                if (z - foot < Drop)
                {
                    continue;
                }

                var side = way.Cross(Up).Unit() * (width / 2);
                foreach (var edge in new[] { p + side, p - side })
                {
                    var strip = new TriMesh();
                    var (low, high) = (new P3(edge.X, edge.Y, z + (100 / 304.8)), new P3(edge.X, edge.Y, z + (1000 / 304.8)));
                    strip.Add(new[] { low, high, high + (way * Contacts.Touch), low + (way * Contacts.Touch) }, new[] { (0, 1, 2), (0, 2, 3) });
                    bool? Has(IEnumerable<Neighbour> of, double reach)
                    {
                        var close = of.Where(n => n.Box.Overlaps(strip.Around!.Value.Grown(reach))).ToList();
                        return close.Any(n => MeshGap.Between(strip, n.Mesh, reach, firstIsOpen: true) != null) ? true
                            : close.Any(n => n.Mesh.Count == 0 || n.Mesh.IsPartial) ? (bool?)null : false; // a curtain wall has no surface of its own
                    }

                    var (wall, rail) = (Has(walls, WallNear), Has(rails, RailNear));
                    if (wall == true)
                    {
                        continue;
                    }

                    if (wall == false && rail == false)
                    {
                        at = low;
                        return LodAnswer.No;
                    }

                    isUnclear |= rail != true;
                    answer = LodAnswer.Yes;
                }
            }

            return isUnclear || met < 2 ? LodAnswer.Unknown : answer;
        }

        /// <summary>The place and the direction at a share of the length of a line in plan.</summary>
        private static (P3 At, P3 Way) On(IReadOnlyList<P3> path, double share)
        {
            var left = share * Enumerable.Range(1, path.Count - 1).Sum(i => path[i].DistanceTo(path[i - 1]));
            for (var i = 1; i < path.Count; i++)
            {
                var length = path[i].DistanceTo(path[i - 1]);
                if (left <= length && length > 0)
                {
                    var way = (path[i] - path[i - 1]).Unit();
                    return (path[i - 1] + (way * left), way);
                }

                left -= length;
            }

            return (path[path.Count - 1], (path[path.Count - 1] - path[0]).Unit());
        }
    }
}
