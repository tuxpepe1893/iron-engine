// Mapping viewport tools: block drawing, clipping, texture painting and vertex brushes.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (BlockTool.cs, PrimitiveTool.cs, ClipTool.cs, FaceTool.UI.Texture.cs, VertexPaintTool.cs,
// DisplacementTool.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/inspector/editor_resource_picker.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "editor/themes/editor_scale.h"
#include "scene/3d/camera_3d.h"
#include "scene/gui/check_box.h"
#include "scene/gui/color_picker.h"
#include "scene/gui/label.h"
#include "scene/gui/option_button.h"
#include "scene/gui/spin_box.h"
#include "scene/resources/font.h"

// Depth of the last drawn block; a Depth of zero reuses it (Hammer keeps the last height).
static real_t last_block_depth = 2.0;

static Color _tool_color() {
	return Color(0.35, 1.0, 0.45);
}

static Color _clip_color() {
	return Color(1.0, 0.3, 0.3);
}

// ---------------------------------------------------------------------------
// Work plane

bool MappingEditorPlugin::ray_to_work_plane(Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_point, Vector3 *r_view_normal) const {
	Vector3 forward = -p_camera->get_global_transform().basis.get_column(2);
	int axis = forward.abs().max_axis_index();
	if (p_camera->get_projection() == Camera3D::PROJECTION_ORTHOGONAL && Math::abs(forward[axis]) > 0.999) {
		// 2D view: the point lies on the plane through the drag start (or the origin).
		Vector3 p = p_camera->project_ray_origin(p_pos);
		// The work plane keeps the depth a view looking along an axis draws at (s&box WorkPlane position).
		p[axis] = tool_drag.active ? tool_drag.start[axis] : (work_plane_active ? work_plane.origin[axis] : 0.0);
		Vector3 n;
		n[axis] = forward[axis] > 0 ? -1 : 1; // Toward the camera.
		*r_point = p;
		*r_view_normal = n;
		return true;
	}
	// 3D view: the work plane when one is set, else a horizontal plane at the height of the surface
	// under the cursor, or the ground.
	Vector3 from = p_camera->project_ray_origin(p_pos);
	Vector3 dir = p_camera->project_ray_normal(p_pos);
	if (work_plane_active) {
		Vector3 normal = work_plane.basis.get_column(1).normalized();
		Vector3 hit;
		if (!Plane(normal, work_plane.origin).intersects_ray(from, dir, &hit)) {
			return false;
		}
		*r_point = hit;
		*r_view_normal = normal.is_equal_approx(Vector3(0, 1, 0)) ? Vector3() : normal;
		return true;
	}
	real_t height = 0.0;
	if (tool_drag.active) {
		height = tool_drag.start.y;
	} else {
		int face = -1;
		Vector3 hit;
		PolygonMeshInstance3D *m = pick_mesh(p_camera, p_pos, &face, &hit);
		if (m && face >= 0) {
			Vector3 n = m->get_global_transform().basis.xform(m->get_polygon_mesh()->get_face_normal(face)).normalized();
			if (n.y > 0.7) {
				height = m->get_global_transform().xform(hit).y;
			}
		}
	}
	Vector3 p;
	if (!Plane(Vector3(0, 1, 0), height).intersects_ray(from, dir, &p)) {
		return false;
	}
	*r_point = p;
	*r_view_normal = Vector3();
	return true;
}

static AABB _block_bounds(const Vector3 &p_start, const Vector3 &p_end, const Vector3 &p_view_normal, real_t p_depth) {
	AABB bounds(p_start, Vector3());
	bounds.expand_to(p_end);
	if (p_view_normal == Vector3()) {
		bounds.position.y = p_start.y;
		bounds.size.y = p_depth;
		return bounds;
	}
	int axis = p_view_normal.abs().max_axis_index();
	bounds.size[axis] = p_depth;
	bounds.position[axis] = p_view_normal[axis] > 0 ? p_start[axis] : p_start[axis] - p_depth;
	return bounds;
}

static bool _footprint_valid(const AABB &p_bounds, const Vector3 &p_view_normal) {
	int skip = p_view_normal == Vector3() ? 1 : p_view_normal.abs().max_axis_index();
	for (int i = 0; i < 3; i++) {
		if (i != skip && p_bounds.size[i] < 0.001) {
			return false;
		}
	}
	return true;
}

// ---------------------------------------------------------------------------
// Block tool

// Closest point on the axis line through a pending block's face center to the mouse ray, as an
// offset along the axis from that center.
static bool _handle_axis_offset(Camera3D *p_camera, const Vector2 &p_pos, const AABB &p_box, int p_face, real_t *r_offset) {
	Vector3 center = MappingModalTool::get_box_face_center(p_box, p_face);
	Vector3 axis;
	axis[p_face / 2] = 1;
	return MappingMoveModes::axis_offset(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), center, axis, *r_offset);
}

