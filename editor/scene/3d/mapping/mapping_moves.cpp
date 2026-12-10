// Move modes of the mapping editor: moving the pivot, resizing and shearing the selected
// elements, and snapping drags to vertices.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/
// (Tools/SelectionPivot.cs, Tools/PivotButtonsWidget.cs, Tools/MoveModeToolBar.cs, MoveModes/*.cs,
// Tools/MeshTool.Toolbar.cs, Tools/ObjectSelection.UI.cs SetOriginToPivot).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "core/math/geometry_2d.h"
#include "core/object/callable_mp.h"
#include "editor/editor_interface.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "editor/settings/editor_settings.h"
#include "editor/themes/editor_scale.h"
#include "scene/3d/camera_3d.h"
#include "scene/gui/button.h"
#include "scene/gui/check_box.h"
#include "scene/gui/option_button.h"
#include "scene/gui/spin_box.h"
#include "scene/resources/font.h"

static const Color pivot_color(1.0, 0.85, 0.2);

static void _line(Control *p_overlay, Camera3D *p_camera, const Vector3 &p_a, const Vector3 &p_b, const Color &p_color, real_t p_width) {
	if (p_camera->is_position_behind(p_a) || p_camera->is_position_behind(p_b)) {
		return;
	}
	p_overlay->draw_line(p_camera->unproject_position(p_a), p_camera->unproject_position(p_b), p_color, p_width, true);
}

// The world length of p_pixels on screen at p_point, so handles keep their size however far away they are.
static real_t _pixel_size(Camera3D *p_camera, const Vector3 &p_point, real_t p_pixels) {
	Vector3 forward = -p_camera->get_global_transform().basis.get_column(2);
	real_t depth = MAX(forward.dot(p_point - p_camera->get_global_transform().origin), real_t(0.01));
	Vector2 screen = p_camera->unproject_position(p_point);
	return p_camera->project_position(screen + Vector2(p_pixels, 0), depth).distance_to(p_camera->project_position(screen, depth));
}

static Color _axis_color(int p_axis) {
	static const Color colors[3] = { Color(0.96, 0.2, 0.32), Color(0.53, 0.84, 0.01), Color(0.16, 0.55, 0.96) };
	return colors[p_axis];
}

// Shear handles: an arrow along each axis of the basis ends in a cross bar along each of the other
// two axes. Dragging a bar slides the selection along it, further the further along the arrow.
static constexpr int SHEAR_HANDLES = 9;
static constexpr real_t SHEAR_ARROW_PIXELS = 60;
static constexpr real_t SHEAR_BAR_PIXELS = 14;

static bool _shear_handle_valid(int p_handle) {
	return p_handle / 3 != p_handle % 3;
}

static Vector3 _shear_tip(Camera3D *p_camera, const Vector3 &p_origin, const Basis &p_basis, int p_handle) {
	return p_origin + p_basis.get_column(p_handle / 3).normalized() * _pixel_size(p_camera, p_origin, SHEAR_ARROW_PIXELS);
}

static void _shear_bar(Camera3D *p_camera, const Vector3 &p_origin, const Basis &p_basis, int p_handle, Vector3 &r_a, Vector3 &r_b) {
	Vector3 tip = _shear_tip(p_camera, p_origin, p_basis, p_handle);
	Vector3 half = p_basis.get_column(p_handle % 3).normalized() * _pixel_size(p_camera, tip, SHEAR_BAR_PIXELS);
	r_a = tip - half;
	r_b = tip + half;
}

static int _pick_shear_handle(Camera3D *p_camera, const Vector2 &p_pos, const Vector3 &p_origin, const Basis &p_basis) {
	int best = -1;
	real_t best_distance = 8 * EDSCALE;
	for (int h = 0; h < SHEAR_HANDLES; h++) {
		Vector3 a, b;
		if (!_shear_handle_valid(h)) {
			continue;
		}
		_shear_bar(p_camera, p_origin, p_basis, h, a, b);
		if (p_camera->is_position_behind(a) || p_camera->is_position_behind(b)) {
			continue;
		}
		real_t d = Geometry2D::get_closest_point_to_segment(p_pos, p_camera->unproject_position(a), p_camera->unproject_position(b)).distance_to(p_pos);
		if (d < best_distance) {
			best_distance = d;
			best = h;
		}
	}
	return best;
}

