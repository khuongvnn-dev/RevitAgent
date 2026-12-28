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
        private readonly StoredValue _asked;

        private AskedValue(StoredValue asked, Element e, string key, object? value)
        {
            _doc = e.Document;
            _key = key;
            _value = value;
            _asked = asked;
            BuiltIn = (ParameterWriter.Target(e, key, asked.Parameter)?.Definition as InternalDefinition)?.BuiltInParameter.ToString();
        }

        /// <summary>As the caller wrote it.</summary>
        public string Key => _key;

        /// <summary>The API name of the parameter, the same in every language; null for a parameter that is not built in.</summary>
        public string? BuiltIn { get; }

        /// <summary>For <paramref name="value"/> that was written as <paramref name="stored"/>; null for one that cannot be read, which is then not compared.</summary>
        public static AskedValue? Of(StoredValue? stored, Element e, string key, object? value)
        {
            try
            {
                return stored == null ? null : new AskedValue(stored, e, key, value);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }

        /// <summary>The text Revit shows now for the parameter that was written.</summary>
        public string? Shown(Element e) => ParameterWriter.Read(_doc, e, _key, _asked.Parameter);

        public void Compare(Comparison check, Element e)
        {
            // The name is asked first: fetching a parameter that Revit is calculating already waits for it.
            var why = ParameterWriter.Late(e, _key, _asked.Parameter) ?? (ParameterWriter.Target(e, _key, _asked.Parameter) is { } calculated ? ParameterReader.NoValue(calculated) : null);
            if (why != null)
            {
                check.Skip(_key, why);
                return;
            }

            var now = ParameterWriter.Now(_doc, e, _key, _asked.Parameter);
            if (_asked.Real is { } asked && now?.Real is { } got && ParameterWriter.Target(e, _key, _asked.Parameter) is { } p)
            {
                CompareNumber(check, _doc, _key, p, asked, got);
                return;
            }

            _asked.Compare(check, _key, _value, now);
        }

        /// <summary>Compares a number in Revit's internal unit with the one the parameter has, told in the unit of the project.</summary>
        internal static void CompareNumber(Comparison check, Document doc, string key, Parameter p, double asked, double? stored = null)
        {
            var now = stored ?? p.AsDouble();
            var unit = ParameterReader.DisplayUnit(p, doc);
            double Shown(double v) => unit == null ? v : UnitUtils.ConvertFromInternalUnits(v, unit);
            var tolerance = ParameterWriter.IsLength(p) ? Math.Abs(Shown(check.Lengths) - Shown(0))
                : p.Definition.GetDataType() == SpecTypeId.Angle ? Math.Abs(Shown(check.Angles * Math.PI / 180) - Shown(0))
                : Math.Max(1e-6, Math.Abs(Shown(asked)) * Comparison.PartTolerance);
            check.Quantity(key, Shown(asked), Shown(now), tolerance, unit == null || unit == UnitTypeId.General ? null : LabelUtils.GetLabelForUnit(unit).ToLower(CultureInfo.CurrentCulture));
        }
    }
}
