// Mapping editor modal tools: bevel, bridge, edge cut, polygon, wall and cable drawing, extrude
// along path, the block tool's adjust stage and rotate-duplicate.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (BevelTool*.cs, BridgeTool*.cs, EdgeCutTool*.cs, PolygonEditor.cs, WallEditor.cs, CableEditor.cs,
// PathExtrudeTool*.cs, BlockEditor.cs, SelectionTool.cs NudgeRotation).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// A tool that changes a mesh shows its result on the mesh itself while it runs (rebuilt from the
// original whenever a setting changes) and records one undo step when applied; canceling puts
// the original back. Drawing tools draw their shape over the viewport and add a new node when
// applied.

#include "core/math/geometry_3d.h"
#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/inspector/editor_resource_picker.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "editor/themes/editor_scale.h"
#include "scene/3d/camera_3d.h"
#include "scene/gui/check_box.h"
#include "scene/gui/label.h"
#include "scene/gui/option_button.h"
#include "scene/gui/spin_box.h"
#include "scene/resources/font.h"

static Color _modal_color() {
	return Color(0.35, 0.8, 1.0);
}

static Color _modal_invalid_color() {
	return Color(1.0, 0.35, 0.3);
}

static void _modal_line(Control *p_overlay, Camera3D *p_camera, const Vector3 &p_a, const Vector3 &p_b, const Color &p_color, real_t p_width) {
	if (p_camera->is_position_behind(p_a) || p_camera->is_position_behind(p_b)) {
		return;
	}
	p_overlay->draw_line(p_camera->unproject_position(p_a), p_camera->unproject_position(p_b), p_color, p_width, true);
}

static void _modal_marker(Control *p_overlay, Camera3D *p_camera, const Vector3 &p_point, const Color &p_color, real_t p_size) {
	if (p_camera->is_position_behind(p_point)) {
		return;
	}
	Vector2 s = p_camera->unproject_position(p_point);
	p_overlay->draw_rect(Rect2(s - Vector2(p_size, p_size) * 0.5, Vector2(p_size, p_size)), p_color);
}

// Basis whose Y axis is p_normal, with X kept along a world axis where possible.
static Basis _plane_basis(const Vector3 &p_normal) {
	Vector3 y = p_normal.normalized();
	if (y == Vector3() || y.is_equal_approx(Vector3(0, 1, 0))) {
		return Basis();
	}
	Vector3 x = Math::abs(y.x) < 0.9 ? Vector3(1, 0, 0) : Vector3(0, 0, 1);
	x = (x - y * x.dot(y)).normalized();
	Basis b;
	b.set_column(0, x);
	b.set_column(1, y);
	b.set_column(2, x.cross(y));
	return b;
}

// ---------------------------------------------------------------------------
// Starting, applying, canceling

void MappingEditorPlugin::start_modal(MappingModalTool::Mode p_mode) {
	cancel_modal();
	modal_settings_from_ui();
	modal_error = String();
	PolygonMeshInstance3D *node = get_edited();
	Ref<PolygonMesh> mesh = node ? node->get_polygon_mesh() : Ref<PolygonMesh>();
	bool ok = false;
	switch (p_mode) {
		case MappingModalTool::MODE_BEVEL:
			ok = mesh.is_valid() && tool == TOOL_EDGE && modal.begin_bevel(mesh, get_selected_edges());
			if (!ok) {
				status->set_text(TTR("Select the edges to bevel first."));
			}
			break;
		case MappingModalTool::MODE_BRIDGE:
			if (mesh.is_valid() && tool == TOOL_FACE) {
				ok = modal.begin_bridge_faces(mesh, get_selected_faces());
				if (!ok) {
					status->set_text(TTR("Select two separate groups of faces with the same number of border edges, on a closed mesh."));
				}
			} else {
				ok = mesh.is_valid() && tool == TOOL_EDGE && modal.begin_bridge_edges(mesh, get_selected_edges());
				if (!ok) {
					status->set_text(TTR("Select two separate open edge chains or loops with the same number of edges."));
				}
			}
			break;
		case MappingModalTool::MODE_EDGE_CUT:
			ok = mesh.is_valid() && modal.begin_edge_cut(mesh);
			if (!ok) {
				status->set_text(TTR("Select a mapping mesh to cut first."));
			}
			break;
		case MappingModalTool::MODE_PATH_EXTRUDE:
			ok = mesh.is_valid() && tool == TOOL_EDGE && modal.begin_path_extrude(mesh, node->get_global_transform(), get_selected_edges());
			if (!ok) {
				status->set_text(TTR("Select one chain or loop of edges as the profile first."));
			}
			break;
		case MappingModalTool::MODE_CABLE:
			modal.begin_cable();
			ok = true;
			break;
		case MappingModalTool::MODE_MIRROR:
			ok = start_mirror();
			break;
		default:
			break; // Polygon and wall tools start from block_input(), which knows the plane.
	}
	if (!ok) {
		modal.cancel();
		return;
	}
	if (modal.is_editing_mesh()) {
		modal_node = node->get_instance_id();
		modal_before = mesh_state(mesh);
		Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
	}
	refresh_modal_preview();
	update_modal_ui();
	update_overlays();
}