EditorPlugin::AfterGUIInput MappingEditorPlugin::block_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventMouseButton> mb = p_event;
	Ref<InputEventMouseMotion> mm = p_event;
	Ref<InputEventKey> key = p_event;

	// Polygon, wall and cable drawing (s&box PolygonEditor, WallEditor, CableEditor): the first click
	// starts the tool, which then takes the input through modal_input().
	if (block_mode && block_mode->get_selected() > 0) {
		if (!modal.is_active() && mb.is_valid() && mb->is_pressed() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
			if (!start_drawing(p_camera, mb->get_position())) {
				return AFTER_GUI_INPUT_PASS;
			}
			return modal_input(p_camera, p_event);
		}
		return AFTER_GUI_INPUT_PASS;
	}

	// Adjust stage (s&box BlockEditor): a drawn block waits with resize handles until Enter, a new
	// drag or another tool builds it.
	if (pending_block.active) {
		if (key.is_valid() && key->is_pressed() && !key->is_echo() && (key->get_keycode() == Key::ENTER || key->get_keycode() == Key::KP_ENTER)) {
			confirm_pending_block();
			return AFTER_GUI_INPUT_STOP;
		}
		if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
			if (mb->is_pressed()) {
				int handle = pick_block_handle(p_camera, mb->get_position());
				real_t offset = 0;
				if (handle >= 0 && _handle_axis_offset(p_camera, mb->get_position(), pending_block.bounds, handle, &offset)) {
					pending_block.handle = handle;
					pending_block.handle_offset = offset;
					pending_block.camera = p_camera->get_instance_id();
					return AFTER_GUI_INPUT_STOP;
				}
				confirm_pending_block(); // And start drawing the next block below.
			} else if (pending_block.handle >= 0) {
				pending_block.handle = -1;
				update_overlays();
				return AFTER_GUI_INPUT_STOP;
			}
		}
		if (mm.is_valid() && pending_block.handle >= 0 && pending_block.camera == p_camera->get_instance_id()) {
			real_t offset = 0;
			// The offset is measured from the current face, so the grab point stays under the cursor.
			if (_handle_axis_offset(p_camera, mm->get_position(), pending_block.bounds, pending_block.handle, &offset)) {
				int axis = pending_block.handle / 2;
				Vector3 center = MappingModalTool::get_box_face_center(pending_block.bounds, pending_block.handle);
				real_t coordinate = center[axis] + offset - pending_block.handle_offset;
				real_t step = get_grid_step();
				if (step > CMP_EPSILON) {
					coordinate = Math::snapped(coordinate, step);
				}
				AABB resized = MappingModalTool::resize_box(pending_block.bounds, pending_block.handle, coordinate, MAX(step, (real_t)0.001));
				pending_block.bounds = resized;
			}
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
	}

	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
		if (mb->is_pressed()) {
			Vector3 point, normal;
			if (!ray_to_work_plane(p_camera, mb->get_position(), &point, &normal)) {
				return AFTER_GUI_INPUT_PASS;
			}
			tool_drag = ToolDrag();
			tool_drag.start = snap(point);
			tool_drag.end = tool_drag.start;
			tool_drag.view_normal = normal;
			tool_drag.camera = p_camera->get_instance_id();
			tool_drag.screen_start = mb->get_position();
			tool_drag.screen_end = mb->get_position();
			tool_drag.active = true;
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
		if (tool_drag.active) {
			tool_drag.active = false;
			real_t depth = block_height->get_value() > 0 ? real_t(block_height->get_value()) : last_block_depth;
			AABB bounds = _block_bounds(tool_drag.start, tool_drag.end, tool_drag.view_normal, depth);
			if (_footprint_valid(bounds, tool_drag.view_normal)) {
				last_block_depth = depth;
				pending_block = PendingBlock();
				pending_block.active = true;
				pending_block.bounds = bounds;
			}
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
	}
	if (mb.is_valid() && mb->is_pressed() && mb->get_button_index() == MouseButton::RIGHT && tool_drag.active) {
		tool_drag.active = false;
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}
	if (mm.is_valid() && tool_drag.active && tool_drag.camera == p_camera->get_instance_id()) {
		Vector3 point, normal;
		if (ray_to_work_plane(p_camera, mm->get_position(), &point, &normal)) {
			tool_drag.end = snap(point);
			tool_drag.screen_end = mm->get_position();
		}
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}
	return AFTER_GUI_INPUT_PASS;
}

void MappingEditorPlugin::create_block(const AABB &p_bounds) {
	create_primitive(block_shape->get_selected(), p_bounds, int(block_sides->get_value()), block_wall->get_value(), active_material ? Ref<Material>(active_material->get_edited_resource()) : Ref<Material>());
}

PolygonMeshInstance3D *MappingEditorPlugin::create_primitive(int p_shape, const AABB &p_bounds, int p_sides, real_t p_wall, const Ref<Material> &p_material) {
	AABB local(-p_bounds.size * 0.5, p_bounds.size);
	Ref<PolygonMesh> mesh;
	String name;
	switch (p_shape) {
		case 1:
			mesh = PolygonMesh::create_hollow_box(local, p_wall, p_material);
			name = "Room";
			break;
		case 2:
			mesh = PolygonMesh::create_wedge(local, p_material);
			name = "Wedge";
			break;
		case 3:
			mesh = PolygonMesh::create_cylinder(local, p_sides, true, p_material);
			name = "Cylinder";
			break;
		case 4:
			mesh = PolygonMesh::create_cone(local, p_sides, p_material);
			name = "Cone";
			break;
		case 5:
			mesh = PolygonMesh::create_sphere(local, p_sides, MAX(2, p_sides / 2), p_material);
			name = "Sphere";
			break;
		case 6:
			mesh = PolygonMesh::create_stairs(local, p_sides, true, p_material);
			name = "Stairs";
			break;
		case 7:
			mesh = PolygonMesh::create_arch(local, p_sides, p_wall, 180, p_material);
			name = "Arch";
			break;
		case 8:
			mesh = PolygonMesh::create_doorway(local, Vector2(p_bounds.size.x * 0.4, p_bounds.size.y * 0.8), false, 8, p_material);
			name = "Doorway";
			break;
		case 9:
			mesh = PolygonMesh::create_plane(local, 0, 0, p_material);
			name = "Plane";
			break;
		case 10:
			mesh = PolygonMesh::create_torus(local, p_sides, MAX(3, p_sides / 2), 0.25, p_material);
			name = "Torus";
			break;
		default:
			mesh = PolygonMesh::create_box(local, p_material);
			name = "Block";
			break;
	}
	if (mesh.is_null() || mesh->get_face_count() == 0) {
		status->set_text(TTR("This shape cannot be built with these dimensions."));
		return nullptr;
	}
	Transform3D xform(Basis(), p_bounds.get_center());
	// World aligned textures, so neighboring blocks line up (Hammer default).
	Vector<int> all;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		all.push_back(f);
	}
	mesh->texture_align_to_grid(all, xform);
	return add_mesh_node(mesh, xform, name);
}

