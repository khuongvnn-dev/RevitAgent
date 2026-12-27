using MemberDirectionFakes.DB;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge
{
    /// <summary>
    /// Live finding of 2026-12-27: @FacingOrientation of a door came back as [-304.8, 0, 0] mm. A direction has no unit; the name of the
    /// member decides, because the API has one type for points and directions.
    /// </summary>
    public class MemberDirectionTests
    {
        [Theory]
        [InlineData("@FacingOrientation")]
        [InlineData("@facingorientation")] // paths are read without regard to case
        [InlineData("@Curve.Direction")]
        [InlineData("@GetTransform.BasisX")]
        public void ADirection_HasNoMillimetres(string path)
        {
            Assert.Equal("""{"x":-1,"y":0,"z":0}""", Json(Reader().Read(new FakeDoor(), path)["value"]));
            Assert.Equal("""{"columns":["id","name","PATH"],"rows":[[1,"Door",[-1,0,0]]]}""".Replace("PATH", path), Table(path));
        }

        [Theory]
        [InlineData("@Origin")]
        [InlineData("@GetTransform.Origin")]
        [InlineData("@DirectionOrigin")]
        public void APointOneFootAway_StaysAPoint(string path)
        {
            Assert.Equal("""{"x":-1,"y":-0,"z":0,"mm":{"x":-304.8,"y":-0,"z":0}}""", Json(Reader().Read(new FakeDoor(), path)["value"]));
            Assert.Equal("""{"columns":["id","name","PATH [mm]"],"rows":[[1,"Door",[-304.8,0,0]]]}""".Replace("PATH", path), Table(path));
        }

        [Fact]
        public void ADirection_IsRoundedToSixDecimals()
        {
            Assert.Equal("""{"x":0.707107,"y":-0.707107,"z":0}""", Json(Reader().Read(new FakeDoor(), "@HandOrientation")["value"]));
        }

        [Fact]
        public void ADirectionOfAPlane_AndAListOfThem_HaveNoMillimetresEither()
        {
            Assert.Equal("""{"u":0,"v":-1}""", Json(Reader().Read(new FakeDoor(), "@GetHatchingDirection")["value"]));
            Assert.Equal("""{"items":[{"x":-1,"y":0,"z":0},{"x":-1,"y":0,"z":0}],"count":2,"truncated":false}""", Json(Reader().Read(new FakeDoor(), "@GetNormals")["value"]));
        }

        [Fact]
        public void WhatIsNoVector_IsNotTouched()
        {
            Assert.Equal("Up", Reader().Read(new FakeDoor(), "@TextOrientation")["value"]);
            Assert.Equal("""{"class":"Line","length":1}""", Json(MemberDirection.Of(new WireObject { { "class", "Line" }, { "length", 1d } })));
            Assert.Null(MemberDirection.Of(null));
        }

        // Every kind of name that the Revit API 2022-2026 has for a direction.
        [Theory]
        [InlineData("Orientation")]
        [InlineData("FacingOrientation")]
        [InlineData("HandOrientation")]
        [InlineData("BendFinalLoopOrientationVector")]
        [InlineData("Direction")]
        [InlineData("UpDirection")]
        [InlineData("RightDirection")]
        [InlineData("ViewDirection")]
        [InlineData("ForwardDirection")]
        [InlineData("XDirection")]
        [InlineData("GetPositiveOffsetDirectionForToOtherRebarConstraint")]
        [InlineData("Normal")]
        [InlineData("FaceNormal")]
        [InlineData("CurveNormal")]
        [InlineData("GetNormals")]
        [InlineData("Axis")]
        [InlineData("BasisX")]
        [InlineData("BasisY")]
        [InlineData("BasisZ")]
        [InlineData("BasisU")]
        [InlineData("XVec")]
        [InlineData("YVec")]
        [InlineData("ZVec")]
        [InlineData("XVector")]
        [InlineData("ZVector")]
        [InlineData("XDir")]
        [InlineData("StartTangent")]
        public void Is_ADirection(string member) => Assert.True(MemberDirection.Is(member));

        [Theory]
        [InlineData("Origin")]
        [InlineData("DirectionOrigin")]
        [InlineData("Point")]
        [InlineData("Location")]
        [InlineData("Max")]
        [InlineData("Min")]
        [InlineData("Translation")]
        [InlineData("GetBoxCenter")]
        [InlineData("LabelOffset")]
        [InlineData("SharedPosition")]
        [InlineData("GetAbsoluteDisplacement")]
        [InlineData("ForceVector1")] // a force, with a size of its own
        [InlineData("MomentVector")]
        [InlineData("Tangents")] // of a Hermite spline: derivatives, not unit vectors
        [InlineData("")]
        public void Is_NoDirection(string member) => Assert.False(MemberDirection.Is(member));

        private static MemberPathReader Reader() =>
            new(new MemberReadPolicy(ns => ns == "MemberDirectionFakes.DB"), new Host(), new MemberPathBudget(TimeSpan.FromMinutes(5)));

        private static string Table(string path)
        {
            var table = QueryTable.For("table", [path])!;
            table.Add(1, "Door", _ => null, p => Reader().Read(new FakeDoor(), p));
            var o = new WireObject();
            table.WriteTo(o);
            return Json(new WireObject { { "columns", o["columns"] }, { "rows", o["rows"] } });
        }

        private static string Json(object? value) => WireJson.Serialize(value);

        /// <summary>Converts as the Bridge does: feet, and millimetres next to them.</summary>
        private sealed class Host : MemberHost
        {
            public override bool TryConvert(object value, MemberPathReader reader, int depth, out object? converted)
            {
                converted = value switch
                {
                    FakeXyz p => new WireObject
                    {
                        { "x", MemberUnits.Feet(p.A) }, { "y", MemberUnits.Feet(p.B) }, { "z", MemberUnits.Feet(p.C) },
                        { "mm", new WireObject { { "x", MemberUnits.Mm(p.A) }, { "y", MemberUnits.Mm(p.B) }, { "z", MemberUnits.Mm(p.C) } } },
                    },
                    FakeUv p => new WireObject { { "u", MemberUnits.Feet(p.A) }, { "v", MemberUnits.Feet(p.B) }, { "mm", new WireObject { { "u", MemberUnits.Mm(p.A) }, { "v", MemberUnits.Mm(p.B) } } } },
                    _ => null,
                };
                return converted is not null;
            }
        }
    }
}

namespace MemberDirectionFakes.DB
{
    public enum FakeTextOrientation
    {
        Up,
    }

    public sealed record FakeXyz(double A, double B, double C);

    public sealed record FakeUv(double A, double B);

    public class FakeFrame
    {
        public FakeXyz Origin => new(-1, -1e-17, 0);

        public FakeXyz BasisX => new(-1, -1e-17, 0);

        public FakeXyz Direction => new(-1, -1e-17, 0);
    }

    public sealed class FakeDoor : FakeFrame
    {
        public FakeXyz FacingOrientation => new(-1, -1e-17, 0);

        public FakeXyz HandOrientation => new(Math.Sqrt(0.5), -Math.Sqrt(0.5), 0);

        public FakeXyz DirectionOrigin => new(-1, -1e-17, 0);

        public FakeTextOrientation TextOrientation => FakeTextOrientation.Up;

        public FakeFrame Curve => new();

        public FakeFrame GetTransform() => new();

        public FakeUv GetHatchingDirection() => new(-1e-17, -1);

        public IList<FakeXyz> GetNormals() => [new(-1, 0, 0), new(-1, 0, -1e-17)];
    }
}
