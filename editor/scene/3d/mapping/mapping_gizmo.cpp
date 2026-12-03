// Element selection and transform for PolygonMeshInstance3D through Godot subgizmos.
//
// Behavior ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (SelectionTool.cs, MoveTool.cs, RotateTool.cs, ScaleTool.cs, FaceTool.cs: Shift+drag
// extrudes the selected faces; texture lock keeps textures on moved geometry).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "editor/scene/3d/mapping/mapping_editor_plugin.h"

#include "core/input/input.h"
#include "editor/editor_string_names.h"
#include "scene/3d/camera_3d.h"
#include "scene/gui/check_box.h"

MappingGizmoPlugin::MappingGizmoPlugin(MappingEditorPlugin *p_editor) {
	editor = p_editor;
}

bool MappingGizmoPlugin::has_gizmo(Node3D *p_spatial) {
	return Object::cast_to<PolygonMeshInstance3D>(p_spatial) != nullptr;
}

void MappingGizmoPlugin::redraw(EditorNode3DGizmo *p_gizmo) {
	// Elements are drawn by MappingEditorPlugin::draw_elements() over the viewport, so they
	// stay visible through geometry like Hammer's selection overlay.
	p_gizmo->clear();
}

static bool _gizmo_active(const MappingEditorPlugin *p_editor, const EditorNode3DGizmo *p_gizmo) {
	return p_editor->is_mapping_enabled() && p_editor->is_element_mode() && Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d()) && Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d())->get_polygon_mesh().is_valid();
}

int MappingGizmoPlugin::subgizmos_intersect_ray(const EditorNode3DGizmo *p_gizmo, Camera3D *p_camera, const Vector2 &p_point) const {
	if (!_gizmo_active(editor, p_gizmo)) {
		return -1;
	}
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d());
	switch (editor->get_tool()) {
		case MappingEditorPlugin::TOOL_VERTEX:
			return editor->pick_vertex(node, p_camera, p_point);
		case MappingEditorPlugin::TOOL_EDGE:
			return editor->pick_edge(node, p_camera, p_point);
		default:
			return editor->pick_face(node, p_camera, p_point);
	}
}

Vector<int> MappingGizmoPlugin::subgizmos_intersect_frustum(const EditorNode3DGizmo *p_gizmo, const Camera3D *p_camera, const Vector<Plane> &p_frustum) const {
	Vector<int> r;
	if (!_gizmo_active(editor, p_gizmo)) {
		return r;
	}
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d());
	int kind = MappingEditorPlugin::element_kind(editor->get_tool());
	if (!p_camera || kind < 0) {
		return r;
	}
	// Box selection follows the same partial and select-through rules as the lasso (s&box SelectionTool).
	return MappingSelection::select_in_frustum(node->get_polygon_mesh(), MappingSelection::ElementKind(kind), node->get_global_transform(), MappingScreenProjection::from_camera(p_camera), p_frustum, editor->is_lasso_partial(), editor->is_select_through(), editor->get_hidden_faces(node));
}

Vector<int> MappingEditorPlugin::element_vertices(const Ref<PolygonMesh> &p_mesh, int p_id) const {
	switch (tool) {
		case TOOL_VERTEX:
			return p_id >= 0 && p_id < p_mesh->get_vertex_count() ? Vector<int>({ p_id }) : Vector<int>();
		case TOOL_EDGE: {
			Vector<Vector2i> edges = p_mesh->get_edges();
			if (p_id < 0 || p_id >= edges.size()) {
				return Vector<int>();
			}
			return Vector<int>({ edges[p_id].x, edges[p_id].y });
		}
		default:
			return p_id >= 0 && p_id < p_mesh->get_face_count() ? p_mesh->get_face_vertices(p_id) : Vector<int>();
	}
}