// ---------------------------------------------------------------------------
// Clipping tool

EditorPlugin::AfterGUIInput MappingEditorPlugin::clip_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventMouseButton> mb = p_event;
	Ref<InputEventMouseMotion> mm = p_event;
	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
		if (mb->is_pressed()) {
			if (get_selected_meshes().is_empty()) {
				status->set_text(TTR("Select the meshes to clip first."));
				return AFTER_GUI_INPUT_PASS;
			}
			Vector3 point, normal;
			if (!ray_to_work_plane(p_camera, mb->get_position(), &point, &normal)) {
				return AFTER_GUI_INPUT_PASS;
			}
			clip_ready = false;
			tool_drag = ToolDrag();
			tool_drag.start = snap(point);
			tool_drag.end = tool_drag.start;
			tool_drag.view_normal = normal == Vector3() ? -p_camera->get_global_transform().basis.get_column(2) : normal;
			tool_drag.camera = p_camera->get_instance_id();
			tool_drag.active = true;
			return AFTER_GUI_INPUT_STOP;
		}
		if (tool_drag.active) {
			tool_drag.active = false;
			Vector3 dir = tool_drag.end - tool_drag.start;
			Vector3 n = dir.cross(tool_drag.view_normal);
			if (n.length() > 0.0001) {
				clip_points[0] = tool_drag.start;
				clip_points[1] = tool_drag.end;
				clip_plane_world = Plane(n.normalized(), tool_drag.start);
				clip_ready = true;
			}
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
	}
	if (mm.is_valid() && tool_drag.active && tool_drag.camera == p_camera->get_instance_id()) {
		Vector3 point, normal;
		if (ray_to_work_plane(p_camera, mm->get_position(), &point, &normal)) {
			tool_drag.end = snap(point);
		}
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}
	return AFTER_GUI_INPUT_PASS;
}

void MappingEditorPlugin::apply_clip() {
	Vector<PolygonMeshInstance3D *> nodes = get_selected_meshes();
	if (!clip_ready || nodes.is_empty()) {
		status->set_text(TTR("Drag a clip line across the selected meshes first."));
		return;
	}
	PolygonMesh::ClipKeep keep = PolygonMesh::ClipKeep(clip_keep->get_selected());
	bool cap = clip_cap->is_pressed();
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Clip Mapping Meshes"), UndoRedo::MERGE_DISABLE, nodes[0]);
	Node *owner = EditorInterface::get_singleton()->get_edited_scene_root();
	for (PolygonMeshInstance3D *n : nodes) {
		Ref<PolygonMesh> mesh = n->get_polygon_mesh();
		Array before = mesh_state(mesh);
		Plane local = n->get_global_transform().affine_inverse().xform(clip_plane_world);
		if (keep == PolygonMesh::CLIP_KEEP_BOTH) {
			// Caps align to the world grid like every other face the editor creates.
			Ref<PolygonMesh> back = mesh->split(local, cap, n->get_global_transform());
			if (back.is_valid() && back->get_face_count() > 0) {
				PolygonMeshInstance3D *piece = memnew(PolygonMeshInstance3D);
				piece->set_name(String(n->get_name()) + "Clip");
				piece->set_transform(n->get_transform());
				piece->set_polygon_mesh(back);
				piece->set_default_material(n->get_default_material());
				piece->set_collision_type(n->get_collision_type());
				ur->add_do_method(n->get_parent(), "add_child", piece, true);
				ur->add_do_method(n->get_parent(), "move_child", piece, n->get_index() + 1);
				ur->add_do_method(piece, "set_owner", owner);
				ur->add_do_reference(piece);
				ur->add_undo_method(n->get_parent(), "remove_child", piece);
			}
		} else {
			mesh->clip(local, keep, cap, Vector<int>(), n->get_global_transform());
		}
		mesh->changed();
		Array after = mesh_state(mesh);
		ur->add_do_method(mesh.ptr(), "set_materials", after[0]);
		ur->add_do_method(mesh.ptr(), "set_data", after[1]);
		ur->add_undo_method(mesh.ptr(), "set_materials", before[0]);
		ur->add_undo_method(mesh.ptr(), "set_data", before[1]);
		hidden_faces.erase(n->get_instance_id());
		update_hidden_faces(n);
	}
	ur->commit_action();
	clip_ready = false;
	update_status();
	update_overlays();
}

// ---------------------------------------------------------------------------
// Texture tool

EditorPlugin::AfterGUIInput MappingEditorPlugin::texture_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventMouseButton> mb = p_event;
	if (mb.is_null() || !mb->is_pressed() || mb->get_button_index() != MouseButton::RIGHT) {
		return AFTER_GUI_INPUT_PASS;
	}
	if (!mb->is_command_or_control_pressed() && !mb->is_alt_pressed()) {
		return AFTER_GUI_INPUT_PASS;
	}
	int face = -1;
	Vector3 hit;
	PolygonMeshInstance3D *node = pick_mesh(p_camera, mb->get_position(), &face, &hit);
	if (!node || face < 0) {
		return AFTER_GUI_INPUT_STOP;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Array before = mesh_state(mesh);
	if (mb->is_alt_pressed()) {
		// Alt+right-click wraps the texture of the selected face onto the clicked one (s&box wrap).
		Vector<int> selected = node == get_edited() ? get_selected_faces() : Vector<int>();
		if (selected.is_empty() || selected[0] == face) {
			status->set_text(TTR("Select a source face, then Alt+right-click a neighboring face."));
			return AFTER_GUI_INPUT_STOP;
		}
		mesh->set_face_material({ face }, mesh->get_face_material(selected[0]));
		if (!mesh->texture_wrap_from_face(selected[0], face)) {
			mesh->texture_wrap_from_neighbor(face);
		}
		mesh->changed();
		commit_mesh_change(node, before, TTR("Wrap Texture"));
	} else {
		// Ctrl+right-click paints the active material, keeping the alignment (s&box paint).
		mesh->set_face_material({ face }, active_material->get_edited_resource());
		mesh->changed();
		commit_mesh_change(node, before, TTR("Paint Material"));
	}
	return AFTER_GUI_INPUT_STOP;
}

