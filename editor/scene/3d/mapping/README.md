# Mapping editor

The polygon mesh editor (`PolygonMeshInstance3D`), ported from s&box's mesh tools. Switch it on with the Mapping button
in the 3D editor toolbar (Shift+M); the panel on the left has the tools and their buttons.

## Move modes

The element tools (Vertex, Edge, Face, Texture) have a row of move modes at the top of the Selection section. Transform
is Godot's gizmo (W, E, R, Q). The others are ported from s&box's `MoveModes`; pressing W, E, R or Q goes back to the gizmo.

- **Pivot (T).** The point the gizmo, and so rotating and scaling, works about. Dragging the gizmo moves the pivot, not the
  elements. Hold Space and click or drag to put it on the vertex of the face under the cursor, or on the grid. Until it is
  set the pivot follows the selection. An installed pivot is a world position: it goes along when the selection is moved
  (gizmo, arrow keys, position fields) and stays when it is turned (Alt+arrows) or scaled. It is dropped when the selection
  or the tool changes. The Pivot buttons step it through the center, the corners and the face centers of the selection
  (Shift+[ and Shift+]), put it on the center (Ctrl+Home), on the world origin (Ctrl+End) or back on the selection (Home).
  They also work in the Object tool, where **Set Origin To Pivot** (Ctrl+D) moves the node origins to the pivot without
  moving the geometry; switching to the Object tool keeps a pivot placed in an element tool for it. Pivot changes are in the undo history.
- **Position fields.** The center of the selection, in world space or, with Position In set to Local, relative to the pivot.
  Editing a field moves the selection.
