using System.Text;
using System.Text.Json.Nodes;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbQuantizationTests
{
    [Theory]
    [InlineData(5120, false, 12)]
    [InlineData(5120, true, 127)]
    [InlineData(5121, false, 12)]
    [InlineData(5121, true, 255)]
    [InlineData(5122, false, 120)]
    [InlineData(5122, true, 32767)]
    [InlineData(5123, false, 120)]
    [InlineData(5123, true, 65535)]
    public void Load_QuantizedAttributesRespectNormalizationAndPlacement(int component, bool normalized, int maximum)
    {
        using var input = MakeGlb(component, normalized, maximum);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries);
        bool signed = component is 5120 or 5122;
        double edge = normalized ? 1 : maximum;
        double left = signed ? -edge : 0;
        Assert.Equal([new(left, 0, 0), new Vector3d(edge, 0, 0), new(0, edge, 0)], mesh.Vertices);
        Assert.Equal([Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ], mesh.Normals);
        Assert.Equal([new(left, 1), new Vector2d(edge, 1), new(0, 1 - edge)], mesh.UVs);
        Assert.Equal(2, scene.Instances.Count);
        Assert.Equal(mesh.Id, scene.Instances[1].GeometryId);
        var first = scene.Instances[0].Transform!.Value;
        var second = scene.Instances[1].Transform!.Value;
        Assert.Equal(new Vector3d(10 + 2 * edge, -30, 20), first.Apply(mesh.Vertices[1]));
        Assert.Equal(new Vector3d(40 + 3 * edge, -60, 50), second.Apply(mesh.Vertices[1]));
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        var roundTrip = GlbSceneReader.Load(output);
        Assert.Equal(scene.ComputeBounds(), roundTrip.ComputeBounds());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_BakesSelectedQuantizedUvsBeforeFlippingTheOrigin(bool requiredTransform)
    {
        using var input = MakeGlb(5122, false, 120, textured: true, requiredTransform: requiredTransform);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        Assert.Equal(texture.Id, Assert.Single(scene.Materials).TextureId);
        var mesh = Assert.Single(scene.Geometries);
        Assert.Equal([new Vector2d(-0.9375, 0.75), new(0.9375, 0.75), new(0, -0.1875)], mesh.UVs);
    }

    [Fact]
    public void Load_QuantizedSparsePositionsUseTheEncodedComponentSize()
    {
        using var input = MakeGlb(5122, true, 32767, sparse: true);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Equal([new Vector3d(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], Assert.Single(scene.Geometries).Vertices);
    }

    private static MemoryStream MakeGlb(int component, bool normalized, int maximum, bool textured = false, bool sparse = false, bool requiredTransform = false)
    {
        bool signed = component is 5120 or 5122;
        int left = signed ? (normalized ? -maximum - 1 : -maximum) : 0;
        int size = component is 5120 or 5121 ? 1 : 2;
        int normalType = size == 1 ? 5120 : 5122;
        int normalMaximum = size == 1 ? 127 : 32767;
        int stride = size * 12;
        // Three interleaved vertices, each aligned to four bytes. The fourth position and normal components are padding.
        var header = JsonNode.Parse($$$"""
            {"asset":{"version":"2.0"},"extensionsUsed":["KHR_mesh_quantization"],"extensionsRequired":["KHR_mesh_quantization"],
             "scene":0,"scenes":[{"nodes":[0,1]}],"nodes":[{"mesh":0,"scale":[2,2,2],"translation":[10,20,30]},
             {"mesh":0,"scale":[3,3,3],"translation":[40,50,60]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2}}]}],
             "buffers":[{"byteLength":{{{3 * stride}}}}],
             "bufferViews":[{"buffer":0,"byteLength":{{{3 * stride}}},"byteStride":{{{stride}}},"target":34962}],
             "accessors":[
             {"bufferView":0,"componentType":{{{component}}},"count":3,"type":"VEC3","min":[{{{left}}},0,0],"max":[{{{maximum}}},{{{maximum}}},0]},
             {"bufferView":0,"byteOffset":{{{size * 4}}},"componentType":{{{normalType}}},"count":3,"type":"VEC3","normalized":true},
             {"bufferView":0,"byteOffset":{{{size * 8}}},"componentType":{{{component}}},"count":3,"type":"VEC2"}]}
            """)!;
        header["accessors"]![0]!["normalized"] = normalized;
        header["accessors"]![2]!["normalized"] = normalized;
        byte[] png = textured ? Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR42mNocFAAAAIkAOGVpLGLAAAAAElFTkSuQmCC") : [];
        int length = 3 * stride;
        if (textured)
        {
            header["extensionsUsed"]!.AsArray().Add("KHR_texture_transform");
            if (requiredTransform) header["extensionsRequired"]!.AsArray().Add("KHR_texture_transform");
            header["bufferViews"]!.AsArray().Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = length, ["byteLength"] = png.Length });
            header["images"] = JsonNode.Parse("""[{"bufferView":1,"mimeType":"image/png"}]""");
            header["textures"] = JsonNode.Parse("""[{"source":0}]""");
            header["materials"] = JsonNode.Parse("""
                [{"pbrMetallicRoughness":{"baseColorTexture":{"index":0,"texCoord":1,
                 "extensions":{"KHR_texture_transform":{"offset":[0,0.25],"scale":[0.0078125,0.0078125]}}}}}]
                """);
            var primitive = header["meshes"]![0]!["primitives"]![0]!;
            primitive["material"] = 0;
            // The primary set is not the one the base-colour texture selects.
            primitive["attributes"]!["TEXCOORD_1"] = 2;
            primitive["attributes"]!.AsObject().Remove("TEXCOORD_0");
            length += (png.Length + 3) & ~3;
        }
        if (sparse)
        {
            var position = header["accessors"]![0]!.AsObject();
            position.Remove("bufferView");
            position["sparse"] = JsonNode.Parse("""{"count":3,"indices":{"bufferView":1,"componentType":5121},"values":{"bufferView":2}}""");
            header["bufferViews"]!.AsArray().Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = length, ["byteLength"] = 3 });
            header["bufferViews"]!.AsArray().Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = length + 4, ["byteLength"] = 9 * size });
            length += 4 + ((9 * size + 3) & ~3);
        }
        header["buffers"]![0]!["byteLength"] = length;
        string json = header.ToJsonString();
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write(28 + bytes.Length + length);
            writer.Write(bytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(bytes);
            writer.Write(length);
            writer.Write(0x004E4942u);
            foreach (var (x, y) in new[] { (left, 0), (maximum, 0), (0, maximum) })
            {
                Write(x); Write(y); Write(0);
                // Pad the three-component position and normal, and the UV pair.
                Write(0);
                Write(0); Write(0); Write(normalMaximum); Write(0);
                Write(x); Write(y); Write(0); Write(0);
            }
            if (textured)
            {
                writer.Write(png);
                while (stream.Position % 4 != 0) writer.Write((byte)0);
            }
            if (sparse)
            {
                writer.Write(new byte[] { 0, 1, 2, 0 });
                foreach (var (x, y) in new[] { (left, 0), (maximum, 0), (0, maximum) })
                {
                    Write(x); Write(y); Write(0);
                }
                while (stream.Position % 4 != 0) writer.Write((byte)0);
            }
            void Write(int value)
            {
                if (size == 1) writer.Write(unchecked((byte)value));
                else writer.Write(unchecked((ushort)value));
            }
        }
        stream.Position = 0;
        return stream;
    }
}