// ---------------------------------------------------------------------------
// Vertex paint and displacement brushes. The brush math lives in PolygonMeshBrush; this
// part maps the tool options, limits and viewport input onto it (s&box VertexPaintTool.cs,
// DisplacementTool.cs OnUpdate).

real_t MappingEditorPlugin::brush_world_radius(Camera3D *p_camera, const Vector3 &p_hit) const {
	real_t radius = brush_radius->get_value();
	if (brush_scale_distance->is_pressed() && p_camera) {
		real_t distance = MAX(p_camera->get_global_transform().origin.distance_to(p_hit), real_t(0.01));
		radius *= distance / BRUSH_REFERENCE_DISTANCE;
	}
	return radius;
}

void MappingEditorPlugin::configure_brush() {
	brush->set_radius(brush_radius->get_value());
	brush->set_strength(brush_strength->get_value());
	brush->set_hardness(brush_hardness->get_value());
	brush->set_paint_backfacing(brush_backfacing->is_pressed());
	brush->set_paint_mode(paint_mode->get_selected() == 0 ? PolygonMeshBrush::PAINT_COLOR : PolygonMeshBrush::PAINT_BLEND);
	brush->set_color(paint_color->get_pick_color());
	// The layer button paints that layer to full weight (s&box SetChannelEnableOther);
	// "only this layer" leaves the other weights alone (SetChannelDisableOther).
	int layer = paint_layer->get_selected();
	Color blend(0, 0, 0, 0);
	blend[layer] = 1.0;
	brush->set_blend(blend);
	brush->set_blend_channels(paint_layer_only->is_pressed() ? (1 << layer) : 15);

	int limit = brush_limit->get_selected();
	switch (limit) {
		case BRUSH_LIMIT_FACES:
			brush->set_limit_mode(PolygonMeshBrush::LIMIT_FACES);
			break;
		case BRUSH_LIMIT_EDGES:
			brush->set_limit_mode(PolygonMeshBrush::LIMIT_EDGES);
			break;
		case BRUSH_LIMIT_VERTICES:
			brush->set_limit_mode(PolygonMeshBrush::LIMIT_VERTICES);
			break;
		default:
			brush->set_limit_mode(PolygonMeshBrush::LIMIT_NONE);
			break;
	}
	PackedInt32Array faces, vertices;
	TypedArray<Vector2i> edges;
	for (int f : limit_faces) {
		faces.push_back(f);
	}
	for (int v : limit_vertices) {
		vertices.push_back(v);
	}
	for (const Vector2i &e : limit_edges) {
		edges.push_back(e);
	}
	brush->set_limit_faces(faces);
	brush->set_limit_edges(edges);
	brush->set_limit_vertices(vertices);
	brush->set_limit_to_material(brush_limit_material->is_pressed());
	brush->set_material(active_material->get_edited_resource());

	brush->set_fill_mode(PolygonMeshBrush::FillMode(fill_mode->get_selected()));
	brush->set_noise_scale(fill_noise_scale->get_value());
	brush->set_noise_seed(int(fill_noise_seed->get_value()));
	brush->set_noise_contrast(fill_noise_contrast->get_value());
	brush->set_occlusion_radius(fill_occlusion_radius->get_value());
	brush->set_curvature_angle(fill_curvature_angle->get_value());

	brush->set_displace_mode(PolygonMeshBrush::DisplaceMode(displace_mode->get_selected()));
	brush->set_normal_mode(PolygonMeshBrush::NormalMode(displace_normal->get_selected()));
	brush->set_flatten_mode(PolygonMeshBrush::FlattenMode(displace_flatten->get_selected()));
}

// The mesh and face the brush would work on at this cursor position, honoring the limit
// (s&box TraceSelectedFace). r_hit is node local.
PolygonMeshInstance3D *MappingEditorPlugin::brush_target(Camera3D *p_camera, const Vector2 &p_pos, int *r_face, Vector3 *r_hit) const {
	int limit = brush_limit->get_selected();
	if (limit == BRUSH_LIMIT_EVERYTHING) {
		return pick_mesh(p_camera, p_pos, r_face, r_hit);
	}
	Vector<PolygonMeshInstance3D *> candidates;
	if (limit == BRUSH_LIMIT_OBJECTS) {
		candidates = get_selected_meshes();
	} else {
		PolygonMeshInstance3D *node = ObjectDB::get_instance<PolygonMeshInstance3D>(limit_node);
		if (node && node->is_inside_tree() && node->get_polygon_mesh().is_valid()) {
			candidates.push_back(node);
		}
	}
	PolygonMeshInstance3D *best = nullptr;
	real_t best_distance = 1e30;
	Vector3 from = p_camera->project_ray_origin(p_pos);
	for (PolygonMeshInstance3D *node : candidates) {
		Vector3 hit;
		int face = pick_face(node, p_camera, p_pos, &hit);
		if (face < 0 || (limit >= BRUSH_LIMIT_FACES && !brush->is_face_allowed(node->get_polygon_mesh(), face))) {
			continue;
		}
		real_t d = from.distance_to(node->get_global_transform().xform(hit));
		if (d < best_distance) {
			best_distance = d;
			best = node;
			if (r_face) {
				*r_face = face;
			}
			if (r_hit) {
				*r_hit = hit;
			}
		}
	}
	return best;
}

