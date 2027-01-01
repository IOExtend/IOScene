using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IOScene.Formats;

/// <summary>Writes a self-contained glTF 2.0 binary scene.</summary>
public static class GlbSceneWriter
{
    /// <summary>Writes the scene to a file, replacing it after the full export has succeeded.</summary>
    /// <param name="scene">The scene to export.</param>
    /// <param name="path">Path to the GLB file.</param>
    public static void Save(SceneDocument scene, string path)
    {
        ArgumentNullException.ThrowIfNull(scene);
        SceneFormatFile.Replace(path, "glb", file => Write(scene, file));
    }

    /// <summary>Writes the scene to an open stream. The stream remains open.</summary>
    /// <param name="scene">The scene to export, in metres with Z up.</param>
    /// <param name="output">Writable output stream.</param>
    /// <exception cref="InvalidDataException">The scene is invalid or has data that cannot be represented in GLB.</exception>
    public static void Write(SceneDocument scene, Stream output)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(output);
        if (scene.Validate().FirstOrDefault(issue => issue.Severity == SceneSeverity.Error) is { } failure)
            throw new InvalidDataException($"Invalid scene ({failure.Code}): {failure.Message}");

        string spoolPath = Path.Combine(Path.GetTempPath(), $"ioscene-{Guid.NewGuid():N}.tmp");
        using var binary = new FileStream(spoolPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            bufferSize: 65536, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        using var writer = new BinaryWriter(binary);
        var manifest = new Payload(scene, writer).Build();
        using var json = new MemoryStream();
        using (var jsonWriter = new Utf8JsonWriter(json))
            manifest.WriteTo(jsonWriter);

        uint jsonPadding = (uint)((4 - json.Length % 4) % 4);
        long binLength = binary.Length;
        long length = 12 + 8 + json.Length + jsonPadding + (binLength == 0 ? 0 : 8 + binLength);
        if (length > uint.MaxValue)
            throw new InvalidDataException("The scene exceeds the size limit of a GLB container.");

        using var glb = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        glb.Write(0x46546C67u);
        glb.Write(2u);
        glb.Write((uint)length);
        glb.Write((uint)json.Length + jsonPadding);
        glb.Write(0x4E4F534Au);
        json.Position = 0;
        json.CopyTo(output);
        for (int i = 0; i < jsonPadding; i++) glb.Write((byte)' ');
        if (binLength == 0) return;
        glb.Write((uint)binLength);
        glb.Write(0x004E4942u);
        binary.Position = 0;
        binary.CopyTo(output);
    }

    private sealed class Payload(SceneDocument scene, BinaryWriter binary)
    {
        private readonly JsonArray _nodes = new();
        private readonly JsonArray _meshes = new();
        private readonly JsonArray _materials = new();
        private readonly JsonArray _accessors = new();
        private readonly JsonArray _views = new();
        private readonly JsonArray _images = new();
        private readonly JsonArray _textures = new();

        private readonly Dictionary<int, SceneGeometry> _geometryById = scene.Geometries.ToDictionary(item => item.Id);
        private readonly Dictionary<int, SceneMaterial> _materialById = scene.Materials.ToDictionary(item => item.Id);
        private readonly Dictionary<int, SceneTexture> _textureById = scene.Textures.ToDictionary(item => item.Id);
        private readonly Dictionary<long, int> _elementNodes = new();
        private readonly Dictionary<int, GeometryBuffer> _geometryBuffers = new();
        private readonly Dictionary<(int GeometryId, double ScaleX, double ScaleY), int> _uvBuffers = new();
        private readonly Dictionary<(int? MaterialId, RgbaColor? Color), int> _materialIndices = new();
        private readonly Dictionary<int, (int Index, bool MayHaveTransparency)> _textureEntries = new();
        private readonly Dictionary<(int GeometryId, int? Material), int> _meshIndices = new();
        private readonly Dictionary<int, bool> _lineUvsFitFloat = new();

        private const int UsesX = 1, UsesY = 2, UsesZ = 4;