static int _pick_resize_handle(Camera3D *p_camera, const Vector2 &p_pos, const AABB &p_box, const Basis &p_basis) {
	int best = -1;
	real_t best_distance = 10 * EDSCALE;
	for (int f = 0; f < 6; f++) {
		Vector3 c = p_basis.xform(MappingModalTool::get_box_face_center(p_box, f));
		if (p_camera->is_position_behind(c)) {
			continue;
		}
		real_t d = p_camera->unproject_position(c).distance_to(p_pos);
		if (d < best_distance) {
			best_distance = d;
			best = f;
		}
	}
	return best;
}

// ---------------------------------------------------------------------------
// Selection bounds

bool MappingEditorPlugin::get_selection_bounds(AABB &r_box) const {
	bool any = false;
	auto add = [&](const Vector3 &p_point) {
		if (any) {
			r_box.expand_to(p_point);
		} else {
			r_box = AABB(p_point, Vector3());
			any = true;
		}
	};
	if (is_element_mode()) {
		PolygonMeshInstance3D *node = get_edited();
		if (node && node->get_polygon_mesh().is_valid()) {
			Transform3D xform = node->get_global_transform();
			Ref<PolygonMesh> mesh = node->get_polygon_mesh();
			for (int v : get_selected_vertices()) {
				add(xform.xform(mesh->get_vertex_position(v)));
			}
		}
	} else {
		for (PolygonMeshInstance3D *node : get_selected_meshes()) {
			if (node->get_polygon_mesh()->get_vertex_count() > 0) {
				AABB world = node->get_global_transform().xform(node->get_polygon_mesh()->get_aabb());
				add(world.position);
				add(world.position + world.size);
			}
		}
	}
	return any;
}

AABB MappingEditorPlugin::get_basis_bounds(const Basis &p_basis) const {
	AABB box;
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> vertices = get_selected_vertices();
	if (!node || node->get_polygon_mesh().is_null() || vertices.is_empty()) {
		return box;
	}
	Transform3D xform = node->get_global_transform();
	for (int i = 0; i < vertices.size(); i++) {
		Vector3 p = p_basis.xform_inv(xform.xform(node->get_polygon_mesh()->get_vertex_position(vertices[i])));
		if (i == 0) {
			box = AABB(p, Vector3());
		} else {
			box.expand_to(p);
		}
	}
	return box;
}

// The axes of the resize box and the shear handles: the node's with local space on, else the work plane's when
// it is set, else the world's.
Basis MappingEditorPlugin::get_mode_basis() const {
	PolygonMeshInstance3D *node = get_edited();
	if (node && Node3DEditor::get_singleton()->are_local_coords_enabled()) {
		return node->get_global_transform().basis.orthonormalized();
	}
	return work_plane_active ? work_plane.basis.orthonormalized() : Basis();
}

// ---------------------------------------------------------------------------
// Pivot

Vector3 MappingEditorPlugin::get_pivot_position() const {
	AABB box;
	return pivot.installed ? pivot.position : (get_selection_bounds(box) ? box.get_center() : Vector3());
}

void MappingEditorPlugin::set_pivot(const Pivot &p_pivot) {
	pivot = p_pivot;
	Node3DEditor::get_singleton()->update_transform_gizmo();
	update_pivot_fields();
	update_overlays();
}

void MappingEditorPlugin::_set_pivot(bool p_installed, const Vector3 &p_position, int p_index) {
	Pivot p;
	p.installed = p_installed;
	p.position = p_position;
	p.index = p_index;
	set_pivot(p);
}

// Selecting something else drops the pivot (s&box SelectionPivot.Reset).
void MappingEditorPlugin::reset_pivot() {
	if (pivot.installed) {
		set_pivot(Pivot());
	}
}