static Vector3 _world_face_normal(PolygonMeshInstance3D *p_node, int p_face) {
	Transform3D t = p_node->get_global_transform();
	Vector3 n = t.basis.inverse().transposed().xform(p_node->get_polygon_mesh()->get_face_normal(p_face));
	return n.length_squared() > CMP_EPSILON2 ? n.normalized() : Vector3(0, 1, 0);
}

EditorPlugin::AfterGUIInput MappingEditorPlugin::brush_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	configure_brush();
	Ref<InputEventMouse> mouse = p_event;
	Ref<InputEventMouseButton> mb = p_event;
	Ref<InputEventMouseMotion> mm = p_event;

	// Middle-drag adjusts the brush in place (s&box: Shift+MMB radius, Ctrl+MMB strength
	// vertically and hardness horizontally). Plain middle-drag still orbits the view.
	if (adjusting != ADJUST_NONE) {
		if (mm.is_valid()) {
			Vector2 d = mm->get_relative();
			if (adjusting == ADJUST_RADIUS) {
				brush_radius->set_value(brush_radius->get_value() * Math::pow(real_t(1.01), real_t(d.x)));
			} else {
				brush_strength->set_value(brush_strength->get_value() - d.y * 0.002 * brush_strength->get_max());
				brush_hardness->set_value(brush_hardness->get_value() + d.x * 0.002);
			}
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
		if (mb.is_valid() && mb->get_button_index() == MouseButton::MIDDLE && !mb->is_pressed()) {
			adjusting = ADJUST_NONE;
			update_overlays();
		}
		return AFTER_GUI_INPUT_STOP;
	}

	int face = -1;
	Vector3 hit_local;
	PolygonMeshInstance3D *node = nullptr;
	if (mouse.is_valid()) {
		node = brush_target(p_camera, mouse->get_position(), &face, &hit_local);
		hover_valid = node != nullptr;
		if (hover_valid) {
			hover_node = node->get_instance_id();
			hover_hit = node->get_global_transform().xform(hit_local);
			hover_normal = _world_face_normal(node, face);
			hover_camera = p_camera->get_instance_id();
		}
		update_overlays();
	}

	if (mb.is_valid() && mb->get_button_index() == MouseButton::MIDDLE && mb->is_pressed() && hover_valid && !brushing && (mb->is_shift_pressed() || mb->is_command_or_control_pressed())) {
		adjusting = mb->is_shift_pressed() ? ADJUST_RADIUS : ADJUST_STRENGTH_HARDNESS;
		adjust_mouse = mb->get_position();
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}

	if (mb.is_valid() && mb->get_button_index() == MouseButton::RIGHT && mb->is_pressed() && !brushing) {
		int limit = brush_limit->get_selected();
		if (mb->is_shift_pressed() && limit != BRUSH_LIMIT_EVERYTHING) {
			// Shift+right-click adds the clicked face or object to the limit (s&box add selection).
			int add_face = -1;
			PolygonMeshInstance3D *add = pick_mesh(p_camera, mb->get_position(), &add_face, nullptr);
			if (!add) {
				return AFTER_GUI_INPUT_STOP;
			}
			if (limit == BRUSH_LIMIT_OBJECTS) {
				EditorNode::get_singleton()->get_editor_selection()->add_node(add);
			} else if (limit == BRUSH_LIMIT_FACES) {
				if (add->get_instance_id() != limit_node) {
					limit_node = add->get_instance_id();
					limit_faces.clear();
					limit_edges.clear();
					limit_vertices.clear();
				}
				if (!limit_faces.has(add_face)) {
					limit_faces.push_back(add_face);
				}
				Ref<PolygonMesh> mesh = add->get_polygon_mesh();
				for (int v : mesh->faces_to_vertices({ add_face })) {
					if (!limit_vertices.has(v)) {
						limit_vertices.push_back(v);
					}
				}
			}
			Ref<Material> m = add->get_polygon_mesh()->get_face_material(add_face);
			if (m.is_valid()) {
				active_material->set_edited_resource(m);
			}
			update_brush_limit_label();
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
		if (mb->is_command_or_control_pressed() && tool == TOOL_PAINT && node) {
			// Ctrl+right-click picks the color of the face corner nearest the cursor (s&box PickColorFromMesh).
			Ref<PolygonMesh> mesh = node->get_polygon_mesh();
			int best = -1;
			real_t best_d = Math::INF;
			const PolygonMesh::Face &f = mesh->faces[face];
			for (uint32_t c = 0; c < f.corners.size(); c++) {
				real_t d = mesh->vertices[f.corners[c].vertex].distance_squared_to(hit_local);
				if (d < best_d) {
					best_d = d;
					best = c;
				}
			}
			if (best >= 0) {
				paint_color->set_pick_color(f.corners[best].color);
			}
			return AFTER_GUI_INPUT_STOP;
		}
	}

	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
		if (mb->is_pressed()) {
			if (!node) {
				return AFTER_GUI_INPUT_PASS;
			}
			if (mb->is_shift_pressed() && tool == TOOL_PAINT) {
				// Shift+click samples the color of the vertex nearest to the cursor.
				Ref<PolygonMesh> mesh = node->get_polygon_mesh();
				int nearest = -1;
				real_t best = Math::INF;
				for (int v = 0; v < mesh->get_vertex_count(); v++) {
					real_t d = mesh->vertices[v].distance_squared_to(hit_local);
					if (d < best) {
						best = d;
						nearest = v;
					}
				}
				if (nearest >= 0) {
					paint_color->set_pick_color(mesh->get_vertex_color(nearest));
				}
				return AFTER_GUI_INPUT_STOP;
			}
			brushing = true;
			brush_node = node->get_instance_id();
			brush_before = mesh_state(node->get_polygon_mesh());
			brush->begin_stroke(node->get_polygon_mesh(), node->get_global_transform(), hover_hit, hover_normal);
			brush_stroke(p_camera, mb->get_position(), mb->is_command_or_control_pressed(), mb->is_shift_pressed());
			return AFTER_GUI_INPUT_STOP;
		}
		if (brushing) {
			finish_brush(false);
			return AFTER_GUI_INPUT_STOP;
		}
	}
	if (mm.is_valid() && brushing) {
		brush_stroke(p_camera, mm->get_position(), mm->is_command_or_control_pressed(), mm->is_shift_pressed());
		return AFTER_GUI_INPUT_STOP;
	}
	return brushing ? AFTER_GUI_INPUT_STOP : AFTER_GUI_INPUT_PASS;
}

