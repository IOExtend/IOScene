using System.Collections;
using IOCoord;

namespace IOScene.Tools.Tests;

public class SceneClashTests
{
    [Fact]
    public void Intersections_UsePlacedTrianglesAndReportOneResultPerPair()
    {
        var scene = new SceneDocument();
        var horizontal = scene.AddMesh("Slab", [new(0, 0, 0), new(2, 0, 0), new(0, 2, 0)], [0, 1, 2]);
        var vertical = scene.AddMesh("Panel", [new(0, 0, -1), new(0, 0, 1), new(0, 1, 0.5)], [0, 1, 2]);
        scene.Instances[1].Transform = Transform3d.Translate(new(0.5, 0.5, 0));
        for (int i = 1; i <= 12; i++)
        {
            scene.Instances.Add(new SceneInstance
            {
                ElementId = horizontal.Id,
                GeometryId = scene.Geometries[0].Id,
                Transform = Transform3d.Translate(new(i * 5, 0, 0)),
            });
        }

        var test = SceneClash.FindSurfaceIntersections(scene, [horizontal.Id, vertical.Id], [vertical.Id, horizontal.Id]);

        var contact = Assert.Single(test.Clashes);
        Assert.Equal(horizontal.Id, contact.Element1Id);
        Assert.Equal(vertical.Id, contact.Element2Id);
        Assert.Equal(new Vector3d(0.5, 0.5, 0), contact.Point);
        Assert.Null(contact.Distance);
        Assert.Empty(scene.ClashTests);
    }

    [Fact]
    public void Intersections_CheckCoplanarCrossingsAndRejectOverlappingBoundsAlone()
    {
        var scene = new SceneDocument();
        var slab = scene.AddMesh("Slab", [new(0, 0, 0), new(4, 0, 0), new(2, 4, 0)], [0, 1, 2]);
        var crossing = scene.AddMesh("Crossing", [new(0, 3, 0), new(4, 3, 0), new(2, -1, 0)], [0, 1, 2]);
        var outside = scene.AddMesh("Outside", [new(3.5, 3.5, 0), new(5, 3.5, 0), new(4, 5, 0)], [0, 1, 2]);

        var test = SceneClash.FindSurfaceIntersections(scene, [slab.Id], [crossing.Id, outside.Id]);

        var contact = Assert.Single(test.Clashes);
        Assert.Equal(crossing.Id, contact.Element2Id);
        Assert.Equal(0, contact.Point.Z);
    }

    [Fact]
    public void Clearances_KeepTheShortestGapAcrossPlacementsAndIncludeTheLimit()
    {
        var scene = new SceneDocument();
        var first = scene.AddMesh("Slab", [new(0, 0, 0), new(4, 0, 0), new(0, 4, 0)], [0, 1, 2]);
        var second = scene.AddMesh("Duct", [new(1, 1, 0), new(2, 1, 0), new(1, 2, 0)], [0, 1, 2]);
        scene.Instances[1].Transform = Transform3d.Translate(new(0, 0, 0.75));
        scene.Instances.Add(new SceneInstance
        {
            ElementId = second.Id,
            GeometryId = scene.Geometries[1].Id,
            Transform = Transform3d.Translate(new(0, 0, 0.25)),
        });

        var result = Assert.Single(SceneClash.FindSurfaceClearances(scene, [first.Id], [second.Id], 1).Clashes);
        Assert.Equal(0.25, result.Distance);
        Assert.Equal(new Vector3d(1, 1, 0.125), result.Point);
        Assert.Single(SceneClash.FindSurfaceClearances(scene, [second.Id], [first.Id], 0.25).Clashes);
        Assert.Empty(SceneClash.FindSurfaceClearances(scene, [first.Id], [second.Id], 0.24).Clashes);
        Assert.Empty(scene.ClashTests);
    }

