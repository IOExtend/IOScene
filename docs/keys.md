# Key registry

`ScenePropertySet.Key` and `SceneProperty.Key` are stable machine keys. The scene does not interpret them. A key is
qualified by a namespace that belongs to one producer package, so keys of different producers never collide. Saved
searches, clash rules and writers of other formats address properties by key; a viewer shows `Name`.

This file is the registry of the namespaces, of their key formats and of the `SceneModel.SourceFormat` values. See
[contract.md](contract.md) for the model itself.

## Rules

1. A key is `<namespace>:<rest>`. The namespace is lower-case ASCII letters and digits. The rest is defined by the
   owner of the namespace and is case-sensitive.
2. One namespace has one owner package. A new producer registers its namespace here, in the pull request that adds
   the producer, before its first release.
3. A registered key format is frozen. It changes only with a breaking release of the owner package, and the owner's
   golden identity test covers it.
4. A key names a fact of the source, not a display string: it does not change with the language of the source
   application or with a renamed parameter.
5. `Key` is optional. A property without a key is still shown; it cannot be addressed by a rule.
6. When a fact is promoted to a member of the model (the promotion rule of the contract), its key stays registered
   and producers keep writing it until the next breaking `IOScene` minor.
7. Keys are compared as whole strings (ordinal) and never parsed back.
8. A key may appear in several property sets of one element. A lookup by key takes the first set in
   `SceneElement.PropertySetIds` that has it, and the first property of that set with the key. Producers list
   occurrence (instance) sets before type sets.

## Namespaces

| Namespace | Owner package | Status |
|---|---|---|
| `revit:` | `RvtIO.Scene` | registered; the formats below are fixed from the first release of the package, 0.4.0 |
| `ifc:` | `IfcIO.Scene` | registered; the formats below are fixed from the first release of the package, 0.11.1 |
| `nwc:` | `NwcIO.Scene` | registered; the formats below are fixed from the first release of the package, 0.12.0 |
| `archicad:` | `PlaIO.Scene` | registered; first release 0.2.0 |
| `tekla:` | `TdbIO.Scene` | registered; first release 0.2.0 |
| `trimbim:` | `TdbIO.Scene` | registered; first release 0.2.0 |

The registry records the forms emitted by the producers, including additions after their first release.
Each form is fixed from the first release that emits it (an unreleased addition is fixed from its next release).
No other namespace is registered: DWG and point-cloud producers do not currently emit property keys.

### `revit:`

| Key | Used on | Meaning |
|---|---|---|
| `revit:instance` | property set | The instance parameters of an element. |
| `revit:type` | property set | The type parameters of an element; one set shared by every element of the type. |
| `revit:bip:<id>` | property | A built-in parameter, by its numeric id, which is negative: `revit:bip:-1001107`. |

Shared, project and family parameters have no key yet. Their formats (for example `revit:shared:<guid>`) are
registered when `RvtIO.Scene` first writes them; that is an addition.

### `ifc:`

| Key | Used on | Meaning |
|---|---|---|
| `ifc:<SetName>` | property set | A property set or quantity set by its IFC name: `ifc:Pset_WallCommon`. |
| `ifc:<SetName>.<PropertyName>` | property | A property or quantity of that set by its IFC name: `ifc:Pset_WallCommon.IsExternal`. |

The property sets of an IFC type object, when they are read, use the same `ifc:` key form and come after the
occurrence sets.

### `nwc:`

| Key | Used on | Meaning |
|---|---|---|
| `nwc:<TabInternalName>` | property set | A Navisworks property tab by its internal name, for tabs whose internal name the Revit exporter fixes: `nwc:LcRevitData_Element`, `nwc:LcRevitData_Type`, `nwc:LcRevitMaterialProperties`, and `nwc:LcRevitId` (the element id). |
| `nwc:<TabInternalName>.<InternalName>` | property | A property of such a tab by its internal name, for names that do not change with language or a renamed parameter: built-in Revit parameters `lcldrevit_parameter_-<id>` (`nwc:LcRevitData_Element.lcldrevit_parameter_-1001107`), the exporter's `LcRevitPropertyElement{Category,CategoryId,Family,Id,Name,Type}`, Revit material asset names `revit_<Identifier>` (letters, digits and underscore) except `revit_mat_cust_prop_*`, and `LcRevitId`. |

