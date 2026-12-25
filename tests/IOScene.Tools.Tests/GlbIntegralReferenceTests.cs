using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbIntegralReferenceTests
{
    [Theory]
    [InlineData("integer")]
    [InlineData("decimal")]
    [InlineData("exponent")]
    public void Load_ReadsIntegralReferencesThroughoutSceneGraphAndPrimitive(string notation)
    {
        using var input = MakeGlb(notation);
        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal("Selected triangle", Assert.Single(scene.Elements).Name);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(new Vector3d[] { new(0, 0, 0), new(2, 0, 0), new(0, 3, 0) }, geometry.Vertices);
        Assert.Equal(new Vector3d[] { Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ }, geometry.Normals);
        Assert.Equal(new Vector2d[] { new(0, 1), new(1, 1), new(0.25, 0.25) }, geometry.UVs);
        Assert.Equal(new[] { 0, 1, 2 }, geometry.Indices);
        var instance = Assert.Single(scene.Instances);
        Assert.Equal(new Vector3d(12, -33, 24), instance.Transform!.Value.Translation);
        Assert.Equal(1, instance.MaterialId);
        Assert.Equal(new RgbaColor(255, 0, 0), scene.Materials[1].Color);
    }

    [Theory]
    [InlineData("scene")]
    [InlineData("root")]
    [InlineData("child")]
    [InlineData("mesh")]
    [InlineData("position")]
    [InlineData("normal")]
    [InlineData("uv")]
    [InlineData("material")]
    public void Load_AcceptsIntegralDecimalForEachReference(string field)
    {
        using var input = MakeGlb("decimal", onlyField: field);
        using var canonical = MakeGlb("integer");
        Assert.Equal(SceneJson.Write(GlbSceneReader.Load(canonical)), SceneJson.Write(GlbSceneReader.Load(input)));
    }

    [Theory]
    [InlineData("scene")]
    [InlineData("root")]
    [InlineData("child")]
    [InlineData("mesh")]
    [InlineData("position")]
    [InlineData("normal")]
    [InlineData("uv")]
    [InlineData("material")]
    public void Load_DoesNotRoundFractionalReferences(string field)
    {
        using var input = MakeGlb("integer", field);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    private static MemoryStream MakeGlb(string notation, string? fractionalField = null, string? onlyField = null)
    {
        string Ref(int value, string field) => field == fractionalField
            ? $"{value}.0000000000000000000000000000001"
            : onlyField is not null && field != onlyField ? $"{value}" : notation switch
            {
                "decimal" => $"{value}.0",
                "exponent" => value == 0 ? "0e0" : $"{value}0e-1",
                _ => $"{value}",
            };

        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":{{{Ref(1, "scene")}}},
             "scenes":[{"nodes":[0]},{"nodes":[{{{Ref(1, "root")}}}]}],
             "nodes":[{"mesh":0},{"translation":[10,20,30],"children":[{{{Ref(2, "child")}}}]},{"name":"Selected triangle","mesh":{{{Ref(1, "mesh")}}},"translation":[2,4,3]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":3}]},
                       {"primitives":[{"attributes":{"POSITION":{{{Ref(0, "position")}}},"NORMAL":{{{Ref(1, "normal")}}},"TEXCOORD_0":{{{Ref(2, "uv")}}}},"indices":3,"material":{{{Ref(1, "material")}}}}]}],
             "materials":[{"name":"Unused"},{"pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]}}],
             "buffers":[{"byteLength":104}],
             "bufferViews":[{"buffer":0,"byteLength":36,"target":34962},
                             {"buffer":0,"byteOffset":36,"byteLength":36,"target":34962},
                             {"buffer":0,"byteOffset":72,"byteLength":24,"target":34962},
                             {"buffer":0,"byteOffset":96,"byteLength":6,"target":34963}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[2,3,0]},
                          {"bufferView":1,"componentType":5126,"count":3,"type":"VEC3"},
                          {"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"},
                          {"bufferView":3,"componentType":5123,"count":3,"type":"SCALAR"}]}
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(28 + bytes.Length + 104));
            writer.Write((uint)bytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(bytes);
            writer.Write(104u);
            writer.Write(0x004E4942u);
            foreach (float v in new float[] { 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0.25f, 0.75f })
                writer.Write(v);
            foreach (ushort index in new ushort[] { 0, 1, 2 }) writer.Write(index);
            writer.Write((ushort)0);
        }
        stream.Position = 0;
        return stream;
    }
}
