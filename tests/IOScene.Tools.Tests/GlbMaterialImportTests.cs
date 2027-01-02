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
    public void Load_IgnoresBaseColorAlphaOfOpaqueMaterials(string? mode, int expectedAlpha)
    {
        using var input = RewriteGlb(CreateSource(), root =>
        {
            var material = root["materials"]![0]!.AsObject();
            material["pbrMetallicRoughness"]!["baseColorFactor"] = new JsonArray(1, 0, 0, 0.25);
            if (mode is null) material.Remove("alphaMode");
            else material["alphaMode"] = mode;
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal(new RgbaColor(255, 0, 0, (byte)expectedAlpha), Assert.Single(scene.Materials).Color);
    }

    [Theory]
    [InlineData(0.25, null, 0)]
    [InlineData(0.4999, null, 0)]
    [InlineData(0.5, null, 255)]
    [InlineData(0.75, 0.8, 0)]
    [InlineData(0.75, 0.75, 255)]
    [InlineData(null, 1.1, 0)]
    [InlineData(null, null, 255)]
    public void Load_BakesUntexturedMaskBeforeAlphaQuantization(double? factor, double? cutoff, int expectedAlpha)
    {
        using var input = RewriteGlb(CreateSource(), root =>
        {
            var material = root["materials"]![0]!.AsObject();
            var pbr = material["pbrMetallicRoughness"]!.AsObject();
            if (factor is double alpha) pbr["baseColorFactor"] = new JsonArray(1, 0, 0, alpha);
            else pbr.Remove("baseColorFactor");
            material["alphaMode"] = "MASK";
            if (cutoff is double threshold) material["alphaCutoff"] = threshold;
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var expected = new RgbaColor(255, factor is null ? (byte)255 : (byte)0,
            factor is null ? (byte)255 : (byte)0, (byte)expectedAlpha);
        Assert.Equal(expected, Assert.Single(scene.Materials).Color);
        Assert.Single(scene.Instances);
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        Assert.Equal(expected, Assert.Single(GlbSceneReader.Load(output).Materials).Color);
        Assert.Equal(expectedAlpha == 0 ? "BLEND" : null, ReadMaterial(output.ToArray())["alphaMode"]?.GetValue<string>());
    }

    // Cutoff literals keep their exact text, so underflow (1e-324) and overflow (1e309) are not rounded to double values.
    [Theory]
    [InlineData(0.0, "0", 255)]
    [InlineData(0.0, "1e-324", 0)]
    [InlineData(0.0, "5e-324", 0)]
    [InlineData(0.75, "1e308", 0)]
    [InlineData(0.75, "1e309", 0)]
    public void Load_KeepsRawMaskCutoffLiteralsDistinctAtUnderflowAndOverflow(double factor, string cutoff, int expectedAlpha)
    {
        using var input = RewriteGlb(CreateSource(), root =>
        {
            var material = root["materials"]![0]!.AsObject();
            material["pbrMetallicRoughness"]!["baseColorFactor"] = new JsonArray(1, 0, 0, factor);
            material["alphaMode"] = "MASK";
            material["alphaCutoff"] = JsonNode.Parse(cutoff);
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal((byte)expectedAlpha, Assert.Single(scene.Materials).Color.A);
    }

    [Fact]
    public void Load_RoundTripsAnOpaqueMaterialWithATranslucentFactorAsOpaque()
    {
        using var input = RewriteGlb(CreateSource(), root =>
        {
            var material = root["materials"]![0]!.AsObject();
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
        using var input = RewriteGlb(CreateSource(), root =>
        {
            var material = root["materials"]![0]!.AsObject();
            if (withoutPbrBlock) material.Remove("pbrMetallicRoughness");
            else material["pbrMetallicRoughness"]!.AsObject().Remove("baseColorFactor");
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal(RgbaColor.White, Assert.Single(scene.Materials).Color);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_PreservesGltfDefaultsWhenThePrimitiveHasNoMaterial(bool withMaterialLibrary)
    {
        using var input = RewriteGlb(CreateSource(), root =>
        {
            root["meshes"]![0]!["primitives"]![0]!.AsObject().Remove("material");
            if (!withMaterialLibrary) root.Remove("materials");
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var instance = Assert.Single(scene.Instances);
        var material = Assert.Single(scene.Materials, entry => entry.Id == instance.MaterialId);
        Assert.Null(instance.Color);
        Assert.Equal(RgbaColor.White, material.Color);
        Assert.Equal(1, material.Roughness);
        Assert.Equal(1, material.Metalness);

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        var pbr = ReadMaterial(output.ToArray())["pbrMetallicRoughness"]!.AsObject();
        Assert.Equal(new double[] { 1, 1, 1, 1 },
            pbr["baseColorFactor"]!.AsArray().Select(channel => channel!.GetValue<double>()));
        Assert.Equal(1, pbr["roughnessFactor"]!.GetValue<double>());
        Assert.Equal(1, pbr["metallicFactor"]!.GetValue<double>());
    }

    [Fact]
    public void Load_SharesImplicitMaterialWithoutReplacingAnAuthoredOrInvalidReference()
    {
        using var input = RewriteGlb(CreateSource(), root =>
        {
            var primitives = root["meshes"]![0]!["primitives"]!.AsArray();
            var omitted = primitives[0]!.DeepClone().AsObject();
            omitted.Remove("material");
            var invalid = primitives[0]!.DeepClone().AsObject();
            invalid["material"] = 1;
            primitives.Add(omitted);
            primitives.Add(omitted.DeepClone());
            primitives.Add(invalid);
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        Assert.Equal(4, scene.Instances.Count);
        Assert.Equal(2, scene.Materials.Count);
        Assert.Equal(0, scene.Instances[0].MaterialId);
        Assert.Equal(scene.Instances[1].MaterialId, scene.Instances[2].MaterialId);
        Assert.Equal(1, scene.Instances[1].MaterialId);
        Assert.Null(scene.Instances[3].MaterialId);
        Assert.Equal(RgbaColor.White, scene.Instances[3].Color);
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

    private static MemoryStream RewriteGlb(byte[] glb, Action<JsonObject> editManifest)
    {
        int oldJsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        var root = JsonNode.Parse(glb.AsSpan(20, oldJsonLength))!.AsObject();
        editManifest(root);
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
