using System.Globalization;
using System.Text;

namespace IOScene.Formats;

/// <summary>
/// Imports Wavefront OBJ models (.obj) into a scene with one model: each object or group
/// (<c>o</c>/<c>g</c>) becomes one element drawn by one geometry per topology with only the vertices its primitives use,
/// without changing the up axis. Material (<c>.mtl</c>) files are not read.
/// </summary>
public static class ObjSceneReader
{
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
        var meshIndices = new List<int>();
        var lineIndices = new List<int>();
        var pointIndices = new List<int>();
        var currentMeshName = "DefaultMesh";
        var doc = new SceneDocument { Title = documentTitle };
        doc.Models.Add(new SceneModel { Id = 1, Key = modelKey, Name = documentTitle, Path = path, SourceFormat = "obj" });
        int elementCounter = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var span = line.AsSpan().Trim();
            if (span.IsEmpty || span[0] == '#') continue;

            if (IsGeometryRecord(span, 'v'))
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
            }
            else if (IsGeometryRecord(span, 'f'))
            {
                var parts = ReadContinuedRecord(reader, line).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4)
                {
                    // Triangle or fan triangulation
                    int v0 = ParseVertex(parts[1], vertices.Count);
                    int v1 = ParseVertex(parts[2], vertices.Count);

                    for (int i = 3; i < parts.Length; i++)
                    {
                        int v2 = ParseVertex(parts[i], vertices.Count);
                        if (v0 >= 0 && v1 >= 0 && v2 >= 0)
                        {
                            meshIndices.Add(v0);
                            meshIndices.Add(v1);
                            meshIndices.Add(v2);
                        }
                        v1 = v2;
                    }
                }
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
                        lineIndices.Add(previous);
                        lineIndices.Add(current);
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
                    if (vertex >= 0) pointIndices.Add(vertex);
                }
            }
            else if (span.StartsWith("o ") || span.StartsWith("g ") || span.StartsWith("o\t") || span.StartsWith("g\t"))
            {
                AddObject();
                currentMeshName = span[2..].Trim().ToString();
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

        void AddGeometry(List<int> primitiveIndices, SceneTopology topology, int elementId)
        {
            if (primitiveIndices.Count == 0) return;

            // Compact each topology independently so unused vertices do not affect its bounds.
            var meshVertices = new List<Vector3d>();
            var localIndex = new Dictionary<int, int>();
            var indices = new int[primitiveIndices.Count];
            for (int i = 0; i < indices.Length; i++)
            {
                int v = primitiveIndices[i];
                if (v >= vertices.Count)
                {
                    throw new InvalidDataException($"OBJ object '{currentMeshName}': {topology} vertex {v + 1} is outside the {vertices.Count} vertices read so far.");
                }

                if (!localIndex.TryGetValue(v, out int local))
                {
                    local = meshVertices.Count;
                    localIndex.Add(v, local);
                    meshVertices.Add(vertices[v]);
                }
                indices[i] = local;
            }

            int geometryId = doc.Geometries.Count + 1;
            doc.Geometries.Add(new SceneGeometry { Id = geometryId, Topology = topology, Vertices = meshVertices, Indices = indices });
            doc.Instances.Add(new SceneInstance { ElementId = elementId, GeometryId = geometryId, Color = new RgbaColor(180, 180, 180), Name = currentMeshName });
            primitiveIndices.Clear();
        }
    }

    private static bool IsGeometryRecord(ReadOnlySpan<char> span, char keyword) =>
        span.Length >= 2 && span[0] == keyword &&
        (span[1] is ' ' or '\t' || (span[1] == '\\' && WithoutComment(span).TrimEnd().Length == 2));

    private static string ReadContinuedRecord(StreamReader reader, string line)
    {
        var content = WithoutComment(line.AsSpan());
        var part = content.TrimEnd();
        if (!part.EndsWith("\\")) return content.Length == line.Length ? line : content.ToString();

        var record = new StringBuilder();
        do
        {
            record.Append(part[..^1]).Append(' ');
            string? next = reader.ReadLine();
            if (next is null)
                throw new InvalidDataException("An OBJ geometry record ends with an unfinished continuation.");
            part = WithoutComment(next.AsSpan()).TrimEnd();
        }
        while (part.EndsWith("\\"));

        return record.Append(part).ToString();
    }

    private static ReadOnlySpan<char> WithoutComment(ReadOnlySpan<char> line)
    {
        int comment = line.IndexOf('#');
        return comment < 0 ? line : line[..comment];
    }

    private static int ParseVertex(string token, int totalVerts)
    {
        int slash = token.IndexOf('/');
        string numStr = slash >= 0 ? token.Substring(0, slash) : token;
        if (int.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
        {
            if (idx > 0) return idx - 1; // 1-based
            if (idx < 0) return totalVerts + idx; // negative relative
        }
        return -1;
    }
}