void MappingEditorPlugin::commit_pivot(const Pivot &p_before, const String &p_name) {
	if (p_before.installed == pivot.installed && p_before.position == pivot.position && p_before.index == pivot.index) {
		return;
	}
	Node *context = get_edited();
	if (!context) {
		Vector<PolygonMeshInstance3D *> meshes = get_selected_meshes();
		context = meshes.is_empty() ? EditorInterface::get_singleton()->get_edited_scene_root() : Object::cast_to<Node>(meshes[0]);
	}
	// The pivot is editor state: undoable, but not part of the scene.
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(p_name, UndoRedo::MERGE_DISABLE, context, false, false);
	ur->add_do_method(this, "_set_pivot", pivot.installed, pivot.position, pivot.index);
	ur->add_undo_method(this, "_set_pivot", p_before.installed, p_before.position, p_before.index);
	ur->commit_action(false);
}

void MappingEditorPlugin::run_pivot_operation(Operation p_op) {
	AABB box;
	if (!get_selection_bounds(box)) {
		return;
	}
	Pivot next = pivot;
	String name;
	switch (p_op) {
		case OP_PIVOT_PREVIOUS:
		case OP_PIVOT_NEXT: {
			// A box with no size has nothing to step between.
			if (box.size.length() <= 0) {
				return;
			}
			Vector<Vector3> positions = MappingMoveModes::pivot_positions(box);
			next.index = (pivot.index + (p_op == OP_PIVOT_NEXT ? 1 : -1) + positions.size()) % positions.size();
			next.installed = true;
			next.position = positions[next.index];
			name = p_op == OP_PIVOT_NEXT ? TTR("Cycle Pivot Next") : TTR("Cycle Pivot Previous");
		} break;
		case OP_PIVOT_CENTER:
			if (box.size.length() <= 0) {
				return;
			}
			next = { true, box.get_center(), 0 };
			name = TTR("Center Pivot");
			break;
		case OP_PIVOT_WORLD_ORIGIN:
			next = { true, Vector3(), 0 };
			name = TTR("Set Pivot To Origin");
			break;
		default:
			next = Pivot();
			name = TTR("Clear Pivot");
			break;
	}
	Pivot before = pivot;
	set_pivot(next);
	commit_pivot(before, name);
}

// ---------------------------------------------------------------------------
// Selection position fields: the center of the selection, in world space or relative to the pivot
// (s&box PivotPosition and PivotSpace).

void MappingEditorPlugin::update_pivot_fields() {
	if (!pivot_position[0]) {
		return;
	}
	AABB box;
	bool has_selection = is_element_mode() && get_selection_bounds(box);
	Vector3 position = has_selection ? box.get_center() - (pivot_space->get_selected() == 1 ? get_pivot_position() : Vector3()) : Vector3();
	updating_ui = true;
	for (int i = 0; i < 3; i++) {
		pivot_position[i]->set_value(position[i]);
		pivot_position[i]->set_editable(has_selection);
	}
	updating_ui = false;
}

void MappingEditorPlugin::_pivot_position_changed(double p_value) {
	AABB box;
	if (updating_ui || !get_selection_bounds(box)) {
		return;
	}
	Vector3 current = box.get_center() - (pivot_space->get_selected() == 1 ? get_pivot_position() : Vector3());
	Vector3 wanted(pivot_position[0]->get_value(), pivot_position[1]->get_value(), pivot_position[2]->get_value());
	translate_selection(wanted - current, TTR("Move Mapping Selection"));
}