bool MappingEditorPlugin::start_drawing(Camera3D *p_camera, const Vector2 &p_pos) {
	int draw_mode = block_mode ? block_mode->get_selected() : 0;
	if (draw_mode == 3) {
		start_modal(MappingModalTool::MODE_CABLE);
		return modal.is_active();
	}
	if (draw_mode != 1 && draw_mode != 2) {
		return false;
	}
	Vector3 point, view_normal;
	if (!ray_to_work_plane(p_camera, p_pos, &point, &view_normal)) {
		return false;
	}
	cancel_modal();
	modal_settings_from_ui();
	modal_error = String();
	// The drawing plane: the 2D view's plane, or the horizontal plane of the surface or the ground.
	Transform3D plane(_plane_basis(view_normal == Vector3() ? Vector3(0, 1, 0) : view_normal), snap(point));
	if (draw_mode == 1) {
		modal.begin_polygon(plane);
	} else {
		modal.begin_wall(plane);
	}
	refresh_modal_preview();
	update_modal_ui();
	update_overlays();
	return true;
}

void MappingEditorPlugin::apply_modal() {
	if (!modal.is_active()) {
		return;
	}
	if (modal.get_mode() == MappingModalTool::MODE_MIRROR) {
		Plane plane;
		if (!modal.can_apply() || !get_mirror_plane(plane)) {
			status->set_text(TTR("Click two points to draw the mirror line first."));
			return;
		}
		cancel_modal();
		apply_mirror(plane);
		return;
	}
	String error;
	Vector<Vector2i> new_edges;
	Vector<int> new_faces;
	Ref<PolygonMesh> result = modal.build(&error, &new_edges, &new_faces);
	if (result.is_null()) {
		status->set_text(error.is_empty() ? TTR("Nothing to apply.") : error);
		return;
	}
	String title = modal.get_title();
	if (modal.is_editing_mesh()) {
		PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
		if (!node || node->get_polygon_mesh().is_null()) {
			modal.cancel();
			update_modal_ui();
			return;
		}
		Array before = modal_before;
		modal.cancel();
		modal_before = Array();
		node->get_polygon_mesh()->copy_mesh_from(result);
		hidden_faces.erase(node->get_instance_id());
		update_hidden_faces(node);
		commit_mesh_change(node, before, title);
		Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
		if (tool == TOOL_EDGE && !new_edges.is_empty()) {
			select_edges(new_edges);
		} else if ((tool == TOOL_FACE || tool == TOOL_TEXTURE) && !new_faces.is_empty()) {
			select_faces(new_faces);
		}
	} else {
		Transform3D xform = modal.get_result_transform();
		String name = modal.get_result_name();
		bool keep_drawing = tool == TOOL_BLOCK;
		modal.cancel();
		// World aligned textures, like blocks.
		Vector<int> all;
		for (int f = 0; f < result->get_face_count(); f++) {
			all.push_back(f);
		}
		if (name != "Cable") {
			result->texture_align_to_grid(all, xform);
		}
		add_mesh_node(result, xform, name);
		if (!keep_drawing) {
			set_tool(TOOL_OBJECT);
		}
	}
	modal_preview.unref();
	update_modal_ui();
	update_status();
	update_overlays();
}

void MappingEditorPlugin::cancel_modal() {
	if (!modal.is_active()) {
		return;
	}
	if (modal.is_editing_mesh() && modal.get_mode() != MappingModalTool::MODE_EDGE_CUT) {
		PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
		if (node && node->get_polygon_mesh().is_valid() && modal_before.size() == 2) {
			restore_state(node->get_polygon_mesh(), modal_before);
			node->update_gizmos();
		}
	}
	modal.cancel();
	modal_before = Array();
	modal_preview.unref();
	mirror_sources.clear();
	modal_dragging = false;
	modal_hover_valid = false;
	update_modal_ui();
	update_status();
	update_overlays();
}