        public JsonObject Build()
        {
            // This rotation maps Z up to Y up and keeps the coordinate system right-handed.
            _nodes.Add(new JsonObject { ["matrix"] = Matrix(new(Vector3d.UnitX, -Vector3d.UnitZ, Vector3d.UnitY, Vector3d.Zero)) });
            foreach (var element in scene.Elements)
            {
                _elementNodes.Add(element.Id, _nodes.Count);
                var node = new JsonObject { ["name"] = element.Name };
                if (element.SourceId is not null || element.IfcGuid is not null)
                {
                    var extras = new JsonObject();
                    if (element.SourceId is not null) extras["sourceId"] = element.SourceId;
                    if (element.IfcGuid is not null) extras["ifcGuid"] = element.IfcGuid;
                    node["extras"] = extras;
                }
                _nodes.Add(node);
            }
            foreach (var element in scene.Elements)
                AddChild(element.ParentId is { } parentId ? _elementNodes[parentId] : 0, _elementNodes[element.Id]);

            foreach (var instance in scene.Instances)
            {
                var geometry = _geometryById[instance.GeometryId];
                if (geometry.Vertices.Count == 0) continue;
                var mesh = GetMesh(geometry, instance);
                var node = new JsonObject { ["mesh"] = mesh };
                if (instance.Transform is { } transform && transform != Transform3d.Identity)
                    node["matrix"] = Matrix(transform, _geometryBuffers[geometry.Id].MaxAbsPosition);
                if (instance.Name is not null) node["name"] = instance.Name;
                AddChild(_elementNodes[instance.ElementId], _nodes.Count);
                _nodes.Add(node);
            }

            var manifest = new JsonObject
            {
                ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "IOScene.Formats" },
                ["scene"] = 0,
                ["scenes"] = new JsonArray(new JsonObject { ["name"] = scene.Title, ["nodes"] = new JsonArray(0) }),
                ["nodes"] = _nodes,
            };
            if (_meshes.Count > 0) manifest["meshes"] = _meshes;
            if (_materials.Count > 0) manifest["materials"] = _materials;
            if (_images.Count > 0)
            {
                manifest["images"] = _images;
                manifest["textures"] = _textures;
            }
            if (_accessors.Count > 0) manifest["accessors"] = _accessors;
            if (_views.Count > 0)
            {
                manifest["bufferViews"] = _views;
                manifest["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = binary.BaseStream.Length });
            }
            return manifest;
        }

        private void AddChild(int parent, int child)
        {
            var node = _nodes[parent]!.AsObject();
            if (node["children"] is not JsonArray children)
                node["children"] = children = new JsonArray();
            children.Add(child);
        }

        private int GetMesh(SceneGeometry geometry, SceneInstance instance)
        {
            SceneMaterial? material = instance.MaterialId is { } id ? _materialById[id] : null;
            SceneTexture? texture = material?.TextureId is { } textureId ? _textureById[textureId] : null;
            int? materialIndex = GetMaterial(instance, material, texture, geometry.Topology);
            if (_meshIndices.TryGetValue((geometry.Id, materialIndex), out int mesh)) return mesh;

            if (!_geometryBuffers.TryGetValue(geometry.Id, out var buffer))
            {
                buffer = AddGeometry(geometry);
                _geometryBuffers.Add(geometry.Id, buffer);
            }
            var attributes = new JsonObject { ["POSITION"] = buffer.Position };
            if (buffer.Normal is { } normal) attributes["NORMAL"] = normal;
            if (geometry.UVs is not null)
            {
                // An untextured line may import texture coordinates that no float32 accessor can hold.
                // The channel is decorative without a texture, so omit it instead of failing an
                // export that succeeded before the OBJ import retained line UVs. The scan result is
                // cached per geometry so multiple untextured material variants do not rescan the vertices.
                bool writeUvs;
                if (texture is not null || geometry.Topology != SceneTopology.Lines)
                {
                    writeUvs = true;
                }
                else
                {
                    if (!_lineUvsFitFloat.TryGetValue(geometry.Id, out bool fits))
                    {
                        fits = FitsFloat(geometry.UVs);
                        _lineUvsFitFloat.Add(geometry.Id, fits);
                    }
                    writeUvs = fits;
                }
                if (writeUvs)
                    attributes["TEXCOORD_0"] = GetUvs(geometry, texture?.ScaleX ?? 1, texture?.ScaleY ?? 1);
            }
            else if (texture is not null) throw new InvalidDataException($"Geometry {geometry.Id} has a texture without UVs.");
            var primitive = new JsonObject
            {
                ["attributes"] = attributes,
                ["mode"] = geometry.Topology switch
                {
                    SceneTopology.Points => 0,
                    SceneTopology.Lines => 1,
                    SceneTopology.Triangles => 4,
                    _ => throw new InvalidDataException($"Geometry {geometry.Id} has an unsupported topology."),
                },
            };
            if (buffer.Indices is { } indices) primitive["indices"] = indices;
            if (materialIndex is { } index) primitive["material"] = index;
            mesh = _meshes.Count;
            _meshIndices.Add((geometry.Id, materialIndex), mesh);
            _meshes.Add(new JsonObject { ["primitives"] = new JsonArray(primitive) });
            return mesh;
        }