    [Fact]
    public void Clearances_MeasureAnInteriorEdgePairAndKeepIntersectingPairsAtZero()
    {
        var scene = new SceneDocument();
        var slab = scene.AddMesh("Slab", [new(0, 0, 0), new(4, 0, 0), new(2, 4, 0)], [0, 1, 2]);
        var crossing = scene.AddMesh("Crossing", [new(0, 3, 0), new(4, 3, 0), new(2, -1, 0)], [0, 1, 2]);
        scene.Instances[1].Transform = Transform3d.Translate(new(0, 0, 1.25));

        var result = Assert.Single(SceneClash.FindSurfaceClearances(scene, [slab.Id], [crossing.Id], 1.25).Clashes);
        Assert.Equal(1.25, result.Distance!.Value, 12);
        Assert.Equal(0.625, result.Point.Z, 12);

        scene.Instances[1].Transform = Transform3d.Identity;
        result = Assert.Single(SceneClash.FindSurfaceClearances(scene, [slab.Id], [crossing.Id], 0).Clashes);
        Assert.Equal(0, result.Distance);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Clearances_RejectInvalidLimits(double limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SceneClash.FindSurfaceClearances(new SceneDocument(), [], [], limit));
    }

    [Fact]
    public void HardClashes_UseOnlyBoundsOfContactingInstancesForTheDepth()
    {
        var scene = new SceneDocument();
        var first = AddBox(scene, "Wall", Vector3d.Zero, 2);
        var second = AddBox(scene, "Column", new(1.5, 0.25, 0.25), 2);
        scene.Instances.Add(new SceneInstance
        {
            ElementId = second.Id,
            GeometryId = scene.Geometries[1].Id,
            Transform = Transform3d.Translate(new(-12, 0, 0)),
        });

        var clash = Assert.Single(SceneClash.FindHardClashes(scene, [first.Id], [second.Id], 0.5).Clashes);
        Assert.Equal(-0.5, clash.Distance);
        Assert.Empty(SceneClash.FindHardClashes(scene, [first.Id], [second.Id], 0.51).Clashes);
        Assert.Equal(-0.5, Assert.Single(SceneClash.FindBoundingBoxOverlaps(scene, [first.Id], [second.Id]).Clashes).Distance);
    }

    [Fact]
    public void HardClashes_IgnoreUnusedVerticesWhenEstimatingContactDepth()
    {
        var scene = new SceneDocument();
        var first = AddBox(scene, "Wall", Vector3d.Zero, 2);
        var second = AddBox(scene, "Column", new(1.5, 0.25, 0.25), 2);
        var geometry = scene.Geometries[0];
        geometry.Vertices = [.. geometry.Vertices, new(100, 100, 100)];

        Assert.Equal(-0.5, Assert.Single(SceneClash.FindHardClashes(scene, [first.Id], [second.Id]).Clashes).Distance);
        Assert.Empty(SceneClash.FindHardClashes(scene, [first.Id], [second.Id], 0.51).Clashes);
        Assert.Equal(-0.5, Assert.Single(SceneClash.FindBoundingBoxOverlaps(scene, [first.Id], [second.Id]).Clashes).Distance);
    }

    [Theory]
    [InlineData(SceneTopology.Points)]
    [InlineData(SceneTopology.Lines)]
    [InlineData(SceneTopology.Triangles)]
    public void BoundingBoxOverlaps_IgnoreUnreferencedPositions(SceneTopology topology)
    {
        var scene = new SceneDocument();
        var element = scene.AddMesh("Indexed", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(100, 100, 100)],
            topology == SceneTopology.Points ? [0] : topology == SceneTopology.Lines ? [0, 1] : [0, 1, 2]);
        scene.Geometries[0].Topology = topology;
        scene.Instances[0].Transform = Transform3d.Translate(new(10, 0, 0));
        var near = AddBox(scene, "Near", new(9.5, -0.5, -0.5), 1);
        var far = AddBox(scene, "Far", new(50, 50, 50), 1);