- **Resize (Shift+Y).** Handles on the six faces of the box around the selection (along the node's axes with Use Local Space on,
  else the work plane's when one is set). Dragging one scales the selection about the opposite face; the grid snap applies. Escape or right-click cancels.
- **Shear (Shift+U).** Three arrows from the pivot end in a pair of bars. Dragging the X bar of the Y arrow slides the
  selection along X by its height: the far face of the box moves by the distance dragged, the opposite one the other way
  (the grid snap applies). A selection with no extent along the bar's axis is measured along the remaining axis instead.

**Vertex Snapping** (panel checkbox) snaps dragged elements to the closest vertex of the face under the cursor, within 8
pixels, shown by a green ring: with the gizmo along the axes or plane being dragged, and when resizing. The vertices being
moved are skipped. (s&box does not snap scaling to vertices.)

Pivot T and Shift+Y take the keys the 3D editor uses for local space and the XZ lock while mapping is on.

## Texture lock

Three checkboxes under the grid decide what a transform does to the texture of the faces it moves (s&box `TextureLock`,
`TextureLockScale`, `TextureLockComponent`): **Texture Lock** for rotating, **Lock Scale** for scaling and resizing, **Lock
Component** for moving vertices, edges and faces (the gizmo, Shear). On, the texture goes along with the geometry; off, it
keeps its place and density in the world. They are kept in the project's editor metadata. All three start on, which is how
the single Texture Lock behaved before; s&box starts Lock Scale and Lock Component off. Alt+arrow turns follow Texture Lock
and arrow-key nudges follow Lock Component, like the gizmo. The Object tool's node gizmo does not touch mesh data.

## Selection options

- **Selection Overlay** draws the translucent fill over selected faces. **Backface Selection** lets clicks pick faces, edges
  and vertices that are only seen from behind; off, a face turned away from the camera is not hit (and an edge or vertex
  is skipped when all its faces turn away). Both are saved. Backface Selection starts on, as clicking always worked. Box and
  lasso selection are not affected: they use Select Through.
- **Select Similar** (Ctrl+Alt+O): in the Object tool it selects every visible mapping mesh with the same counts of vertices,
  edges and faces as a selected one (s&box `SelectSimilar`); in the element tools it selects faces with the same corner count
  and an area within 1% of a selected face, and with **Similar Normal** and **Similar Material** on, also the same normal
  and the same material. Node selection is not in the undo history, element selection is. The Same Material and Same Normal
  buttons were already there.
- **Select Bad Faces** selects degenerate faces (fewer than three distinct corners, or no area) and faces whose corners are
  not on one plane. The same faces of the selected meshes are outlined in red in the viewport (s&box `DrawBadFaces`).

## Copying faces

In the Face and Texture tools Ctrl+C puts the selected faces on the system clipboard as JSON tagged `mesh_faces`: the
vertices (mesh local), and for each face its vertices, material path and texture mapping. Ctrl+V adds them to the edited mesh and
selects them, as one undo step. A material that is not saved to a file is not copied (the face gets the default material).
Ctrl+Alt+V (Paste Special) makes **Copies** new `PolygonMeshInstance3D` nodes named Pasted Mesh from the panel's settings
(s&box `ScenePasteSpecialDialog`): each copy adds **Offset** and **Rotation** (degrees, Godot Euler order) to the one before,
starting at the center of the original (the first copy lies on the copied faces) or, with Start at Center of Original off, at the
world origin; Relative to Last Copy applies them in the previous copy's space; Group Copies puts the copies under one Paste
Group node. The copies take the source node's rotation and scale. Unlike s&box there is no confirmation dialog: the settings
are in the panel and Ctrl+Alt+V uses them.

## Mirror copy

**Mirror Copy...** (Shift+F, Object tool, or the Face and Texture tools with faces selected) shows a mirrored copy of the
selection as a wireframe while you click two points on the ground, the work plane or a 2D view's plane. The mirror plane
stands on that line, perpendicular to the surface drawn on (s&box `MirrorTool`). Enter, the Apply button or a right-click adds
the copy and selects it; Escape cancels; the preview follows the cursor after the first point. Objects are duplicated with their
children (a plain group of meshes works too, and the copy's descendants are owned by the scene root so they save) and their transforms are mirrored: the copy's node transform is a proper rotation (no negative scale), and its mesh is
flipped along its local X with the faces turned back outward. With faces selected the copy is one new mesh of just those faces.
One undo step. Mirror X/Y/Z still mirror in place.

## Quick Bevel and the edge cut loop

**Quick Bevel** (F, Edge tool) bevels the selected edges at once by the grid step, with the Segments setting and no round or
soft edges (s&box `EdgeTool.QuickBevel`). In the Edge Cut tool, V switches between point cuts and loop cuts (the Loop Cut
checkbox follows it).

## Export and import

Object tool, Export section. **Export Meshes...** writes the selected meshes in world space to `.glb`, `.gltf` or `.obj`
(`mapping_exchange.cpp`; glTF goes through `GLTFDocument`, so materials and textures come along; OBJ keeps the polygons as
edited). **Import Mesh...** takes an OBJ, glTF or FBX file (any format the editor's scene importers register for those
extensions), welds the vertices, merges coplanar triangles back into polygons (`PolygonMesh::create_from_mesh`) and adds one
`PolygonMeshInstance3D` per mesh in the file under the scene root, selected, as one undo step. s&box also exports FBX and DMX;
DMX is Source-specific and is not ported, FBX export is not available in the engine. Vertex colors and smoothing groups of
the file are not carried over (UVs, positions and materials are). FBX import goes through the same path as glTF and OBJ but
no test file is checked in for it.

## Collision fitting

`PolygonMeshInstance3D.collision_type` has three more values (`polygon_mesh_collision.cpp`, ported in spirit from s&box
`MeshCollisionFitting`, which collapses triangle edges by quadric error; a convex shape drops hull vertices instead):

- `Box`: a `BoxShape3D` around the vertices, in the node's axes.
- `Simplified Hull` with `collision_tolerance` (meters, default 0.05): the convex hull minus vertices, as long as every
  dropped vertex stays within the tolerance of the new hull (measured along its faces).
- `Convex Decomposition` with `collision_max_hulls` (1 to 64, default 8): V-HACD (`modules/vhacd`) hulls that follow concave
  shapes, for L-shaped rooms and dynamic bodies. It is slow, so the result is kept until the geometry or the count changes.
  Without the V-HACD module it is one hull.

The compiler and `create_baked_node()` use the same shapes. Test: `tests/scene/test_polygon_mesh_collision.cpp`.

## Map analysis

Object tool, Analysis section (`mapping_analysis.cpp`, ported from s&box `hammer_mesh_stats`, `hammer_asset_usage` and
`hammer_find_hidden_faces`). **Analyze Map** lists faces, vertices and triangles of every mapping mesh in the scene, the
heaviest meshes and each material's faces, triangles, area and meshes. **Find Hidden Faces** lists faces buried in or pressed
against other opaque meshes: every sample on the face (center and corners pulled inwards) must start inside solid geometry
along the normal and a tilted direction. Translucent materials, shader materials and nodraw faces do not hide anything.
Meshes that are not closed can fool it. Nodes hidden in the editor or with `hide_in_game` (clip and trigger brushes) neither
hide faces nor get painted; nodes sharing one mesh resource are painted only where every placement hides the face. **Nodraw Hidden Faces** gives them the nodraw material in one undo step.

The nodraw material (`PolygonMesh.create_nodraw_material()`) is a translucent magenta material marked with `nodraw`
metadata. Nodraw faces are drawn in the editor, so they can be picked, but are left out of the render mesh in the game and
in `create_baked_node()`; they still collide (s&box `toolsnodraw`).

## Decals

Texture tool, Decals section. With **Place Decal on Click** on, a left click on a face adds a `Decal` lying on it: centered on
the clicked point, `+Y` along the face normal, `X` along the face's first edge, `Decal Size` wide (or, with **Fit Decal to
Face**, as wide as the face and centered on it) and `Decal Depth` deep. The active material's albedo texture is the decal's
albedo. One undo step; the decal is selected. This is the click-driven form of s&box's overlay-to-decal conversion
(`MappingDecal::plan`).

## Shortcuts compared with s&box

The mapping shortcuts are in Editor Settings > Shortcuts under Mapping and can be rebound. A key takes effect only in the tools
where its command applies. These are s&box's mesh tool shortcuts (`[Shortcut]` attributes in `Scene/Mesh/Tools`) and what Iron does.
"Same" means the same keys; conflicts are with the 3D editor's own bindings, which the mapping shortcut shadows while mapping is on.

| s&box | Command | Iron |
|---|---|---|
| 1 2 3 4 5 | Vertex, Edge, Face, Object, Vertex Paint tools | same (6 Displacement, 7 Texture are Iron's) |
| M | Mesh tool on | Shift+M, since M is the ruler. Merge (M) is the same |
| Shift+B, Shift+X | Block (primitive), Clip tools | same |
| T, Shift+Y | Pivot, Resize mode | same. T and Shift+Y shadow local space and the XZ lock |
| W, E, R | Move, rotate, scale | Godot's gizmo keys, same |
| Ctrl+A, Ctrl+I | Select all, invert (element tools) | same |
| L, G, Ctrl+G, Ctrl+L | Loop, ring, ribs, path | same. Ctrl+L is Select Path now; Select Connected moved to Ctrl+Shift+L. Ctrl+G shadows Group Nodes |
| KP_ADD, KP_MINUS | Grow, shrink selection | same (Ctrl+. and Ctrl+, too) |
| Ctrl+Alt+O | Select similar | same |
| Arrows, Alt+arrows, Alt+Shift+arrows | Nudge, rotate, rotate a copy | same |
| / | Toggle selection bounds | same |
| Home, Ctrl+Home, Ctrl+End | Clear, center, zero pivot | same. Shift+[ and Shift+] step the pivot, where s&box uses Shift+wheel, which the 3D editor needs for panning |
| End, Ctrl+D | Center origin, set origin to pivot (Object); Quad Slice (Face) | same |
| Ctrl+L, Ctrl+I | Flip horizontal, vertical (Object) | same: Mirror X, Mirror Y |
| Ctrl+KP_3 | Align to closest normal | same |
| Ctrl+KP_1, Ctrl+KP_2 | Align down local, world | not ported |
| Shift+A | Frame selection | not ported: F frames nodes in the 3D editor and does not know elements |
| Shift+F | Mirror tool | same. Shadows the 3D editor's freelook toggle while mapping is on in the Object, Face and Texture tools |
| F | Quick bevel (Edge), flip faces (Face, Object) | Quick Bevel in the Edge tool, shadowing Focus Selection. Flip faces stays Alt+F |
| Alt+F | Edge bevel tool | same |
| Ctrl+C, Ctrl+V, Ctrl+Alt+V | Copy, paste, paste special faces (Face) | same. They shadow node copy and paste in the Face and Texture tools |
| V, C, B, Alt+B, N, Alt+N, P, Y | Connect, edge cut, bridge, bridge faces, detach/extend, extract/separate, fill hole, arch | same |
| Alt+X, Shift+I, Shift+O, Backspace | Path extrude, inset, collapse, dissolve and combine | same |
| H, U, J, K | Hard/hide, unhide, soft, default normals | same |
| I, B, Ctrl+B | Snap edge to edge, snap to vertex, snap to grid | same |
| G | Thicken faces | same, Face tool |
| Ctrl+F | Weld UVs (Vertex, Edge) | same, Vertex tool (Weld UVs is a vertex command here) |
| Shift+T, Ctrl+Shift+T, Ctrl+Shift+F, V | Apply material, align to grid, to face, to view | same |
| Ctrl+Shift+KP_2 4 5 6 8 and KP_DEL | Texture justify and fit | same |
| Alt+Q, Alt+S | Rotate texture counterclockwise, clockwise | same (counterclockwise was Alt+A) |
| Ctrl+G | Fast texture tool | same, Face and Texture tools (was Ctrl+Alt+T) |
| Alt+H, Alt+T | Apply hotspot, hotspot per face | Alt+H the same. Per face is not ported |
| Shift+R | Find and replace material tool | not ported: Replace in Scene has a button only |
| Shift+RMB | Lift material | same |
| Ctrl+[ Ctrl+] | More, fewer steps (bridge, arch, inset tools) | [ and ] while the tool runs |
| Backspace, Shift, Ctrl+Backspace | Vertex paint fill, invert, reset | same |
| F, M (vertex paint) | Color picker, toggle paint mode | not ported |
| Enter, Space, Escape | Apply, apply and stay (clip), cancel the tools | Enter, Space (clip), Escape |

## Scripting and MCP

`MappingAutomation` (`mapping_automation.h`, ported from s&box's `HammerTools` MCP toolset) drives the same code as the panel's
buttons from arguments: create primitives and meshes from polygons, select nodes and elements, run the operations by name, set
materials, clip with a plane, analyze, undo. The MCP tool `mapping_action` (`modules/mcp`) calls it, see the module's README. The
panel's fields (distance, segments, bevel width, texture scale, ...) are what the operations read, so `run` takes them as `params`.

## Tests

- `tests/scene/test_mapping_move_modes.cpp`: the geometry (`mapping_move_modes.cpp`), run with `--headless --test`.
- `tests/scene/test_mapping_copies.cpp`: the face clipboard text and Paste Special placement, the mirror plane and transform, select
  similar, bad faces and back face culling of rays.
- `python3 misc/iron/test_mapping_editor.py`: a headless editor with a C# probe that presses the panel's buttons and sends
  mouse and key events to the 3D viewport: pivot steps, Space picking, gizmo drags, undo, Set Origin To Pivot, resize,
  shear, vertex snapping, the texture lock options, select similar, bad faces, backface selection, face copy and paste, the
  mirror tool, Quick Bevel and the shortcuts. It needs no display: headless keeps a process clipboard.
- `tests/scene/test_polygon_mesh_collision.cpp`: the box, simplified hull and decomposed fits and the shapes the node and the compiler build.
- `tests/scene/test_mapping_analysis.cpp`: the report, hidden faces, nodraw faces, decal placement and the OBJ and glTF round trips.
  The probe repeats export, import (with undo), the analysis buttons and a decal click in the real editor.
- `python3 misc/iron/test_mcp_mapping.py`: every `mapping_action` action against a headless MCP server (creating, selecting,
  extrude, bevel, texture alignment, materials, boolean, clip, analysis, undo and redo, and the error cases).
- `python3 misc/iron/test_mapping.py`: the mesh geometry through the scripting API.
