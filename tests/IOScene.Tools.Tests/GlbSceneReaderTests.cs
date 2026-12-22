using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbSceneReaderTests
{
    [Theory]
    [InlineData(5121, 255)]
    [InlineData(5123, 65535)]
    [InlineData(5126, 1)]
    public void Load_ReadsFirstTextureCoordinateSetWithAccessorOffsetAndStride(int componentType, int maximum)
    {
        using var input = MakeGlb(componentType, maximum);
        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var uvs = Assert.Single(scene.Geometries).UVs;
        Assert.NotNull(uvs);
        Assert.Equal(new Vector2d(0, 1), uvs[0]);
        Assert.Equal(new Vector2d(1, 0), uvs[1]);
        var sample = componentType == 5126 ? 0.25 : (maximum / 4) / (double)maximum;
        Assert.Equal(new Vector2d(sample, 1 - sample), uvs[2]);
    }

    [Fact]
    public void Load_ReadsImplicitZeroTextureCoordinates()
    {
        using var input = MakeGlb(5126, 1, implicitUvs: true);
        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var uvs = Assert.Single(scene.Geometries).UVs;
        Assert.Equal([new Vector2d(0, 1), new Vector2d(0, 1), new Vector2d(0, 1)], uvs);
    }

    [Fact]
    public void Load_RejectsAnImplicitUvCountThatDoesNotMatchPositions()
    {
        using var input = MakeGlb(5126, 1, implicitUvs: true, uvCount: 4);
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_KeepsPlacedImplicitPointsInJsonOnlyGlb(bool indexed)
    {
        using var input = MakeJsonOnlyGlb(indexed);
        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var points = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Points, points.Topology);
        Assert.Equal(Vector3d.Zero, Assert.Single(points.Vertices));
        if (indexed) Assert.Equal(0, Assert.Single(points.Indices));
        else Assert.Empty(points.Indices);
        Assert.Equal(2, scene.Instances.Count);
        Assert.Equal(new Vector3d(1, -3, 2), scene.Instances[0].Transform!.Value.Translation);
        Assert.Equal(new Vector3d(4, -6, 5), scene.Instances[1].Transform!.Value.Translation);
    }

    private static MemoryStream MakeJsonOnlyGlb(bool indexed)
    {
        var indicesProperty = indexed ? ",\"indices\":1" : "";
        var indicesAccessor = indexed ? """,{"type":"SCALAR","componentType":5121,"count":1}""" : "";
        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0,1]}],
             "nodes":[{"mesh":0,"translation":[1,2,3]},{"mesh":0,"translation":[4,5,6]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0{{{indicesProperty}}}}]}],
             "accessors":[{"type":"VEC3","componentType":5126,"count":1,"min":[0,0,0],"max":[0,0,0]}{{{indicesAccessor}}}]}
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(20 + bytes.Length));
            writer.Write((uint)bytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(bytes);
        }
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream MakeGlb(int componentType, int maximum, bool implicitUvs = false, int uvCount = 3)
    {
        const int stride = 12;
        const int positionsLength = 36;
        int bufferLength = positionsLength + (implicitUvs ? 0 : 3 * stride);
        string normalized = componentType == 5126 ? "false" : "true";
        string uvView = implicitUvs ? "" : $$"""
            ,{"buffer":0,"byteOffset":{{positionsLength}},"byteLength":{{3 * stride}},"byteStride":{{stride}},"target":34962}
            """;
        string uvSource = implicitUvs ? "" : "\"bufferView\":1,\"byteOffset\":4,";
        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1}}]}],
             "buffers":[{"byteLength":{{{bufferLength}}}}],
             "bufferViews":[{"buffer":0,"byteLength":{{{positionsLength}}},"target":34962}{{{uvView}}}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
                { {{{uvSource}}}"componentType":{{{componentType}}},"normalized":{{{normalized}}},"count":{{{uvCount}}},"type":"VEC2"}]}
            """;
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));

        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0x46546C67u);
            writer.Write(2u);
            writer.Write((uint)(28 + jsonBytes.Length + bufferLength));
            writer.Write((uint)jsonBytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(jsonBytes);
            writer.Write((uint)bufferLength);
            writer.Write(0x004E4942u);
            foreach (float coordinate in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 })
                writer.Write(coordinate);

            if (!implicitUvs)
            {
                WriteUv(0);
                WriteUv(1);
                WriteUv(0.25);
            }

            void WriteUv(double value)
            {
                writer.Write(0x01020304u); // four bytes before each UV pair
                if (componentType == 5121)
                {
                    writer.Write((byte)(value * maximum));
                    writer.Write((byte)(value * maximum));
                    writer.Write(new byte[6]);
                }
                else if (componentType == 5123)
                {
                    writer.Write((ushort)(value * maximum));
                    writer.Write((ushort)(value * maximum));
                    writer.Write(0u);
                }
                else
                {
                    writer.Write((float)value);
                    writer.Write((float)value);
                }
            }
        }
        stream.Position = 0;
        return stream;
    }
}
