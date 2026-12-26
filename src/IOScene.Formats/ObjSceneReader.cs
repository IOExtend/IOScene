using System.Globalization;
using System.Text;

namespace IOScene.Formats;

/// <summary>
/// Imports Wavefront OBJ models (.obj) into a scene with one model: each object or group
/// (<c>o</c>/<c>g</c>) becomes one element drawn by one geometry per topology with only the vertices its primitives use,
/// without changing the up axis. Complete face normals and texture coordinates are retained. Material (<c>.mtl</c>) files are not read.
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
                var parts = ReadContinuedRecord(reader, line).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                {
                    if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                        throw new InvalidDataException("An OBJ vertex coordinate is outside the finite range.");
                    vertices.Add(new Vector3d(x, y, z));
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
                var parts = ReadContinuedRecord(reader, line, ignoreUnfinished: true).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                // Keep the index even if the normal is unusable; subsequent vn records retain their indices.
                normals.Add(parts.Length >= 4 &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z)
                    ? NormalizeNormal(new(x, y, z))
                    : Vector3d.Zero);
            }
            else if (span.StartsWith("vt", StringComparison.Ordinal) &&
                (IsGeometryRecord(span[1..], 't') || WithoutComment(span).TrimEnd().SequenceEqual("vt")))
            {
                var parts = ReadContinuedRecord(reader, line, ignoreUnfinished: true).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                double v = 0;
                // OBJ permits omission of V (default 0). Keep indices for invalid records.
                textureCoordinates.Add(parts.Length >= 2 &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double u) &&
                    (parts.Length == 2 || double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) &&
                    double.IsFinite(u) && double.IsFinite(v) ? new Vector2d(u, v) : null);
            }
            else if (IsGeometryRecord(span, 'f'))
            {
                var parts = ReadContinuedRecord(reader, line).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4)
                    AddFace(parts, vertices, normals.Count, textureCoordinates.Count, meshIndices);
            }
            else if (IsGeometryRecord(span, 'l'))
            {
                var parts = ReadContinuedRecord(reader, line).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                int previous = -1;
                for (int i = 1; i < parts.Length; i++)
                {
                    int current = ParseVertex(parts[i], vertices.Count);
                    if (previous >= 0 && current >= 0)
                    {
                        lineIndices.Add(new(previous, -1, -1));
                        lineIndices.Add(new(current, -1, -1));
                    }
                    previous = current;
                }
            }
            else if (IsGeometryRecord(span, 'p'))
            {
                var parts = ReadContinuedRecord(reader, line).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                for (int i = 1; i < parts.Length; i++)
                {
                    int vertex = ParseVertex(parts[i], vertices.Count);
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
            var meshUvs = topology == SceneTopology.Triangles && primitiveIndices.All(c => IsUsableUv(c.Uv))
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

    private static void AddFace(string[] parts, List<Vector3d> vertices, int normalCount, int uvCount, List<ObjCorner> indices)
    {
        int count = parts.Length - 1;
        if (count is > 3 and <= MaxEarClippingVertices)
        {
            Span<ObjCorner> face = stackalloc ObjCorner[count];
            bool allResolved = true;
            for (int i = 0; i < count; i++)
            {
                face[i] = ParseCorner(parts[i + 1], vertices.Count, normalCount, uvCount);
                allResolved &= (uint)face[i].Vertex < (uint)vertices.Count;
            }

            if (allResolved && TryAddConcaveFace(face, vertices, indices)) return;

            for (int i = 2; i < count; i++)
                AddTriangle(face[0], face[i - 1], face[i], indices);
            return;
        }

        // The triangle and large-face paths need no face buffer.
        var first = ParseCorner(parts[1], vertices.Count, normalCount, uvCount);
        var previous = ParseCorner(parts[2], vertices.Count, normalCount, uvCount);
        for (int i = 3; i < parts.Length; i++)
        {
            var current = ParseCorner(parts[i], vertices.Count, normalCount, uvCount);
            AddTriangle(first, previous, current, indices);
            previous = current;
        }
    }

    private static void AddTriangle(ObjCorner first, ObjCorner second, ObjCorner third, List<ObjCorner> indices)
    {
        if (first.Vertex < 0 || second.Vertex < 0 || third.Vertex < 0) return;
        indices.Add(first);
        indices.Add(second);
        indices.Add(third);
    }

    private static bool TryAddConcaveFace(ReadOnlySpan<ObjCorner> face, List<Vector3d> vertices, List<ObjCorner> indices)
    {
        int count = face.Length;
        // Sum the signed area vectors locally, then drop the dominant normal axis.
        // The original 3D positions and the face's authored order are used for output.
        var origin = vertices[face[0].Vertex];
        var normal = Vector3d.Zero;
        for (int i = 1; i < count - 1; i++)
            normal += Vector3d.Cross(vertices[face[i].Vertex] - origin, vertices[face[i + 1].Vertex] - origin);

        double nx = Math.Abs(normal.X), ny = Math.Abs(normal.Y), nz = Math.Abs(normal.Z);
        double dominant = Math.Max(nx, Math.Max(ny, nz));
        if (dominant == 0 || !double.IsFinite(dominant)) return false;
        int axis = nx == dominant ? 0 : ny == dominant ? 1 : 2;
        double winding = Math.Sign(axis == 0 ? normal.X : axis == 1 ? normal.Y : normal.Z);

        Span<(double X, double Y)> points = stackalloc (double, double)[count];
        for (int i = 0; i < count; i++)
        {
            var v = vertices[face[i].Vertex] - origin;
            points[i] = axis == 0 ? (v.Y, v.Z) : axis == 1 ? (v.Z, v.X) : (v.X, v.Y);
        }

        bool concave = false;
        for (int i = 0; i < count; i++)
            concave |= winding * Orient(points[(i + count - 1) % count], points[i], points[(i + 1) % count]) < 0;
        if (!concave) return false;

        // Buffer the result: a face that cannot be clipped still follows the original fallback,
        // without leaving partial triangles in the mesh.
        Span<int> ring = stackalloc int[count];
        Span<ObjCorner> triangles = stackalloc ObjCorner[(count - 2) * 3];
        for (int i = 0; i < count; i++) ring[i] = i;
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
                if (!(winding * Orient(a, b, c) > 0)) continue;

                bool blocked = false;
                for (int j = 0; j < remaining; j++)
                {
                    int other = ring[j];
                    if (other == prev || other == current || other == next) continue;
                    var p = points[other];
                    // A corner on the new diagonal blocks the ear too.
                    if (winding * Orient(a, b, p) >= 0 &&
                        winding * Orient(b, c, p) >= 0 &&
                        winding * Orient(c, a, p) >= 0)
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

        if (!(winding * Orient(points[ring[0]], points[ring[1]], points[ring[2]]) > 0)) return false;
        triangles[written++] = face[ring[0]];
        triangles[written++] = face[ring[1]];
        triangles[written] = face[ring[2]];
        foreach (var index in triangles) indices.Add(index);
        return true;
    }

    private static double Orient((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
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

    private static ObjCorner ParseCorner(string token, int vertexCount, int normalCount, int uvCount)
    {
        var span = token.AsSpan();
        int slash = span.IndexOf('/');
        if (slash < 0) return new(ParseIndex(span, vertexCount), -1, -1);
        var fields = span[(slash + 1)..];
        int second = fields.IndexOf('/');
        int normal = second < 0 ? -1 : ParseIndex(fields[(second + 1)..], normalCount);
        int uv = ParseIndex(second < 0 ? fields : fields[..second], uvCount);
        return new(ParseIndex(span[..slash], vertexCount), normal, uv);
    }

    private static int ParseVertex(string token, int vertexCount)
    {
        int slash = token.IndexOf('/');
        return ParseIndex(slash < 0 ? token.AsSpan() : token.AsSpan(0, slash), vertexCount);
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
