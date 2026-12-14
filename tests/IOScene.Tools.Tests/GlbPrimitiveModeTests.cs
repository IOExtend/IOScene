using System.Buffers.Binary;
using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbPrimitiveModeTests
{
    [Theory]
    [InlineData("2", SceneTopology.Lines, new[] { 0, 1, 1, 2, 2, 3, 3, 0 })]
    [InlineData("3", SceneTopology.Lines, new[] { 0, 1, 1, 2, 2, 3 })]
    [InlineData("5", SceneTopology.Triangles, new[] { 0, 1, 2, 2, 1, 3 })]
    [InlineData("6", SceneTopology.Triangles, new[] { 0, 1, 2, 0, 2, 3 })]
    [InlineData("2.0", SceneTopology.Lines, new[] { 0, 1, 1, 2, 2, 3, 3, 0 })]
    [InlineData("5e0", SceneTopology.Triangles, new[] { 0, 1, 2, 2, 1, 3 })]
    public void Load_ExpandsConnectedPrimitivesWithoutReorderingVertices(string mode, SceneTopology topology, int[] order)
    {
        foreach (bool indexed in new[] { false, true })
        {
            using var input = MakeGlb(mode, indexed);
            var scene = GlbSceneReader.Load(input);
            var geometry = Assert.Single(scene.Geometries);
            Assert.Equal(topology, geometry.Topology);
            Assert.Equal(4, geometry.Vertices.Count);
            Assert.Equal(order.Select(i => indexed ? 3 - i : i), geometry.Indices);

            using var output = new MemoryStream();
            GlbSceneWriter.Write(scene, output);
            output.Position = 0;
            var restored = Assert.Single(GlbSceneReader.Load(output).Geometries);
            Assert.Equal(geometry.Vertices, restored.Vertices);
            Assert.Equal(geometry.Indices, restored.Indices);
            Assert.Equal(topology, restored.Topology);
        }
    }

    [Fact]
    public void Load_RejectsFractionalPrimitiveModeWithoutRounding()
    {
        using var input = MakeGlb("5.0000000000000000000000000000001", indexed: true);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    private static MemoryStream MakeGlb(string mode, bool indexed)
    {
        int size = indexed ? 52 : 48;
        string indexRef = indexed ? ""","indices":1""" : "";
        string view = indexed ? """,{"buffer":0,"byteOffset":48,"byteLength":4,"target":34963}""" : "";
        string indexAccessor = indexed ? """,{"bufferView":1,"componentType":5121,"count":4,"type":"SCALAR"}""" : "";
        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":{{{mode}}}{{{indexRef}}}} ]}],
             "buffers":[{"byteLength":{{{size}}}}],
             "bufferViews":[{"buffer":0,"byteLength":48,"target":34962}{{{view}}}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3","min":[0,0,0],"max":[1,1,0]}{{{indexAccessor}}}]}
            """;
        byte[] encoded = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        byte[] bin = new byte[size];
        ReadOnlySpan<float> positions = [0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0];
        for (int i = 0; i < positions.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(4 * i), positions[i]);
        if (indexed) new byte[] { 3, 2, 1, 0 }.CopyTo(bin, 48);

        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(28 + encoded.Length + size));
            writer.Write((uint)encoded.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(encoded);
            writer.Write((uint)size);
            writer.Write(0x004E4942u);
            writer.Write(bin);
        }
        stream.Position = 0;
        return stream;
    }
}
