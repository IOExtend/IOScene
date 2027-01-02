# IOScene tools changelog

## [Unreleased]

### Fixed

- Respect textured GLB masks that always pass at cutoff zero or always fail because the alpha factor is below the cutoff.
- Preserve concave OBJ outlines when computing the face area would overflow or underflow at the stored scale.
- Ignore an explicitly repeated closing corner on OBJ polygons so concave faces retain their cutouts.
- Preserve complete OBJ line texture coordinates on import and export, including seams and relative indices.
- Preserve base-color textures stored as embedded PNG or JPEG base64 image data URIs in GLB imports, without resolving any external resources.
- Reject XML-incompatible BCF topic text before writing the archive, rather than leaving a partial archive.
- Export triangle surfaces without an authored colour or material with a shared double-sided glTF default material. Retain their implicit PBR values and leave materialless lines and points unchanged.

## [0.1.0-preview.4]

### Added

- GLB import accepts forward-only streams and consumes exactly one container, ignoring well-formed trailing extension chunks.
  A truncated chunk header or an extension chunk whose length is unaligned or outside the declared container
  is now rejected rather than ignored.
- GLB import decodes static mesh positions, normals and UVs using `KHR_mesh_quantization`.
- GLB import accepts required `KHR_texture_transform` for the existing base-colour texture preview, including quantized UVs.

### Changed

- GLB output uses 8- or 16-bit indices when all referenced values fit, reducing the index buffer size.
- GLB import retains non-indexed points, lines and triangles without generating sequential index arrays.
- Reduce allocations when importing and exporting OBJ and when importing transformed GLB textures.

### Fixed

- GLB export retains valid normals on indexed geometry when only unused vertices have undefined normals.
- Preserve double-precision GLB node matrix values within the finite float32 range, including nearby placements at large site coordinates.

- Start a new default-named OBJ element on an unnamed object or group declaration instead of merging its geometry into the previous element.
- Reject unreadable OBJ vertex positions instead of shifting later position indices, and retain empty normal records as unusable normal slots.
- GLB import evaluates constant untextured MASK opacity against alphaCutoff before quantization; textured masks retain their existing blend approximation.
- GLB import accepts integral decimal and exponent notation for scene, node, attribute accessor and material references,
  and rejects fractional references with `InvalidDataException`.
- Revision comparison uses placed triangle winding for mirrored instances, not just their stored indices.
- Compare effective triangle winding in duplicate geometry queries so mirrored placements match their baked equivalents, not reversed fronts.
- Preserve complete OBJ object and group names across line continuations.
- Avoid false geometry changes in revision comparisons when one scene uses implicit indices and the other
  uses the same explicit sequential indices.
- Preserve embedded GLB base-color textures that use a non-default UV set, including optional texture transforms.
- Ignore unreferenced vertex positions when computing clash box overlaps and estimating contact depth.

## [0.1.0-preview.3]

### Added

- IOScene.Formats imports embedded GLB base-colour textures, UV0 and texture transforms, sparse geometry and indices, and connected primitive modes.
- IOCoord grid queries use curved and segmented axes when the scene supplies them.

### Fixed

- OBJ import triangulates concave faces and retains UVs. OBJ export preserves UVs and normals.
- GLB import preserves colour and opacity according to the material and sampler and keeps the glTF base-colour defaults.
- GLB import retains positioned instances of implicit-zero geometry in JSON-only files.
- GLB import uses the glTF roughness and metallic defaults for declared materials with omitted factors.
- GLB import preserves the glTF default roughness and metallic factors when a primitive has no material reference.
- GLB export keeps the direction of finite nonzero normals even when their original length is very small or large.

## [0.1.0-preview.2]

- Rebuilds both tools against IOScene 0.1.2 and publishes the current `IOCoord` API, including the `SceneClash`
  hard-clash and surface-clearance entry points that consumers such as IOViewer call.
- `IOScene.Formats` GLB and OBJ import and export keep the scope of preview.1.

## [0.1.0-preview.1]

- `IOScene.Formats` reads embedded GLB and OBJ geometry and writes GLB and OBJ from an IOScene document.
- `IOCoord` provides measurements, surface clearance, hard clashes with an estimated depth, box overlap checks,
  duplicate geometry detection, solid containment, grid queries, revision comparison and BCF 2.1 export.
- Both packages use the public IOScene 0.1 API and can be installed independently.

See [Optional IOScene tools](tools.md) for supported inputs and scope.
