// Hammer-style level mapping in the 3D editor, editing PolygonMeshInstance3D nodes.
//
// Workflow and tool behavior ported from s&box's mesh editor, Facepunch/sbox-public
// game/addons/tools/Code/Scene/Mesh/ (MeshTool, SelectionTool, VertexTool, EdgeTool,
// FaceTool, PrimitiveTool, BlockEditor, ClipTool, MirrorTool, VertexPaintTool,
// DisplacementTool, BevelTool, BridgeTool, EdgeCutTool, PolygonEditor, WallEditor, CableEditor,
// PathExtrudeTool and their UI files).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// Element selection and the move/rotate/scale gizmo reuse Godot's subgizmo system
// (MappingGizmoPlugin), so W/E/R, snapping, local space and box selection behave like
// the rest of the 3D editor. Orthographic Top/Front/Side views come from the 3D editor's
// 4-viewport layout; this plugin adds a Hammer layout preset and a snap grid overlay.

#pragma once

#include "editor/plugins/editor_plugin.h"
#include "editor/scene/3d/mapping/mapping_face_clipboard.h"
#include "editor/scene/3d/mapping/mapping_analysis.h"
#include "editor/scene/3d/mapping/mapping_modal_tool.h"
#include "editor/scene/3d/mapping/mapping_move_modes.h"
#include "editor/scene/3d/mapping/mapping_selection.h"
#include "editor/scene/3d/node_3d_editor_gizmos.h"
#include "scene/3d/polygon_mesh_instance_3d.h"
#include "scene/resources/3d/polygon_mesh_brush.h"

class Button;
class CheckBox;
class ColorPickerButton;
class MappingFastTextureDialog;
class MappingHotspotEditor;
class MappingMaterialPalette;
class EditorResourcePicker;
class GridContainer;
class HBoxContainer;
class Label;
class MeshInstance3D;
class OptionButton;
class ScrollContainer;
class SpinBox;
class VBoxContainer;
class MappingEditorPlugin;
class EditorFileDialog;

class MappingGizmoPlugin : public EditorNode3DGizmoPlugin {
	GDCLASS(MappingGizmoPlugin, EditorNode3DGizmoPlugin);

	MappingEditorPlugin *editor = nullptr;

public:
	bool has_gizmo(Node3D *p_spatial) override;
	String get_gizmo_name() const override { return "PolygonMeshInstance3D"; }
	int get_priority() const override { return 10; }
	void redraw(EditorNode3DGizmo *p_gizmo) override;

	int subgizmos_intersect_ray(const EditorNode3DGizmo *p_gizmo, Camera3D *p_camera, const Vector2 &p_point) const override;
	Vector<int> subgizmos_intersect_frustum(const EditorNode3DGizmo *p_gizmo, const Camera3D *p_camera, const Vector<Plane> &p_frustum) const override;
	Transform3D get_subgizmo_transform(const EditorNode3DGizmo *p_gizmo, int p_id) const override;
	void set_subgizmo_transform(const EditorNode3DGizmo *p_gizmo, int p_id, Transform3D p_transform) override;
	void commit_subgizmos(const EditorNode3DGizmo *p_gizmo, const Vector<int> &p_ids, const Vector<Transform3D> &p_restore, bool p_cancel = false) override;
	void adjust_transform_gizmo(const EditorNode3DGizmo *p_gizmo, Vector3 &r_center, bool &r_visible) const override;

	MappingGizmoPlugin(MappingEditorPlugin *p_editor);
};

class MappingEditorPlugin : public EditorPlugin {
	GDCLASS(MappingEditorPlugin, EditorPlugin);

public:
	enum Tool {
		TOOL_OBJECT,
		TOOL_VERTEX,
		TOOL_EDGE,
		TOOL_FACE,
		TOOL_BLOCK,
		TOOL_CLIP,
		TOOL_TEXTURE,
		TOOL_PAINT,
		TOOL_DISPLACE,
		TOOL_MAX,
	};

