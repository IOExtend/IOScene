using System.Globalization;
using System.Reflection;
using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbSparseTextureCoordinateTests
{
    [Theory]
    [InlineData(5121, 5126, false, null)]
    [InlineData(5123, 5121, false, null)]
    [InlineData(5125, 5123, true, null)]
    [InlineData(5121, 5126, true, null)]
    [InlineData(5121, 5126, false, "2.0")]
    [InlineData(5125, 5123, true, "2e0")]
    public void Load_OverlaysSparseTextureCoordinatesAndRoundTripsTheResult(int indexType, int componentType,
        bool denseBase, string? encodedSparseCount)
    {
        using var input = MakeGlb(indexType, componentType, denseBase, encodedSparseCount: encodedSparseCount);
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

    [Fact]
    public void Load_RejectsFractionalSparseCountWithoutRounding()
    {
        using var input = MakeGlb(5121, 5126, false, encodedSparseCount: "2.0000000000000000000000000000001");
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    [Theory]
    [InlineData(false, "5126")]
    [InlineData(true, "5126")]
    [InlineData(false, "5126.0")]
    [InlineData(true, "5126e0")]
    public void Load_AppliesSparsePositionsAndNormals(bool densePositionBase, string componentType)
    {
        using var input = MakeSparseVectorsGlb(densePositionBase, componentType, valueView: 2);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var mesh = Assert.Single(scene.Geometries);
        Assert.Equal(new[] { new Vector3d(densePositionBase ? 1 : 0, 0, 0), new(2, 0, 0), new(0, 3, 0) },
            mesh.Vertices);
        Assert.Equal(new[] { new Vector3d(0, 0, 1), new(0, 0, 1), new(0, 0, 1) }, mesh.Normals);
    }

    [Fact]
    public void Load_ValidatesSparseVectorLayoutBeforeDecodingDenseValues()
    {
        using var input = MakeSparseVectorsGlb(densePositionBase: true, componentType: "5126", valueView: 9,
            firstX: float.NaN);
        var error = Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
        Assert.Contains("buffer view is missing", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5121, 5121, false)]
    [InlineData(5123, 5125, true)]
    [InlineData(5125, 5123, false)]
    public void Load_AppliesSparsePrimitiveIndices(int componentType, int slotType, bool denseBase)
    {
        using var input = MakeSparsePrimitiveGlb(componentType, slotType, denseBase);
        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var expected = denseBase ? new[] { 3, 1, 2, 0, 2, 3 } : new[] { 0, 1, 2, 0, 2, 3 };
        Assert.Equal(expected, Assert.Single(scene.Geometries).Indices);

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        Assert.Equal(expected, Assert.Single(GlbSceneReader.Load(output).Geometries).Indices);
    }

    [Fact]
    public void Load_RejectsSparsePrimitiveIndexOutsidePositions()
    {
        using var input = MakeSparsePrimitiveGlb(5123, 5121, false, lastValue: 4);
        var error = Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
        Assert.Contains("primitive indices", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1e0")]
    public void Load_ReadsIntegralSparseIndexAccessorReferences(string accessorReference)
    {
        using var input = MakeSparsePrimitiveGlb(5121, 5121, denseBase: false, accessorReference: accessorReference);
        var primitive = Assert.Single(GlbSceneReader.Load(input).Geometries);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, primitive.Indices);
    }

    [Fact]
    public void Load_RejectsFractionalIndexAccessorReference()
    {
        using var input = MakeSparsePrimitiveGlb(5121, 5121, denseBase: false, accessorReference: "1.01");
        Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
    }

    [Theory]
    [InlineData(5121, (int)byte.MaxValue)]
    [InlineData(5123, (int)ushort.MaxValue)]
    public void Load_RejectsReservedMaximumInFinalSparseIndices(int componentType, int reservedIndex)
    {
        using var input = MakeSparsePrimitiveGlb(componentType, 5121, denseBase: false, lastValue: reservedIndex,
            positionCount: reservedIndex + 1);
        var error = Assert.Throws<InvalidDataException>(() => GlbSceneReader.Load(input));
        Assert.Contains("reserved", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_AppliesSparseReplacementBeforeValidatingDenseIndex()
    {
        using var input = MakeSparsePrimitiveGlb(5121, 5121, denseBase: true, replacedDenseValue: byte.MaxValue);
        var primitive = Assert.Single(GlbSceneReader.Load(input).Geometries);
        Assert.Equal(new[] { 3, 1, 2, 0, 2, 3 }, primitive.Indices);
    }

    [Theory]
    [InlineData(2, 3, 0)]
    [InlineData(3, 3, 2)]
    [InlineData(5, 4, 6)]
    [InlineData(6, 4, 6)]
    public void ImplicitIndexBudget_CountsTheDecodedAndExpandedLists(int mode, int totalMultiplier, int endAdjustment)
    {
        // Check the allocation policy without constructing or allocating a large mesh.
        var check = typeof(GlbSceneReader).GetMethod("CheckImplicitIndexBudget", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Action<int, int>>();
        int limit = 256 * 1024 * 1024 / sizeof(int);
        int maxCount = (limit + endAdjustment) / totalMultiplier;

        check(mode, maxCount);
        Assert.Throws<InvalidDataException>(() => check(mode, maxCount + 1));
    }

    private static MemoryStream MakeSparsePrimitiveGlb(int componentType, int slotType, bool denseBase,
        int lastValue = 3, string accessorReference = "1", int positionCount = 4, int replacedDenseValue = 3)
    {
        int width = componentType == 5121 ? 1 : componentType == 5123 ? 2 : 4;
        int slotWidth = slotType == 5121 ? 1 : slotType == 5123 ? 2 : 4;
        string baseView = denseBase ? ""","bufferView":1,"byteOffset":4""" : "";
        int positionBytes = positionCount * 12;
        const int denseIndexViewBytes = 28;
        const int sparseSlotViewBytes = 20;
        int slotOffset = positionBytes + denseIndexViewBytes;
        int valueOffset = slotOffset + sparseSlotViewBytes;
        int bufferSize = valueOffset + 32;
        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":{{{accessorReference}}}}]}],
             "buffers":[{"byteLength":{{{bufferSize}}}}],
             "bufferViews":[{"buffer":0,"byteLength":{{{positionBytes}}},"target":34962},
                {"buffer":0,"byteOffset":{{{positionBytes}}},"byteLength":{{{4 + 6 * width}}},"target":34963},
                {"buffer":0,"byteOffset":{{{slotOffset}}},"byteLength":{{{4 + 4 * slotWidth}}}},
                {"buffer":0,"byteOffset":{{{valueOffset}}},"byteLength":{{{4 + 4 * width}}}}],
             "accessors":[{"componentType":5126,"count":{{{positionCount}}},"type":"VEC3","bufferView":0,
                "min":[0,0,0],"max":[1,1,1]},
                {"componentType":{{{componentType}}},"count":6,"type":"SCALAR"{{{baseView}}},
                 "sparse":{"count":4,"indices":{"bufferView":2,"byteOffset":4,"componentType":{{{slotType}}}},
                           "values":{"bufferView":3,"byteOffset":4} } }]}
            """;
        byte[] bin = new byte[bufferSize];
        using (var writer = new BinaryWriter(new MemoryStream(bin, writable: true)))
        {
            foreach (float coordinate in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1 })
                writer.Write(coordinate);
            if (positionCount > 4)
            {
                writer.BaseStream.Position = positionBytes - 4;
                writer.Write(1f);
            }
            writer.BaseStream.Position = positionBytes + 4;
            foreach (int value in new[] { 3, replacedDenseValue, 3, 0, 3, 3 }) WriteValue(value, width);
            writer.BaseStream.Position = slotOffset + 4;
            foreach (int slot in new[] { 1, 2, 4, 5 }) WriteValue(slot, slotWidth);
            writer.BaseStream.Position = valueOffset + 4;
            foreach (int value in new[] { 1, 2, 2, lastValue }) WriteValue(value, width);

            void WriteValue(int value, int size)
            {
                if (size == 1) writer.Write((byte)value);
                else if (size == 2) writer.Write((ushort)value);
                else writer.Write((uint)value);
            }
        }

        return BuildGlb(json, bin);
    }

    private static MemoryStream MakeSparseVectorsGlb(bool densePositionBase, string componentType, int valueView,
        float? firstX = null)
    {
        string baseView = densePositionBase ? ""","bufferView":0""" : "";
        string json = $$$"""
            {"asset":{"version":"2.0"},"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1}}]}],
             "buffers":[{"byteLength":104}],
             "bufferViews":[{"buffer":0,"byteLength":36,"target":34962},
                {"buffer":0,"byteOffset":36,"byteLength":2},
                {"buffer":0,"byteOffset":40,"byteLength":24},
                {"buffer":0,"byteOffset":64,"byteLength":3},
                {"buffer":0,"byteOffset":68,"byteLength":36}],
             "accessors":[{"componentType":{{{componentType}}},"count":3,"type":"VEC3","min":[0,0,0],"max":[2,3,0]{{{baseView}}},
                "sparse":{"count":2,"indices":{"bufferView":1,"componentType":5121},"values":{"bufferView":{{{valueView}}}}} },
                {"componentType":{{{componentType}}},"count":3,"type":"VEC3",
                "sparse":{"count":3,"indices":{"bufferView":3,"componentType":5121},"values":{"bufferView":4}} }]}
            """;
        byte[] bin = new byte[104];
        using (var writer = new BinaryWriter(new MemoryStream(bin, writable: true)))
        {
            writer.Write(firstX ?? (densePositionBase ? 1f : 0f));
            writer.BaseStream.Position = 36;
            writer.Write((byte)1);
            writer.Write((byte)2);
            writer.BaseStream.Position = 40;
            foreach (float component in new float[] { 2, 0, 0, 0, 3, 0 })
                writer.Write(component);
            writer.BaseStream.Position = 64;
            writer.Write(new byte[] { 0, 1, 2, 0 });
            foreach (float component in new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 })
                writer.Write(component);
        }

        return BuildGlb(json, bin);
    }

    private static MemoryStream MakeGlb(int indexType, int componentType, bool denseBase, int lastIndex = 2,
        string? encodedSparseCount = null)
    {
        int indexSize = indexType == 5121 ? 1 : indexType == 5123 ? 2 : 4;
        int componentSize = componentType == 5121 ? 1 : componentType == 5123 ? 2 : 4;
        int baseOffset = 36;
        int indexOffset = denseBase ? baseOffset + 3 * 12 : baseOffset;
        int valueOffset = indexOffset + ((4 + 2 * indexSize + 3) & ~3);
        int size = (valueOffset + 4 + 4 * componentSize + 3) & ~3;
        string Number(int value) => encodedSparseCount is null
            ? value.ToString(CultureInfo.InvariantCulture)
            : FormattableString.Invariant($"{value}.0");
        string baseView = denseBase ? $$""","bufferView":{{Number(3)}},"byteOffset":{{Number(4)}}""" : "";
        string denseView = denseBase ? $$"""
            ,{"buffer":{{Number(0)}},"byteOffset":{{Number(baseOffset)}},"byteLength":{{Number(36)}},"byteStride":{{Number(12)}},"target":34962}
            """ : "";
        string json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1}}]}],
             "buffers":[{"byteLength":{{{size}}}}],
             "bufferViews":[{"buffer":0,"byteLength":36,"target":34962},
                {"buffer":{{{Number(0)}}},"byteOffset":{{{Number(indexOffset)}}},"byteLength":{{{Number(4 + 2 * indexSize)}}}},
                {"buffer":{{{Number(0)}}},"byteOffset":{{{Number(valueOffset)}}},"byteLength":{{{Number(4 + 4 * componentSize)}}}}{{{denseView}}}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
                {"componentType":{{{Number(componentType)}}},"normalized":{{{(componentType != 5126 ? "true" : "false")}}},"count":{{{Number(3)}}},"type":"VEC2"{{{baseView}}},
                 "sparse":{"count":{{{encodedSparseCount ?? "2"}}},"indices":{"bufferView":{{{Number(1)}}},"byteOffset":{{{Number(4)}}},"componentType":{{{Number(indexType)}}}},
                           "values":{"bufferView":{{{Number(2)}}},"byteOffset":{{{Number(4)}}}} } }]}
            """;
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

        return BuildGlb(json, bin);
    }

    private static MemoryStream BuildGlb(string json, byte[] bin)
    {
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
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