// s&box EdgeTool.QuickBevel (F): bevel the selected edges by the grid step with the Segments setting,
// without running the bevel tool.
void MappingEditorPlugin::quick_bevel() {
	PolygonMeshInstance3D *node = get_edited();
	Vector<Vector2i> edges = get_selected_edges();
	if (tool != TOOL_EDGE || !node || node->get_polygon_mesh().is_null() || edges.is_empty()) {
		status->set_text(TTR("Select the edges to bevel first."));
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	MappingModalTool bevel;
	bevel.settings.bevel_width = get_grid_step();
	bevel.settings.bevel_segments = int(op_segments->get_value());
	String error;
	Vector<Vector2i> new_edges;
	Ref<PolygonMesh> result = bevel.begin_bevel(mesh, edges) ? bevel.build(&error, &new_edges) : Ref<PolygonMesh>();
	if (result.is_null()) {
		status->set_text(error);
		return;
	}
	Array before = mesh_state(mesh);
	mesh->copy_mesh_from(result);
	hidden_faces.erase(node->get_instance_id());
	update_hidden_faces(node);
	commit_mesh_change(node, before, TTR("Quick Bevel Edges"));
	Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
	select_edges(new_edges);
}

// ---------------------------------------------------------------------------
// Settings and preview

void MappingEditorPlugin::modal_settings_from_ui() {
	if (!modal_width) {
		return;
	}
	MappingModalTool::Settings &s = modal.settings;
	s.bevel_width = modal_width->get_value();
	s.bevel_segments = int(modal_segments->get_value());
	s.bevel_measure_width = modal_measure_width->is_pressed();
	s.bevel_round = modal_round->is_pressed();
	s.bevel_soft = modal_soft->is_pressed();
	s.bridge_steps = int(modal_steps->get_value());
	s.bridge_twist = int(modal_twist->get_value());
	s.bridge_from_bend = modal_from_bend->get_value();
	s.bridge_to_bend = modal_to_bend->get_value();
	s.polygon_height = modal_height->get_value();
	s.wall_height = modal_height->get_value();
	s.wall_thickness = modal_thickness->get_value();
	s.wall_alignment = MappingModalTool::WallAlignment(modal_alignment->get_selected());
	s.cable_radius = modal_radius->get_value();
	s.cable_sides = int(modal_sides->get_value());
	s.cable_detail = int(modal_detail->get_value());
	s.cable_slack = modal_slack->get_value();
	s.cable_caps = modal_caps->is_pressed();
	s.cable_offset_from_surface = modal_offset_surface->is_pressed();
	s.material = active_material ? Ref<Material>(active_material->get_edited_resource()) : Ref<Material>();
}

void MappingEditorPlugin::refresh_modal_preview() {
	modal_error = String();
	modal_preview.unref();
	if (!modal.is_active()) {
		return;
	}
	MappingModalTool::Mode mode = modal.get_mode();
	if (mode == MappingModalTool::MODE_BEVEL || mode == MappingModalTool::MODE_BRIDGE) {
		PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
		if (!node || node->get_polygon_mesh().is_null()) {
			return;
		}
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		Ref<PolygonMesh> result = modal.build(&modal_error);
		if (result.is_valid()) {
			mesh->copy_mesh_from(result);
		} else {
			restore_state(mesh, modal_before);
		}
		modal_preview_version = mesh->get_topology_version();
		update_hidden_faces(node);
		node->update_gizmos();
	} else if (!modal.is_editing_mesh() && mode != MappingModalTool::MODE_MIRROR && modal.can_apply()) {
		modal_preview = modal.build(&modal_error);
	}
	if (modal_help) {
		modal_help->set_text(modal_error.is_empty() ? modal.get_help() : modal_error);
	}
}

void MappingEditorPlugin::_modal_value_changed(double p_value) {
	if (modal_updating) {
		return;
	}
	modal_settings_from_ui();
	refresh_modal_preview();
	update_overlays();
}

void MappingEditorPlugin::_modal_toggled(bool p_pressed) {
	if (modal_updating) {
		return;
	}
	if (modal.get_mode() == MappingModalTool::MODE_EDGE_CUT && modal.is_loop_mode() != modal_loop->is_pressed()) {
		modal.set_loop_mode(modal_loop->is_pressed());
		update_modal_ui();
	}
	_modal_value_changed(0);
}

void MappingEditorPlugin::_modal_item_selected(int p_index) {
	_modal_value_changed(0);
}

void MappingEditorPlugin::_block_mode_selected(int p_index) {
	if (modal.is_active() && !modal.is_editing_mesh()) {
		cancel_modal();
	}
	if (pending_block.active) {
		confirm_pending_block();
	}
	for (Control *c : { (Control *)block_shape, (Control *)block_sides, (Control *)block_height, (Control *)block_wall }) {
		Object::cast_to<Control>(c->get_parent())->set_visible(p_index == 0);
	}
	update_modal_ui();
}

void MappingEditorPlugin::update_modal_ui() {
	if (!modal_section) {
		return;
	}
	modal_updating = true;
	MappingModalTool::Mode mode = modal.get_mode();
	// Drawing settings are shown in the Block tool before the first click, too.
	if (mode == MappingModalTool::MODE_NONE && tool == TOOL_BLOCK && block_mode && block_mode->get_selected() > 0) {
		static const MappingModalTool::Mode draw_modes[] = { MappingModalTool::MODE_NONE, MappingModalTool::MODE_POLYGON, MappingModalTool::MODE_WALL, MappingModalTool::MODE_CABLE };
		mode = draw_modes[block_mode->get_selected()];
	}
	bool active = modal.is_active();
	modal_section->set_visible(mode != MappingModalTool::MODE_NONE);
	modal_title->set_text(active ? modal.get_title() : TTR("Drawing"));
	modal_help->set_text(!modal_error.is_empty() ? modal_error : active ? modal.get_help()
																		: TTR("Click in the viewport to start."));
	auto show = [](Control *p_control, bool p_visible) {
		Control *row = Object::cast_to<Control>(p_control->get_parent());
		(Object::cast_to<SpinBox>(p_control) || Object::cast_to<OptionButton>(p_control) ? row : p_control)->set_visible(p_visible);
	};
	bool bevel = mode == MappingModalTool::MODE_BEVEL;
	bool bridge = mode == MappingModalTool::MODE_BRIDGE;
	bool polygon = mode == MappingModalTool::MODE_POLYGON;
	bool wall = mode == MappingModalTool::MODE_WALL;
	bool cable = mode == MappingModalTool::MODE_CABLE;
	show(modal_width, bevel);
	show(modal_segments, bevel);
	show(modal_measure_width, bevel);
	show(modal_round, bevel);
	show(modal_soft, bevel);
	show(modal_steps, bridge);
	show(modal_twist, bridge);
	show(modal_from_bend, bridge);
	show(modal_to_bend, bridge);
	show(modal_loop, mode == MappingModalTool::MODE_EDGE_CUT);
	modal_loop->set_pressed(modal.is_loop_mode());
	show(modal_height, polygon || wall);
	show(modal_thickness, wall);
	show(modal_alignment, wall);
	show(modal_radius, cable);
	show(modal_sides, cable);
	show(modal_detail, cable);
	show(modal_slack, cable);
	show(modal_caps, cable);
	show(modal_offset_surface, cable);
	Object::cast_to<Control>(modal_apply_button->get_parent())->set_visible(active);
	modal_updating = false;
}

// ---------------------------------------------------------------------------
// Input

bool MappingEditorPlugin::modal_hover_point(Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_point) {
	switch (modal.get_mode()) {
		case MappingModalTool::MODE_POLYGON:
		case MappingModalTool::MODE_WALL: {
			const Transform3D &plane = modal.get_plane();
			Plane p(plane.basis.get_column(1), plane.origin);
			Vector3 hit;
			if (!p.intersects_ray(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), &hit)) {
				// Orthographic views look along the plane's normal from either side.
				if (!p.intersects_ray(p_camera->project_ray_origin(p_pos), -p_camera->project_ray_normal(p_pos), &hit)) {
					return false;
				}
			}
			hit = p.project(snap(hit));
			const Vector<Vector3> &pts = modal.get_points();
			// Snap onto the first point to close the shape.
			if (pts.size() >= 3 && !p_camera->is_position_behind(pts[0]) && p_camera->unproject_position(pts[0]).distance_to(p_pos) < 10 * EDSCALE) {
				hit = pts[0];
			}
			*r_point = hit;
			return true;
		}
		case MappingModalTool::MODE_CABLE: {
			int face = -1;
			Vector3 hit;
			PolygonMeshInstance3D *m = pick_mesh(p_camera, p_pos, &face, &hit);
			if (m && face >= 0) {
				Transform3D t = m->get_global_transform();
				Vector3 n = t.basis.xform(m->get_polygon_mesh()->get_face_normal(face)).normalized();
				*r_point = t.xform(hit) + (modal.settings.cable_offset_from_surface ? n * modal.settings.cable_radius : Vector3());
				return true;
			}
			Vector3 ground;
			if (!Plane(Vector3(0, 1, 0), 0).intersects_ray(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), &ground)) {
				return false;
			}
			*r_point = snap(ground) + (modal.settings.cable_offset_from_surface ? Vector3(0, modal.settings.cable_radius, 0) : Vector3());
			return true;
		}
		case MappingModalTool::MODE_MIRROR: {
			// The line is drawn on the work plane, the ground or the 2D view's plane.
			Vector3 point, normal;
			if (!ray_to_work_plane(p_camera, p_pos, &point, &normal)) {
				return false;
			}
			modal_hover_normal = normal == Vector3() ? Vector3(0, 1, 0) : normal;
			*r_point = Plane(modal_hover_normal, point).project(snap(point));
			return true;
		}
		case MappingModalTool::MODE_PATH_EXTRUDE: {
			const Vector<Vector3> &pts = modal.get_points();
			Vector3 last = pts.is_empty() ? Vector3() : pts[pts.size() - 1];
			Vector3 forward = -p_camera->get_global_transform().basis.get_column(2);
			int axis = forward.abs().max_axis_index();
			// A 2D view draws in its view plane through the last point, the 3D view on the horizontal
			// plane through it.
			Vector3 point;
			if (p_camera->get_projection() == Camera3D::PROJECTION_ORTHOGONAL && Math::abs(forward[axis]) > 0.999) {
				point = p_camera->project_ray_origin(p_pos);
			} else {
				axis = 1;
				if (!Plane(Vector3(0, 1, 0), last.y).intersects_ray(p_camera->project_ray_origin(p_pos), p_camera->project_ray_normal(p_pos), &point)) {
					return false;
				}
			}
			point = snap(point);
			point[axis] = last[axis];
			*r_point = point;
			return true;
		}
		case MappingModalTool::MODE_EDGE_CUT: {
			// s&box EdgeCutTool.FindCutPoint: a vertex near the cursor, else the nearest point on an
			// edge near it, else (after the first point) the point on the face. Mesh-local result.
			PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
			if (!node || node->get_polygon_mesh().is_null()) {
				return false;
			}
			Ref<PolygonMesh> mesh = node->get_polygon_mesh();
			Transform3D t = node->get_global_transform();
			Vector3 hit;
			int face = pick_face(node, p_camera, p_pos, &hit);
			int vertex = pick_vertex(node, p_camera, p_pos);
			// Elements of the face under the cursor win over elements hidden behind it.
			if (vertex >= 0 && (face < 0 || mesh->find_corner(face, vertex) >= 0)) {
				*r_point = mesh->vertices[vertex];
				return true;
			}
			int edge_index = pick_edge(node, p_camera, p_pos);
			if (edge_index >= 0 && (face < 0 || mesh->get_face_edges(face).has(mesh->get_edges()[edge_index]))) {
				Vector2i e = mesh->get_edges()[edge_index];
				Vector3 a = mesh->vertices[e.x];
				Vector3 b = mesh->vertices[e.y];
				// Closest point on the edge to the cursor ray, in mesh space.
				Transform3D inv = t.affine_inverse();
				Vector3 from = inv.xform(p_camera->project_ray_origin(p_pos));
				Vector3 to = from + inv.basis.xform(p_camera->project_ray_normal(p_pos)) * 10000.0;
				Vector3 on_edge, on_ray;
				Geometry3D::get_closest_points_between_segments(a, b, from, to, on_edge, on_ray);
				if (is_snap_active()) {
					// Slide to the nearest grid point, projected back onto the edge.
					Vector3 dir = (b - a).normalized();
					real_t s = (inv.xform(snap(t.xform(on_edge))) - a).dot(dir);
					on_edge = a + dir * CLAMP(s, real_t(0), a.distance_to(b));
				}
				*r_point = on_edge;
				return true;
			}
			if (face >= 0 && !modal.get_points().is_empty()) {
				*r_point = hit;
				return true;
			}
			return false;
		}
		default:
			return false;
	}
}