	enum Operation {
		// Selection (s&box SelectionTool / MeshTool).
		OP_SELECT_ALL,
		OP_SELECT_NONE,
		OP_SELECT_INVERT,
		OP_SELECT_GROW,
		OP_SELECT_SHRINK,
		OP_SELECT_LOOP,
		OP_SELECT_RING,
		OP_SELECT_CONNECTED,
		OP_SELECT_BY_MATERIAL,
		OP_SELECT_BY_NORMAL,
		OP_SELECT_RIBS,
		OP_SELECT_PATH,
		OP_SELECT_SIMILAR,
		OP_SELECT_BAD_FACES,
		OP_HIDE,
		OP_UNHIDE_ALL,
		OP_ISOLATE,
		// Vertex (VertexTool.UI.cs).
		OP_VERTEX_MERGE,
		OP_VERTEX_WELD,
		OP_VERTEX_CONNECT,
		OP_VERTEX_DISSOLVE,
		OP_VERTEX_BEVEL,
		OP_VERTEX_SNAP_TO_GRID,
		OP_VERTEX_SNAP_TO_LAST,
		OP_VERTEX_WELD_UVS,
		// Edge (EdgeTool.UI.cs).
		OP_EDGE_SPLIT,
		OP_EDGE_CONNECT,
		OP_EDGE_COLLAPSE,
		OP_EDGE_DISSOLVE,
		OP_EDGE_BEVEL,
		OP_EDGE_BRIDGE,
		OP_EDGE_EXTEND,
		OP_EDGE_MERGE,
		OP_EDGE_FILL_HOLE,
		OP_EDGE_ARCH,
		OP_EDGE_HARD,
		OP_EDGE_SOFT,
		OP_EDGE_DEFAULT,
		OP_EDGE_DELETE,
		OP_EDGE_SNAP_TO_EDGE,
		OP_EDGE_CUT,
		OP_EDGE_PATH_EXTRUDE,
		OP_EDGE_QUICK_BEVEL,
		// Face (FaceTool.UI.cs, InsetTool, quad slice).
		OP_FACE_EXTRUDE,
		OP_FACE_INSET,
		OP_FACE_DELETE,
		OP_FACE_DETACH,
		OP_FACE_EXTRACT,
		OP_FACE_COMBINE,
		OP_FACE_COLLAPSE,
		OP_FACE_FLIP,
		OP_FACE_TRIANGULATE,
		OP_FACE_QUAD_SLICE,
		OP_FACE_SUBDIVIDE,
		OP_FACE_SMOOTH,
		OP_FACE_THICKEN,
		OP_FACE_DUPLICATE,
		OP_FACE_SNAP_TO_GRID,
		OP_FACE_BRIDGE,
		OP_FACE_COPY,
		OP_FACE_PASTE,
		OP_FACE_PASTE_SPECIAL,
		// Texture (FaceTool.UI.Texture.cs).
		OP_TEXTURE_APPLY,
		OP_TEXTURE_PICK,
		OP_TEXTURE_ALIGN_WORLD,
		OP_TEXTURE_ALIGN_FACE,
		OP_TEXTURE_ALIGN_VIEW,
		OP_TEXTURE_FIT,
		OP_TEXTURE_JUSTIFY_LEFT,
		OP_TEXTURE_JUSTIFY_RIGHT,
		OP_TEXTURE_JUSTIFY_TOP,
		OP_TEXTURE_JUSTIFY_BOTTOM,
		OP_TEXTURE_JUSTIFY_CENTER,
		OP_TEXTURE_SET_PARAMETERS,
		OP_TEXTURE_SHIFT_LEFT,
		OP_TEXTURE_SHIFT_RIGHT,
		OP_TEXTURE_SHIFT_UP,
		OP_TEXTURE_SHIFT_DOWN,
		OP_TEXTURE_ROTATE_CW,
		OP_TEXTURE_ROTATE_CCW,
		OP_TEXTURE_WRAP,
		OP_TEXTURE_HOTSPOT,
		OP_TEXTURE_GENERATE,
		OP_TEXTURE_SCALE_U_UP,
		OP_TEXTURE_SCALE_U_DOWN,
		OP_TEXTURE_SCALE_V_UP,
		OP_TEXTURE_SCALE_V_DOWN,
		OP_TEXTURE_FAST,
		OP_TEXTURE_EDIT_HOTSPOTS,
		OP_REPLACE_MATERIAL,
		// Object (ObjectSelection.UI.cs, MirrorTool, BooleanTool).
		OP_OBJECT_MERGE,
		OP_OBJECT_SEPARATE,
		OP_OBJECT_FLIP,
		OP_OBJECT_MIRROR_X,
		OP_OBJECT_MIRROR_Y,
		OP_OBJECT_MIRROR_Z,
		OP_OBJECT_MIRROR_COPY,
		OP_OBJECT_CENTER_ORIGIN,
		OP_OBJECT_SET_ORIGIN_TO_PIVOT,
		OP_OBJECT_BAKE_SCALE,
		OP_OBJECT_CLEANUP,
		OP_OBJECT_UNION,
		OP_OBJECT_SUBTRACT,
		OP_OBJECT_INTERSECT,
		OP_OBJECT_CONVERT,
		OP_OBJECT_MERGE_BY_EDGE,
		OP_OBJECT_ALIGN_TO_NORMAL,
		OP_OBJECT_BAKE_STATIC,
		OP_OBJECT_LIGHTMAP_UV2,
		OP_OBJECT_CLEAR_LIGHTMAP_UV2,
		OP_OBJECT_EXPORT,
		OP_OBJECT_IMPORT,
		OP_ANALYZE_MAP,
		OP_ANALYZE_HIDDEN_FACES,
		OP_ANALYZE_NODRAW_HIDDEN,
		OP_TOGGLE_SELECTION_BOUNDS,
		OP_PIVOT_PREVIOUS,
		OP_PIVOT_NEXT,
		OP_PIVOT_CLEAR,
		OP_PIVOT_CENTER,
		OP_PIVOT_WORLD_ORIGIN,
		// Work plane (s&box scene work plane: scene.workplane, scene.workplane-reset).
		OP_WORKPLANE_FROM_FACE,
		OP_WORKPLANE_RESET,
		// Clip (ClipTool.cs).
		OP_CLIP_APPLY,
		OP_CLIP_CYCLE_KEEP,
		// Paint (VertexPaintTool.cs).
		OP_PAINT_FILL,
		OP_PAINT_INVERT,
		OP_PAINT_RESET,
		OP_MAX,
	};