        private GeometryBuffer AddGeometry(SceneGeometry geometry)
        {
            long start = binary.BaseStream.Position;
            var bounds = BoundingBox3d.Empty;
            foreach (var vertex in geometry.Vertices)
            {
                Vector3d point = new(Float(vertex.X), Float(vertex.Y), Float(vertex.Z));
                WriteVector(point);
                bounds = bounds.Encapsulate(point);
            }
            int position = Accessor(start, geometry.Vertices.Count, "VEC3", 5126, 34962);
            var accessor = _accessors[position]!.AsObject();
            accessor["min"] = Numbers(bounds.Min.X, bounds.Min.Y, bounds.Min.Z);
            accessor["max"] = Numbers(bounds.Max.X, bounds.Max.Y, bounds.Max.Z);

            int? normal = null;
            if (geometry.Normals is { } normals && HasRenderableNormals(normals, geometry.Indices))
            {
                start = binary.BaseStream.Position;
                foreach (var value in normals) WriteVector(UnitNormal(value));
                normal = Accessor(start, normals.Count, "VEC3", 5126, 34962);
            }
            int? indices = null;
            if (geometry.Indices.Count != 0)
            {
                start = binary.BaseStream.Position;
                // glTF reserves each component type's maximum value for primitive restart.
                int component;
                if (geometry.Vertices.Count <= byte.MaxValue || geometry.Indices.All(index => index < byte.MaxValue))
                {
                    component = 5121;
                    foreach (var index in geometry.Indices) binary.Write((byte)index);
                }
                else if (geometry.Vertices.Count <= ushort.MaxValue || geometry.Indices.All(index => index < ushort.MaxValue))
                {
                    component = 5123;
                    foreach (var index in geometry.Indices) binary.Write((ushort)index);
                }
                else
                {
                    component = 5125;
                    foreach (var index in geometry.Indices) binary.Write((uint)index);
                }
                indices = Accessor(start, geometry.Indices.Count, "SCALAR", component, 34963);
                // Exclude padding from the index view and align the next buffer view and BIN chunk.
                while (binary.BaseStream.Position % 4 != 0) binary.Write((byte)0);
            }
            // Use the bounds of the written positions, so instances do not have to scan shared geometry again.
            var maxAbsPosition = new Vector3d(Math.Max(-bounds.Min.X, bounds.Max.X),
                Math.Max(-bounds.Min.Y, bounds.Max.Y), Math.Max(-bounds.Min.Z, bounds.Max.Z));
            return new(position, normal, indices, maxAbsPosition);
        }

        private static bool HasRenderableNormals(IReadOnlyList<Vector3d> normals, IReadOnlyList<int> indices)
        {
            // Both lists are enumerated, never indexed: an arbitrary IReadOnlyList may index in linear time.
            Span<int> smallIndices = stackalloc int[32];
            int smallCount = 0;
            BitArray? referenced = null;
            int position = 0;
            foreach (var value in normals)
            {
                if (value == Vector3d.Zero)
                {
                    if (referenced is not null)
                    {
                        if (referenced[position]) return false;
                    }
                    else if (smallCount != 0)
                    {
                        if (smallIndices[..smallCount].Contains(position)) return false;
                    }
                    else
                    {
                        // Non-indexed geometry draws every vertex. If the first zero normal is drawn,
                        // the channel is omitted without marking vertices or reading further.
                        if (indices.Count == 0 || indices.Contains(position)) return false;
                        // Keep short lists on the stack rather than allocating by vertex count.
                        if (indices.Count <= smallIndices.Length)
                        {
                            foreach (int index in indices) smallIndices[smallCount++] = index;
                        }
                        else
                        {
                            referenced = new BitArray(normals.Count);
                            foreach (int index in indices) referenced[index] = true;
                        }
                    }
                }
                position++;
            }
            return true;
        }

