namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.ShopDrawing;

    /// <summary>
    /// What a handler of model_create_elements understood from an item, kept for <see cref="ReadBack"/>. Lengths and points are feet from
    /// the internal origin. What a handler leaves empty is not compared.
    /// </summary>
    internal sealed class AskedPlace
    {
        public Level? Level { get; set; }

        /// <summary>The points with their real z; a family on a face has them on that face.</summary>
        public List<XYZ>? Points { get; set; }

        /// <summary>The outline and its holes, as they were drawn: for a roof with its overhang.</summary>
        public List<List<XYZ>>? Loops { get; set; }

        /// <summary>The height of the top of a floor, the underside of a ceiling or the eave of a roof.</summary>
        public double? Z { get; set; }

        /// <summary>The height of a wall, a column or a stair.</summary>
        public double? Height { get; set; }

        /// <summary>The width of a stair or the thickness of a layered type.</summary>
        public double? Width { get; set; }

        /// <summary>The number of risers, of sloping roof edges or of layers.</summary>
        public int? Count { get; set; }

        /// <summary>Degrees: the slope of a roof or the turn of a solid.</summary>
        public double Degrees { get; set; }

        /// <summary>How a wall lies to its points.</summary>
        public WallPlacement? Wall { get; set; }

        /// <summary>The outer side of a wall made from the corners of its face; null for a route.</summary>
        public XYZ? Outside { get; set; }

        /// <summary>The beams shall cut the walls they are joined to (<see cref="JoinOrders"/>).</summary>
        public bool BeamsCut { get; set; }

        public List<SolidPart>? Parts { get; set; }

        /// <summary>A pipe, duct, tray or conduit route as it was drawn; <see cref="Points"/> has the points without the slope.</summary>
        public MepAsked? Route { get; set; }

        /// <summary>What a pipe or duct type was given for each part of its routing, by name.</summary>
        public List<(MepRoutingWord Word, List<string> Names)> Routing { get; } = new List<(MepRoutingWord Word, List<string> Names)>();

        /// <summary>New openings, each with its host and the hole it was to become.</summary>
        public List<(ElementId Opening, ElementId Host, Hole Hole)> Holes { get; } = new List<(ElementId Opening, ElementId Host, Hole Hole)>();

        /// <summary>What new hangers reach into, and how far, in words.</summary>
        public List<(ElementId Hanger, string With, string Into, string? Because)> Hits { get; } = new List<(ElementId Hanger, string With, string Into, string? Because)>();

        /// <summary>An electrical circuit that was made or added to.</summary>
        public AskedCircuit? Circuit { get; set; }

        /// <summary>The distribution system of the kind distribution_system, new or found.</summary>
        public ElementId? Supply { get; set; }

        /// <summary>New hangers that several runs share: the ids of the runs, and of those that were measured to lie on it.</summary>
        public List<(ElementId Hanger, List<long> Runs, List<long> Held)> Carried { get; } = new List<(ElementId Hanger, List<long> Runs, List<long> Held)>();

        /// <summary>New hangers with a rod that has nothing above it.</summary>
        public List<(ElementId Hanger, string Why)> LooseRods { get; } = new List<(ElementId Hanger, string Why)>();

        /// <summary>For the kind hanger: how many of its straight lines do not hang as the rule asks, and of how many; null when all do.</summary>
        public (int Open, int Lines)? NotHung { get; set; }

        /// <summary>New hangers without a solid, so nobody knows what they reach into.</summary>
        public HashSet<ElementId> NotCompared { get; } = new HashSet<ElementId>();

        /// <summary>A new chain of dimensions with the references it holds on to.</summary>
        public (DimensionPlan Plan, DimensionReferences Finder)? Chain { get; set; }

        /// <summary>How many ends of each new element were connected when its item was done; set by the dispatcher.</summary>
        public Dictionary<ElementId, int> Connected { get; set; } = new Dictionary<ElementId, int>();

        /// <summary>The heading asked for a family instance, in degrees; null when nobody asked or its host decides.</summary>
        public double? Turn { get; set; }

        /// <summary>The host of a family instance that the tool found, because the item named none.</summary>
        public ElementId? Found { get; set; }

        /// <summary>Why a family made for a face has none.</summary>
        public string? NoFace { get; set; }

        /// <summary>The family lies on a level face of <see cref="Found"/>: the edge of a slab is not meant.</summary>
        public bool Flat { get; set; }

        /// <summary>The point that was asked and the one on the face of its host, when the face does not explain how far they are from each other.</summary>
        public (XYZ Asked, XYZ Got, string Why)? Moved { get; set; }

        /// <summary>In the check of a design: the points as they were given, before they were put on a face.</summary>
        public List<XYZ>? Given { get; set; }

        /// <summary>The normal of the face a family was put on.</summary>
        public XYZ? Normal { get; set; }

        /// <summary>The side of its wall on which the point of a family lies.</summary>
        public XYZ? Side { get; set; }

        /// <summary>A beam whose ends Revit must not join.</summary>
        public bool NoJoin { get; set; }
    }
}