	// What dragging in the viewport does to the selected elements: the transform gizmo, moving the
	// gizmo's pivot, box handles that resize the selection, or handles that shear it (s&box MoveMode).
	enum MoveMode {
		MOVE_TRANSFORM,
		MOVE_PIVOT,
		MOVE_RESIZE,
		MOVE_SHEAR,
		MOVE_MAX,
	};

	// How a transform treats the texture of the moved faces (s&box TextureLockTransform): rotating
	// follows Texture Lock, scaling Lock Scale, and moving elements Lock Component.
	enum TextureTransform {
		TEXTURE_MOVE,
		TEXTURE_ROTATE,
		TEXTURE_SCALE,
	};

	// Which meshes and elements the brushes may change (s&box PaintLimitMode / DisplaceLimitMode).
	enum BrushLimit {
		BRUSH_LIMIT_EVERYTHING, // Any mapping mesh under the cursor.
		BRUSH_LIMIT_OBJECTS, // The selected mapping meshes.
		BRUSH_LIMIT_FACES, // The faces, edges or vertices selected before switching to the brush.
		BRUSH_LIMIT_EDGES,
		BRUSH_LIMIT_VERTICES,
	};

	// s&box BrushReferenceDistance (500 inches): with Scale With Distance, the radius is the size
	// the brush has at this camera distance.
	static constexpr real_t BRUSH_REFERENCE_DISTANCE = 12.7;

private:
	friend class MappingGizmoPlugin;
	friend class MappingFastTextureDialog;
	friend class MappingMaterialPalette;
	friend class MappingAutomation;

	Ref<MappingGizmoPlugin> gizmo_plugin;