Transform3D MappingEditorPlugin::element_transform(const Ref<PolygonMesh> &p_mesh, int p_id) const {
	Vector<int> verts = element_vertices(p_mesh, p_id);
	if (verts.is_empty()) {
		return Transform3D();
	}
	Transform3D xf;
	if (tool == TOOL_FACE || tool == TOOL_TEXTURE) {
		xf.origin = p_mesh->get_face_center(p_id);
		// Local space follows the face: Y is the normal, so local moves push along it.
		Vector3 n = p_mesh->get_face_normal(p_id);
		if (!n.is_zero_approx()) {
			Vector3 ref = Math::abs(n.y) > 0.9 ? Vector3(0, 0, 1) : Vector3(0, 1, 0);
			Vector3 x = ref.cross(n).normalized();
			Vector3 z = x.cross(n).normalized();
			xf.basis = Basis(x, n, z);
		}
		return xf;
	}
	Vector3 c;
	for (int v : verts) {
		c += p_mesh->vertices[v];
	}
	xf.origin = c / verts.size();
	return xf;
}

Transform3D MappingGizmoPlugin::get_subgizmo_transform(const EditorNode3DGizmo *p_gizmo, int p_id) const {
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d());
	if (!node || node->get_polygon_mesh().is_null()) {
		return Transform3D();
	}
	return editor->element_transform(node->get_polygon_mesh(), p_id);
}

void MappingGizmoPlugin::set_subgizmo_transform(const EditorNode3DGizmo *p_gizmo, int p_id, Transform3D p_transform) {
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d());
	if (!node || node->get_polygon_mesh().is_null()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	MappingEditorPlugin::DragState &drag = editor->drag;
	if (!drag.active || drag.node != node->get_instance_id()) {
		drag = MappingEditorPlugin::DragState();
		drag.active = true;
		drag.node = node->get_instance_id();
		drag.before = MappingEditorPlugin::mesh_state(mesh);
		Vector<int> ids = p_gizmo->get_subgizmo_selection();
		if (!ids.has(p_id)) {
			ids.push_back(p_id);
		}
		// Shift when a face drag starts extrudes the faces first (s&box FaceTool).
		if ((editor->tool == MappingEditorPlugin::TOOL_FACE) && Input::get_singleton()->is_key_pressed(Key::SHIFT)) {
			drag.extruded = mesh->extrude_faces(ids, 0.0);
		}
		for (int id : ids) {
			drag.start_xforms[id] = editor->element_transform(mesh, id);
		}
		drag.start_positions.resize(mesh->vertices.size());
		for (uint32_t i = 0; i < mesh->vertices.size(); i++) {
			drag.start_positions[i] = mesh->vertices[i];
		}
		Vector<int> moved;
		for (int id : ids) {
			moved.append_array(editor->element_vertices(mesh, id));
		}
		for (int f : mesh->vertices_to_faces(moved, false)) {
			drag.start_texture[f] = mesh->get_face_texture_parameters(f);
		}
	}
	if (!drag.start_xforms.has(p_id)) {
		return;
	}
	Transform3D delta = p_transform * drag.start_xforms[p_id].affine_inverse();
	for (int v : editor->element_vertices(mesh, p_id)) {
		if (v < int(drag.start_positions.size())) {
			mesh->vertices[v] = delta.xform(drag.start_positions[v]);
		}
	}
	if (editor->texture_lock && !editor->texture_lock->is_pressed()) {
		// Texture lock off: the projection stays fixed in place while the geometry moves.
		for (const KeyValue<int, PolygonMesh::TextureParameters> &E : drag.start_texture) {
			if (E.key < mesh->get_face_count()) {
				mesh->set_face_texture_parameters(E.key, E.value);
			}
		}
	}
	mesh->changed();
	editor->update_overlays();
}

void MappingGizmoPlugin::commit_subgizmos(const EditorNode3DGizmo *p_gizmo, const Vector<int> &p_ids, const Vector<Transform3D> &p_restore, bool p_cancel) {
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(p_gizmo->get_node_3d());
	MappingEditorPlugin::DragState &drag = editor->drag;
	if (!node || node->get_polygon_mesh().is_null() || !drag.active || drag.node != node->get_instance_id()) {
		drag = MappingEditorPlugin::DragState();
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Array before = drag.before;
	bool extruded = drag.extruded;
	drag = MappingEditorPlugin::DragState();
	if (p_cancel) {
		MappingEditorPlugin::restore_state(mesh, before);
		node->update_gizmos();
		editor->update_overlays();
		return;
	}
	editor->commit_mesh_change(node, before, extruded ? TTR("Extrude Mapping Faces") : TTR("Transform Mapping Elements"));
}