        var overlap = Assert.Single(SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [near.Id, far.Id]).Clashes);
        Assert.Equal(near.Id, overlap.Element2Id);
    }

    [Fact]
    public void BoundingBoxOverlaps_IgnoreUnreferencedPositionsOfAGeometryPlacedTwice()
    {
        var scene = new SceneDocument();
        Vector3d[] vertices = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(100, 100, 100)];
        var first = scene.AddMesh("First", vertices, [0, 1, 2]);
        var second = scene.AddMesh("Second", vertices, [0, 1, 2]);
        scene.Instances[1].GeometryId = scene.Instances[0].GeometryId;
        scene.Instances[1].Transform = Transform3d.Translate(new(1000, 0, 0));
        var nearFirst = AddBox(scene, "Near first", new(-0.5, -0.5, -0.5), 1);
        var nearSecond = AddBox(scene, "Near second", new(999.5, -0.5, -0.5), 1);
        var farFirst = AddBox(scene, "Far first", new(50, 50, 50), 1);
        var farSecond = AddBox(scene, "Far second", new(1050, 50, 50), 1);

        var pairs = SceneClash.FindBoundingBoxOverlaps(scene, [first.Id, second.Id],
            [nearFirst.Id, nearSecond.Id, farFirst.Id, farSecond.Id]).Clashes
            .Select(clash => (clash.Element1Id, clash.Element2Id)).Order();
        Assert.Equal([(first.Id, nearFirst.Id), (second.Id, nearSecond.Id)], pairs);
    }

    [Fact]
    public void BoundingBoxOverlaps_UseDistinctReferencedVerticesInPlacedCoordinates()
    {
        var scene = new SceneDocument();
        var element = scene.AddMesh("Indexed",
            [new(0, 0, 0), new(2, 0, 0), new(0, 2, 0), new(0, 0, 0), new(2, 0, 0), new(0, 2, 0), new(100, 100, 100)],
            [0, 1, 2, 3, 4, 5]);
        double diagonal = Math.Sqrt(0.5);
        scene.Instances[0].Transform = new Transform3d(
            new(diagonal, diagonal, 0), new(-diagonal, diagonal, 0), Vector3d.UnitZ, Vector3d.Zero);
        // The rotated triangle spans x in [-sqrt(2), sqrt(2)] and y in [0, sqrt(2)], while its
        // transformed local box would reach y = 2 sqrt(2). The unreferenced corner is at 100.
        var near = AddBox(scene, "Near", new(-1.4, 0.2, -0.1), 0.5);
        var clear = AddBox(scene, "Clear", new(0, 1.6, 0), 0.5);

        var overlap = Assert.Single(SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [near.Id, clear.Id]).Clashes);
        Assert.Equal(near.Id, overlap.Element2Id);
    }

    [Fact]
    public void BoundingBoxOverlaps_ObserveCancellationWhileScanningRepeatedIndices()
    {
        var scene = new SceneDocument();
        var element = scene.AddMesh("Indexed", [new(0, 0, 0), new(2, 0, 0), new(0, 2, 0)], [0, 1, 2]);
        var other = AddBox(scene, "Other", new(0.5, 0.5, 0), 1);
        const int count = 99_999;
        var repeated = new int[count];
        for (int i = 0; i < count; i += 3)
        {
            repeated[i] = 0;
            repeated[i + 1] = 1;
            repeated[i + 2] = 2;
        }
        using var cancellation = new CancellationTokenSource();
        var indices = new CancellingIndexList(repeated, count + 2048, cancellation);
        scene.Geometries[0].Indices = indices;

        Assert.ThrowsAny<OperationCanceledException>(() =>
            SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [other.Id], cancellationToken: cancellation.Token));
        Assert.InRange(indices.AccessCount, count + 2048, count + 2048 + 1024);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void BoundingBoxOverlaps_EnumerateWholeVertexTablesSequentially(bool indexed, int placements)
    {
        var scene = new SceneDocument();
        var vertices = new CountingVertexList(
        [
            new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0),
            new(0, 0, 1), new(1, 0, 1), new(0, 1, 1), new(1, 1, 1),
        ]);
        int[] indices = indexed ? [0, 1, 2, 3, 4, 5, 6, 7] : [];
        var element = scene.AddMesh("Points", vertices, indices);
        scene.Geometries[0].Topology = SceneTopology.Points;
        for (int placement = 1; placement < placements; placement++)
        {
            scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = scene.Geometries[0].Id,
                Transform = Transform3d.Translate(new(0, 0, 5 * placement)),
            });
        }
        var other = AddBox(scene, "Box", new(-0.5, -0.5, -0.5), 1);

        Assert.NotEmpty(SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [other.Id]).Clashes);
        Assert.Equal(0, vertices.IndexerAccesses);
        Assert.True(vertices.Enumerations > 0);
    }

    // Three of eight positions are stored as the referenced list, six of eight as the omitted one.
    [Theory]
    [InlineData(new[] { 1, 4, 6 }, 1)]
    [InlineData(new[] { 1, 4, 6 }, 2)]
    [InlineData(new[] { 0, 1, 3, 4, 6, 7 }, 1)]
    [InlineData(new[] { 0, 1, 3, 4, 6, 7 }, 2)]
    public void BoundingBoxOverlaps_EnumeratePartlyReferencedVertexTablesSequentially(int[] indices, int placements)
    {
        var scene = new SceneDocument();
        var vertices = new CountingVertexList(Enumerable.Range(0, 8)
            .Select(i => indices.Contains(i) ? new Vector3d(i, 0, 0) : new Vector3d(100, 100, 100)).ToArray());
        var element = scene.AddMesh("Points", vertices, indices);
        scene.Geometries[0].Topology = SceneTopology.Points;
        for (int placement = 1; placement < placements; placement++)
        {
            scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = scene.Geometries[0].Id,
                Transform = Transform3d.Translate(new(0, 0, 5.0 * placement)),
            });
        }
        var first = AddBox(scene, "First", new(indices[0] - 0.5, -0.5, -0.5), 0.75);
        var last = AddBox(scene, "Last", new(indices[^1] - 0.25, -0.5, -0.5), 0.75);
        var unused = AddBox(scene, "Unused", new(99.5, 99.5, 99.5), 1);

        var clashes = SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [first.Id, last.Id, unused.Id]).Clashes;

        Assert.Equal([first.Id, last.Id], clashes.Select(clash => clash.Element2Id));
        Assert.Equal(0, vertices.IndexerAccesses);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, 1)]
    [InlineData(new[] { 1, 4, 6 }, 2)]
    public void BoundingBoxOverlaps_EnumerateDerivedVertexListsSequentially(int[] indices, int placements)
    {
        var scene = new SceneDocument();
        var vertices = new DerivedVertexList(Enumerable.Range(0, 8).Select(i => new Vector3d(i, 0, 0)));
        var element = scene.AddMesh("Points", vertices, indices);
        scene.Geometries[0].Topology = SceneTopology.Points;
        if (placements == 2)
        {
            scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = scene.Geometries[0].Id,
                Transform = Transform3d.Translate(new(0, 0, 5)),
            });
        }
        var box = AddBox(scene, "Box", new(3, -0.5, placements == 2 ? 4.5 : -0.5), 1);

        Assert.Single(SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [box.Id]).Clashes);
        Assert.Equal(0, vertices.IndexerAccesses);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void BoundingBoxOverlaps_ScanIndexListsSequentially(int placements)
    {
        var scene = new SceneDocument();
        var indices = new CountingIndexList([0, 1, 2, 3, 4, 5]);
        var element = scene.AddMesh("Points",
        [
            new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0), new(0, 0, 1), new(1, 0, 1),
        ], indices);
        scene.Geometries[0].Topology = SceneTopology.Points;
        for (int placement = 1; placement < placements; placement++)
        {
            scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = scene.Geometries[0].Id,
                Transform = Transform3d.Translate(new(0, 0, 5 * placement)),
            });
        }
        var other = AddBox(scene, "Box", new(-0.5, -0.5, -0.5), 1);

        Assert.NotEmpty(SceneClash.FindBoundingBoxOverlaps(scene, [element.Id], [other.Id]).Clashes);
        Assert.Equal(0, indices.IndexerAccesses);
        Assert.True(indices.Enumerations > 0);
    }

    [Theory]
    [InlineData(1, 64 * 1024)]
    [InlineData(2, 128 * 1024)]
    public void BoundingBoxOverlaps_BoundAllocationsForSharedVertexSelections(int step, int extraBytes)
    {
        var full = CreateGridScene(1, omitLastVertex: false);
        var partial = CreateGridScene(step, omitLastVertex: true);
        var fullBytes = MeasureOverlapAllocation(full);
        var partialBytes = MeasureOverlapAllocation(partial);

        Assert.True(partialBytes <= fullBytes + extraBytes,
            $"A partial selection allocated {partialBytes} bytes per query against {fullBytes} bytes for a full selection.");
    }

    [Fact]
    public void HardClashes_RetainZeroDepthSurfaceContacts()
    {
        var scene = new SceneDocument();
        var first = AddBox(scene, "Wall", Vector3d.Zero, 2);
        var second = AddBox(scene, "Column", new(2, 0, 0), 2);

        var clash = Assert.Single(SceneClash.FindHardClashes(scene, [first.Id], [second.Id], 0.1).Clashes);
        Assert.Equal(0, clash.Distance);
        Assert.Equal(2, clash.Point.X);
    }

    [Fact]
    public void BoundingBoxOverlaps_IncludeNestedBoxesWithNoSurfaceContact()
    {
        var scene = new SceneDocument();
        var first = AddBox(scene, "Outer", Vector3d.Zero, 4);
        var second = AddBox(scene, "Inner", new(1, 1, 1), 1);
        var disjoint = AddBox(scene, "Outside", new(12, 0, 0), 1);

        Assert.Empty(SceneClash.FindHardClashes(scene, [first.Id], [second.Id, disjoint.Id]).Clashes);
        var overlap = Assert.Single(SceneClash.FindBoundingBoxOverlaps(scene, [first.Id], [second.Id, disjoint.Id]).Clashes);
        Assert.Equal(second.Id, overlap.Element2Id);
        Assert.Equal(new Vector3d(1.5, 1.5, 1.5), overlap.Point);
        Assert.Equal(-1, overlap.Distance);
    }

    [Fact]
    public void Duplicates_ComparePlacedVerticesAndEffectiveIndexOrder()
    {
        var scene = new SceneDocument();
        Vector3d[] vertices = [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY];
        var original = scene.AddMesh("Original", vertices, [0, 1, 2]);
        var matching = scene.AddMesh("Matching", vertices, []);
        var reordered = scene.AddMesh("Reordered", vertices, [0, 2, 1]);
        var points = scene.AddMesh("Points", vertices, [0, 1, 2]);
        scene.Geometries[3].Topology = SceneTopology.Points;
        scene.Instances[1].Transform = Transform3d.Translate(new(0, 0, 0.125));
        long[] selection = [original.Id, matching.Id, reordered.Id, points.Id];

        var duplicate = Assert.Single(SceneClash.FindDuplicates(scene, [original.Id], selection, 0.125).Clashes);
        Assert.Equal(matching.Id, duplicate.Element2Id);
        Assert.Equal(0, duplicate.Distance);
        Assert.Empty(SceneClash.FindDuplicates(scene, [original.Id], selection, 0.124).Clashes);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, -500)]
    [InlineData(true, 500)]
    public void Duplicates_CompareEffectiveWindingUnderMirrors(bool indexed, int scalePower)
    {
        var scene = new SceneDocument();
        Vector3d[] vertices = [Vector3d.Zero, new(2, 0, 0), Vector3d.UnitY,
            Vector3d.UnitZ, new(2, 0, 1), new(0, 1, 1)];
        var original = scene.AddMesh("Original", vertices, indexed ? [0, 1, 2, 3, 4, 5] : []);
        double scale = Math.ScaleB(1, scalePower);
        var mirrored = scene.AddMesh("Mirrored", vertices.Select(v => new Vector3d(-v.X, v.Y, v.Z) / scale).ToArray(),
            indexed ? [0, 1, 2, 3, 4, 5] : []);
        scene.Instances[1].Transform = new(-Vector3d.UnitX * scale, Vector3d.UnitY * scale, Vector3d.UnitZ * scale, Vector3d.Zero);

        Assert.Empty(SceneClash.FindDuplicates(scene, [original.Id], [mirrored.Id]).Clashes);
        Assert.Empty(SceneClash.FindDuplicates(scene, [mirrored.Id], [original.Id]).Clashes);
        scene.Geometries[1].Indices = [0, 2, 1, 3, 5, 4];
        Assert.Single(SceneClash.FindDuplicates(scene, [original.Id], [mirrored.Id]).Clashes);
        Assert.Single(SceneClash.FindDuplicates(scene, [mirrored.Id], [original.Id]).Clashes);
    }

    [Fact]
    public void Duplicates_SharedGeometryCanHaveDifferentEffectiveWinding()
    {
        var scene = new SceneDocument();
        var first = scene.AddMesh("Panel", [Vector3d.Zero, Vector3d.UnitY, Vector3d.UnitZ], [0, 1, 2]);
        var second = scene.AddMesh("Mirrored panel", [Vector3d.Zero, Vector3d.UnitY, Vector3d.UnitZ], [0, 1, 2]);
        scene.Instances[1].GeometryId = scene.Instances[0].GeometryId;
        scene.Instances[1].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, Vector3d.Zero);
        Assert.Empty(SceneClash.FindDuplicates(scene, [first.Id], [second.Id]).Clashes);
        scene.Instances[0].Transform = scene.Instances[1].Transform;
        Assert.Single(SceneClash.FindDuplicates(scene, [first.Id], [second.Id]).Clashes);
    }

    [Theory]
    [InlineData(SceneTopology.Lines)]
    [InlineData(SceneTopology.Points)]
    public void Duplicates_MirrorDoesNotReverseNonTriangleIndices(SceneTopology topology)
    {
        var scene = new SceneDocument();
        var first = scene.AddMesh("Original", [Vector3d.Zero, Vector3d.UnitX], []);
        var second = scene.AddMesh("Mirrored", [Vector3d.Zero, -Vector3d.UnitX], [0, 1]);
        scene.Geometries[0].Topology = topology;
        scene.Geometries[1].Topology = topology;
        scene.Instances[1].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, Vector3d.Zero);
        Assert.Single(SceneClash.FindDuplicates(scene, [first.Id], [second.Id]).Clashes);
        scene.Geometries[1].Indices = [1, 0];
        Assert.Empty(SceneClash.FindDuplicates(scene, [first.Id], [second.Id]).Clashes);
    }

    [Fact]
    public void Containment_IsDirectionalAndAcceptsMirroredClosedGeometry()
    {
        var scene = new SceneDocument();
        var outer = AddBox(scene, "Outer", Vector3d.Zero, 4);
        var inner = AddBox(scene, "Inner", Vector3d.Zero, 1);
        scene.Instances[1].Transform = new(-Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, new(2, 1, 1));

        var match = Assert.Single(SceneClash.FindSolidContainments(scene, [inner.Id], [outer.Id]).Clashes);
        Assert.Equal(inner.Id, match.Element1Id);
        Assert.Equal(outer.Id, match.Element2Id);
        Assert.Null(match.Distance);
        Assert.Empty(SceneClash.FindSolidContainments(scene, [outer.Id], [inner.Id]).Clashes);
    }

    [Fact]
    public void Containment_DistinguishesMaterialFromAnEnclosedCavity()
    {
        var scene = new SceneDocument();
        var outer = AddBox(scene, "Outer", Vector3d.Zero, 4);
        var geometry = scene.Geometries[0];
        int offset = geometry.Vertices.Count;
        var cavityVertices = geometry.Vertices.Select(point => new Vector3d(1, 1, 1) + point * 0.5).ToArray();
        var cavityIndices = geometry.Indices.Chunk(3).SelectMany(face => new[] { face[0] + offset, face[2] + offset, face[1] + offset }).ToArray();
        geometry.Vertices = [.. geometry.Vertices, .. cavityVertices];
        geometry.Indices = [.. geometry.Indices, .. cavityIndices];
        var insideCavity = AddBox(scene, "In the void", new(1.25, 1.25, 1.25), 0.5);
        var surroundsCavity = AddBox(scene, "Around the void", new(0.5, 0.5, 0.5), 3);
        var touchesCavity = AddBox(scene, "Touches the void", new(0.5, 1.5, 1.5), 0.5);
        var insideMaterial = AddBox(scene, "In material", new(0.25, 0.25, 0.25), 0.5);

        var match = Assert.Single(SceneClash.FindSolidContainments(scene,
            [insideCavity.Id, surroundsCavity.Id, touchesCavity.Id, insideMaterial.Id], [outer.Id]).Clashes);
        Assert.Equal(insideMaterial.Id, match.Element1Id);
    }

    [Fact]
    public void Containment_RejectsAnOpenTriangleMesh()
    {
        var scene = new SceneDocument();
        var outer = AddBox(scene, "Outer", Vector3d.Zero, 4);
        var open = scene.AddMesh("Open", [new(1, 1, 1), new(2, 1, 1), new(1, 2, 1)], []);

        Assert.Throws<InvalidDataException>(() => SceneClash.FindSolidContainments(scene, [open.Id], [outer.Id]));
    }

    private static SceneDocument CreateGridScene(int step, bool omitLastVertex)
    {
        var scene = new SceneDocument();
        AddBox(scene, "Box", new(-1, -1, -1), 12);
        var secondPlacements = new List<SceneInstance>();
        for (int grid = 0; grid < 40; grid++)
        {
            var vertices = new Vector3d[101 * 101];
            Array.Fill(vertices, new Vector3d(100, 100, 100));
            int start = grid % step;
            int count = vertices.Length - (omitLastVertex && step == 1 ? 1 : 0);
            var indices = new int[(count - start + step - 1) / step];
            for (int i = 0; i < indices.Length; i++)
            {
                int index = start + i * step;
                indices[i] = index;
                vertices[index] = new(index % 101 * 0.1, index / 101 * 0.1, 0);
            }
            var element = scene.AddMesh($"Grid {grid}", vertices, indices);
            scene.Geometries[^1].Topology = SceneTopology.Points;
            scene.Instances[^1].Transform = Transform3d.Translate(new(0, 0, 20));
            secondPlacements.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = scene.Geometries[^1].Id,
            });
        }
        // Keep all the cached selections live before using them for the overlapping placements.
        scene.Instances.AddRange(secondPlacements);
        return scene;
    }

    private static long MeasureOverlapAllocation(SceneDocument scene)
    {
        long[] grids = scene.Elements.Where(element => element.Name.StartsWith("Grid ", StringComparison.Ordinal))
            .Select(element => element.Id).ToArray();
        long box = scene.Elements.Single(element => element.Name == "Box").Id;
        SceneClash.FindBoundingBoxOverlaps(scene, grids, [box]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var overlaps = SceneClash.FindBoundingBoxOverlaps(scene, grids, [box]).Clashes;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(grids.Select(id => (long?)id), overlaps.Select(overlap => overlap.Element2Id));
        Assert.All(overlaps, overlap => Assert.Equal(new Vector3d(5, 5, 0), overlap.Point));
        return allocated;
    }

    private sealed class CountingVertexList(Vector3d[] vertices) : IReadOnlyList<Vector3d>
    {
        public int IndexerAccesses { get; private set; }
        public int Enumerations { get; private set; }
        public int Count => vertices.Length;

        public Vector3d this[int index]
        {
            get
            {
                IndexerAccesses++;
                return vertices[index];
            }
        }

        public IEnumerator<Vector3d> GetEnumerator()
        {
            Enumerations++;
            return ((IEnumerable<Vector3d>)vertices).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class DerivedVertexList(IEnumerable<Vector3d> vertices) : List<Vector3d>(vertices), IReadOnlyList<Vector3d>
    {
        public int IndexerAccesses { get; private set; }

        Vector3d IReadOnlyList<Vector3d>.this[int index]
        {
            get
            {
                IndexerAccesses++;
                return this[index];
            }
        }
    }

    private sealed class CountingIndexList(int[] indices) : IReadOnlyList<int>
    {
        public int IndexerAccesses { get; private set; }
        public int Enumerations { get; private set; }
        public int Count => indices.Length;

        public int this[int index]
        {
            get
            {
                IndexerAccesses++;
                return indices[index];
            }
        }

        public IEnumerator<int> GetEnumerator()
        {
            Enumerations++;
            return ((IEnumerable<int>)indices).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CancellingIndexList(int[] indices, int cancelAt, CancellationTokenSource cancellation) : IReadOnlyList<int>
    {
        public int AccessCount { get; private set; }
        public int Count => indices.Length;
        public int this[int index] => Read(indices[index]);

        public IEnumerator<int> GetEnumerator()
        {
            for (int i = 0; i < indices.Length; i++) yield return Read(indices[i]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private int Read(int index)
        {
            if (++AccessCount == cancelAt) cancellation.Cancel();
            return index;
        }
    }

    private static SceneElement AddBox(SceneDocument scene, string name, Vector3d position, double side)
    {
        var element = scene.AddMesh(name,
        [
            new(0, 0, 0), new(side, 0, 0), new(side, side, 0), new(0, side, 0),
            new(0, 0, side), new(side, 0, side), new(side, side, side), new(0, side, side),
        ],
        [
            0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
            2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
        ]);
        scene.Instances[^1].Transform = Transform3d.Translate(position);
        return element;
    }
}