EditorPlugin::AfterGUIInput MappingEditorPlugin::modal_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	MappingModalTool::Mode mode = modal.get_mode();
	Ref<InputEventKey> key = p_event;
	if (key.is_valid() && key->is_pressed() && !key->is_echo()) {
		switch (key->get_keycode()) {
			case Key::ENTER:
			case Key::KP_ENTER:
				apply_modal();
				return AFTER_GUI_INPUT_STOP;
			case Key::ESCAPE:
				cancel_modal();
				return AFTER_GUI_INPUT_STOP;
			case Key::BACKSPACE:
			case Key::KEY_DELETE:
				if (!modal.is_editing_mesh() || mode == MappingModalTool::MODE_EDGE_CUT) {
					modal.remove_last_point();
					refresh_modal_preview();
					update_overlays();
					return AFTER_GUI_INPUT_STOP;
				}
				break;
			case Key::V:
				if (mode == MappingModalTool::MODE_EDGE_CUT) {
					modal.set_loop_mode(!modal.is_loop_mode());
					update_modal_ui();
					update_overlays();
					return AFTER_GUI_INPUT_STOP;
				}
				break;
			case Key::BRACKETLEFT:
			case Key::BRACKETRIGHT:
				if (mode == MappingModalTool::MODE_BRIDGE) {
					// s&box mesh.bridge-increase / mesh.bridge-decrease.
					modal_steps->set_value(modal_steps->get_value() + (key->get_keycode() == Key::BRACKETRIGHT ? 1 : -1));
					return AFTER_GUI_INPUT_STOP;
				}
				break;
			default:
				break;
		}
	}

	Ref<InputEventMouseButton> mb = p_event;
	Ref<InputEventMouseMotion> mm = p_event;
	if (mb.is_valid() && mb->get_button_index() == MouseButton::RIGHT && mb->is_pressed() && !modal.is_editing_mesh()) {
		// Right-click finishes a drawing (s&box polygon and wall editors build on right-click too).
		if (modal.can_apply()) {
			apply_modal();
			return AFTER_GUI_INPUT_STOP;
		}
	}

	if (mode == MappingModalTool::MODE_BEVEL || mode == MappingModalTool::MODE_BRIDGE) {
		// Drag sideways to change the bevel width, or up and down to bend the bridge.
		if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && !mb->is_alt_pressed()) {
			if (mb->is_pressed()) {
				modal_dragging = true;
				modal_drag_mouse = mb->get_position();
				modal_drag_value = mode == MappingModalTool::MODE_BEVEL ? modal.settings.bevel_width : modal.settings.bridge_from_bend;
				// Meters per pixel at the depth of the edited mesh.
				PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
				Vector3 center = node ? node->get_global_transform().xform(node->get_polygon_mesh()->get_aabb().get_center()) : Vector3();
				real_t depth = MAX(real_t(0.01), p_camera->get_global_transform().origin.distance_to(center));
				Vector3 a = p_camera->project_position(modal_drag_mouse, depth);
				Vector3 b = p_camera->project_position(modal_drag_mouse + Vector2(1, 0), depth);
				modal_drag_scale = MAX(real_t(0.0001), a.distance_to(b));
			} else {
				modal_dragging = false;
			}
			return AFTER_GUI_INPUT_STOP;
		}
		if (mm.is_valid() && modal_dragging) {
			Vector2 delta = mm->get_position() - modal_drag_mouse;
			if (mode == MappingModalTool::MODE_BEVEL) {
				real_t width = MAX(real_t(0.001), modal_drag_value + delta.x * modal_drag_scale);
				if (is_snap_active()) {
					real_t step = get_grid_step() / 8.0;
					width = MAX(step, Math::snapped(width, step));
				}
				modal_width->set_value(width);
			} else {
				real_t bend = modal_drag_value - delta.y / (200.0 * EDSCALE);
				modal_from_bend->set_value(Math::snapped(bend, 0.05));
				modal_to_bend->set_value(Math::snapped(bend, 0.05));
			}
			return AFTER_GUI_INPUT_STOP;
		}
		if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT) {
			return AFTER_GUI_INPUT_STOP;
		}
		return AFTER_GUI_INPUT_PASS;
	}

	// Point placing tools.
	if (mm.is_valid() || (mb.is_valid() && mb->is_pressed())) {
		Ref<InputEventMouse> mouse = p_event;
		if (mode == MappingModalTool::MODE_EDGE_CUT && modal.is_loop_mode()) {
			PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
			int edge_index = node ? pick_edge(node, p_camera, mouse->get_position()) : -1;
			if (edge_index >= 0) {
				Ref<PolygonMesh> mesh = node->get_polygon_mesh();
				Vector2i e = mesh->get_edges()[edge_index];
				Transform3D t = node->get_global_transform();
				Vector2 sa = p_camera->unproject_position(t.xform(mesh->vertices[e.x]));
				Vector2 sb = p_camera->unproject_position(t.xform(mesh->vertices[e.y]));
				real_t len2 = sa.distance_squared_to(sb);
				real_t along = len2 > CMP_EPSILON ? (mouse->get_position() - sa).dot(sb - sa) / len2 : 0.5;
				if (is_snap_active()) {
					along = Math::snapped(along, 0.25);
				}
				modal.set_loop_hover(e, CLAMP(along, real_t(0.01), real_t(0.99)));
			} else {
				modal.set_loop_hover(Vector2i(-1, -1), 0.5);
			}
			modal_hover_camera = p_camera->get_instance_id();
		} else {
			Vector3 point;
			modal_hover_valid = modal_hover_point(p_camera, mouse->get_position(), &point);
			modal_hover = point;
			modal_hover_camera = p_camera->get_instance_id();
		}
		update_overlays();
	}
	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT && mb->is_pressed() && !mb->is_alt_pressed()) {
		if (mode == MappingModalTool::MODE_EDGE_CUT && modal.is_loop_mode()) {
			if (modal.can_apply()) {
				apply_modal();
				// s&box keeps the loop cut tool running for more cuts.
				start_modal(MappingModalTool::MODE_EDGE_CUT);
			}
			return AFTER_GUI_INPUT_STOP;
		}
		if (modal_hover_valid) {
			if (mode == MappingModalTool::MODE_EDGE_CUT && !modal.can_add_cut_point(modal_hover)) {
				status->set_text(TTR("Each cut point must share a face with the previous one, and the first must lie on an edge or a corner."));
				return AFTER_GUI_INPUT_STOP;
			}
			if (mode == MappingModalTool::MODE_MIRROR && modal.get_points().size() != 1) {
				modal.set_mirror_normal(modal_hover_normal);
			}
			bool finished = modal.add_point(modal_hover);
			refresh_modal_preview();
			if (finished) {
				apply_modal();
			}
		}
		update_overlays();
		return AFTER_GUI_INPUT_STOP;
	}
	if (mb.is_valid() && mb->get_button_index() == MouseButton::LEFT) {
		return AFTER_GUI_INPUT_STOP;
	}
	return AFTER_GUI_INPUT_PASS;
}

