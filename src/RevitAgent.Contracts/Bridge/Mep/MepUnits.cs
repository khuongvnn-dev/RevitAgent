namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>Lengths and points of the messages and reports about pipes and ducts, in the unit of the call. Without one: feet, Revit's own unit.</summary>
    internal sealed class MepUnits
    {
        private readonly double _feet;
        private readonly int _digits;

        public MepUnits(string? name)
        {
            Name = name ?? "ft";
            _feet = EditVocabulary.FeetPer(Name) ?? throw new ArgumentException("Unknown unit '" + name + "'.", nameof(name));
            _digits = Name switch { "mm" => 1, "cm" => 2, "in" => 3, _ => 4 }; // a tenth of a millimetre
        }

        public string Name { get; }

        public double Value(double feet) => Math.Round(feet / _feet, _digits) + 0.0; // + 0.0 turns -0 into 0

        public string Num(double feet) => Plain(feet) + " " + Name;

        public string Plain(double feet) => Value(feet).ToString(CultureInfo.InvariantCulture);

        public List<object?> Wire(Vec p) => new List<object?> { Value(p.X), Value(p.Y), Value(p.Z) };

        public string Point(Vec p) => "[" + Plain(p.X) + ", " + Plain(p.Y) + ", " + Plain(p.Z) + "]";

        public static string Degrees(double angle) => Math.Round(angle, 1).ToString(CultureInfo.InvariantCulture);
    }
}