        private static Vector3d UnitNormal(Vector3d normal)
        {
            double length = normal.Length;
            if (length > 1e-12 && double.IsFinite(length))
                return normal / length;

            // The scene already validates finite components; recover the direction of nonzero vectors
            // whose squared length overflowed or is too small for the ordinary normalization path.
            double scale = Math.Max(Math.Abs(normal.X), Math.Max(Math.Abs(normal.Y), Math.Abs(normal.Z)));
            // A zero normal can reach here only for an unreferenced vertex. glTF requires
            // unit normals throughout the accessor, even for vertices that are never drawn.
            return scale == 0 ? Vector3d.UnitZ : (normal / scale).Normalized();
        }

        // Both components written to the UV accessor must survive narrowing to float32.
        private static bool FitsFloat(IReadOnlyList<Vector2d> uvs)
        {
            foreach (var uv in uvs)
                if (!float.IsFinite((float)uv.X) || !float.IsFinite((float)(1 - uv.Y)))
                    return false;
            return true;
        }

        private int GetUvs(SceneGeometry geometry, double scaleX, double scaleY)
        {
            var key = (geometry.Id, scaleX, scaleY);
            if (_uvBuffers.TryGetValue(key, out int index)) return index;
            long start = binary.BaseStream.Position;
            foreach (var uv in geometry.UVs!)
            {
                binary.Write(Float(uv.X / scaleX));
                binary.Write(Float(1 - uv.Y / scaleY));
            }
            index = Accessor(start, geometry.UVs!.Count, "VEC2", 5126, 34962);
            _uvBuffers.Add(key, index);
            return index;
        }

        private int? GetMaterial(SceneInstance instance, SceneMaterial? material, SceneTexture? texture, SceneTopology topology)
        {
            bool defaultAppearance = material is null && instance.Color is null;
            if (defaultAppearance && topology != SceneTopology.Triangles) return null;
            var key = (instance.MaterialId, instance.Color);
            if (_materialIndices.TryGetValue(key, out int index)) return index;
            if (defaultAppearance)
            {
                // A missing glTF material culls back faces. Match authored surface materials
                // while retaining the implicit glTF colour, opacity and PBR defaults.
                index = _materials.Count;
                _materialIndices.Add(key, index);
                _materials.Add(new JsonObject { ["doubleSided"] = true });
                return index;
            }

            RgbaColor color = instance.Color ?? material!.Color;
            double roughness = material?.Roughness ?? 0.5;
            double metalness = material?.Metalness ?? 0.1;
            if (roughness is < 0 or > 1 || metalness is < 0 or > 1)
                throw new InvalidDataException("GLB material roughness and metalness must be between 0 and 1.");

            var pbr = new JsonObject
            {
                ["baseColorFactor"] = Numbers(Linear(color.Rf), Linear(color.Gf), Linear(color.Bf), color.Af),
                ["roughnessFactor"] = roughness,
                ["metallicFactor"] = metalness,
            };
            bool blend = color.A != byte.MaxValue;
            if (texture is not null)
            {
                var (textureIndex, mayHaveTransparency) = GetTexture(texture);
                pbr["baseColorTexture"] = new JsonObject { ["index"] = textureIndex };
                blend |= mayHaveTransparency;
            }

            var item = new JsonObject { ["pbrMetallicRoughness"] = pbr, ["doubleSided"] = true };
            if (material is not null) item["name"] = material.Name;
            if (blend) item["alphaMode"] = "BLEND";
            index = _materials.Count;
            _materialIndices.Add(key, index);
            _materials.Add(item);
            return index;
        }

        private (int Index, bool MayHaveTransparency) GetTexture(SceneTexture texture)
        {
            if (_textureEntries.TryGetValue(texture.Id, out var entry)) return entry;
            if (texture.MimeType is not ("image/png" or "image/jpeg") || texture.Data.Length == 0)
                throw new InvalidDataException($"Texture {texture.Id} must contain an embedded PNG or JPEG.");
            if (!double.IsFinite(texture.ScaleX) || !double.IsFinite(texture.ScaleY) || texture.ScaleX <= 0 || texture.ScaleY <= 0)
                throw new InvalidDataException($"Texture {texture.Id} must have positive repeat scales.");

            long start = binary.BaseStream.Position;
            binary.Write(texture.Data);
            int view = View(start);
            while (binary.BaseStream.Position % 4 != 0) binary.Write((byte)0);
            int image = _images.Count;
            _images.Add(new JsonObject { ["mimeType"] = texture.MimeType, ["bufferView"] = view });
            entry = (_textures.Count, texture.MimeType == "image/png" && !PngOpacity.IsOpaque(texture.Data));
            _textures.Add(new JsonObject { ["source"] = image });
            _textureEntries.Add(texture.Id, entry);
            return entry;
        }