void MappingEditorPlugin::brush_stroke(Camera3D *p_camera, const Vector2 &p_pos, bool p_invert, bool p_smooth) {
	PolygonMeshInstance3D *node = ObjectDB::get_instance<PolygonMeshInstance3D>(brush_node);
	if (!node || node->get_polygon_mesh().is_null()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector3 hit_local;
	int face = pick_face(node, p_camera, p_pos, &hit_local);
	// A stroke stays on the mesh it started on (s&box _activeMesh).
	if (face < 0 || (brush_limit->get_selected() >= BRUSH_LIMIT_FACES && !brush->is_face_allowed(mesh, face))) {
		return;
	}
	Transform3D t = node->get_global_transform();
	Vector3 hit = t.xform(hit_local);
	Vector3 normal = _world_face_normal(node, face);
	brush->set_radius(brush_world_radius(p_camera, hit));
	if (tool == TOOL_PAINT) {
		brush->paint(mesh, t, hit, normal, p_invert);
	} else {
		brush->displace(mesh, t, hit, normal, p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), p_invert, p_smooth);
	}
}

void MappingEditorPlugin::finish_brush(bool p_cancel) {
	if (!brushing) {
		return;
	}
	brushing = false;
	brush->end_stroke();
	PolygonMeshInstance3D *node = ObjectDB::get_instance<PolygonMeshInstance3D>(brush_node);
	if (!node || node->get_polygon_mesh().is_null()) {
		return;
	}
	if (p_cancel) {
		restore_state(node->get_polygon_mesh(), brush_before);
		return;
	}
	commit_mesh_change(node, brush_before, tool == TOOL_PAINT ? TTR("Vertex Paint Stroke") : TTR("Displacement Stroke"));
}

// Meshes a fill, invert or reset applies to (s&box GatherFillTargets).
Vector<PolygonMeshInstance3D *> MappingEditorPlugin::brush_fill_targets() const {
	int limit = brush_limit->get_selected();
	if (limit >= BRUSH_LIMIT_FACES) {
		Vector<PolygonMeshInstance3D *> r;
		PolygonMeshInstance3D *node = ObjectDB::get_instance<PolygonMeshInstance3D>(limit_node);
		if (node && node->is_inside_tree() && node->get_polygon_mesh().is_valid()) {
			r.push_back(node);
		}
		return r;
	}
	return get_selected_meshes();
}

// Other mapping meshes block occlusion rays (s&box traces render meshes without hidden ones).
Array MappingEditorPlugin::brush_occluders() const {
	Array r;
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (!root) {
		return r;
	}
	LocalVector<Node *> stack;
	stack.push_back(root);
	while (!stack.is_empty()) {
		Node *n = stack[stack.size() - 1];
		stack.remove_at(stack.size() - 1);
		for (int i = 0; i < n->get_child_count(); i++) {
			stack.push_back(n->get_child(i));
		}
		PolygonMeshInstance3D *m = Object::cast_to<PolygonMeshInstance3D>(n);
		if (m && m->is_visible_in_tree() && !m->is_hide_in_game() && m->get_polygon_mesh().is_valid()) {
			r.push_back(m->get_polygon_mesh());
			r.push_back(m->get_global_transform());
		}
	}
	return r;
}

void MappingEditorPlugin::brush_fill(Operation p_op) {
	configure_brush();
	Vector<PolygonMeshInstance3D *> targets = brush_fill_targets();
	if (targets.is_empty()) {
		status->set_text(brush_limit->get_selected() >= BRUSH_LIMIT_FACES ? TTR("Select faces, edges or vertices before switching to the brush to fill them.") : TTR("Select the mapping meshes to fill."));
		return;
	}
	Array occluders = p_op == OP_PAINT_FILL && fill_mode->get_selected() == PolygonMeshBrush::FILL_OCCLUSION ? brush_occluders() : Array();
	Vector<PolygonMeshInstance3D *> changed;
	Vector<Array> before;
	for (PolygonMeshInstance3D *node : targets) {
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		Array state = mesh_state(mesh);
		int count = 0;
		if (p_op == OP_PAINT_FILL) {
			count = brush->fill(mesh, node->get_global_transform(), occluders);
		} else if (p_op == OP_PAINT_INVERT) {
			count = brush->invert_fill(mesh);
		} else {
			count = brush->reset_fill(mesh);
		}
		if (count > 0) {
			changed.push_back(node);
			before.push_back(state);
		}
	}
	static const char *names[3] = { TTRC("Vertex Paint Fill"), TTRC("Vertex Paint Invert"), TTRC("Vertex Paint Reset") };
	int name = p_op == OP_PAINT_FILL ? 0 : (p_op == OP_PAINT_INVERT ? 1 : 2);
	commit_mesh_changes(changed, before, TTR(names[name]));
}