Other tabs and properties (references to other elements, rooms, and parameters whose internal name the exporter derives
from their display name, and custom material properties `revit_mat_cust_prop_*`) have no key. Keys for them are registered when `NwcIO.Scene` first writes them; that is an
addition.

### `archicad:`

| Key | Used on | Meaning |
|---|---|---|
| `archicad:instance` | property set | Native element properties. |
| `archicad:classifications` | property set | Classification assignments. |
| `archicad:group:<guid>` | property set | Available property definitions belonging to the saved property group GUID. |
| `archicad:classification:<guid>` | property | Classification by system GUID; value is the assigned item GUID. |
| `archicad:property:<guid>` | property | Property by definition GUID; value is the saved override or default. |
| `archicad:element-id`, `archicad:layer`, `archicad:home-story` | property | Saved element ID, layer and home story names. |
| `archicad:layer-index`, `archicad:home-story-index`, `archicad:top-linked-story-index`, `archicad:building-material-index`, `archicad:composite-index`, `archicad:profile-index` | property | Saved source indices (including signed story indices). |
| `archicad:host-guid`, `archicad:opening-cut-guids` | property | Host GUID and comma-separated list of cut element GUIDs. |
| `archicad:bottom-to-project-zero`, `archicad:top-to-project-zero`, `archicad:bottom-to-home-story`, `archicad:top-to-home-story` | property | Element elevations in metres relative to the specified origin. |
| `archicad:wall-thickness`, `archicad:wall-reference-chord` | property | Wall thickness and reference line chord length in metres. |
| `archicad:door-width`, `archicad:door-height`, `archicad:door-sill-from-anchor` | property | Nominal door dimensions and sill height from anchor in metres. |
| `archicad:door-reference-x`, `archicad:door-reference-y`, `archicad:door-distance-along-wall`, `archicad:door-sill-to-project-zero`, `archicad:door-sill-to-host-story` | property | Door reference coordinates, distance along wall and nominal sill elevations in metres. |
| `archicad:door-wall-hole-width`, `archicad:door-wall-hole-height` | property | Saved door wall-hole dimensions in metres. |
| `archicad:opening-shape` | property | Saved opening profile shape. |
| `archicad:opening-width`, `archicad:opening-height` | property | Opening profile dimensions in metres. |
| `archicad:bounds-min-x`, `archicad:bounds-min-y`, `archicad:bounds-min-z`, `archicad:bounds-max-x`, `archicad:bounds-max-y`, `archicad:bounds-max-z` | property | Element bounding-box coordinates in metres. |
| `archicad:slab-outline-area`, `archicad:slab-top-area`, `archicad:slab-bottom-area` | property | Saved slab outline area and face areas with openings, in square metres. |
| `archicad:slab-perimeter`, `archicad:slab-hole-perimeter` | property | Slab floor plan outer and hole perimeters in metres. |
| `archicad:slab-net-volume`, `archicad:wall-net-volume`, `archicad:column-net-volume`, `archicad:beam-net-volume`, `archicad:opening-cut-volume` | property | Net solid volumes or opening cut volume in cubic metres. |
| `archicad:column-geometric-volume` | property | Geometric volume of a circular column in cubic metres, separate from its scheduled net volume. |
| `archicad:beam-reference-length`, `archicad:beam-inclination` | property | Beam reference axis length in metres and inclination in radians. |

All GUID placeholders use the saved GUID in lower-case hyphenated `D` form. Native keys are in
`archicad:instance`; classification and property definition keys are in their respective classification or group sets.

### `tekla:`