        private int Accessor(long start, int count, string shape, int component, int target)
        {
            int index = _accessors.Count;
            _accessors.Add(new JsonObject
            {
                ["bufferView"] = View(start, target),
                ["type"] = shape,
                ["componentType"] = component,
                ["count"] = count,
            });
            return index;
        }

        private int View(long start, int? target = null)
        {
            int index = _views.Count;
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = binary.BaseStream.Position - start };
            if (target is { } value) view["target"] = value;
            _views.Add(view);
            return index;
        }

        private void WriteVector(Vector3d vector)
        {
            binary.Write(Float(vector.X));
            binary.Write(Float(vector.Y));
            binary.Write(Float(vector.Z));
        }

        private static JsonArray Matrix(Transform3d transform, Vector3d maxAbsPosition = default)
        {
            var (x, y, z, t) = transform;
            // Check the supplied values before any correction so that a correction cannot change the outcome.
            CheckFloatRange(x);
            CheckFloatRange(y);
            CheckFloatRange(z);
            CheckFloatRange(t);
            if (!Orthogonal(x, y) || !Orthogonal(y, z) || !Orthogonal(z, x))
                throw new InvalidDataException("GLB cannot store a sheared instance transform.");
            // An axis whose components all narrow to zero as floats is written as a zero scale, as before.
            x = NarrowedToZero(x);
            y = NarrowedToZero(y);
            z = NarrowedToZero(z);
            // Remove tolerated shear, letting unused columns take the correction before moving vertices.
            int usedAxes = (maxAbsPosition.X != 0 ? UsesX : 0)
                         | (maxAbsPosition.Y != 0 ? UsesY : 0)
                         | (maxAbsPosition.Z != 0 ? UsesZ : 0);
            var (px, py, pz) = usedAxes switch
            {
                UsesY => OrthogonalizeInOrder(x, y, z, 1, 0, 2),
                UsesZ => OrthogonalizeInOrder(x, y, z, 2, 0, 1),
                UsesX | UsesZ => OrthogonalizeInOrder(x, y, z, 0, 2, 1),
                UsesY | UsesZ => OrthogonalizeInOrder(x, y, z, 1, 2, 0),
                _ => Orthogonalize(x, y, z),
            };
            // The correction can push an axis at the float limit past it; then correct the other axes instead.
            if (!FitsFloat(px) || !FitsFloat(py) || !FitsFloat(pz))
                (px, py, pz) = FitBasisToFloat(x, y, z, maxAbsPosition);
            // Node matrices are JSON numbers, not binary FLOAT accessors.
            // Keep the existing finite float range, but do not discard placement precision.
            return Numbers(MatrixComponent(px.X), MatrixComponent(px.Y), MatrixComponent(px.Z), 0,
                MatrixComponent(py.X), MatrixComponent(py.Y), MatrixComponent(py.Z), 0,
                MatrixComponent(pz.X), MatrixComponent(pz.Y), MatrixComponent(pz.Z), 0,
                MatrixComponent(t.X), MatrixComponent(t.Y), MatrixComponent(t.Z), 1);
        }

        // Gram-Schmidt: the first column stays fixed; the others lose components along earlier columns.
        private static (Vector3d X, Vector3d Y, Vector3d Z) Orthogonalize(Vector3d x, Vector3d y, Vector3d z)
        {
            var ux = Unit(x);
            y = Remove(y, ux);
            var uy = Unit(y);
            z = Remove(Remove(z, ux), uy);
            return (x, y, z);
        }

        private static (Vector3d X, Vector3d Y, Vector3d Z) OrthogonalizeInOrder(
            Vector3d x, Vector3d y, Vector3d z, int first, int second, int third)
        {
            Span<Vector3d> axes = stackalloc Vector3d[] { x, y, z };
            (axes[first], axes[second], axes[third]) = Orthogonalize(axes[first], axes[second], axes[third]);
            return (axes[0], axes[1], axes[2]);
        }