	// UI.
	Button *toggle = nullptr;
	Button *layout_button = nullptr;
	ScrollContainer *scroll = nullptr;
	VBoxContainer *panel = nullptr;
	Button *tool_buttons[TOOL_MAX] = {};
	VBoxContainer *sections[TOOL_MAX] = {};
	VBoxContainer *selection_section = nullptr;
	HashMap<int, Button *> op_buttons;
	Label *status = nullptr;
	Label *grid_label = nullptr;
	CheckBox *texture_lock = nullptr;
	CheckBox *texture_lock_scale = nullptr;
	CheckBox *texture_lock_component = nullptr;
	CheckBox *vertex_snapping = nullptr;
	HBoxContainer *move_mode_row = nullptr;
	Button *move_mode_buttons[MOVE_MAX] = {};
	OptionButton *pivot_space = nullptr;
	SpinBox *pivot_position[3] = {};
	CheckBox *treat_as_one = nullptr;
	// Selection options (s&box MeshTool.Toolbar).
	CheckBox *select_through = nullptr;
	CheckBox *lasso_partial = nullptr;
	CheckBox *selection_overlay = nullptr;
	CheckBox *backface_selection = nullptr;
	CheckBox *similar_normal = nullptr;
	CheckBox *similar_material = nullptr;
	// Panel checkboxes kept in the project's editor metadata, by key (s&box EditorCookie).
	HashMap<String, CheckBox *> saved_options;
	// Paste Special (s&box ScenePasteSpecialDialog).
	SpinBox *paste_copies = nullptr;
	SpinBox *paste_offset[3] = {};
	SpinBox *paste_rotation[3] = {};
	CheckBox *paste_center_original = nullptr;
	CheckBox *paste_relative = nullptr;
	CheckBox *paste_group = nullptr;
	SpinBox *normal_angle = nullptr;
	// Block tool.
	OptionButton *block_mode = nullptr; // Box shapes, or the polygon, wall and cable drawing tools.
	OptionButton *block_shape = nullptr;
	SpinBox *block_sides = nullptr;
	SpinBox *block_height = nullptr;
	SpinBox *block_wall = nullptr;
	// Operation parameters.
	SpinBox *op_distance = nullptr;
	SpinBox *op_segments = nullptr;
	SpinBox *weld_distance = nullptr;
	SpinBox *slice_x = nullptr;
	SpinBox *slice_y = nullptr;
	// Clip tool.
	OptionButton *clip_keep = nullptr;
	CheckBox *clip_cap = nullptr;
	// Texture tool.
	EditorResourcePicker *active_material = nullptr;
	EditorResourcePicker *replace_material = nullptr;
	SpinBox *tex_scale_u = nullptr;
	SpinBox *tex_scale_v = nullptr;
	SpinBox *tex_offset_u = nullptr;
	SpinBox *tex_offset_v = nullptr;
	SpinBox *tex_rotation = nullptr;
	SpinBox *tex_shift_step = nullptr;
	SpinBox *tex_rotate_step = nullptr;
	SpinBox *fit_repeat_u = nullptr;
	SpinBox *fit_repeat_v = nullptr;
	SpinBox *hotspot_columns = nullptr;
	SpinBox *hotspot_rows = nullptr;
	CheckBox *hotspot_rotation = nullptr;
	CheckBox *hotspot_use_active = nullptr;
	MappingMaterialPalette *palette = nullptr;
	MappingHotspotEditor *hotspot_editor = nullptr;
	MappingFastTextureDialog *fast_texture = nullptr;
	CheckBox *show_selection_bounds = nullptr;
	// Modal tools.
	VBoxContainer *modal_section = nullptr;
	Label *modal_title = nullptr;
	Label *modal_help = nullptr;
	SpinBox *modal_width = nullptr;
	SpinBox *modal_segments = nullptr;
	CheckBox *modal_measure_width = nullptr;
	CheckBox *modal_round = nullptr;
	CheckBox *modal_soft = nullptr;
	SpinBox *modal_steps = nullptr;
	SpinBox *modal_twist = nullptr;
	SpinBox *modal_from_bend = nullptr;
	SpinBox *modal_to_bend = nullptr;
	CheckBox *modal_loop = nullptr;
	SpinBox *modal_height = nullptr;
	SpinBox *modal_thickness = nullptr;
	OptionButton *modal_alignment = nullptr;
	SpinBox *modal_radius = nullptr;
	SpinBox *modal_sides = nullptr;
	SpinBox *modal_detail = nullptr;
	SpinBox *modal_slack = nullptr;
	CheckBox *modal_caps = nullptr;
	CheckBox *modal_offset_surface = nullptr;
	Button *modal_apply_button = nullptr;
	// Brushes.
	Ref<PolygonMeshBrush> brush;
	OptionButton *paint_mode = nullptr;
	ColorPickerButton *paint_color = nullptr;
	HBoxContainer *paint_color_row = nullptr;
	VBoxContainer *paint_blend_box = nullptr;
	OptionButton *paint_layer = nullptr;
	CheckBox *paint_layer_only = nullptr;
	OptionButton *fill_mode = nullptr;
	VBoxContainer *fill_noise_box = nullptr;
	SpinBox *fill_noise_scale = nullptr;
	SpinBox *fill_noise_seed = nullptr;
	SpinBox *fill_noise_contrast = nullptr;
	VBoxContainer *fill_occlusion_box = nullptr;
	SpinBox *fill_occlusion_radius = nullptr;
	VBoxContainer *fill_curvature_box = nullptr;
	SpinBox *fill_curvature_angle = nullptr;
	OptionButton *displace_mode = nullptr;
	OptionButton *displace_normal = nullptr;
	OptionButton *displace_flatten = nullptr;
	SpinBox *brush_radius = nullptr;
	SpinBox *brush_strength = nullptr;
	SpinBox *brush_hardness = nullptr;
	OptionButton *brush_limit = nullptr;
	Label *brush_limit_label = nullptr;
	CheckBox *brush_limit_material = nullptr;
	CheckBox *brush_backfacing = nullptr;
	CheckBox *brush_scale_distance = nullptr;
	CheckBox *brush_show_vertices = nullptr;
	SpinBox *lightmap_texel = nullptr;

	Tool tool = TOOL_OBJECT;
	bool updating_ui = false;
	ObjectID last_edited;

	// Element editing state for the gizmo drag (MappingGizmoPlugin).
	// The point rotating and scaling turn about, and the shear handles sit on (s&box SelectionPivot).
	// Until it is installed by hand the gizmo sits on the selection. Once installed it is a world
	// position that follows translations of the selection and stays put when the selection turns or
	// scales. It is dropped when the selection changes.
	struct Pivot {
		bool installed = false;
		Vector3 position;
		int index = 0; // Which of MappingMoveModes::pivot_positions() Previous and Next last chose.
	} pivot;
	MoveMode move_mode = MOVE_TRANSFORM;