void MappingEditorPlugin::update_brush_limit_label() {
	if (!brush_limit_label) {
		return;
	}
	int limit = brush_limit->get_selected();
	String text;
	if (limit == BRUSH_LIMIT_OBJECTS) {
		int count = get_selected_meshes().size();
		text = vformat(count == 1 ? TTR("%d object selected") : TTR("%d objects selected"), count);
	} else if (limit >= BRUSH_LIMIT_FACES) {
		PolygonMeshInstance3D *node = ObjectDB::get_instance<PolygonMeshInstance3D>(limit_node);
		int count = limit == BRUSH_LIMIT_FACES ? limit_faces.size() : (limit == BRUSH_LIMIT_EDGES ? limit_edges.size() : limit_vertices.size());
		static const char *one[3] = { TTRC("%d face selected"), TTRC("%d edge selected"), TTRC("%d vertex selected") };
		static const char *many[3] = { TTRC("%d faces selected"), TTRC("%d edges selected"), TTRC("%d vertices selected") };
		text = vformat(count == 1 ? TTR(one[limit - BRUSH_LIMIT_FACES]) : TTR(many[limit - BRUSH_LIMIT_FACES]), node ? count : 0);
		if (!node || count == 0) {
			text += "\n" + TTR("Select elements with the Vertex, Edge or Face tool, then switch to the brush.");
		}
	}
	brush_limit_label->set_text(text);
	brush_limit_label->set_visible(!text.is_empty());
}

void MappingEditorPlugin::update_brush_ui() {
	if (!paint_mode) {
		return;
	}
	bool blend = paint_mode->get_selected() == 1;
	paint_color_row->set_visible(!blend);
	paint_blend_box->set_visible(blend);
	int fill = fill_mode->get_selected();
	fill_noise_box->set_visible(fill == PolygonMeshBrush::FILL_NOISE);
	fill_occlusion_box->set_visible(fill == PolygonMeshBrush::FILL_OCCLUSION);
	fill_curvature_box->set_visible(fill == PolygonMeshBrush::FILL_CURVATURE);
	displace_flatten->get_parent_control()->set_visible(displace_mode->get_selected() == PolygonMeshBrush::DISPLACE_FLATTEN);
	update_brush_limit_label();
	update_overlays();
}

// ---------------------------------------------------------------------------
// Drawing

static void _draw_world_line(Control *p_overlay, Camera3D *p_camera, const Vector3 &p_a, const Vector3 &p_b, const Color &p_color, real_t p_width) {
	if (p_camera->is_position_behind(p_a) || p_camera->is_position_behind(p_b)) {
		return;
	}
	p_overlay->draw_line(p_camera->unproject_position(p_a), p_camera->unproject_position(p_b), p_color, p_width, true);
}

