using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace IOScene.Formats;

/// <summary>
/// Imports standard glTF 2.0 Binary (.glb) files into a scene with one model: one geometry per
/// mesh primitive, one element per node that draws a mesh, and one instance per primitive of that node, with the
/// node's world transform converted from glTF's Y-up to the scene's Z-up. Positions, normals, primitive indices and the selected
/// texture coordinate set support sparse replacements. The UV origin is converted from glTF's top to the scene's bottom.
/// </summary>
public static class GlbSceneReader
{
    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint ChunkJson = 0x4E4F534A; // "JSON"
    private const uint ChunkBin = 0x004E4942; // "BIN\0"

    // 256 MiB of affine transforms: GPU instancing can expand a small file into far more placements than it lists.
    private const long DefaultMaxRetainedPlacements = 256L * 1024 * 1024 / (12 * sizeof(double));

    /// <summary>Reads a GLB file into an IOScene document.</summary>
    /// <param name="filePath">Path to the file.</param>
    public static SceneDocument Load(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        using var fs = File.OpenRead(filePath);
        return Load(fs, Path.GetFileNameWithoutExtension(filePath), Path.GetFileName(filePath), filePath);
    }

    /// <summary>Reads one GLB from a readable stream (including forward-only streams). The stream remains open.</summary>
    /// <param name="stream">Stream positioned at the GLB header.</param>
    /// <param name="documentTitle">Name of the resulting scene.</param>
    public static SceneDocument Load(Stream stream, string documentTitle = "Imported GLB Model")
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Load(stream, documentTitle, "model", null);
    }

    // The placement limit is a parameter so that tests can reach it with a small scene.
    private static SceneDocument Load(Stream stream, string documentTitle, string modelKey, string? path,
        long maxRetainedPlacements = DefaultMaxRetainedPlacements)
    {
        bool seekable = stream.CanSeek;
        long start = seekable ? stream.Position : 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        // Header: 12 bytes
        uint magic = reader.ReadUInt32();
        if (magic != GlbMagic)
        {
            throw new InvalidDataException("Invalid GLB header: magic signature mismatch.");
        }

        uint version = reader.ReadUInt32();
        if (version != 2)
        {
            throw new NotSupportedException($"Unsupported glTF version: {version}. Only glTF 2.0 is supported.");
        }

        uint totalLength = reader.ReadUInt32();
        if (totalLength < 20 || (seekable && totalLength > stream.Length - start))
            throw new InvalidDataException("The GLB length is outside the input stream.");
        long remaining = totalLength - 20L;

        // Chunk 0: JSON
        uint jsonChunkLength = reader.ReadUInt32();
        uint jsonChunkType = reader.ReadUInt32();
        if (jsonChunkType != ChunkJson)
        {
            throw new InvalidDataException("Expected JSON chunk as first chunk in GLB file.");
        }

        byte[] jsonBytes = ReadChunk(jsonChunkLength);

        // The BIN chunk, when present, is second. Ignore extension chunks after the
        // standard chunks, but consume the declared container so another GLB can follow.
        byte[]? binBuffer = null;
        bool second = true;
        while (remaining > 0)
        {
            if (remaining < 8)
                throw new InvalidDataException("The GLB chunk header is truncated.");
            uint chunkLength = reader.ReadUInt32();
            uint chunkType = reader.ReadUInt32();
            remaining -= 8;
            if (second && chunkType == ChunkBin)
                binBuffer = ReadChunk(chunkLength);
            else
            {
                CheckChunkLength(chunkLength);
                if (seekable) stream.Seek(chunkLength, SeekOrigin.Current);
                else CopyChunk(chunkLength, Stream.Null);
                remaining -= chunkLength;
            }
            second = false;
        }

        byte[] ReadChunk(uint length)
        {
            CheckChunkLength(length);
            if (length > Array.MaxLength)
                throw new InvalidDataException("The GLB chunk length is outside the container.");
            byte[] data;
            if (seekable || length <= 8192)
            {
                data = reader.ReadBytes((int)length);
                if (data.Length != length) throw new EndOfStreamException("The GLB chunk is truncated.");
            }
            else
            {
                // A forward-only stream cannot confirm the declared size until it arrives.
                // Grow storage as bytes are delivered rather than reserving the whole chunk up front.
                using var buffer = new MemoryStream();
                CopyChunk(length, buffer);
                data = buffer.ToArray();
            }
            remaining -= length;
            return data;
        }

        void CheckChunkLength(uint length)
        {
            if (length > remaining || length % 4 != 0)
                throw new InvalidDataException("The GLB chunk length is outside the container.");
        }

        void CopyChunk(uint length, Stream destination)
        {
            Span<byte> scratch = stackalloc byte[8192];
            while (length != 0)
            {
                int count = (int)Math.Min(length, (uint)scratch.Length);
                stream.ReadExactly(scratch[..count]);
                destination.Write(scratch[..count]);
                length -= (uint)count;
            }
        }

        var doc = new SceneDocument { Title = documentTitle };
        doc.Models.Add(new SceneModel { Id = 1, Key = modelKey, Name = documentTitle, Path = path, SourceFormat = "glb" });

        using var jsonDoc = JsonDocument.Parse(jsonBytes);
        var root = jsonDoc.RootElement;
        bool quantized = false;
        if (root.TryGetProperty("extensionsRequired", out var requiredExtensions))
        {
            foreach (var extension in requiredExtensions.EnumerateArray())
            {
                if (extension.GetString() == "KHR_mesh_quantization") quantized = true;
                // The base-colour preview already bakes texture transforms whether or not they are required.
                else if (extension.GetString() is not ("KHR_texture_transform" or "EXT_mesh_gpu_instancing"))
                    throw new NotSupportedException($"Required glTF extension is unsupported: {extension.GetString()}.");
            }
        }

        // Parse accessors & bufferViews
        if (!root.TryGetProperty("accessors", out var accessorsEl))
            return doc;

        bool hasViews = root.TryGetProperty("bufferViews", out var bufferViewsEl);
        // A JSON-only GLB can contain implicit-zero accessors with no binary buffers at all.
        // Buffers stored outside the GLB remain unsupported.
        if (binBuffer is null && (hasViews || root.TryGetProperty("buffers", out _)))
            return doc;

        binBuffer ??= [];
        var bufferViews = hasViews ? bufferViewsEl.EnumerateArray().ToArray() : [];
        var accessors = accessorsEl.EnumerateArray().ToArray();

        // Parse Materials
        var materials = new List<SceneMaterial>();
        var materialElements = root.TryGetProperty("materials", out var materialsEl)
            ? materialsEl.EnumerateArray().ToArray() : [];
        if (materialElements.Length > 0)
        {
            int matIdx = 0;
            foreach (var matEl in materialElements)
            {
                var mat = new SceneMaterial
                {
                    Id = matIdx++,
                    Name = matEl.TryGetProperty("name", out var mn) ? mn.GetString() ?? "Material" : $"Material {matIdx}",
                    // Use glTF material defaults, not the defaults of a newly authored IOScene material.
                    Color = RgbaColor.White,
                    Roughness = 1,
                    Metalness = 1,
                };

                double alphaFactor = 1;
                bool hasBaseColorTexture = false;
                if (matEl.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    hasBaseColorTexture = pbr.TryGetProperty("baseColorTexture", out _);
                    if (pbr.TryGetProperty("baseColorFactor", out var bcf) && bcf.GetArrayLength() >= 4)
                    {
                        // glTF's factor is linear; a scene colour has sRGB channels and a straight linear alpha.
                        // An OPAQUE material (the default mode) ignores the alpha of its factor and texture.
                        var arr = bcf.EnumerateArray().ToArray();
                        alphaFactor = arr[3].GetDouble();
                        byte alpha = IsOpaque(matEl) ? byte.MaxValue : Byte(alphaFactor);
                        mat.Color = new RgbaColor(Srgb(arr[0].GetDouble()), Srgb(arr[1].GetDouble()), Srgb(arr[2].GetDouble()), alpha);
                    }

                    if (UnitFactor(pbr, "roughnessFactor") is double roughness) mat.Roughness = roughness;
                    if (UnitFactor(pbr, "metallicFactor") is double metalness) mat.Metalness = metalness;
                }
                // A texture can only lower the factor. If even an opaque texel fails the
                // cutoff, discard every texel. At cutoff zero even transparent texels pass.
                if (MaskCutoff(matEl) is double cutoff)
                {
                    if (Math.Clamp(alphaFactor, 0, 1) < cutoff)
                        mat.Color = mat.Color with { A = 0 };
                    else if (!hasBaseColorTexture || cutoff == 0)
                        mat.Color = mat.Color with { A = byte.MaxValue };
                    // Otherwise retain the blend approximation for a spatially varying mask.
                }
                materials.Add(mat);
                doc.Materials.Add(mat);
            }
        }

        // Parse meshes lazily: one geometry per (mesh, primitive), one instance per primitive of a node occurrence.
        var meshElements = root.TryGetProperty("meshes", out var meshesEl) ? meshesEl.EnumerateArray().ToArray() : [];
        // Binds each geometry's base-color image as soon as the geometry exists, so no per-geometry state outlives it.
        var textureBinder = BaseColorTextureBinder.Create(doc, root, materialElements, accessors, bufferViews, binBuffer, quantized);
        var geometryIds = new Dictionary<(int Mesh, int Primitive), int?>();
        int meshCounter = 0;
        // Every retained placement is an instance with its own transform, so the budget counts the whole document.
        // It applies only to documents that expand GPU instances; ordinary nodes alone are never limited.
        long retainedPlacements = 0;
        bool expandsInstances = false;
        int? defaultMaterialId = null;

        // One element per node occurrence: all primitives of its mesh select, hide and list as one object.
        void Instantiate(int meshIndex, Transform3d world, string? nodeName, Transform3d[]? instances = null)
        {
            if (meshIndex < 0 || meshIndex >= meshElements.Length)
            {
                throw new InvalidDataException($"glTF node references missing mesh {meshIndex}.");
            }

            var meshEl = meshElements[meshIndex];
            string meshName = meshEl.TryGetProperty("name", out var mn) ? mn.GetString() ?? $"Mesh {meshCounter + 1}" : $"Mesh {meshCounter + 1}";
            if (!meshEl.TryGetProperty("primitives", out var primsEl)) return;

            SceneElement? element = null;
            int primIndex = -1;
            foreach (var prim in primsEl.EnumerateArray())
            {
                primIndex++;
                if (!prim.TryGetProperty("attributes", out var attrs) ||
                    !attrs.TryGetProperty("POSITION", out var posAccIdx))
                {
                    continue;
                }

                bool newGeometry = false;
                if (!geometryIds.TryGetValue((meshIndex, primIndex), out int? geometryId))
                {
                    var positions = ReadVec3Accessor(ReadGltfInt(posAccIdx, "POSITION accessor"), accessors, bufferViews, binBuffer, quantized, normal: false);
                    if (positions.Count == 0)
                    {
                        geometryId = null;
                    }
                    else
                    {
                        int mode = 4;
                        if (prim.TryGetProperty("mode", out var modeProperty) && !TryGetGltfInt(modeProperty, out mode))
                            throw new InvalidDataException("GLB primitive mode must be a 32-bit integer.");

                        List<int>? indices = null;
                        if (prim.TryGetProperty("indices", out var indAccIdx))
                        {
                            int indexAccessor = ReadGltfInt(indAccIdx, "primitive.indices");
                            indices = ReadIndicesAccessor(indexAccessor, accessors, bufferViews, binBuffer, mode);
                        }

                        List<Vector3d>? normals = null;
                        if (attrs.TryGetProperty("NORMAL", out var normAccIdx))
                        {
                            normals = ReadVec3Accessor(ReadGltfInt(normAccIdx, "NORMAL accessor"), accessors, bufferViews, binBuffer, quantized, normal: true);
                        }

                        if (indices is not null && indices.Any(index => (uint)index >= positions.Count))
                            throw new InvalidDataException("GLB primitive indices are invalid.");
                        var (topology, expandedIndices) = ExpandPrimitive(mode, indices, positions.Count);
                        if (normals is not null && normals.Count != positions.Count)
                            throw new InvalidDataException("GLB normal and position counts differ.");
                        geometryId = doc.Geometries.Count;
                        newGeometry = true;
                        doc.Geometries.Add(new SceneGeometry
                        {
                            Id = geometryId.Value,
                            Topology = topology,
                            Vertices = positions,
                            Indices = expandedIndices,
                            Normals = normals,
                        });
                    }

                    geometryIds[(meshIndex, primIndex)] = geometryId;
                }

                if (geometryId is null) continue;

                int? matId = null;
                if (prim.TryGetProperty("material", out var mProp))
                {
                    int mid = ReadGltfInt(mProp, "primitive.material");
                    if (mid >= 0 && mid < materials.Count) matId = mid;
                }
                else
                {
                    // Keep the glTF default PBR values through export without changing neutral authoring defaults.
                    if (defaultMaterialId is null)
                    {
                        defaultMaterialId = doc.Materials.Count;
                        doc.Materials.Add(new SceneMaterial
                        {
                            Id = defaultMaterialId.Value,
                            Name = "Default glTF material",
                            Color = RgbaColor.White,
                            Roughness = 1,
                            Metalness = 1,
                        });
                    }
                    matId = defaultMaterialId;
                }

                // A primitive has one material, so its geometry is bound once however many nodes share it.
                if (newGeometry)
                {
                    var geometry = doc.Geometries[geometryId.Value];
                    geometry.UVs = textureBinder is not null && matId is int textureMaterialId
                        ? textureBinder.ReadCoordinates(attrs, geometry.Vertices.Count, geometry.Id, textureMaterialId)
                        : ReadPrimaryUvs(attrs, accessors, bufferViews, binBuffer, geometry.Vertices.Count, quantized);
                }

                if (element is null)
                {
                    element = new SceneElement { Id = doc.Elements.Count + 1, ModelId = 1, Name = string.IsNullOrEmpty(nodeName) ? meshName : nodeName, Category = "GLB" };
                    doc.Elements.Add(element);
                }

                ++meshCounter;
                if (instances is null)
                {
                    Emit(world.Then(YupToZup));
                }
                else
                {
                    // Check this primitive's copies before storing any of them. Earlier primitives of the node have
                    // already counted their copies in retainedPlacements, so charging the whole mesh here would double-count.
                    expandsInstances = true;
                    if (retainedPlacements + instances.Length > maxRetainedPlacements)
                        throw new InvalidDataException("GLB instancing exceeds the placement limit for the document.");
                    foreach (var placement in instances)
                    {
                        var transform = placement.Then(world).Then(YupToZup);
                        if (!IsFinite(transform.XAxis) || !IsFinite(transform.YAxis) ||
                            !IsFinite(transform.ZAxis) || !IsFinite(transform.Translation))
                            throw new InvalidDataException("GLB GPU instance transform is non-finite after composition.");
                        Emit(transform);
                    }
                }

                static bool IsFinite(Vector3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

                void Emit(Transform3d transform)
                {
                    // Ordinary placements always count. This rejects those that follow a batch; those that
                    // precede one are included in the batch check, so node order does not matter.
                    if (++retainedPlacements > maxRetainedPlacements && expandsInstances)
                        throw new InvalidDataException("GLB instancing exceeds the placement limit for the document.");
                    doc.Instances.Add(new SceneInstance
                    {
                        ElementId = element.Id,
                        GeometryId = geometryId.Value,
                        Transform = transform,
                        MaterialId = matId,
                        Color = matId is null ? RgbaColor.White : null,
                        Name = meshName,
                    });
                }
            }
        }

        if (root.TryGetProperty("scenes", out var scenesEl) && root.TryGetProperty("nodes", out var nodesEl))
        {
            var nodes = nodesEl.EnumerateArray().ToArray();
            var scenes = scenesEl.EnumerateArray().ToArray();
            int sceneIndex = root.TryGetProperty("scene", out var sceneProp) ? ReadGltfInt(sceneProp, "scene") : 0;
            if (sceneIndex >= 0 && sceneIndex < scenes.Length &&
                scenes[sceneIndex].TryGetProperty("nodes", out var rootNodes))
            {
                // glTF node hierarchy is a strict tree: reaching a node twice (shared child, repeated root, cycle) is invalid.
                var visited = new HashSet<int>();
                var stack = new Stack<(int Node, Transform3d ParentWorld)>();
                foreach (var rootNode in rootNodes.EnumerateArray().Reverse()) stack.Push((ReadGltfInt(rootNode, "scene.nodes"), Transform3d.Identity));

                while (stack.Count > 0)
                {
                    var (nodeIndex, parentWorld) = stack.Pop();
                    if (nodeIndex < 0 || nodeIndex >= nodes.Length)
                    {
                        throw new InvalidDataException($"glTF references missing node {nodeIndex}.");
                    }

                    if (!visited.Add(nodeIndex))
                    {
                        throw new InvalidDataException($"glTF node {nodeIndex} is referenced more than once; the node hierarchy must be a tree.");
                    }

                    var node = nodes[nodeIndex];
                    var world = ReadNodeTransform(node).Then(parentWorld);
                    if (node.TryGetProperty("mesh", out var meshProp))
                    {
                        var placements = node.TryGetProperty("extensions", out var extensions) &&
                            extensions.TryGetProperty("EXT_mesh_gpu_instancing", out var gpu)
                            ? ReadGpuTransforms(gpu, accessors, bufferViews, binBuffer) : null;
                        Instantiate(ReadGltfInt(meshProp, "node.mesh"), world,
                            node.TryGetProperty("name", out var nodeName) ? nodeName.GetString() : null, placements);
                    }

                    if (node.TryGetProperty("children", out var children))
                    {
                        foreach (var child in children.EnumerateArray().Reverse()) stack.Push((ReadGltfInt(child, "node.children"), world));
                    }
                }
            }
        }
        else
        {
            // No scene graph: import every mesh once without a node transform.
            for (int i = 0; i < meshElements.Length; i++) Instantiate(i, Transform3d.Identity, null);
        }

        textureBinder?.KeepUnsampledGeometryUntextured();
        // Both the accessor reader and the texture bake produce owned arrays in glTF coordinates.
        foreach (var geometry in doc.Geometries)
            if (geometry.UVs is Vector2d[] uvs)
                for (int i = 0; i < uvs.Length; i++)
                    uvs[i] = new Vector2d(uvs[i].X, 1 - uvs[i].Y);
        return doc;
    }

    private static (SceneTopology Topology, IReadOnlyList<int> Indices) ExpandPrimitive(int mode, List<int>? indices, int vertexCount)
    {
        int count = indices?.Count ?? vertexCount;
        int Index(int i) => indices is null ? i : indices[i];
        if (mode is 0 or 1 or 4)
        {
            int group = mode == 4 ? 3 : mode == 1 ? 2 : 1;
            if (count % group != 0) throw new InvalidDataException("GLB primitive indices are invalid.");
            // IOScene represents non-indexed geometry with an empty index list.
            return (mode == 4 ? SceneTopology.Triangles : mode == 1 ? SceneTopology.Lines : SceneTopology.Points, indices ?? []);
        }

        if (mode is 2 or 3)
        {
            if (count < 2) throw new InvalidDataException("A GLB line loop or strip needs at least two vertices.");
            int expandedCount = checked((int)ExpandedIndexCount(mode, count));
            int segmentCount = expandedCount / 2;
            var segments = new List<int>(expandedCount);
            for (int i = 0; i < segmentCount; i++)
            {
                segments.Add(Index(i));
                segments.Add(Index((i + 1) % count));
            }
            return (SceneTopology.Lines, segments);
        }

        if (mode is 5 or 6)
        {
            if (count < 3) throw new InvalidDataException("A GLB triangle strip or fan needs at least three vertices.");
            var triangles = new List<int>(checked((int)ExpandedIndexCount(mode, count)));
            for (int i = 2; i < count; i++)
            {
                // Strips alternate the first two corners; fans reuse the first vertex.
                bool reverse = mode == 5 && (i & 1) != 0;
                triangles.Add(Index(mode == 6 ? 0 : reverse ? i - 1 : i - 2));
                triangles.Add(Index(reverse ? i - 2 : i - 1));
                triangles.Add(Index(i));
            }
            return (SceneTopology.Triangles, triangles);
        }

        throw new NotSupportedException($"GLB primitive mode {mode} is unsupported.");
    }

    private static long ExpandedIndexCount(int mode, int count) => mode switch
    {
        2 => 2L * count,
        3 => 2L * Math.Max(0, count - 1),
        5 or 6 => 3L * Math.Max(0, count - 2),
        _ => 0,
    };

    private static void CheckImplicitIndexBudget(int mode, int count)
    {
        // Connected primitives keep the decoded list while building the explicit one.
        const int maxImplicitBytes = 256 * 1024 * 1024;
        long indexCount = count + ExpandedIndexCount(mode, count);
        if (indexCount > maxImplicitBytes / sizeof(int))
            throw new InvalidDataException("GLB implicit primitive indices exceed the decoded size limit.");
    }

    // The sRGB byte of a linear channel: the standard sRGB transfer function, then the nearest byte.
    private static byte Srgb(double linear)
    {
        double c = Math.Clamp(linear, 0, 1);
        return Byte(c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055);
    }

    // A finite factor clamped to the 0 to 1 range that glTF allows, or null when it is absent or not a number.
    private static double? UnitFactor(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var token) && token.ValueKind == JsonValueKind.Number &&
        token.TryGetDouble(out double value) && double.IsFinite(value)
            ? Math.Clamp(value, 0, 1) : null;

    private static byte Byte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);

    // glTF is Y-up; the viewer model is Z-up: (x, y, z) becomes (x, -z, y).
    private static readonly Transform3d YupToZup = new(new Vector3d(1, 0, 0), new Vector3d(0, 0, 1), new Vector3d(0, -1, 0), Vector3d.Zero);

    private static Transform3d ReadNodeTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var m))
        {
            var v = m.EnumerateArray().Select(e => e.GetDouble()).ToArray();
            if (v.Length != 16) throw new InvalidDataException("glTF node matrix must have 16 elements.");
            // Column-major: columns 0..2 are the axes, column 3 the translation.
            return new Transform3d(new(v[0], v[1], v[2]), new(v[4], v[5], v[6]), new(v[8], v[9], v[10]), new(v[12], v[13], v[14]));
        }

        var t = ReadVector(node, "translation", 3, [0, 0, 0]);
        var r = ReadVector(node, "rotation", 4, [0, 0, 0, 1]);
        var s = ReadVector(node, "scale", 3, [1, 1, 1]);

        return ComposeTrs(new(t[0], t[1], t[2]), (r[0], r[1], r[2], r[3]), new(s[0], s[1], s[2]));
    }

    private static Transform3d ComposeTrs(Vector3d translation, (double X, double Y, double Z, double W) rotation, Vector3d scale)
    {
        double len = Math.Sqrt(rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z + rotation.W * rotation.W);
        if (len < 1e-12) throw new InvalidDataException("glTF node rotation quaternion has zero length.");
        double x = rotation.X / len, y = rotation.Y / len, z = rotation.Z / len, w = rotation.W / len;

        return new Transform3d(
            new Vector3d(1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w)) * scale.X,
            new Vector3d(2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w)) * scale.Y,
            new Vector3d(2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)) * scale.Z,
            translation);
    }

    private static Transform3d[] ReadGpuTransforms(JsonElement extension, JsonElement[] accessors, JsonElement[] views, byte[] data)
    {
        int count = 0;
        int translation = -1, rotation = -1, scale = -1;
        foreach (var attribute in extension.GetProperty("attributes").EnumerateObject())
        {
            int index = ReadGltfInt(attribute.Value, "instance attribute accessor");
            if ((uint)index >= accessors.Length) throw new InvalidDataException("A GLB instance attribute accessor is missing.");
            int n = ReadGltfInt(accessors[index].GetProperty("count"), "count");
            // Each decoded affine placement uses twelve doubles, even with an implicit accessor base.
            if (n <= 0 || n > 256 * 1024 * 1024 / (12 * sizeof(double)))
                throw new InvalidDataException("GLB instance count exceeds the decoded size limit.");
            if (count != 0 && n != count)
                throw new InvalidDataException("GLB instance attribute counts differ.");
            count = n;
            switch (attribute.Name)
            {
                case "TRANSLATION": translation = index; break;
                case "ROTATION": rotation = index; break;
                case "SCALE": scale = index; break;
                default:
                    if (!attribute.Name.StartsWith('_'))
                        throw new NotSupportedException("GLB instance attribute is unsupported.");
                    break; // Application-specific data has no IOScene channel.
            }
        }
        if (count == 0) throw new InvalidDataException("GLB instancing has no attributes.");

        var translations = ReadFloatVectors(translation);
        var scales = ReadFloatVectors(scale);
        var rotations = rotation < 0 ? null : ReadInstanceRotations(rotation, accessors, views, data, count);
        var transforms = new Transform3d[count];
        for (int i = 0; i < transforms.Length; i++)
            transforms[i] = ComposeTrs(translations?[i] ?? Vector3d.Zero, rotations?[i] ?? (0, 0, 0, 1),
                scales?[i] ?? new Vector3d(1, 1, 1));
        return transforms;

        List<Vector3d>? ReadFloatVectors(int index)
        {
            if (index < 0) return null;
            var accessor = GetAccessor(accessors, index, "VEC3");
            if (ReadGltfInt(accessor.GetProperty("componentType"), "componentType") != 5126 ||
                (accessor.TryGetProperty("normalized", out var normalized) && normalized.GetBoolean()))
                throw new NotSupportedException("GLB instance translation and scale require float vectors.");
            return ReadVec3Accessor(index, accessors, views, data, quantized: false, normal: false);
        }
    }

    private static (double X, double Y, double Z, double W)[] ReadInstanceRotations(
        int index, JsonElement[] accessors, JsonElement[] views, byte[] data, int count)
    {
        var accessor = GetAccessor(accessors, index, "VEC4");
        int component = ReadGltfInt(accessor.GetProperty("componentType"), "componentType");
        bool normalized = accessor.TryGetProperty("normalized", out var norm) && norm.GetBoolean();
        if (!((component == 5126 && !normalized) || (component is 5120 or 5122 && normalized)))
            throw new NotSupportedException("GLB instance rotations require float or signed normalized quaternions.");
        int size = ComponentSize(component);
        int elementSize = 4 * size;
        var rotations = new (double, double, double, double)[count];
        if (accessor.TryGetProperty("bufferView", out _))
        {
            var (offset, _, stride) = GetRange(accessor, views, data.Length, elementSize);
            for (int i = 0; i < count; i++, offset += stride)
                rotations[i] = ReadRotation(data.AsSpan(offset, elementSize));
        }
        if (accessor.TryGetProperty("sparse", out var sparse))
            foreach (var (vertex, valueOffset) in SparseReplacements(sparse, views, data, count, elementSize))
                rotations[vertex] = ReadRotation(data.AsSpan(valueOffset, elementSize));
        return rotations;

        (double, double, double, double) ReadRotation(ReadOnlySpan<byte> bytes)
        {
            var result = (ReadAttributeComponent(bytes, component, normalized),
                ReadAttributeComponent(bytes[size..], component, normalized),
                ReadAttributeComponent(bytes[(2 * size)..], component, normalized),
                ReadAttributeComponent(bytes[(3 * size)..], component, normalized));
            if (!(double.IsFinite(result.Item1) && double.IsFinite(result.Item2) &&
                  double.IsFinite(result.Item3) && double.IsFinite(result.Item4)))
                throw new InvalidDataException("A GLB instance rotation is outside the finite range.");
            return result;
        }
    }

    private static double[] ReadVector(JsonElement node, string name, int length, double[] fallback)
    {
        if (!node.TryGetProperty(name, out var el)) return fallback;
        var v = el.EnumerateArray().Select(e => e.GetDouble()).ToArray();
        if (v.Length != length) throw new InvalidDataException($"glTF node {name} must have {length} elements.");
        return v;
    }

    private static List<Vector3d> ReadVec3Accessor(int index, JsonElement[] accessors, JsonElement[] views, byte[] data,
        bool quantized, bool normal)
    {
        var accessor = GetAccessor(accessors, index, "VEC3");
        int component = ReadGltfInt(accessor.GetProperty("componentType"), "componentType");
        bool normalized = accessor.TryGetProperty("normalized", out var norm) && norm.GetBoolean();
        bool integer = component is 5120 or 5121 or 5122 or 5123;
        if (component != 5126 && (!quantized || !integer || (normal && (!normalized || component is 5121 or 5123))))
            throw new NotSupportedException("GLB position or normal component type is unsupported.");
        int size = ComponentSize(component);
        int elementSize = 3 * size;

        bool hasSparse = accessor.TryGetProperty("sparse", out var sparse);
        bool hasBase = accessor.TryGetProperty("bufferView", out _);
        int count = ReadGltfInt(accessor.GetProperty("count"), "count");
        if (count <= 0 || count > Array.MaxLength)
            throw new InvalidDataException("GLB vertex count is outside the supported range.");
        var (offset, _, stride) = hasBase ? GetRange(accessor, views, data.Length, elementSize) : default;
        var replacements = hasSparse ? SparseReplacements(sparse, views, data, count, elementSize) : null;
        // An implicit base has no dense buffer range to bound the expanded scene allocation.
        const int maxImplicitBytes = 256 * 1024 * 1024;
        if (!hasBase && count > maxImplicitBytes / (3 * sizeof(double)))
            throw new InvalidDataException("GLB implicit position or normal accessor exceeds the decoded size limit.");

        var vertices = new List<Vector3d>(count);
        for (int i = 0; i < count; i++, offset += stride)
            vertices.Add(hasBase ? ReadVec3(data.AsSpan(offset, elementSize)) : Vector3d.Zero);

        if (replacements is not null)
            foreach (var (vertex, valueOffset) in replacements)
                vertices[vertex] = ReadVec3(data.AsSpan(valueOffset, elementSize));
        return vertices;

        Vector3d ReadVec3(ReadOnlySpan<byte> bytes)
        {
            var point = component == 5126
                ? new Vector3d(BinaryPrimitives.ReadSingleLittleEndian(bytes),
                    BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]))
                : new Vector3d(ReadAttributeComponent(bytes, component, normalized),
                    ReadAttributeComponent(bytes[size..], component, normalized),
                    ReadAttributeComponent(bytes[(2 * size)..], component, normalized));
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
                throw new InvalidDataException("A GLB vertex component is outside the finite range.");
            // Integer quantization can perturb the length of the stored normal.
            return normal && integer ? point.Normalized() : point;
        }
    }

    private static Vector2d[]? ReadPrimaryUvs(JsonElement attributes, JsonElement[] accessors, JsonElement[] views,
        byte[] data, int positionCount, bool quantized) => attributes.TryGetProperty("TEXCOORD_0", out var index)
            ? ReadUvAccessor(ReadGltfInt(index, "texture coordinate accessor"), accessors, views, data, positionCount, quantized)
            : null;

    private static Vector2d[]? ReadUvAccessor(int index, JsonElement[] accessors, JsonElement[] views, byte[] data,
        int positionCount, bool quantized)
    {
        if ((uint)index >= accessors.Length) throw new InvalidDataException("A GLB texture coordinate accessor is missing.");
        var accessor = accessors[index];
        // Unsupported optional UV representations did not prevent geometry import before.
        if (accessor.GetProperty("type").GetString() != "VEC2") return null;

        bool normalized = accessor.TryGetProperty("normalized", out var norm) && norm.GetBoolean();
        int component = ReadGltfInt(accessor.GetProperty("componentType"), "componentType");
        bool supported = (component == 5126 && !normalized) ||
            (component is 5121 or 5123 && normalized) ||
            (quantized && component is 5120 or 5121 or 5122 or 5123);
        if (!supported) return null;
        int size = ComponentSize(component);

        int count = ReadGltfInt(accessor.GetProperty("count"), "count");
        if (count != positionCount)
            throw new InvalidDataException("GLB texture coordinate and position counts differ.");
        var uvs = new Vector2d[count];
        if (accessor.TryGetProperty("bufferView", out _))
        {
            var (offset, _, stride) = GetRange(accessor, views, data.Length, size * 2);
            for (int i = 0; i < count; i++, offset += stride)
                uvs[i] = ReadUv(data.AsSpan(offset, size * 2));
        }

        if (accessor.TryGetProperty("sparse", out var sparse))
            foreach (var (vertex, valueOffset) in SparseReplacements(sparse, views, data, count, size * 2))
                uvs[vertex] = ReadUv(data.AsSpan(valueOffset, size * 2));
        return uvs;

        Vector2d ReadUv(ReadOnlySpan<byte> bytes)
        {
            double u = ReadAttributeComponent(bytes, component, normalized);
            double v = ReadAttributeComponent(bytes[size..], component, normalized);
            if (!double.IsFinite(u) || !double.IsFinite(v))
                throw new InvalidDataException("A GLB texture coordinate is outside the finite range.");
            return new Vector2d(u, v);
        }
    }

    private static int ComponentSize(int component) => component switch
    {
        5120 or 5121 => 1,
        5122 or 5123 => 2,
        5126 => 4,
        _ => throw new NotSupportedException("GLB vertex component type is unsupported."),
    };

    private static double ReadAttributeComponent(ReadOnlySpan<byte> bytes, int component, bool normalized) => component switch
    {
        5120 => normalized ? Math.Max(unchecked((sbyte)bytes[0]) / 127.0, -1) : unchecked((sbyte)bytes[0]),
        5121 => normalized ? bytes[0] / 255.0 : bytes[0],
        5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32767.0, -1) : BinaryPrimitives.ReadInt16LittleEndian(bytes),
        5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) / 65535.0 : BinaryPrimitives.ReadUInt16LittleEndian(bytes),
        5126 => BinaryPrimitives.ReadSingleLittleEndian(bytes),
        _ => throw new NotSupportedException("GLB vertex component type is unsupported."),
    };

    /// <summary>
    /// Binds a material's embedded base-color image to the geometries that can supply the texture coordinate set
    /// the material selects. It works on one geometry at a time and keeps state only for geometries that cannot be sampled.
    /// </summary>
    private sealed class BaseColorTextureBinder
    {
        private readonly SceneDocument doc;
        private readonly JsonElement[] materials;
        private readonly JsonElement[] textures;
        private readonly JsonElement[] images;
        private readonly JsonElement[] samplers;
        private readonly JsonElement[] accessors;
        private readonly JsonElement[] views;
        private readonly byte[] data;
        private readonly bool quantized;
        private readonly Dictionary<int, SceneTexture?> embeddedImages = new();
        private readonly Dictionary<SceneTexture, SceneTexture?> opaqueImages = new();
        private readonly HashSet<SceneTexture> addedTextures = new();
        private readonly Dictionary<int, BaseColorTextureInfo?> resolvedMaterials = new();
        // Opacity per material, decided once; null when the alpha mode cannot be read.
        private readonly Dictionary<int, bool?> materialOpacity = new();
        // Geometries of a textured material that lack the selected coordinates. Stays null for ordinary files.
        private HashSet<int>? unsampledGeometries;

        private BaseColorTextureBinder(SceneDocument doc, JsonElement[] materials, JsonElement[] textures, JsonElement[] images,
            JsonElement[] samplers, JsonElement[] accessors, JsonElement[] views, byte[] data, bool quantized)
        {
            this.doc = doc;
            this.materials = materials;
            this.textures = textures;
            this.images = images;
            this.samplers = samplers;
            this.accessors = accessors;
            this.views = views;
            this.data = data;
            this.quantized = quantized;
        }

        public static BaseColorTextureBinder? Create(SceneDocument doc, JsonElement root,
            JsonElement[] materials, JsonElement[] accessors, JsonElement[] views, byte[] data, bool quantized)
        {
            if (materials.Length == 0 ||
                !root.TryGetProperty("textures", out var texturesEl) || texturesEl.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("images", out var imagesEl) || imagesEl.ValueKind != JsonValueKind.Array) return null;

            var samplers = root.TryGetProperty("samplers", out var samplersEl) && samplersEl.ValueKind == JsonValueKind.Array
                ? samplersEl.EnumerateArray().ToArray() : [];
            return new BaseColorTextureBinder(doc, materials, texturesEl.EnumerateArray().ToArray(),
                imagesEl.EnumerateArray().ToArray(), samplers, accessors, views, data, quantized);
        }

        /// <summary>Reads the texture's selected coordinates or the primary coordinates for untextured geometry.</summary>
        public Vector2d[]? ReadCoordinates(JsonElement attributes, int positionCount, int geometryId, int materialId)
        {
            if ((uint)materialId >= (uint)materials.Length) return ReadPrimary();
            if (!resolvedMaterials.TryGetValue(materialId, out var materialTexture))
            {
                materialTexture = ResolveBaseColorTexture(materials[materialId], textures, images.Length, samplers);
                resolvedMaterials.Add(materialId, materialTexture);
            }
            if (materialTexture is not { } source) return ReadPrimary();

            // The primary set is only needed here if it is selected. Otherwise defer it until fallback.
            var primaryUvs = source.Channel == 0 ? ReadPrimary() : null;
            JsonElement alternateAccessor = default;
            if (source.Channel == 0 ? primaryUvs is null :
                !attributes.TryGetProperty("TEXCOORD_" + source.Channel.ToString(CultureInfo.InvariantCulture), out alternateAccessor))
                return KeepUntextured();

            if (!embeddedImages.TryGetValue(source.ImageIndex, out var sceneTexture))
            {
                sceneTexture = ReadEmbeddedTexture(images[source.ImageIndex], views, data);
                embeddedImages.Add(source.ImageIndex, sceneTexture);
            }

            bool opaque = false;
            if (sceneTexture?.MimeType == "image/png")
            {
                // Every primitive of a material gets the same answer, so decide it once per material.
                if (!materialOpacity.TryGetValue(materialId, out bool? decided))
                {
                    try
                    {
                        decided = IsOpaque(materials[materialId]);
                    }
                    catch (InvalidOperationException)
                    {
                        // The alpha mode cannot be looked up (see ReadEmbeddedTexture), so the image is not bound.
                        decided = null;
                    }
                    materialOpacity.Add(materialId, decided);
                }
                if (decided is bool known) opaque = known;
                else sceneTexture = null;
            }
            if (opaque && sceneTexture is not null)
            {
                if (!opaqueImages.TryGetValue(sceneTexture, out var opaqueTexture))
                {
                    byte[]? opaqueData = PngOpacity.MakeOpaque(sceneTexture.Data);
                    opaqueTexture = opaqueData is null
                        ? null
                        : ReferenceEquals(opaqueData, sceneTexture.Data) ? sceneTexture
                            : new SceneTexture { MimeType = sceneTexture.MimeType, Data = opaqueData };
                    opaqueImages.Add(sceneTexture, opaqueTexture);
                }
                sceneTexture = opaqueTexture;
            }
            // No readable image: this material cannot be textured, whatever its geometry offers.
            if (sceneTexture is null) return Fallback();

            var uvs = source.Channel == 0 ? primaryUvs :
                ReadUvAccessor(ReadGltfInt(alternateAccessor, "texture coordinate accessor"), accessors, views, data, positionCount, quantized);
            if (uvs is null) return KeepUntextured();
            if (source.Transform is { } bake && !bake.TryBakeInPlace(uvs))
            {
                // The failed bake may have changed a prefix of the selected accessor.
                // Re-read primary coordinates only when this failed array was the fallback.
                if (source.Channel == 0) primaryUvs = ReadPrimary();
                return KeepUntextured();
            }

            if (addedTextures.Add(sceneTexture))
            {
                sceneTexture.Id = doc.Textures.Count;
                doc.Textures.Add(sceneTexture);
            }
            doc.Materials[materialId].TextureId = sceneTexture.Id;
            return uvs;

            Vector2d[]? ReadPrimary() => ReadPrimaryUvs(attributes, accessors, views, data, positionCount, quantized);

            Vector2d[]? Fallback() => source.Channel == 0 ? primaryUvs : ReadPrimary();

            Vector2d[]? KeepUntextured()
            {
                (unsampledGeometries ??= new()).Add(geometryId);
                return Fallback();
            }
        }

        /// <summary>
        /// Keeps the material tint on geometry that cannot sample the bound image, instead of sampling a different
        /// coordinate set. Call after all geometries are bound.
        /// </summary>
        public void KeepUnsampledGeometryUntextured()
        {
            if (unsampledGeometries is null) return;

            var untexturedVariants = new Dictionary<int, int>();
            foreach (var instance in doc.Instances)
            {
                if (instance.MaterialId is not int mid || doc.Materials[mid].TextureId is null ||
                    !unsampledGeometries.Contains(instance.GeometryId)) continue;
                if (!untexturedVariants.TryGetValue(mid, out int fallbackId))
                {
                    var source = doc.Materials[mid];
                    fallbackId = doc.Materials.Count;
                    doc.Materials.Add(new SceneMaterial
                    {
                        Id = fallbackId,
                        Name = source.Name,
                        Color = source.Color,
                        Roughness = source.Roughness,
                        Metalness = source.Metalness,
                    });
                    untexturedVariants.Add(mid, fallbackId);
                }
                instance.MaterialId = fallbackId;
            }
        }
    }

    private static BaseColorTextureInfo? ResolveBaseColorTexture(JsonElement material,
        JsonElement[] textures, int imageCount, JsonElement[] samplers)
    {
        if (!material.TryGetProperty("pbrMetallicRoughness", out var pbr) ||
            !pbr.TryGetProperty("baseColorTexture", out var info) || info.ValueKind != JsonValueKind.Object ||
            !TryGetTextureCoordinates(info, out int channel, out var transform) ||
            !TryGetIndex(info, "index", textures.Length, out int textureIndex))
            return null;

        var texture = textures[textureIndex];
        if (!TryGetIndex(texture, "source", imageCount, out int imageIndex) ||
            (texture.TryGetProperty("sampler", out _) &&
                (!TryGetIndex(texture, "sampler", samplers.Length, out int samplerIndex) || !UsesRepeat(samplers[samplerIndex]))))
            return null;
        return new BaseColorTextureInfo(channel, transform, imageIndex);
    }

    private static bool TryGetTextureCoordinates(JsonElement info, out int channel, out TextureTransform? transform)
    {
        transform = null;
        channel = 0;
        bool validCoreChannel = !info.TryGetProperty("texCoord", out var core) ||
            (TryGetGltfInt(core, out channel) && channel >= 0);
        if (!info.TryGetProperty("extensions", out var extensions) || extensions.ValueKind != JsonValueKind.Object ||
            !extensions.TryGetProperty("KHR_texture_transform", out var extension))
            return validCoreChannel;

        if (extension.ValueKind != JsonValueKind.Object) return false;
        if (extension.TryGetProperty("texCoord", out var channelOverride))
        {
            // An invalid optional override can still use the pre-transformed core coordinates.
            if (!TryGetGltfInt(channelOverride, out int overrideIndex) || overrideIndex < 0)
                return validCoreChannel;
            channel = overrideIndex;
        }
        else if (!validCoreChannel)
        {
            return false;
        }

        if (!TryReadPair(extension, "offset", new Vector2d(0, 0), out var offset) ||
            !TryReadPair(extension, "scale", new Vector2d(1, 1), out var scale))
            return false;
        double rotation = 0;
        if (extension.TryGetProperty("rotation", out var angle) && !TryReadFinite(angle, out rotation))
            return false;
        if (offset != new Vector2d(0, 0) || scale != new Vector2d(1, 1) || rotation != 0)
            transform = new TextureTransform(offset, scale, Math.Cos(rotation), Math.Sin(rotation));
        return true;

        static bool TryReadPair(JsonElement extension, string name, Vector2d fallback, out Vector2d pair)
        {
            pair = fallback;
            if (!extension.TryGetProperty(name, out var value)) return true;
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2 ||
                !TryReadFinite(value[0], out double x) || !TryReadFinite(value[1], out double y))
                return false;
            pair = new Vector2d(x, y);
            return true;
        }

        static bool TryReadFinite(JsonElement token, out double result)
        {
            result = 0;
            return token.ValueKind == JsonValueKind.Number && token.TryGetDouble(out result) && double.IsFinite(result);
        }
    }

    private readonly record struct BaseColorTextureInfo(int Channel, TextureTransform? Transform, int ImageIndex);

    private readonly record struct TextureTransform(Vector2d Offset, Vector2d Scale, double Cos, double Sin)
    {
        public bool TryBakeInPlace(Vector2d[] uvs)
        {
            // The accessor returned an owned array for this primitive.
            for (int i = 0; i < uvs.Length; i++)
            {
                double u = uvs[i].X * Scale.X;
                double v = uvs[i].Y * Scale.Y;
                // Match the Khronos reference sample's rotation in this top-origin space.
                // The opposite signs in the README's GLSL example are tracked in glTF #1563.
                double x = Offset.X + (Cos * u + Sin * v);
                double y = Offset.Y + (-Sin * u + Cos * v);
                if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
                uvs[i] = new Vector2d(x, y);
            }
            return true;
        }
    }

    private static bool IsOpaque(JsonElement material) =>
        !material.TryGetProperty("alphaMode", out var alpha) ||
        (alpha.ValueKind == JsonValueKind.String && alpha.ValueEquals("OPAQUE")) ||
        MaskCutoff(material) == 0;

    private static double? MaskCutoff(JsonElement material)
    {
        try
        {
            if (!material.TryGetProperty("alphaMode", out var mode) ||
                mode.ValueKind != JsonValueKind.String || !mode.ValueEquals("MASK"))
                return null;
            return material.TryGetProperty("alphaCutoff", out var token) ? CutoffValue(token) : 0.5;
        }
        catch (InvalidOperationException)
        {
            // Unreadable optional JSON strings must not prevent geometry import.
            // The texture binder separately checks alphaMode before binding a PNG.
            return null;
        }
    }

    private static double CutoffValue(JsonElement token)
    {
        if (token.ValueKind != JsonValueKind.Number) return 0.5;
        if (token.TryGetDouble(out double value) && double.IsFinite(value) && value != 0)
            return value;

        // The raw literal is only needed for zero and out-of-range values, so ordinary cutoffs do not allocate.
        string raw = token.GetRawText();
        bool negative = raw.StartsWith('-');
        if (token.TryGetDouble(out value) && double.IsFinite(value))
        {
            // A non-zero literal can round to zero (1e-324). Only a literal zero keeps the exact zero cutoff;
            // a positive underflow stays the smallest positive cutoff, so it still discards transparent texels.
            if (value == 0 && !IsExactZero(raw)) return negative ? -double.Epsilon : double.Epsilon;
            return value;
        }
        // Positive overflow stays above 1 and discards every texel. Negative overflow keeps the default.
        return negative ? 0.5 : double.PositiveInfinity;
    }

    private static bool IsExactZero(string raw)
    {
        // Only the mantissa decides whether a literal is zero; the exponent cannot make it non-zero.
        int exponent = raw.IndexOfAny(['e', 'E']);
        var mantissa = exponent < 0 ? raw.AsSpan() : raw.AsSpan(0, exponent);
        return mantissa.IndexOfAnyExcept("0.+-") < 0;
    }

    private static bool UsesRepeat(JsonElement sampler) =>
        sampler.ValueKind == JsonValueKind.Object &&
        (!sampler.TryGetProperty("wrapS", out var wrapS) || (TryGetGltfInt(wrapS, out int s) && s == 10497)) &&
        (!sampler.TryGetProperty("wrapT", out var wrapT) || (TryGetGltfInt(wrapT, out int t) && t == 10497));

    private static bool TryGetIndex(JsonElement owner, string property, int count, out int index)
    {
        index = 0;
        return owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(property, out var token) &&
            TryGetGltfInt(token, out index) && (uint)index < count;
    }

    private static bool TryGetGltfInt(JsonElement token, out int value)
    {
        value = 0;
        if (token.ValueKind != JsonValueKind.Number) return false;
        if (token.TryGetInt32(out value)) return true;

        // glTF integers may use fractions of zero and exponent notation. Work with decimal digits
        // so fractional values cannot round into a valid integer.
        var raw = token.GetRawText().AsSpan();
        bool negative = raw[0] == '-';
        if (negative) raw = raw[1..];
        int exponentIndex = raw.IndexOfAny('e', 'E');
        var mantissa = exponentIndex < 0 ? raw : raw[..exponentIndex];
        int point = mantissa.IndexOf('.');
        int fractionalDigits = point < 0 ? 0 : mantissa.Length - point - 1;
        var digits = point < 0 ? mantissa : string.Concat(mantissa[..point], mantissa[(point + 1)..]).AsSpan();
        digits = digits.TrimStart('0');
        if (digits.IsEmpty) return true;

        int exponent = 0;
        if (exponentIndex >= 0 && !int.TryParse(raw[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out exponent))
            return false;

        long zeros = (long)exponent - fractionalDigits;
        if (zeros < 0)
        {
            if (-zeros >= digits.Length || digits[^((int)-zeros)..].IndexOfAnyExcept('0') >= 0) return false;
            digits = digits[..^((int)-zeros)];
            zeros = 0;
        }
        if (digits.Length + zeros > 10) return false;

        Span<char> integer = stackalloc char[11];
        integer[0] = '-';
        int start = negative ? 1 : 0;
        int length = start + digits.Length + (int)zeros;
        digits.CopyTo(integer[start..]);
        integer[(start + digits.Length)..length].Fill('0');
        return int.TryParse(integer[..length], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    // An unpaired surrogate escape makes a property name or a string unreadable: reading such a string throws,
    // and so can a lookup that meets such a name. The image is then unavailable instead of failing the whole load.
    private static SceneTexture? ReadEmbeddedTexture(JsonElement image, JsonElement[] views, byte[] data)
    {
        try
        {
            return ReadImageTexture(image, views, data);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static SceneTexture? ReadImageTexture(JsonElement image, JsonElement[] views, byte[] data)
    {
        if (image.ValueKind != JsonValueKind.Object) return null;
        if (image.TryGetProperty("uri", out var uri))
            return uri.ValueKind == JsonValueKind.String && !image.TryGetProperty("bufferView", out _)
                ? ReadDataUriTexture(image, uri.GetString()!) : null;

        if (!TryGetIndex(image, "bufferView", views.Length, out int viewIndex) ||
            !image.TryGetProperty("mimeType", out var mime) || mime.ValueKind != JsonValueKind.String ||
            mime.GetString() is not ("image/png" or "image/jpeg"))
            return null;

        var view = views[viewIndex];
        int offset = 0;
        if (view.ValueKind != JsonValueKind.Object ||
            !view.TryGetProperty("buffer", out var buffer) || !TryGetGltfInt(buffer, out int bufferIndex) || bufferIndex != 0 ||
            (view.TryGetProperty("byteOffset", out var start) && !TryGetGltfInt(start, out offset)) ||
            !view.TryGetProperty("byteLength", out var size) || !TryGetGltfInt(size, out int length) ||
            offset < 0 || length <= 0 || (long)offset + length > data.Length)
            return null;

        return new SceneTexture { MimeType = mime.GetString()!, Data = data.AsSpan(offset, length).ToArray() };
    }

    private static SceneTexture? ReadDataUriTexture(JsonElement image, string uri)
    {
        // GLB images may also be embedded in the JSON. Never resolve an external URI.
        const string scheme = "data:";
        if (!uri.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return null;
        // Only raw delimiters structure the URI; escaped ones belong to the component values.
        ReadOnlySpan<char> resource = uri.AsSpan(scheme.Length);
        int fragment = resource.IndexOf('#');
        if (fragment >= 0) resource = resource[..fragment];
        int comma = resource.IndexOf(',');
        if (comma < 0) return null;

        // RFC 2397 header: media type, optional name=value parameters, then a standalone base64 flag last.
        string[] header = resource[..comma].ToString().Split(';');
        if (header.Length < 2 || !header[^1].Equals("base64", StringComparison.OrdinalIgnoreCase)) return null;
        for (int i = 1; i < header.Length - 1; i++)
        {
            // Each parameter needs a non-empty name and value before the flag.
            int equals = header[i].IndexOf('=');
            if (equals <= 0 || equals == header[i].Length - 1) return null;
        }

        int slash = header[0].IndexOf('/');
        if (slash < 0 || !Uri.UnescapeDataString(header[0][..slash]).Equals("image", StringComparison.OrdinalIgnoreCase))
            return null;
        string subtype = Uri.UnescapeDataString(header[0][(slash + 1)..]).ToLowerInvariant();
        if (subtype is not ("png" or "jpeg")) return null;
        string mime = "image/" + subtype;

        if (image.TryGetProperty("mimeType", out var declaredMime) &&
            (declaredMime.ValueKind != JsonValueKind.String || declaredMime.GetString() != mime))
            return null;

        ReadOnlySpan<char> encoded = resource[(comma + 1)..];
        // Some producers percent-escape the base64 padding or reserved characters.
        if (encoded.Contains('%')) encoded = Uri.UnescapeDataString(encoded.ToString());
        if (encoded.Length == 0 || encoded.Length % 4 != 0) return null;
        int padding = encoded[^1] == '=' ? encoded[^2] == '=' ? 2 : 1 : 0;
        int length = encoded.Length / 4 * 3 - padding;
        if (length <= 0) return null;
        var bytes = new byte[length];
        if (!Convert.TryFromBase64Chars(encoded, bytes, out int written) || written != length) return null;
        // The label must describe the bytes; otherwise the texture would be written with the wrong media type.
        if (!HasImageSignature(bytes, mime)) return null;
        return new SceneTexture { MimeType = mime, Data = bytes };
    }

    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    private static bool HasImageSignature(byte[] data, string mime) =>
        mime == "image/png"
            ? data.AsSpan().StartsWith(PngSignature)
            : data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    private static List<int> ReadIndicesAccessor(int index, JsonElement[] accessors, JsonElement[] views, byte[] data,
        int mode)
    {
        var accessor = GetAccessor(accessors, index, "SCALAR");
        int size = ReadGltfInt(accessor.GetProperty("componentType"), "componentType") switch
        {
            5121 => 1,
            5123 => 2,
            5125 => 4,
            _ => throw new NotSupportedException("GLB indices must use an unsigned integer format."),
        };
        bool hasSparse = accessor.TryGetProperty("sparse", out var sparse);
        bool hasBase = accessor.TryGetProperty("bufferView", out _);
        int count = ReadGltfInt(accessor.GetProperty("count"), "count");
        if (count <= 0 || count > Array.MaxLength)
            throw new InvalidDataException("GLB index count is outside the supported range.");
        var (offset, _, stride) = hasBase ? GetRange(accessor, views, data.Length, size) : default;
        var replacements = hasSparse ? SparseReplacements(sparse, views, data, count, size) : null;
        // Unlike a dense accessor, implicit zeros are not bounded by a buffer range.
        if (!hasBase) CheckImplicitIndexBudget(mode, count);

        var indices = new List<int>(count);
        if (replacements is null)
        {
            for (int i = 0; i < count; i++, offset += stride)
                indices.Add(hasBase ? ReadIndex(data.AsSpan(offset, size)) : 0);
            return indices;
        }

        // Decode the merged stream so only the final value at each slot is interpreted as an index.
        using var replacement = replacements.GetEnumerator();
        bool hasReplacement = replacement.MoveNext();
        for (int i = 0; i < count; i++, offset += stride)
        {
            if (hasReplacement && replacement.Current.Vertex == i)
            {
                indices.Add(ReadIndex(data.AsSpan(replacement.Current.ValueOffset, size)));
                hasReplacement = replacement.MoveNext();
            }
            else
            {
                indices.Add(hasBase ? ReadIndex(data.AsSpan(offset, size)) : 0);
            }
        }
        return indices;

        static int ReadIndex(ReadOnlySpan<byte> bytes)
        {
            (uint value, uint reserved) = bytes.Length switch
            {
                1 => (bytes[0], byte.MaxValue),
                2 => (BinaryPrimitives.ReadUInt16LittleEndian(bytes), ushort.MaxValue),
                _ => (BinaryPrimitives.ReadUInt32LittleEndian(bytes), uint.MaxValue),
            };
            if (value == reserved) throw new InvalidDataException("A GLB index uses a reserved maximum value.");
            if (value > int.MaxValue) throw new InvalidDataException("A GLB index exceeds the supported range.");
            return (int)value;
        }
    }

    private static IEnumerable<(int Vertex, int ValueOffset)> SparseReplacements(JsonElement sparse,
        JsonElement[] views, byte[] data, int count, int elementSize)
    {
        int n = ReadGltfInt(sparse.GetProperty("count"), "sparse.count");
        if (n <= 0 || n > count)
            throw new InvalidDataException("GLB sparse accessor count is outside its accessor.");

        var indices = sparse.GetProperty("indices");
        var values = sparse.GetProperty("values");
        int indexSize = ReadGltfInt(indices.GetProperty("componentType"), "sparse.indices.componentType") switch
        {
            5121 => 1,
            5123 => 2,
            5125 => 4,
            _ => throw new InvalidDataException("GLB sparse accessor indices must be unsigned integers."),
        };
        int indicesOffset = GetRange(indices, views, data.Length, indexSize, n).Offset;
        int valuesOffset = GetRange(values, views, data.Length, elementSize, n).Offset;
        return ReadReplacements(indicesOffset, valuesOffset);

        IEnumerable<(int Vertex, int ValueOffset)> ReadReplacements(int indexOffset, int valueOffset)
        {
            int previous = -1;
            for (int i = 0; i < n; i++, indexOffset += indexSize, valueOffset += elementSize)
            {
                var bytes = data.AsSpan(indexOffset, indexSize);
                uint vertex = indexSize switch
                {
                    1 => bytes[0],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
                };
                if (vertex >= (uint)count || (int)vertex <= previous)
                    throw new InvalidDataException("GLB sparse accessor indices must increase within the accessor.");
                yield return ((int)vertex, valueOffset);
                previous = (int)vertex;
            }
        }
    }

    private static JsonElement GetAccessor(JsonElement[] accessors, int index, string shape)
    {
        if ((uint)index >= accessors.Length) throw new InvalidDataException("A GLB accessor is missing.");
        var accessor = accessors[index];
        if (accessor.GetProperty("type").GetString() != shape)
            throw new NotSupportedException($"Expected a GLB accessor of type {shape}.");
        return accessor;
    }

    private static int ReadGltfInt(JsonElement token, string property)
    {
        if (TryGetGltfInt(token, out int value)) return value;
        throw new InvalidDataException($"GLB {property} must be a 32-bit integer.");
    }

    private static (int Offset, int Count, int Stride) GetRange(JsonElement accessor, JsonElement[] views, int length, int size,
        int? sparseCount = null)
    {
        int viewIndex = ReadGltfInt(accessor.GetProperty("bufferView"), "bufferView");
        if ((uint)viewIndex >= views.Length) throw new InvalidDataException("A GLB buffer view is missing.");
        var view = views[viewIndex];
        if (ReadGltfInt(view.GetProperty("buffer"), "buffer") != 0)
            throw new NotSupportedException("GLB accessors must reference the embedded buffer.");

        int start = view.TryGetProperty("byteOffset", out var viewOffset) ? ReadGltfInt(viewOffset, "bufferView.byteOffset") : 0;
        int viewLength = ReadGltfInt(view.GetProperty("byteLength"), "bufferView.byteLength");
        int offset = accessor.TryGetProperty("byteOffset", out var accessorOffset) ? ReadGltfInt(accessorOffset, "byteOffset") : 0;
        int count = sparseCount ?? ReadGltfInt(accessor.GetProperty("count"), "count");
        bool hasStride = view.TryGetProperty("byteStride", out var viewStride);
        if (sparseCount.HasValue && (hasStride || view.TryGetProperty("target", out _)))
            throw new InvalidDataException("GLB sparse accessor views must be tightly packed and have no buffer target.");
        int stride = hasStride ? ReadGltfInt(viewStride, "bufferView.byteStride") : size;
        if (start < 0 || viewLength < 0 || (long)start + viewLength > length || offset < 0 || count < 0 || stride < size
            || offset + (count == 0 ? 0L : (long)(count - 1) * stride + size) > viewLength)
        {
            throw new InvalidDataException("A GLB accessor is outside its buffer view.");
        }
        return (start + offset, count, stride);
    }
}