	struct DragState {
		bool active = false;
		ObjectID node;
		Array before; // [materials, data]
		LocalVector<Vector3> start_positions;
		HashMap<int, Transform3D> start_xforms;
		HashMap<int, PolygonMesh::TextureParameters> start_texture;
		bool extruded = false;
		Vector3 gizmo_origin; // World position of the transform gizmo when the drag began.
		Pivot pivot_before;
		HashSet<int> moved_vertices;
	} drag;
	struct PivotDrag {
		bool active = false;
		Pivot before;
		Vector3 start; // Where the gizmo was when the drag began.
	} pivot_drag;
	// A resize or shear drag in progress: the selection is transformed from its start state.
	struct ModeDrag {
		bool active = false;
		ObjectID node;
		ObjectID camera;
		Array before;
		LocalVector<Vector3> start_positions;
		Vector<int> vertices;
		HashMap<int, PolygonMesh::TextureParameters> start_texture;
		Basis basis; // Axes of the box or shear handles, world space.
		AABB box; // The selection in the space of basis, at the start.
		HashSet<int> moved_vertices;
		int handle = -1; // Resize: the face dragged (see MappingModalTool::resize_box). Shear: constraint axis * 3 + shear axis.
		Vector3 grab_point; // World position of the handle when it was grabbed.
		Vector3 axis; // World direction the handle slides along.
		real_t grab_offset = 0; // Where the mouse ray was along the axis when the handle was grabbed.
		real_t amount = 0; // Resize: the new size along the axis. Shear: how far the handle has moved.
		bool changed = false;
	} mode_drag;
	bool pivot_picking = false; // Space is held in the pivot mode.
	bool snap_target_valid = false;
	Vector3 snap_target; // World position of the vertex a drag snaps to.
	bool pivot_pick_valid = false;
	Vector3 pivot_pick; // World position the pivot would take while Space is held.
	// Element ids under the current gizmo drag, with the vertices each one moves.
	Vector<int> element_vertices(const Ref<PolygonMesh> &p_mesh, int p_id) const;
	Transform3D element_transform(const Ref<PolygonMesh> &p_mesh, int p_id) const;

	// Editor-only hidden faces per node (s&box hidden faces).
	HashMap<ObjectID, HashSet<int>> hidden_faces;

	// Lasso selection (s&box EditorTool lasso: Alt+Shift+drag adds, Alt+Ctrl+drag removes).
	struct Lasso {
		bool active = false;
		bool remove = false;
		ObjectID camera;
		Vector<Vector2> points;
	} lasso;

	// Element selection kept per node and element type while another tool is active, restored when
	// the element tool is picked again (s&box SelectionTool.PreviousSelections).
	struct StoredSelection {
		int element_count = 0; // The ids are only reused while the mesh has this many elements.
		Vector<int> ids;
	};
	HashMap<ObjectID, StoredSelection> previous_selections[3];

	// Element selection changes become undo steps (s&box "Update Selection" undo scopes). The last
	// recorded state is compared every frame; mesh edits and tool switches re-sync it silently.
	struct SelectionRecord {
		ObjectID node;
		Tool tool = TOOL_OBJECT;
		uint64_t mesh_version = 0;
		Vector<int> ids;
	} selection_record;
	// World transforms of the selected nodes when last polled: an installed pivot is a world position, so a move of a
	// node (the editor's own transform gizmo, a script) would leave it behind.
	HashMap<ObjectID, Transform3D> pivot_node_transforms;
	bool selection_restoring = false;

	// Viewport tool state.
	struct ToolDrag {
		bool active = false;
		ObjectID camera;
		Vector3 start;
		Vector3 end;
		Vector3 view_normal; // Ortho view axis for block/clip, zero in perspective.
		Vector2 screen_start;
		Vector2 screen_end;
	} tool_drag;
	bool clip_ready = false;
	// Block tool adjust stage (s&box BlockEditor): the drawn box waits with resize handles.
	struct PendingBlock {
		bool active = false;
		AABB bounds;
		int handle = -1; // Face being resized, see MappingModalTool::resize_box().
		ObjectID camera;
		real_t handle_offset = 0;
	} pending_block;

	// Modal tool state (mapping_modal.cpp).
	MappingModalTool modal;
	ObjectID modal_node; // The mesh a bevel, bridge or edge cut changes.
	Array modal_before; // Its state before the tool started.
	uint64_t modal_preview_version = 0; // Topology version after the last preview was applied.
	Ref<PolygonMesh> modal_preview; // Drawing tools: the shape so far.
	String modal_error;
	// What the mirror tool shows reflected: meshes with their world transforms.
	struct MirrorSource {
		Ref<PolygonMesh> mesh;
		Transform3D transform;
	};
	Vector<MirrorSource> mirror_sources;
	bool modal_updating = false;
	bool modal_hover_valid = false;
	Vector3 modal_hover; // World space.
	ObjectID modal_hover_camera;
	Vector3 modal_hover_normal; // Mirror tool: the normal of the plane the hovered point lies on.
	bool modal_dragging = false;
	Vector2 modal_drag_mouse;
	real_t modal_drag_value = 0;
	real_t modal_drag_scale = 0;
	Plane clip_plane_world;
	Vector3 clip_points[2];

	// Brush state.
	bool brushing = false;
	ObjectID brush_node;
	Array brush_before;
	ObjectID hover_camera;
	ObjectID hover_node;
	Vector3 hover_hit;
	Vector3 hover_normal;
	bool hover_valid = false;
	// Element limit captured from the selection when switching to a brush tool.
	ObjectID limit_node;
	Vector<int> limit_faces;
	Vector<Vector2i> limit_edges;
	Vector<int> limit_vertices;
	// Middle-drag brush adjustment (s&box: Shift adjusts the radius, Ctrl strength and hardness).
	enum BrushAdjust {
		ADJUST_NONE,
		ADJUST_RADIUS,
		ADJUST_STRENGTH_HARDNESS,
	};
	BrushAdjust adjusting = ADJUST_NONE;
	Vector2 adjust_mouse;
	Vector2 mouse_pos;
	ObjectID mouse_camera;

