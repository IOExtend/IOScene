using System.Text;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class ObjSceneWriterTests
{
    [Fact]
    public void Write_BakesPlacementAndPreservesWindingWhenMirrored()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Left panel\nf 9 8 7\\", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitZ], [0, 1, 2]);
        scene.Instances[0].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new(10, 20, 30));
        using var obj = new StringWriter();

        ObjSceneWriter.Write(scene, obj);

        string text = obj.ToString();
        Assert.Equal(["o Left_panel_f_9_8_7_", "v 10 20 30", "v 9 20 30", "v 10 20 31", "f 1 3 2"],
            text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var geometry = Assert.Single(ObjSceneReader.Load(input).Geometries);
        Assert.Equal([new(10, 20, 30), new(10, 20, 31), new(9, 20, 30)], geometry.Vertices);
    }

    [Fact]
    public void Write_KeepsTextureCoordinatesAcrossMixedObjectsAndMirroredPlacements()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Unmapped", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.AddMesh("Mapped", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [2, 0, 1]);
        scene.Geometries[1].UVs = [new(-0.25, 0.2), new(1.5, 0.4), new(0.75, 0.9)];
        scene.Instances.Add(new SceneInstance
        {
            Name = "Mirrored", ElementId = scene.Instances[1].ElementId, GeometryId = scene.Instances[1].GeometryId,
            Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new(5, 0, 0)),
        });
        scene.AddMesh("Unindexed", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.Geometries[2].UVs = [new(0, 0), new(1, 0), new(0, 1)];
        using var obj = new StringWriter();

        ObjSceneWriter.Write(scene, obj);

        string text = obj.ToString();
        var records = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["f 1 2 3", "f 6/3 4/1 5/2", "f 9/6 8/5 7/4", "f 10/7 11/8 12/9"],
            records.Where(record => record.StartsWith("f ", StringComparison.Ordinal)));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var geometries = ObjSceneReader.Load(input).Geometries;
        Assert.Null(geometries[0].UVs);
        Assert.Equal([new(0.75, 0.9), new(-0.25, 0.2), new(1.5, 0.4)], geometries[1].UVs);
        Assert.Equal([new(0.75, 0.9), new(1.5, 0.4), new(-0.25, 0.2)], geometries[2].UVs);
        Assert.Equal(scene.Geometries[2].UVs, geometries[3].UVs);
    }

    [Fact]
    public void Write_KeepsAuthoredNormalsUnderReflectionAndNonUniformShear()
    {
        var scene = new SceneDocument();
        scene.AddMesh("No attributes", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.AddMesh("UV only", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.Geometries[1].UVs = [new(0, 0), new(1, 0), new(0, 1)];
        scene.AddMesh("Normal only", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.Geometries[2].Normals = [Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ];
        scene.AddMesh("Normals and UV", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.Geometries[3].Normals = [new(1, 0, 1), new(0, 1, 1), Vector3d.UnitZ];
        scene.Geometries[3].UVs = scene.Geometries[1].UVs;
        scene.Instances[3].Transform = new(new(-2, 0, 0), new(1, 3, 0), new(0, 0, 4), new(10, 20, 30));
        using var obj = new StringWriter();

        ObjSceneWriter.Write(scene, obj);

        string text = obj.ToString();
        Assert.Equal(["f 1 2 3", "f 4/1 5/2 6/3", "f 7//1 8//2 9//3", "f 10/4/4 12/6/6 11/5/5"],
            text.Split(Environment.NewLine).Where(line => line.StartsWith("f ", StringComparison.Ordinal)));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var geometry = ObjSceneReader.Load(input).Geometries[3];
        Assert.Equal([new(10, 20, 30), new(11, 23, 30), new(8, 20, 30)], geometry.Vertices);
        var normals = Assert.IsAssignableFrom<IReadOnlyList<Vector3d>>(geometry.Normals);
        Assert.InRange((normals[0] - new Vector3d(-0.5, 1d / 6, 0.25).Normalized()).Length, 0, 1e-12);
        Assert.Equal(Vector3d.UnitZ, normals[1]);
        Assert.InRange((normals[2] - new Vector3d(0, 1d / 3, 0.25).Normalized()).Length, 0, 1e-12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_LeavesNormalsToConsumerWhenNotUsable(bool singular)
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.Geometries[0].Normals = [Vector3d.UnitZ, singular ? Vector3d.UnitZ : Vector3d.Zero, Vector3d.UnitZ];
        if (singular) scene.Instances[0].Transform = new(Vector3d.UnitX, Vector3d.UnitY, Vector3d.Zero, Vector3d.Zero);
        using var obj = new StringWriter();

        ObjSceneWriter.Write(scene, obj);

        Assert.DoesNotContain("vn ", obj.ToString());
        Assert.Contains("f 1 2 3", obj.ToString());
    }

    [Fact]
    public void Write_SkipsUnusedNormalsAndKeepsFaceCornerIndices()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Indexed", [Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY], [0, 2, 3]);
        var tilted = new Vector3d(0, 1, 1).Normalized();
        scene.Geometries[0].Normals = [Vector3d.UnitZ, Vector3d.Zero, tilted, Vector3d.UnitZ];
        scene.AddMesh("Next", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.Geometries[1].Normals = [Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ];
        using var obj = new StringWriter();

        ObjSceneWriter.Write(scene, obj);

        string text = obj.ToString();
        var records = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["f 1//1 3//2 4//3", "f 5//4 6//5 7//6"],
            records.Where(line => line.StartsWith("f ", StringComparison.Ordinal)));
        Assert.Equal(6, records.Count(line => line.StartsWith("vn ", StringComparison.Ordinal)));

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var geometries = ObjSceneReader.Load(input).Geometries;
        var normals = Assert.IsAssignableFrom<IReadOnlyList<Vector3d>>(geometries[0].Normals);
        Assert.Equal(Vector3d.UnitZ, normals[0]);
        Assert.InRange((normals[1] - tilted).Length, 0, 1e-12);
        Assert.Equal(Vector3d.UnitZ, normals[2]);
        Assert.Equal(scene.Geometries[1].Normals, geometries[1].Normals);
    }

    [Fact]
    public void Write_KeepsIndependentCornerOffsetsForMirroredIndexedFacesWithUvs()
    {
        var scene = new SceneDocument();
        scene.AddMesh("First", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], []);
        scene.Geometries[0].UVs = [new(0, 0), new(1, 0), new(0, 1)];
        scene.Geometries[0].Normals = [Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ];
        scene.AddMesh("Indexed", [Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY], [0, 3, 2]);
        scene.Geometries[1].UVs = [new(0, 0), new(0.25, 0.25), new(1, 0), new(0, 1)];
        scene.Geometries[1].Normals = [Vector3d.UnitZ, Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitZ];
        scene.Instances[1].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new(5, 0, 0));
        scene.Instances.Add(new SceneInstance
        {
            ElementId = scene.Instances[1].ElementId, GeometryId = scene.Instances[1].GeometryId,
            Name = "Unmirrored",
        });

        using var obj = new StringWriter { NewLine = "\n" };
        ObjSceneWriter.Write(scene, obj);
        var records = obj.ToString().Split('\n');
        Assert.Equal(["f 1/1/1 2/2/2 3/3/3", "f 4/4/4 6/6/5 7/7/6", "f 8/8/7 11/11/9 10/10/8"],
            records.Where(line => line.StartsWith("f ", StringComparison.Ordinal)));
        Assert.Equal(9, records.Count(line => line.StartsWith("vn ", StringComparison.Ordinal)));
        Assert.Equal(11, records.Count(line => line.StartsWith("vt ", StringComparison.Ordinal)));
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(obj.ToString()));
        var imported = ObjSceneReader.Load(data);
        Assert.Empty(imported.Validate());
        Assert.Equal([new(5, 0, 0), new(4, 0, 0), new(5, 1, 0)], imported.Geometries[1].Vertices);
        Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], imported.Geometries[1].UVs);
        Assert.Equal([Vector3d.UnitZ, Vector3d.UnitZ, Vector3d.UnitZ], imported.Geometries[1].Normals);
    }

    [Fact]
    public void Write_EmitsLinesPointsAndEffectiveMaterialColours()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Line", [Vector3d.Zero, Vector3d.UnitX], []);
        scene.Geometries[0].Topology = SceneTopology.Lines;
        scene.AddMesh("Point", [Vector3d.UnitZ], []);
        scene.Geometries[1].Topology = SceneTopology.Points;
        scene.Materials.Add(new SceneMaterial { Id = 1, Color = new(255, 0, 0) });
        scene.Instances[0].MaterialId = 1;
        scene.Instances[0].Color = new(0, 255, 0, 128);
        scene.Instances[1].MaterialId = 1;
        using var obj = new StringWriter();
        using var mtl = new StringWriter();

        ObjSceneWriter.Write(scene, obj, mtl, "model.mtl");

        string objText = obj.ToString();
        Assert.Contains("mtllib model.mtl", objText);
        Assert.Contains("usemtl material_1", objText);
        Assert.Contains("usemtl material_2", objText);
        Assert.Contains("l 1 2", objText);
        Assert.Contains("p 3", objText);
        string mtlText = mtl.ToString();
        Assert.Contains("Kd 0 1 0", mtlText);
        Assert.Contains("d 0.5019607843137255", mtlText);
        Assert.Contains("Kd 1 0 0", mtlText);
    }

    [Fact]
    public void Write_InvalidMaterialNameLeavesBothWritersEmpty()
    {
        using var obj = new StringWriter();
        using var mtl = new StringWriter();

        Assert.Throws<ArgumentException>(() => ObjSceneWriter.Write(new SceneDocument(), obj, mtl, "../model.mtl"));
        Assert.Empty(obj.ToString());
        Assert.Empty(mtl.ToString());
    }

    [Fact]
    public void Write_NumericRecordsKeepInvariantRoundTripText()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            var scene = new SceneDocument();
            scene.AddMesh("Point coordinates", [new(123456789.12345679, -0.125, 1e-110), new(1e120, -1e120, double.Epsilon)], []);
            scene.Geometries[0].Topology = SceneTopology.Points;
            using var obj = new StringWriter();
            obj.NewLine = "\n";
            ObjSceneWriter.Write(scene, obj);
            Assert.Equal("o Point_coordinates\nv 123456789.12345679 -0.125 1E-110\nv 1E+120 -1E+120 5E-324\np 1\np 2\n", obj.ToString());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Write_StandardWritersAndStringOverridesKeepIdenticalCoordinateRecords(string newLine)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            var scene = new SceneDocument();
            scene.AddMesh("Extreme points", [new(double.MaxValue, -double.MaxValue, double.Epsilon),
                new(1e-120, -0.0, -1e120)], []);
            scene.Geometries[0].Topology = SceneTopology.Points;
            scene.AddMesh("Mapped panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
            scene.Geometries[1].UVs = [new(-1e-100, 1e100), new(0.5, -0.0), new(double.Epsilon, -0.25)];
            scene.Geometries[1].Normals = [new(1, 0, 1), Vector3d.UnitZ, new(0, 1, 1)];
            scene.Instances[1].Transform = new(new(-2, 0, 0), new(1, 3, 0), new(0, 0, 4), new(10, 20, 30));
            using var expected = new StringOnlyWriter { NewLine = newLine };
            ObjSceneWriter.Write(scene, expected);
            Assert.Contains("v 1.7976931348623157E+308 -1.7976931348623157E+308 5E-324" + newLine, expected.ToString());
            Assert.Contains("vt -1E-100 1E+100" + newLine, expected.ToString());
            Assert.Contains("vn ", expected.ToString());
            Assert.Equal(11, expected.CoordinateLines);
            using var text = new StringWriter { NewLine = newLine };
            ObjSceneWriter.Write(scene, text);
            Assert.Equal(expected.ToString(), text.ToString());
            using var bytes = new MemoryStream();
            using (var stream = new StreamWriter(bytes, new UTF8Encoding(false), leaveOpen: true) { NewLine = newLine })
                ObjSceneWriter.Write(scene, stream);
            Assert.Equal(Encoding.UTF8.GetBytes(expected.ToString()), bytes.ToArray());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Write_StandardWritersAndStringOverridesKeepIdenticalIndexRecords(string newLine)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("ar-EG");
            var scene = new SceneDocument();
            for (int i = 0; i < 4; i++)
            {
                scene.AddMesh($"Panel {i}", [Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitX, Vector3d.UnitY], [0, 2, 3]);
                if ((i & 1) != 0)
                    scene.Geometries[i].UVs = [new(0, 0), new(0.25, 0.25), new(1, 0), new(0, 1)];
                if ((i & 2) != 0)
                    scene.Geometries[i].Normals = [Vector3d.UnitZ, Vector3d.Zero, Vector3d.UnitZ, Vector3d.UnitZ];
                scene.Instances[i].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new(5, 0, 0));
            }
            scene.AddMesh("Line", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [2, 0]);
            scene.Geometries[4].Topology = SceneTopology.Lines;
            scene.AddMesh("Point", [Vector3d.Zero, Vector3d.UnitZ], [1, 0]);
            scene.Geometries[5].Topology = SceneTopology.Points;
            using var expected = new StringOnlyWriter { NewLine = newLine };
            ObjSceneWriter.Write(scene, expected);
            Assert.Equal(7, expected.IndexLines);
            Assert.Equal(["f 1 4 3", "f 5/1 8/4 7/3", "f 9//1 12//3 11//2",
                "f 13/5/4 16/8/6 15/7/5", "l 19 17", "p 21", "p 20"],
                expected.ToString().Split(newLine).Where(line => line.StartsWith("f ", StringComparison.Ordinal)
                    || line.StartsWith("l ", StringComparison.Ordinal) || line.StartsWith("p ", StringComparison.Ordinal)));
            using var text = new StringWriter { NewLine = newLine };
            ObjSceneWriter.Write(scene, text);
            Assert.Equal(expected.ToString(), text.ToString());
            using var bytes = new MemoryStream();
            using (var stream = new StreamWriter(bytes, new UTF8Encoding(false), leaveOpen: true) { NewLine = newLine })
                ObjSceneWriter.Write(scene, stream);
            Assert.Equal(Encoding.UTF8.GetBytes(expected.ToString()), bytes.ToArray());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    private sealed class StringOnlyWriter : StringWriter
    {
        public int CoordinateLines { get; private set; }

        public int IndexLines { get; private set; }

        public override void WriteLine(string? value)
        {
            if (value is not null && (value.StartsWith("v ", StringComparison.Ordinal)
                || value.StartsWith("vt ", StringComparison.Ordinal) || value.StartsWith("vn ", StringComparison.Ordinal)))
                CoordinateLines++;
            if (value is not null && (value.StartsWith("f ", StringComparison.Ordinal)
                || value.StartsWith("l ", StringComparison.Ordinal) || value.StartsWith("p ", StringComparison.Ordinal)))
                IndexLines++;
            base.WriteLine(value);
        }

        public override void WriteLine(ReadOnlySpan<char> buffer) =>
            throw new InvalidOperationException("The caller's string overload must be preserved.");
    }

    [Fact]
    public void Save_ExportFailurePreservesAnExistingFile()
    {
        var scene = new SceneDocument();
        scene.AddMesh("Panel", [Vector3d.Zero, new(double.MaxValue, 0, 0), Vector3d.UnitY], [0, 1, 2]);
        scene.Instances[0].Transform = new(Vector3d.UnitX * 2, Vector3d.UnitY, Vector3d.UnitZ, Vector3d.Zero);
        string path = Path.Combine(Path.GetTempPath(), $"scene-{Guid.NewGuid():N}.obj");
        try
        {
            File.WriteAllText(path, "existing content");

            Assert.Throws<InvalidDataException>(() => ObjSceneWriter.Save(scene, path));
            Assert.Equal("existing content", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
