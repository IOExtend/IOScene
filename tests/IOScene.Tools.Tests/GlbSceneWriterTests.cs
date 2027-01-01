using System.Buffers.Binary;
using System.Collections;
using System.Text;
using System.Text.Json;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbSceneWriterTests
{
    [Fact]
    public void Write_PreservesHierarchyAndSharesGeometryAcrossMirroredPlacements()
    {
        var scene = new SceneDocument { Title = "Test" };
        var element = scene.AddMesh("Panel", [new(1, 2, 3), new(2, 2, 3), new(1, 3, 3)], [0, 1, 2]);
        scene.Elements.Add(new SceneElement { Id = 7, ModelId = element.ModelId, Name = "Assembly" });
        element.ParentId = 7;
        element.SourceId = "panel-id";
        scene.Instances.Add(new SceneInstance
        {
            ElementId = element.Id,
            GeometryId = scene.Geometries[0].Id,
            Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new(10, 20, 30)),
        });

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out int binStart);
        var root = json.RootElement;
        Assert.Single(root.GetProperty("meshes").EnumerateArray());
        var nodes = root.GetProperty("nodes");
        Assert.Equal(2, nodes[0].GetProperty("children")[0].GetInt32());
        Assert.Equal(1, nodes[2].GetProperty("children")[0].GetInt32());
        Assert.Equal("panel-id", nodes[1].GetProperty("extras").GetProperty("sourceId").GetString());
        var children = nodes[1].GetProperty("children");
        Assert.Equal(2, children.GetArrayLength());
        Assert.All(children.EnumerateArray(), child => Assert.Equal(0, nodes[child.GetInt32()].GetProperty("mesh").GetInt32()));
        var mirror = nodes[children[1].GetInt32()].GetProperty("matrix");
        Assert.Equal(-1, mirror[0].GetDouble());
        Assert.Equal(30, mirror[14].GetDouble());
        Assert.Equal(1, nodes[0].GetProperty("matrix")[9].GetDouble());
        Assert.Equal(-1, nodes[0].GetProperty("matrix")[6].GetDouble());
        Assert.Equal(1, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(binStart)));
        Assert.Equal(2, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(binStart + 4)));
        Assert.Equal(3, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(binStart + 8)));
    }

    [Fact]
    public void Write_MateriallessTrianglesUseSharedDoubleSidedGltfDefault()
    {
        var scene = new SceneDocument();
        var panel = scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.AddMesh("Other panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.AddMesh("Colored panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2], new RgbaColor(255, 0, 0));
        scene.AddMesh("Line", [Vector3d.Zero, Vector3d.UnitX], [0, 1]);
        scene.Geometries[^1].Topology = SceneTopology.Lines;
        scene.AddMesh("Point", [Vector3d.Zero], [0]);
        scene.Geometries[^1].Topology = SceneTopology.Points;
        scene.Instances.Add(new SceneInstance
        {
            ElementId = panel.Id,
            GeometryId = scene.Geometries[0].Id,
            Transform = new(Vector3d.UnitX, -Vector3d.UnitY, Vector3d.UnitZ, new(0, 2, 0)),
        });

        using var json = ReadJson(Export(scene), out _);
        var root = json.RootElement;
        var materials = root.GetProperty("materials");
        Assert.Equal(2, materials.GetArrayLength());
        var meshes = root.GetProperty("meshes");
        var first = meshes[0].GetProperty("primitives")[0].GetProperty("material").GetInt32();
        Assert.Equal(first, meshes[1].GetProperty("primitives")[0].GetProperty("material").GetInt32());
        var fallback = materials[first];
        Assert.True(fallback.GetProperty("doubleSided").GetBoolean());
        // Keep the implicit glTF PBR defaults (opaque white, roughness and metalness 1).
        Assert.Single(fallback.EnumerateObject());
        var colored = materials[meshes[2].GetProperty("primitives")[0].GetProperty("material").GetInt32()];
        Assert.True(colored.GetProperty("doubleSided").GetBoolean());
        Assert.Equal(1, colored.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[0].GetDouble());
        Assert.False(meshes[3].GetProperty("primitives")[0].TryGetProperty("material", out _));
        Assert.False(meshes[4].GetProperty("primitives")[0].TryGetProperty("material", out _));
        Assert.Equal(5, meshes.GetArrayLength());
        var nodes = root.GetProperty("nodes");
        Assert.Equal(2, nodes[1].GetProperty("children").GetArrayLength());
        Assert.All(nodes[1].GetProperty("children").EnumerateArray(), child =>
            Assert.Equal(0, nodes[child.GetInt32()].GetProperty("mesh").GetInt32()));
    }

    [Theory]
    [InlineData(1000000.125, 2000000.0625, -3000000.125)]
    [InlineData(16777216.125, -16777216.375, 0.125)]
    public void Write_PreservesGeoreferencedPlacementAndSharedMesh(double x, double y, double z)
    {
        var scene = new SceneDocument();
        var element = scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        var first = new Vector3d(x, y, z);
        var second = first + new Vector3d(0.125, 0, 0);
        scene.Instances[0].Transform = new(Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, first);
        scene.Instances.Add(new SceneInstance
        {
            ElementId = element.Id,
            GeometryId = scene.Geometries[0].Id,
            Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, second),
        });

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out _);
        var nodes = json.RootElement.GetProperty("nodes");
        var placements = nodes.EnumerateArray().Where(node => node.TryGetProperty("mesh", out _)).ToArray();
        Assert.Equal(first.X, placements[0].GetProperty("matrix")[12].GetDouble());
        Assert.Equal(first.Y, placements[0].GetProperty("matrix")[13].GetDouble());
        Assert.Equal(first.Z, placements[0].GetProperty("matrix")[14].GetDouble());
        Assert.Equal(second.X, placements[1].GetProperty("matrix")[12].GetDouble());
        Assert.Single(json.RootElement.GetProperty("meshes").EnumerateArray());

        using var input = new MemoryStream(bytes);
        var restored = GlbSceneReader.Load(input);
        Assert.Empty(restored.Validate());
        Assert.Single(restored.Geometries);
        Assert.Equal(first, restored.Instances[0].Transform!.Value.Translation);
        Assert.Equal(second, restored.Instances[1].Transform!.Value.Translation);
        Assert.Equal(-Vector3d.UnitX, restored.Instances[1].Transform!.Value.XAxis);
        Assert.Equal(new Vector3d(0.125, 0, 0), restored.Instances[1].Transform!.Value.Translation - restored.Instances[0].Transform!.Value.Translation);
    }

    [Fact]
    public void Write_KeepsDoublePrecisionInRotationAndScaleMatrix()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        const double angle = 0.43;
        var x = new Vector3d(Math.Cos(angle), Math.Sin(angle), 0) * 1.125;
        var y = new Vector3d(-Math.Sin(angle), Math.Cos(angle), 0) * 0.75;
        var z = new Vector3d(0, 0, 0.123456789123);
        var transform = new Transform3d(x, y, z, new Vector3d(7.125, 8.25, 9.5));
        scene.Instances[0].Transform = transform;

        using var input = new MemoryStream(Export(scene));
        var restored = GlbSceneReader.Load(input);
        Assert.Equal(transform, Assert.Single(restored.Instances).Transform!.Value);
    }

    [Fact]
    public void Write_RemovesToleratedShearSoNodeDecomposesToRotationAndScale()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        var x = new Vector3d(1, 1, 0);
        var y = new Vector3d(-1, 1.000000019, 0);
        var z = Vector3d.UnitZ;
        var translation = new Vector3d(0, 0, 0);
        scene.Instances[0].Transform = new(x, y, z, translation);

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out _);
        var node = json.RootElement.GetProperty("nodes")[2];
        var m = node.GetProperty("matrix").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        Vector3d Column(int i) => new(m[4 * i], m[4 * i + 1], m[4 * i + 2]);
        var cx = Column(0);
        var cy = Column(1);
        var cz = Column(2);

        // Normalized columns must be orthonormal so a TRS decomposition is exact.
        var rx = cx / cx.Length;
        var ry = cy / cy.Length;
        var rz = cz / cz.Length;
        Assert.True(Math.Abs(Vector3d.Dot(rx, ry)) < 1e-12);
        Assert.True(Math.Abs(Vector3d.Dot(rx, rz)) < 1e-12);
        Assert.True(Math.Abs(Vector3d.Dot(ry, rz)) < 1e-12);
        Assert.True(Math.Abs(Vector3d.Dot(Vector3d.Cross(rx, ry), rz) - 1) < 1e-12);

        // Vertex readback: the written matrix must place (0, 1048576, 0) where the
        // orthogonalized input basis places it, within a nanometre.
        var vertex = new Vector3d(0, 1048576, 0);
        var written = cx * vertex.X + cy * vertex.Y + cz * vertex.Z;
        var ux = x / x.Length;
        var orthogonalY = y - ux * Vector3d.Dot(y, ux);
        var expected = translation + orthogonalY * vertex.Y;
        Assert.True((written - expected).Length < 1e-9);
        Assert.True(Math.Abs(Vector3d.Dot(cx, cy)) < 1e-12 * cx.Length * cy.Length);
    }

    [Fact]
    public void Write_KeepsExactlyOrthogonalNonAxisBasisAndCancellingTranslation()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        var x = new Vector3d(1, 3, 7);
        var y = new Vector3d(3, -1, 0) * Math.ScaleB(1, 31);
        var z = new Vector3d(7, 21, -10);
        var vertex = new Vector3d(0, Math.ScaleB(1, 20), 0);
        var translation = -(y * vertex.Y);
        scene.Instances[0].Transform = new(x, y, z, translation);

        using var json = ReadJson(Export(scene), out _);
        var m = json.RootElement.GetProperty("nodes")[2].GetProperty("matrix").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        Vector3d Column(int i) => new(m[4 * i], m[4 * i + 1], m[4 * i + 2]);

        // Exact input axes must be written unchanged, not rounded by a projection.
        Assert.Equal(x, Column(0));
        Assert.Equal(y, Column(1));
        Assert.Equal(z, Column(2));
        // The vertex must stay at its original transformed position, so the translation cancels it exactly.
        var world = Column(0) * vertex.X + Column(1) * vertex.Y + Column(2) * vertex.Z + new Vector3d(m[12], m[13], m[14]);
        Assert.Equal(Vector3d.Zero, world);
    }

    [Theory]
    [InlineData(1.000000019, 1048576, true)]
    [InlineData(1, 1048576, true)] // exactly orthogonal control
    [InlineData(1.000000019, 1, false)] // near-origin control
    public void Write_KeepsPlacedPanelCornerWhenUnusedAxisIsSheared(double xy, double offset, bool cancel)
    {
        var y = new Vector3d(-1, 1, 0);
        var vertex = new Vector3d(0, offset, 0);
        var transform = new Transform3d(new Vector3d(1, xy, 0), y, Vector3d.UnitZ,
            cancel ? -(y * offset) : Vector3d.Zero);
        AssertPlacedCornerInBothReadbacks(transform, vertex, vertex + Vector3d.UnitY, Vector3d.UnitZ, 1e-7);
    }

    [Theory]
    [InlineData(1e-200, 1)] // too short to have a length, so never checked for shear
    [InlineData(1.7e-162, 1.2e-8)] // squared length rounds up to a positive subnormal
    [InlineData(1e-46, 0)]
    public void Write_StoresAxisThatNarrowsToZeroAsZeroScale(double length, double shear)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Instances[0].Transform = new(new Vector3d(length, 0, 0), new Vector3d(shear, 1, 0), Vector3d.UnitZ, Vector3d.Zero);

        using var json = ReadJson(Export(scene), out _);
        var m = json.RootElement.GetProperty("nodes")[2].GetProperty("matrix").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        Assert.All(m, value => Assert.True(double.IsFinite(value)));
        Assert.Equal(new Vector3d(0, 0, 0), new Vector3d(m[0], m[1], m[2]));
    }

    [Theory]
    [InlineData(1e-45, 1)]
    [InlineData(1e-46, 1)] // narrows to zero as a float, but its direction is still sheared
    [InlineData(2.7e-162, 9e-9)] // squared length rounds down to a positive subnormal
    public void Write_RejectsShearOnAVeryShortAxis(double length, double shear)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Instances[0].Transform = new(new Vector3d(length, 0, 0), new Vector3d(shear, 1, 0), Vector3d.UnitZ, Vector3d.Zero);

        Assert.Throws<InvalidDataException>(() => Export(scene));
    }

    [Fact]
    public void Write_RejectsSuppliedBasisOutsideFiniteFloatRange()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        // The supplied Y.X rounds to infinity as a float, so it is rejected before any projection.
        double limit = (double)float.MaxValue + Math.ScaleB(1, 103);
        double d = Math.ScaleB(1, 100);
        scene.Instances[0].Transform = new(new Vector3d(1, 2, 0), new Vector3d(-limit, limit / 2 - d, 0), Vector3d.UnitZ, Vector3d.Zero);
        Assert.Throws<InvalidDataException>(() => Export(scene));
    }

    [Theory]
    [InlineData(1 - 1.0 / (1 << 26), 0)]
    [InlineData(1, (double)(1L << 50) * (1L << 50))]
    public void Write_CorrectsShorterAxisWhenProjectionWouldLeaveFloatRange(double xx, double shear)
    {
        // The supplied values are finite floats, but projecting Y against X would push Y.X out of range.
        double limit = (double)float.MaxValue + Math.ScaleB(1, 103);
        double large = limit - Math.ScaleB(1, 98);
        var y = new Vector3d(-large, large / 2 + shear, 0);

        var columns = ExportBasis(new Vector3d(xx, 2, 0), y, Vector3d.UnitZ);

        Assert.Equal(y, columns[1]);
        AssertOrthogonalInBothReadbacks(columns, new Vector3d(0, Math.ScaleB(1, -100), 0));
    }

    [Fact]
    public void Write_KeepsBasisOrthogonalWhenTwoAxesAreAtTheFloatLimit()
    {
        // Projecting either of X and Y against the other leaves the float range.
        double limit = (double)float.MaxValue + Math.ScaleB(1, 103);
        double large = limit - Math.ScaleB(1, 98);
        var x = new Vector3d(large, large / 2, large);
        var y = new Vector3d(large / 2 - large * Math.ScaleB(1, -26), large, -large);

        var columns = ExportBasis(x, y, new Vector3d(-2, 2, 1));

        Assert.True((columns[0] - x).Length < 1e-7 * x.Length);
        Assert.True((columns[1] - y).Length < 1e-7 * y.Length);
        AssertOrthogonalInBothReadbacks(columns, new Vector3d(0, Math.ScaleB(1, -100), 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // use every axis so the unused-axis preference cannot mask the fallback
    public void Write_TriesAnotherAxisOrderBeforeShorteningBasisAtFloatLimit(bool includeX)
    {
        double max = float.MaxValue;
        double large = max + Math.ScaleB(1, 103) - Math.ScaleB(1, 98);
        double offset = Math.ScaleB(1, -100);
        var x = new Vector3d(large, large / 2, large);
        var y = new Vector3d(max / 2, large, -large);
        var z = new Vector3d(-2.00000002, 2, 1);
        var corner = new Vector3d(0, offset, 0);
        var transform = new Transform3d(x, y, z, -(y * offset));
        var second = includeX ? Vector3d.UnitX * Math.ScaleB(1, -120) : Vector3d.Zero;
        AssertPlacedCornerInBothReadbacks(transform, corner, second, Vector3d.UnitZ, 1e-6);
    }

    [Fact]
    public void Write_RejectsPlacementBeyondFiniteFloatRange()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Instances[0].Transform = new(Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new Vector3d(1e40, 0, 0));
        Assert.Throws<InvalidDataException>(() => Export(scene));
    }

    [Fact]
    public void Write_EmbedsTextureAndUsesLinearOverrideAndScaledUv()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Textured", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Geometries[0].UVs = [new(1, 0.5), new(0, 0), new(1, 1)];
        scene.Materials.Add(new SceneMaterial { Id = 2, TextureId = 3, Color = RgbaColor.White });
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jOgcAAAAASUVORK5CYII=");
        scene.Textures.Add(new SceneTexture { Id = 3, Data = png, ScaleX = 2, ScaleY = 2 });
        scene.Instances[0].MaterialId = 2;
        scene.Instances[0].Color = new RgbaColor(128, 0, 255, 128);

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out int binStart);
        var root = json.RootElement;
        var material = root.GetProperty("materials")[0];
        var factor = material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor");
        Assert.Equal(0.2158605001, factor[0].GetDouble(), 9);
        Assert.Equal(128 / 255d, factor[3].GetDouble(), 12);
        Assert.Equal("BLEND", material.GetProperty("alphaMode").GetString());
        Assert.Equal(0, material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32());
        var image = root.GetProperty("images")[0];
        Assert.Equal("image/png", image.GetProperty("mimeType").GetString());
        var imageView = root.GetProperty("bufferViews")[image.GetProperty("bufferView").GetInt32()];
        Assert.Equal(png, bytes.AsSpan(binStart + imageView.GetProperty("byteOffset").GetInt32(), imageView.GetProperty("byteLength").GetInt32()).ToArray());

        int uvIndex = root.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes").GetProperty("TEXCOORD_0").GetInt32();
        int uvViewIndex = root.GetProperty("accessors")[uvIndex].GetProperty("bufferView").GetInt32();
        int uvStart = binStart + root.GetProperty("bufferViews")[uvViewIndex].GetProperty("byteOffset").GetInt32();
        Assert.Equal(0.5f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(uvStart)));
        Assert.Equal(0.75f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(uvStart + 4)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1e-200)]
    [InlineData(1e200)]
    public void Write_NormalizesFiniteNormalsRegardlessOfMagnitude(double scale)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Geometries[0].Normals = [new(3 * scale, 0, 4 * scale), Vector3d.UnitZ, Vector3d.UnitZ];

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out int binStart);
        var root = json.RootElement;
        int accessor = root.GetProperty("meshes")[0].GetProperty("primitives")[0]
            .GetProperty("attributes").GetProperty("NORMAL").GetInt32();
        int view = root.GetProperty("accessors")[accessor].GetProperty("bufferView").GetInt32();
        int start = binStart + root.GetProperty("bufferViews")[view].GetProperty("byteOffset").GetInt32();
        Assert.Equal(0.6f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start)));
        Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start + 4)));
        Assert.Equal(0.8f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start + 8)));
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start + 20)));
    }

    [Fact]
    public void Write_PreservesNormalWhenLengthRoundsToTheNormalizationThreshold()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Geometries[0].Normals = [new(1e-12, 1e-20, 0), Vector3d.UnitZ, Vector3d.UnitZ];

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out int binStart);
        var root = json.RootElement;
        int accessor = root.GetProperty("meshes")[0].GetProperty("primitives")[0]
            .GetProperty("attributes").GetProperty("NORMAL").GetInt32();
        int view = root.GetProperty("accessors")[accessor].GetProperty("bufferView").GetInt32();
        int start = binStart + root.GetProperty("bufferViews")[view].GetProperty("byteOffset").GetInt32();
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start)));
        Assert.InRange(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(start + 4)), 0.99e-8f, 1.01e-8f);
    }

    [Fact]
    public void Write_OmitsChannelWithAnUndefinedNormal()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Geometries[0].Normals = [Vector3d.UnitZ, Vector3d.Zero, Vector3d.UnitZ];

        using var json = ReadJson(Export(scene), out _);
        var attributes = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.False(attributes.TryGetProperty("NORMAL", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_PreservesReferencedNormalsWhenUnusedVerticesHaveNone(bool referenceUndefined)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, new(1, 1, 0), Vector3d.UnitX, Vector3d.UnitY],
            referenceUndefined ? [0, 1, 3] : [2, 3, 0]);
        var geometry = scene.Geometries[0];
        geometry.Normals = [Vector3d.UnitZ, Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY];

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out _);
        var attributes = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.Equal(!referenceUndefined, attributes.TryGetProperty("NORMAL", out _));

        using var input = new MemoryStream(bytes);
        var restored = GlbSceneReader.Load(input);
        var restoredGeometry = Assert.Single(restored.Geometries);
        Assert.Equal(geometry.Vertices, restoredGeometry.Vertices);
        Assert.Equal(geometry.Indices, restoredGeometry.Indices);
        if (referenceUndefined)
            Assert.Null(restoredGeometry.Normals);
        else
            Assert.Equal([Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY], restoredGeometry.Normals);
        Assert.Equal(Vector3d.Zero, geometry.Normals[1]);
        Assert.Empty(restored.Validate());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 12)]
    [InlineData(true, 12)]
    public void Write_EnumeratesNormalTableWithoutIndexingWhenUnusedVerticesAreUndefined(bool referenceUndefined, int triangleCount)
    {
        var scene = new SceneDocument();
        int[] triangle = [1, 2, 3];
        int[] indices = Enumerable.Repeat(triangle, triangleCount).SelectMany(item => item).ToArray();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY, new(1, 1, 0)], indices);
        var normals = new CountingNormalList([Vector3d.Zero, referenceUndefined ? Vector3d.Zero : Vector3d.UnitZ,
            Vector3d.UnitX, Vector3d.UnitY]);
        scene.Geometries[0].Normals = normals;

        using var json = ReadJson(Export(scene), out _);
        var attributes = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.Equal(!referenceUndefined, attributes.TryGetProperty("NORMAL", out _));
        Assert.Equal(0, normals.IndexerAccesses);
    }

    [Fact]
    public void Write_StopsEnumeratingNonIndexedNormalsAtTheFirstUndefinedOne()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY, new(1, 1, 0)], []);
        scene.Geometries[0].Topology = SceneTopology.Points;
        var normals = new CountingNormalList([Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY]);
        scene.Geometries[0].Normals = normals;

        using var json = ReadJson(Export(scene), out _);
        var attributes = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.False(attributes.TryGetProperty("NORMAL", out _));
        // Validation enumerates the whole table once; the writer stops at the first zero normal.
        Assert.Equal(normals.Count + 1, normals.Enumerated);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2 })]
    [InlineData(new[] { 0, 1, 2, 1, 3, 2 })]
    [InlineData(new[] { 1, 2, 3, 2, 1, 0 })]
    public void Write_StopsEnumeratingIndexedNormalsAtAReferencedFirstUndefinedOne(int[] indices)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY, new(1, 1, 0)], indices);
        var normals = new CountingNormalList([Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY]);
        scene.Geometries[0].Normals = normals;

        using var json = ReadJson(Export(scene), out _);
        var attributes = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.False(attributes.TryGetProperty("NORMAL", out _));
        Assert.Equal(normals.Count + 1, normals.Enumerated);
    }

    [Theory]
    [InlineData(100_002)]
    [InlineData(1_000_002)]
    public void Write_StopsAtAReferencedUndefinedNormalThatFollowsAnUnusedOne(int vertexCount)
    {
        var scene = new SceneDocument();
        var vertices = new Vector3d[vertexCount];
        vertices[2] = Vector3d.UnitX;
        vertices[3] = Vector3d.UnitY;
        scene.AddMesh("Panel", vertices, [1, 2, 3]);
        var values = new Vector3d[vertexCount];
        Array.Fill(values, Vector3d.UnitZ, 2, vertexCount - 2);
        var normals = new CountingNormalList(values);
        var geometry = scene.Geometries[0];
        using var withoutNormals = new MemoryStream(vertexCount * 12 + 4096);
        using var withNormals = new MemoryStream(withoutNormals.Capacity);

        // Warm both paths and measure without allocating or growing the output buffers.
        GlbSceneWriter.Write(scene, Stream.Null);
        geometry.Normals = normals;
        GlbSceneWriter.Write(scene, Stream.Null);
        geometry.Normals = null;
        long before = GC.GetAllocatedBytesForCurrentThread();
        GlbSceneWriter.Write(scene, withoutNormals);
        long controlBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        geometry.Normals = normals;
        int visited = normals.Enumerated;
        before = GC.GetAllocatedBytesForCurrentThread();
        GlbSceneWriter.Write(scene, withNormals);
        long extraBytes = GC.GetAllocatedBytesForCurrentThread() - before - controlBytes;

        byte[] bytes = withNormals.ToArray();
        Assert.True(bytes.AsSpan().SequenceEqual(withoutNormals.GetBuffer().AsSpan(0, (int)withoutNormals.Length)));
        using var json = ReadJson(bytes, out _);
        var attributes = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.False(attributes.TryGetProperty("NORMAL", out _));
        // Validation reads the whole table; the writer reads up to the second normal.
        Assert.Equal(vertexCount + 2, normals.Enumerated - visited);
        Assert.True(extraBytes < 8192, $"Checking omitted normals allocated {extraBytes} extra bytes.");
    }

    [Theory]
    [InlineData(SceneTopology.Points)]
    [InlineData(SceneTopology.Lines)]
    [InlineData(SceneTopology.Triangles)]
    public void ReadWrite_RetainsNonIndexedPrimitiveWithoutAnIndexBuffer(SceneTopology topology)
    {
        var scene = new SceneDocument();
        var vertices = new Vector3d[] { Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ,
            new(1, 2, 3), new(4, 5, 6) };
        scene.AddMesh("Primitive", vertices, []);
        scene.Geometries[0].Topology = topology;

        using var input = new MemoryStream(Export(scene));
        var restored = GlbSceneReader.Load(input);
        var geometry = Assert.Single(restored.Geometries);
        Assert.Equal(topology, geometry.Topology);
        Assert.Equal(vertices, geometry.Vertices);
        Assert.Empty(geometry.Indices);
        Assert.Empty(restored.Validate());

        using var json = ReadJson(Export(restored), out _);
        var primitive = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0];
        Assert.False(primitive.TryGetProperty("indices", out _));
        Assert.Single(json.RootElement.GetProperty("accessors").EnumerateArray());
    }

    [Theory]
    [InlineData(SceneTopology.Points, 0)]
    [InlineData(SceneTopology.Lines, 1)]
    public void Write_EmitsNonTriangleTopologies(SceneTopology topology, int expected)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Primitive", [Vector3d.Zero, Vector3d.UnitX], []);
        scene.Geometries[0].Topology = topology;

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out _);
        Assert.Equal(expected, json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("mode").GetInt32());
        using var stream = new MemoryStream(bytes);
        Assert.Equal(topology, Assert.Single(GlbSceneReader.Load(stream).Geometries).Topology);
    }

    [Theory]
    [InlineData(2, 3, 5121)]
    [InlineData(254, 255, 5121)]
    [InlineData(254, 256, 5121)]
    [InlineData(255, 256, 5123)]
    [InlineData(256, 257, 5123)]
    [InlineData(254, 65537, 5121)]
    [InlineData(65534, 65535, 5123)]
    [InlineData(65535, 65536, 5125)]
    [InlineData(65536, 65537, 5125)]
    [InlineData(65534, 65537, 5123)]
    public void Write_UsesNarrowIndicesWithoutPrimitiveRestartAndAlignsFollowingAttributes(int last, int vertexCount, int component)
    {
        var scene = new SceneDocument();
        var vertices = Enumerable.Range(0, vertexCount).Select(i => new Vector3d(i, i == last ? 1 : 0, 0)).ToArray();
        int[] indices = [last, 0, 1];
        scene.AddMesh("Indexed panel", vertices, indices);
        scene.Geometries[0].UVs = vertices.Select(v => new Vector2d(v.Y, 0.5)).ToArray();
        scene.AddMesh("Following panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 2, 1]);

        byte[] bytes = Export(scene);
        using var json = ReadJson(bytes, out int binStart);
        var root = json.RootElement;
        var primitive = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var accessor = root.GetProperty("accessors")[primitive.GetProperty("indices").GetInt32()];
        Assert.Equal(component, accessor.GetProperty("componentType").GetInt32());
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        int size = component == 5121 ? 1 : component == 5123 ? 2 : 4;
        int offset = binStart + view.GetProperty("byteOffset").GetInt32();
        Assert.Equal(indices.Length * size, view.GetProperty("byteLength").GetInt32());
        for (int i = 0; i < indices.Length; i++)
            Assert.Equal(indices[i], size switch
            {
                1 => bytes[offset + i],
                2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + i * size)),
                _ => (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + i * size)),
            });
        Assert.All(root.GetProperty("bufferViews").EnumerateArray(),
            item => Assert.Equal(0, item.GetProperty("byteOffset").GetInt32() % 4));
        Assert.Equal(0, (bytes.Length - binStart) % 4);

        using var stream = new MemoryStream(bytes);
        var result = GlbSceneReader.Load(stream);
        Assert.Equal(indices, result.Geometries[0].Indices);
        Assert.Equal(vertices, result.Geometries[0].Vertices);
        Assert.Equal(scene.Geometries[0].UVs, result.Geometries[0].UVs);
        Assert.Equal(scene.Geometries[1].Vertices, result.Geometries[1].Vertices);
        Assert.Equal(scene.Geometries[1].Indices, result.Geometries[1].Indices);
    }

    [Fact]
    public void Load_RoundTripsWorldPositionsAndDetectsATruncatedContainer()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitZ], [0, 1, 2]);
        scene.Instances[0].Transform = Transform3d.Translate(new(1, 2, 3));
        byte[] bytes = Export(scene);
        using var stream = new MemoryStream(bytes);
        var result = GlbSceneReader.Load(stream);
        var placement = Assert.Single(result.Instances).Transform!.Value;
        var vertices = Assert.Single(result.Geometries).Vertices;
        Assert.Equal(new Vector3d(1, 2, 4), placement.Apply(vertices[2]));

        using var truncated = new MemoryStream(bytes[..^1]);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(truncated));
    }

    [Fact]
    public void Load_RejectsAnUnsupportedRequiredExtension()
    {
        const string json = """
            {"asset":{"version":"2.0"},"extensionsUsed":["KHR_draco_mesh_compression"],"extensionsRequired":["KHR_draco_mesh_compression"]}
            """;
        byte[] manifest = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) / 4 * 4));
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write(20 + manifest.Length);
            writer.Write(manifest.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(manifest);
        }

        stream.Position = 0;
        var error = Assert.Throws<NotSupportedException>(() => GlbSceneReader.Load(stream));
        Assert.Contains("KHR_draco_mesh_compression", error.Message);
    }

    [Fact]
    public void Save_InvalidTransformPreservesExistingOutput()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Instances[0].Transform = new(Vector3d.UnitX, new(1, 1, 0), Vector3d.UnitZ, Vector3d.Zero);
        string path = Path.Combine(Path.GetTempPath(), $"test-{Guid.NewGuid():N}.glb");
        try
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            Assert.Throws<InvalidDataException>(() => GlbSceneWriter.Save(scene, path));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1e40, null)]
    [InlineData(.25, 0.25)]
    public void Write_KeepsUntexturedLinesWhenLineUvsDoNotFitFloat(double u, double? expectedU)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Path", [Vector3d.Zero, Vector3d.UnitX], [0, 1]);
        scene.Geometries[0].Topology = SceneTopology.Lines;
        scene.Geometries[0].UVs = [new Vector2d(u, 0), new Vector2d(.75, 1)];

        var restored = GlbSceneReader.Load(new MemoryStream(Export(scene)));
        var lines = Assert.Single(restored.Geometries);
        Assert.Equal(SceneTopology.Lines, lines.Topology);
        Assert.Equal(2, lines.Vertices.Count);
        Assert.Equal([0, 1], lines.Indices);
        if (expectedU is { } value)
            Assert.Equal([new Vector2d(value, 0), new Vector2d(.75, 1)], lines.UVs);
        else
            Assert.Null(lines.UVs);
    }

    private sealed class CountingNormalList(Vector3d[] normals) : IReadOnlyList<Vector3d>
    {
        public int IndexerAccesses { get; private set; }
        public int Enumerated { get; private set; }
        public int Count => normals.Length;

        public Vector3d this[int index]
        {
            get
            {
                IndexerAccesses++;
                return normals[index];
            }
        }

        public IEnumerator<Vector3d> GetEnumerator()
        {
            foreach (var normal in normals)
            {
                Enumerated++;
                yield return normal;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static Vector3d[] ExportBasis(Vector3d x, Vector3d y, Vector3d z)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Instances[0].Transform = new(x, y, z, Vector3d.Zero);

        using var json = ReadJson(Export(scene), out _);
        var m = json.RootElement.GetProperty("nodes")[2].GetProperty("matrix").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        return [new(m[0], m[1], m[2]), new(m[4], m[5], m[6]), new(m[8], m[9], m[10])];
    }

    // One reader multiplies the node matrix. Another keeps scale and rotation: the scales are the column
    // lengths and the orthonormal rotation is built here from the X and Z columns.
    private static void AssertOrthogonalInBothReadbacks(Vector3d[] columns, Vector3d vertex,
        Vector3d translation = default, Vector3d? expected = null, double tolerance = 1e-6)
    {
        var (x, y, z) = (columns[0], columns[1], columns[2]);
        var rx = x / x.Length;
        var rz = z / z.Length;
        var ry = Vector3d.Cross(rz, rx);
        var direct = x * vertex.X + y * vertex.Y + z * vertex.Z + translation;
        var decomposed = rx * (x.Length * vertex.X) + ry * (y.Length * vertex.Y) + rz * (z.Length * vertex.Z) + translation;

        Assert.True(Math.Abs(Vector3d.Dot(rx, y / y.Length)) < 1e-12);
        Assert.True(Math.Abs(Vector3d.Dot(rz, y / y.Length)) < 1e-12);
        Assert.True(Math.Abs(Vector3d.Dot(rx, rz)) < 1e-12);
        Assert.True(Vector3d.Distance(direct, decomposed) < tolerance);
        if (expected is { } world)
            Assert.True(Vector3d.Distance(world, decomposed) < tolerance, $"TRS corner: {decomposed}; expected {world}.");
    }

    private static void AssertPlacedCornerInBothReadbacks(Transform3d transform, Vector3d corner,
        Vector3d second, Vector3d third, double tolerance)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [corner, second, third], [0, 1, 2]);
        scene.Instances[0].Transform = transform;

        using var glb = new MemoryStream(Export(scene));
        var restored = GlbSceneReader.Load(glb);
        var placement = Assert.Single(restored.Instances).Transform!.Value;
        var vertex = Assert.Single(restored.Geometries).Vertices[0];
        var expected = transform.Apply(corner);
        var actual = placement.Apply(vertex);
        Assert.True(Vector3d.Distance(expected, actual) < tolerance, $"Matrix corner: {actual}; expected {expected}.");
        AssertOrthogonalInBothReadbacks([placement.XAxis, placement.YAxis, placement.ZAxis],
            vertex, placement.Translation, expected, tolerance);
    }

    private static byte[] Export(SceneDocument scene)
    {
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        return output.ToArray();
    }

    private static JsonDocument ReadJson(byte[] bytes, out int binStart)
    {
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(bytes.Length, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)));
        int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
        Assert.Equal(0, jsonLength % 4);
        Assert.Equal(0x4E4F534Au, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
        binStart = 28 + jsonLength;
        Assert.Equal(0x004E4942u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(binStart - 4)));
        Assert.Equal(bytes.Length - binStart, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(binStart - 8)));
        return JsonDocument.Parse(bytes.AsMemory(20, jsonLength));
    }
}
