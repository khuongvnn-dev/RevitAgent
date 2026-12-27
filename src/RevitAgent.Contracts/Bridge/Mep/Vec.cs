namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;

    /// <summary>A point or a direction in feet: the part of Revit's XYZ that the plans of this folder need, so that they can be tested without Revit.</summary>
    internal readonly struct Vec
    {
        public Vec(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }

        public double Y { get; }

        public double Z { get; }

        public double Length => Math.Sqrt(Dot(this));

        /// <summary>This direction with length 1; the zero vector stays as it is.</summary>
        public Vec Unit => Length < 1e-12 ? this : this * (1 / Length);

        public static Vec operator +(Vec a, Vec b) => new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static Vec operator -(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static Vec operator -(Vec a) => new Vec(-a.X, -a.Y, -a.Z);

        public static Vec operator *(Vec a, double f) => new Vec(a.X * f, a.Y * f, a.Z * f);

        public double Dot(Vec b) => (X * b.X) + (Y * b.Y) + (Z * b.Z);

        public Vec Cross(Vec b) => new Vec((Y * b.Z) - (Z * b.Y), (Z * b.X) - (X * b.Z), (X * b.Y) - (Y * b.X));

        public double To(Vec b) => (this - b).Length;

        /// <summary>The angle between two directions in degrees, 0 to 180. By atan2, which stays exact near 0 and 180.</summary>
        public double AngleTo(Vec b) => Math.Atan2(Cross(b).Length, Dot(b)) * 180 / Math.PI;

        /// <summary>The part of this vector that is square to the direction <paramref name="axis"/> (length 1).</summary>
        public Vec Beside(Vec axis) => this - (axis * Dot(axis));
    }
}