| Key | Used on | Meaning |
|---|---|---|
| `tekla:assembly` | property set | Assembly properties. |
| `tekla:part` | property set | Part properties. |
| `tekla:bolt` | property set | Bolt properties. |
| `tekla:weld` | property set | Weld properties. |
| `tekla:reinforcement` | property set | Reinforcement properties. |
| `tekla:component` | property set | Component identity (0.3.0). |
| `tekla:reference-object` | property set | Linked reference object identity (0.4.0). |
| `tekla:reference-layer:<id>` | property set | Legacy reference geometry layer by saved unsigned decimal layer ID (0.4.0). |
| `tekla:reference-port` | property set | Legacy reference IFC port relationships (0.4.0). |
| `tekla:assembly:mark`, `tekla:assembly:prefix`, `tekla:assembly:start_number`, `tekla:assembly:position_number`, `tekla:assembly:class`, `tekla:assembly:phase`, `tekla:assembly:type` | property | Assembly mark, prefix, numbering, class, phase and type. |
| `tekla:assembly:parent_id`, `tekla:assembly:parent_name`, `tekla:assembly:subassembly_count` | property | Parent identity and display name, and child assembly count (0.3.0). |
| `tekla:part:mark`, `tekla:part:profile`, `tekla:part:material`, `tekla:part:class`, `tekla:part:phase`, `tekla:part:finish`, `tekla:part:length` | property | Part mark, profile, material, class, phase, finish and length (metres). |
| `tekla:bolt:hole_count`, `tekla:bolt:position_count`, `tekla:bolt:phase` | property | Bolt hole and position counts and phase. |
| `tekla:weld:common_attr_id`, `tekla:weld:phase` | property | Weld common attribute ID and phase. |
| `tekla:weld:reference_text`, `tekla:weld:seam1_size`, `tekla:weld:seam1_type`, `tekla:weld:seam2_size`, `tekla:weld:seam2_type` | property | Weld reference text and saved seam size (metres) and type code for seam 1 or 2 (0.3.0). |
| `tekla:reinforcement:grade`, `tekla:reinforcement:size`, `tekla:reinforcement:diameter`, `tekla:reinforcement:bar-count`, `tekla:reinforcement:longitudinal-size`, `tekla:reinforcement:longitudinal-diameter` | property | Reinforcement grade, size, actual diameter (metres), bar count and mesh longitudinal size and diameter (metres). |
| `tekla:reinforcement:class`, `tekla:reinforcement:assembly` | property | Reinforcement class and assembly display name (0.3.0). |
| `tekla:component:id`, `tekla:component:code`, `tekla:component:name` | property | Saved component ID, code and name (0.3.0). |
| `tekla:attr:<name>` | property | Saved text or numeric attribute, in assembly, part, bolt or weld sets; name is used verbatim (no escaping or case folding). |
| `tekla:reference-object:guid` | property | Saved Tekla object GUID, in hyphenated `D` form (0.4.0). |
| `tekla:reference-layer:<id>:name` | property | Saved layer name (0.4.0). |
| `tekla:reference-port:element:<relationId>`, `tekla:reference-port:related-port:<relationId>`, `tekla:reference-port:relating-port:<relationId>` | property | Owning element or connected peer IFC GlobalId; relation ID is an unsigned decimal number (0.4.0). |

Underscores, hyphens and case in the forms above are significant. Versions in parentheses date forms added after 0.2.0.

### `trimbim:`

| Key | Used on | Meaning |
|---|---|---|
| `trimbim:import` | property set | Saved import metadata on the model root. |
| `trimbim:object` | property set | Saved object metadata. |
| `trimbim:group:<id>` | property set | Group membership; ID is the group's source ID, or its zero-based object index in invariant decimal form. |
| `trimbim:property-set:<escaped-name>` | property set | Saved property set, keyed by its name. |
| `trimbim:coordinate-reference` | property set | Saved world or map coordinate reference on the model root. |
| `trimbim:geometry-layer:<escaped-name>` | property set | Saved geometry layer in direct or linked TrimBIM scene (unreleased addition). |
| `trimbim:import:<escaped-name>`, `trimbim:import:<escaped-name>:<occurrence>` | property | Saved import attribute by name, optionally with occurrence suffix. |
| `trimbim:object:description` | property | Saved object description. |
| `trimbim:object:object-type`, `trimbim:object:material` | property | Saved object type and material name (0.4.0). |
| `trimbim:group:<id>:name`, `trimbim:group:<id>:ifc-guid` | property | Group name and IFC GlobalId. |
| `trimbim:property-set:<escaped-set-name>:<escaped-property-name>`, `trimbim:property-set:<escaped-set-name>:<escaped-property-name>:<occurrence>` | property | Saved property within its set; repeated names get an occurrence suffix. |
| `trimbim:geometry-layer:<escaped-name>:name` | property | Saved geometry layer name (unreleased addition). |
| `trimbim:coordinate-reference:world-x`, `trimbim:coordinate-reference:world-y`, `trimbim:coordinate-reference:world-z` | property | World origin in metres. |
| `trimbim:coordinate-reference:crs`, `trimbim:coordinate-reference:description`, `trimbim:coordinate-reference:geodetic-datum`, `trimbim:coordinate-reference:vertical-datum`, `trimbim:coordinate-reference:projection`, `trimbim:coordinate-reference:zone`, `trimbim:coordinate-reference:map-unit` | property | Saved coordinate reference system metadata. |
| `trimbim:coordinate-reference:eastings`, `trimbim:coordinate-reference:northings`, `trimbim:coordinate-reference:height` | property | Map origin: metres for known map units, otherwise saved numeric text. |
| `trimbim:coordinate-reference:x-axis-abscissa`, `trimbim:coordinate-reference:x-axis-ordinate`, `trimbim:coordinate-reference:map-scale` | property | Saved map axis direction and scale (unitless). |