	// Selection and targets.
	PolygonMeshInstance3D *get_edited() const;
	Vector<PolygonMeshInstance3D *> get_selected_meshes() const;
	Vector<Node3D *> get_mirror_roots() const;
	MeshInstance3D *get_convertible() const;
	Ref<EditorNode3DGizmo> get_gizmo(PolygonMeshInstance3D *p_node) const;
	Vector<int> get_selection_ids() const;
	void set_selection_ids(PolygonMeshInstance3D *p_node, const Vector<int> &p_ids);
	Vector<int> get_selected_vertices() const;
	Vector<Vector2i> get_selected_edges() const;
	Vector<int> get_selected_faces() const;
	// The selection in click order (get_selection_ids() sorts it).
	Vector<int> get_ordered_selection_ids() const;
	// Element ids of the current tool without the hidden ones.
	Vector<int> drop_hidden_ids(const PolygonMeshInstance3D *p_node, const Vector<int> &p_ids) const;
	void select_vertices(const Vector<int> &p_vertices);
	void select_edges(const Vector<Vector2i> &p_edges);
	void select_faces(const Vector<int> &p_faces);
	bool is_face_hidden(const PolygonMeshInstance3D *p_node, int p_face) const;
	const HashSet<int> *get_hidden_faces(const PolygonMeshInstance3D *p_node) const;
	static int element_kind(Tool p_tool); // MappingSelection::ElementKind of an element tool, or -1.
	int get_element_count(const Ref<PolygonMesh> &p_mesh, Tool p_tool) const;
	void store_previous_selection(PolygonMeshInstance3D *p_node, Tool p_tool);
	bool restore_previous_selection(PolygonMeshInstance3D *p_node, Tool p_tool);
	// Selection undo.
	void sync_selection_record();
	void poll_selection_record();
	void poll_pivot_nodes();
	void _set_element_selection(Object *p_node, int p_tool, const Vector<int> &p_ids);
	// Lasso.
	void finish_lasso();
	// Path between the two selected elements, or from the selected one to p_target (s&box select path).
	bool select_path(int p_target = -1);
	// The construction plane drawing tools place points on: the horizontal ground or surface height by
	// default, or a plane picked from a face (s&box SceneEditorSession.WorkPlane). Not saved.
	bool work_plane_active = false;
	Transform3D work_plane; // Y is the plane normal, the origin lies on the plane.
	void set_work_plane_from_face();
	void reset_work_plane();
	// Export of the selected meshes to a glTF or Wavefront OBJ file (s&box MeshExportDialog) and import
	// of mesh files as new editable meshes (s&box Utility.ImportPolygonMesh). Dialogs are made on first use.
	EditorFileDialog *export_dialog = nullptr;
	EditorFileDialog *import_dialog = nullptr;
	void export_selected_meshes();
	void import_meshes();
public:
	// Dialog results; also called by the editor probe.
	void _export_file_selected(const String &p_path);
	void _import_file_selected(const String &p_path);

private:
	// Map analysis (mapping_analysis.h): cost report, hidden faces, painting them nodraw.
	Label *analysis_report = nullptr;
	Vector<MappingAnalysis::Source> get_analysis_sources(Vector<PolygonMeshInstance3D *> *r_nodes = nullptr, bool p_visible_only = false) const;
	void analyze_map();
	int find_hidden_faces(bool p_paint); // The number of hidden faces found.
	// Decals: with Place Decal on, a click on a face adds a Decal lying on it (mapping_decal.h).
	CheckBox *decal_place = nullptr;
	CheckBox *decal_fit = nullptr;
	SpinBox *decal_size = nullptr;
	SpinBox *decal_depth = nullptr;
	AfterGUIInput decal_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	static String describe_connect_failure(PolygonMesh::ConnectVerticesResult p_result);
	void select_faces_by_normal(const Vector<int> &p_seeds, bool p_add);
	void update_hidden_faces(PolygonMeshInstance3D *p_node);

	// Undo helpers.
	static Array mesh_state(const Ref<PolygonMesh> &p_mesh);
	static void restore_state(const Ref<PolygonMesh> &p_mesh, const Array &p_state);
	void commit_mesh_change(PolygonMeshInstance3D *p_node, const Array &p_before, const String &p_name, const Pivot *p_pivot_before = nullptr);
	void commit_mesh_changes(const Vector<PolygonMeshInstance3D *> &p_nodes, const Vector<Array> &p_before, const String &p_name);

