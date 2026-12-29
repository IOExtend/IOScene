using System.IO.Compression;
using System.Xml.Linq;
using IOCoord;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class CoordinationTests
{
    [Fact]
    public void Grid_FindsExtendedCrossingAndUsesSegmentBoundsOnRequest()
    {
        var grid = new SceneGridSystem
        {
            Lines =
            [
                new() { Name = "A", Start = new(0, 0, 3), End = new(1, 0, 3) },
                new() { Name = "1", Start = new(2, 0.5, 3), End = new(2, 2, 3) },
            ]
        };
        var crossing = SceneGrid.NearestIntersection(grid, new(2, 0.25));
        Assert.NotNull(crossing);
        Assert.Equal(new Vector2d(2, 0), crossing.Value.Point);
        Assert.Equal(0.25, crossing.Value.Distance);
        Assert.Equal("A", SceneGrid.NearestLine(grid, new(1.7, 0.1))?.Line.Name);
        Assert.Equal("1", SceneGrid.NearestLine(grid, new(1.7, 0.1), segmentOnly: true)?.Line.Name);
    }

    [Fact]
    public void Diff_MatchesPersistentIdentityAndReportsMovementIndependentlyOfIdOrder()
    {
        var before = new SceneDocument();
        before.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]).SourceId = "panel";
        var after = new SceneDocument();
        after.AddMesh("Unidentified", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        after.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]).SourceId = "panel";
        Assert.Empty(SceneDiff.Compare(before, after).Changes);

        after.Instances[1].Transform = Transform3d.Translate(Vector3d.UnitZ);
        var comparison = SceneDiff.Compare(before, after);
        var change = Assert.Single(comparison.Changes);
        Assert.Equal(SceneChangeKind.Modified, change.Kind);
        Assert.False(change.MetadataChanged);
        Assert.True(change.GeometryChanged);
        Assert.Equal("panel", change.SourceId);
        Assert.Equal(1, comparison.UnidentifiedRevision);
    }

    [Theory]
    [InlineData(SceneTopology.Triangles)]
    [InlineData(SceneTopology.Lines)]
    [InlineData(SceneTopology.Points)]
    public void Diff_UsesEffectiveIndicesRatherThanTheirStorage(SceneTopology topology)
    {
        var vertices = new Vector3d[] { new(0, 0, 0), new(2, 0, 0), new(0, 1, 0),
            new(0, 0, 3), new(2, 0, 3), new(0, 1, 3) };
        var before = new SceneDocument();
        before.AddMesh("Part", vertices, []).SourceId = "part";
        before.Geometries[0].Topology = topology;
        var after = new SceneDocument();
        after.AddMesh("Part", vertices, [0, 1, 2, 3, 4, 5]).SourceId = "part";
        after.Geometries[0].Topology = topology;

        // Identical primitive records, not merely identical bounds.
        using var beforeObj = new StringWriter();
        using var afterObj = new StringWriter();
        ObjSceneWriter.Write(before, beforeObj);
        ObjSceneWriter.Write(after, afterObj);
        Assert.Equal(beforeObj.ToString(), afterObj.ToString());

        Assert.Empty(SceneDiff.Compare(before, after).Changes);
        Assert.Empty(SceneDiff.Compare(after, before).Changes);

        after.Geometries[0].Indices = [1, 0, 2, 3, 4, 5];
        Assert.True(Assert.Single(SceneDiff.Compare(before, after).Changes).GeometryChanged);
        Assert.True(Assert.Single(SceneDiff.Compare(after, before).Changes).GeometryChanged);

        after.Geometries[0].Indices = topology switch
        {
            SceneTopology.Triangles => [0, 1, 2],
            SceneTopology.Lines => [0, 1],
            _ => [0],
        };
        Assert.True(Assert.Single(SceneDiff.Compare(before, after).Changes).GeometryChanged);
        Assert.True(Assert.Single(SceneDiff.Compare(after, before).Changes).GeometryChanged);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, -500)]
    [InlineData(true, 500)]
    public void Diff_UsesPlacedTriangleWindingForMirroredGeometry(bool indexed, int scalePower)
    {
        Vector3d[] vertices = [Vector3d.Zero, new(2, 0, 0), Vector3d.UnitY,
            Vector3d.UnitZ, new(2, 0, 1), new(0, 1, 1)];
        var before = new SceneDocument();
        before.AddMesh("Part", vertices, indexed ? [0, 1, 2, 3, 4, 5] : []).SourceId = "part";
        var after = new SceneDocument();
        double scale = Math.ScaleB(1, scalePower);
        after.AddMesh("Part", vertices.Select(v => new Vector3d(-v.X, v.Y, v.Z) / scale).ToArray(),
            indexed ? [0, 1, 2, 3, 4, 5] : []).SourceId = "part";
        after.Instances[0].Transform = new(-Vector3d.UnitX * scale, Vector3d.UnitY * scale, Vector3d.UnitZ * scale, Vector3d.Zero);

        Assert.NotEqual(Obj(before), Obj(after));
        Assert.True(Assert.Single(SceneDiff.Compare(before, after).Changes).GeometryChanged);
        Assert.True(Assert.Single(SceneDiff.Compare(after, before).Changes).GeometryChanged);

        // Reversing each authored triangle under the mirror preserves the placed front.
        after.Geometries[0].Indices = [0, 2, 1, 3, 5, 4];
        Assert.Equal(Obj(before), Obj(after));
        Assert.Empty(SceneDiff.Compare(before, after).Changes);
        Assert.Empty(SceneDiff.Compare(after, before).Changes);

        static string Obj(SceneDocument scene)
        {
            using var writer = new StringWriter();
            ObjSceneWriter.Write(scene, writer);
            return writer.ToString();
        }
    }

    [Theory]
    [InlineData(SceneTopology.Lines)]
    [InlineData(SceneTopology.Points)]
    public void Diff_MirrorDoesNotReverseNonTriangleIndices(SceneTopology topology)
    {
        var before = new SceneDocument();
        before.AddMesh("Part", [Vector3d.Zero, Vector3d.UnitX], []).SourceId = "part";
        before.Geometries[0].Topology = topology;
        var after = new SceneDocument();
        after.AddMesh("Part", [Vector3d.Zero, -Vector3d.UnitX], [0, 1]).SourceId = "part";
        after.Geometries[0].Topology = topology;
        after.Instances[0].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, Vector3d.Zero);
        Assert.Empty(SceneDiff.Compare(before, after).Changes);
        Assert.Empty(SceneDiff.Compare(after, before).Changes);
    }

    [Fact]
    public void Diff_RejectsDuplicatePersistentIdentity()
    {
        var scene = new SceneDocument();
        scene.AddMesh("One", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]).SourceId = "ambiguous";
        scene.AddMesh("Two", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]).SourceId = "ambiguous";
        Assert.Throws<InvalidDataException>(() => SceneDiff.Compare(scene, scene));
    }

    [Theory]
    [InlineData("test")]
    [InlineData("clash")]
    [InlineData("first")]
    [InlineData("second")]
    [InlineData("first fallback")]
    [InlineData("second fallback")]
    public void Bcf_InvalidTopicTextDoesNotTouchDestination(string field)
    {
        var scene = new SceneDocument();
        var first = scene.AddMesh("Beam", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        var second = scene.AddMesh("Wall", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        var clash = new SceneClashResult { Id = "bad", Name = "Collision", Element1Id = first.Id, Element2Id = second.Id };
        var test = new SceneClashTest { Name = "Structure", Clashes = [clash] };
        scene.ClashTests.Add(new() { Name = "Earlier", Clashes = [new() { Id = "good", Name = "Valid" }] });
        scene.ClashTests.Add(test);
        const string invalid = "bad\u0001text";
        switch (field)
        {
            case "test": test.Name = invalid; break;
            case "clash": clash.Name = invalid; break;
            case "first": clash.Element1Name = invalid; break;
            case "second": clash.Element2Name = invalid; break;
            case "first fallback": first.Name = invalid; break;
            case "second fallback": second.Name = invalid; break;
        }

        using var output = new MemoryStream();
        byte[] original = [1, 2, 3, 4];
        output.Write(original);
        var error = Record.Exception(() => BcfClashWriter.Write(scene, output, "Author", DateTimeOffset.UnixEpoch));

        Assert.Equal(original, output.ToArray());
        Assert.Equal(original.Length, output.Position);
        Assert.IsType<ArgumentException>(error);
    }

    [Fact]
    public void Bcf_ValidatesOnlyExportedTextAndPreservesUnicode()
    {
        var scene = new SceneDocument();
        var first = scene.AddMesh("Unused\u0001name", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        scene.ClashTests.Add(new() { Name = "Unused\u0001test" });
        scene.ClashTests.Add(new()
        {
            Name = "结构 & окна",
            Clashes = [new() { Id = "local", Name = "", Element1Id = first.Id, Element1Name = "梁 😀", Element2Name = "Стена" }],
        });
        using var output = new MemoryStream();
        BcfClashWriter.Write(scene, output, "Автор", DateTimeOffset.UnixEpoch);
        output.Position = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        using var stream = Assert.Single(zip.Entries, entry => entry.Name == "markup.bcf").Open();
        var topic = XElement.Load(stream).Element("Topic")!;
        Assert.Equal("结构 & окна", (string?)topic.Element("Title"));
        Assert.Equal("Автор", (string?)topic.Element("CreationAuthor"));
        Assert.Contains("梁 😀 / Стена", (string?)topic.Element("Description"));
    }

    [Fact]
    public void Bcf_WritesTopicAndSelectsOnlyKnownIfcComponents()
    {
        var scene = new SceneDocument();
        var element = scene.AddMesh("Beam", [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
        element.IfcGuid = "0" + new string('A', 21);
        scene.ClashTests.Add(new SceneClashTest
        {
            Name = "Structure",
            Clashes =
            [
                new() { Id = "local", Name = "Beam / wall", Element1Id = element.Id, Element2Name = "Wall",
                    Point = new(1, 2, 3), Status = SceneClashStatus.Reviewed }
            ]
        });
        using var output = new MemoryStream();
        BcfClashWriter.Write(scene, output, "Author", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        output.Position = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.Equal("2.1", (string?)Load(zip.GetEntry("bcf.version")!).Attribute("VersionId"));
        var markupEntry = Assert.Single(zip.Entries, item => item.Name == "markup.bcf");
        var markup = Load(markupEntry);
        var topic = markup.Element("Topic")!;
        string topicId = (string)topic.Attribute("Guid")!;
        Assert.True(Guid.TryParseExact(topicId, "D", out _));
        Assert.NotNull(zip.GetEntry(topicId + "/"));
        Assert.Equal("Reviewed", (string?)topic.Attribute("TopicStatus"));
        Assert.Equal("Author", (string?)topic.Element("CreationAuthor"));
        Assert.Contains("Point (m): 1, 2, 3", (string?)topic.Element("Description"));
        var viewpoint = Load(zip.GetEntry(topicId + "/viewpoint.bcfv")!);
        var component = Assert.Single(viewpoint.Descendants("Component"));
        Assert.Equal(element.IfcGuid, (string?)component.Attribute("IfcGuid"));
        Assert.Equal((string?)markup.Element("Viewpoints")!.Attribute("Guid"), (string?)viewpoint.Attribute("Guid"));

        static XElement Load(ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            return XElement.Load(stream);
        }
    }
}