// Moves the selected elements and an installed pivot with them.
void MappingEditorPlugin::translate_selection(const Vector3 &p_world_delta, const String &p_name) {
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> vertices = get_selected_vertices();
	if (!node || node->get_polygon_mesh().is_null() || vertices.is_empty() || p_world_delta.is_zero_approx()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Array before = mesh_state(mesh);
	Pivot pivot_before = pivot;
	Vector3 local = node->get_global_transform().affine_inverse().basis.xform(p_world_delta);
	HashMap<int, PolygonMesh::TextureParameters> start_texture = get_start_texture(mesh, vertices);
	for (int v : vertices) {
		mesh->vertices[v] += local;
	}
	restore_unlocked_textures(mesh, start_texture, TEXTURE_MOVE);
	mesh->changed();
	if (pivot.installed) {
		pivot.position += p_world_delta;
	}
	commit_mesh_change(node, before, p_name, &pivot_before);
}

// ---------------------------------------------------------------------------
// Move modes

void MappingEditorPlugin::set_move_mode(MoveMode p_mode) {
	if (p_mode != move_mode) {
		finish_mode_drag(true);
		commit_pivot_drag(true);
		pivot_picking = false;
		pivot_pick_valid = false;
	}
	move_mode = p_mode;
	for (int i = 0; i < MOVE_MAX; i++) {
		move_mode_buttons[i]->set_pressed_no_signal(i == move_mode);
	}
	Node3DEditor::get_singleton()->update_transform_gizmo();
	update_overlays();
}

void MappingEditorPlugin::_move_mode_pressed(int p_mode) {
	set_move_mode(MoveMode(p_mode));
}

HashMap<int, PolygonMesh::TextureParameters> MappingEditorPlugin::get_start_texture(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_vertices) const {
	HashMap<int, PolygonMesh::TextureParameters> parameters;
	for (int f : p_mesh->vertices_to_faces(p_vertices, false)) {
		parameters[f] = p_mesh->get_face_texture_parameters(f);
	}
	return parameters;
}

// s&box SelectionTool.ShouldLockTexture: rotating follows Texture Lock, scaling Lock Scale and moving
// elements Lock Component.
bool MappingEditorPlugin::is_texture_locked(TextureTransform p_transform) const {
	CheckBox *option = p_transform == TEXTURE_SCALE ? texture_lock_scale : (p_transform == TEXTURE_MOVE ? texture_lock_component : texture_lock);
	return !option || option->is_pressed();
}

// Texture lock off: the projection stays fixed in place while the geometry moves.
void MappingEditorPlugin::restore_unlocked_textures(const Ref<PolygonMesh> &p_mesh, const HashMap<int, PolygonMesh::TextureParameters> &p_start, TextureTransform p_transform) const {
	if (is_texture_locked(p_transform)) {
		return;
	}
	for (const KeyValue<int, PolygonMesh::TextureParameters> &E : p_start) {
		if (E.key < p_mesh->get_face_count()) {
			p_mesh->set_face_texture_parameters(E.key, E.value);
		}
	}
}

// The closest vertex of the face under the cursor, within a few pixels of it (s&box GetClosestVertex).
bool MappingEditorPlugin::find_snap_vertex(Camera3D *p_camera, const Vector2 &p_pos, const HashSet<int> &p_excluded, Vector3 *r_vertex) const {
	int face = -1;
	PolygonMeshInstance3D *node = pick_mesh(p_camera, p_pos, &face, nullptr);
	if (!node) {
		return false;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Transform3D xform = node->get_global_transform();
	real_t best = MappingMoveModes::VERTEX_SNAP_DISTANCE * EDSCALE;
	bool found = false;
	for (int v : mesh->get_face_vertices(face)) {
		Vector3 world = xform.xform(mesh->get_vertex_position(v));
		if ((node == get_edited() && p_excluded.has(v)) || p_camera->is_position_behind(world)) {
			continue;
		}
		real_t d = p_camera->unproject_position(world).distance_to(p_pos);
		if (d < best) {
			best = d;
			*r_vertex = world;
			found = true;
		}
	}
	return found;
}

// Dragging elements with the transform gizmo: with vertex snapping on, the gizmo jumps to a vertex
// under the cursor along the axes it is dragged on (s&box PositionMode).
Vector3 MappingEditorPlugin::snap_translation(const Vector3 &p_world_delta) {
	snap_target_valid = false;
	Camera3D *camera = Object::cast_to<Camera3D>(ObjectDB::get_instance(mouse_camera));
	Vector3 target;
	if (!vertex_snapping->is_pressed() || !camera || !find_snap_vertex(camera, mouse_pos, drag.moved_vertices, &target)) {
		return p_world_delta;
	}
	snap_target_valid = true;
	snap_target = target;
	Basis basis = Node3DEditor::get_singleton()->are_local_coords_enabled() ? Node3DEditor::get_singleton()->get_gizmo_transform().basis.orthonormalized() : Basis();
	return MappingMoveModes::snap_move_to_vertex(drag.gizmo_origin, p_world_delta, target, basis);
}

// In the pivot mode the gizmo carries the pivot, not the elements. Only translations count:
// turning or scaling the pivot means nothing.
void MappingEditorPlugin::drag_pivot(PolygonMeshInstance3D *p_node, int p_id, const Transform3D &p_transform) {
	Transform3D start = element_transform(p_node->get_polygon_mesh(), p_id);
	if (!p_transform.basis.is_equal_approx(start.basis)) {
		return;
	}
	if (!pivot_drag.active) {
		pivot_drag.active = true;
		pivot_drag.before = pivot;
		pivot_drag.start = Node3DEditor::get_singleton()->get_gizmo_transform().origin;
	}
	Pivot next = pivot;
	next.installed = true;
	next.position = pivot_drag.start + p_node->get_global_transform().basis.xform(p_transform.origin - start.origin);
	pivot = next;
	update_overlays();
}

void MappingEditorPlugin::commit_pivot_drag(bool p_cancel) {
	if (!pivot_drag.active) {
		return;
	}
	Pivot before = pivot_drag.before;
	pivot_drag = PivotDrag();
	if (p_cancel) {
		set_pivot(before);
		return;
	}
	Node3DEditor::get_singleton()->update_transform_gizmo();
	commit_pivot(before, TTR("Move Pivot"));
}

// Where the pivot lands while Space is held: the vertex of the face under the cursor that is
// nearest to it, else the grid (s&box PivotMode.TraceTarget).
bool MappingEditorPlugin::pick_pivot_target(Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_target) const {
	int face = -1;
	Vector3 hit;
	PolygonMeshInstance3D *node = pick_mesh(p_camera, p_pos, &face, &hit);
	if (node) {
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		Transform3D xform = node->get_global_transform();
		real_t best = 20 * EDSCALE;
		*r_target = snap(xform.xform(hit));
		for (int v : mesh->get_face_vertices(face)) {
			Vector3 world = xform.xform(mesh->get_vertex_position(v));
			real_t d = p_camera->is_position_behind(world) ? best : p_camera->unproject_position(world).distance_to(p_pos);
			if (d < best) {
				best = d;
				*r_target = world;
			}
		}
		return true;
	}
	Plane plane(-p_camera->get_global_transform().basis.get_column(2), get_pivot_position());
	Vector3 on_plane;
	if (!plane.intersects_ray(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), &on_plane)) {
		return false;
	}
	*r_target = snap(on_plane);
	return true;
}

EditorPlugin::AfterGUIInput MappingEditorPlugin::pivot_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventKey> key = p_event;
	Ref<InputEventMouseButton> mb = p_event;
	Ref<InputEventMouseMotion> mm = p_event;
	if (key.is_valid() && key->get_keycode() == Key::SPACE && !key->is_echo()) {
		pivot_picking = key->is_pressed();
		pivot_pick_valid = pivot_picking && pick_pivot_target(p_camera, mouse_pos, &pivot_pick);
		if (!pivot_picking) {
			commit_pivot_drag(false);
		}
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}
	if (!pivot_picking) {
		return AFTER_GUI_INPUT_PASS;
	}
	// Space held: click or drag puts the pivot on the picked position.
	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT) {
		if (mb->is_pressed() && pivot_pick_valid) {
			pivot_drag.active = true;
			pivot_drag.before = pivot;
			Pivot next = pivot;
			next.installed = true;
			next.position = pivot_pick;
			set_pivot(next);
		} else if (!mb->is_pressed()) {
			commit_pivot_drag(false);
		}
		return AFTER_GUI_INPUT_STOP;
	}
	if (mm.is_valid()) {
		pivot_pick_valid = pick_pivot_target(p_camera, mm->get_position(), &pivot_pick);
		if (pivot_pick_valid && pivot_drag.active) {
			Pivot next = pivot;
			next.position = pivot_pick;
			set_pivot(next);
		}
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}
	return AFTER_GUI_INPUT_PASS;
}

