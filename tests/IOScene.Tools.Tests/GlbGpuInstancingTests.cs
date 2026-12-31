using System.Reflection;
using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbGpuInstancingTests
{
    [Theory]
    [InlineData(5126, true)]
    [InlineData(5122, true)]
    [InlineData(5120, false)]
    public void Load_ExpandsGpuPlacementsWithoutDuplicatingGeometryOrChildren(int rotationType, bool required)
    {
        using var input = Fixture(rotationType, required);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Equal(2, scene.Geometries.Count);
        Assert.Equal(3, scene.Elements.Count);
        Assert.Equal(8, scene.Instances.Count);
        var batch = scene.Elements.Single(e => e.Name == "Batch");
        var copies = scene.Instances.Where(i => i.ElementId == batch.Id).ToArray();
        Assert.Equal(4, copies.Length);
        foreach (var geometry in scene.Geometries)
        {
            var placements = copies.Where(i => i.GeometryId == geometry.Id).ToArray();
            Assert.Equal(2, placements.Length);
            Assert.Equal(new Vector3d(15, -37, 25), placements[0].Transform!.Value.Translation);
            Assert.Equal(new Vector3d(9, -33, 24), placements[1].Transform!.Value.Translation);
            Assert.InRange((placements[1].Transform!.Value.Apply(Vector3d.UnitX) - new Vector3d(9, -33, 22)).Length, 0, 1e-12);
            Assert.InRange((placements[1].Transform!.Value.Apply(Vector3d.UnitY) - new Vector3d(3, -33, 24)).Length, 0, 1e-12);
        }
        var child = scene.Elements.Single(e => e.Name == "Child");
        Assert.Equal(2, scene.Instances.Count(i => i.ElementId == child.Id));
        Assert.All(scene.Instances.Where(i => i.ElementId == child.Id),
            i => Assert.Equal(new Vector3d(11, -33, 27), i.Transform!.Value.Translation));
        var ordinary = scene.Elements.Single(e => e.Name == "Ordinary");
        Assert.All(scene.Instances.Where(i => i.ElementId == ordinary.Id),
            i => Assert.Equal(new Vector3d(0, 0, 0), i.Transform!.Value.Translation));
    }

    [Fact]
    public void Load_RejectsMismatchedGpuAttributeCounts()
    {
        using var input = Fixture(5126, true, scaleCount: 1);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    [Fact]
    public void Load_UsesSparseTranslationWithDefaultRotationAndScale()
    {
        string json = """
            {"asset":{"version":"2.0"},"extensionsRequired":["EXT_mesh_gpu_instancing"],
             "extensionsUsed":["EXT_mesh_gpu_instancing"],"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0,
             "extensions":{"EXT_mesh_gpu_instancing":{"attributes":{"TRANSLATION":1}}}}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0}]}],
             "buffers":[{"byteLength":16}],"bufferViews":[{"buffer":0,"byteLength":1},{"buffer":0,"byteOffset":4,"byteLength":12}],
             "accessors":[{"type":"VEC3","componentType":5126,"count":1,"min":[0,0,0],"max":[0,0,0]},
              {"type":"VEC3","componentType":5126,"count":2,"sparse":{"count":1,
              "indices":{"bufferView":0,"componentType":5121},"values":{"bufferView":1}}}]}
            """;
        using var input = Glb(json, writer =>
        {
            writer.Write(1u);
            writer.Write(2f); writer.Write(3f); writer.Write(4f);
        }, 16);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Single(scene.Geometries);
        Assert.Single(scene.Elements);
        Assert.Equal([Vector3d.Zero, new Vector3d(2, -4, 3)], scene.Instances.Select(i => i.Transform!.Value.Translation));
        Assert.All(scene.Instances, i => Assert.Equal(Vector3d.UnitX, i.Transform!.Value.XAxis));
    }

    [Fact]
    public void Load_CustomInstanceAttributeSuppliesCountButNotGeometryChannels()
    {
        string json = """
            {"asset":{"version":"2.0"},"extensionsRequired":["EXT_mesh_gpu_instancing"],
             "extensionsUsed":["EXT_mesh_gpu_instancing"],"scenes":[{"nodes":[0]}],
             "nodes":[{"mesh":0,"translation":[1,2,3],"extensions":{"EXT_mesh_gpu_instancing":{"attributes":{"_ID":1}}}}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0}]}],
             "accessors":[{"type":"VEC3","componentType":5126,"count":1,"min":[0,0,0],"max":[0,0,0]},
              {"type":"SCALAR","componentType":5123,"count":3}]}
            """;
        using var input = Glb(json, _ => { }, 0);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Single(scene.Elements);
        Assert.Single(scene.Geometries);
        Assert.Equal(3, scene.Instances.Count);
        Assert.All(scene.Instances, i => Assert.Equal(new Vector3d(1, -3, 2), i.Transform!.Value.Translation));
    }

    [Fact]
    public void Load_RejectsZeroInstanceQuaternion()
    {
        using var input = Fixture(5126, true, zeroRotation: true);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    [Fact]
    public void Load_SparseRotationOverridesDenseBaseForEveryCopy()
    {
        // Copy 0 is the identity in both files; copy 1 is a quarter turn about glTF Z, dense or sparse.
        var dense = GlbSceneReader.Load(SparseRotationFixture(sparse: false));
        var sparse = GlbSceneReader.Load(SparseRotationFixture(sparse: true));
        Assert.Empty(sparse.Validate());
        Assert.Equal(2, sparse.Instances.Count);
        Assert.Equal(dense.Instances.Count, sparse.Instances.Count);
        for (int i = 0; i < sparse.Instances.Count; i++)
        {
            var expected = dense.Instances[i].Transform!.Value;
            var actual = sparse.Instances[i].Transform!.Value;
            Assert.InRange((actual.XAxis - expected.XAxis).Length, 0, 1e-12);
            Assert.InRange((actual.YAxis - expected.YAxis).Length, 0, 1e-12);
            Assert.InRange((actual.ZAxis - expected.ZAxis).Length, 0, 1e-12);
        }
        // The override must actually rotate the second copy, not just match a fixture that also left it unrotated.
        Assert.InRange((sparse.Instances[1].Transform!.Value.XAxis - Vector3d.UnitZ).Length, 0, 1e-4);
    }

    [Fact]
    public void Load_RejectsGpuPlacementWithNonFiniteComposedTransform()
    {
        using var input = LargePlacementFixture(200);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    [Fact]
    public void Load_PreservesLargeFiniteGpuPlacementThroughSceneJson()
    {
        using var input = LargePlacementFixture(100);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var transform = Assert.Single(scene.Instances).Transform!.Value;
        var point = Assert.Single(Assert.Single(scene.Geometries).Vertices);
        Assert.InRange(transform.Apply(point).X / 2.5e307, 1 - 1e-14, 1 + 1e-14);
        var restored = SceneJson.Read(SceneJson.Write(scene));
        Assert.Equal(transform, Assert.Single(restored.Instances).Transform);
    }

    private static MemoryStream LargePlacementFixture(float instanceScale)
    {
        // Nine finite node scales compose to about 1e306 before the instance scale is applied.
        string ancestors = string.Join(',', Enumerable.Range(1, 9).Select(child =>
            FormattableString.Invariant($$"""{"scale":[1e34,1,1],"children":[{{child}}]}""")));
        string json = $$$$$"""
            {"asset":{"version":"2.0"},"extensionsUsed":["EXT_mesh_gpu_instancing"],
             "scenes":[{"nodes":[0]}],"nodes":[{{{{{ancestors}}}}},
              {"mesh":0,"extensions":{"EXT_mesh_gpu_instancing":{"attributes":{"SCALE":1}}}}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0}]}],
             "buffers":[{"byteLength":24}],
             "bufferViews":[{"buffer":0,"byteLength":12},{"buffer":0,"byteOffset":12,"byteLength":12}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":1,"type":"VEC3","min":[0.25,0,0],"max":[0.25,0,0]},
              {"bufferView":1,"componentType":5126,"count":1,"type":"VEC3"}]}
            """;
        return Glb(json, writer =>
        {
            writer.Write(0.25f); writer.Write(0f); writer.Write(0f);
            writer.Write(instanceScale); writer.Write(1f); writer.Write(1f);
        }, 24);
    }

    // Four copies of the two-primitive mesh, eight placements; an ordinary node adds two.
    private const string InstancedNode =
        """{"mesh":0,"extensions":{"EXT_mesh_gpu_instancing":{"attributes":{"_ID":1}}}}""";
    private const string OrdinaryNode = """{"mesh":0}""";

    [Fact]
    public void Load_ChargesEachPrimitiveOnlyItsOwnCopiesAgainstThePlacementLimit()
    {
        // Charging the whole mesh for the second primitive would exceed the limit.
        using var input = PlacementFixture(InstancedNode);
        Assert.Equal(8, LoadWithPlacementLimit(input, 8).Instances.Count);
    }

    [Theory]
    [InlineData(InstancedNode, InstancedNode)]
    [InlineData(InstancedNode, OrdinaryNode)]
    [InlineData(OrdinaryNode, InstancedNode)]
    public void Load_RejectsNodesThatTogetherExceedThePlacementLimit(string first, string second)
    {
        using var input = PlacementFixture(first, second);
        Assert.Throws<InvalidDataException>(() => LoadWithPlacementLimit(input, 8));
    }

    [Fact]
    public void Load_DoesNotLimitPlacementsWithoutGpuInstancing()
    {
        using var input = PlacementFixture(Enumerable.Repeat(OrdinaryNode, 9).ToArray());
        Assert.Equal(18, LoadWithPlacementLimit(input, 8).Instances.Count);
    }

    private static SceneDocument LoadWithPlacementLimit(Stream input, long limit)
    {
        var load = typeof(GlbSceneReader).GetMethod("Load", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (SceneDocument)load.Invoke(null, BindingFlags.DoNotWrapExceptions, null,
            [input, "limit", "model", null, limit], null)!;
    }

    private static MemoryStream PlacementFixture(params string[] nodes)
    {
        string json = $$$$$"""
            {"asset":{"version":"2.0"},"extensionsUsed":["EXT_mesh_gpu_instancing"],
             "scenes":[{"nodes":[{{{{{string.Join(',', Enumerable.Range(0, nodes.Length))}}}}}]}],
             "nodes":[{{{{{string.Join(',', nodes)}}}}}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0},{"attributes":{"POSITION":0},"mode":0}]}],
             "accessors":[{"type":"VEC3","componentType":5126,"count":1,"min":[0,0,0],"max":[0,0,0]},
              {"type":"SCALAR","componentType":5123,"count":4}]}
            """;
        return Glb(json, _ => { }, 0);
    }

    private static MemoryStream SparseRotationFixture(bool sparse)
    {
        string rotationAccessor = sparse
            ? """{"bufferView":1,"componentType":5122,"normalized":true,"count":2,"type":"VEC4","sparse":{"count":1,"indices":{"bufferView":2,"componentType":5121},"values":{"bufferView":3}}}"""
            : """{"bufferView":1,"componentType":5122,"normalized":true,"count":2,"type":"VEC4"}""";
        string views = sparse
            ? """{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":16},{"buffer":0,"byteOffset":52,"byteLength":1},{"buffer":0,"byteOffset":56,"byteLength":8}"""
            : """{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":16}""";
        string json = $$$$$"""
            {"asset":{"version":"2.0"},"extensionsRequired":["EXT_mesh_gpu_instancing"],"extensionsUsed":["EXT_mesh_gpu_instancing"],
             "scenes":[{"nodes":[0]}],
             "nodes":[{"mesh":0,"extensions":{"EXT_mesh_gpu_instancing":{"attributes":{"ROTATION":1}}}}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0}]}],
             "buffers":[{"byteLength":64}],
             "bufferViews":[{{{{{views}}}}}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{{{{{rotationAccessor}}}}}]}
            """;
        return Glb(json, writer =>
        {
            foreach (float value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) writer.Write(value);
            // Normalized signed shorts: x, y, z, w with 32767 meaning 1.
            short[] identity = [0, 0, 0, 32767];
            short[] quarterTurn = [0, 0, 23170, 23170];
            if (sparse)
            {
                // Dense base holds identity twice; the sparse entry replaces index 1 with the quarter turn.
                foreach (short value in identity) writer.Write(value);
                foreach (short value in identity) writer.Write(value);
                writer.Write((byte)1);
                writer.Write(new byte[3]);
                foreach (short value in quarterTurn) writer.Write(value);
            }
            else
            {
                foreach (short value in identity) writer.Write(value);
                foreach (short value in quarterTurn) writer.Write(value);
                writer.Write(new byte[12]);
            }
        }, 64);
    }

    private static MemoryStream Fixture(int rotationType, bool required, int scaleCount = 2, bool zeroRotation = false)
    {
        int rotationSize = rotationType == 5126 ? 32 : rotationType == 5122 ? 16 : 8;
        int scaleOffset = 60 + rotationSize;
        int byteLength = scaleOffset + 24;
        string requiredProperty = required ? """ "extensionsRequired":["EXT_mesh_gpu_instancing"], """ : "";
        string normalized = rotationType == 5126 ? "false" : "true";
        string json = $$$$$"""
            {"asset":{"version":"2.0"},{{{{{requiredProperty}}}}}"extensionsUsed":["EXT_mesh_gpu_instancing"],
             "scene":0,"scenes":[{"nodes":[0,3]}],
             "nodes":[{"translation":[10,20,30],"children":[1]},{"name":"Batch","mesh":0,
             "translation":[1,2,3],"scale":[2,1,1],"children":[2],
             "extensions":{"EXT_mesh_gpu_instancing":{"attributes":{"TRANSLATION":1,"ROTATION":2,"SCALE":3}}}},
             {"name":"Child","mesh":0,"translation":[0,5,0]},{"name":"Ordinary","mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0}},{"attributes":{"POSITION":0},"mode":0}]}],
             "buffers":[{"byteLength":{{{{{byteLength}}}}}}],
             "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":24},
              {"buffer":0,"byteOffset":60,"byteLength":{{{{{rotationSize}}}}}},{"buffer":0,"byteOffset":{{{{{scaleOffset}}}}},"byteLength":24}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
              {"bufferView":1,"componentType":5126,"count":2,"type":"VEC3"},
              {"bufferView":2,"componentType":{{{{{rotationType}}}}},"normalized":{{{{{normalized}}}}},"count":2,"type":"VEC4"},
              {"bufferView":3,"componentType":5126,"count":{{{{{scaleCount}}}}},"type":"VEC3"}]}
            """;
        return Glb(json, w =>
        {
            foreach (float value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 2, 3, 4, -1, 2, 0 }) w.Write(value);
            foreach (double value in new[] { 0, 0, 0, zeroRotation ? 0 : 1, 0, 0, Math.Sqrt(0.5), Math.Sqrt(0.5) })
            {
                if (rotationType == 5126) w.Write((float)value);
                else if (rotationType == 5122) w.Write((short)Math.Round(value * 32767));
                else w.Write((sbyte)Math.Round(value * 127));
            }
            foreach (float value in new float[] { 1, 1, 1, -2, 3, 1 }) w.Write(value);
        }, byteLength);
    }

    private static MemoryStream Glb(string json, Action<BinaryWriter> binary, int byteLength)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(20 + bytes.Length + (byteLength == 0 ? 0 : 8 + byteLength)));
            writer.Write((uint)bytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(bytes);
            if (byteLength > 0)
            {
                writer.Write((uint)byteLength);
                writer.Write(0x004E4942u);
                binary(writer);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