	// Picking (screen space, node local results).
	int pick_face(PolygonMeshInstance3D *p_node, Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_hit = nullptr, bool p_skip_hidden = true) const;
	bool is_backfacing(const PolygonMeshInstance3D *p_node, const Camera3D *p_camera, const Vector<int> &p_faces) const;
	int pick_vertex(PolygonMeshInstance3D *p_node, Camera3D *p_camera, const Vector2 &p_pos) const;
	int pick_edge(PolygonMeshInstance3D *p_node, Camera3D *p_camera, const Vector2 &p_pos) const;
	PolygonMeshInstance3D *pick_mesh(Camera3D *p_camera, const Vector2 &p_pos, int *r_face, Vector3 *r_hit) const;

	// Grid.
	real_t get_grid_step() const;
	void set_grid_step(real_t p_step);
	Vector3 snap(const Vector3 &p_point) const;
	bool is_snap_active() const;

	// UI.
	void _tool_pressed(int p_tool);
	void set_tool(Tool p_tool);
	void toggled(bool p_enabled);
	void selection_changed();
	void history_changed();
	void apply_hammer_layout();
	void update_status();
	void update_texture_fields();
	void filesystem_selection_changed();
	// The material's authored hotspot rectangles, or the Columns x Rows grid when it has none.
	Vector<Rect2> get_hotspot_rects(const Ref<Material> &p_material) const;
	void open_fast_texture();
	Ref<Material> get_fast_texture_material() const;
	bool get_planar_axes(PolygonMeshInstance3D *p_node, Vector3 &r_u, Vector3 &r_v) const;
	// The selected faces' outlines in UV space after mapping them into p_rect (preview only).
	Vector<Vector<Vector2>> preview_fast_texture(const Rect2 &p_rect, PolygonMesh::FastTextureMapping p_mode, int p_flags, const Vector2 &p_repeat) const;
	void _update_theme();
	void _build_ui();
	Button *add_op_button(VBoxContainer *p_section, Operation p_op, const String &p_text, const String &p_tooltip, const String &p_shortcut = String());

	// Operations (mapping_operations.cpp).
	void run_operation(int p_op);
	void run_selection_operation(Operation p_op);
	void run_mesh_operation(Operation p_op);
	void run_texture_operation(Operation p_op);
	void run_object_operation(Operation p_op);
	void convert_selected();

	// Viewport tools (mapping_tools.cpp).
	AfterGUIInput block_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	AfterGUIInput clip_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	AfterGUIInput texture_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	AfterGUIInput brush_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	void configure_brush();
	real_t brush_world_radius(Camera3D *p_camera, const Vector3 &p_hit) const;
	PolygonMeshInstance3D *brush_target(Camera3D *p_camera, const Vector2 &p_pos, int *r_face, Vector3 *r_hit) const;
	Vector<PolygonMeshInstance3D *> brush_fill_targets() const;
	Array brush_occluders() const;
	void brush_fill(Operation p_op);
	void update_brush_limit_label();
	void update_brush_ui();
	bool ray_to_work_plane(Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_point, Vector3 *r_view_normal) const;
	void create_block(const AABB &p_bounds);
	// A primitive filling p_bounds (world space) as a new node, shape as in the Block tool's list.
	PolygonMeshInstance3D *create_primitive(int p_shape, const AABB &p_bounds, int p_sides, real_t p_wall, const Ref<Material> &p_material);
	void apply_clip();
	void brush_stroke(Camera3D *p_camera, const Vector2 &p_pos, bool p_invert, bool p_smooth);
	void finish_brush(bool p_cancel);
	void draw_grid(Control *p_overlay, Camera3D *p_camera);
	void draw_work_plane(Control *p_overlay, Camera3D *p_camera);
	void draw_elements(Control *p_overlay, Camera3D *p_camera);
	void draw_tools(Control *p_overlay, Camera3D *p_camera);
	void draw_lasso(Control *p_overlay, Camera3D *p_camera);
	void draw_selection_bounds(Control *p_overlay, Camera3D *p_camera);
	// Block tool adjust stage.
	void confirm_pending_block();
	int pick_block_handle(Camera3D *p_camera, const Vector2 &p_pos) const;

	// Modal tools (mapping_modal.cpp).
	void start_modal(MappingModalTool::Mode p_mode);
	// Block tool drawing modes: start the polygon, wall or cable tool at a click.
	bool start_drawing(Camera3D *p_camera, const Vector2 &p_pos);
	void apply_modal();
	void cancel_modal();
	void modal_settings_from_ui();
	void refresh_modal_preview();
	void update_modal_ui();
	void _modal_value_changed(double p_value);
	void _modal_toggled(bool p_pressed);
	void _modal_item_selected(int p_index);
	void _block_mode_selected(int p_index);
	AfterGUIInput modal_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	bool modal_hover_point(Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_point);
	void draw_modal(Control *p_overlay, Camera3D *p_camera);
	// Alt+arrows: rotate the selection, Alt+Shift+arrows: rotate a copy (s&box NudgeRotation).
	void rotate_selection(Camera3D *p_camera, const Vector2 &p_direction, bool p_duplicate);