// ---------------------------------------------------------------------------
// Resize and shear

void MappingEditorPlugin::begin_mode_drag(Camera3D *p_camera, int p_handle, const Vector2 &p_pos) {
	PolygonMeshInstance3D *node = get_edited();
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	mode_drag = ModeDrag();
	mode_drag.active = true;
	mode_drag.node = node->get_instance_id();
	mode_drag.camera = p_camera->get_instance_id();
	mode_drag.before = mesh_state(mesh);
	mode_drag.vertices = get_selected_vertices();
	for (int v : mode_drag.vertices) {
		mode_drag.moved_vertices.insert(v);
	}
	mode_drag.start_positions.resize(mesh->vertices.size());
	for (uint32_t i = 0; i < mesh->vertices.size(); i++) {
		mode_drag.start_positions[i] = mesh->vertices[i];
	}
	mode_drag.start_texture = get_start_texture(mesh, mode_drag.vertices);
	mode_drag.basis = get_mode_basis();
	mode_drag.box = get_basis_bounds(mode_drag.basis);
	mode_drag.handle = p_handle;
	if (move_mode == MOVE_RESIZE) {
		mode_drag.axis = mode_drag.basis.get_column(p_handle / 2).normalized();
		mode_drag.grab_point = mode_drag.basis.xform(MappingModalTool::get_box_face_center(mode_drag.box, p_handle));
	} else {
		Vector3 a, b;
		_shear_bar(p_camera, get_pivot_position(), mode_drag.basis, p_handle, a, b);
		mode_drag.axis = mode_drag.basis.get_column(p_handle % 3).normalized();
		mode_drag.grab_point = (a + b) * 0.5;
	}
	if (!MappingMoveModes::axis_offset(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), mode_drag.grab_point, mode_drag.axis, mode_drag.grab_offset)) {
		mode_drag.grab_offset = 0;
	}
}

