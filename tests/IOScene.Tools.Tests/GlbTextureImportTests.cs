using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbTextureImportTests
{
    // One-pixel RGB test images created for this test.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR42mNocFAAAAIkAOGVpLGLAAAAAElFTkSuQmCC";
    private const string Jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAABf/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AI4AOff/2Q==";

    [Theory]
    [InlineData("image/png", Png)]
    [InlineData("image/jpeg", Jpeg)]
    public void Load_ImportsOneImageForTwoTintedMaterials(string mime, string encoded)
    {
        byte[] imageBytes = Convert.FromBase64String(encoded);
        using var input = RewriteGlb(CreateSource(mime, imageBytes), root =>
        {
            var textures = root["textures"]!.AsArray();
            textures.Add(textures[0]!.DeepClone());
            root["materials"]![1]!["pbrMetallicRoughness"]!["baseColorTexture"]!["index"] = 1;
            root["materials"]![0]!["pbrMetallicRoughness"]!.AsObject().Remove("baseColorFactor");
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        Assert.Equal(mime, texture.MimeType);
        Assert.Equal(imageBytes, texture.Data);
        Assert.Equal(1, texture.ScaleX);
        Assert.Equal(1, texture.ScaleY);
        Assert.Equal(2, scene.Materials.Count);
        Assert.All(scene.Materials, m => Assert.Equal(texture.Id, m.TextureId));
        Assert.Equal(RgbaColor.White, scene.Materials[0].Color);
        Assert.Equal(new RgbaColor(128, 64, 32), scene.Materials[1].Color);
        Assert.All(scene.Geometries, g => Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], g.UVs));
    }

    [Theory]
    [InlineData("clamp")]
    [InlineData("mirror")]
    [InlineData("alternate UV")]
    [InlineData("texture transform")]
    public void Load_KeepsGeometryWithoutBindingUnsupportedTexture(string option)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            if (option is "clamp" or "mirror")
            {
                root["samplers"] = new JsonArray(new JsonObject { ["wrapS"] = option == "clamp" ? 33071 : 33648 });
                root["textures"]![0]!["sampler"] = 0;
            }
            else
            {
                foreach (var m in root["materials"]!.AsArray())
                {
                    var info = m!["pbrMetallicRoughness"]!["baseColorTexture"]!;
                    if (option == "alternate UV") info["texCoord"] = 1;
                    else info["extensions"] = new JsonObject { ["KHR_texture_transform"] = new JsonObject { ["rotation"] = 1 } };
                }
                if (option == "alternate UV")
                    foreach (var mesh in root["meshes"]!.AsArray())
                        foreach (var primitive in mesh!["primitives"]!.AsArray())
                        {
                            var attributes = primitive!["attributes"]!;
                            attributes["TEXCOORD_1"] = attributes["TEXCOORD_0"]!.DeepClone();
                        }
                else
                    root["extensionsUsed"] = new JsonArray("KHR_texture_transform");
            }
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
        Assert.All(scene.Geometries, g => Assert.NotNull(g.UVs));
    }

    [Fact]
    public void Load_ImplicitZeroUvAccessorCanStillUseAnEmbeddedImage()
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            int uvIndex = root["meshes"]![0]!["primitives"]![0]!["attributes"]!["TEXCOORD_0"]!.GetValue<int>();
            var uv = root["accessors"]![uvIndex]!.AsObject();
            uv.Remove("bufferView");
            uv.Remove("byteOffset");
        });

        var scene = GlbSceneReader.Load(input);
        var tex = Assert.Single(scene.Textures);
        Assert.Equal(tex.Id, scene.Materials[0].TextureId);
        Assert.Equal([new(0, 1), new(0, 1), new(0, 1)], scene.Geometries[0].UVs);
    }

    [Fact]
    public void Load_AnUnrepresentableUvChannelDoesNotBindTheSharedImageToThatPrimitive()
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var p = root["meshes"]![1]!["primitives"]![0]!;
            p["material"] = 0;
            p["attributes"]!.AsObject().Remove("TEXCOORD_0");
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        var withUvs = Assert.Single(scene.Instances, i => scene.Geometries[i.GeometryId].UVs is not null);
        var withoutUvs = Assert.Single(scene.Instances, i => scene.Geometries[i.GeometryId].UVs is null);
        var textured = Assert.Single(scene.Materials, m => m.Id == withUvs.MaterialId);
        var fallback = Assert.Single(scene.Materials, m => m.Id == withoutUvs.MaterialId);
        Assert.Equal(texture.Id, textured.TextureId);
        Assert.Null(fallback.TextureId);
        Assert.Equal(textured.Color, fallback.Color);
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        Assert.True(output.Length > 0);
    }

    private static byte[] CreateSource(string mime, byte[] texture)
    {
        var scene = new SceneDocument();
        scene.Textures.Add(new SceneTexture { Id = 9, Data = texture, MimeType = mime });
        for (int i = 0; i < 2; i++)
        {
            scene.AddMesh("Face " + i, [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
            scene.Geometries[i].UVs = [new(0, 0), new(1, 0), new(0, 1)];
            scene.Materials.Add(new SceneMaterial
            {
                Id = i + 1,
                Name = "Tint " + i,
                TextureId = 9,
                Color = i == 0 ? RgbaColor.White : new RgbaColor(128, 64, 32),
            });
            scene.Instances[i].MaterialId = i + 1;
        }
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        return output.ToArray();
    }

    private static MemoryStream RewriteGlb(byte[] glb, Action<JsonObject> edit)
    {
        int oldJsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        var root = JsonNode.Parse(glb.AsSpan(20, oldJsonLength))!.AsObject();
        edit(root);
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
