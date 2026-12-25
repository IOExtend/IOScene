using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbStreamTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Load_ConsumesOneContainerFromCurrentPosition(bool forwardOnly, bool extensionChunks)
    {
        byte[] first = MakeGlb(binary: true, extensionChunks);
        byte[] second = MakeGlb(binary: false, extensionChunks);
        using var source = new MemoryStream();
        source.Write(new byte[29]);
        source.Write(first);
        source.Write(second);
        source.WriteByte(73);
        source.Position = 29;
        using Stream input = forwardOnly ? new ForwardOnlyStream(source) : source;

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries);
        Assert.Equal(new Vector3d[] { new(1, 2, 3), new(4, 2, 3), new(1, 6, 3) }, mesh.Vertices);
        Assert.Equal(new Vector3d(10, -30, 20), Assert.Single(scene.Instances).Transform!.Value.Translation);
        Assert.Equal(29 + first.Length, source.Position);

        var next = GlbSceneReader.Load(input);
        Assert.Empty(next.Validate());
        Assert.Equal(Vector3d.Zero, Assert.Single(Assert.Single(next.Geometries).Vertices));
        Assert.Equal(29 + first.Length + second.Length, source.Position);
        Assert.Equal(73, input.ReadByte());
    }

    private static byte[] MakeGlb(bool binary, bool extensionChunks)
    {
        // The position data starts beyond the temporary forward-only copy buffer.
        const int offset = 8192;
        const int length = offset + 36;
        string json = binary ? $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],
             "nodes":[{"mesh":0,"translation":[10,20,30]}],"meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
             "buffers":[{"byteLength":{{{length}}}}],"bufferViews":[{"buffer":0,"byteOffset":{{{offset}}},"byteLength":36}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[1,2,3],"max":[4,6,3]}]}
            """ : """
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":0}]}],
             "accessors":[{"componentType":5126,"count":1,"type":"VEC3","min":[0,0,0],"max":[0,0,0]}]}
            """;
        byte[] text = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        const int firstExtensionSize = 12;
        const int secondExtensionSize = 8200;
        using var result = new MemoryStream();
        using var writer = new BinaryWriter(result);
        writer.Write(0x46546C67u);
        writer.Write(2u);
        writer.Write((uint)(20 + text.Length + (binary ? 8 + length : 0)
            + (extensionChunks ? 16 + firstExtensionSize + secondExtensionSize : 0)));
        writer.Write(text.Length);
        writer.Write(0x4E4F534Au);
        writer.Write(text);
        if (binary)
        {
            writer.Write(length);
            writer.Write(0x004E4942u);
            writer.Write(new byte[offset]);
            foreach (float coordinate in new float[] { 1, 2, 3, 4, 2, 3, 1, 6, 3 }) writer.Write(coordinate);
        }
        if (extensionChunks)
        {
            writer.Write(firstExtensionSize);
            writer.Write(0x41424344u);
            writer.Write(new byte[firstExtensionSize]);
            writer.Write(secondExtensionSize);
            writer.Write(0x45464748u);
            writer.Write(new byte[secondExtensionSize]);
        }
        return result.ToArray();
    }

    private sealed class ForwardOnlyStream(Stream source) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, Math.Min(count, 7));
        public override int Read(Span<byte> buffer) => source.Read(buffer[..Math.Min(buffer.Length, 7)]);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