void MappingEditorPlugin::update_mode_drag(Camera3D *p_camera, const Vector2 &p_pos) {
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(mode_drag.node));
	real_t offset = 0;
	if (!node || !MappingMoveModes::axis_offset(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), mode_drag.grab_point, mode_drag.axis, offset)) {
		return;
	}
	real_t moved = offset - mode_drag.grab_offset;
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Transform3D xform = node->get_global_transform();
	Transform3D inverse = xform.affine_inverse();
	const Basis &basis = mode_drag.basis;
	snap_target_valid = false;
	if (move_mode == MOVE_RESIZE) {
		int axis = mode_drag.handle / 2;
		real_t coordinate = MappingModalTool::get_box_face_center(mode_drag.box, mode_drag.handle)[axis] + moved;
		Vector3 target;
		if (vertex_snapping->is_pressed() && find_snap_vertex(p_camera, p_pos, mode_drag.moved_vertices, &target)) {
			snap_target_valid = true;
			snap_target = target;
			coordinate = basis.xform_inv(target)[axis];
		} else if (is_snap_active()) {
			coordinate = Math::snapped(coordinate, get_grid_step());
		}
		Vector3 origin, scale;
		MappingMoveModes::resize_scale(mode_drag.box, mode_drag.handle, coordinate, 0.001, origin, scale);
		origin = basis.xform(origin);
		for (int v : mode_drag.vertices) {
			mesh->vertices[v] = inverse.xform(MappingMoveModes::scale_about(xform.xform(mode_drag.start_positions[v]), origin, basis, scale));
		}
		mode_drag.amount = mode_drag.box.size[axis] * scale[axis];
	} else {
		int shear = mode_drag.handle % 3;
		int constraint = MappingMoveModes::shear_constraint_axis(mode_drag.box.size, shear, mode_drag.handle / 3);
		mode_drag.amount = is_snap_active() ? Math::snapped(moved, get_grid_step()) : moved;
		real_t factor = MappingMoveModes::shear_factor(mode_drag.amount, mode_drag.box.size[constraint]);
		Vector3 origin = basis.xform(mode_drag.box.get_center());
		for (int v : mode_drag.vertices) {
			mesh->vertices[v] = inverse.xform(MappingMoveModes::shear_point(xform.xform(mode_drag.start_positions[v]), origin, basis, shear, constraint, factor));
		}
	}
	restore_unlocked_textures(mesh, mode_drag.start_texture, move_mode == MOVE_RESIZE ? TEXTURE_SCALE : TEXTURE_MOVE);
	mode_drag.changed = true;
	mesh->changed();
	update_overlays();
}

