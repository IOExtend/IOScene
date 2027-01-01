using System.Numerics;
using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class ObjSceneReaderTests
{
    [Theory]
    [InlineData(0.875)]
    [InlineData(0.75)]
    public void Load_PreservesConcaveQuadWhenRoundedNormalTies(double height)
    {
        // At 0.875 the rounded X and Z magnitudes tie, hiding the first edge in YZ.
        // The exact Z magnitude is larger by 2^-55, and XY needs the 2-4 diagonal.
        var obj = FormattableString.Invariant($"""
            v 0 0 0
            v 1 0 0
            v 0.25 1 0
            v 0.25 0.5000000000000001 {height:R}
            f 1 2 3 4
            """);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var mesh = Assert.Single(ObjSceneReader.Load(stream).Geometries);
        Assert.Equal(6, mesh.Indices.Count);
        for (int i = 0; i < 6; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            Assert.True(Vector3d.Cross(b - a, c - a).Z > 0);
        }
    }

    [Theory]
    [InlineData(1000, 0)]
    [InlineData(540, -800)]
    [InlineData(540, -1074)]
    public void Load_PreservesTwoNarrowNotchesOnDifferentAxes(int heightExponent, int scale)
    {
        // Every corner is far from at least one notch along its narrow axis.
        double m = Math.ScaleB(1, 54), h = Math.ScaleB(1, heightExponent);
        (double X, double Y)[] outline =
        [
            (-m, -h), (m, -h), (m, 0), (3 * m / 4, 0), (3 * m / 4, 1), (m, 1),
            (m, h), (1, h), (1, h / 2), (0, h / 2), (0, h), (-m, h),
        ];
        var obj = new StringBuilder();
        foreach (var (x, y) in outline)
            obj.AppendLine(FormattableString.Invariant($"v {Math.ScaleB(x, scale):R} {Math.ScaleB(y, scale):R} 0"));
        int header = obj.Length;
        BigInteger width = new(m), height = new(h);
        foreach (int sign in new[] { 1, -1 })
        {
            for (int start = 0; start < outline.Length; start++)
            {
                obj.Length = header;
                obj.Append('f');
                for (int i = 0; i < outline.Length; i++)
                    obj.Append(' ').Append(1 + (start + sign * i + outline.Length) % outline.Length);
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
                var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);
                Assert.Equal(30, mesh.Indices.Count);

                (BigInteger X, BigInteger Y) Point(int i)
                {
                    var v = mesh.Vertices[mesh.Indices[i]];
                    return (new BigInteger(Math.ScaleB(v.X, -scale)), new BigInteger(Math.ScaleB(v.Y, -scale)));
                }

                BigInteger total = 0;
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = Point(i);
                    var b = Point(i + 1);
                    var c = Point(i + 2);
                    BigInteger area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    Assert.Equal(sign, area.Sign);
                    total += BigInteger.Abs(area);
                }
                Assert.Equal(8 * width * height - height - width / 2, total);
            }
        }
    }

    [Fact]
    public void Load_ContinuedObjectAndGroupNamesKeepTheirGeometry()
    {
        const string obj = """
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 10 0 0
            v 11 0 0
            v 10 1 0
            o First \
            Panel
            f 1 2 3
            g Second \
            Group
            f 4 5 6
            o A # literal name
            l 1 2
            """;

        var scene = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(obj)));

        Assert.Empty(scene.Validate());
        Assert.Equal(["First  Panel", "Second  Group", "A # literal name"], scene.Elements.Select(element => element.Name));
        Assert.Equal([SceneTopology.Triangles, SceneTopology.Triangles, SceneTopology.Lines], scene.Geometries.Select(g => g.Topology));
        Assert.Equal([Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], scene.Geometries[0].Vertices);
        Assert.Equal([new Vector3d(10, 0, 0), new Vector3d(11, 0, 0), new Vector3d(10, 1, 0)], scene.Geometries[1].Vertices);
        Assert.Equal([Vector3d.Zero, Vector3d.UnitX], scene.Geometries[2].Vertices);
    }

    [Theory]
    [InlineData("g")]
    [InlineData("g   ")]
    [InlineData("g\t")]
    [InlineData("o")]
    [InlineData("o   ")]
    public void Load_UnnamedObjectOrGroupStartsASeparateElement(string declaration)
    {
        string obj = $$"""
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 10 0 0
            v 11 0 0
            v 10 1 0
            g Named
            f 1 2 3
            {{declaration}}
            f -3 -2 -1
            l -3 -2
            p -1
            g Next
            p 1
            """;

        var scene = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(obj)));
        Assert.Empty(scene.Validate());
        Assert.Equal(["Named", "DefaultMesh", "Next"], scene.Elements.Select(e => e.Name));
        var named = Assert.Single(scene.Instances, i => i.ElementId == scene.Elements[0].Id);
        Assert.Equal([Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY],
            Assert.Single(scene.Geometries, g => g.Id == named.GeometryId).Vertices);
        var unnamed = scene.Instances.Where(i => i.ElementId == scene.Elements[1].Id)
            .Select(i => scene.Geometries.Single(g => g.Id == i.GeometryId)).ToArray();
        Assert.Equal([SceneTopology.Triangles, SceneTopology.Lines, SceneTopology.Points], unnamed.Select(g => g.Topology));
        Assert.All(unnamed, g => Assert.All(g.Vertices, v => Assert.InRange(v.X, 10, 11)));
        Assert.Single(scene.Instances, i => i.ElementId == scene.Elements[2].Id);
    }

    [Fact]
    public void Load_ResolvesRelativeIndicesAndCompactsEachObjectsVertices()
    {
        const string obj = """
            v 0 0 0
            v 1 0 0
            v 1 1 0
            v 0 1 0
            o Quad
            f -4 -3 -2 -1
            g Face
            f 2 3 4
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));

        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        Assert.Equal(["Quad", "Face"], scene.Elements.Select(element => element.Name));
        Assert.Equal([0, 1, 2, 0, 2, 3], scene.Geometries[0].Indices);
        Assert.Equal(3, scene.Geometries[1].Vertices.Count);
        Assert.Equal(Vector3d.UnitX, scene.Geometries[1].Vertices[0]);
    }

    [Fact]
    public void Load_PreservesUvSeamsAndConcaveFaceCornerAssignments()
    {
        const string obj = """
            v 0 0 0
            v 2 0 0
            v 2 2 0
            v 1 1 0
            v 0 2 0
            vt 0
            vt 2 0
            vt 2 2
            vt 1 \
            1 # a continued texture coordinate
            vt 0 2
            vt .25 .75
            vt .875 .25
            f 1/1 2/2 3/3 4/4 5/5
            f 1/-2 4/4 2/-1
            l 1/1 2/2
            p 4
            """;
        var scene = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(obj)));

        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.NotNull(mesh.UVs);
        Assert.Null(mesh.Normals);
        Assert.Equal(7, mesh.Vertices.Count);
        Assert.Equal(12, mesh.Indices.Count);
        Assert.All(mesh.Indices.Take(9), i => Assert.Equal(new Vector2d(mesh.Vertices[i].X, mesh.Vertices[i].Y), mesh.UVs[i]));
        Assert.Equal([new Vector2d(.25, .75), new Vector2d(1, 1), new Vector2d(.875, .25)],
            mesh.Indices.Skip(9).Select(i => mesh.UVs[i]));
        Assert.Equal([new Vector2d(0, 0), new Vector2d(2, 0)],
            Assert.Single(scene.Geometries, g => g.Topology == SceneTopology.Lines).UVs);
        Assert.Null(Assert.Single(scene.Geometries, g => g.Topology == SceneTopology.Points).UVs);
    }

    [Fact]
    public void RoundTrip_PreservesLineUvSeamsAndIndependentFaceOffsets()
    {
        const string obj = """
            v 0 0 0
            v 1 0 0
            v 0 1 0
            vt 0 0
            vt 1 0
            vt 0 1
            vt .25 .75
            o Point
            p 2
            o Path
            l -3/-4 -2/-3 -1/-2 -3/-1
            o Triangle
            f 1/1 2/2 3/3
            """;
        var scene = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(obj)));
        using var writer = new StringWriter { NewLine = "\n" };
        ObjSceneWriter.Write(scene, writer);
        string text = writer.ToString();
        Assert.Contains("l 2/1 3/2\nl 3/2 4/3\nl 4/3 5/4\n", text, StringComparison.Ordinal);
        Assert.Contains("f 6/5 7/6 8/7\n", text, StringComparison.Ordinal);

        var copy = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        Assert.Empty(copy.Validate());
        var path = Assert.Single(copy.Geometries, g => g.Topology == SceneTopology.Lines);
        Assert.Equal([0, 1, 1, 2, 2, 3], path.Indices);
        Assert.Equal(path.Vertices[0], path.Vertices[3]);
        Assert.Equal([new(0, 0), new(1, 0), new(0, 1), new(.25, .75)], path.UVs);
        Assert.Null(path.Normals);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("2/0")]
    [InlineData("2/2")]
    [InlineData("2/3")]
    public void Load_IncompleteLineUvsKeepSegmentsWithoutInventingCoordinates(string end)
    {
        string obj = $"v 0 0 0\nv 1 0 0\nvt 0 0\nvt NaN 1\nl 1/1 {end} 1/1";
        var scene = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(obj)));
        var lines = Assert.Single(scene.Geometries);
        Assert.Null(lines.UVs);
        Assert.Equal([0, 1, 1, 0], lines.Indices);
    }

    [Theory]
    [InlineData("vt")]
    [InlineData("vt   ")]
    [InlineData("vt# missing UV")]
    [InlineData("vt # missing UV")]
    [InlineData("vt bad")]
    public void Load_PreservesTextureCoordinateOrdinalsAfterAnInvalidRecord(string invalid)
    {
        string obj = $"""
            v 0 0 0
            v 1 0 0
            v 0 1 0
            {invalid}
            vt 0 0
            vt 1 0
            vt 0 1
            f 1/2 2/3 3/4
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2], mesh.Indices);
        Assert.Equal([new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(0, 1)], mesh.UVs);
    }

    [Fact]
    public void Load_PreservesUvAndNormalChannelsIndependently()
    {
        const string obj = """
            v 0 0 0
            v 1 0 0
            v 0 1 0
            vn 0 0 1
            vt 0 0
            vt NaN 0
            vt 1 0
            vt 0 1
            g Both
            f 1/1/1 2/3/1 3/4/1
            g NormalsOnly
            f 1/2/1 2/3/1 3//1
            g UvsOnly
            f 1/1/1 2/3 3/4/1
            """;
        var scene = ObjSceneReader.Load(new MemoryStream(Encoding.UTF8.GetBytes(obj)));

        Assert.Empty(scene.Validate());
        Vector2d[] expectedUvs = [new(0, 0), new(1, 0), new(0, 1)];
        Vector3d[] expectedNormals = [Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ];
        Assert.Equal(expectedUvs, scene.Geometries[0].UVs);
        Assert.Equal(expectedNormals, scene.Geometries[0].Normals);
        Assert.Null(scene.Geometries[1].UVs);
        Assert.Equal(expectedNormals, scene.Geometries[1].Normals);
        Assert.Equal(expectedUvs, scene.Geometries[2].UVs);
        Assert.Null(scene.Geometries[2].Normals);
        Assert.All(scene.Geometries, g => Assert.Equal(3, g.Vertices.Count));
    }

    [Fact]
    public void Load_PreservesAuthoredNormalsAtSharedPositionsAndThroughTriangulation()
    {
        const string obj = """
            v 0 0 0
            v 2 0 0
            v 2 2 0
            v 1 1 0
            v 0 2 0
            v 0 0 2
            vt 0 0
            vn 0 0 1
            vn 0 1 \
            0
            f 1//1 2//1 3//1 4//1 5//1
            f 1/1/-1 6/1/-1 2/1/-1
            l 1 6
            p 2
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(12, mesh.Indices.Count);
        Assert.NotNull(mesh.Normals);
        Assert.All(mesh.Indices.Take(9), i => Assert.Equal(Vector3d.UnitZ, mesh.Normals[i]));
        Assert.All(mesh.Indices.Skip(9), i => Assert.Equal(Vector3d.UnitY, mesh.Normals[i]));
        Assert.Equal(2, mesh.Vertices.Count(v => v == Vector3d.Zero));
        Assert.Equal(2, mesh.Vertices.Count(v => v == new Vector3d(2, 0, 0)));
        Assert.All(scene.Geometries.Where(g => g.Topology != SceneTopology.Triangles), g => Assert.Null(g.Normals));
    }

    [Theory]
    [InlineData(double.Epsilon)]
    [InlineData(1e-13)]
    [InlineData(1e155)]
    [InlineData(double.MaxValue)]
    public void Load_NormalizesFiniteNonzeroNormalsWithoutLosingSeams(double scale)
    {
        string obj = FormattableString.Invariant($"""
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 0 0 1
            vn {scale:R} 0 {scale:R}
            vn 0 1 0
            f 1//1 2//1 3//1
            f 1//2 4//2 2//2
            """);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries);
        Assert.Equal(6, mesh.Vertices.Count);
        Assert.NotNull(mesh.Normals);
        var direction = new Vector3d(1, 0, 1).Normalized();
        Assert.All(mesh.Indices.Take(3), i => Assert.Equal(direction, mesh.Normals[i]));
        Assert.All(mesh.Indices.Skip(3), i => Assert.Equal(Vector3d.UnitY, mesh.Normals[i]));
    }

    [Theory]
    [InlineData("1 2 3", false)]
    [InlineData("1//1 2//1 3//1", true)]
    public void Load_KeepsGeometryBeforeAnUnfinishedUnusedNormal(string face, bool hasNormals)
    {
        string obj = $$"""
            v 0 0 0
            v 1 0 0
            v 0 1 0
            vn 0 0 1
            f {{face}}
            vn 0 0 \
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2], mesh.Indices);
        if (hasNormals)
            Assert.Equal([Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ], mesh.Normals);
        else
            Assert.Null(mesh.Normals);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1//2")]
    [InlineData("1//3")]
    [InlineData("1//4")]
    [InlineData("1//5")]
    public void Load_IncompleteOrUnusableNormalsKeepTheUnsplitMesh(string corner)
    {
        string obj = $"""
            v 0 0 0
            v 2 0 0
            v 0 2 0
            v 0 0 2
            vn 0 0 1
            vn 0 0 0
            vn 0 NaN 1
            vn Infinity 0 1
            f 1//1 2//1 3//1
            f {corner} 4//1 2//1
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);

        Assert.Null(mesh.Normals);
        Assert.Equal(4, mesh.Vertices.Count);
        Assert.Equal([0, 1, 2, 0, 3, 1], mesh.Indices);
    }

    [Theory]
    [InlineData(600, 600)]
    [InlineData(-600, -600)]
    [InlineData(1023, 1023)]
    [InlineData(-1072, -1072)]
    [InlineData(1023, -600)]
    public void Load_TriangulatesConcaveFacesWhenAreaOrEdgeExceedsDoubleRange(int xExponent, int yExponent)
    {
        // A three-unit square with a two-by-one notch. The first edge spans both signs.
        (double X, double Y)[] outline =
        [
            (-1.5, -1.5), (1.5, -1.5), (1.5, -.5), (-.5, -.5),
            (-.5, .5), (1.5, .5), (1.5, 1.5), (-1.5, 1.5),
        ];
        var obj = new StringBuilder();
        foreach (var (x, y) in outline)
        {
            double u = Math.ScaleB(x, xExponent), v = Math.ScaleB(y, yExponent);
            obj.AppendLine(FormattableString.Invariant($"v {u:R} {v:R} 42"));
        }
        obj.AppendLine("f 1 2 3 4 5 6 7 8");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
        var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);
        Assert.Equal(18, mesh.Indices.Count);
        var points = mesh.Vertices.Select(p =>
            new Vector3d(Math.ScaleB(p.X, -xExponent), Math.ScaleB(p.Y, -yExponent), p.Z)).ToArray();
        foreach (var (x, y) in outline)
            Assert.Contains(new Vector3d(x, y, 42), points);

        double area = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = points[mesh.Indices[i]];
            var b = points[mesh.Indices[i + 1]];
            var c = points[mesh.Indices[i + 2]];
            double signedArea = Vector3d.Cross(b - a, c - a).Z / 2;
            Assert.True(signedArea > 0);
            area += signedArea;
        }
        Assert.Equal(7, area, 12);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Load_TriangulatesNotchWhenRescaledCornersCollapse(int startIndex)
    {
        // The outline's coordinates are exact powers of two, so the checks below use exact BigInteger arithmetic.
        // The area sum overflows double, so it is taken on the integer coordinates instead.
        double m = Math.ScaleB(1.0, 54), h = Math.ScaleB(1.0, 1000);
        (double X, double Y)[] outline =
        [
            (-m, -h), (m, -h), (m, h), (1, h), (1, 0), (0, 0), (0, h), (-m, h),
        ];
        outline = [.. outline.Skip(startIndex), .. outline.Take(startIndex)];
        var obj = new StringBuilder();
        foreach (var (x, y) in outline) obj.AppendLine(FormattableString.Invariant($"v {x:R} {y:R} 0"));
        obj.AppendLine("f 1 2 3 4 5 6 7 8");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
        var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);

        // Six triangles: the fan fallback would give eight with a reversed one.
        Assert.Equal(18, mesh.Indices.Count);
        // Doubled coordinates keep the notch point (0.5, h / 2) integral.
        static System.Numerics.BigInteger Big(double v) => new System.Numerics.BigInteger(v) * 2;
        var triangles = new List<(System.Numerics.BigInteger X, System.Numerics.BigInteger Y)[]>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            triangles.Add(new[] {
                (Big(mesh.Vertices[mesh.Indices[i]].X), Big(mesh.Vertices[mesh.Indices[i]].Y)),
                (Big(mesh.Vertices[mesh.Indices[i + 1]].X), Big(mesh.Vertices[mesh.Indices[i + 1]].Y)),
                (Big(mesh.Vertices[mesh.Indices[i + 2]].X), Big(mesh.Vertices[mesh.Indices[i + 2]].Y)),
            });
        }
        static System.Numerics.BigInteger Orient((System.Numerics.BigInteger X, System.Numerics.BigInteger Y) a,
            (System.Numerics.BigInteger X, System.Numerics.BigInteger Y) b, (System.Numerics.BigInteger X, System.Numerics.BigInteger Y) c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        // Every triangle keeps the outline's counter-clockwise winding.
        System.Numerics.BigInteger total = 0;
        foreach (var t in triangles)
        {
            var twice = Orient(t[0], t[1], t[2]);
            Assert.True(twice > 0);
            total += twice;
        }
        // Outline area is 4mh - h; doubled coordinates scale the cross products by 4.
        var mBig = System.Numerics.BigInteger.One << 54;
        var hBig = System.Numerics.BigInteger.One << 1000;
        Assert.Equal(8 * (4 * mBig * hBig - hBig), total);

        // The notch point (0.5, h / 2) lies outside every triangle, so the notch stays empty.
        var notch = (X: new System.Numerics.BigInteger(1), Y: hBig);
        foreach (var t in triangles)
        {
            bool inside = Orient(t[0], t[1], notch) > 0 && Orient(t[1], t[2], notch) > 0 && Orient(t[2], t[0], notch) > 0;
            Assert.False(inside);
        }
    }

    [Theory]
    [InlineData(54)]
    [InlineData(520)]
    public void Load_TriangulatesNotchWhoseReflexTurnRoundsToZero(int exponent)
    {
        // Subtracting the first corner maps the notch tip onto the line between its neighbours, so the rounded turn is zero.
        // No two corners coincide, so only the uncertain turn can route this face to the exact clipper.
        double m = Math.ScaleB(1.0, exponent);
        AssertClipsNotch([(-m, -m), (m, -m), (m, m), (m / 2, m / 2), (0, -1), (-m / 2, -m / 2)]);
    }

    [Theory]
    [InlineData(54)]
    [InlineData(56)]
    [InlineData(520)]
    public void Load_TriangulatesNotchWhenRoundingCancelsTheWholeArea(int exponent)
    {
        // The huge corners cancel in both rounded area sums, although the exact face has area and a reflex corner.
        double m = Math.ScaleB(1.0, exponent);
        AssertClipsNotch([(-m, -m), (-1, -3), (0, -1), (1, -1), (m, m), (0, 2)]);
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(53, 0)]
    [InlineData(53, 500)]
    public void Load_RejectsRoundedClipThatReversesAnAuthoredTriangle(int exponent, int scale)
    {
        // From B, the rounded clip completes but its final triangle EFA faces backwards in the original outline.
        double m = Math.ScaleB(1.0, exponent);
        (double X, double Y)[] outline = [(-m, -m + 4), (m, -m), (m, m), (m / 2, m / 2), (1, -3), (-m / 2, -m / 2)];
        AssertClipsNotch(outline.Select(p => (Math.ScaleB(p.X, scale), Math.ScaleB(p.Y, scale))).ToArray());
    }

    [Fact]
    public void Load_TriangulatesNotchWhoseTurnDiffersOnlyInTheLastBits()
    {
        // The differences are exact, but both products of the reflex turn round to the same double.
        double n = Math.ScaleB(1.0, 27);
        AssertClipsNotch([(0, 0), (n, n - 1), (2 * n + 1, 2 * n - 1), (2 * n + 1, 0)]);
    }

    // Loads the outline from every start in both windings and compares the triangles with it exactly.
    // Every coordinate must be an integer, which binary64 and BigInteger then both hold exactly.
    private static void AssertClipsNotch((double X, double Y)[] outline)
    {
        var obj = new StringBuilder();
        foreach (var (x, y) in outline) obj.AppendLine(FormattableString.Invariant($"v {x:R} {y:R} 0"));
        int header = obj.Length;

        var ring = outline.Select(p => (X: new BigInteger(p.X), Y: new BigInteger(p.Y))).ToArray();
        BigInteger shoelace = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            shoelace += a.X * b.Y - a.Y * b.X;
        }

        foreach (int sign in new[] { 1, -1 })
        {
            for (int start = 0; start < outline.Length; start++)
            {
                obj.Length = header;
                obj.Append('f');
                for (int i = 0; i < outline.Length; i++)
                    obj.Append(' ').Append(1 + (start + sign * i + outline.Length) % outline.Length);
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
                var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);

                // A reversed fan triangle would appear as a sign flip below.
                Assert.Equal(3 * (outline.Length - 2), mesh.Indices.Count);
                BigInteger total = 0;
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    (BigInteger X, BigInteger Y) Point(int k)
                    {
                        var v = mesh.Vertices[mesh.Indices[k]];
                        return (new BigInteger(v.X), new BigInteger(v.Y));
                    }

                    var area = Cross(Point(i), Point(i + 1), Point(i + 2));
                    Assert.Equal(sign * shoelace.Sign, area.Sign);
                    total += BigInteger.Abs(area);
                }
                Assert.Equal(BigInteger.Abs(shoelace), total);
            }
        }
    }

    [Theory]
    // Split straight edges, with a control that has the same corner count and no straight turn.
    [InlineData("0 1|0 0|1 0|2 0|2 1", "0 1|0 0|1 -0.25|2 0|2 1")]
    [InlineData("0 2|0 0|1 1|2 2|2 3", "0 2|0 0|1 0.5|2 2|2 3")]
    [InlineData("0.125 0|1.1 0|1.1 1.1|0.2 0.2|0.1 0.1", "0.125 0|1.1 0|1.1 1.1|0.2 0.3|0.1 0.1")]
    // A face with no area, whose rounded projections are both empty.
    [InlineData("0 0|1 1|2 2|3 3", "0 0|1 0|1 1|0 1")]
    [InlineData("0.1 0.1|0.2 0.2|1.1 1.1|2.1 2.1", "0 0|1 0|1 1|0 1")]
    [InlineData("0.1 -0.1|0.2 -0.2|1.1 -1.1|2.1 -2.1", "0 0|1 0|1 1|0 1")]
    // A short edge parallel to the dropped axis becomes a point by projection, not by rounding.
    [InlineData("0 0 0|0 0 0.1|1 0 0|0 1 0", "0 0|1 0|1 1|0 1")]
    [InlineData("0 0 0|0.1 0 0|0 1 0|0 0 1", "0 0|1 0|1 1|0 1")]
    [InlineData("0 0 0|0 0.1 0|0 0 1|1 0 0", "0 0|1 0|1 1|0 1")]
    public void Load_DoesNotRunExactArithmeticForProvablyStraightTurns(string face, string control)
    {
        static long Allocated(string face)
        {
            var corners = face.Split('|');
            var obj = new StringBuilder();
            foreach (var corner in corners)
                obj.Append("v ").Append(corner).Append(corner.Count(c => c == ' ') == 1 ? " 0\n" : "\n");
            int header = obj.Length;
            var record = "f " + string.Join(' ', Enumerable.Range(1, corners.Length)) + "\n";
            for (int i = 0; i < 1000; i++) obj.Append(record);
            var bytes = Encoding.UTF8.GetBytes(obj.ToString());
            ObjSceneReader.Load(new MemoryStream(bytes));

            long before = GC.GetAllocatedBytesForCurrentThread();
            var mesh = Assert.Single(ObjSceneReader.Load(new MemoryStream(bytes)).Geometries);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(3000 * (corners.Length - 2), mesh.Indices.Count);
            obj.Length = header;
            for (int i = 2; i < corners.Length; i++) obj.Append("f 1 ").Append(i).Append(' ').Append(i + 1).Append('\n');
            using var fan = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
            var expected = Assert.Single(ObjSceneReader.Load(fan).Geometries);
            Assert.Equal(expected.Vertices, mesh.Vertices);
            Assert.Equal(Enumerable.Range(0, 1000).SelectMany(_ => expected.Indices), mesh.Indices);
            return allocated;
        }

        // The exact clipper's arbitrary-precision numbers would multiply the allocations of the plain fan.
        Assert.InRange(Allocated(face), 0, Allocated(control) * 3 / 2);
    }

    [Fact]
    public void Load_ChecksNonadjacentProjectedCornersOfSmallConcaveFaces()
    {
        // Both V-notch mouths project onto nonadjacent corners, which the adjacent-only check misses.
        // Without the exact retry, a fan from the first corner reverses two triangles and covers both notches.
        double m = Math.ScaleB(1.0, 54);
        (double X, double Y)[] outline =
        [
            (-m, -m), (m, -m), (m, 0), (3 * m / 4, 0.5), (m, 1), (m, m), (1, m), (0, m / 2), (0, m), (-m, m),
        ];
        var obj = new StringBuilder();
        foreach (var (x, y) in outline)
            obj.AppendLine(FormattableString.Invariant($"v {x:R} {y:R} 0"));
        int header = obj.Length;

        // Doubled coordinates keep the half-unit corners integral; the doubled total is 4 * (8m^2 - 3m/4).
        var expectedTotal = (BigInteger.One << 113) - 3 * (BigInteger.One << 54);
        // Points inside each notch, in doubled coordinates: (7m/8, 1/2) and (1/2, 7m/8).
        var notchA = (X: new BigInteger(7) << 52, Y: BigInteger.One);
        var notchB = (X: BigInteger.One, Y: new BigInteger(7) << 52);

        foreach (int sign in new[] { 1, -1 })
        {
            for (int start = 0; start < outline.Length; start++)
            {
                obj.Length = header;
                obj.Append('f');
                for (int i = 0; i < outline.Length; i++)
                    obj.Append(' ').Append(1 + (start + sign * i + outline.Length) % outline.Length);
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
                var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);
                Assert.Equal(24, mesh.Indices.Count);

                (BigInteger X, BigInteger Y) Doubled(int index)
                {
                    var v = mesh.Vertices[index];
                    return (new BigInteger(Math.ScaleB(v.X, 1)), new BigInteger(Math.ScaleB(v.Y, 1)));
                }

                BigInteger total = 0;
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = Doubled(mesh.Indices[i]);
                    var b = Doubled(mesh.Indices[i + 1]);
                    var c = Doubled(mesh.Indices[i + 2]);
                    var area = Cross(a, b, c);
                    Assert.Equal(sign, area.Sign);
                    total += BigInteger.Abs(area);
                    Assert.False(StrictlyInside(a, b, c, notchA, sign));
                    Assert.False(StrictlyInside(a, b, c, notchB, sign));
                }
                Assert.Equal(expectedTotal, total);
            }
        }
    }

    [Fact]
    public void Load_ChecksNotchMouthsWhenScalingRoundsNarrowWidthsToZero()
    {
        // Scaling by the outer extent rounds the 2^-100 notch widths to zero, so the scaled corners collapse
        // even though the authored corners are distinct.
        double m = Math.ScaleB(1.0, 1020), h = m, w = Math.ScaleB(1.0, -100);
        (double X, double Y)[] outline =
        [
            (-m, -h), (m, -h), (m, 0), (3 * m / 4, 0), (3 * m / 4, w), (m, w),
            (m, h), (w, h), (w, h / 2), (0, h / 2), (0, h), (-m, h),
        ];
        var obj = new StringBuilder();
        foreach (var (x, y) in outline)
            obj.AppendLine(FormattableString.Invariant($"v {x:R} {y:R} 0"));
        int header = obj.Length;

        // Twice the area is 8mh - mw/2 - wh. Each coordinate is scaled by 2^1100 here, so cross products scale by 2^2200.
        var expectedTotal = (BigInteger.One << 4243) - (BigInteger.One << 3119) - (BigInteger.One << 3120);
        // Points inside each notch: (7m/8, w/2) and (w/2, 3h/4).
        var notchA = (X: Scaled(Math.ScaleB(7.0, 1017)), Y: Scaled(w / 2));
        var notchB = (X: Scaled(w / 2), Y: Scaled(Math.ScaleB(3.0, 1018)));

        foreach (int sign in new[] { 1, -1 })
        {
            for (int start = 0; start < outline.Length; start++)
            {
                obj.Length = header;
                obj.Append('f');
                for (int i = 0; i < outline.Length; i++)
                    obj.Append(' ').Append(1 + (start + sign * i + outline.Length) % outline.Length);
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
                var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);
                Assert.Equal(30, mesh.Indices.Count);

                (BigInteger X, BigInteger Y) Exact(int index)
                {
                    var v = mesh.Vertices[index];
                    return (Scaled(v.X), Scaled(v.Y));
                }

                BigInteger total = 0;
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = Exact(mesh.Indices[i]);
                    var b = Exact(mesh.Indices[i + 1]);
                    var c = Exact(mesh.Indices[i + 2]);
                    var area = Cross(a, b, c);
                    Assert.Equal(sign, area.Sign);
                    total += BigInteger.Abs(area);
                    Assert.False(StrictlyInside(a, b, c, notchA, sign));
                    Assert.False(StrictlyInside(a, b, c, notchB, sign));
                }
                Assert.Equal(expectedTotal, total);
            }
        }
    }

    // Exact value of x * 2^1100 for a finite double; the test outlines keep exponents in [-1048, 1023].
    private static BigInteger Scaled(double x)
    {
        if (x == 0) return BigInteger.Zero;
        int e = Math.ILogB(x);
        return new BigInteger(Math.ScaleB(x, 52 - e)) << (e + 1048);
    }

    private static BigInteger Cross((BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b,
        (BigInteger X, BigInteger Y) c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    // True when p lies strictly inside triangle abc, whose orientation is `sign`.
    private static bool StrictlyInside((BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b,
        (BigInteger X, BigInteger Y) c, (BigInteger X, BigInteger Y) p, int sign) =>
        sign * Cross(a, b, p) > 0 && sign * Cross(b, c, p) > 0 && sign * Cross(c, a, p) > 0;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Load_TriangulatesConcaveFaceWithoutFillingTheNotch(bool reverse, bool closed)
    {
        // The 4 x 4 outline has a 2 x 3 notch. The plane is tilted and offset.
        const string vertices = """
            v 10 20 30
            v 10 24 30
            v 14 24 38
            v 14 23 38
            v 11 23 32
            v 11 21 32
            v 14 21 38
            v 14 20 38
            """;
        string face = reverse ? "f -1 -2 -3 -4 -5 -6 -7 -8" : "f 1 2 3 4 5 6 7 8";
        if (closed) face += reverse ? " 8" : " -8";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(vertices + "\n" + face));

        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(8, geometry.Vertices.Count);
        Assert.Equal(18, geometry.Indices.Count);
        double area = 0;
        var normal = new Vector3d(2, 0, -1);
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            double signedArea = Vector3d.Dot(Vector3d.Cross(b - a, c - a), normal) / 10;
            Assert.True(reverse ? signedArea < 0 : signedArea > 0);
            area += Math.Abs(signedArea);
        }
        Assert.Equal(10, area, 12);
    }

    [Theory]
    [InlineData("-3/-4/-2", 3)]
    [InlineData("1/4/1", 6)]
    [InlineData("1/1/2", 6)]
    public void Load_OnlyDropsAnExactClosingCorner(string last, int indices)
    {
        string obj = $"""
            v 0 0 0
            v 1 0 0
            v 0 1 0
            vt 0 0
            vt 1 0
            vt 0 1
            vt 1 1
            vn 0 0 1
            vn 0 0 -1
            f 1/1/1 2/2/1 3/3/1 {last}
            """;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var mesh = Assert.Single(ObjSceneReader.Load(input).Geometries);
        Assert.Equal(indices, mesh.Indices.Count);
        Assert.Equal(indices == 3 ? 3 : 4, mesh.Vertices.Count);
        Assert.NotNull(mesh.UVs);
        Assert.NotNull(mesh.Normals);
    }

    [Fact]
    public void Load_PreservesMixedPrimitivesAndCompactsEachTopology()
    {
        const string obj = """
            v 1 2 3
            v 4 6 8
            v 9 10 11
            v 1000 1000 1000
            o Mixed
            l 1 2 3
            p -2 1
            f 1 2 3
            v 20 21 22
            g Line
            l -4/1 -3/2
            o Points
            p -1 2
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        Assert.Equal(["Mixed", "Line", "Points"], scene.Elements.Select(e => e.Name));
        var mixed = scene.Instances.Where(i => i.ElementId == scene.Elements[0].Id)
            .Select(i => scene.Geometries.Single(g => g.Id == i.GeometryId)).ToDictionary(g => g.Topology);
        Assert.Equal(3, mixed.Count);
        Assert.Equal([new(1, 2, 3), new(4, 6, 8), new(9, 10, 11)], mixed[SceneTopology.Triangles].Vertices);
        Assert.Equal([0, 1, 2], mixed[SceneTopology.Triangles].Indices);
        Assert.Equal([new(1, 2, 3), new(4, 6, 8), new(9, 10, 11)], mixed[SceneTopology.Lines].Vertices);
        Assert.Equal([0, 1, 1, 2], mixed[SceneTopology.Lines].Indices);
        Assert.Equal([new(9, 10, 11), new(1, 2, 3)], mixed[SceneTopology.Points].Vertices);
        Assert.Equal([0, 1], mixed[SceneTopology.Points].Indices);
        var line = scene.Geometries.Single(g => g.Id == Assert.Single(scene.Instances, i => i.ElementId == scene.Elements[1].Id).GeometryId);
        Assert.Equal(SceneTopology.Lines, line.Topology);
        Assert.Equal([new(4, 6, 8), new(9, 10, 11)], line.Vertices);
        Assert.Equal([0, 1], line.Indices);
        var points = scene.Geometries.Single(g => g.Id == Assert.Single(scene.Instances, i => i.ElementId == scene.Elements[2].Id).GeometryId);
        Assert.Equal(SceneTopology.Points, points.Topology);
        Assert.Equal([new(20, 21, 22), new(4, 6, 8)], points.Vertices);
        Assert.Equal([0, 1], points.Indices);
    }

    [Theory]
    [InlineData("f", SceneTopology.Triangles, new[] { 0, 1, 2, 0, 2, 3 })]
    [InlineData("l", SceneTopology.Lines, new[] { 0, 1, 1, 2, 2, 3 })]
    [InlineData("p", SceneTopology.Points, new[] { 0, 1, 2, 3 })]
    public void Load_ReadsContinuedPrimitiveRecords(string record, SceneTopology topology, int[] indices)
    {
        string obj = $$"""
            v 0 0 0
            v 1 0 0
            v 1 1 0
            v 0 1 0
            o Continued
            {{record}} -4 \
                -3 -2 \
                -1
            g Following
            p 1
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));

        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        Assert.Equal(["Continued", "Following"], scene.Elements.Select(element => element.Name));
        var geometry = scene.Geometries[0];
        Assert.Equal(topology, geometry.Topology);
        Assert.Equal([Vector3d.Zero, Vector3d.UnitX, new(1, 1, 0), Vector3d.UnitY], geometry.Vertices);
        Assert.Equal(indices, geometry.Indices);
        Assert.Equal(SceneTopology.Points, scene.Geometries[1].Topology);
    }

    [Theory]
    [InlineData("f 1 2 3 \\", "4")]
    [InlineData("f\\", "1 2 3 4")]
    public void Load_ContinuedFaceKeepsVerticesBeyondFirstTriangle(string firstLine, string continuation)
    {
        string obj = $$"""
            v 0 0 0
            v 2 0 0
            v 2 1 0
            v 0 1 0
            {{firstLine}}
              {{continuation}}
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));

        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([new(0, 0, 0), new(2, 0, 0), new(2, 1, 0), new(0, 1, 0)], geometry.Vertices);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
    }

    [Theory]
    [InlineData("v 1 \\", "2 \\")]
    [InlineData("v\\", "1 2 \\")]
    public void Load_ContinuedVertexKeepsItsOrdinalAndCoordinates(string firstLine, string secondLine)
    {
        string obj = $$"""
            {{firstLine}}
                {{secondLine}}
                3
            v 4 5 6
            v 7 8 10
            o Triangle
            f -3 -2 -1
            g FirstVertex
            p 1
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        Assert.Equal(["Triangle", "FirstVertex"], scene.Elements.Select(element => element.Name));
        Assert.Equal([new(1, 2, 3), new(4, 5, 6), new(7, 8, 10)], scene.Geometries[0].Vertices);
        Assert.Equal([0, 1, 2], scene.Geometries[0].Indices);
        Assert.Equal(new Vector3d(1, 2, 3), Assert.Single(scene.Geometries[1].Vertices));
    }

    [Theory]
    [InlineData("v 0 0 0 # source folder C:\\")]
    [InlineData("v 0 \\\n0 0 # source folder C:\\")]
    [InlineData("v\\ # first vertex\n0 0 0")]
    public void Load_IgnoresInlineCommentsWhenReadingVertexContinuations(string firstVertex)
    {
        string obj = $$"""
            {{firstVertex}}
            v 1 0 0
            v 0 1 0
            f -3 -2 -1
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        var triangle = Assert.Single(scene.Geometries);
        Assert.Equal([Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], triangle.Vertices);
        Assert.Equal([0, 1, 2], triangle.Indices);
    }

    [Theory]
    [InlineData("l", SceneTopology.Lines)]
    [InlineData("p", SceneTopology.Points)]
    public void Load_ContinuesLineOrPointImmediatelyAfterKeyword(string record, SceneTopology topology)
    {
        string obj = $$"""
            v 1 2 3
            v 4 5 6
            {{record}}\
                -2 -1
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(topology, geometry.Topology);
        Assert.Equal([new(1, 2, 3), new(4, 5, 6)], geometry.Vertices);
        Assert.Equal([0, 1], geometry.Indices);
    }

    [Theory]
    [InlineData("v")]
    [InlineData("v # missing coordinate record")]
    [InlineData("v 1 2")]
    [InlineData("v 1 typo 3")]
    [InlineData("v 1 \\\n2")]
    public void Load_DoesNotShiftPositionIndicesWhenVertexCannotBeRead(string vertex)
    {
        string obj = $$"""
            v 0 0 0
            {{vertex}}
            v 0 1 0
            v 0 0 1
            f 1 2 3
            l 2 3
            p 2
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var error = Assert.Throws<InvalidDataException>(() => ObjSceneReader.Load(stream));
        Assert.Contains("OBJ vertex", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vn")]
    [InlineData("vn # missing normal")]
    [InlineData("vn 0 1")]
    [InlineData("vn 0 typo 1")]
    public void Load_UnusableNormalRecordsKeepTheirOrdinal(string normal)
    {
        string obj = $$"""
            v 0 0 0
            v 1 0 0
            v 0 1 0
            vn 0 0 1
            {{normal}}
            vn 0 1 0
            vn 1 0 0
            vt 0 0
            vt 1 0
            vt 0 1
            g First
            f 1/1/1 2/2/1 3/3/1
            g Missing
            f 1/1/2 2/2/2 3/3/2
            g After
            f 1/1/3 2/2/3 3/3/3
            g Relative
            f 1/1/-2 2/2/-2 3/3/-2
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));
        var scene = ObjSceneReader.Load(stream);

        Assert.Empty(scene.Validate());
        Assert.Equal(4, scene.Geometries.Count);
        Assert.Equal([Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ], scene.Geometries[0].Normals);
        Assert.Null(scene.Geometries[1].Normals);
        Assert.Equal([Vector3d.UnitY, Vector3d.UnitY, Vector3d.UnitY], scene.Geometries[2].Normals);
        Assert.Equal(scene.Geometries[2].Normals, scene.Geometries[3].Normals);
        Assert.All(scene.Geometries, mesh =>
        {
            Assert.Equal([Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], mesh.Vertices);
            Assert.Equal([new Vector2d(0, 0), new Vector2d(1, 0), new Vector2d(0, 1)], mesh.UVs);
        });
    }

    [Theory]
    [InlineData(3)]
    [InlineData(256)]
    [InlineData(257)]
    public void Load_WhitespaceAndRelativeCornersKeepAllFanIndices(int count)
    {
        var vertices = Enumerable.Range(0, count).Select(i => new Vector3d(i, i * i, 0)).ToArray();
        var obj = new StringBuilder();
        foreach (var vertex in vertices)
            obj.AppendLine(FormattableString.Invariant($"v\t{vertex.X}  {vertex.Y}\t0 # vertex"));
        for (int i = 0; i < count; i++)
            obj.AppendLine(FormattableString.Invariant($"vt {i}  \t"));
        obj.AppendLine("vn\t0 0 2");
        obj.Append('f');
        for (int i = 0; i < count; i++)
            obj.Append(FormattableString.Invariant($"\t{i - count}/{i - count}/-1  "));
        obj.AppendLine("# face");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));

        var triangle = Assert.Single(ObjSceneReader.Load(input).Geometries);
        Assert.Equal(vertices, triangle.Vertices);
        Assert.Equal(Enumerable.Range(2, count - 2).SelectMany(i => new[] { 0, i - 1, i }), triangle.Indices);
        Assert.Equal(Enumerable.Range(0, count).Select(i => new Vector2d(i, 0)), triangle.UVs);
        Assert.Equal(Enumerable.Repeat(Vector3d.UnitZ, count), triangle.Normals);
    }

    [Theory]
    [InlineData(256, true, false)]
    [InlineData(256, true, true)]
    [InlineData(257, false, false)]
    [InlineData(257, false, true)]
    public void Load_ConcaveFaceKeepsWindingUpToTheEarClippingLimit(int count, bool clipped, bool closed)
    {
        // The raised corner makes a notch, so a fan over the boundary reverses a triangle.
        var vertices = Enumerable.Range(0, count)
            .Select(i => new Vector3d(i, i == 128 ? 30001 : i * i, 0))
            .ToArray();
        var obj = new StringBuilder();
        foreach (var vertex in vertices)
            obj.AppendLine(FormattableString.Invariant($"v {vertex.X} {vertex.Y} 0"));
        obj.Append('f');
        for (int i = 1; i <= count; i++)
            obj.Append(FormattableString.Invariant($" {i}"));
        if (closed) obj.Append(" 1");
        obj.AppendLine();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));

        var geometry = Assert.Single(ObjSceneReader.Load(input).Geometries);
        Assert.Equal(count, geometry.Vertices.Count);
        if (!clipped)
        {
            Assert.Equal(vertices, geometry.Vertices);
            Assert.Equal(Enumerable.Range(2, count - 2).SelectMany(i => new[] { 0, i - 1, i }), geometry.Indices);
            return;
        }

        double area = 0;
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            double triangleArea = Vector3d.Cross(b - a, c - a).Z / 2;
            Assert.True(triangleArea > 0);
            area += triangleArea;
        }
        double outlineArea = 0;
        for (int i = 0; i < count; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % count];
            outlineArea += (a.X * b.Y - b.X * a.Y) / 2;
        }
        Assert.Equal(outlineArea, area, 6);
    }

    [Fact]
    public void Load_RejectsOutOfRangeVertexBehindARepeatedClosingCorner()
    {
        // The relative -4 resolves to a negative vertex, so the only triangle naming vertex 99
        // is the one that a closing corner would otherwise discard.
        const string small = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3 -4 99 1\n";
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(small)))
            Assert.Throws<InvalidDataException>(() => ObjSceneReader.Load(stream));

        // Same sequence on a face above the ear-clipping limit, using the streaming path.
        var streaming = new StringBuilder("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2");
        for (int i = 0; i < 254; i++) streaming.Append(" 3");
        streaming.Append(" -4 99 1\n");
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(streaming.ToString()));
        Assert.Throws<InvalidDataException>(() => ObjSceneReader.Load(input));
    }

    [Fact]
    public void Load_RejectsOutOfRangeFirstCornerBehindARepeatedClosingCorner()
    {
        // 258 corners: the first corner (99) is out of range and repeats as the closing corner.
        // The predecessor (2) is valid, so only the first corner can make the check fail.
        var face = new StringBuilder("f 99");
        for (int i = 0; i < 255; i++) face.Append(" -4");
        face.Append(" 2 99\n");
        string obj = "v 0 0 0\nv 1 0 0\nv 0 1 0\n" + face;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(obj));

        Assert.Throws<InvalidDataException>(() => ObjSceneReader.Load(input));
    }

    [Fact]
    public void Load_RejectsAnUnfinishedPrimitiveContinuation()
    {
        const string obj = "v 0 0 0\nv 1 0 0\nl 1 2 \\";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(obj));

        Assert.Throws<InvalidDataException>(() => ObjSceneReader.Load(stream));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_RoundTripsPlacedLinesAndPoints(bool indexed)
    {
        var scene = new SceneDocument();
        Vector3d[] vertices = [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ];
        scene.AddMesh("Lines", vertices, indexed ? [2, 0, 1, 2] : []);
        scene.Geometries[0].Topology = SceneTopology.Lines;
        scene.AddMesh("Points", vertices, indexed ? [3, 1, 3] : []);
        scene.Geometries[1].Topology = SceneTopology.Points;
        var offset = new Vector3d(10, 20, 30);
        foreach (var instance in scene.Instances)
            instance.Transform = new(Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, offset);
        using var writer = new StringWriter();
        ObjSceneWriter.Write(scene, writer);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(writer.ToString()));

        var loaded = ObjSceneReader.Load(input);

        Assert.Empty(loaded.Validate());
        Assert.Equal(["Lines", "Points"], loaded.Elements.Select(e => e.Name));
        Assert.Equal([SceneTopology.Lines, SceneTopology.Points], loaded.Geometries.Select(g => g.Topology));
        int[] lineIndices = indexed ? [2, 0, 1, 2] : [0, 1, 2, 3];
        int[] pointIndices = indexed ? [3, 1, 3] : [0, 1, 2, 3];
        Assert.Equal(lineIndices.Select(i => vertices[i] + offset), loaded.Geometries[0].Indices.Select(i => loaded.Geometries[0].Vertices[i]));
        Assert.Equal(pointIndices.Select(i => vertices[i] + offset), loaded.Geometries[1].Indices.Select(i => loaded.Geometries[1].Vertices[i]));
    }
}
