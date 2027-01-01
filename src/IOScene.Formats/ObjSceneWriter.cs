using System.Globalization;

namespace IOScene.Formats;

/// <summary>Writes placed scene geometry as Wavefront OBJ in metres with Z up.</summary>
public static class ObjSceneWriter
{
    /// <summary>Writes geometry to a UTF-8 OBJ file and replaces an existing file after a successful export.</summary>
    /// <param name="scene">The scene to export.</param>
    /// <param name="path">Path to the OBJ file.</param>
    public static void Save(SceneDocument scene, string path)
    {
        ArgumentNullException.ThrowIfNull(scene);
        SceneFormatFile.Replace(path, "obj", file =>
        {
            using var writer = new StreamWriter(file, leaveOpen: true);
            Write(scene, writer);
        });
    }

    /// <summary>Writes geometry to an OBJ text writer. The writer stays open.</summary>
    /// <param name="scene">The scene to export.</param>
    /// <param name="output">The OBJ text writer.</param>
    public static void Write(SceneDocument scene, TextWriter output) => WriteScene(scene, output, null, null);

    /// <summary>Writes OBJ geometry and an MTL library with the effective colours and opacity. Both writers stay open.</summary>
    /// <param name="scene">The scene to export.</param>
    /// <param name="output">The OBJ text writer.</param>
    /// <param name="materials">The MTL text writer.</param>
    /// <param name="materialFileName">File name of the adjacent MTL library, without a path or whitespace.</param>
    public static void Write(SceneDocument scene, TextWriter output, TextWriter materials, string materialFileName)
    {
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentException.ThrowIfNullOrWhiteSpace(materialFileName);
        if (ReferenceEquals(output, materials))
            throw new ArgumentException("OBJ and MTL require separate text writers.", nameof(materials));
        if (materialFileName is "." or ".." || materialFileName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)
            || c is '/' or '\\' or ':' or '#'))
            throw new ArgumentException("Use a single MTL file name without paths, spaces or comments.", nameof(materialFileName));
        WriteScene(scene, output, materials, materialFileName);
    }

    private static void WriteScene(SceneDocument scene, TextWriter output, TextWriter? materials, string? materialFileName)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(output);
        if (scene.Validate().FirstOrDefault(issue => issue.Severity == SceneSeverity.Error) is { } error)
            throw new InvalidDataException($"Invalid scene ({error.Code}): {error.Message}");

        var elements = scene.Elements.ToDictionary(item => item.Id);
        var geometries = scene.Geometries.ToDictionary(item => item.Id);
        var materialColours = materials is null ? null : scene.Materials.ToDictionary(item => item.Id, item => item.Color);
        var colourNames = new Dictionary<RgbaColor, string>();
        long vertexOffset = 1;
        long uvOffset = 1;
        long normalOffset = 1;
        // Reuse one bounded buffer for numeric records. Nine signed Int64 values plus separators fit in 256 chars.
        // Keep the existing virtual WriteLine(string) call for caller-defined writers.
        bool useSpan = output.GetType() == typeof(StreamWriter) || output.GetType() == typeof(StringWriter);
        Span<char> recordBuffer = stackalloc char[256];
        if (materialFileName is not null) output.WriteLine($"mtllib {materialFileName}");
        foreach (var instance in scene.Instances)
        {
            var geometry = geometries[instance.GeometryId];
            if (geometry.Vertices.Count == 0) continue;
            var name = instance.Name ?? elements[instance.ElementId].Name;
            string safeName = new(name.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '#' or '\\' ? '_' : c).ToArray());
            output.WriteLine($"o {(safeName.Length == 0 ? "Element" : safeName)}");

            if (materials is not null)
            {
                var colour = instance.Color ?? (instance.MaterialId is int id ? materialColours![id] : RgbaColor.White);
                if (!colourNames.TryGetValue(colour, out string? materialName))
                {
                    materialName = string.Create(CultureInfo.InvariantCulture, $"material_{colourNames.Count + 1}");
                    colourNames.Add(colour, materialName);
                    materials.WriteLine($"newmtl {materialName}");
                    materials.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Kd {colour.R / 255d:R} {colour.G / 255d:R} {colour.B / 255d:R}"));
                    materials.WriteLine(string.Create(CultureInfo.InvariantCulture, $"d {colour.A / 255d:R}"));
                    materials.WriteLine("illum 2");
                }
                output.WriteLine($"usemtl {materialName}");
            }

            var transform = instance.Transform ?? Transform3d.Identity;
            foreach (var vertex in geometry.Vertices)
            {
                var point = transform.Apply(vertex);
                if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
                    throw new InvalidDataException("An OBJ vertex coordinate is outside the finite range.");
                WriteVector(output, recordBuffer, useSpan, "v", point);
            }

            int stride = geometry.Topology switch
            {
                SceneTopology.Triangles => 3,
                SceneTopology.Lines => 2,
                SceneTopology.Points => 1,
                _ => throw new InvalidDataException($"Unsupported OBJ topology: {geometry.Topology}."),
            };
            // OBJ numbers position, texture and normal records independently.
            var uvs = stride is 2 or 3 ? geometry.UVs : null;
            if (uvs is not null)
                foreach (var uv in uvs)
                {
                    if (useSpan && recordBuffer.TryWrite(CultureInfo.InvariantCulture, $"vt {uv.X:R} {uv.Y:R}", out int written))
                        output.WriteLine(recordBuffer[..written]);
                    else
                        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"vt {uv.X:R} {uv.Y:R}"));
                }

            double orientation = stride == 3
                ? Vector3d.Dot(Vector3d.Cross(ScaleAxis(transform.XAxis), ScaleAxis(transform.YAxis)), ScaleAxis(transform.ZAxis))
                : 0;
            bool mirrored = orientation < 0;
            int[]? normalIndices = null;
            var normals = orientation != 0 && geometry.Normals is { } sourceNormals
                ? TransformNormals(sourceNormals, geometry.Indices, transform, mirrored, out normalIndices) : null;
            if (normals is not null)
                foreach (var normal in normals)
                    WriteVector(output, recordBuffer, useSpan, "vn", normal);
            int count = geometry.Indices.Count == 0 ? geometry.Vertices.Count : geometry.Indices.Count;
            for (int i = 0; i < count; i += stride)
            {
                int written;
                bool formatted = stride switch
                {
                    3 when uvs is null && normals is null => recordBuffer.TryWrite(CultureInfo.InvariantCulture,
                        $"f {Index(i)} {Index(i + (mirrored ? 2 : 1))} {Index(i + (mirrored ? 1 : 2))}", out written),
                    3 => TryWriteFaceRecord(i, recordBuffer, out written),
                    2 when uvs is not null => recordBuffer.TryWrite(CultureInfo.InvariantCulture,
                        $"l {Index(i)}/{uvOffset + VertexIndex(i)} {Index(i + 1)}/{uvOffset + VertexIndex(i + 1)}", out written),
                    2 => recordBuffer.TryWrite(CultureInfo.InvariantCulture, $"l {Index(i)} {Index(i + 1)}", out written),
                    _ => recordBuffer.TryWrite(CultureInfo.InvariantCulture, $"p {Index(i)}", out written),
                };
                if (!formatted)
                    throw new InvalidOperationException("OBJ index record exceeds its bounded buffer.");
                if (useSpan)
                    output.WriteLine(recordBuffer[..written]);
                else
                    output.WriteLine(new string(recordBuffer[..written]));
            }
            vertexOffset += geometry.Vertices.Count;
            uvOffset += uvs?.Count ?? 0;
            normalOffset += normals?.Count ?? 0;

            int VertexIndex(int index) => geometry.Indices.Count == 0 ? index : geometry.Indices[index];
            long Index(int index) => vertexOffset + VertexIndex(index);

            bool TryWriteFaceRecord(int index, Span<char> buffer, out int written)
            {
                // Format the complete face once rather than allocating a string for each corner.
                int a = VertexIndex(index);
                int b = VertexIndex(index + (mirrored ? 2 : 1));
                int c = VertexIndex(index + (mirrored ? 1 : 2));
                long pa = vertexOffset + a, pb = vertexOffset + b, pc = vertexOffset + c;
                if (normals is null)
                    return buffer.TryWrite(CultureInfo.InvariantCulture, $"f {pa}/{uvOffset + a} {pb}/{uvOffset + b} {pc}/{uvOffset + c}", out written);
                long na = normalOffset + (normalIndices?[a] ?? a);
                long nb = normalOffset + (normalIndices?[b] ?? b);
                long nc = normalOffset + (normalIndices?[c] ?? c);
                return uvs is null
                    ? buffer.TryWrite(CultureInfo.InvariantCulture, $"f {pa}//{na} {pb}//{nb} {pc}//{nc}", out written)
                    : buffer.TryWrite(CultureInfo.InvariantCulture, $"f {pa}/{uvOffset + a}/{na} {pb}/{uvOffset + b}/{nb} {pc}/{uvOffset + c}/{nc}", out written);
            }
        }
    }

    private static void WriteVector(TextWriter output, Span<char> buffer, bool useSpan, string prefix, Vector3d vector)
    {
        if (useSpan && buffer.TryWrite(CultureInfo.InvariantCulture, $"{prefix} {vector.X:R} {vector.Y:R} {vector.Z:R}", out int written))
            output.WriteLine(buffer[..written]);
        else
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{prefix} {vector.X:R} {vector.Y:R} {vector.Z:R}"));
    }

    private static List<Vector3d>? TransformNormals(IReadOnlyList<Vector3d> source, IReadOnlyList<int> indices,
        Transform3d transform, bool mirrored, out int[]? normalIndices)
    {
        // Indexed meshes can contain unused vertices. Mark the referenced ones before compacting their normals.
        normalIndices = null;
        int capacity = source.Count;
        if (indices.Count != 0)
        {
            normalIndices = new int[source.Count];
            Array.Fill(normalIndices, -1);
            foreach (int vertex in indices) normalIndices[vertex] = 0;
            capacity = Math.Min(capacity, indices.Count);
        }

        double sx = MaxComponent(transform.XAxis), sy = MaxComponent(transform.YAxis), sz = MaxComponent(transform.ZAxis);
        var x = transform.XAxis / sx;
        var y = transform.YAxis / sy;
        var z = transform.ZAxis / sz;
        // Inverse transpose uses the cofactor columns. The determinant's
        // magnitude cancels on normalization; its sign does not.
        var nx = Vector3d.Cross(y, z);
        var ny = Vector3d.Cross(z, x);
        var nz = Vector3d.Cross(x, y);
        var result = new List<Vector3d>(capacity);
        for (int i = 0; i < source.Count; i++)
        {
            if (normalIndices is not null && normalIndices[i] < 0) continue;
            var normal = ScaleAxis(source[i]);
            if (normal == Vector3d.Zero) return null;

            // Only relative inverse axis scales matter. Keeping the weights
            // bounded avoids overflow even for very small placements.
            double scale = Math.Min(normal.X == 0 ? double.PositiveInfinity : sx,
                Math.Min(normal.Y == 0 ? double.PositiveInfinity : sy, normal.Z == 0 ? double.PositiveInfinity : sz));
            double wx = normal.X == 0 ? 0 : normal.X * (scale / sx);
            double wy = normal.Y == 0 ? 0 : normal.Y * (scale / sy);
            double wz = normal.Z == 0 ? 0 : normal.Z * (scale / sz);
            var placed = ScaleAxis(nx * wx + ny * wy + nz * wz);
            if (placed == Vector3d.Zero) return null;
            if (normalIndices is not null) normalIndices[i] = result.Count;
            result.Add((mirrored ? -placed : placed).Normalized());
        }
        return result;
    }

    private static double MaxComponent(Vector3d value) =>
        Math.Max(Math.Abs(value.X), Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));

    private static Vector3d ScaleAxis(Vector3d axis)
    {
        double scale = MaxComponent(axis);
        return scale > 0 ? axis / scale : axis;
    }
}