	// Copies (mapping_copies.cpp): select similar, the face clipboard and Paste Special, the mirror tool.
	void select_similar_meshes();
	void copy_faces();
	void paste_faces(bool p_special);
	bool start_mirror();
	void apply_mirror(const Plane &p_plane);
	// The plane the mirror tool shows or applies: the placed line, or the placed point and the cursor.
	bool get_mirror_plane(Plane &r_plane) const;
	void draw_mirror(Control *p_overlay, Camera3D *p_camera);
	void quick_bevel();
	void draw_bad_faces(Control *p_overlay, Camera3D *p_camera);
	void persist_option(CheckBox *p_check, const String &p_key);
	void load_options();
	void _option_toggled(bool p_pressed, const String &p_key);

	// Move modes, pivot and vertex snapping (mapping_moves.cpp).
	void set_move_mode(MoveMode p_mode);
	void _move_mode_pressed(int p_mode);
	bool get_selection_bounds(AABB &r_box) const; // World space, of the selected elements or meshes.
	Vector3 get_pivot_position() const; // The installed pivot, else the center of the selection.
	void set_pivot(const Pivot &p_pivot);
	void _set_pivot(bool p_installed, const Vector3 &p_position, int p_index);
	void _sync_pivot_nodes();
	void reset_pivot();
	void commit_pivot(const Pivot &p_before, const String &p_name);
	void run_pivot_operation(Operation p_op);
	void translate_selection(const Vector3 &p_world_delta, const String &p_name);
	void update_pivot_fields();
	void _pivot_position_changed(double p_value);
	bool find_snap_vertex(Camera3D *p_camera, const Vector2 &p_pos, const HashSet<int> &p_excluded, Vector3 *r_vertex) const;
	// The transform gizmo is dragged while the pivot mode is on: move the pivot instead of the elements.
	void drag_pivot(PolygonMeshInstance3D *p_node, int p_id, const Transform3D &p_transform);
	void commit_pivot_drag(bool p_cancel);
	// A translation of the elements dragged with the transform gizmo, snapped to a vertex under the cursor when vertex snapping is on.
	Vector3 snap_translation(const Vector3 &p_world_delta);
	HashMap<int, PolygonMesh::TextureParameters> get_start_texture(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_vertices) const;
	bool is_texture_locked(TextureTransform p_transform) const;
	void restore_unlocked_textures(const Ref<PolygonMesh> &p_mesh, const HashMap<int, PolygonMesh::TextureParameters> &p_start, TextureTransform p_transform) const;
	Basis get_mode_basis() const;
	AfterGUIInput move_mode_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	AfterGUIInput pivot_input(Camera3D *p_camera, const Ref<InputEvent> &p_event);
	bool pick_pivot_target(Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_target) const;
	AABB get_basis_bounds(const Basis &p_basis) const; // The selected elements in the space of p_basis.
	void begin_mode_drag(Camera3D *p_camera, int p_handle, const Vector2 &p_pos);
	void update_mode_drag(Camera3D *p_camera, const Vector2 &p_pos);
	void finish_mode_drag(bool p_cancel);
	void draw_move_modes(Control *p_overlay, Camera3D *p_camera);

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	static MappingEditorPlugin *singleton;
	static MappingEditorPlugin *get_singleton() { return singleton; }

	Tool get_tool() const { return tool; }
	bool is_select_through() const;
	bool is_lasso_partial() const;
	bool is_backface_selection() const;
	Ref<Material> get_active_material() const;
	void set_active_material(const Ref<Material> &p_material);
	// Apply UVs from the Fast Texture Tool to the selected faces, undoable.
	void apply_fast_texture(const Rect2 &p_rect, PolygonMesh::FastTextureMapping p_mode, int p_flags, const Vector2 &p_repeat);
	PolygonMeshInstance3D *get_edited_mesh() const { return get_edited(); }
	Vector<int> get_selected_face_ids() const { return get_selected_faces(); }
	const MappingModalTool &get_modal_tool() const { return modal; }
	bool is_mapping_enabled() const;
	bool is_element_mode() const { return tool == TOOL_VERTEX || tool == TOOL_EDGE || tool == TOOL_FACE || tool == TOOL_TEXTURE; }

	// Creates a PolygonMeshInstance3D from a primitive, undoable. Used by the block tool and tests.
	PolygonMeshInstance3D *add_mesh_node(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const String &p_name);
	static Transform3D primitive_placement(const Transform3D &p_camera, const Transform3D &p_root, bool p_snap, real_t p_step);
	// Hammer default: 4 viewports with Perspective, Top, Front and Side views.
	static Dictionary make_hammer_layout_state(const Dictionary &p_current);

	String get_plugin_name() const override { return "Mapping"; }
	AfterGUIInput forward_3d_gui_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) override;
	void forward_3d_force_draw_over_viewport(Control *p_overlay) override;
	void edit(Object *p_object) override {}
	bool handles(Object *p_object) const override { return false; }
	void clear() override;

	MappingEditorPlugin();
	~MappingEditorPlugin();
};
