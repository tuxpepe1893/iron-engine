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

## Tests

- `tests/scene/test_mapping_move_modes.cpp`: the geometry (`mapping_move_modes.cpp`), run with `--headless --test`.
- `python3 misc/iron/test_mapping_editor.py`: a headless editor with a C# probe that presses the panel's buttons and sends
  mouse and key events to the 3D viewport: pivot steps, Space picking, gizmo drags, undo, Set Origin To Pivot, resize,
  shear, vertex snapping.
- `python3 misc/iron/test_mapping.py`: the mesh geometry through the scripting API.