        private static (Vector3d X, Vector3d Y, Vector3d Z) FitBasisToFloat(
            Vector3d x, Vector3d y, Vector3d z, Vector3d maxAbsPosition)
        {
            Vector3d[] axes = [x, y, z];
            // Try anchoring the axis nearest the limit first, as smaller axes usually have room to move.
            int[] order = [.. Enumerable.Range(0, 3).OrderByDescending(i => MaxComponent(axes[i]))];
            var largestFirst = OrthogonalizeInOrder(x, y, z, order[0], order[1], order[2]);
            if (FitsBasis(largestFirst)) return largestFirst;

            // Restart from the original columns for each order before changing any scale to fit.
            var best = largestFirst;
            double bestError = double.PositiveInfinity;
            for (int first = 0; first < 3; first++)
            {
                for (int second = 0; second < 3; second++)
                {
                    if (first == second || (first == order[0] && second == order[1])) continue;
                    var basis = OrthogonalizeInOrder(x, y, z, first, second, 3 - first - second);
                    if (!FitsBasis(basis)) continue;
                    // Bound the displacement of any written vertex, not just the change to the basis.
                    double error = MaxComponent(basis.X - x) * maxAbsPosition.X
                                 + MaxComponent(basis.Y - y) * maxAbsPosition.Y
                                 + MaxComponent(basis.Z - z) * maxAbsPosition.Z;
                    if (error >= bestError) continue;
                    best = basis;
                    bestError = error;
                }
            }

            return (FitToFloat(best.X), FitToFloat(best.Y), FitToFloat(best.Z));
        }

        private static bool FitsBasis((Vector3d X, Vector3d Y, Vector3d Z) basis) =>
            FitsFloat(basis.X) && FitsFloat(basis.Y) && FitsFloat(basis.Z);

        // With two axes at the float limit no order may fit. Shortening a whole axis keeps it orthogonal,
        // and here changes its length by less than float precision.
        private static Vector3d FitToFloat(Vector3d v) =>
            FitsFloat(v) ? v : v * (float.MaxValue / MaxComponent(v));

        // Relative tolerance (about eight double-precision epsilons) below which a pair counts as orthogonal.
        private const double PrecisionTolerance = 1.8e-15;

        private static double MaxComponent(Vector3d v) =>
            Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));

        // Length computed on a scaled vector so that tiny or large axes do not underflow or overflow when squared.
        private static double Norm(Vector3d v)
        {
            double m = MaxComponent(v);
            if (m == 0) return 0;
            var s = v / m;
            return m * Math.Sqrt(s.X * s.X + s.Y * s.Y + s.Z * s.Z);
        }

        private static Vector3d Unit(Vector3d v)
        {
            double length = Norm(v);
            return length == 0 ? Vector3d.Zero : v / length;
        }

        // Leave v unchanged when it is already orthogonal to the axis to double precision,
        // so rounding in the normalized axis cannot perturb an exactly orthogonal basis.
        private static Vector3d Remove(Vector3d v, Vector3d unitAxis)
        {
            double length = Norm(v);
            if (unitAxis == Vector3d.Zero || length == 0) return v;
            if (Math.Abs(Vector3d.Dot(v / length, unitAxis)) <= PrecisionTolerance) return v;
            return v - unitAxis * Vector3d.Dot(v, unitAxis);
        }

        private static bool Orthogonal(Vector3d a, Vector3d b)
        {
            // Keep the legacy input gate, including rounding when a squared length is subnormal.
            double al = a.Length, bl = b.Length;
            return al == 0 || bl == 0 || Math.Abs(Vector3d.Dot(a / al, b / bl)) <= 1e-8;
        }

        private static Vector3d NarrowedToZero(Vector3d v) =>
            v != Vector3d.Zero && (float)v.X == 0 && (float)v.Y == 0 && (float)v.Z == 0 ? Vector3d.Zero : v;

        private static void CheckFloatRange(Vector3d v)
        {
            _ = Float(v.X);
            _ = Float(v.Y);
            _ = Float(v.Z);
        }

        private static bool FitsFloat(Vector3d v) =>
            float.IsFinite((float)v.X) && float.IsFinite((float)v.Y) && float.IsFinite((float)v.Z);

        private static double MatrixComponent(double value)
        {
            _ = Float(value);
            return value;
        }

        private static float Float(double value)
        {
            float result = (float)value;
            if (!float.IsFinite(result))
                throw new InvalidDataException("GLB coordinates must be representable as finite 32-bit floats.");
            return result;
        }

        private static double Linear(double encoded) => encoded <= 0.04045
            ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);

        private static JsonArray Numbers(params double[] values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

        private readonly record struct GeometryBuffer(int Position, int? Normal, int? Indices, Vector3d MaxAbsPosition);
    }
}
