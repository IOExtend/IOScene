namespace IOScene.Tests;

public class ModelTests
{
    private static readonly Vector3d[] Quad = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)];
    private static readonly int[] QuadIndices = [0, 1, 2, 0, 2, 3];

    [Fact]
    public void A_new_document_has_the_kind_and_format_of_the_library()
    {
        var doc = new SceneDocument();
        Assert.Equal(("ioscene", 1), (doc.Kind, doc.Format));
        Assert.Throws<InvalidDataException>(() => new SceneDocument { Format = 2 });
        Assert.Throws<InvalidDataException>(() => new SceneDocument { Kind = "ioviewer" });
    }

    [Fact]
    public void AddMesh_creates_the_model_once_and_numbers_from_the_highest_id()
    {
        var doc = new SceneDocument { Title = "Two quads" };
        var first = doc.AddMesh("First", Quad, QuadIndices);
        var second = doc.AddMesh("Second", Quad, [], new RgbaColor(1, 2, 3));

        var model = Assert.Single(doc.Models);
        Assert.Equal(("model", "Two quads"), (model.Key, model.Name));
        Assert.Equal((1L, 2L), (first.Id, second.Id));
        Assert.Equal(new[] { 1, 2 }, doc.Geometries.Select(g => g.Id));
        Assert.Equal(new RgbaColor(1, 2, 3), doc.Instances[1].Color);
        Assert.Same(second, doc.Elements[1]);
    }

    [Fact]
    public void AddMesh_joins_an_existing_scene()
    {
        var doc = GoldenScenes.Everything();
        var added = doc.AddMesh("Extra", Quad, QuadIndices);

        Assert.Equal(14, added.Id);
        Assert.Equal(1, added.ModelId);
        Assert.Equal(4, doc.Geometries[^1].Id);
        Assert.Equal(2, doc.Models.Count);
        Assert.Empty(doc.Validate());
    }

    [Fact]
    public void ComputeBounds_places_every_instance_and_skips_what_is_not_placed()
    {
        var doc = new SceneDocument();
        doc.AddMesh("Quad", Quad, QuadIndices);
        doc.Geometries.Add(new SceneGeometry { Id = 7, Topology = SceneTopology.Points, Vertices = [new(100, 100, 100)] });   // no instance
        doc.Instances.Add(new SceneInstance { ElementId = 1, GeometryId = 1, Transform = new(new(0, 2, 0), new(-2, 0, 0), Vector3d.UnitZ, new(10, 0, 5)) });
        doc.Instances.Add(new SceneInstance { ElementId = 1, GeometryId = 99 });   // missing geometry

        Assert.Equal(new BoundingBox3d(new(0, 0, 0), new(10, 2, 5)), doc.ComputeBounds());
    }

    [Theory]
    [InlineData(SceneTopology.Triangles, false)]
    [InlineData(SceneTopology.Triangles, true)]
    [InlineData(SceneTopology.Lines, false)]
    [InlineData(SceneTopology.Lines, true)]
    [InlineData(SceneTopology.Points, false)]
    [InlineData(SceneTopology.Points, true)]
    public void ComputePrimitiveBounds_uses_only_referenced_vertices_of_indexed_placements(SceneTopology topology, bool repeated)
    {
        Vector3d[] vertices = [new(-2, 1, 0), new(3, -1, 2), new(0, 4, 1), new(1e9, -1e9, 1e9)];
        int[] indices = topology switch
        {
            SceneTopology.Triangles => [2, 0, 1],
            SceneTopology.Lines => [2, 0],
            _ => [2, 0, 1],
        };
        Vector3d[] used = indices.Select(index => vertices[index]).ToArray();
        if (repeated) indices = Enumerable.Repeat(indices, 12).SelectMany(x => x).ToArray();
        var doc = new SceneDocument();
        doc.AddMesh("Indexed", vertices, indices);
        doc.Geometries[0].Topology = topology;
        var transform = new Transform3d(new(-2, 0, 0), new(1, 3, 0), Vector3d.UnitZ, new(10, -7, 5));
        doc.Instances.Add(new SceneInstance { ElementId = 1, GeometryId = 1, Transform = transform });
        Assert.Empty(doc.Validate());

        // Independently enumerate the placed primitive corners, not the storage array.
        var placed = used.Concat(used.Select(transform.Apply)).ToArray();
        var expected = new BoundingBox3d(
            new(placed.Min(v => v.X), placed.Min(v => v.Y), placed.Min(v => v.Z)),
            new(placed.Max(v => v.X), placed.Max(v => v.Y), placed.Max(v => v.Z)));
        Assert.Equal(expected, doc.ComputePrimitiveBounds());
    }

    [Fact]
    public void ComputeBounds_keeps_enclosing_unused_vertices_of_indexed_geometry()
    {
        var doc = new SceneDocument();
        doc.AddMesh("Indexed", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(-4e38, 0, 0)], [0, 1, 2]);
        Assert.Empty(doc.Validate());

        var bounds = doc.ComputeBounds();
        Assert.Equal(new BoundingBox3d(new(-4e38, 0, 0), new(1, 1, 0)), bounds);
        Assert.True(double.IsFinite(bounds.Center.X));
        Assert.Equal(new BoundingBox3d(new(0, 0, 0), new(1, 1, 0)), doc.ComputePrimitiveBounds());
    }

    [Fact]
    public void ComputePrimitiveBounds_includes_all_vertices_for_nonindexed_points_and_skips_invalid_references()
    {
        var doc = new SceneDocument();
        doc.AddMesh("Points", [new(-2, 1, 0), new(1e9, -1e9, 1e9)], []);
        doc.Geometries[0].Topology = SceneTopology.Points;
        var all = new BoundingBox3d(new(-2, -1e9, 0), new(1e9, 1, 1e9));
        Assert.Equal(all, doc.ComputeBounds());
        Assert.Equal(all, doc.ComputePrimitiveBounds());

        doc.Geometries[0].Indices = [0, -1, 99];
        Assert.Equal(all, doc.ComputeBounds());
        Assert.Equal(new BoundingBox3d(new(-2, 1, 0), new(-2, 1, 0)), doc.ComputePrimitiveBounds());
        doc.Geometries[0].Indices = [-1, 99];
        Assert.Equal(all, doc.ComputeBounds());
        Assert.Equal(BoundingBox3d.Empty, doc.ComputePrimitiveBounds());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComputePrimitiveBounds_scans_a_slow_indexed_vertex_table_without_indexing(bool dense)
    {
        const int vertexCount = 6000;
        var vertices = new SlowVertices(Enumerable.Range(0, vertexCount).Select(i => new Vector3d(i, 0, 0)).ToArray());
        int[] indices = dense ? Enumerable.Range(0, vertexCount).ToArray() : Enumerable.Range(0, vertexCount).Where(i => i % 100 == 0).ToArray();
        var doc = new SceneDocument();
        doc.AddMesh("Slow", vertices, indices);
        Assert.Empty(doc.Validate());

        int last = dense ? vertexCount - 1 : (vertexCount - 1) / 100 * 100;
        Assert.Equal(new BoundingBox3d(new(0, 0, 0), new(last, 0, 0)), doc.ComputePrimitiveBounds());
        Assert.Equal(0, vertices.IndexerReads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComputePrimitiveBounds_scans_a_slow_list_subclass_vertex_table_without_indexing(bool dense)
    {
        const int vertexCount = 6000;
        var vertices = new SlowListVertices();
        for (int i = 0; i < vertexCount; i++) vertices.Add(new Vector3d(i, 0, 0));
        int[] indices = dense ? Enumerable.Range(0, vertexCount).ToArray() : Enumerable.Range(0, vertexCount).Where(i => i % 100 == 0).ToArray();
        var doc = new SceneDocument();
        doc.AddMesh("Slow subclass", vertices, indices);
        Assert.Empty(doc.Validate());

        int last = dense ? vertexCount - 1 : (vertexCount - 1) / 100 * 100;
        Assert.Equal(new BoundingBox3d(new(0, 0, 0), new(last, 0, 0)), doc.ComputePrimitiveBounds());
        Assert.Equal(0, vertices.IndexerReads);
    }

    // A List<T> subclass can reimplement IReadOnlyList<T> indexing with a linear walk.
    private sealed class SlowListVertices : List<Vector3d>, IReadOnlyList<Vector3d>
    {
        public int IndexerReads { get; private set; }

        Vector3d IReadOnlyList<Vector3d>.this[int index]
        {
            get
            {
                IndexerReads++;
                return base[index];
            }
        }
    }

    private sealed class SlowVertices(IReadOnlyList<Vector3d> inner) : IReadOnlyList<Vector3d>
    {
        public int IndexerReads { get; private set; }

        public Vector3d this[int index]
        {
            get
            {
                IndexerReads++;
                return inner[index];
            }
        }

        public int Count => inner.Count;

        public IEnumerator<Vector3d> GetEnumerator() => inner.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void ComputeBounds_of_a_scene_without_placed_geometry_is_empty()
    {
        var bounds = new SceneDocument().ComputeBounds();
        Assert.True(bounds.IsEmpty);
        Assert.Equal(BoundingBox3d.Empty, bounds);
    }

    [Fact]
    public void A_value_always_has_a_display_text()
    {
        Assert.Equal(string.Empty, default(SceneValue).Text);
        Assert.Equal(string.Empty, new SceneProperty().Value.Text);
        Assert.Equal(new SceneValue(SceneValueKind.Boolean, "No", Integer: 0), SceneValue.FromBoolean(false, "No"));
        Assert.Equal(new SceneValue(SceneValueKind.Integer, "-12", Integer: -12), SceneValue.FromInteger(-12, "-12"));
        Assert.Equal(new SceneValue(SceneValueKind.Number, "3 m", 3, null, "m"), SceneValue.FromNumber(3, SceneUnits.Metre, "3 m"));
    }

    [Fact]
    public void Values_are_equal_when_their_members_read_the_same()
    {
        // A value that was never set reads as an empty text, and that is what a file gives back.
        Assert.Equal(SceneValue.FromText(""), default(SceneValue));
        Assert.True(default(SceneValue) == SceneValue.FromText(""));
        Assert.Equal(SceneValue.FromText("").GetHashCode(), default(SceneValue).GetHashCode());

        var unset = new SceneProperty { Name = "P" };
        var doc = new SceneDocument { PropertySets = { new ScenePropertySet { Id = 1, Properties = { unset } } } };
        Assert.Equal(unset.Value, SceneJson.Read(SceneJson.Write(doc)).PropertySets[0].Properties[0].Value);

        Assert.NotEqual(SceneValue.FromText("a"), SceneValue.FromText("b"));
        Assert.NotEqual(SceneValue.FromInteger(1, "1"), SceneValue.FromBoolean(true, "1"));
        Assert.NotEqual(SceneValue.FromNumber(1, "m", "1"), SceneValue.FromNumber(1, "m2", "1"));
        Assert.NotEqual(SceneValue.FromNumber(1, null, "1"), SceneValue.FromNumber(2, null, "1"));
        Assert.Equal(SceneValue.FromNumber(double.NaN, null, "?"), SceneValue.FromNumber(double.NaN, null, "?"));
    }

    [Fact]
    public void The_format_number_is_read_from_the_library_at_run_time()
    {
        // A constant would be copied into every program compiled against the package.
        var member = typeof(SceneDocument).GetMember(nameof(SceneDocument.CurrentFormat)).Single();
        Assert.IsAssignableFrom<System.Reflection.PropertyInfo>(member);
        Assert.Equal(1, SceneDocument.CurrentFormat);
    }

    [Fact]
    public void Transform_applies_axes_then_translation_and_composes_in_order()
    {
        var turn = new Transform3d(Vector3d.UnitY, -Vector3d.UnitX, Vector3d.UnitZ, Vector3d.Zero);   // quarter turn about Z
        var move = Transform3d.Translate(new(10, 0, 0));

        Assert.Equal(new Vector3d(0, 1, 0), turn.Apply(Vector3d.UnitX));
        Assert.Equal(new Vector3d(10, 1, 0), turn.Then(move).Apply(Vector3d.UnitX));
        Assert.Equal(new Vector3d(0, 11, 0), move.Then(turn).Apply(Vector3d.UnitX));
        Assert.Equal(new Vector3d(3, 4, 5), Transform3d.Identity.Apply(new(3, 4, 5)));
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(0.000001)]
    public void Transform_composition_keeps_scaled_axes_independent_of_georeferenced_translation(double scale)
    {
        var local = new Transform3d(new(scale, 0, 0), new(0, -2 * scale, 0),
            new(0, 0, 3 * scale), new(7, 8, 9));
        var parent = new Transform3d(Vector3d.UnitY, -Vector3d.UnitX, Vector3d.UnitZ,
            new(6_400_000, -4_000_000, 1_500_000));

        var composed = local.Then(parent);
        Assert.Equal(new Vector3d(0, scale, 0), composed.XAxis);
        Assert.Equal(new Vector3d(2 * scale, 0, 0), composed.YAxis);
        Assert.Equal(new Vector3d(0, 0, 3 * scale), composed.ZAxis);
        Assert.Equal(new Vector3d(6_399_992, -3_999_993, 1_500_009), composed.Translation);

        var vertex = new Vector3d(10_000_000, 3_000_000, -2_000_000);
        Assert.InRange((composed.Apply(vertex) - parent.Apply(local.Apply(vertex))).Length, 0, 1e-8);
        Assert.Equal(local.Then(parent with { Translation = Vector3d.Zero }).XAxis, composed.XAxis);
        Assert.Equal(local.Then(parent with { Translation = Vector3d.Zero }).YAxis, composed.YAxis);
        Assert.Equal(local.Then(parent with { Translation = Vector3d.Zero }).ZAxis, composed.ZAxis);
    }

    [Fact]
    public void Bounding_box_grows_from_empty()
    {
        var box = BoundingBox3d.Empty.Encapsulate(new Vector3d(1, 2, 3)).Encapsulate(new Vector3d(-1, 5, 0));

        Assert.Equal(new BoundingBox3d(new(-1, 2, 0), new(1, 5, 3)), box);
        Assert.Equal(new Vector3d(0, 3.5, 1.5), box.Center);
        Assert.Equal(new Vector3d(2, 3, 3), box.Size);
        Assert.Equal(box, BoundingBox3d.Empty.Encapsulate(box));
        Assert.Equal(box, box.Encapsulate(BoundingBox3d.Empty));
    }

    [Fact]
    public void Vector_and_colour_helpers()
    {
        Assert.Equal(5, new Vector3d(3, 4, 0).Length);
        Assert.Equal(new Vector3d(0.6, 0.8, 0), new Vector3d(3, 4, 0).Normalized());
        Assert.Equal(Vector3d.Zero, Vector3d.Zero.Normalized());
        Assert.Equal(Vector3d.UnitZ, Vector3d.Cross(Vector3d.UnitX, Vector3d.UnitY));
        Assert.Equal(32, Vector3d.Dot(new(1, 2, 3), new(4, 5, 6)));
        Assert.Equal("(1.5, 2, 3)", new Vector3d(1.5, 2, 3).ToString());
        Assert.Equal("#0a141e", new RgbaColor(10, 20, 30).ToHex());
        Assert.Equal(255, new RgbaColor(10, 20, 30).A);
    }
}
