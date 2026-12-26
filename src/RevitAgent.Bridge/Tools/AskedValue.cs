namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Globalization;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// One value a caller asked for, remembered when it is written and compared at the end of the call. Revit can round a value, and another
    /// value or element of the same call can change it again, both without a word.
    /// </summary>
    internal sealed class AskedValue
    {
        private readonly Document _doc;
        private readonly string _key;
        private readonly object? _value;
        private readonly double? _number;
        private readonly object? _stored;
        private readonly string? _shown;

        private AskedValue(ParameterWriter writer, Element e, string key, object? value)
        {
            _doc = e.Document;
            _key = key;
            _value = value;
            var p = ParameterWriter.Lookup(e, key.Trim());
            BuiltIn = (p?.Definition as InternalDefinition)?.BuiltInParameter.ToString();
            _number = p?.StorageType == StorageType.Double ? NumberOf(writer, p, value) : null;
            _stored = p == null ? null : ParameterReader.RawValue(p);
            _shown = ParameterWriter.Read(_doc, e, key);
        }

        /// <summary>The API name of the parameter, the same in every language; null for a parameter that is not built in.</summary>
        public string? BuiltIn { get; }

        /// <summary>To call right after <paramref name="value"/> was written; null for a value that cannot be read, which is then not compared.</summary>
        public static AskedValue? Of(ParameterWriter writer, Element e, string key, object? value)
        {
            try
            {
                return new AskedValue(writer, e, key, value);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }

        public void Compare(Comparison check, Element e)
        {
            var p = ParameterWriter.Lookup(e, _key.Trim());
            if (_number is { } asked && p?.StorageType == StorageType.Double)
            {
                CompareNumber(check, _doc, _key, p, asked);
                return;
            }

            // Not a number with a unit: as asked when the value is still the one that was written, or reads like the text of the caller.
            var now = ParameterWriter.Read(_doc, e, _key);
            var same = Comparison.Same(_shown, now) || (_stored != null && p != null && Equals(_stored, ParameterReader.RawValue(p)));
            var text = WireValues.AsString(_value);
            check.Text(_key, same || Comparison.Same(text, now) ? now : string.IsNullOrEmpty(_shown) ? text : _shown, now);
        }

        /// <summary>Compares a number in Revit's internal unit with the one the parameter has, told in the unit of the project.</summary>
        internal static void CompareNumber(Comparison check, Document doc, string key, Parameter p, double asked)
        {
            var now = p.AsDouble();
            var unit = ParameterReader.DisplayUnit(p, doc);
            double Shown(double v) => unit == null ? v : UnitUtils.ConvertFromInternalUnits(v, unit);
            var tolerance = ParameterWriter.IsLength(p) ? Math.Abs(Shown(check.Lengths) - Shown(0))
                : p.Definition.GetDataType() == SpecTypeId.Angle ? Math.Abs(Shown(check.Angles * Math.PI / 180) - Shown(0))
                : Math.Max(1e-6, Math.Abs(Shown(asked)) * Comparison.PartTolerance);
            check.Quantity(key, Shown(asked), Shown(now), tolerance, unit == null || unit == UnitTypeId.General ? null : LabelUtils.GetLabelForUnit(unit).ToLower(CultureInfo.CurrentCulture));
        }

        private static double? NumberOf(ParameterWriter writer, Parameter p, object? value)
        {
            try
            {
                return writer.Number(p, value);
            }
            catch (BridgeToolException)
            {
                return null; // it was written all the same, so it is compared as text
            }
        }
    }
}
