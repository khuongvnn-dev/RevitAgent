namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The fixed words and limits of model_check: the gateway writes them into the schema and the Bridge accepts exactly them. Shared
    /// (linked source) by the gateway and the Bridge. Plain C# for net48 and net8+.
    /// </summary>
    public static class CheckVocabulary
    {
        public const string OpenEnds = "open_ends";
        public const string Joints = "joints";
        public const string Duplicates = "duplicates";
        public const string Clash = "clash";
        public const string Penetrations = "penetrations";
        public const string HostsLevels = "hosts_levels";
        public const string Rules = "rules";
        public const string Design = "design";
        public const string Lod = "lod";

        /// <summary>
        /// Argument that the gateway adds for the Bridge, never the caller: the document is a sandbox copy in a Revit that the gateway launched or the
        /// owner released, so a temporary view may be made in it to see what no view of the project shows.
        /// </summary>
        public const string OnCopy = "on_copy";

        /// <summary>The same for a temporary view that may not be made: why. The gateway alone knows it, and the answer has to say what to do about it.</summary>
        public const string NoPlanBecause = "no_plan_because";

        /// <summary>The user started this Revit and the owner has not released it.</summary>
        public const string NoGrant = "no_grant";

        /// <summary>The document is no sandbox copy, or cannot be verified as one.</summary>
        public const string Original = "original";

        /// <summary>A copy that is read-only, a link, or being changed. Only the Bridge sees this.</summary>
        public const string NotNow = "not_now";

        public const int DefaultLimit = 20;
        public const int MaxLimit = 500;

        /// <summary>Items of a design in one call.</summary>
        public const int MaxItems = 2000;
        public const int DefaultSeconds = 120;

        /// <summary>Below the timeout of the tool, so that the answer still arrives.</summary>
        public const int MaxSeconds = 270;

        /// <summary>Values of <c>checks</c>, in the order in which they run: lod after design, because it uses what that one found.</summary>
        public static readonly string[] All = { OpenEnds, Joints, Duplicates, Clash, Penetrations, HostsLevels, Rules, Design, Lod };

        /// <summary>What a run is expected to go through, when the caller names nothing.</summary>
        public static readonly string[] HostCategories = { "OST_Walls", "OST_Floors", "OST_Roofs", "OST_StructuralFraming" };

        /// <summary>Pipes, ducts, trays and conduits with everything in them; the first side of a clash when the caller names no scope.</summary>
        public static readonly string[] MepCategories =
        {
            "OST_PipeCurves", "OST_FlexPipeCurves", "OST_PipeFitting", "OST_PipeAccessory", "OST_DuctCurves", "OST_FlexDuctCurves", "OST_DuctFitting", "OST_DuctAccessory",
            "OST_DuctTerminal", "OST_CableTray", "OST_CableTrayFitting", "OST_Conduit", "OST_ConduitFitting", "OST_MechanicalEquipment", "OST_PlumbingFixtures",
            "OST_Sprinklers", "OST_ElectricalEquipment", "OST_FabricationPipework", "OST_FabricationDuctwork", "OST_FabricationContainment",
        };

        /// <summary>What MEP must not touch at all; walls and floors are left to penetrations, because a run has to go through them.</summary>
        public static readonly string[] StructureCategories = { "OST_StructuralFraming", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFoundation", "OST_Stairs" };

        /// <summary>
        /// They stand around a run now and then, but are never its sleeve: a beam with a hole for one pipe would count as the sleeve of that pipe, and
        /// be left out for all others.
        /// </summary>
        public static readonly string[] NeverSleeves =
        {
            "OST_PipeFitting", "OST_DuctFitting", "OST_CableTrayFitting", "OST_ConduitFitting", "OST_StructuralFraming", "OST_StructuralColumns", "OST_Columns",
            "OST_StructuralFoundation", "OST_Stairs", "OST_CurtainWallPanels", "OST_CurtainWallMullions",
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", // as families: modelled in place
        };

        /// <summary>
        /// Runs and their fittings. The level they name is only where they were drawn: a stack goes through all storeys, so being far from it is no
        /// error of theirs as it is of a wall, a door or a pump.
        /// </summary>
        public static readonly string[] RunCategories =
        {
            "OST_PipeCurves", "OST_FlexPipeCurves", "OST_PipeFitting", "OST_DuctCurves", "OST_FlexDuctCurves", "OST_DuctFitting", "OST_CableTray", "OST_CableTrayFitting",
            "OST_Conduit", "OST_ConduitFitting", "OST_FabricationPipework", "OST_FabricationDuctwork", "OST_FabricationContainment",
        };

        public static bool IsRunOrFitting(string? category) => Array.IndexOf(RunCategories, category) >= 0;

        /// <summary>What sleeves are put into. To stand in it is their purpose, not a clash.</summary>
        public static readonly string[] SleeveHosts =
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", "OST_StructuralFraming", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFoundation", "OST_Stairs",
        };

        /// <summary>
        /// The kinds a check looks at on the other side: those the caller named. The usual ones only when he named nothing at all; with
        /// <paramref name="elements"/> named by their ids it is only these.
        /// </summary>
        public static List<T> OtherSide<T>(IEnumerable<T> named, int elements, IEnumerable<T> usual)
        {
            var kinds = named.ToList();
            return kinds.Count + elements > 0 ? kinds : usual.ToList();
        }

        /// <summary>The name of a check as the schema spells it ("Open ends" and "open-ends" are open_ends); null when there is none.</summary>
        public static string? Check(string? word)
        {
            var plain = (word ?? string.Empty).Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            return Array.IndexOf(All, plain) >= 0 ? plain : null;
        }
    }

    /// <summary>
    /// The time a call may take. Revit's main thread cannot be interrupted, so every loop of a check asks here and stops by itself. Each
    /// check gets an equal share of what is left; what it does not use goes to the next one.
    /// </summary>
    public sealed class CheckClock
    {
        private readonly Func<double> _elapsed;
        private double _end;

        /// <param name="elapsed">Seconds since the start of the call (tests give their own).</param>
        public CheckClock(double seconds, Func<double>? elapsed = null)
        {
            Seconds = seconds;
            if (elapsed == null)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                elapsed = () => watch.Elapsed.TotalSeconds;
            }

            _elapsed = elapsed;
            _end = seconds;
        }

        public double Seconds { get; }

        public double Elapsed => _elapsed();

        public bool IsOver => _elapsed() >= _end;

        /// <summary>Seconds that this check still has.</summary>
        public double Left => Math.Max(0, _end - _elapsed());

        /// <summary>Starts the next of <paramref name="left"/> checks.</summary>
        public void Next(int left)
        {
            var now = _elapsed();
            _end = now + (Math.Max(0, Seconds - now) / Math.Max(1, left));
        }
    }

    /// <summary>Turns feet into the unit of the call, rounded to what a measurement in a model is worth (0.1 mm).</summary>
    public sealed class CheckUnit
    {
        private readonly double _feet;
        private readonly int _digits;

        private CheckUnit(string name, double feet, int digits)
        {
            Name = name;
            _feet = feet;
            _digits = digits;
        }

        public string Name { get; }

        /// <summary>One of <see cref="EditVocabulary.LengthUnits"/>; null for another word.</summary>
        public static CheckUnit? Of(string? name)
        {
            var plain = name?.Trim().ToLowerInvariant();
            return EditVocabulary.FeetPer(plain) is { } feet ? new CheckUnit(plain!, feet, plain == "mm" ? 1 : plain == "cm" ? 2 : plain == "in" ? 3 : 4) : null;
        }

        public double ToFeet(double value) => value * _feet;

        public double Length(double feet) => Math.Round(feet / _feet, _digits);

        /// <summary>In the cube of the unit.</summary>
        public double Volume(double cubicFeet) => Math.Round(cubicFeet / (_feet * _feet * _feet), Name == "mm" ? 0 : Name == "cm" ? 1 : 6);

        public List<object?> Point(P3 p) => new List<object?> { Length(p.X), Length(p.Y), Length(p.Z) };

        /// <summary>"12.5 mm", for messages.</summary>
        public string Text(double feet) => Length(feet).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + Name;

        /// <summary>"100 mm" or "300 x 200 mm": the outside of a run or the free opening of a sleeve.</summary>
        public string Size(bool round, double width, double height) =>
            (round ? string.Empty : Length(width).ToString(System.Globalization.CultureInfo.InvariantCulture) + " x ") + Text(round ? width : height);
    }
}