Escaped placeholders use .NET `Uri.EscapeDataString` on the original case-sensitive name (for example
`Floor%20Area`). The first emitted property of a given name in a set has no occurrence suffix; subsequent
ones use invariant decimal `:2`, `:3`, etc. Skipped property values do not consume an occurrence. The same
rule applies to import attributes. Name-derived keys describe saved names and can change when those source names
change; no synthetic stable identifier is invented. Do not decode or normalize these keys in consumers.

## `SourceFormat` values

`SceneModel.SourceFormat` is the registered id of the format of the content, not of the container: `ifc` covers
`.ifc` and `.ifczip`, and `rvt` covers Revit project files.

| Value | Source | Producer |
|---|---|---|
| `rvt` | Revit project | `RvtIO.Scene` |
| `ifc` | IFC STEP file, also zipped (`.ifczip`) | `IfcIO.Scene`, `TdbIO.Scene` (linked model) |
| `nwc` | Navisworks cache | `NwcIO.Scene` |
| `dwg` | DWG drawing | `DwgIO.Scene`, `TdbIO.Scene` (linked model) |
| `glb` | binary glTF | `IOScene.Formats` |
| `obj` | Wavefront OBJ | `IOScene.Formats`, `TdbIO.Scene` (linked model) |
| `pla` | Archicad archive project | `PlaIO.Scene` |
| `pln` | Archicad project | `PlaIO.Scene` |
| `db1` | Tekla model database | `TdbIO.Scene` |
| `tsfodat` | Older Tekla reference cache (internal scene) | `TdbIO.Scene` |
| `trb` | TrimBIM cache; also the fallback for a linked model of unknown source format | `TdbIO.Scene` |
| `dxf` | DXF source drawing | `TdbIO.Scene` (linked model) |
| `skp` | SketchUp source model | `TdbIO.Scene` (linked model) |
| `e57` | ASTM E57 point cloud | `PclIO.Scene` |
| `rcp` | ReCap project | `PclIO.Scene` |
| `rcs` | ReCap scan | `PclIO.Scene` |
| `lgsx` | Leica LGSx container | `PclIO.Scene` |
| `lgs` | Leica LGS container | `PclIO.Scene` |
| `fls` | FARO scan | `PclIO.Scene` |
| `srf` | PinPoint project | `PclIO.Scene` |
| `c3db` | EdgeWise model | `PclIO.Scene` |
| `las` | ASPRS LAS | `PclIO.Scene` |
| `laz` | LASzip-compressed LAS | `PclIO.Scene` |
| `copc` | Cloud Optimized Point Cloud | `PclIO.Scene` |
| `ept` | Entwine Point Tile dataset | `PclIO.Scene` |
| `ptg` | Leica PTG | `PclIO.Scene` |
| `ccbin` | CC BIN binary entity | `PclIO.Scene` |
| `pcd` | Point Cloud Library PCD | `PclIO.Scene` |
| `ply` | Stanford PLY | `PclIO.Scene` |
| `pts` | ASCII PTS | `PclIO.Scene` |
| `ptx` | PTX | `PclIO.Scene` |
| `xyz` | ASCII XYZ / text | `PclIO.Scene` |
| `sbf` | SBF | `PclIO.Scene` |
| `pnts` | 3D Tiles point cloud | `PclIO.Scene` |
| `potree` | Potree octree | `PclIO.Scene` |

A producer outside this list registers an id for its format (usually the file extension) and adds a row here.
