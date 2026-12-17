using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbMaterialFactorTests
{
    [Fact]
    public void Load_RoundTripsRoughnessAndMetalness()
    {
        var source = CreateScene(roughness: 0.8, metalness: 0.25);
        using var glb = new MemoryStream();
        GlbSceneWriter.Write(source, glb);
        glb.Position = 0;

        var material = Assert.Single(GlbSceneReader.Load(glb).Materials);

        Assert.Equal(0.8, material.Roughness, 6);
        Assert.Equal(0.25, material.Metalness, 6);
    }

    [Fact]
    public void Load_ClampsFactorsOutsideTheUnitRange()
    {
        using var input = RewriteMaterial(CreateScene(roughness: 0.5, metalness: 0.5), materialNode =>
        {
            var pbr = materialNode["pbrMetallicRoughness"]!.AsObject();
            pbr["roughnessFactor"] = 1.5;
            pbr["metallicFactor"] = -0.5;
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var material = Assert.Single(scene.Materials);
        Assert.Equal(1, material.Roughness);
        Assert.Equal(0, material.Metalness);
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
    }

    [Theory]
    [InlineData(false, true, true, 1, 1)]
    [InlineData(true, true, true, 1, 1)]
    [InlineData(false, true, false, 1, 0)]
    [InlineData(false, false, true, 0.25, 1)]
    public void Load_UsesGltfDefaultsOnlyForOmittedFactors(
        bool omitPbrBlock, bool omitRoughness, bool omitMetalness, double expectedRoughness, double expectedMetalness)
    {
        using var input = RewriteMaterial(CreateScene(roughness: 0.25, metalness: 0), materialNode =>
        {
            if (omitPbrBlock)
            {
                materialNode.Remove("pbrMetallicRoughness");
            }
            else
            {
                var pbr = materialNode["pbrMetallicRoughness"]!.AsObject();
                if (omitRoughness) pbr.Remove("roughnessFactor");
                if (omitMetalness) pbr.Remove("metallicFactor");
            }
        });

        var material = Assert.Single(GlbSceneReader.Load(input).Materials);

        Assert.Equal(expectedRoughness, material.Roughness);
        Assert.Equal(expectedMetalness, material.Metalness);
    }

    private static SceneDocument CreateScene(double roughness, double metalness)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Face", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Materials.Add(new SceneMaterial { Id = 1, Name = "Steel", Roughness = roughness, Metalness = metalness });
        scene.Instances[0].MaterialId = 1;
        return scene;
    }

    private static MemoryStream RewriteMaterial(SceneDocument scene, Action<JsonObject> editMaterial)
    {
        using var source = new MemoryStream();
        GlbSceneWriter.Write(scene, source);
        byte[] glb = source.ToArray();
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