void MappingEditorPlugin::finish_mode_drag(bool p_cancel) {
	if (!mode_drag.active) {
		return;
	}
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(mode_drag.node));
	Array before = mode_drag.before;
	bool changed = mode_drag.changed;
	String name = move_mode == MOVE_RESIZE ? TTR("Resize Mapping Elements") : TTR("Shear Mapping Elements");
	mode_drag = ModeDrag();
	snap_target_valid = false;
	if (!node || !changed) {
		update_overlays();
		return;
	}
	if (p_cancel) {
		restore_state(node->get_polygon_mesh(), before);
		node->update_gizmos();
		update_overlays();
		return;
	}
	commit_mesh_change(node, before, name);
}

EditorPlugin::AfterGUIInput MappingEditorPlugin::move_mode_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventKey> key = p_event;
	if (key.is_valid() && key->is_pressed() && !key->is_echo()) {
		// W, E, R and Q bring back the transform gizmo.
		if (ED_IS_SHORTCUT("spatial_editor/tool_move", key) || ED_IS_SHORTCUT("spatial_editor/tool_rotate", key) || ED_IS_SHORTCUT("spatial_editor/tool_scale", key) || ED_IS_SHORTCUT("spatial_editor/tool_transform", key)) {
			set_move_mode(MOVE_TRANSFORM);
			return AFTER_GUI_INPUT_PASS;
		}
	}
	if (move_mode == MOVE_PIVOT) {
		return pivot_input(p_camera, p_event);
	}
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null() || get_selected_vertices().is_empty()) {
		return AFTER_GUI_INPUT_PASS;
	}
	Ref<InputEventMouseButton> mb = p_event;
	Ref<InputEventMouseMotion> mm = p_event;
	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
		if (mb->is_pressed() && !mode_drag.active) {
			Basis basis = get_mode_basis();
			int handle = move_mode == MOVE_RESIZE ? _pick_resize_handle(p_camera, mb->get_position(), get_basis_bounds(basis), basis) : _pick_shear_handle(p_camera, mb->get_position(), get_pivot_position(), basis);
			if (handle < 0) {
				return AFTER_GUI_INPUT_PASS;
			}
			begin_mode_drag(p_camera, handle, mb->get_position());
			return AFTER_GUI_INPUT_STOP;
		}
		if (!mb->is_pressed() && mode_drag.active) {
			finish_mode_drag(false);
			return AFTER_GUI_INPUT_STOP;
		}
	}
	if (mb.is_valid() && mb->get_button_index() == MouseButton::RIGHT && mb->is_pressed() && mode_drag.active) {
		finish_mode_drag(true);
		return AFTER_GUI_INPUT_STOP;
	}
	if (mm.is_valid() && mode_drag.active && mode_drag.camera == p_camera->get_instance_id()) {
		update_mode_drag(p_camera, mm->get_position());
		return AFTER_GUI_INPUT_STOP;
	}
	return AFTER_GUI_INPUT_PASS;
}

// ---------------------------------------------------------------------------
// Drawing