void MappingEditorPlugin::draw_tools(Control *p_overlay, Camera3D *p_camera) {
	Ref<Font> font = p_overlay->get_theme_font(SNAME("font"), SNAME("Label"));
	int font_size = p_overlay->get_theme_font_size(SNAME("font_size"), SNAME("Label"));

	if (tool == TOOL_BLOCK && tool_drag.active) {
		real_t depth = block_height->get_value() > 0 ? real_t(block_height->get_value()) : last_block_depth;
		AABB b = _block_bounds(tool_drag.start, tool_drag.end, tool_drag.view_normal, depth);
		for (int i = 0; i < 12; i++) {
			Vector3 a, c;
			b.get_edge(i, a, c);
			_draw_world_line(p_overlay, p_camera, a, c, _tool_color(), 2 * EDSCALE);
		}
		if (font.is_valid() && !p_camera->is_position_behind(b.get_center())) {
			String text = vformat("%s x %s x %s", String::num(b.size.x, 3), String::num(b.size.y, 3), String::num(b.size.z, 3));
			p_overlay->draw_string(font, p_camera->unproject_position(b.position + b.size) + Vector2(6, -6) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, _tool_color());
		}
	}

	if (tool == TOOL_BLOCK && pending_block.active) {
		const AABB &b = pending_block.bounds;
		Color color = _tool_color();
		for (int i = 0; i < 12; i++) {
			Vector3 a, c;
			b.get_edge(i, a, c);
			_draw_world_line(p_overlay, p_camera, a, c, color, 2 * EDSCALE);
		}
		for (int f = 0; f < 6; f++) {
			Vector3 c = MappingModalTool::get_box_face_center(b, f);
			if (p_camera->is_position_behind(c)) {
				continue;
			}
			Vector2 pos = p_camera->unproject_position(c);
			real_t r = (f == pending_block.handle ? 6 : 4) * EDSCALE;
			p_overlay->draw_rect(Rect2(pos - Vector2(r, r), Vector2(r, r) * 2), f == pending_block.handle ? Color(1, 1, 1) : color);
		}
		if (font.is_valid() && !p_camera->is_position_behind(b.position + b.size)) {
			String text = vformat("%s x %s x %s", String::num(b.size.x, 3), String::num(b.size.y, 3), String::num(b.size.z, 3)) + " - " + TTR("Enter to build");
			p_overlay->draw_string(font, p_camera->unproject_position(b.position + b.size) + Vector2(6, -6) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, color);
		}
	}

	if (tool == TOOL_CLIP && (tool_drag.active || clip_ready)) {
		Vector3 a = tool_drag.active ? tool_drag.start : clip_points[0];
		Vector3 b = tool_drag.active ? tool_drag.end : clip_points[1];
		Vector3 dir = (b - a);
		if (dir.length() > CMP_EPSILON) {
			dir = dir.normalized();
			_draw_world_line(p_overlay, p_camera, a - dir * 1000.0, b + dir * 1000.0, Color(_clip_color(), 0.35), 1 * EDSCALE);
			_draw_world_line(p_overlay, p_camera, a, b, _clip_color(), 2 * EDSCALE);
		}
		if (clip_ready) {
			// Arrow toward the kept side.
			Vector3 mid = (clip_points[0] + clip_points[1]) * 0.5;
			real_t len = MAX((clip_points[1] - clip_points[0]).length() * 0.25, get_grid_step());
			int keep = clip_keep->get_selected();
			if (keep != PolygonMesh::CLIP_KEEP_BOTH) {
				Vector3 n = clip_plane_world.normal * (keep == PolygonMesh::CLIP_KEEP_FRONT ? 1.0 : -1.0);
				_draw_world_line(p_overlay, p_camera, mid, mid + n * len, _clip_color(), 2 * EDSCALE);
			}
			if (font.is_valid() && !p_camera->is_position_behind(mid)) {
				static const char *keep_names[3] = { TTRC("Keep Front"), TTRC("Keep Back"), TTRC("Keep Both") };
				p_overlay->draw_string(font, p_camera->unproject_position(mid) + Vector2(8, 16) * EDSCALE, TTR(keep_names[keep]) + " - " + TTR("Enter to apply"), HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, _clip_color());
			}
		}
	}

	if ((tool == TOOL_PAINT || tool == TOOL_DISPLACE) && hover_valid && hover_camera == p_camera->get_instance_id()) {
		// s&box DrawBrush: outer circle at the radius, inner circle where the falloff starts,
		// and a stroke direction line; vertex dots show what the brush can reach.
		configure_brush();
		real_t radius = brush_world_radius(p_camera, hover_hit);
		Vector3 n = hover_normal;
		Vector3 u = (Math::abs(n.y) > 0.9 ? Vector3(1, 0, 0) : Vector3(0, 1, 0)).cross(n).normalized();
		Vector3 v = n.cross(u);
		Color color = _tool_color();
		Vector3 direction = n;
		PolygonMeshInstance3D *node = ObjectDB::get_instance<PolygonMeshInstance3D>(hover_node);
		if (tool == TOOL_PAINT) {
			color = paint_mode->get_selected() == 0 ? paint_color->get_pick_color() : Color(brush->get_blend().r, brush->get_blend().g, brush->get_blend().b);
			color.a = 1.0;
		} else if (node && node->get_polygon_mesh().is_valid()) {
			// Brush colors per mode follow s&box DisplacementTool.GetBrushColor.
			static const Color mode_colors[7] = { Color(0.2, 0.9, 0.3), Color(0.95, 0.25, 0.2), Color(0.3, 0.9, 1.0), Color(1.0, 0.9, 0.2), Color(0.7, 0.3, 1.0), Color(1.0, 0.6, 0.1), Color(0.85, 0.85, 0.85) };
			color = mode_colors[CLAMP(displace_mode->get_selected(), 0, 6)];
			brush->set_radius(radius);
			Transform3D t = node->get_global_transform();
			Vector3 local = brush->get_displace_normal(node->get_polygon_mesh(), t, hover_hit, hover_normal, p_camera->project_ray_normal(mouse_pos));
			Vector3 world = t.basis.xform(local);
			direction = world.length_squared() > CMP_EPSILON2 ? world.normalized() : n;
		}
		const int steps = 48;
		real_t inner = radius * brush_hardness->get_value();
		for (int i = 0; i < steps; i++) {
			real_t a0 = Math::TAU * i / steps;
			real_t a1 = Math::TAU * (i + 1) / steps;
			Vector3 d0 = u * Math::cos(a0) + v * Math::sin(a0);
			Vector3 d1 = u * Math::cos(a1) + v * Math::sin(a1);
			_draw_world_line(p_overlay, p_camera, hover_hit + d0 * radius, hover_hit + d1 * radius, color, 2 * EDSCALE);
			if (inner > CMP_EPSILON) {
				_draw_world_line(p_overlay, p_camera, hover_hit + d0 * inner, hover_hit + d1 * inner, Color(color, 0.45), 1 * EDSCALE);
			}
		}
		real_t length = radius * Math::lerp(0.3, 0.8, brush_strength->get_value() / brush_strength->get_max());
		_draw_world_line(p_overlay, p_camera, hover_hit, hover_hit + direction * length, color, 2 * EDSCALE);

		if (brush_show_vertices->is_pressed() && node && node->get_polygon_mesh().is_valid()) {
			Ref<PolygonMesh> mesh = node->get_polygon_mesh();
			Transform3D t = node->get_global_transform();
			brush->set_radius(radius);
			for (int vertex : brush->get_brush_vertices(mesh, t, hover_hit, hover_normal, 2.0)) {
				Vector3 p = t.xform(mesh->vertices[vertex]);
				if (p_camera->is_position_behind(p)) {
					continue;
				}
				Color dot = Color(1, 1, 1, 0.7);
				if (tool == TOOL_PAINT) {
					Color c = paint_mode->get_selected() == 0 ? mesh->get_vertex_color(vertex) : mesh->get_vertex_blend(vertex);
					dot = Color(c.r, c.g, c.b, 1.0);
				}
				p_overlay->draw_circle(p_camera->unproject_position(p), 3 * EDSCALE, dot);
			}
		}

		if (adjusting != ADJUST_NONE && font.is_valid() && !p_camera->is_position_behind(hover_hit)) {
			String text = adjusting == ADJUST_RADIUS ? vformat(TTR("Radius: %s"), String::num(brush_radius->get_value(), 2)) : vformat(TTR("Strength: %s\nHardness: %s"), String::num(brush_strength->get_value(), 2), String::num(brush_hardness->get_value(), 2));
			p_overlay->draw_multiline_string(font, p_camera->unproject_position(hover_hit) + Vector2(12, -24) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, -1, Color(1, 1, 1));
		}
	}
}
