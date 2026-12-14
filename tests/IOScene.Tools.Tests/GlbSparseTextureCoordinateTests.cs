using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbSparseTextureCoordinateTests
{
    [Theory]
    [InlineData(5121, 5126, false)]
    [InlineData(5123, 5121, false)]
    [InlineData(5125, 5123, true)]
    [InlineData(5121, 5126, true)]
    public void Load_OverlaysSparseTextureCoordinatesAndRoundTripsTheResult(int indexType, int componentType, bool denseBase)
    {
        using var input = MakeGlb(indexType, componentType, denseBase);
        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var expected = new[] { new Vector2d(1, 1), denseBase ? new Vector2d(1, 0) : new Vector2d(0, 1), new Vector2d(0, 0) };
        Assert.Equal(expected, Assert.Single(scene.Geometries).UVs);

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        var roundTrip = GlbSceneReader.Load(output);
        Assert.Equal(expected, Assert.Single(roundTrip.Geometries).UVs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Load_RejectsSparseTextureCoordinatesWithInvalidIndices(int lastIndex)
    {
        using var input = MakeGlb(5121, 5126, false, lastIndex);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    private static MemoryStream MakeGlb(int indexType, int componentType, bool denseBase, int lastIndex = 2)
    {
        int indexSize = indexType == 5121 ? 1 : indexType == 5123 ? 2 : 4;
        int componentSize = componentType == 5121 ? 1 : componentType == 5123 ? 2 : 4;
        int baseOffset = 36;
        int indexOffset = denseBase ? baseOffset + 3 * 12 : baseOffset;
        int valueOffset = indexOffset + ((4 + 2 * indexSize + 3) & ~3);
        int size = (valueOffset + 4 + 4 * componentSize + 3) & ~3;
        string baseView = denseBase ? ""","bufferView":3,"byteOffset":4""" : "";
        string denseView = denseBase ? $$"""
            ,{"buffer":0,"byteOffset":{{baseOffset}},"byteLength":36,"byteStride":12,"target":34962}
            """ : "";
        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1}}]}],
             "buffers":[{"byteLength":{{{size}}}}],
             "bufferViews":[{"buffer":0,"byteLength":36,"target":34962},
                {"buffer":0,"byteOffset":{{{indexOffset}}},"byteLength":{{{4 + 2 * indexSize}}}},
                {"buffer":0,"byteOffset":{{{valueOffset}}},"byteLength":{{{4 + 4 * componentSize}}}}{{{denseView}}}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
                {"componentType":{{{componentType}}},"normalized":{{{(componentType != 5126 ? "true" : "false")}}},"count":3,"type":"VEC2"{{{baseView}}},
                 "sparse":{"count":2,"indices":{"bufferView":1,"byteOffset":4,"componentType":{{{indexType}}}},
                           "values":{"bufferView":2,"byteOffset":4} } }]}
            """;
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));

        var bin = new byte[size];
        using (var writer = new BinaryWriter(new MemoryStream(bin, writable: true)))
        {
            foreach (float coordinate in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 })
                writer.Write(coordinate);
            if (denseBase)
            {
                writer.BaseStream.Position = baseOffset + 12 + 4;
                WriteComponent(1);
                WriteComponent(1);
            }
            writer.BaseStream.Position = indexOffset + 4;
            WriteIndex(0);
            WriteIndex(lastIndex);

            writer.BaseStream.Position = valueOffset + 4;
            WriteComponent(1);
            WriteComponent(0);
            WriteComponent(0);
            WriteComponent(1);

            void WriteComponent(int value)
            {
                if (componentSize == 1) writer.Write((byte)(value * byte.MaxValue));
                else if (componentSize == 2) writer.Write((ushort)(value * ushort.MaxValue));
                else writer.Write((float)value);
            }

            void WriteIndex(int value)
            {
                if (indexSize == 1) writer.Write((byte)value);
                else if (indexSize == 2) writer.Write((ushort)value);
                else writer.Write((uint)value);
            }
        }

        var glb = new MemoryStream();
        using (var writer = new BinaryWriter(glb, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(28 + jsonBytes.Length + bin.Length));
            writer.Write((uint)jsonBytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(jsonBytes);
            writer.Write((uint)bin.Length);
            writer.Write(0x004E4942u);
            writer.Write(bin);
        }
        glb.Position = 0;
        return glb;
    }
}
