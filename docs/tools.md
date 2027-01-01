# Optional IOScene tools

`IOScene` defines the scene data and stores coordination results. `IOCoord` computes those results and consumes
the public IOScene 0.1 API. `IOScene.Formats` uses the same API for GLB and OBJ. The three projects share this
repository and can be installed separately. Both tools depend on IOScene, and IOScene has no dependencies.

The [tools preview release](https://github.com/IOExtend/IOScene/releases/tag/tools-v0.1.0-preview.4) includes both
packages. Install the tool your project uses:

```sh
dotnet add package IOCoord --version 0.1.0-preview.4
dotnet add package IOScene.Formats --version 0.1.0-preview.4
```

## GLB and OBJ

```csharp
using IOScene;
using IOScene.Formats;

var scene = SceneJson.Load("model.scene.json");
GlbSceneWriter.Save(scene, "model.glb");
ObjSceneWriter.Save(scene, "model.obj");
```

`GlbSceneReader.Load` reads embedded float32 positions and normals, unsigned indices, base material colours and
the roughness and metallic factors, clamped to 0 to 1. The stream overload also reads forward-only streams,
such as compressed archive entries, starting at the current position. It leaves the stream open after the
complete declared GLB container, ignoring unknown trailing extension chunks. For a declared glTF material, each omitted factor defaults
to 1, even when the entire metallic-roughness block is absent.
It also imports the `TEXCOORD_0` set (float32 or normalized unsigned 8- and 16-bit components), including
sparse replacements over a dense base or implicit zeros. It converts the vertical origin to IOScene's bottom origin.
Positions and normals also support sparse replacements over a dense base or implicit zeros. An implicit
position or normal accessor can expand to at most 256 MiB of scene vectors. Unsigned primitive indices likewise
support sparse replacements over dense data or implicit zeros. For indices with an implicit base, the decoded list
and the explicit indices generated for loops, strips or fans share a 256 MiB limit. A JSON-only GLB
with no buffers can use implicit-zero positions and indices without a binary chunk.
Base-color textures are imported from embedded PNG or JPEG buffer views or base64 image data URIs when the primitive has the supported UV set referenced by the texture
and the sampler repeats on both axes. Materials referencing the same image share a scene texture when the imported bytes match.
The base colour defaults to opaque white when the material has no base colour factor or the primitive specifies no material.
A primitive with no material reference shares a scene material with the glTF default roughness and metallic factors (1 each).
For opaque materials, the reader makes the tint and PNG pixels fully opaque. Materials using blending keep the
original PNG bytes. If an opaque PNG cannot be processed, including images whose alpha processing would exceed
256 MiB of pixel data, the material retains its colour without the texture. For an untextured constant tint, MASK
compares the factor to alphaCutoff (default 0.5) before quantization, storing fully opaque or transparent colour.
A textured MASK is fully transparent when the factor alone falls below the cutoff, and fully opaque
at cutoff zero (including PNG pixels). Otherwise textured masks retain the blend approximation.
Individual texel and vertex cutoffs are not evaluated.
Optional or required `KHR_texture_transform` offset, scale and rotation for a supported base-colour texture are baked into the selected UV set
before converting the UV origin. IOScene retains just one set per primitive: the set used by the base-color
texture, or `TEXCOORD_0` when no supported base-color texture is bound.
External URIs, data URI buffers, other maps and clamp/mirror wrapping are not imported.
Integer references in the supported scene graph, primitives and accessors may use integral decimals or exponent notation; nonintegral values are not rounded to indices.
It flattens the node placements into one model and imports all seven core primitive modes: points, lines,
line loops and strips, triangles, triangle strips and fans. Non-indexed points, separate lines and triangles remain
non-indexed. Loops, strips and fans are expanded into explicit
line pairs or consistently wound triangles without changing the vertex attributes. Files declaring
the required `KHR_mesh_quantization` extension can use signed or unsigned 8- and 16-bit positions and UVs,
normalized or raw, and signed normalized normals. Decoded values retain the existing node placements and supported
base-colour texture transforms. The reader also supports optional or required [`EXT_mesh_gpu_instancing`](https://github.com/KhronosGroup/glTF/tree/main/extensions/2.0/Vendor/EXT_mesh_gpu_instancing).
It expands each mesh node's instance translation, rotation and scale into shared-geometry placements while keeping one
element for the node. Float translations and scales, float or signed normalized rotations, and sparse accessors are
supported; omitted channels use the identity transform, custom instance attributes are ignored, and children are not
replicated. At most 256 MiB of decoded affine transforms per instanced node are accepted. In a document that expands
GPU instances, all retained placements, one per primitive copy including those of ordinary nodes, are limited to the
same 256 MiB; a document without GPU instances has no such limit.
Other required extensions are still rejected; skinning and morph deformation are not
part of this static preview reader. The OBJ reader `ObjSceneReader.Load` groups faces, line segments and points
by object or group, with separate geometry for each topology. An unnamed object or group declaration starts a new default-named element for subsequent geometry. Vertex, normal, texture-coordinate, face, line, point, object and group records may use OBJ line continuations.
For polygons, an exact repetition of the first corner at the end is ignored before triangulation. A different UV or normal index keeps the corner distinct.
Concave faces with a simple planar boundary and up to 256 vertices are triangulated without filling their
indentations. Convex faces, larger faces and faces the importer cannot subdivide retain fan triangulation.
The reader ignores inline comments on numeric geometry records before checking for continuations; object and group names retain their literal text. It preserves per-corner normal
directions when every triangle corner in the group has a finite, nonzero normal. An unusable normal record, including an empty or unfinished one, still occupies its OBJ index. A vertex position record that cannot be read rejects the import instead of shifting subsequent position indices.
Complete texture coordinates are retained separately for faces and lines (`l v/vt ...`), with seams preserved.
A missing or unusable line UV drops the line UV channel for that group, not its segments or face UVs.
An unusable texture-coordinate record still occupies its OBJ index.
The reader assumes metres with Z up and ignores MTL libraries.

`ObjSceneWriter` bakes placed vertices into OBJ with Z up and writes triangle faces, line segments and points.
Triangle faces and line segments retain their stored texture coordinates as OBJ `vt` records, including seams and mirrored
placements. The writer does not export texture images or MTL texture maps. Its text-writer overload can
write an adjacent MTL library with effective colours and opacity.

The writer emits [glTF 2.0 binary](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) with the element tree,
indexed and non-indexed triangles, lines and points, shared mesh buffers, and placements with rotation, translation,
scale or reflection. Index buffers use unsigned 8-bit components when all indices are below 255,
unsigned 16-bit components when all indices are below 65535, and unsigned 32-bit components otherwise.
The scene root rotates the metre-based geometry from Z up to glTF Y up. Materials carry linear base colours,
opacity and PBR factors. Triangle surfaces are double-sided, including surfaces with no authored colour or
material, which retain the implicit glTF PBR defaults through a shared double-sided material.
PNG and JPEG textures are embedded with their UV repeat scales.
The writer uses glTF's default opaque mode for fully opaque materials and uses blending when the tint is
translucent or a PNG texture may contain transparency.

The output contains geometry, transforms, appearance, element names, source ids and IFC GlobalIds.
The IOScene file is the source for property sets, schedules, saved viewpoints and clash results. The writer rejects
sheared placements, textures without UVs and coordinates outside the float32 range. Node matrices retain their double-precision
JSON values within that range; binary vertex attributes are still float32. Readers may narrow transforms when rendering.
It omits normals when a geometry
carries a degenerate normal so readers can generate their own.

### OBJ face normals

The OBJ writer keeps authored triangle normals as `vn` records. It transforms normals
independently from positions and preserves their face-corner assignments when a placement
is mirrored. Only normals referenced by triangle corners are written. Singular placements and unusable
corner normals leave normal generation to the OBJ reader.

## Measurements

```csharp
using IOCoord;
using IOScene;

var scene = SceneJson.Load("model.scene.json");
var measurement = SceneMeasure.PointToElement(scene, elementId: 42, new Vector3d(1, 2, 3));
```

`SceneMeasure` measures distances and path lengths in metres, angles in degrees, and the closest point on the
triangles, lines and points placed for an element. An element without geometry returns null. Element ids are local
to a scene.

## Clash checks, revision comparison, grids and BCF

`SceneClash.FindSurfaceIntersections` tests the placed triangle surfaces of two element selections. Its bounding
box hierarchy narrows the triangle pairs, and a surface check finds a contact point for each intersecting element
pair. It returns a `SceneClashTest` for export or review, with a contact tolerance of one nanometre.
`SceneClash.FindSurfaceClearances` returns the shortest gap between the placed triangle surfaces of each
element pair within an inclusive limit in metres. The result includes the distance and the midpoint of the
gap. Surface contacts report zero using the same tolerance.

`SceneClash.FindHardClashes` checks triangle contact and estimates depth from the minimum side of the overlap
of the two contacting mesh bounds, as in NwcIO. It reports negative depth in metres, skips positive depths
below the requested minimum, and keeps zero-depth contacts. `SceneClash.FindBoundingBoxOverlaps` uses the same
overlap metric and reports the centre of overlapping instance boxes without checking their surfaces. A box
overlap can include empty space. These two queries approximate depth using bounds of referenced vertices
(only vertices selected by indices for indexed geometry).

`SceneClash.FindDuplicates` compares placed vertices and effective index order within a tolerance in metres, including
triangle winding reversal for mirrored placements. Lines and points retain their authored index order.
It reports a pair when any two of its instances match, independent of material and display name.

`SceneClash.FindSolidContainments` finds a closed mesh that is fully enclosed by another closed mesh
without surface contact. It reports the contained element first. Meshes must have consistently oriented,
paired edges and no self-intersections. Reversed cavity shells represent empty space. The winding-number
test uses oriented triangle solid angles. [Triangle solid angle](https://doi.org/10.1109/TBME.1983.325207),
[generalized winding numbers](https://users.cs.utah.edu/~ladislav/jacobson13robust/jacobson13robust.pdf)

`SceneDiff.Compare` matches elements by model key and source id. It compares names and types, ordered property sets,
and ordered vertices in scene coordinates with effective index order, including reversed triangle winding for
mirrored placements. Explicit sequential indices and an empty
index list are equivalent when they consume the same vertices in order. It reports elements without an identity
separately and refuses duplicate persistent ids. The comparison uses exact geometry values.

`SceneGrid.NearestLine` and `SceneGrid.NearestIntersection` query axes in the XY plane in metres. These methods use
the coordinates stored in the scene and search straight lines only, as before. `NearestAxis` and
`NearestAxisIntersection` additionally search `SceneGridSystem.Paths`, returning the original authored line or path
and the closest point or crossing. Paths are always bounded by their stored segments; pass `segmentOnly: true`
to also bound straight axes (otherwise they are extended). Zero-length projected segments and self-intersections of
one axis are ignored. A shared endpoint counts as a crossing if it lies outside all collinear overlaps of the two
axes. A pair of axes can still cross elsewhere when part of their lengths overlap.

`BcfClashWriter.Write` writes existing `SceneClashTest` results as [BCF 2.1](https://github.com/buildingSMART/BCF-XML/blob/release_2_1/Documentation/README.md)
topics. The caller supplies the author and creation timestamp. Components use the scene's IFC GlobalIds. A viewpoint
with components carries selection and visibility. Before creating the archive, the writer rejects characters that XML
cannot represent in the author, topic title and description, leaving the destination unchanged for that error.
Camera positions and snapshots are outside this initial exporter.

## Build packages locally

```sh
dotnet pack IOScene.slnx -c Release -o ./artifacts
```

This builds the core and both optional preview packages for local testing. Existing RvtIO, NwcIO and viewer commands
continue to use their current implementations while replacement coverage is developed and verified.
