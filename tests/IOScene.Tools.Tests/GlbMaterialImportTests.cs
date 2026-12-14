using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbMaterialImportTests
{
    [Theory]
    [InlineData(null, 255)]
    [InlineData("OPAQUE", 255)]
    [InlineData("BLEND", 64)]
    [InlineData("MASK", 64)]
    public void Load_IgnoresBaseColorAlphaOfOpaqueMaterials(string? mode, int expectedAlpha)
    {
        using var input = RewriteGlb(CreateSource(), material =>
        {
            material["pbrMetallicRoughness"]!["baseColorFactor"] = new JsonArray(1, 0, 0, 0.25);
            if (mode is null) material.Remove("alphaMode");
            else material["alphaMode"] = mode;
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal(new RgbaColor(255, 0, 0, (byte)expectedAlpha), Assert.Single(scene.Materials).Color);
    }

    [Fact]
    public void Load_RoundTripsAnOpaqueMaterialWithATranslucentFactorAsOpaque()
    {
        using var input = RewriteGlb(CreateSource(), material =>
        {
            material["pbrMetallicRoughness"]!["baseColorFactor"] = new JsonArray(0, 0, 1, 0.5);
            material.Remove("alphaMode");
        });

        using var output = new MemoryStream();
        GlbSceneWriter.Write(GlbSceneReader.Load(input), output);

        Assert.Null(ReadMaterial(output.ToArray())["alphaMode"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_UsesWhiteWhenTheBaseColorFactorIsAbsent(bool withoutPbrBlock)
    {
        using var input = RewriteGlb(CreateSource(), material =>
        {
            if (withoutPbrBlock) material.Remove("pbrMetallicRoughness");
            else material["pbrMetallicRoughness"]!.AsObject().Remove("baseColorFactor");
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal(RgbaColor.White, Assert.Single(scene.Materials).Color);
    }

    // One triangle drawn with one untextured material.
    private static byte[] CreateSource()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Face", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Materials.Add(new SceneMaterial { Id = 1, Name = "Paint", Color = new RgbaColor(10, 20, 30) });
        scene.Instances[0].MaterialId = 1;
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        return output.ToArray();
    }

    private static JsonObject ReadMaterial(byte[] glb)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12, 4));
        return JsonNode.Parse(glb.AsSpan(20, length))!["materials"]![0]!.AsObject();
    }

    private static MemoryStream RewriteGlb(byte[] glb, Action<JsonObject> editMaterial)
    {
        int oldJsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        var root = JsonNode.Parse(glb.AsSpan(20, oldJsonLength))!.AsObject();
        editMaterial(root["materials"]![0]!.AsObject());
        string json = root.ToJsonString();
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        var rest = glb.AsSpan(20 + oldJsonLength);
        var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(glb.AsSpan(0, 8));
            writer.Write(20 + bytes.Length + rest.Length);
            writer.Write(bytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(bytes);
            writer.Write(rest);
        }
        output.Position = 0;
        return output;
    }
}
