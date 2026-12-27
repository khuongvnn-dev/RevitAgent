namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What is measured on a host to see whether its shape is still the one that was read: the corners of its box, its area and its volume. Feet. A value
    /// that is missing is NaN and the same only as another missing one.
    /// </summary>
    internal sealed class HostStamp
    {
        private const double Same = 1e-6; // Revit repeats a measure of an element that did not change to the last digit

        private readonly double[] _values;

        public HostStamp(IEnumerable<double> values) => _values = values.ToArray();

        public bool IsSame(HostStamp other) =>
            _values.Length == other._values.Length && _values.Zip(other._values, (a, b) => double.IsNaN(a) ? double.IsNaN(b) : Math.Abs(a - b) <= Same).All(same => same);
    }
}