// ---------------------------------------------------------------------------
// Drawing

void MappingEditorPlugin::draw_modal(Control *p_overlay, Camera3D *p_camera) {
	if (!modal.is_active()) {
		return;
	}
	MappingModalTool::Mode mode = modal.get_mode();
	Color color = _modal_color();
	real_t width = 2 * EDSCALE;
	real_t marker = 6 * EDSCALE;
	bool here = modal_hover_camera == p_camera->get_instance_id();
	Ref<Font> font = p_overlay->get_theme_font(SNAME("font"), SNAME("Label"));
	int font_size = p_overlay->get_theme_font_size(SNAME("font_size"), SNAME("Label"));

	if (mode == MappingModalTool::MODE_BEVEL || mode == MappingModalTool::MODE_BRIDGE) {
		// The mesh shows the result; label the value being dragged.
		if (font.is_valid() && modal_dragging && here) {
			String text = mode == MappingModalTool::MODE_BEVEL ? vformat(TTR("Width: %s m"), String::num(modal.settings.bevel_width, 4))
															   : vformat(TTR("Bend: %s"), String::num(modal.settings.bridge_from_bend, 2));
			p_overlay->draw_string(font, modal_drag_mouse + Vector2(12, -12) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, color);
		}
		return;
	}

	if (mode == MappingModalTool::MODE_MIRROR) {
		draw_mirror(p_overlay, p_camera);
		return;
	}

	if (mode == MappingModalTool::MODE_EDGE_CUT) {
		PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
		if (!node) {
			return;
		}
		Transform3D t = node->get_global_transform();
		if (modal.is_loop_mode()) {
			bool closed = false;
			Vector<Vector3> loop = modal.get_loop_preview(&closed);
			for (int i = 1; i < loop.size(); i++) {
				_modal_line(p_overlay, p_camera, t.xform(loop[i - 1]), t.xform(loop[i]), Color(1.0, 0.6, 0.1), width);
			}
			if (closed && loop.size() > 2) {
				_modal_line(p_overlay, p_camera, t.xform(loop[loop.size() - 1]), t.xform(loop[0]), Color(1.0, 0.6, 0.1), width);
			}
			return;
		}
		const Vector<Vector3> &pts = modal.get_points();
		for (int i = 0; i < pts.size(); i++) {
			if (i > 0) {
				_modal_line(p_overlay, p_camera, t.xform(pts[i - 1]), t.xform(pts[i]), color, width);
			}
			_modal_marker(p_overlay, p_camera, t.xform(pts[i]), color, marker);
		}
		if (modal_hover_valid && here) {
			bool valid = modal.can_add_cut_point(modal_hover);
			Color c = valid ? Color(0.4, 1.0, 0.5) : _modal_invalid_color();
			if (!pts.is_empty()) {
				_modal_line(p_overlay, p_camera, t.xform(pts[pts.size() - 1]), t.xform(modal_hover), Color(c, 0.6), 1 * EDSCALE);
			}
			_modal_marker(p_overlay, p_camera, t.xform(modal_hover), c, marker);
		}
		return;
	}

	// Drawing tools: the shape so far, the placed points and the segment to the cursor.
	if (modal_preview.is_valid()) {
		Transform3D t = modal.get_result_transform();
		for (const Vector2i &e : modal_preview->get_edges()) {
			_modal_line(p_overlay, p_camera, t.xform(modal_preview->vertices[e.x]), t.xform(modal_preview->vertices[e.y]), Color(color, 0.7), 1 * EDSCALE);
		}
	}
	const Vector<Vector3> &pts = modal.get_points();
	if (mode == MappingModalTool::MODE_PATH_EXTRUDE) {
		const Vector<Vector3> &profile = modal.get_profile();
		for (int i = 1; i < profile.size(); i++) {
			_modal_line(p_overlay, p_camera, profile[i - 1], profile[i], Color(1.0, 0.6, 0.1), width);
		}
	}
	Vector<Vector3> line = mode == MappingModalTool::MODE_CABLE ? modal.get_cable_path() : pts;
	for (int i = 1; i < line.size(); i++) {
		_modal_line(p_overlay, p_camera, line[i - 1], line[i], color, width);
	}
	if (modal.is_closed() && pts.size() > 2) {
		_modal_line(p_overlay, p_camera, pts[pts.size() - 1], pts[0], color, width);
	}
	for (int i = 0; i < pts.size(); i++) {
		_modal_marker(p_overlay, p_camera, pts[i], i == 0 ? Color(1, 1, 1) : color, marker);
	}
	if (modal_hover_valid && here) {
		if (!pts.is_empty()) {
			_modal_line(p_overlay, p_camera, pts[pts.size() - 1], modal_hover, Color(color, 0.5), 1 * EDSCALE);
			if (font.is_valid() && !p_camera->is_position_behind(modal_hover)) {
				String text = String::num(pts[pts.size() - 1].distance_to(modal_hover), 3) + " m";
				p_overlay->draw_string(font, p_camera->unproject_position(modal_hover) + Vector2(10, -10) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, color);
			}
		}
		_modal_marker(p_overlay, p_camera, modal_hover, Color(1, 1, 1, 0.8), marker);
	}
}

