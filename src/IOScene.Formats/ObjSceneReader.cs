using System.Numerics;
using System.Globalization;
using System.Text;

namespace IOScene.Formats;

/// <summary>
/// Imports Wavefront OBJ models (.obj) into a scene with one model: each object or group
/// (<c>o</c>/<c>g</c>) becomes one element drawn by one geometry per topology with only the vertices its primitives use,
/// without changing the up axis. A polygon may repeat its first corner (including UV and normal indices) at the end.
/// Complete face normals and complete face or line texture coordinates are retained. Material (<c>.mtl</c>) files are not read.
/// </summary>
public static class ObjSceneReader
{
    // Keep the cost of the ear search bounded per face. Large faces keep the linear fan path.
    private const int MaxEarClippingVertices = 256;

    /// <summary>Reads an OBJ file and takes its coordinates as metres with Z up.</summary>
    /// <param name="filePath">Path to the file.</param>
    public static SceneDocument Load(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        using var fs = File.OpenRead(filePath);
        return Load(fs, Path.GetFileNameWithoutExtension(filePath), Path.GetFileName(filePath), filePath);
    }

    /// <summary>Reads an OBJ stream and closes it when done.</summary>
    /// <param name="stream">Stream positioned at the first OBJ record.</param>
    /// <param name="documentTitle">Name of the resulting scene.</param>
    public static SceneDocument Load(Stream stream, string documentTitle = "Imported OBJ Model")
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Load(stream, documentTitle, "model", null);
    }

    private static SceneDocument Load(Stream stream, string documentTitle, string modelKey, string? path)
    {
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);

        var vertices = new List<Vector3d>();
        var normals = new List<Vector3d>();
        var textureCoordinates = new List<Vector2d?>();
        var meshIndices = new List<ObjCorner>();
        var lineIndices = new List<ObjCorner>();
        var pointIndices = new List<ObjCorner>();
        var currentMeshName = "DefaultMesh";
        var doc = new SceneDocument { Title = documentTitle };
        doc.Models.Add(new SceneModel { Id = 1, Key = modelKey, Name = documentTitle, Path = path, SourceFormat = "obj" });
        int elementCounter = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var span = line.AsSpan().Trim();
            if (span.IsEmpty || span[0] == '#') continue;

            if (IsGeometryRecord(span, 'v') || WithoutComment(span).TrimEnd().SequenceEqual("v"))
            {
                var parts = new RecordTokens(ReadContinuedRecord(reader, line));
                _ = parts.Next();
                if (TryReadVector(ref parts, out var vertex))
                {
                    if (!double.IsFinite(vertex.X) || !double.IsFinite(vertex.Y) || !double.IsFinite(vertex.Z))
                        throw new InvalidDataException("An OBJ vertex coordinate is outside the finite range.");
                    vertices.Add(vertex);
                }
                else
                {
                    // Skipping a position would silently renumber every later position reference.
                    throw new InvalidDataException("An OBJ vertex record does not contain three readable coordinates.");
                }
            }
            else if (span.StartsWith("vn", StringComparison.Ordinal) &&
                (IsGeometryRecord(span[1..], 'n') || WithoutComment(span).TrimEnd().SequenceEqual("vn")))
            {
                var parts = new RecordTokens(ReadContinuedRecord(reader, line, ignoreUnfinished: true));
                _ = parts.Next();
                // Keep the index even if the normal is unusable; subsequent vn records retain their indices.
                normals.Add(TryReadVector(ref parts, out var normal)
                    ? NormalizeNormal(normal)
                    : Vector3d.Zero);
            }
            else if (span.StartsWith("vt", StringComparison.Ordinal) &&
                (IsGeometryRecord(span[1..], 't') || WithoutComment(span).TrimEnd().SequenceEqual("vt")))
            {
                var parts = new RecordTokens(ReadContinuedRecord(reader, line, ignoreUnfinished: true));
                _ = parts.Next();
                double v = 0;
                // OBJ permits omission of V (default 0). Keep indices for invalid records.
                var uToken = parts.Next();
                var vToken = parts.Next();
                textureCoordinates.Add(
                    double.TryParse(uToken, NumberStyles.Float, CultureInfo.InvariantCulture, out double u) &&
                    (vToken.IsEmpty || double.TryParse(vToken, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) &&
                    double.IsFinite(u) && double.IsFinite(v) ? new Vector2d(u, v) : null);
            }
            else if (IsGeometryRecord(span, 'f'))
            {
                var parts = new RecordTokens(ReadContinuedRecord(reader, line));
                _ = parts.Next();
                AddFace(parts, vertices, normals.Count, textureCoordinates.Count, meshIndices);
            }
            else if (IsGeometryRecord(span, 'l'))
            {
                var parts = new RecordTokens(ReadContinuedRecord(reader, line));
                _ = parts.Next();
                var previous = new ObjCorner(-1, -1, -1);
                while (parts.Next() is { IsEmpty: false } token)
                {
                    // Line corners use v or v/vt; each segment inherits both endpoint references.
                    int slash = token.IndexOf('/');
                    int uv = slash < 0 ? -1 : ParseIndex(token[(slash + 1)..], textureCoordinates.Count);
                    int vertex = ParseIndex(slash < 0 ? token : token[..slash], vertices.Count);
                    var current = new ObjCorner(vertex, -1, uv);
                    if (previous.Vertex >= 0 && current.Vertex >= 0)
                    {
                        lineIndices.Add(previous);
                        lineIndices.Add(current);
                    }
                    previous = current;
                }
            }
            else if (IsGeometryRecord(span, 'p'))
            {
                var parts = new RecordTokens(ReadContinuedRecord(reader, line));
                _ = parts.Next();
                while (parts.Next() is { IsEmpty: false } token)
                {
                    int vertex = ParseVertex(token, vertices.Count);
                    if (vertex >= 0) pointIndices.Add(new(vertex, -1, -1));
                }
            }
            else if (IsGeometryRecord(span, 'o') || IsGeometryRecord(span, 'g') || span.SequenceEqual("o") || span.SequenceEqual("g"))
            {
                AddObject();
                // Unlike numeric records, object/group names retain their literal text, including '#'.
                var record = ReadContinuedRecord(reader, line, stripComments: false).AsSpan().TrimStart();
                var name = record[1..].Trim();
                currentMeshName = name.IsEmpty ? "DefaultMesh" : name.ToString();
            }
        }

        AddObject();

        return doc;

        // One element per OBJ object or group, with separate geometry for each topology.
        void AddObject()
        {
            if (meshIndices.Count == 0 && lineIndices.Count == 0 && pointIndices.Count == 0) return;

            int id = ++elementCounter;

            doc.Elements.Add(new SceneElement { Id = id, ModelId = 1, Name = currentMeshName, Category = "OBJ" });
            AddGeometry(meshIndices, SceneTopology.Triangles, id);
            AddGeometry(lineIndices, SceneTopology.Lines, id);
            AddGeometry(pointIndices, SceneTopology.Points, id);
        }

        void AddGeometry(List<ObjCorner> primitiveIndices, SceneTopology topology, int elementId)
        {
            if (primitiveIndices.Count == 0) return;

            // Compact each topology independently so unused vertices do not affect its bounds.
            var meshVertices = new List<Vector3d>();
            // A scene channel is either complete or absent. Never invent attributes for missing corners.
            var meshNormals = topology == SceneTopology.Triangles && primitiveIndices.All(c => IsUsableNormal(c.Normal))
                ? new List<Vector3d>() : null;
            var meshUvs = topology != SceneTopology.Points && primitiveIndices.All(c => IsUsableUv(c.Uv))
                ? new List<Vector2d>() : null;
            var localIndex = new Dictionary<ObjCorner, int>();
            var indices = new int[primitiveIndices.Count];
            for (int i = 0; i < indices.Length; i++)
            {
                var corner = primitiveIndices[i];
                int v = corner.Vertex;
                if (v >= vertices.Count)
                {
                    throw new InvalidDataException($"OBJ object '{currentMeshName}': {topology} vertex {v + 1} is outside the {vertices.Count} vertices read so far.");
                }

                var key = new ObjCorner(v, meshNormals is null ? -1 : corner.Normal, meshUvs is null ? -1 : corner.Uv);
                if (!localIndex.TryGetValue(key, out int local))
                {
                    local = meshVertices.Count;
                    localIndex.Add(key, local);
                    meshVertices.Add(vertices[v]);
                    meshNormals?.Add(normals[corner.Normal]);
                    if (meshUvs is not null) meshUvs.Add(textureCoordinates[corner.Uv]!.Value);
                }
                indices[i] = local;
            }

            int geometryId = doc.Geometries.Count + 1;
            doc.Geometries.Add(new SceneGeometry { Id = geometryId, Topology = topology, Vertices = meshVertices, Indices = indices, Normals = meshNormals, UVs = meshUvs });
            doc.Instances.Add(new SceneInstance { ElementId = elementId, GeometryId = geometryId, Color = new RgbaColor(180, 180, 180), Name = currentMeshName });
            primitiveIndices.Clear();
        }

        bool IsUsableNormal(int index) => (uint)index < (uint)normals.Count &&
            normals[index] != Vector3d.Zero;

        bool IsUsableUv(int index) => (uint)index < (uint)textureCoordinates.Count &&
            textureCoordinates[index].HasValue;
    }

    private static Vector3d NormalizeNormal(Vector3d normal)
    {
        // Scale before computing the length so finite components do not overflow or underflow when squared.
        double scale = Math.Max(Math.Abs(normal.X), Math.Max(Math.Abs(normal.Y), Math.Abs(normal.Z)));
        return scale > 0 && double.IsFinite(scale) ? (normal / scale).Normalized() : Vector3d.Zero;
    }

    private readonly record struct ObjCorner(int Vertex, int Normal, int Uv);

    private static void AddFace(RecordTokens parts, List<Vector3d> vertices, int normalCount, int uvCount, List<ObjCorner> indices)
    {
        // A triangle needs no second pass or corner buffer.
        var scan = parts;
        var firstToken = scan.Next();
        var secondToken = scan.Next();
        var thirdToken = scan.Next();
        if (thirdToken.IsEmpty) return;
        if (scan.Next().IsEmpty)
        {
            AddTriangle(ParseCorner(firstToken, vertices.Count, normalCount, uvCount),
                ParseCorner(secondToken, vertices.Count, normalCount, uvCount),
                ParseCorner(thirdToken, vertices.Count, normalCount, uvCount), indices);
            return;
        }

        // Allow one extra token for an explicit closing corner at the clipping limit.
        int count = 4;
        while (count <= MaxEarClippingVertices + 1 && !scan.Next().IsEmpty) count++;
        if (count <= MaxEarClippingVertices + 1)
        {
            Span<ObjCorner> face = stackalloc ObjCorner[count];
            bool allResolved = true;
            for (int i = 0; i < count; i++)
            {
                face[i] = ParseCorner(parts.Next(), vertices.Count, normalCount, uvCount);
                allResolved &= (uint)face[i].Vertex < (uint)vertices.Count;
            }

            // A repeated endpoint blocks ears and leaves a degenerate fan triangle.
            // Compare the entire corner so a distinct UV or normal survives.
            // Drop it only when every corner is resolved; otherwise keep the full fan so the closing corner is still range-checked.
            if (allResolved && face[^1] == face[0]) count--;
            if (allResolved && count <= MaxEarClippingVertices && TryAddConcaveFace(face[..count], vertices, indices)) return;

            for (int i = 2; i < count; i++)
                AddTriangle(face[0], face[i - 1], face[i], indices);
            return;
        }

        // The large-face path needs no face buffer.
        var first = ParseCorner(parts.Next(), vertices.Count, normalCount, uvCount);
        var previous = ParseCorner(parts.Next(), vertices.Count, normalCount, uvCount);
        while (parts.Next() is { IsEmpty: false } token)
        {
            var current = ParseCorner(token, vertices.Count, normalCount, uvCount);
            if (current == first)
            {
                // Skip a closing corner only when the first corner and its predecessor are both in range;
                // otherwise keep the triangle so the out-of-range corner is still checked against the vertex count.
                var rest = parts;
                if (rest.Next().IsEmpty && first.Vertex < vertices.Count && previous.Vertex < vertices.Count) break;
            }
            AddTriangle(first, previous, current, indices);
            previous = current;
        }
    }

    private static bool TryReadVector(ref RecordTokens parts, out Vector3d vector)
    {
        if (double.TryParse(parts.Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            && double.TryParse(parts.Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
            && double.TryParse(parts.Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
        {
            vector = new(x, y, z);
            return true;
        }
        vector = default;
        return false;
    }

    // OBJ numeric records were split on space and tab only. Keep precisely those
    // separators and ignore empty fields between them.
    private ref struct RecordTokens(ReadOnlySpan<char> remaining)
    {
        private ReadOnlySpan<char> _remaining = remaining;

        public ReadOnlySpan<char> Next()
        {
            while (!_remaining.IsEmpty && _remaining[0] is ' ' or '\t')
                _remaining = _remaining[1..];
            int length = _remaining.IndexOfAny(' ', '\t');
            if (length < 0) length = _remaining.Length;
            var token = _remaining[..length];
            _remaining = _remaining[length..];
            return token;
        }
    }

    private static void AddTriangle(ObjCorner first, ObjCorner second, ObjCorner third, List<ObjCorner> indices)
    {
        if (first.Vertex < 0 || second.Vertex < 0 || third.Vertex < 0) return;
        indices.Add(first);
        indices.Add(second);
        indices.Add(third);
    }

    // Exponents that bring the largest magnitude of each axis into [1, 2).
    private static void ScaleExponents(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices,
        out int sx, out int sy, out int sz)
    {
        double x = 0, y = 0, z = 0;
        foreach (var corner in face)
        {
            var p = vertices[corner.Vertex];
            x = Math.Max(x, Math.Abs(p.X));
            y = Math.Max(y, Math.Abs(p.Y));
            z = Math.Max(z, Math.Abs(p.Z));
        }
        sx = x == 0 ? 0 : -Math.ILogB(x);
        sy = y == 0 ? 0 : -Math.ILogB(y);
        sz = z == 0 ? 0 : -Math.ILogB(z);
    }

    // Retry only when the ordinary area calculation loses its scale. Positive powers of two
    // preserve winding and straight edges. Scale before subtraction: even an edge may overflow.
    // The projection origin is the corner at `start`; the area sum and the output follow the face's authored order.
    // `axis` is the dropped axis; `collapsed` names two corners that project to the same point, or is null when none do.
    private static int ProjectFace(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices,
        Span<(double X, double Y)> points, bool rescale, int start, out int axis, out (int First, int Second)? collapsed)
    {
        axis = 0;
        collapsed = null;
        int sx = 0, sy = 0, sz = 0;
        if (rescale) ScaleExponents(face, vertices, out sx, out sy, out sz);

        Vector3d Position(ObjCorner corner)
        {
            var p = vertices[corner.Vertex];
            return rescale ? new(Math.ScaleB(p.X, sx), Math.ScaleB(p.Y, sy), Math.ScaleB(p.Z, sz)) : p;
        }

        int count = face.Length;
        // Sum the signed area vectors locally, then drop the dominant normal axis.
        // The original 3D positions and the face's authored order are used for output.
        var origin = Position(face[start]);
        var normal = Vector3d.Zero;
        for (int i = 1; i < count - 1; i++)
            normal += Vector3d.Cross(Position(face[(start + i) % count]) - origin,
                Position(face[(start + i + 1) % count]) - origin);

        double nx = Math.Abs(normal.X), ny = Math.Abs(normal.Y), nz = Math.Abs(normal.Z);
        double dominant = Math.Max(nx, Math.Max(ny, nz));
        if (!double.IsNormal(dominant)) return 0;
        axis = nx == dominant ? 0 : ny == dominant ? 1 : 2;
        int winding = Math.Sign(axis == 0 ? normal.X : axis == 1 ? normal.Y : normal.Z);

        for (int i = 0; i < count; i++)
        {
            var v = Position(face[i]) - origin;
            points[i] = axis == 0 ? (v.Y, v.Z) : axis == 1 ? (v.Z, v.X) : (v.X, v.Y);
        }

        // Subtracting the origin can merge two distinct scaled corners; the caller retries from one of them.
        if (rescale) collapsed = FindCollapsedPair(face, points, vertices);
        return winding;
    }

    // Two distinct original corners that project to the same point lose the face's outline.
    // Compare the original positions: scaling can round distinct corners to the same position.
    private static (int First, int Second)? FindCollapsedPair(ReadOnlySpan<ObjCorner> face,
        ReadOnlySpan<(double X, double Y)> points, List<Vector3d> vertices)
    {
        for (int i = 0; i < points.Length; i++)
            for (int j = i + 1; j < points.Length; j++)
                if (points[i] == points[j] && vertices[face[i].Vertex] != vertices[face[j].Vertex]) return (i, j);
        return null;
    }

    // A box-corner quad cannot have a concave cutout in ANY coordinate projection.
    // Each projection has at most four rectangle corners: a repeated point, a convex
    // rectangle, or a crossed rectangle with zero signed area. None needs ear clipping.
    private static bool IsBoxCornerQuad(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices)
    {
        if (face.Length != 4) return false;
        var a = vertices[face[0].Vertex];
        var b = vertices[face[1].Vertex];
        var c = vertices[face[2].Vertex];
        var d = vertices[face[3].Vertex];

        static bool AtMostTwo(double p, double q, double r, double s)
        {
            double other = q != p ? q : r != p ? r : s;
            return (r == p || r == other) && (s == p || s == other);
        }

        return AtMostTwo(a.X, b.X, c.X, d.X) && AtMostTwo(a.Y, b.Y, c.Y, d.Y) && AtMostTwo(a.Z, b.Z, c.Z, d.Z);
    }

    private static bool TryAddConcaveFace(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices, List<ObjCorner> indices)
    {
        int count = face.Length;
        // Only small faces have a bounded exact retry if certification fails.
        var authoredVertices = count <= MaxExactCorners ? vertices : null;
        Span<(double X, double Y)> points = stackalloc (double, double)[count];
        int winding = ProjectFace(face, vertices, points, rescale: false, start: 0, out int axis, out _);
        if (winding != 0)
        {
            if (count <= MaxExactCorners)
            {
                // A normal total area does not guarantee that projection kept every edge.
                // Nonadjacent corners can also merge, so compare every pair of distinct original vertices.
                for (int i = 0; i < count; i++)
                    for (int j = i + 1; j < count; j++)
                        if (points[i] == points[j] && vertices[face[i].Vertex] != vertices[face[j].Vertex])
                        {
                            // Rounding can change the dominant axis. Only skip the retry
                            // when the fan is safe independently of that choice.
                            if (IsBoxCornerQuad(face, vertices)) return false;
                            return TryExactFace(face, vertices, indices);
                        }
            }
            if (TryClipFace(face, points, winding, 0, indices, out bool uncertified, authoredVertices, axis)) return true;
            // A turn that rounding may have flattened or reversed also goes to the exact clipper.
            return count <= MaxExactCorners && (uncertified || HasUncertainTurn(face, vertices, points, axis, winding))
                && TryExactFace(face, vertices, indices);
        }

        winding = ProjectFace(face, vertices, points, rescale: true, start: 0, out axis, out var collapsed);
        // Rounding can cancel the whole area, so only a face without any possible turn skips the exact clipper.
        if (winding == 0)
            return count <= MaxExactCorners && !HasOnlyStraightTurns(face, vertices) && TryExactFace(face, vertices, indices);
        bool uncertain = HasUncertainTurn(face, vertices, points, axis, winding);
        if (collapsed is null)
        {
            if (TryClipFace(face, points, winding, 0, indices, out bool uncertified, authoredVertices, axis)) return true;
            if (uncertified) return TryExactFace(face, vertices, indices);
        }

        // Retry from a bounded set of starts: the two merged corners if the scaled projection collapsed,
        // then reflex corners, where ear clipping is most likely to begin. Offsets from these starts stay exact.
        Span<int> starts = stackalloc int[MaxClipRetryStarts];
        int startCount = 0;
        if (collapsed is { } pair)
        {
            starts[startCount++] = pair.First;
            if (pair.Second != pair.First) starts[startCount++] = pair.Second;
        }
        for (int i = 0; i < count && startCount < MaxClipRetryStarts; i++)
        {
            int prev = (i + count - 1) % count, next = (i + 1) % count;
            if (winding * Orient(points[prev], points[i], points[next]) >= 0) continue;
            if (!starts[..startCount].Contains(i)) starts[startCount++] = i;
        }

        for (int k = 0; k < startCount; k++)
        {
            int start = starts[k];
            winding = ProjectFace(face, vertices, points, rescale: true, start, out axis, out var again);
            if (winding == 0 || again is not null) continue;
            if (TryClipFace(face, points, winding, start, indices, out bool uncertified, authoredVertices, axis)) return true;
            if (uncertified) return TryExactFace(face, vertices, indices);
        }
        return (collapsed is not null || uncertain) && count <= MaxExactCorners && TryExactFace(face, vertices, indices);
    }

    // A turn that is not clearly convex may be a reflex corner that rounding flattened to zero or below.
    // A zero that the authored coordinates prove straight, such as on a split edge, flattened nothing.
    private static bool HasUncertainTurn(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices,
        ReadOnlySpan<(double X, double Y)> points, int axis, int winding)
    {
        int count = points.Length;
        for (int i = 0; i < count; i++)
        {
            double turn = winding * Orient(points[(i + count - 1) % count], points[i], points[(i + 1) % count]);
            if (turn > 0) continue;
            if (turn < 0 || !IsStraightTurn(face, vertices, i, axis)) return true;
        }
        return false;
    }

    // Straight turns in all three projections leave no corner that could be reflex.
    private static bool HasOnlyStraightTurns(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices)
    {
        for (int axis = 0; axis < 3; axis++)
            for (int i = 0; i < face.Length; i++)
                if (!IsStraightTurn(face, vertices, i, axis)) return false;
        return true;
    }

    // The same projection as ProjectFace, applied to an authored position.
    private static (double X, double Y) Drop(Vector3d v, int axis) =>
        axis == 0 ? (v.Y, v.Z) : axis == 1 ? (v.Z, v.X) : (v.X, v.Y);

    private static bool CertifiesOrientation((double X, double Y) a, (double X, double Y) b,
        (double X, double Y) c, int winding)
    {
        double left = (b.X - a.X) * (c.Y - a.Y);
        double right = (b.Y - a.Y) * (c.X - a.X);
        double determinant = left - right;
        // Bound rounding from the coordinate differences, products and final subtraction.
        // Each product has at most three relative rounding terms; allow for subnormal products too.
        double error = Math.ScaleB(Math.Max(Math.Abs(left), Math.Abs(right)), -49) + 4 * double.Epsilon;
        return double.IsFinite(determinant) && winding * determinant > error;
    }

    // True only when the authored coordinates prove corner i lies on the line through its neighbours.
    private static bool IsStraightTurn(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices, int i, int axis)
    {
        var a = Drop(vertices[face[(i + face.Length - 1) % face.Length].Vertex], axis);
        var b = Drop(vertices[face[i].Vertex], axis);
        var c = Drop(vertices[face[(i + 1) % face.Length].Vertex], axis);
        // An axis-parallel run needs no arithmetic.
        if (a.X == b.X && b.X == c.X || a.Y == b.Y && b.Y == c.Y) return true;
        var abX = ExactDifference(b.X, a.X);
        var abY = ExactDifference(b.Y, a.Y);
        var acX = ExactDifference(c.X, a.X);
        var acY = ExactDifference(c.Y, a.Y);
        // A diagonal with slope ±1 can compare both terms of each difference without multiplying them.
        // Do not compare only the rounded parts: a narrow notch can have the same rounded differences.
        if (!double.IsFinite(abX.Error) || !double.IsFinite(acX.Error)) return false;
        if (abX == abY && acX == acY || abX == (-abY.Value, -abY.Error) && acX == (-acY.Value, -acY.Error)) return true;

        return abX.Error == 0 && abY.Error == 0 && acX.Error == 0 && acY.Error == 0
            && AreEqualProducts(abX.Value, acY.Value, abY.Value, acX.Value);
    }

    // Knuth's error-free transformation: the two terms sum to a - b unless an intermediate overflows.
    private static (double Value, double Error) ExactDifference(double a, double b)
    {
        double difference = a - b;
        double subtracted = a - difference;
        double kept = difference + subtracted;
        return (difference, (a - kept) + (subtracted - b));
    }

    // Exact a * b == c * d, or false when a product is too large or small to verify.
    private static bool AreEqualProducts(double a, double b, double c, double d)
    {
        double left = a * b, right = c * d;
        // Inside this range the rounding error of a product is itself a double.
        return IsVerifiable(a, b, left) && IsVerifiable(c, d, right) && left == right
            && Math.FusedMultiplyAdd(a, b, -left) == Math.FusedMultiplyAdd(c, d, -right);

        static bool IsVerifiable(double a, double b, double product) =>
            a == 0 || b == 0 || Math.Abs(product) is > 1e-280 and < 1e280;
    }

    // Bound allocations from arbitrary-precision predicates during repeated ear tests.
    private const int MaxExactCorners = 32;

    // Bounds the clipping retries for one face so that large concave faces stay linear in practice.
    private const int MaxClipRetryStarts = 8;

    // On extreme faces use the original finite binary64 coordinates, not rounded
    // differences. One common binary unit preserves the dominant normal axis.
    private static bool TryExactFace(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices, List<ObjCorner> indices)
    {
        int exponent = int.MaxValue;
        foreach (var corner in face)
        {
            var v = vertices[corner.Vertex];
            Include(v.X);
            Include(v.Y);
            Include(v.Z);
        }
        if (exponent == int.MaxValue) return false;

        void Include(double x)
        {
            if (x != 0) exponent = Math.Min(exponent, Math.ILogB(x));
        }

        BigInteger Integer(double x)
        {
            if (x == 0) return 0;
            int e = Math.ILogB(x);
            return new BigInteger(Math.ScaleB(x, 52 - e)) << (e - exponent);
        }

        var xyz = new (BigInteger X, BigInteger Y, BigInteger Z)[face.Length];
        for (int i = 0; i < face.Length; i++)
        {
            var v = vertices[face[i].Vertex];
            xyz[i] = (Integer(v.X), Integer(v.Y), Integer(v.Z));
        }

        BigInteger x = 0, y = 0, z = 0;
        var a = xyz[^1];
        foreach (var b in xyz)
        {
            x += a.Y * b.Z - a.Z * b.Y;
            y += a.Z * b.X - a.X * b.Z;
            z += a.X * b.Y - a.Y * b.X;
            a = b;
        }
        var dominant = BigInteger.Max(BigInteger.Abs(x), BigInteger.Max(BigInteger.Abs(y), BigInteger.Abs(z)));
        if (dominant.IsZero) return false;
        int axis = dominant == BigInteger.Abs(x) ? 0 : dominant == BigInteger.Abs(y) ? 1 : 2;
        var points = new (BigInteger X, BigInteger Y)[face.Length];
        for (int i = 0; i < face.Length; i++)
        {
            var v = xyz[i];
            points[i] = axis == 0 ? (v.Y, v.Z) : axis == 1 ? (v.Z, v.X) : (v.X, v.Y);
        }
        return TryClipFace(face, points.AsSpan(), (axis == 0 ? x : axis == 1 ? y : z).Sign, 0, indices, out _);
    }

    // Clips the projected face, walking the ring from `start` so that a retry sees the face as if it were authored from that corner.
    private static bool TryClipFace<T>(ReadOnlySpan<ObjCorner> face, Span<(T X, T Y)> points, int sign,
        int start, List<ObjCorner> indices, out bool uncertified, List<Vector3d>? authoredVertices = null, int axis = 0)
        where T : INumber<T>
    {
        T winding = T.CreateChecked(sign);
        int count = face.Length;
        uncertified = false;
        bool concave = false;
        for (int i = 0; i < count; i++)
            concave |= winding * Orient(points[(i + count - 1) % count], points[i], points[(i + 1) % count]) < T.Zero;
        if (!concave) return false;

        // Buffer the result: a face that cannot be clipped still follows the original fallback,
        // without leaving partial triangles in the mesh.
        Span<int> ring = stackalloc int[count];
        Span<ObjCorner> triangles = stackalloc ObjCorner[(count - 2) * 3];
        for (int i = 0; i < count; i++) ring[i] = (start + i) % count;
        int written = 0;
        for (int remaining = count; remaining > 3; remaining--)
        {
            int ear = -1;
            for (int i = 0; i < remaining; i++)
            {
                int prev = ring[(i + remaining - 1) % remaining];
                int current = ring[i];
                int next = ring[(i + 1) % remaining];
                var (a, b, c) = (points[prev], points[current], points[next]);
                if (!(winding * Orient(a, b, c) > T.Zero)) continue;

                bool blocked = false;
                for (int j = 0; j < remaining; j++)
                {
                    int other = ring[j];
                    if (other == prev || other == current || other == next) continue;
                    var p = points[other];
                    // A corner on the new diagonal blocks the ear too.
                    if (winding * Orient(a, b, p) >= T.Zero &&
                        winding * Orient(b, c, p) >= T.Zero &&
                        winding * Orient(c, a, p) >= T.Zero)
                    {
                        blocked = true;
                        break;
                    }
                }

                if (blocked) continue;
                triangles[written++] = face[prev];
                triangles[written++] = face[current];
                triangles[written++] = face[next];
                ear = i;
                break;
            }

            if (ear < 0) return false;
            ring[(ear + 1)..remaining].CopyTo(ring[ear..]);
        }

        if (!(winding * Orient(points[ring[0]], points[ring[1]], points[ring[2]]) > T.Zero)) return false;
        triangles[written++] = face[ring[0]];
        triangles[written++] = face[ring[1]];
        triangles[written] = face[ring[2]];
        if (authoredVertices is not null)
        {
            // Rounding can flip an ear or the final triangle without merging any corners.
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = Drop(authoredVertices[triangles[i].Vertex], axis);
                var b = Drop(authoredVertices[triangles[i + 1].Vertex], axis);
                var c = Drop(authoredVertices[triangles[i + 2].Vertex], axis);
                if (CertifiesOrientation(a, b, c, sign)) continue;
                uncertified = true;
                return false;
            }
        }
        foreach (var index in triangles) indices.Add(index);
        return true;
    }

    private static T Orient<T>((T X, T Y) a, (T X, T Y) b, (T X, T Y) c) where T : INumber<T> =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static bool IsGeometryRecord(ReadOnlySpan<char> span, char keyword) =>
        span.Length >= 2 && span[0] == keyword &&
        (span[1] is ' ' or '\t' || (span[1] == '\\' && WithoutComment(span).TrimEnd().Length == 2));

    private static string ReadContinuedRecord(StreamReader reader, string line, bool ignoreUnfinished = false, bool stripComments = true)
    {
        var content = stripComments ? WithoutComment(line.AsSpan()) : line.AsSpan();
        var part = content.TrimEnd();
        if (!part.EndsWith("\\")) return content.Length == line.Length ? line : content.ToString();

        var record = new StringBuilder();
        do
        {
            record.Append(part[..^1]).Append(' ');
            string? next = reader.ReadLine();
            if (next is null)
            {
                if (ignoreUnfinished) return string.Empty;
                throw new InvalidDataException("An OBJ geometry record ends with an unfinished continuation.");
            }
            part = (stripComments ? WithoutComment(next.AsSpan()) : next.AsSpan()).TrimEnd();
        }
        while (part.EndsWith("\\"));

        return record.Append(part).ToString();
    }

    private static ReadOnlySpan<char> WithoutComment(ReadOnlySpan<char> line)
    {
        int comment = line.IndexOf('#');
        return comment < 0 ? line : line[..comment];
    }

    private static ObjCorner ParseCorner(ReadOnlySpan<char> span, int vertexCount, int normalCount, int uvCount)
    {
        int slash = span.IndexOf('/');
        if (slash < 0) return new(ParseIndex(span, vertexCount), -1, -1);
        var fields = span[(slash + 1)..];
        int second = fields.IndexOf('/');
        int normal = second < 0 ? -1 : ParseIndex(fields[(second + 1)..], normalCount);
        int uv = ParseIndex(second < 0 ? fields : fields[..second], uvCount);
        return new(ParseIndex(span[..slash], vertexCount), normal, uv);
    }

    private static int ParseVertex(ReadOnlySpan<char> token, int vertexCount)
    {
        int slash = token.IndexOf('/');
        return ParseIndex(slash < 0 ? token : token[..slash], vertexCount);
    }

    private static int ParseIndex(ReadOnlySpan<char> value, int total)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
        {
            if (idx > 0) return idx - 1; // 1-based
            if (idx < 0) return total + idx; // negative relative
        }
        return -1;
    }
}