void MappingEditorPlugin::draw_move_modes(Control *p_overlay, Camera3D *p_camera) {
	Ref<Font> font = p_overlay->get_theme_font(SNAME("font"), SNAME("Label"));
	int font_size = p_overlay->get_theme_font_size(SNAME("font_size"), SNAME("Label"));
	auto ring = [&](const Vector3 &p_point, const Color &p_color) {
		if (!p_camera->is_position_behind(p_point)) {
			p_overlay->draw_arc(p_camera->unproject_position(p_point), 9 * EDSCALE, 0, Math::TAU, 24, p_color, 2 * EDSCALE, true);
		}
	};
	if (snap_target_valid) {
		ring(snap_target, Color(0.2, 1, 0.3));
	}
	if (!is_element_mode() && tool != TOOL_OBJECT) {
		return;
	}
	if (pivot.installed) {
		// The pivot marker: a cross along each axis.
		real_t size = _pixel_size(p_camera, pivot.position, 9);
		for (int i = 0; i < 3; i++) {
			Vector3 axis;
			axis[i] = size;
			_line(p_overlay, p_camera, pivot.position - axis, pivot.position + axis, pivot_color, 1.5 * EDSCALE);
		}
	}
	if (pivot_pick_valid) {
		ring(pivot_pick, pivot_color);
	}
	PolygonMeshInstance3D *node = get_edited();
	if (!is_element_mode() || !node || node->get_polygon_mesh().is_null() || get_selected_vertices().is_empty()) {
		return;
	}
	Basis basis = get_mode_basis();
	Vector2 mouse = mouse_camera == p_camera->get_instance_id() ? mouse_pos : Vector2(-1000, -1000);
	if (move_mode == MOVE_RESIZE) {
		AABB box = get_basis_bounds(basis);
		for (int i = 0; i < 12; i++) {
			Vector3 a, b;
			box.get_edge(i, a, b);
			_line(p_overlay, p_camera, basis.xform(a), basis.xform(b), pivot_color, 1 * EDSCALE);
		}
		int hover = mode_drag.active ? mode_drag.handle : _pick_resize_handle(p_camera, mouse, box, basis);
		for (int f = 0; f < 6; f++) {
			Vector3 c = basis.xform(MappingModalTool::get_box_face_center(box, f));
			if (!p_camera->is_position_behind(c)) {
				real_t half = (f == hover ? 6 : 4) * EDSCALE;
				p_overlay->draw_rect(Rect2(p_camera->unproject_position(c) - Vector2(half, half), Vector2(half, half) * 2), f == hover ? Color(1, 1, 1) : pivot_color);
			}
		}
		if (mode_drag.active && font.is_valid()) {
			Vector3 corner = basis.xform(box.position + box.size);
			if (!p_camera->is_position_behind(corner)) {
				String text = vformat("%s x %s x %s", String::num(box.size.x, 3), String::num(box.size.y, 3), String::num(box.size.z, 3));
				p_overlay->draw_string(font, p_camera->unproject_position(corner) + Vector2(6, -6) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, pivot_color);
			}
		}
	} else if (move_mode == MOVE_SHEAR) {
		Vector3 origin = get_pivot_position();
		int hover = mode_drag.active ? mode_drag.handle : _pick_shear_handle(p_camera, mouse, origin, basis);
		for (int h = 0; h < SHEAR_HANDLES; h++) {
			if (!_shear_handle_valid(h)) {
				continue;
			}
			Vector3 a, b;
			_shear_bar(p_camera, origin, basis, h, a, b);
			Color color = _axis_color(h / 3);
			_line(p_overlay, p_camera, origin, (a + b) * 0.5, color, 2 * EDSCALE);
			_line(p_overlay, p_camera, a, b, h == hover ? Color(1, 1, 1) : color, (h == hover ? 5 : 3) * EDSCALE);
		}
		if (mode_drag.active && font.is_valid() && !p_camera->is_position_behind(origin)) {
			p_overlay->draw_string(font, p_camera->unproject_position(origin) + Vector2(8, -8) * EDSCALE, String::num(mode_drag.amount, 3), HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, pivot_color);
		}
	}
}