// ---------------------------------------------------------------------------
// Block tool adjust stage

int MappingEditorPlugin::pick_block_handle(Camera3D *p_camera, const Vector2 &p_pos) const {
	if (!pending_block.active) {
		return -1;
	}
	int best = -1;
	real_t best_distance = 10 * EDSCALE;
	for (int f = 0; f < 6; f++) {
		Vector3 c = MappingModalTool::get_box_face_center(pending_block.bounds, f);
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

void MappingEditorPlugin::confirm_pending_block() {
	if (!pending_block.active) {
		return;
	}
	pending_block.active = false;
	pending_block.handle = -1;
	create_block(pending_block.bounds);
	update_overlays();
}

// ---------------------------------------------------------------------------
// Rotate and rotate-duplicate (s&box SelectionTool NudgeRotation, Alt and Alt+Shift arrows).

void MappingEditorPlugin::rotate_selection(Camera3D *p_camera, const Vector2 &p_direction, bool p_duplicate) {
	// Turn about the camera's up axis for left/right and its right axis for up/down, snapped to the
	// nearest world axis so the result stays on the grid.
	Basis cam = p_camera->get_global_transform().basis;
	Vector3 axis_source = p_direction.x != 0 ? cam.get_column(1) : cam.get_column(0);
	int i = axis_source.abs().max_axis_index();
	Vector3 axis;
	axis[i] = SIGN(axis_source[i]);
	real_t degrees = Node3DEditor::get_singleton() ? Node3DEditor::get_singleton()->get_rotate_snap() : 15.0;
	if (degrees <= 0) {
		degrees = 15.0;
	}
	degrees *= (p_direction.x > 0 || p_direction.y < 0) ? -1.0 : 1.0;
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();

	if (tool == TOOL_OBJECT) {
		Vector<PolygonMeshInstance3D *> nodes = get_selected_meshes();
		if (nodes.is_empty()) {
			return;
		}
		AABB bounds;
		bool first = true;
		for (PolygonMeshInstance3D *n : nodes) {
			AABB b = n->get_global_transform().xform(n->get_polygon_mesh()->get_aabb());
			bounds = first ? b : bounds.merge(b);
			first = false;
		}
		Vector3 center = pivot.installed ? pivot.position : snap(bounds.get_center());
		Node *owner = EditorInterface::get_singleton()->get_edited_scene_root();
		ur->create_action(p_duplicate ? TTR("Rotate Duplicate Mapping Meshes") : TTR("Rotate Mapping Meshes"), UndoRedo::MERGE_DISABLE, nodes[0]);
		Vector<Node *> copies;
		for (PolygonMeshInstance3D *n : nodes) {
			Transform3D global = MappingModalTool::rotate_about(n->get_global_transform(), center, axis, degrees);
			Node3D *parent = Object::cast_to<Node3D>(n->get_parent());
			Transform3D local = parent ? parent->get_global_transform().affine_inverse() * global : global;
			if (p_duplicate) {
				PolygonMeshInstance3D *copy = Object::cast_to<PolygonMeshInstance3D>(n->duplicate());
				if (!copy) {
					continue;
				}
				copy->set_polygon_mesh(n->get_polygon_mesh()->duplicate_mesh());
				ur->add_do_method(n->get_parent(), "add_child", copy, true);
				ur->add_do_method(n->get_parent(), "move_child", copy, n->get_index() + 1);
				ur->add_do_method(copy, "set_owner", owner);
				ur->add_do_method(copy, "set_transform", local);
				ur->add_do_reference(copy);
				ur->add_undo_method(n->get_parent(), "remove_child", copy);
				copies.push_back(copy);
			} else {
				ur->add_do_method(n, "set_transform", local);
				ur->add_undo_method(n, "set_transform", n->get_transform());
			}
		}
		if (!p_duplicate) {
			ur->add_do_method(this, "_sync_pivot_nodes");
			ur->add_undo_method(this, "_sync_pivot_nodes");
		}
		ur->commit_action();
		if (p_duplicate && !copies.is_empty()) {
			EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
			selection->clear();
			for (Node *c : copies) {
				selection->add_node(c);
			}
		}
		return;
	}

	PolygonMeshInstance3D *node = get_edited();
	Vector<int> verts = get_selected_vertices();
	if (!node || verts.is_empty()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Array before = mesh_state(mesh);
	Transform3D t = node->get_global_transform();
	Transform3D inv = t.affine_inverse();
	Vector3 center;
	if (pivot.installed) {
		center = pivot.position;
	} else {
		for (int v : verts) {
			center += t.xform(mesh->vertices[v]);
		}
		center /= verts.size();
	}
	Vector<int> faces = get_selected_faces();
	if (p_duplicate && (tool == TOOL_FACE || tool == TOOL_TEXTURE) && !faces.is_empty()) {
		// Rotate a copy of the faces, leaving the originals.
		Vector<int> copies;
		mesh->duplicate_faces(faces, Vector3(), &copies);
		verts = mesh->faces_to_vertices(copies);
		faces = copies;
	}
	HashMap<int, PolygonMesh::TextureParameters> start_texture = get_start_texture(mesh, verts);
	for (int v : verts) {
		mesh->vertices[v] = inv.xform(MappingModalTool::rotate_about(Transform3D(Basis(), t.xform(mesh->vertices[v])), center, axis, degrees).origin);
	}
	restore_unlocked_textures(mesh, start_texture, TEXTURE_ROTATE);
	mesh->changed();
	commit_mesh_change(node, before, p_duplicate ? TTR("Rotate Duplicate Mapping Elements") : TTR("Rotate Mapping Elements"));
	if (p_duplicate && (tool == TOOL_FACE || tool == TOOL_TEXTURE)) {
		Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
		select_faces(faces);
	}
}

// ---------------------------------------------------------------------------
// Selection bounds (s&box selection-bounds toggle): the world box around the selection, with its
// size.

void MappingEditorPlugin::draw_selection_bounds(Control *p_overlay, Camera3D *p_camera) {
	if (!show_selection_bounds || !show_selection_bounds->is_pressed()) {
		return;
	}
	AABB box;
	if (!get_selection_bounds(box)) {
		return;
	}
	Color color(1.0, 0.85, 0.3, 0.8);
	for (int i = 0; i < 12; i++) {
		Vector3 a, b;
		box.get_edge(i, a, b);
		_modal_line(p_overlay, p_camera, a, b, color, 1 * EDSCALE);
	}
	Ref<Font> font = p_overlay->get_theme_font(SNAME("font"), SNAME("Label"));
	int font_size = p_overlay->get_theme_font_size(SNAME("font_size"), SNAME("Label"));
	Vector3 corner = box.position + box.size;
	if (font.is_valid() && !p_camera->is_position_behind(corner)) {
		String text = vformat("%s x %s x %s", String::num(box.size.x, 3), String::num(box.size.y, 3), String::num(box.size.z, 3));
		p_overlay->draw_string(font, p_camera->unproject_position(corner) + Vector2(6, -6) * EDSCALE, text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size, color);
	}
}
