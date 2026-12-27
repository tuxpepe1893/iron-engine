// Hammer-style mapping editor: UI, selection, picking, undo and viewport drawing.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (MeshTool.cs, MeshTool.Toolbar.cs, SelectionTool.cs, VertexTool.UI.cs, EdgeTool.UI.cs,
// FaceTool.UI.cs, FaceTool.UI.Texture.cs, ObjectSelection.UI.cs) and
// game/addons/tools/Code/Scene/SceneView/SceneViewWidget.cs (viewport layouts).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "mapping_editor_plugin.h"

#include "core/input/input.h"
#include "core/io/resource_loader.h"
#include "core/math/geometry_2d.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "editor/docks/filesystem_dock.h"
#include "editor/editor_data.h"
#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/file_system/editor_file_system.h"
#include "editor/gui/editor_file_dialog.h"
#include "editor/inspector/editor_resource_picker.h"
#include "editor/scene/3d/mapping/mapping_texture_tools.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_viewport.h"
#include "editor/settings/editor_settings.h"
#include "editor/themes/editor_scale.h"
#include "scene/3d/camera_3d.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/gui/box_container.h"
#include "scene/gui/button.h"
#include "scene/gui/check_box.h"
#include "scene/gui/color_picker.h"
#include "scene/gui/grid_container.h"
#include "scene/gui/label.h"
#include "scene/gui/line_edit.h"
#include "scene/gui/option_button.h"
#include "scene/gui/scroll_container.h"
#include "scene/gui/separator.h"
#include "scene/gui/spin_box.h"
#include "scene/resources/material.h"

MappingEditorPlugin *MappingEditorPlugin::singleton = nullptr;

// Overlay colors stand for edit data (selection, wireframe, brush), like gizmo colors,
// so they stay fixed instead of following the editor theme.
static const Color COLOR_WIRE = Color(0.45, 0.75, 1.0, 0.55);
static const Color COLOR_SELECTED = Color(1.0, 0.62, 0.12);
static const Color COLOR_FACE_FILL = Color(1.0, 0.55, 0.1, 0.22);
static const Color COLOR_HOVER = Color(1.0, 1.0, 0.4, 0.8);
static const Color COLOR_VERTEX = Color(0.75, 0.9, 1.0);

// ---------------------------------------------------------------------------
// Targets and selection

bool MappingEditorPlugin::is_mapping_enabled() const {
	return toggle && toggle->is_pressed();
}

PolygonMeshInstance3D *MappingEditorPlugin::get_edited() const {
	Node3DEditor *n3d = Node3DEditor::get_singleton();
	if (!n3d) {
		return nullptr;
	}
	return Object::cast_to<PolygonMeshInstance3D>(n3d->get_single_selected_node());
}

Vector<PolygonMeshInstance3D *> MappingEditorPlugin::get_selected_meshes() const {
	Vector<PolygonMeshInstance3D *> r;
	for (Node *n : EditorNode::get_singleton()->get_editor_selection()->get_top_selected_node_list()) {
		PolygonMeshInstance3D *m = Object::cast_to<PolygonMeshInstance3D>(n);
		if (m && m->get_polygon_mesh().is_valid()) {
			r.push_back(m);
		}
	}
	return r;
}

MeshInstance3D *MappingEditorPlugin::get_convertible() const {
	List<Node *> nodes = EditorNode::get_singleton()->get_editor_selection()->get_top_selected_node_list();
	if (nodes.size() != 1) {
		return nullptr;
	}
	MeshInstance3D *mi = Object::cast_to<MeshInstance3D>(nodes.front()->get());
	if (!mi || Object::cast_to<PolygonMeshInstance3D>(mi) || mi->get_mesh().is_null()) {
		return nullptr;
	}
	return mi;
}

Ref<EditorNode3DGizmo> MappingEditorPlugin::get_gizmo(PolygonMeshInstance3D *p_node) const {
	if (!p_node) {
		return Ref<EditorNode3DGizmo>();
	}
	for (const Ref<Node3DGizmo> &g : p_node->get_gizmos()) {
		Ref<EditorNode3DGizmo> eg = g;
		if (eg.is_valid() && eg->get_plugin() == gizmo_plugin.ptr()) {
			return eg;
		}
	}
	return Ref<EditorNode3DGizmo>();
}

Vector<int> MappingEditorPlugin::get_selection_ids() const {
	Ref<EditorNode3DGizmo> g = get_gizmo(get_edited());
	if (g.is_null()) {
		return Vector<int>();
	}
	Vector<int> ids = g->get_subgizmo_selection();
	ids.sort();
	return ids;
}

Vector<int> MappingEditorPlugin::get_ordered_selection_ids() const {
	Ref<EditorNode3DGizmo> g = get_gizmo(get_edited());
	return g.is_valid() ? g->get_subgizmo_selection() : Vector<int>();
}

Vector<int> MappingEditorPlugin::drop_hidden_ids(const PolygonMeshInstance3D *p_node, const Vector<int> &p_ids) const {
	int kind = element_kind(tool);
	if (!p_node || kind < 0) {
		return p_ids;
	}
	return MappingSelection::remove_hidden(p_node->get_polygon_mesh(), MappingSelection::ElementKind(kind), p_ids, get_hidden_faces(p_node));
}

void MappingEditorPlugin::set_selection_ids(PolygonMeshInstance3D *p_node, const Vector<int> &p_ids) {
	Ref<EditorNode3DGizmo> g = get_gizmo(p_node);
	if (!p_node || g.is_null()) {
		return;
	}
	EditorSelection *es = EditorNode::get_singleton()->get_editor_selection();
	Node3DEditorSelectedItem *se = es->get_node_editor_data<Node3DEditorSelectedItem>(p_node);
	if (!se) {
		return;
	}
	se->subgizmos.clear();
	for (int id : p_ids) {
		se->subgizmos.insert(id, g->get_subgizmo_transform(id));
	}
	se->gizmo = p_ids.is_empty() ? Ref<EditorNode3DGizmo>() : g;
	p_node->update_gizmos();
	Node3DEditor::get_singleton()->update_transform_gizmo();
	update_status();
	update_texture_fields();
	update_overlays();
}

Vector<int> MappingEditorPlugin::get_selected_vertices() const {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		return Vector<int>();
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector<int> ids = get_selection_ids();
	switch (tool) {
		case TOOL_VERTEX:
			return ids;
		case TOOL_EDGE: {
			return mesh->edges_to_vertices(get_selected_edges());
		}
		case TOOL_FACE:
		case TOOL_TEXTURE:
			return mesh->faces_to_vertices(ids);
		default: {
			Vector<int> all;
			for (int i = 0; i < mesh->get_vertex_count(); i++) {
				all.push_back(i);
			}
			return all;
		}
	}
}

Vector<Vector2i> MappingEditorPlugin::get_selected_edges() const {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		return Vector<Vector2i>();
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector<int> ids = get_selection_ids();
	if (tool == TOOL_EDGE) {
		Vector<Vector2i> edges = mesh->get_edges();
		Vector<Vector2i> r;
		for (int id : ids) {
			if (id >= 0 && id < edges.size()) {
				r.push_back(edges[id]);
			}
		}
		return r;
	}
	if (tool == TOOL_VERTEX) {
		return mesh->vertices_to_edges(ids, true);
	}
	if (tool == TOOL_FACE || tool == TOOL_TEXTURE) {
		return mesh->faces_to_edges(ids);
	}
	return Vector<Vector2i>();
}

Vector<int> MappingEditorPlugin::get_selected_faces() const {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		return Vector<int>();
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector<int> ids = get_selection_ids();
	switch (tool) {
		case TOOL_FACE:
		case TOOL_TEXTURE:
			return ids;
		case TOOL_VERTEX:
			return mesh->vertices_to_faces(ids, true);
		case TOOL_EDGE:
			return mesh->edges_to_faces(get_selected_edges(), true);
		default: {
			Vector<int> all;
			for (int i = 0; i < mesh->get_face_count(); i++) {
				all.push_back(i);
			}
			return all;
		}
	}
}

void MappingEditorPlugin::select_vertices(const Vector<int> &p_vertices) {
	PolygonMeshInstance3D *node = get_edited();
	set_selection_ids(node, MappingSelection::remove_hidden(node ? node->get_polygon_mesh() : Ref<PolygonMesh>(), MappingSelection::ELEMENT_VERTICES, p_vertices, get_hidden_faces(node)));
}

void MappingEditorPlugin::select_edges(const Vector<Vector2i> &p_edges) {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		return;
	}
	Vector<Vector2i> all = node->get_polygon_mesh()->get_edges();
	Vector<int> ids;
	for (const Vector2i &e : p_edges) {
		int i = all.bsearch(PolygonMesh::make_edge(e.x, e.y), true);
		if (i >= 0 && i < all.size() && all[i] == PolygonMesh::make_edge(e.x, e.y)) {
			ids.push_back(i);
		}
	}
	set_selection_ids(node, MappingSelection::remove_hidden(node->get_polygon_mesh(), MappingSelection::ELEMENT_EDGES, ids, get_hidden_faces(node)));
}

void MappingEditorPlugin::select_faces(const Vector<int> &p_faces) {
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> visible;
	for (int f : p_faces) {
		if (!is_face_hidden(node, f)) {
			visible.push_back(f);
		}
	}
	set_selection_ids(node, visible);
}

const HashSet<int> *MappingEditorPlugin::get_hidden_faces(const PolygonMeshInstance3D *p_node) const {
	return p_node ? hidden_faces.getptr(p_node->get_instance_id()) : nullptr;
}

int MappingEditorPlugin::element_kind(Tool p_tool) {
	switch (p_tool) {
		case TOOL_VERTEX:
			return MappingSelection::ELEMENT_VERTICES;
		case TOOL_EDGE:
			return MappingSelection::ELEMENT_EDGES;
		case TOOL_FACE:
		case TOOL_TEXTURE:
			return MappingSelection::ELEMENT_FACES;
		default:
			return -1;
	}
}

int MappingEditorPlugin::get_element_count(const Ref<PolygonMesh> &p_mesh, Tool p_tool) const {
	if (p_mesh.is_null()) {
		return 0;
	}
	switch (element_kind(p_tool)) {
		case MappingSelection::ELEMENT_VERTICES:
			return p_mesh->get_vertex_count();
		case MappingSelection::ELEMENT_EDGES:
			return p_mesh->get_edges().size();
		case MappingSelection::ELEMENT_FACES:
			return p_mesh->get_face_count();
		default:
			return 0;
	}
}

// s&box SelectionTool.SaveCurrentSelection: remembered per element type, so the vertex, edge and
// face tools each get their own selection back.
void MappingEditorPlugin::store_previous_selection(PolygonMeshInstance3D *p_node, Tool p_tool) {
	int kind = element_kind(p_tool);
	if (!p_node || kind < 0 || p_node->get_polygon_mesh().is_null()) {
		return;
	}
	Ref<EditorNode3DGizmo> g = get_gizmo(p_node);
	Vector<int> ids = g.is_valid() ? g->get_subgizmo_selection() : Vector<int>();
	if (ids.is_empty()) {
		previous_selections[kind].erase(p_node->get_instance_id());
		return;
	}
	StoredSelection stored;
	stored.element_count = get_element_count(p_node->get_polygon_mesh(), p_tool);
	stored.ids = ids;
	previous_selections[kind][p_node->get_instance_id()] = stored;
}

// s&box SelectionTool.RestorePreviousSelection. Ids are reused only while the mesh still has the
// same number of elements of that type; after topology edits they could name other elements.
bool MappingEditorPlugin::restore_previous_selection(PolygonMeshInstance3D *p_node, Tool p_tool) {
	int kind = element_kind(p_tool);
	if (!p_node || kind < 0 || p_node->get_polygon_mesh().is_null()) {
		return false;
	}
	const StoredSelection *stored = previous_selections[kind].getptr(p_node->get_instance_id());
	if (!stored || stored->element_count != get_element_count(p_node->get_polygon_mesh(), p_tool)) {
		return false;
	}
	Vector<int> ids;
	for (int id : stored->ids) {
		if (id < stored->element_count && !(kind == MappingSelection::ELEMENT_FACES && is_face_hidden(p_node, id))) {
			ids.push_back(id);
		}
	}
	set_selection_ids(p_node, ids);
	return !ids.is_empty();
}

// ---------------------------------------------------------------------------
// Selection undo. Godot does not record subgizmo selection in the undo history; s&box records each
// selection change in an "Update Selection" undo scope. Changes are detected once per frame and
// recorded without executing them again; they do not mark the scene unsaved.

void MappingEditorPlugin::sync_selection_record() {
	selection_record = SelectionRecord();
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		return;
	}
	selection_record.node = node->get_instance_id();
	selection_record.tool = tool;
	selection_record.mesh_version = node->get_polygon_mesh()->get_topology_version();
	Ref<EditorNode3DGizmo> g = get_gizmo(node);
	if (g.is_valid() && is_element_mode()) {
		selection_record.ids = g->get_subgizmo_selection();
	}
}

// The plugin's own moves (rotate about the pivot, Set Origin To Pivot, and their undo and redo) keep the pivot, which
// stays a valid world position. They call this after moving the nodes so poll_pivot_nodes does not see a foreign move.
void MappingEditorPlugin::_sync_pivot_nodes() {
	for (PolygonMeshInstance3D *node : get_selected_meshes()) {
		pivot_node_transforms[node->get_instance_id()] = node->get_global_transform();
	}
}

void MappingEditorPlugin::poll_pivot_nodes() {
	HashMap<ObjectID, Transform3D> now;
	bool moved = false;
	for (PolygonMeshInstance3D *node : get_selected_meshes()) {
		Transform3D xform = node->get_global_transform();
		const Transform3D *before = pivot_node_transforms.getptr(node->get_instance_id());
		moved = moved || (before && !before->is_equal_approx(xform));
		now[node->get_instance_id()] = xform;
	}
	pivot_node_transforms = now;
	if (moved) {
		reset_pivot();
	}
}

void MappingEditorPlugin::poll_selection_record() {
	if (!is_mapping_enabled() || drag.active || brushing || lasso.active || selection_restoring) {
		return;
	}
	PolygonMeshInstance3D *node = get_edited();
	if (!node || !is_element_mode() || node->get_polygon_mesh().is_null()) {
		if (selection_record.node.is_valid()) {
			sync_selection_record();
		}
		return;
	}
	if (node->get_instance_id() != selection_record.node || tool != selection_record.tool || node->get_polygon_mesh()->get_topology_version() != selection_record.mesh_version) {
		// Another node, another tool or a mesh edit: the ids before and after are not comparable.
		if (node->get_instance_id() != selection_record.node || tool != selection_record.tool) {
			reset_pivot();
		}
		sync_selection_record();
		return;
	}
	Ref<EditorNode3DGizmo> g = get_gizmo(node);
	Vector<int> ids = g.is_valid() ? g->get_subgizmo_selection() : Vector<int>();
	Vector<int> a = ids;
	Vector<int> b = selection_record.ids;
	a.sort();
	b.sort();
	if (a == b) {
		return;
	}
	reset_pivot();
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Select Mapping Elements"), UndoRedo::MERGE_DISABLE, node, false, false);
	ur->add_do_method(this, "_set_element_selection", node, int(tool), ids);
	ur->add_undo_method(this, "_set_element_selection", node, int(tool), selection_record.ids);
	selection_record.ids = ids;
	ur->commit_action(false);
}

void MappingEditorPlugin::_set_element_selection(Object *p_node, int p_tool, const Vector<int> &p_ids) {
	PolygonMeshInstance3D *node = Object::cast_to<PolygonMeshInstance3D>(p_node);
	if (!node || node->get_polygon_mesh().is_null() || element_kind(Tool(p_tool)) < 0 || node != get_edited()) {
		return;
	}
	selection_restoring = true;
	if (tool != Tool(p_tool) && is_mapping_enabled()) {
		set_tool(Tool(p_tool));
	}
	int count = get_element_count(node->get_polygon_mesh(), Tool(p_tool));
	Vector<int> ids;
	for (int id : p_ids) {
		if (id >= 0 && id < count) {
			ids.push_back(id);
		}
	}
	Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
	set_selection_ids(node, ids);
	reset_pivot();
	selection_restoring = false;
	sync_selection_record();
}

bool MappingEditorPlugin::is_face_hidden(const PolygonMeshInstance3D *p_node, int p_face) const {
	if (!p_node) {
		return false;
	}
	const HashSet<int> *h = hidden_faces.getptr(p_node->get_instance_id());
	return h && h->has(p_face);
}

void MappingEditorPlugin::update_hidden_faces(PolygonMeshInstance3D *p_node) {
	if (!p_node) {
		return;
	}
	const HashSet<int> *h = hidden_faces.getptr(p_node->get_instance_id());
	PackedInt32Array faces;
	if (h) {
		for (int f : *h) {
			faces.push_back(f);
		}
	}
	p_node->set_editor_hidden_faces(faces);
}

// ---------------------------------------------------------------------------
// Undo helpers. A mesh state is [materials, data]; restoring sets both.

Array MappingEditorPlugin::mesh_state(const Ref<PolygonMesh> &p_mesh) {
	Array state;
	TypedArray<Material> mats;
	for (const Ref<Material> &m : p_mesh->get_material_list()) {
		mats.push_back(m);
	}
	state.push_back(mats);
	state.push_back(p_mesh->get_data());
	return state;
}

void MappingEditorPlugin::restore_state(const Ref<PolygonMesh> &p_mesh, const Array &p_state) {
	ERR_FAIL_COND(p_state.size() != 2);
	Vector<Ref<Material>> mats;
	Array arr = p_state[0];
	for (int i = 0; i < arr.size(); i++) {
		mats.push_back(arr[i]);
	}
	p_mesh->set_materials(mats);
	p_mesh->set_data(p_state[1]);
}

void MappingEditorPlugin::commit_mesh_change(PolygonMeshInstance3D *p_node, const Array &p_before, const String &p_name, const Pivot *p_pivot_before) {
	ERR_FAIL_NULL(p_node);
	Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
	ERR_FAIL_COND(mesh.is_null());
	Array after = mesh_state(mesh);
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(p_name, UndoRedo::MERGE_DISABLE, p_node);
	ur->add_do_method(mesh.ptr(), "set_materials", after[0]);
	ur->add_do_method(mesh.ptr(), "set_data", after[1]);
	ur->add_undo_method(mesh.ptr(), "set_materials", p_before[0]);
	ur->add_undo_method(mesh.ptr(), "set_data", p_before[1]);
	if (p_pivot_before) {
		// An installed pivot that moved with the elements undoes with them.
		ur->add_do_method(this, "_set_pivot", pivot.installed, pivot.position, pivot.index);
		ur->add_undo_method(this, "_set_pivot", p_pivot_before->installed, p_pivot_before->position, p_pivot_before->index);
		Node3DEditor::get_singleton()->update_transform_gizmo();
	}
	// The change is already applied; record it without executing it again.
	ur->commit_action(false);
	p_node->update_gizmos();
	update_status();
	update_overlays();
}

void MappingEditorPlugin::commit_mesh_changes(const Vector<PolygonMeshInstance3D *> &p_nodes, const Vector<Array> &p_before, const String &p_name) {
	ERR_FAIL_COND(p_nodes.size() != p_before.size());
	if (p_nodes.is_empty()) {
		return;
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(p_name, UndoRedo::MERGE_DISABLE, p_nodes[0]);
	for (int i = 0; i < p_nodes.size(); i++) {
		Ref<PolygonMesh> mesh = p_nodes[i]->get_polygon_mesh();
		Array after = mesh_state(mesh);
		ur->add_do_method(mesh.ptr(), "set_materials", after[0]);
		ur->add_do_method(mesh.ptr(), "set_data", after[1]);
		ur->add_undo_method(mesh.ptr(), "set_materials", p_before[i][0]);
		ur->add_undo_method(mesh.ptr(), "set_data", p_before[i][1]);
	}
	ur->commit_action(false);
	for (PolygonMeshInstance3D *n : p_nodes) {
		n->update_gizmos();
	}
	update_status();
	update_overlays();
}

// ---------------------------------------------------------------------------
// Picking

int MappingEditorPlugin::pick_face(PolygonMeshInstance3D *p_node, Camera3D *p_camera, const Vector2 &p_pos, Vector3 *r_hit, bool p_skip_hidden) const {
	if (!p_node || p_node->get_polygon_mesh().is_null()) {
		return -1;
	}
	Transform3D t = p_node->get_global_transform();
	if (Math::is_zero_approx(t.basis.determinant())) {
		return -1;
	}
	Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
	Transform3D inv = t.affine_inverse();
	Vector3 origin = inv.xform(p_camera->project_ray_origin(p_pos));
	Vector3 dir = inv.basis.xform(p_camera->project_ray_normal(p_pos)).normalized();
	const HashSet<int> *hidden = p_skip_hidden ? hidden_faces.getptr(p_node->get_instance_id()) : nullptr;
	return mesh->intersect_ray(origin, dir, r_hit, hidden, !is_backface_selection());
}

// Whether the faces are all turned away from the camera, so the element they belong to is only seen
// from behind (s&box EditorPreferences.BackfaceSelection off).
bool MappingEditorPlugin::is_backfacing(const PolygonMeshInstance3D *p_node, const Camera3D *p_camera, const Vector<int> &p_faces) const {
	if (is_backface_selection() || p_faces.is_empty()) {
		return false;
	}
	Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
	Transform3D t = p_node->get_global_transform();
	Basis normal_basis = t.basis.inverse().transposed();
	bool ortho = p_camera->get_projection() == Camera3D::PROJECTION_ORTHOGONAL;
	for (int f : p_faces) {
		Vector3 view = ortho ? -p_camera->get_global_transform().basis.get_column(2) : t.xform(mesh->get_face_center(f)) - p_camera->get_global_transform().origin;
		if (normal_basis.xform(mesh->get_face_normal(f)).dot(view) < 0) {
			return false;
		}
	}
	return true;
}

int MappingEditorPlugin::pick_vertex(PolygonMeshInstance3D *p_node, Camera3D *p_camera, const Vector2 &p_pos) const {
	if (!p_node || p_node->get_polygon_mesh().is_null()) {
		return -1;
	}
	Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
	Transform3D t = p_node->get_global_transform();
	real_t best = 10 * EDSCALE;
	real_t best_depth = 1e30;
	int found = -1;
	for (int v = 0; v < mesh->get_vertex_count(); v++) {
		Vector3 p = t.xform(mesh->vertices[v]);
		if (p_camera->is_position_behind(p)) {
			continue;
		}
		real_t d = p_camera->unproject_position(p).distance_to(p_pos);
		real_t depth = p_camera->get_global_transform().origin.distance_to(p);
		// Prefer the nearest vertex on screen, then the one closest to the camera.
		if ((d < best - 0.5 || (Math::abs(d - best) <= 0.5 && depth < best_depth)) && !is_backfacing(p_node, p_camera, mesh->get_vertex_faces(v))) {
			best = d;
			best_depth = depth;
			found = v;
		}
	}
	return found;
}

int MappingEditorPlugin::pick_edge(PolygonMeshInstance3D *p_node, Camera3D *p_camera, const Vector2 &p_pos) const {
	if (!p_node || p_node->get_polygon_mesh().is_null()) {
		return -1;
	}
	Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
	Transform3D t = p_node->get_global_transform();
	Vector<Vector2i> edges = mesh->get_edges();
	real_t best = 8 * EDSCALE;
	int found = -1;
	for (int i = 0; i < edges.size(); i++) {
		Vector3 a = t.xform(mesh->vertices[edges[i].x]);
		Vector3 b = t.xform(mesh->vertices[edges[i].y]);
		if (p_camera->is_position_behind(a) || p_camera->is_position_behind(b)) {
			continue;
		}
		Vector2 sa = p_camera->unproject_position(a);
		Vector2 sb = p_camera->unproject_position(b);
		Vector2 closest = Geometry2D::get_closest_point_to_segment(p_pos, sa, sb);
		real_t d = closest.distance_to(p_pos);
		if (d < best && !is_backfacing(p_node, p_camera, mesh->get_edge_faces(edges[i]))) {
			best = d;
			found = i;
		}
	}
	return found;
}

PolygonMeshInstance3D *MappingEditorPlugin::pick_mesh(Camera3D *p_camera, const Vector2 &p_pos, int *r_face, Vector3 *r_hit) const {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (!root) {
		return nullptr;
	}
	PolygonMeshInstance3D *best = nullptr;
	real_t best_distance = 1e30;
	Vector3 from = p_camera->project_ray_origin(p_pos);
	LocalVector<Node *> stack;
	stack.push_back(root);
	while (!stack.is_empty()) {
		Node *n = stack[stack.size() - 1];
		stack.remove_at(stack.size() - 1);
		for (int i = 0; i < n->get_child_count(); i++) {
			stack.push_back(n->get_child(i));
		}
		PolygonMeshInstance3D *m = Object::cast_to<PolygonMeshInstance3D>(n);
		if (!m || !m->is_visible_in_tree()) {
			continue;
		}
		Vector3 hit;
		int f = pick_face(m, p_camera, p_pos, &hit);
		if (f < 0) {
			continue;
		}
		real_t d = from.distance_to(m->get_global_transform().xform(hit));
		if (d < best_distance) {
			best_distance = d;
			best = m;
			if (r_face) {
				*r_face = f;
			}
			if (r_hit) {
				*r_hit = hit;
			}
		}
	}
	return best;
}

// ---------------------------------------------------------------------------
// Grid ([ and ] halve or double it, s&box 0.125..128 inches; here 1/64 m..32 m).

real_t MappingEditorPlugin::get_grid_step() const {
	if (!Node3DEditor::get_singleton()) {
		return 0.25;
	}
	real_t step = Node3DEditor::get_singleton()->get_translate_snap();
	return step > CMP_EPSILON ? step : 0.25;
}

void MappingEditorPlugin::set_grid_step(real_t p_step) {
	Dictionary d;
	d["translate_snap"] = CLAMP(p_step, 1.0 / 64.0, 32.0);
	Node3DEditor::get_singleton()->set_state(d);
	update_status();
	update_overlays();
}

bool MappingEditorPlugin::is_snap_active() const {
	return Node3DEditor::get_singleton() && Node3DEditor::get_singleton()->is_snap_enabled();
}

Vector3 MappingEditorPlugin::snap(const Vector3 &p_point) const {
	if (!is_snap_active()) {
		return p_point;
	}
	real_t s = get_grid_step();
	return p_point.snapped(Vector3(s, s, s));
}

// ---------------------------------------------------------------------------
// Layout

Dictionary MappingEditorPlugin::make_hammer_layout_state(const Dictionary &p_current) {
	Dictionary d;
	d["viewport_mode"] = 4;
	Array current = p_current.get("viewports", Array());
	Array vps;
	// Hammer: camera (top left), top (top right), front (bottom left), side (bottom right).
	struct View {
		bool ortho;
		real_t x_rot;
		real_t y_rot;
		int view_type;
	};
	const View views[4] = {
		{ false, Math::PI / 6.0, Math::PI / 4.0, 0 }, // Perspective.
		{ true, Math::PI / 2.0, 0, 1 }, // Top, View3DController::VIEW_TYPE_TOP.
		{ true, 0, 0, 5 }, // Front, VIEW_TYPE_FRONT.
		{ true, 0, Math::PI / 2.0, 3 }, // Left side, VIEW_TYPE_LEFT.
	};
	for (int i = 0; i < 4; i++) {
		Dictionary vp = i < current.size() ? Dictionary(current[i]) : Dictionary();
		Dictionary nvp;
		nvp["orthogonal"] = views[i].ortho;
		nvp["x_rotation"] = views[i].x_rot;
		nvp["y_rotation"] = views[i].y_rot;
		nvp["view_type"] = views[i].view_type;
		nvp["auto_orthogonal"] = false;
		if (vp.has("position")) {
			nvp["position"] = vp["position"];
		}
		if (vp.has("distance")) {
			nvp["distance"] = vp["distance"];
		}
		vps.push_back(nvp);
	}
	d["viewports"] = vps;
	d["show_grid"] = true;
	return d;
}

void MappingEditorPlugin::apply_hammer_layout() {
	Node3DEditor *n3d = Node3DEditor::get_singleton();
	n3d->set_state(make_hammer_layout_state(n3d->get_state()));
}

// ---------------------------------------------------------------------------
// Placement

Transform3D MappingEditorPlugin::primitive_placement(const Transform3D &p_camera, const Transform3D &p_root, bool p_snap, real_t p_step) {
	Transform3D placement;
	placement.origin = p_camera.origin - p_camera.basis.get_column(2).normalized() * 4.0;
	if (p_snap && p_step > CMP_EPSILON) {
		placement.origin = placement.origin.snapped(Vector3(p_step, p_step, p_step));
	}
	return p_root.affine_inverse() * placement;
}

PolygonMeshInstance3D *MappingEditorPlugin::add_mesh_node(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const String &p_name) {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (!root) {
		status->set_text(TTR("Create a 3D scene first."));
		return nullptr;
	}
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	node->set_name(p_name);
	node->set_polygon_mesh(p_mesh);
	Transform3D local = p_transform;
	if (Node3D *root_3d = Object::cast_to<Node3D>(root)) {
		local = root_3d->get_global_transform().affine_inverse() * p_transform;
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Create Mapping Mesh"), UndoRedo::MERGE_DISABLE, root);
	ur->add_do_method(root, "add_child", node, true);
	ur->add_do_method(node, "set_transform", local);
	ur->add_do_method(node, "set_owner", root);
	ur->add_do_reference(node);
	ur->add_undo_method(root, "remove_child", node);
	ur->commit_action();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	selection->add_node(node);
	return node;
}

// ---------------------------------------------------------------------------
// UI

void MappingEditorPlugin::toggled(bool p_enabled) {
	scroll->set_visible(p_enabled);
	layout_button->set_visible(p_enabled);
	set_process(p_enabled);
	if (!p_enabled) {
		cancel_modal();
		finish_brush(true);
		tool_drag.active = false;
		clip_ready = false;
		pending_block.active = false;
		set_tool(TOOL_OBJECT);
	}
	selection_changed();
	update_overlays();
}

void MappingEditorPlugin::_tool_pressed(int p_tool) {
	set_tool(Tool(p_tool));
}

void MappingEditorPlugin::set_tool(Tool p_tool) {
	if (p_tool == tool && !updating_ui) {
		// Re-pressing keeps the tool.
	}
	Tool old = tool;
	if (old != p_tool && p_tool != TOOL_OBJECT) {
		// The Object tool keeps the pivot, so Set Origin To Pivot can use one placed in an element tool.
		reset_pivot();
	}
	// Convert the selection between element modes (s&box SelectionTool.ConvertSelection).
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces, vertices;
	Vector<Vector2i> edges;
	bool had_selection = node && !get_selection_ids().is_empty();
	if (had_selection) {
		faces = get_selected_faces();
		vertices = get_selected_vertices();
		edges = get_selected_edges();
	}
	if (old != p_tool) {
		cancel_modal();
	}
	finish_brush(false);
	if (pending_block.active && old != p_tool) {
		// Leaving the block tool builds the box waiting for adjustment, like s&box.
		confirm_pending_block();
	}
	adjusting = ADJUST_NONE;
	tool_drag.active = false;
	clip_ready = false;
	lasso.active = false;
	if (old != p_tool) {
		store_previous_selection(node, old);
	}
	if (had_selection && (p_tool == TOOL_PAINT || p_tool == TOOL_DISPLACE) && (old == TOOL_VERTEX || old == TOOL_EDGE || old == TOOL_FACE || old == TOOL_TEXTURE)) {
		// The element selection becomes the brush limit (s&box paints the selected faces,
		// edges or vertices); the element tools' selection does not survive the switch.
		limit_node = node->get_instance_id();
		limit_faces = old == TOOL_VERTEX ? node->get_polygon_mesh()->vertices_to_faces(vertices, false) : (old == TOOL_EDGE ? node->get_polygon_mesh()->edges_to_faces(edges, false) : faces);
		limit_edges = edges;
		limit_vertices = vertices;
	}
	tool = p_tool;
	updating_ui = true;
	for (int i = 0; i < TOOL_MAX; i++) {
		if (tool_buttons[i]) {
			tool_buttons[i]->set_pressed(i == tool);
		}
		if (sections[i]) {
			sections[i]->set_visible(i == tool);
		}
	}
	selection_section->set_visible(is_element_mode());
	updating_ui = false;
	update_modal_ui();
	if (node) {
		Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
		// Moving between element tools converts the selection; arriving from another tool (or with
		// nothing selected) brings back what this element type had selected before.
		bool converted = false;
		if (had_selection && old != tool && element_kind(old) >= 0) {
			converted = true;
			if (tool == TOOL_VERTEX) {
				select_vertices(vertices);
			} else if (tool == TOOL_EDGE) {
				select_edges(edges);
			} else if (tool == TOOL_FACE || tool == TOOL_TEXTURE) {
				select_faces(faces);
			} else {
				converted = false;
			}
		}
		if (!converted && old != tool && !selection_restoring) {
			restore_previous_selection(node, tool);
		}
		node->update_gizmos();
	}
	sync_selection_record();
	update_status();
	update_texture_fields();
	update_overlays();
}

void MappingEditorPlugin::selection_changed() {
	if (!is_mapping_enabled()) {
		return;
	}
	reset_pivot();
	PolygonMeshInstance3D *node = get_edited();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	if (modal.is_editing_mesh() && node && node->get_instance_id() != modal_node) {
		cancel_modal();
	}
	if (node) {
		last_edited = node->get_instance_id();
		update_hidden_faces(node);
		sync_selection_record();
	} else if (is_element_mode() && selection->get_selection().is_empty()) {
		// Clicking empty space while editing elements deselects the node in the 3D editor;
		// keep editing it, like s&box keeps the mesh while in an element mode.
		PolygonMeshInstance3D *previous = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(last_edited));
		if (previous && previous->is_inside_tree()) {
			callable_mp(selection, &EditorSelection::add_node).call_deferred(previous);
		}
	}
	update_status();
	update_texture_fields();
	update_overlays();
}

void MappingEditorPlugin::history_changed() {
	// Undo and redo replace geometry; element ids may no longer exist.
	if (drag.active || brushing) {
		return;
	}
	if (modal.is_editing_mesh()) {
		// Put the original back unless the history change replaced the previewed mesh itself.
		PolygonMeshInstance3D *modal_mesh = Object::cast_to<PolygonMeshInstance3D>(ObjectDB::get_instance(modal_node));
		bool untouched = modal_mesh && modal_mesh->get_polygon_mesh().is_valid() && modal_mesh->get_polygon_mesh()->get_topology_version() == modal_preview_version;
		if (!untouched || modal.get_mode() == MappingModalTool::MODE_EDGE_CUT) {
			modal_before = Array();
		}
		cancel_modal();
	}
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector<int> ids = get_selection_ids();
	int limit = tool == TOOL_VERTEX ? mesh->get_vertex_count() : tool == TOOL_EDGE ? mesh->get_edges().size()
																				   : mesh->get_face_count();
	for (int id : ids) {
		if (id >= limit) {
			Node3DEditor::get_singleton()->clear_subgizmo_selection(node);
			break;
		}
	}
	node->update_gizmos();
	update_status();
	update_overlays();
}

void MappingEditorPlugin::update_status() {
	if (!status) {
		return;
	}
	if (grid_label) {
		grid_label->set_text(vformat(TTR("Grid: %s m"), String::num(get_grid_step(), 4)));
	}
	PolygonMeshInstance3D *node = get_edited();
	String text;
	if (node && node->get_polygon_mesh().is_valid()) {
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		text = vformat(TTR("%s: %d vertices, %d edges, %d faces."), node->get_name(), mesh->get_vertex_count(), mesh->get_edges().size(), mesh->get_face_count());
		if (is_element_mode()) {
			text += "\n" + vformat(TTR("Selected: %d."), get_selection_ids().size());
		}
		if (mesh->has_lightmap_uv2() && !mesh->is_lightmap_uv2_current()) {
			text += "\n" + TTR("Lightmap UV2 is out of date: generate it again before baking lightmaps.");
		}
	} else if (get_convertible()) {
		text = TTR("Convert this MeshInstance3D to an editable PolygonMeshInstance3D to edit it.");
	} else if (get_selected_meshes().size() > 1) {
		text = vformat(TTR("%d mapping meshes selected."), get_selected_meshes().size());
	} else {
		text = TTR("Select a PolygonMeshInstance3D, or draw a block with the Block tool.");
	}
	status->set_text(text);
	update_brush_limit_label();
	update_pivot_fields();
	if (op_buttons.has(OP_OBJECT_CONVERT)) {
		op_buttons[OP_OBJECT_CONVERT]->set_disabled(!get_convertible());
	}
}

void MappingEditorPlugin::update_texture_fields() {
	if (!tex_scale_u || tool != TOOL_TEXTURE) {
		return;
	}
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces = get_selected_faces();
	if (!node || node->get_polygon_mesh().is_null() || faces.is_empty()) {
		return;
	}
	PolygonMesh::TextureParameters p = node->get_polygon_mesh()->get_face_texture_parameters(faces[0]);
	updating_ui = true;
	tex_scale_u->set_value(p.scale.x);
	tex_scale_v->set_value(p.scale.y);
	tex_offset_u->set_value(p.offset.x);
	tex_offset_v->set_value(p.offset.y);
	// Rotation of the U axis around the face normal, relative to grid alignment.
	updating_ui = false;
}

// ---------------------------------------------------------------------------
// Saved options

void MappingEditorPlugin::persist_option(CheckBox *p_check, const String &p_key) {
	saved_options[p_key] = p_check;
	p_check->connect(SceneStringName(toggled), callable_mp(this, &MappingEditorPlugin::_option_toggled).bind(p_key));
}

void MappingEditorPlugin::load_options() {
	EditorSettings *es = EditorSettings::get_singleton();
	if (!es) {
		return;
	}
	for (const KeyValue<String, CheckBox *> &option : saved_options) {
		option.value->set_pressed_no_signal(es->get_project_metadata("mapping", option.key, option.value->is_pressed()));
	}
	update_overlays();
}

void MappingEditorPlugin::_option_toggled(bool p_pressed, const String &p_key) {
	EditorSettings::get_singleton()->set_project_metadata("mapping", p_key, p_pressed);
}

// ---------------------------------------------------------------------------
// Texture tool extras

bool MappingEditorPlugin::is_select_through() const {
	return !select_through || select_through->is_pressed();
}

bool MappingEditorPlugin::is_lasso_partial() const {
	return !lasso_partial || lasso_partial->is_pressed();
}

bool MappingEditorPlugin::is_backface_selection() const {
	return !backface_selection || backface_selection->is_pressed();
}

Ref<Material> MappingEditorPlugin::get_active_material() const {
	return active_material ? Ref<Material>(active_material->get_edited_resource()) : Ref<Material>();
}

void MappingEditorPlugin::set_active_material(const Ref<Material> &p_material) {
	if (active_material) {
		active_material->set_edited_resource(p_material);
	}
}

// Hammer and s&box make the material selected in the asset browser the active one.
void MappingEditorPlugin::filesystem_selection_changed() {
	if (!is_mapping_enabled() || !FileSystemDock::get_singleton() || !EditorFileSystem::get_singleton()) {
		return;
	}
	Vector<String> paths = FileSystemDock::get_singleton()->get_selected_paths();
	if (paths.size() != 1 || paths[0].ends_with("/")) {
		return;
	}
	String type = EditorFileSystem::get_singleton()->get_file_type(paths[0]);
	if (type.is_empty() || !ClassDB::is_parent_class(type, "Material")) {
		return;
	}
	Ref<Material> material = ResourceLoader::load(paths[0]);
	if (material.is_valid() && material != get_active_material()) {
		set_active_material(material);
		status->set_text(vformat(TTR("Active material: %s."), paths[0].get_file()));
	}
}

Vector<Rect2> MappingEditorPlugin::get_hotspot_rects(const Ref<Material> &p_material) const {
	Vector<Rect2> rects = PolygonMesh::get_material_hotspot_rects(p_material);
	if (rects.is_empty()) {
		rects = PolygonMesh::make_hotspot_grid(int(hotspot_columns->get_value()), int(hotspot_rows->get_value()));
	}
	return rects;
}

Ref<Material> MappingEditorPlugin::get_fast_texture_material() const {
	Ref<Material> material = get_active_material();
	if (material.is_valid()) {
		return material;
	}
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces = get_selected_faces();
	if (node && node->get_polygon_mesh().is_valid() && !faces.is_empty()) {
		return node->get_polygon_mesh()->get_face_material(faces[0]);
	}
	return Ref<Material>();
}

void MappingEditorPlugin::open_fast_texture() {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null() || (tool != TOOL_FACE && tool != TOOL_TEXTURE) || get_selected_faces().is_empty()) {
		status->set_text(TTR("Select faces with the Face or Texture tool first."));
		return;
	}
	fast_texture->open(this);
}

// Planar mapping projects from the 3D view the mouse was last over: U to the right, V down.
bool MappingEditorPlugin::get_planar_axes(PolygonMeshInstance3D *p_node, Vector3 &r_u, Vector3 &r_v) const {
	Camera3D *camera = Object::cast_to<Camera3D>(ObjectDB::get_instance(mouse_camera));
	if (!camera && Node3DEditor::get_singleton()) {
		camera = Node3DEditor::get_singleton()->get_editor_viewport(0)->get_camera_3d();
	}
	if (!camera || !p_node) {
		return false;
	}
	Basis to_local = p_node->get_global_transform().basis.inverse();
	Basis cam = camera->get_global_transform().basis;
	r_u = to_local.xform(cam.get_column(0)).normalized();
	r_v = to_local.xform(-cam.get_column(1)).normalized();
	return true;
}

Vector<Vector<Vector2>> MappingEditorPlugin::preview_fast_texture(const Rect2 &p_rect, PolygonMesh::FastTextureMapping p_mode, int p_flags, const Vector2 &p_repeat) const {
	Vector<Vector<Vector2>> r;
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces = get_selected_faces();
	if (!node || node->get_polygon_mesh().is_null() || faces.is_empty()) {
		return r;
	}
	Ref<PolygonMesh> preview = node->get_polygon_mesh()->duplicate_mesh();
	Ref<Material> material = get_active_material();
	if (material.is_valid()) {
		preview->set_face_material(faces, material);
	}
	Vector3 u(1, 0, 0), v(0, -1, 0);
	get_planar_axes(node, u, v);
	if (!preview->texture_map_to_rect(faces, p_rect, p_mode, p_flags, p_repeat, u, v)) {
		return r;
	}
	for (int f : faces) {
		r.push_back(preview->get_face_uvs(f));
	}
	return r;
}

void MappingEditorPlugin::apply_fast_texture(const Rect2 &p_rect, PolygonMesh::FastTextureMapping p_mode, int p_flags, const Vector2 &p_repeat) {
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces = get_selected_faces();
	if (!node || node->get_polygon_mesh().is_null() || faces.is_empty()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Array before = mesh_state(mesh);
	Ref<Material> material = get_active_material();
	if (material.is_valid()) {
		mesh->set_face_material(faces, material);
	}
	Vector3 u(1, 0, 0), v(0, -1, 0);
	get_planar_axes(node, u, v);
	if (!mesh->texture_map_to_rect(faces, p_rect, p_mode, p_flags, p_repeat, u, v)) {
		restore_state(mesh, before);
		status->set_text(TTR("The selected faces could not be mapped."));
		return;
	}
	commit_mesh_change(node, before, TTR("Fast Texture"));
	update_texture_fields();
}

Button *MappingEditorPlugin::add_op_button(VBoxContainer *p_section, Operation p_op, const String &p_text, const String &p_tooltip, const String &p_shortcut) {
	Button *b = memnew(Button);
	b->set_text(p_text);
	b->set_tooltip_text(p_tooltip);
	b->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	b->set_clip_text(true);
	if (!p_shortcut.is_empty()) {
		b->set_shortcut(ED_GET_SHORTCUT(p_shortcut));
		b->set_shortcut_in_tooltip(true);
		// Shortcuts are dispatched by forward_3d_gui_input while a viewport has focus.
		b->set_process_shortcut_input(false);
	}
	b->connect(SceneStringName(pressed), callable_mp(this, &MappingEditorPlugin::run_operation).bind(int(p_op)));
	p_section->add_child(b);
	op_buttons[p_op] = b;
	return b;
}

void MappingEditorPlugin::_update_theme() {
	toggle->set_button_icon(toggle->get_editor_theme_icon(SNAME("PolygonMeshInstance3D")));
	layout_button->set_button_icon(layout_button->get_editor_theme_icon(SNAME("MappingLayout")));
	static const char *icons[TOOL_MAX] = { "MappingObject", "MappingVertex", "MappingEdge", "MappingFace", "MappingBlock", "MappingClip", "MappingTexture", "MappingPaint", "MappingDisplace" };
	for (int i = 0; i < TOOL_MAX; i++) {
		if (tool_buttons[i]) {
			tool_buttons[i]->set_button_icon(tool_buttons[i]->get_editor_theme_icon(icons[i]));
		}
	}
}

void MappingEditorPlugin::clear() {
	finish_brush(true);
	tool_drag.active = false;
	clip_ready = false;
	lasso = Lasso();
	drag = DragState();
	pivot = Pivot();
	pivot_drag = PivotDrag();
	mode_drag = ModeDrag();
	hidden_faces.clear();
	for (HashMap<ObjectID, StoredSelection> &stored : previous_selections) {
		stored.clear();
	}
	selection_record = SelectionRecord();
}

void MappingEditorPlugin::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_POST_ENTER_TREE: {
			load_options();
			set_input_event_forwarding_always_enabled();
			set_force_draw_over_forwarding_enabled();
			Node3DEditor::get_singleton()->add_gizmo_plugin(gizmo_plugin);
			EditorNode::get_singleton()->get_editor_selection()->connect("selection_changed", callable_mp(this, &MappingEditorPlugin::selection_changed));
			EditorUndoRedoManager::get_singleton()->connect("history_changed", callable_mp(this, &MappingEditorPlugin::history_changed));
			if (FileSystemDock::get_singleton()) {
				FileSystemDock::get_singleton()->connect("selection_changed", callable_mp(this, &MappingEditorPlugin::filesystem_selection_changed));
			}
		} break;
		case NOTIFICATION_PROCESS: {
			if (is_mapping_enabled()) {
				poll_pivot_nodes();
			}
			poll_selection_record();
		} break;
		case NOTIFICATION_EXIT_TREE: {
			if (Node3DEditor::get_singleton()) {
				Node3DEditor::get_singleton()->remove_gizmo_plugin(gizmo_plugin);
			}
		} break;
	}
}

void MappingEditorPlugin::_bind_methods() {
	// Target of the selection undo steps.
	ClassDB::bind_method(D_METHOD("_set_element_selection", "node", "tool", "ids"), &MappingEditorPlugin::_set_element_selection);
	// Target of the pivot undo steps.
	ClassDB::bind_method(D_METHOD("_set_pivot", "installed", "position", "index"), &MappingEditorPlugin::_set_pivot);
	ClassDB::bind_method(D_METHOD("_sync_pivot_nodes"), &MappingEditorPlugin::_sync_pivot_nodes);
	ClassDB::bind_method(D_METHOD("_export_file_selected", "path"), &MappingEditorPlugin::_export_file_selected);
	ClassDB::bind_method(D_METHOD("_import_file_selected", "path"), &MappingEditorPlugin::_import_file_selected);
}

// ---------------------------------------------------------------------------
// Input

struct MappingShortcut {
	const char *path;
	const char *name;
	int op;
	uint32_t tools; // Bit mask of tools where the shortcut is active.
};

#define T(m_tool) (1u << MappingEditorPlugin::m_tool)
#define T_ELEMENTS (T(TOOL_VERTEX) | T(TOOL_EDGE) | T(TOOL_FACE) | T(TOOL_TEXTURE))
#define T_FACES (T(TOOL_FACE) | T(TOOL_TEXTURE))

// s&box default bindings (MeshTool and sub-tool [Shortcut] attributes). Keys Godot's 3D
// editor already uses for navigation (W/E/R/Q, F) keep their Godot meaning.
static const MappingShortcut mapping_shortcuts[] = {
	{ "mapping/select_all", TTRC("Select All Elements"), MappingEditorPlugin::OP_SELECT_ALL, T_ELEMENTS },
	{ "mapping/invert_selection", TTRC("Invert Selection"), MappingEditorPlugin::OP_SELECT_INVERT, T_ELEMENTS },
	{ "mapping/grow_selection", TTRC("Grow Selection"), MappingEditorPlugin::OP_SELECT_GROW, T_ELEMENTS },
	{ "mapping/shrink_selection", TTRC("Shrink Selection"), MappingEditorPlugin::OP_SELECT_SHRINK, T_ELEMENTS },
	{ "mapping/select_loop", TTRC("Select Loop"), MappingEditorPlugin::OP_SELECT_LOOP, T(TOOL_VERTEX) | T(TOOL_EDGE) | T_FACES },
	{ "mapping/select_ring", TTRC("Select Ring"), MappingEditorPlugin::OP_SELECT_RING, T(TOOL_EDGE) },
	{ "mapping/select_connected", TTRC("Select Connected"), MappingEditorPlugin::OP_SELECT_CONNECTED, T_ELEMENTS },
	{ "mapping/select_ribs", TTRC("Select Ribs"), MappingEditorPlugin::OP_SELECT_RIBS, T(TOOL_EDGE) },
	{ "mapping/select_path", TTRC("Select Shortest Path"), MappingEditorPlugin::OP_SELECT_PATH, T_ELEMENTS },
	{ "mapping/select_by_normal", TTRC("Select by Normal"), MappingEditorPlugin::OP_SELECT_BY_NORMAL, T_FACES },
	{ "mapping/hide", TTRC("Hide Selected Faces"), MappingEditorPlugin::OP_HIDE, T_FACES },
	{ "mapping/unhide_all", TTRC("Unhide All Faces"), MappingEditorPlugin::OP_UNHIDE_ALL, T_ELEMENTS },
	{ "mapping/vertex_merge", TTRC("Merge Vertices"), MappingEditorPlugin::OP_VERTEX_MERGE, T(TOOL_VERTEX) },
	{ "mapping/vertex_connect", TTRC("Connect Vertex Path"), MappingEditorPlugin::OP_VERTEX_CONNECT, T(TOOL_VERTEX) },
	{ "mapping/dissolve", TTRC("Dissolve"), MappingEditorPlugin::OP_VERTEX_DISSOLVE, T(TOOL_VERTEX) },
	{ "mapping/bevel", TTRC("Bevel"), MappingEditorPlugin::OP_EDGE_BEVEL, T(TOOL_EDGE) },
	{ "mapping/vertex_bevel", TTRC("Bevel Vertices"), MappingEditorPlugin::OP_VERTEX_BEVEL, T(TOOL_VERTEX) },
	{ "mapping/snap_to_grid", TTRC("Snap Selection to Grid"), MappingEditorPlugin::OP_VERTEX_SNAP_TO_GRID, T_ELEMENTS },
	{ "mapping/snap_to_vertex", TTRC("Snap to Last Selected Vertex"), MappingEditorPlugin::OP_VERTEX_SNAP_TO_LAST, T(TOOL_VERTEX) },
	{ "mapping/edge_connect", TTRC("Connect Edges"), MappingEditorPlugin::OP_EDGE_CONNECT, T(TOOL_EDGE) },
	{ "mapping/edge_dissolve", TTRC("Dissolve Edges"), MappingEditorPlugin::OP_EDGE_DISSOLVE, T(TOOL_EDGE) },
	{ "mapping/collapse", TTRC("Collapse"), MappingEditorPlugin::OP_EDGE_COLLAPSE, T(TOOL_EDGE) },
	{ "mapping/face_collapse", TTRC("Collapse Faces"), MappingEditorPlugin::OP_FACE_COLLAPSE, T(TOOL_FACE) },
	{ "mapping/bridge", TTRC("Bridge Edges"), MappingEditorPlugin::OP_EDGE_BRIDGE, T(TOOL_EDGE) },
	{ "mapping/extend", TTRC("Extend Edges"), MappingEditorPlugin::OP_EDGE_EXTEND, T(TOOL_EDGE) },
	{ "mapping/fill_hole", TTRC("Fill Hole"), MappingEditorPlugin::OP_EDGE_FILL_HOLE, T(TOOL_EDGE) },
	{ "mapping/arch", TTRC("Arch Edges"), MappingEditorPlugin::OP_EDGE_ARCH, T(TOOL_EDGE) },
	{ "mapping/hard_normals", TTRC("Hard Normals"), MappingEditorPlugin::OP_EDGE_HARD, T(TOOL_EDGE) },
	{ "mapping/soft_normals", TTRC("Soft Normals"), MappingEditorPlugin::OP_EDGE_SOFT, T(TOOL_EDGE) },
	{ "mapping/default_normals", TTRC("Default Normals"), MappingEditorPlugin::OP_EDGE_DEFAULT, T(TOOL_EDGE) },
	{ "mapping/edge_delete", TTRC("Delete Edges"), MappingEditorPlugin::OP_EDGE_DELETE, T(TOOL_EDGE) },
	{ "mapping/edge_cut", TTRC("Edge Cut Tool"), MappingEditorPlugin::OP_EDGE_CUT, T(TOOL_VERTEX) | T(TOOL_EDGE) | T(TOOL_FACE) },
	{ "mapping/path_extrude", TTRC("Extrude Along Path"), MappingEditorPlugin::OP_EDGE_PATH_EXTRUDE, T(TOOL_EDGE) },
	{ "mapping/snap_edge_to_edge", TTRC("Snap Edge to Edge"), MappingEditorPlugin::OP_EDGE_SNAP_TO_EDGE, T(TOOL_EDGE) },
	{ "mapping/bridge_faces", TTRC("Bridge Faces"), MappingEditorPlugin::OP_FACE_BRIDGE, T(TOOL_FACE) },
	{ "mapping/face_extrude", TTRC("Extrude Faces"), MappingEditorPlugin::OP_FACE_EXTRUDE, T(TOOL_FACE) },
	{ "mapping/face_inset", TTRC("Inset Faces"), MappingEditorPlugin::OP_FACE_INSET, T(TOOL_FACE) },
	{ "mapping/delete", TTRC("Delete Selection"), MappingEditorPlugin::OP_FACE_DELETE, T(TOOL_VERTEX) | T_FACES },
	{ "mapping/detach", TTRC("Detach Faces"), MappingEditorPlugin::OP_FACE_DETACH, T(TOOL_FACE) },
	{ "mapping/extract", TTRC("Extract Faces to New Mesh"), MappingEditorPlugin::OP_FACE_EXTRACT, T(TOOL_FACE) },
	{ "mapping/combine", TTRC("Combine Faces"), MappingEditorPlugin::OP_FACE_COMBINE, T(TOOL_FACE) },
	{ "mapping/flip", TTRC("Flip Faces"), MappingEditorPlugin::OP_FACE_FLIP, T(TOOL_FACE) },
	{ "mapping/quad_slice", TTRC("Quad Slice"), MappingEditorPlugin::OP_FACE_QUAD_SLICE, T(TOOL_FACE) },
	{ "mapping/apply_material", TTRC("Apply Active Material"), MappingEditorPlugin::OP_TEXTURE_APPLY, T_FACES | T(TOOL_OBJECT) },
	{ "mapping/texture_align_grid", TTRC("Align Texture to Grid"), MappingEditorPlugin::OP_TEXTURE_ALIGN_WORLD, T_FACES },
	{ "mapping/texture_align_face", TTRC("Align Texture to Face"), MappingEditorPlugin::OP_TEXTURE_ALIGN_FACE, T_FACES },
	{ "mapping/texture_align_view", TTRC("Align Texture to View"), MappingEditorPlugin::OP_TEXTURE_ALIGN_VIEW, T(TOOL_TEXTURE) },
	{ "mapping/texture_fit", TTRC("Fit Texture"), MappingEditorPlugin::OP_TEXTURE_FIT, T_FACES },
	{ "mapping/texture_justify_left", TTRC("Justify Texture Left"), MappingEditorPlugin::OP_TEXTURE_JUSTIFY_LEFT, T_FACES },
	{ "mapping/texture_justify_right", TTRC("Justify Texture Right"), MappingEditorPlugin::OP_TEXTURE_JUSTIFY_RIGHT, T_FACES },
	{ "mapping/texture_justify_top", TTRC("Justify Texture Top"), MappingEditorPlugin::OP_TEXTURE_JUSTIFY_TOP, T_FACES },
	{ "mapping/texture_justify_bottom", TTRC("Justify Texture Bottom"), MappingEditorPlugin::OP_TEXTURE_JUSTIFY_BOTTOM, T_FACES },
	{ "mapping/texture_justify_center", TTRC("Justify Texture Center"), MappingEditorPlugin::OP_TEXTURE_JUSTIFY_CENTER, T_FACES },
	{ "mapping/texture_rotate_cw", TTRC("Rotate Texture Clockwise"), MappingEditorPlugin::OP_TEXTURE_ROTATE_CW, T_FACES },
	{ "mapping/texture_rotate_ccw", TTRC("Rotate Texture Counterclockwise"), MappingEditorPlugin::OP_TEXTURE_ROTATE_CCW, T_FACES },
	{ "mapping/texture_hotspot", TTRC("Apply Hotspot"), MappingEditorPlugin::OP_TEXTURE_HOTSPOT, T_FACES },
	{ "mapping/texture_fast", TTRC("Fast Texture Tool"), MappingEditorPlugin::OP_TEXTURE_FAST, T_FACES },
	{ "mapping/merge_meshes", TTRC("Merge Meshes"), MappingEditorPlugin::OP_OBJECT_MERGE, T(TOOL_OBJECT) },
	{ "mapping/separate", TTRC("Separate Islands"), MappingEditorPlugin::OP_OBJECT_SEPARATE, T(TOOL_OBJECT) },
	{ "mapping/center_origin", TTRC("Center Origin"), MappingEditorPlugin::OP_OBJECT_CENTER_ORIGIN, T(TOOL_OBJECT) },
	{ "mapping/set_origin_to_pivot", TTRC("Set Origin To Pivot"), MappingEditorPlugin::OP_OBJECT_SET_ORIGIN_TO_PIVOT, T(TOOL_OBJECT) },
	{ "mapping/pivot_previous", TTRC("Previous Pivot"), MappingEditorPlugin::OP_PIVOT_PREVIOUS, T_ELEMENTS | T(TOOL_OBJECT) },
	{ "mapping/pivot_next", TTRC("Next Pivot"), MappingEditorPlugin::OP_PIVOT_NEXT, T_ELEMENTS | T(TOOL_OBJECT) },
	{ "mapping/pivot_clear", TTRC("Clear Pivot"), MappingEditorPlugin::OP_PIVOT_CLEAR, T_ELEMENTS | T(TOOL_OBJECT) },
	{ "mapping/pivot_center", TTRC("Center Pivot"), MappingEditorPlugin::OP_PIVOT_CENTER, T_ELEMENTS | T(TOOL_OBJECT) },
	{ "mapping/pivot_world_origin", TTRC("Pivot To World Origin"), MappingEditorPlugin::OP_PIVOT_WORLD_ORIGIN, T_ELEMENTS | T(TOOL_OBJECT) },
	{ "mapping/flip_horizontal", TTRC("Mirror X"), MappingEditorPlugin::OP_OBJECT_MIRROR_X, T(TOOL_OBJECT) },
	{ "mapping/flip_vertical", TTRC("Mirror Y"), MappingEditorPlugin::OP_OBJECT_MIRROR_Y, T(TOOL_OBJECT) },
	{ "mapping/align_to_normal", TTRC("Align to Closest Normal"), MappingEditorPlugin::OP_OBJECT_ALIGN_TO_NORMAL, T(TOOL_OBJECT) },
	{ "mapping/mirror_copy", TTRC("Mirror Copy Tool"), MappingEditorPlugin::OP_OBJECT_MIRROR_COPY, T(TOOL_OBJECT) | T_FACES },
	{ "mapping/select_similar", TTRC("Select Similar"), MappingEditorPlugin::OP_SELECT_SIMILAR, T(TOOL_OBJECT) | T_ELEMENTS },
	{ "mapping/quick_bevel", TTRC("Quick Bevel"), MappingEditorPlugin::OP_EDGE_QUICK_BEVEL, T(TOOL_EDGE) },
	{ "mapping/face_copy", TTRC("Copy Faces"), MappingEditorPlugin::OP_FACE_COPY, T_FACES },
	{ "mapping/face_paste", TTRC("Paste Faces"), MappingEditorPlugin::OP_FACE_PASTE, T_FACES },
	{ "mapping/face_paste_special", TTRC("Paste Special Faces"), MappingEditorPlugin::OP_FACE_PASTE_SPECIAL, T_FACES },
	{ "mapping/weld_uvs", TTRC("Weld UVs"), MappingEditorPlugin::OP_VERTEX_WELD_UVS, T(TOOL_VERTEX) },
	{ "mapping/thicken", TTRC("Thicken Faces"), MappingEditorPlugin::OP_FACE_THICKEN, T(TOOL_FACE) },
	{ "mapping/toggle_selection_bounds", TTRC("Toggle Selection Bounds"), MappingEditorPlugin::OP_TOGGLE_SELECTION_BOUNDS, T_ELEMENTS | T(TOOL_OBJECT) },
	{ "mapping/workplane_set", TTRC("Set Work Plane From Face"), MappingEditorPlugin::OP_WORKPLANE_FROM_FACE, T_ELEMENTS | T(TOOL_BLOCK) },
	{ "mapping/workplane_reset", TTRC("Reset Work Plane"), MappingEditorPlugin::OP_WORKPLANE_RESET, T_ELEMENTS | T(TOOL_BLOCK) },
	{ "mapping/clip_apply", TTRC("Apply Clip"), MappingEditorPlugin::OP_CLIP_APPLY, T(TOOL_CLIP) },
	{ "mapping/clip_cycle", TTRC("Cycle Clip Mode"), MappingEditorPlugin::OP_CLIP_CYCLE_KEEP, T(TOOL_CLIP) },
	// s&box VertexPaintTool shortcuts: Backspace fills, Shift inverts, Ctrl resets.
	{ "mapping/paint_fill", TTRC("Fill Vertex Paint"), MappingEditorPlugin::OP_PAINT_FILL, T(TOOL_PAINT) },
	{ "mapping/paint_invert", TTRC("Invert Vertex Paint"), MappingEditorPlugin::OP_PAINT_INVERT, T(TOOL_PAINT) },
	{ "mapping/paint_reset", TTRC("Reset Vertex Paint"), MappingEditorPlugin::OP_PAINT_RESET, T(TOOL_PAINT) },
};

static const struct {
	const char *path;
	const char *name;
	MappingEditorPlugin::MoveMode mode;
} move_shortcuts[] = {
	{ "mapping/move_pivot", TTRC("Pivot Mode"), MappingEditorPlugin::MOVE_PIVOT },
	{ "mapping/move_resize", TTRC("Resize Mode"), MappingEditorPlugin::MOVE_RESIZE },
	{ "mapping/move_shear", TTRC("Shear Mode"), MappingEditorPlugin::MOVE_SHEAR },
};

static const struct {
	const char *path;
	const char *name;
	MappingEditorPlugin::Tool tool;
} tool_shortcuts[] = {
	{ "mapping/tool_vertex", TTRC("Vertex Tool"), MappingEditorPlugin::TOOL_VERTEX },
	{ "mapping/tool_edge", TTRC("Edge Tool"), MappingEditorPlugin::TOOL_EDGE },
	{ "mapping/tool_face", TTRC("Face Tool"), MappingEditorPlugin::TOOL_FACE },
	{ "mapping/tool_object", TTRC("Object Tool"), MappingEditorPlugin::TOOL_OBJECT },
	{ "mapping/tool_paint", TTRC("Vertex Paint Tool"), MappingEditorPlugin::TOOL_PAINT },
	{ "mapping/tool_displace", TTRC("Displacement Tool"), MappingEditorPlugin::TOOL_DISPLACE },
	{ "mapping/tool_texture", TTRC("Texture Tool"), MappingEditorPlugin::TOOL_TEXTURE },
	{ "mapping/tool_block", TTRC("Block Tool"), MappingEditorPlugin::TOOL_BLOCK },
	{ "mapping/tool_clip", TTRC("Clipping Tool"), MappingEditorPlugin::TOOL_CLIP },
};

EditorPlugin::AfterGUIInput MappingEditorPlugin::forward_3d_gui_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventMouse> mouse = p_event;
	if (mouse.is_valid()) {
		mouse_pos = mouse->get_position();
		mouse_camera = p_camera->get_instance_id();
	}
	Ref<InputEventKey> key = p_event;
	if (key.is_valid() && key->is_pressed() && !key->is_echo() && ED_IS_SHORTCUT("mapping/toggle", key)) {
		toggle->set_pressed(!toggle->is_pressed());
		return AFTER_GUI_INPUT_STOP;
	}
	if (!is_mapping_enabled()) {
		return AFTER_GUI_INPUT_PASS;
	}
	if (modal.is_active()) {
		AfterGUIInput r = modal_input(p_camera, p_event);
		if (r != AFTER_GUI_INPUT_PASS) {
			return r;
		}
	}
	if (decal_place->is_pressed() && tool == TOOL_TEXTURE && !modal.is_active()) {
		AfterGUIInput r = decal_input(p_camera, p_event);
		if (r != AFTER_GUI_INPUT_PASS) {
			return r;
		}
	}
	if (key.is_valid() && key->is_pressed()) {
		// Alt+arrows rotate the selection, Alt+Shift+arrows rotate a copy (s&box NudgeRotation).
		if (!modal.is_active() && key->is_alt_pressed() && !key->is_command_or_control_pressed() && (tool == TOOL_OBJECT || is_element_mode())) {
			Vector2 turn;
			switch (key->get_keycode()) {
				case Key::LEFT:
					turn = Vector2(-1, 0);
					break;
				case Key::RIGHT:
					turn = Vector2(1, 0);
					break;
				case Key::UP:
					turn = Vector2(0, 1);
					break;
				case Key::DOWN:
					turn = Vector2(0, -1);
					break;
				default:
					break;
			}
			if (turn != Vector2()) {
				rotate_selection(p_camera, turn, key->is_shift_pressed());
				return AFTER_GUI_INPUT_STOP;
			}
		}
		if (!key->is_echo()) {
			for (const auto &ts : tool_shortcuts) {
				if (ED_IS_SHORTCUT(ts.path, key)) {
					set_tool(ts.tool);
					return AFTER_GUI_INPUT_STOP;
				}
			}
			if (is_element_mode()) {
				for (const auto &ms : move_shortcuts) {
					if (ED_IS_SHORTCUT(ms.path, key)) {
						set_move_mode(ms.mode);
						return AFTER_GUI_INPUT_STOP;
					}
				}
			}
			if (ED_IS_SHORTCUT("mapping/grid_smaller", key)) {
				set_grid_step(get_grid_step() * 0.5);
				return AFTER_GUI_INPUT_STOP;
			}
			if (ED_IS_SHORTCUT("mapping/grid_larger", key)) {
				set_grid_step(get_grid_step() * 2.0);
				return AFTER_GUI_INPUT_STOP;
			}
			if (ED_IS_SHORTCUT("mapping/hammer_layout", key)) {
				apply_hammer_layout();
				return AFTER_GUI_INPUT_STOP;
			}
			for (const MappingShortcut &s : mapping_shortcuts) {
				if (!modal.is_active() && (s.tools & (1u << tool)) && ED_IS_SHORTCUT(s.path, key)) {
					run_operation(s.op);
					return AFTER_GUI_INPUT_STOP;
				}
			}
		}
		// Arrow keys nudge the element selection by one grid step in the view plane (s&box selection-nudge).
		if (!modal.is_active() && is_element_mode() && !key->is_command_or_control_pressed() && !key->is_alt_pressed()) {
			Vector2 dir;
			switch (key->get_keycode()) {
				case Key::LEFT:
					dir = Vector2(-1, 0);
					break;
				case Key::RIGHT:
					dir = Vector2(1, 0);
					break;
				case Key::UP:
					dir = Vector2(0, 1);
					break;
				case Key::DOWN:
					dir = Vector2(0, -1);
					break;
				default:
					break;
			}
			PolygonMeshInstance3D *node = get_edited();
			if (dir != Vector2() && node && !get_selection_ids().is_empty()) {
				Basis cam = p_camera->get_global_transform().basis;
				Vector3 right = cam.get_column(0);
				Vector3 up = cam.get_column(1);
				// Snap the camera axes to the nearest world axis so nudges stay on the grid.
				auto axis = [](const Vector3 &v) {
					int i = v.abs().max_axis_index();
					Vector3 r;
					r[i] = SIGN(v[i]);
					return r;
				};
				translate_selection((axis(right) * dir.x + axis(up) * dir.y) * get_grid_step(), TTR("Nudge Mapping Selection"));
				return AFTER_GUI_INPUT_STOP;
			}
		}
		if (key->get_keycode() == Key::ESCAPE) {
			if (mode_drag.active) {
				finish_mode_drag(true);
				return AFTER_GUI_INPUT_STOP;
			}
			if (tool_drag.active || clip_ready || brushing || pending_block.active) {
				tool_drag.active = false;
				clip_ready = false;
				pending_block.active = false;
				finish_brush(true);
				update_overlays();
				return AFTER_GUI_INPUT_STOP;
			}
			if (is_element_mode() && get_edited()) {
				Node3DEditor::get_singleton()->clear_subgizmo_selection(get_edited());
				update_status();
				update_overlays();
				return AFTER_GUI_INPUT_STOP;
			}
		}
	}

	// Lasso selection: Alt+Shift+drag adds, Alt+Ctrl+drag removes (s&box EditorTool lasso).
	if (!modal.is_active() && is_element_mode() && get_edited()) {
		Ref<InputEventMouseButton> lb = p_event;
		Ref<InputEventMouseMotion> lm = p_event;
		if (lb.is_valid() && lb->get_button_index() == MouseButton::LEFT) {
			if (lb->is_pressed() && !lasso.active && lb->is_alt_pressed() && (lb->is_shift_pressed() || lb->is_command_or_control_pressed())) {
				lasso.active = true;
				lasso.remove = lb->is_command_or_control_pressed();
				lasso.camera = p_camera->get_instance_id();
				lasso.points.clear();
				lasso.points.push_back(lb->get_position());
				update_overlays();
				return AFTER_GUI_INPUT_STOP;
			}
			if (!lb->is_pressed() && lasso.active) {
				finish_lasso();
				return AFTER_GUI_INPUT_STOP;
			}
		}
		if (lm.is_valid() && lasso.active) {
			if (lasso.points.is_empty() || lasso.points[lasso.points.size() - 1].distance_to(lm->get_position()) > 2 * EDSCALE) {
				lasso.points.push_back(lm->get_position());
			}
			update_overlays();
			return AFTER_GUI_INPUT_STOP;
		}
	}

	if (!modal.is_active() && is_element_mode()) {
		AfterGUIInput r = move_mode_input(p_camera, p_event);
		if (r != AFTER_GUI_INPUT_PASS) {
			return r;
		}
	}

	switch (tool) {
		case TOOL_BLOCK:
			return block_input(p_camera, p_event);
		case TOOL_CLIP:
			return clip_input(p_camera, p_event);
		case TOOL_TEXTURE: {
			AfterGUIInput r = texture_input(p_camera, p_event);
			if (r != AFTER_GUI_INPUT_PASS) {
				return r;
			}
		} break;
		case TOOL_PAINT:
		case TOOL_DISPLACE:
			return brush_input(p_camera, p_event);
		default:
			break;
	}

	if (is_element_mode()) {
		Ref<InputEventMouseMotion> mm = p_event;
		if (mm.is_valid()) {
			update_overlays(); // Hover highlight.
		}
		Ref<InputEventMouseButton> mb = p_event;
		PolygonMeshInstance3D *node = get_edited();
		if (mb.is_valid() && node && mb->get_button_index() == MouseButton::LEFT && mb->is_pressed() && mb->is_double_click()) {
			int target = -1;
			switch (tool) {
				case TOOL_VERTEX:
					target = pick_vertex(node, p_camera, mb->get_position());
					break;
				case TOOL_EDGE:
					target = pick_edge(node, p_camera, mb->get_position());
					break;
				default:
					target = pick_face(node, p_camera, mb->get_position());
					break;
			}
			// Alt+double-click selects the connected faces facing the same way, Shift+double-click
			// the shortest path from the other selected element (s&box FaceTool.SelectContiguousFaces).
			if (mb->is_alt_pressed() && target >= 0 && (tool == TOOL_FACE || tool == TOOL_TEXTURE)) {
				select_faces_by_normal({ target }, mb->is_shift_pressed());
				return AFTER_GUI_INPUT_STOP;
			}
			if (mb->is_shift_pressed() && target >= 0 && select_path(target)) {
				return AFTER_GUI_INPUT_STOP;
			}
			// Double-click selects everything connected (s&box SelectionTool.OnDoubleClick); Shift adds it
			// to the selection and Ctrl takes it out (ApplyElementSelection).
			Vector<int> before = get_selection_ids();
			run_selection_operation(tool == TOOL_EDGE ? OP_SELECT_LOOP : OP_SELECT_CONNECTED);
			if (mb->is_shift_pressed() != mb->is_ctrl_pressed()) {
				set_selection_ids(node, MappingSelection::apply_drag_selection(before, get_selection_ids(), mb->is_shift_pressed(), mb->is_ctrl_pressed()));
			}
			return AFTER_GUI_INPUT_STOP;
		}
		if (mb.is_valid() && mb->get_button_index() == MouseButton::RIGHT && mb->is_pressed() && mb->is_shift_pressed() && node) {
			// Shift+right-click lifts the face material (s&box lift-material).
			int face = pick_face(node, p_camera, mb->get_position());
			if (face >= 0) {
				active_material->set_edited_resource(node->get_polygon_mesh()->get_face_material(face));
				return AFTER_GUI_INPUT_STOP;
			}
		}
	}
	return AFTER_GUI_INPUT_PASS;
}

// ---------------------------------------------------------------------------
// Drawing

static Camera3D *_overlay_camera(Control *p_overlay) {
	for (unsigned int i = 0; i < Node3DEditor::VIEWPORTS_COUNT; i++) {
		Node3DEditorViewport *view = Node3DEditor::get_singleton()->get_editor_viewport(i);
		if (view && view->get_surface() == p_overlay) {
			return view->get_camera_3d();
		}
	}
	return nullptr;
}

void MappingEditorPlugin::forward_3d_force_draw_over_viewport(Control *p_overlay) {
	if (!is_mapping_enabled()) {
		return;
	}
	Camera3D *camera = _overlay_camera(p_overlay);
	if (!camera) {
		return;
	}
	draw_grid(p_overlay, camera);
	draw_work_plane(p_overlay, camera);
	draw_elements(p_overlay, camera);
	draw_bad_faces(p_overlay, camera);
	draw_selection_bounds(p_overlay, camera);
	draw_move_modes(p_overlay, camera);
	draw_tools(p_overlay, camera);
	draw_lasso(p_overlay, camera);
	draw_modal(p_overlay, camera);
}

void MappingEditorPlugin::finish_lasso() {
	lasso.active = false;
	PolygonMeshInstance3D *node = get_edited();
	Camera3D *camera = Object::cast_to<Camera3D>(ObjectDB::get_instance(lasso.camera));
	int kind = element_kind(tool);
	if (node && camera && kind >= 0 && node->get_polygon_mesh().is_valid() && lasso.points.size() >= 3) {
		Vector<int> inside = MappingSelection::select_in_polygon(node->get_polygon_mesh(), MappingSelection::ElementKind(kind), node->get_global_transform(), MappingScreenProjection::from_camera(camera), lasso.points, is_lasso_partial(), is_select_through(), get_hidden_faces(node));
		Ref<EditorNode3DGizmo> g = get_gizmo(node);
		Vector<int> current = g.is_valid() ? g->get_subgizmo_selection() : Vector<int>();
		// Alt+Shift adds to the selection, Alt+Ctrl removes from it (s&box ApplyDragSelection).
		set_selection_ids(node, MappingSelection::apply_drag_selection(current, inside, true, lasso.remove));
	}
	lasso.points.clear();
	update_overlays();
}

void MappingEditorPlugin::draw_lasso(Control *p_overlay, Camera3D *p_camera) {
	if (!lasso.active || lasso.camera != p_camera->get_instance_id() || lasso.points.size() < 2) {
		return;
	}
	Vector<Vector2> points = lasso.points;
	points.push_back(points[0]);
	// Edit-data colors, like the other overlays: removing is drawn in red.
	p_overlay->draw_polyline(points, lasso.remove ? Color(1.0, 0.35, 0.3) : COLOR_HOVER, 1.5 * EDSCALE, true);
}

// Hammer draws the snap grid in the 2D views. Godot's own grid adapts to zoom, so this
// overlay adds lines at the snap step, with every eighth line emphasized.
void MappingEditorPlugin::draw_grid(Control *p_overlay, Camera3D *p_camera) {
	if (p_camera->get_projection() != Camera3D::PROJECTION_ORTHOGONAL) {
		return;
	}
	Vector3 forward = -p_camera->get_global_transform().basis.get_column(2);
	int axis = forward.abs().max_axis_index();
	if (Math::abs(forward[axis]) < 0.999) {
		return; // Only axis-aligned views.
	}
	real_t step = get_grid_step();
	Size2 size = p_overlay->get_size();
	Vector3 a = p_camera->project_position(Vector2(), 1);
	Vector3 b = p_camera->project_position(size, 1);
	int u = (axis + 1) % 3;
	int v = (axis + 2) % 3;
	real_t pixels_per_unit = size.x / MAX(CMP_EPSILON, Math::abs(p_camera->get_size() * size.x / MAX(1.0f, size.y)));
	if (p_camera->get_keep_aspect_mode() == Camera3D::KEEP_WIDTH) {
		pixels_per_unit = size.x / MAX(CMP_EPSILON, p_camera->get_size());
	} else {
		pixels_per_unit = size.y / MAX(CMP_EPSILON, p_camera->get_size());
	}
	while (step * pixels_per_unit < 6 * EDSCALE) {
		step *= 8;
	}
	Color minor(1, 1, 1, 0.07);
	Color major(1, 1, 1, 0.16);
	for (int dim : { u, v }) {
		real_t lo = MIN(a[dim], b[dim]);
		real_t hi = MAX(a[dim], b[dim]);
		int64_t first = int64_t(Math::floor(lo / step));
		int64_t last = int64_t(Math::ceil(hi / step));
		if (last - first > 2000) {
			continue;
		}
		for (int64_t i = first; i <= last; i++) {
			Vector3 p0 = a;
			Vector3 p1 = b;
			p0[dim] = i * step;
			p1[dim] = i * step;
			int other = dim == u ? v : u;
			p0[other] = a[other];
			p1[other] = b[other];
			Vector2 s0 = p_camera->unproject_position(p0);
			Vector2 s1 = p_camera->unproject_position(p1);
			p_overlay->draw_line(s0, s1, i % 8 == 0 ? major : minor, 1);
		}
	}
}

// The work plane as a grid of grid-step cells around its origin, with its normal.
void MappingEditorPlugin::draw_work_plane(Control *p_overlay, Camera3D *p_camera) {
	if (!work_plane_active || p_camera->is_position_behind(work_plane.origin)) {
		return;
	}
	const real_t step = get_grid_step();
	const int cells = 8;
	const Vector3 u = work_plane.basis.get_column(0).normalized();
	const Vector3 v = work_plane.basis.get_column(2).normalized();
	const Color color(0.3, 0.8, 1.0, 0.35);
	for (int i = -cells; i <= cells; i++) {
		Vector3 a = work_plane.origin + u * (i * step) - v * (cells * step);
		Vector3 b = work_plane.origin + u * (i * step) + v * (cells * step);
		Vector3 c = work_plane.origin + v * (i * step) - u * (cells * step);
		Vector3 d = work_plane.origin + v * (i * step) + u * (cells * step);
		if (!p_camera->is_position_behind(a) && !p_camera->is_position_behind(b)) {
			p_overlay->draw_line(p_camera->unproject_position(a), p_camera->unproject_position(b), color, 1);
		}
		if (!p_camera->is_position_behind(c) && !p_camera->is_position_behind(d)) {
			p_overlay->draw_line(p_camera->unproject_position(c), p_camera->unproject_position(d), color, 1);
		}
	}
	Vector3 tip = work_plane.origin + work_plane.basis.get_column(1).normalized() * step * 2;
	if (!p_camera->is_position_behind(tip)) {
		p_overlay->draw_line(p_camera->unproject_position(work_plane.origin), p_camera->unproject_position(tip), Color(0.3, 0.8, 1.0, 0.9), 2 * EDSCALE);
	}
}

void MappingEditorPlugin::draw_elements(Control *p_overlay, Camera3D *p_camera) {
	if (!is_element_mode()) {
		return;
	}
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null() || !node->is_inside_tree()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Transform3D t = node->get_global_transform();
	auto project = [&](int p_vertex, Vector2 &r_point) {
		Vector3 p = t.xform(mesh->vertices[p_vertex]);
		if (p_camera->is_position_behind(p)) {
			return false;
		}
		r_point = p_camera->unproject_position(p);
		return true;
	};
	Vector<int> ids = get_selection_ids();
	HashSet<int> selected;
	for (int id : ids) {
		selected.insert(id);
	}
	// Selected faces: translucent fill, unless Selection Overlay is off.
	if ((tool == TOOL_FACE || tool == TOOL_TEXTURE) && (!selection_overlay || selection_overlay->is_pressed())) {
		for (int f : ids) {
			if (f < 0 || f >= mesh->get_face_count()) {
				continue;
			}
			bool ok = true;
			Vector<int> tris = mesh->triangulate_face(f);
			const PolygonMesh::Face &face = mesh->faces[f];
			for (int i = 0; i + 2 < tris.size() && ok; i += 3) {
				Vector2 s[3];
				for (int k = 0; k < 3 && ok; k++) {
					ok = project(face.corners[tris[i + k]].vertex, s[k]);
				}
				if (ok) {
					p_overlay->draw_colored_polygon(Vector<Vector2>({ s[0], s[1], s[2] }), COLOR_FACE_FILL);
				}
			}
		}
	}
	// Wireframe.
	Vector<Vector2i> edges = mesh->get_edges();
	for (int i = 0; i < edges.size(); i++) {
		bool hidden = true;
		for (int f : mesh->get_edge_faces(edges[i])) {
			hidden = hidden && is_face_hidden(node, f);
		}
		if (hidden) {
			continue;
		}
		Vector2 a, b;
		if (project(edges[i].x, a) && project(edges[i].y, b)) {
			bool sel = tool == TOOL_EDGE && selected.has(i);
			Color c = sel ? COLOR_SELECTED : (mesh->get_edge_smoothing(edges[i]) == PolygonMesh::EDGE_SMOOTHING_HARD ? Color(0.9, 0.5, 1.0, 0.8) : COLOR_WIRE);
			p_overlay->draw_line(a, b, c, (sel ? 3 : 1) * EDSCALE, true);
		}
	}
	if (tool == TOOL_FACE || tool == TOOL_TEXTURE) {
		for (int f : ids) {
			if (f < 0 || f >= mesh->get_face_count()) {
				continue;
			}
			const PolygonMesh::Face &face = mesh->faces[f];
			for (uint32_t i = 0; i < face.corners.size(); i++) {
				Vector2 a, b;
				if (project(face.corners[i].vertex, a) && project(face.corners[(i + 1) % face.corners.size()].vertex, b)) {
					p_overlay->draw_line(a, b, COLOR_SELECTED, 2 * EDSCALE, true);
				}
			}
		}
	}
	if (tool == TOOL_VERTEX) {
		for (int v = 0; v < mesh->get_vertex_count(); v++) {
			Vector2 p;
			if (project(v, p)) {
				bool sel = selected.has(v);
				p_overlay->draw_rect(Rect2(p - Vector2(3, 3) * EDSCALE * (sel ? 1.4 : 1.0), Vector2(6, 6) * EDSCALE * (sel ? 1.4 : 1.0)), sel ? COLOR_SELECTED : COLOR_VERTEX);
			}
		}
	}
	// Hover highlight of the element under the cursor.
	if (mouse_camera == p_camera->get_instance_id() && !drag.active) {
		if (tool == TOOL_VERTEX) {
			int v = pick_vertex(node, p_camera, mouse_pos);
			Vector2 p;
			if (v >= 0 && project(v, p)) {
				p_overlay->draw_rect(Rect2(p - Vector2(5, 5) * EDSCALE, Vector2(10, 10) * EDSCALE), COLOR_HOVER, false, 2 * EDSCALE);
			}
		} else if (tool == TOOL_EDGE) {
			int e = pick_edge(node, p_camera, mouse_pos);
			Vector2 a, b;
			if (e >= 0 && project(edges[e].x, a) && project(edges[e].y, b)) {
				p_overlay->draw_line(a, b, COLOR_HOVER, 3 * EDSCALE, true);
			}
		} else {
			int f = pick_face(node, p_camera, mouse_pos);
			if (f >= 0) {
				const PolygonMesh::Face &face = mesh->faces[f];
				for (uint32_t i = 0; i < face.corners.size(); i++) {
					Vector2 a, b;
					if (project(face.corners[i].vertex, a) && project(face.corners[(i + 1) % face.corners.size()].vertex, b)) {
						p_overlay->draw_line(a, b, COLOR_HOVER, 2 * EDSCALE, true);
					}
				}
			}
		}
	}
}

// s&box MeshTool.DrawBadFaces: faces that cannot be shown right (degenerate or not flat) are outlined in red.
void MappingEditorPlugin::draw_bad_faces(Control *p_overlay, Camera3D *p_camera) {
	Vector<PolygonMeshInstance3D *> meshes = get_selected_meshes();
	if (PolygonMeshInstance3D *edited = get_edited()) {
		if (!meshes.has(edited)) {
			meshes.push_back(edited);
		}
	}
	for (PolygonMeshInstance3D *node : meshes) {
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		Transform3D t = node->get_global_transform();
		for (int f : mesh->find_bad_faces()) {
			const PolygonMesh::Face &face = mesh->faces[f];
			for (uint32_t i = 0; i < face.corners.size(); i++) {
				Vector3 a = t.xform(mesh->vertices[face.corners[i].vertex]);
				Vector3 b = t.xform(mesh->vertices[face.corners[(i + 1) % face.corners.size()].vertex]);
				if (!p_camera->is_position_behind(a) && !p_camera->is_position_behind(b)) {
					p_overlay->draw_line(p_camera->unproject_position(a), p_camera->unproject_position(b), Color(1, 0.1, 0.1), 3 * EDSCALE, true);
				}
			}
		}
	}
}

// ---------------------------------------------------------------------------
// Construction

static Label *_header(VBoxContainer *p_parent, const String &p_text) {
	Label *l = memnew(Label);
	l->set_text(p_text);
	l->set_theme_type_variation("HeaderSmall");
	p_parent->add_child(l);
	return l;
}

static SpinBox *_spin(VBoxContainer *p_parent, const String &p_name, const String &p_tooltip, double p_value, double p_min, double p_max, double p_step) {
	HBoxContainer *row = memnew(HBoxContainer);
	p_parent->add_child(row);
	Label *l = memnew(Label);
	l->set_text(p_name);
	l->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	row->add_child(l);
	SpinBox *s = memnew(SpinBox);
	s->set_custom_minimum_size(Size2(90, 0) * EDSCALE);
	s->set_accessibility_name(p_name);
	// The embedded LineEdit stops the mouse, so the tooltip must be set on it.
	s->get_line_edit()->set_tooltip_text(p_tooltip);
	s->set_min(p_min);
	s->set_max(p_max);
	s->set_step(p_step);
	s->set_value(p_value);
	row->add_child(s);
	return s;
}

static OptionButton *_options(VBoxContainer *p_parent, const String &p_name, const Vector<String> &p_items) {
	HBoxContainer *row = memnew(HBoxContainer);
	p_parent->add_child(row);
	Label *l = memnew(Label);
	l->set_text(p_name);
	l->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	row->add_child(l);
	OptionButton *o = memnew(OptionButton);
	o->set_accessibility_name(p_name);
	for (const String &item : p_items) {
		o->add_item(item);
	}
	row->add_child(o);
	return o;
}

static CheckBox *_check(VBoxContainer *p_parent, const String &p_text, const String &p_tooltip, bool p_pressed) {
	CheckBox *c = memnew(CheckBox);
	c->set_text(p_text);
	c->set_tooltip_text(p_tooltip);
	c->set_pressed(p_pressed);
	p_parent->add_child(c);
	return c;
}

void MappingEditorPlugin::_build_ui() {
	scroll = memnew(ScrollContainer);
	scroll->set_custom_minimum_size(Size2(260, 0) * EDSCALE);
	scroll->set_horizontal_scroll_mode(ScrollContainer::SCROLL_MODE_DISABLED);
	add_control_to_container(CONTAINER_SPATIAL_EDITOR_SIDE_LEFT, scroll);
	scroll->hide();
	panel = memnew(VBoxContainer);
	panel->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	scroll->add_child(panel);

	_header(panel, TTR("Mapping"));
	GridContainer *tools = memnew(GridContainer);
	tools->set_columns(5);
	panel->add_child(tools);
	static const char *tool_names[TOOL_MAX] = { TTRC("Object"), TTRC("Vertex"), TTRC("Edge"), TTRC("Face"), TTRC("Block"), TTRC("Clip"), TTRC("Texture"), TTRC("Vertex Paint"), TTRC("Displacement") };
	static const char *tool_paths[TOOL_MAX] = { "mapping/tool_object", "mapping/tool_vertex", "mapping/tool_edge", "mapping/tool_face", "mapping/tool_block", "mapping/tool_clip", "mapping/tool_texture", "mapping/tool_paint", "mapping/tool_displace" };
	for (int i = 0; i < TOOL_MAX; i++) {
		Button *b = memnew(Button);
		b->set_theme_type_variation(SceneStringName(FlatButton));
		b->set_toggle_mode(true);
		b->set_tooltip_text(TTR(tool_names[i]));
		b->set_accessibility_name(TTR(tool_names[i]));
		b->set_shortcut(ED_GET_SHORTCUT(tool_paths[i]));
		b->set_shortcut_in_tooltip(true);
		b->set_process_shortcut_input(false);
		b->connect(SceneStringName(pressed), callable_mp(this, &MappingEditorPlugin::_tool_pressed).bind(i));
		tools->add_child(b);
		tool_buttons[i] = b;
	}
	grid_label = memnew(Label);
	grid_label->set_tooltip_text(TTR("Snap grid step. Press [ and ] to halve or double it."));
	panel->add_child(grid_label);
	vertex_snapping = _check(panel, TTR("Vertex Snapping"), TTR("Dragged elements snap to the closest vertex under the cursor (green ring), also when resizing."), false);
	texture_lock = _check(panel, TTR("Texture Lock"), TTR("When on, textures turn with the geometry you rotate.\nWhen off, textures stay fixed in place (world aligned)."), true);
	texture_lock_scale = _check(panel, TTR("Lock Scale"), TTR("When on, textures stretch with the geometry you scale or resize.\nWhen off, they keep their size."), true);
	texture_lock_component = _check(panel, TTR("Lock Component"), TTR("When on, textures move with the vertices, edges and faces you move, nudge or shear.\nWhen off, they stay fixed in place."), true);
	persist_option(texture_lock, "texture_lock");
	persist_option(texture_lock_scale, "texture_lock_scale");
	persist_option(texture_lock_component, "texture_lock_component");

	// Modal tools (bevel, bridge, edge cut, drawing): their settings, Apply and Cancel.
	modal_section = memnew(VBoxContainer);
	panel->add_child(modal_section);
	modal_section->hide();
	modal_title = _header(modal_section, String());
	modal_help = memnew(Label);
	modal_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	modal_section->add_child(modal_help);
	modal_width = _spin(modal_section, TTR("Width"), TTR("Bevel width in meters. Drag sideways in the viewport to change it."), 0.125, 0.001, 1000, 0.001);
	modal_segments = _spin(modal_section, TTR("Segments"), TTR("Faces across the bevel."), 1, 1, 32, 1);
	modal_measure_width = _check(modal_section, TTR("Measure Across Edge"), TTR("Measure the width between the sides of the bevel. When off, the value sets the inset on each adjacent face."), false);
	modal_round = _check(modal_section, TTR("Round"), TTR("Round the bevel instead of keeping it flat between segments."), false);
	modal_soft = _check(modal_section, TTR("Soft Edges"), TTR("Smooth the shading across the bevel."), false);
	modal_steps = _spin(modal_section, TTR("Steps"), TTR("Rows of faces along the bridge. [ and ] change it."), 4, 1, 128, 1);
	modal_twist = _spin(modal_section, TTR("Twist"), TTR("Shift which vertices of two loops meet."), 0, -100, 100, 1);
	modal_from_bend = _spin(modal_section, TTR("Bend Start"), TTR("Bend the bridge out of the first side, as a fraction of the gap. Drag up and down in the viewport to bend both sides."), 0, -10, 10, 0.05);
	modal_to_bend = _spin(modal_section, TTR("Bend End"), TTR("Bend the bridge out of the second side, as a fraction of the gap."), 0, -10, 10, 0.05);
	modal_loop = _check(modal_section, TTR("Loop Cut"), TTR("Cut the loop of quads through the clicked edge (V)."), false);
	modal_height = _spin(modal_section, TTR("Height"), TTR("Extrusion height of the polygon, height of the walls."), 3, -1000, 1000, 0.0625);
	modal_thickness = _spin(modal_section, TTR("Thickness"), TTR("Wall thickness."), 0.25, 0.001, 100, 0.0625);
	modal_alignment = _options(modal_section, TTR("Alignment"), { TTR("Center"), TTR("Inside"), TTR("Outside") });
	modal_alignment->set_tooltip_text(TTR("Where the wall sits on the drawn line: centered, or with the line on its inside or outside face."));
	modal_radius = _spin(modal_section, TTR("Radius"), TTR("Cable radius."), 0.05, 0.001, 100, 0.005);
	modal_sides = _spin(modal_section, TTR("Sides"), TTR("Sides around the cable."), 8, 3, 64, 1);
	modal_detail = _spin(modal_section, TTR("Detail"), TTR("Extra points between placed points to smooth the cable."), 6, 0, 16, 1);
	modal_slack = _spin(modal_section, TTR("Slack"), TTR("How far each span sags at its middle, in meters. Negative values arch it up."), 0, -100, 100, 0.05);
	modal_caps = _check(modal_section, TTR("Cap Ends"), TTR("Close both ends of the cable."), true);
	modal_offset_surface = _check(modal_section, TTR("Offset From Surface"), TTR("Lift points placed on surfaces by the radius, so the cable does not clip into them."), true);
	for (SpinBox *spin : { modal_width, modal_segments, modal_steps, modal_twist, modal_from_bend, modal_to_bend, modal_height, modal_thickness, modal_radius, modal_sides, modal_detail, modal_slack }) {
		spin->connect(SceneStringName(value_changed), callable_mp(this, &MappingEditorPlugin::_modal_value_changed));
	}
	for (CheckBox *check : { modal_measure_width, modal_round, modal_soft, modal_loop, modal_caps, modal_offset_surface }) {
		check->connect(SceneStringName(toggled), callable_mp(this, &MappingEditorPlugin::_modal_toggled));
	}
	modal_alignment->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::_modal_item_selected));
	HBoxContainer *modal_buttons = memnew(HBoxContainer);
	modal_section->add_child(modal_buttons);
	modal_apply_button = memnew(Button);
	modal_apply_button->set_text(TTR("Apply"));
	modal_apply_button->set_tooltip_text(TTR("Apply the tool (Enter)."));
	modal_apply_button->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	modal_apply_button->connect(SceneStringName(pressed), callable_mp(this, &MappingEditorPlugin::apply_modal));
	modal_buttons->add_child(modal_apply_button);
	Button *modal_cancel_button = memnew(Button);
	modal_cancel_button->set_text(TTR("Cancel"));
	modal_cancel_button->set_tooltip_text(TTR("Cancel the tool (Escape)."));
	modal_cancel_button->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	modal_cancel_button->connect(SceneStringName(pressed), callable_mp(this, &MappingEditorPlugin::cancel_modal));
	modal_buttons->add_child(modal_cancel_button);

	// Per-tool sections.
	for (int i = 0; i < TOOL_MAX; i++) {
		sections[i] = memnew(VBoxContainer);
		panel->add_child(sections[i]);
		sections[i]->hide();
	}
	VBoxContainer *s;

	s = sections[TOOL_OBJECT];
	_header(s, TTR("Object"));
	add_op_button(s, OP_OBJECT_CONVERT, TTR("Convert to Polygon Mesh"), TTR("Replace the selected MeshInstance3D with an editable PolygonMeshInstance3D.\nScenes made with the earlier mapping tools convert without loss."));
	add_op_button(s, OP_SELECT_SIMILAR, TTR("Select Similar"), TTR("Select the meshes with the same number of vertices, edges and faces as the selected ones."), "mapping/select_similar");
	add_op_button(s, OP_OBJECT_MERGE, TTR("Merge Meshes"), TTR("Combine the selected mapping meshes into the first one."), "mapping/merge_meshes");
	add_op_button(s, OP_OBJECT_SEPARATE, TTR("Separate Islands"), TTR("Split disconnected parts into separate nodes."), "mapping/separate");
	add_op_button(s, OP_OBJECT_SET_ORIGIN_TO_PIVOT, TTR("Set Origin To Pivot"), TTR("Move the node origins to the pivot without moving the geometry. Step the pivot with the buttons below, or set it with the Pivot mode in an element tool."), "mapping/set_origin_to_pivot");
	add_op_button(s, OP_PIVOT_PREVIOUS, TTR("Previous Pivot"), TTR("Step the pivot back through the center and corners of the selection."), "mapping/pivot_previous");
	add_op_button(s, OP_PIVOT_NEXT, TTR("Next Pivot"), TTR("Step the pivot on through the center and corners of the selection."), "mapping/pivot_next");
	add_op_button(s, OP_PIVOT_CLEAR, TTR("Clear Pivot"), TTR("Put the pivot back on the selection."), "mapping/pivot_clear");
	add_op_button(s, OP_PIVOT_CENTER, TTR("Center Pivot"), TTR("Put the pivot on the center of the selection's bounds."), "mapping/pivot_center");
	add_op_button(s, OP_PIVOT_WORLD_ORIGIN, TTR("Pivot To World Origin"), TTR("Put the pivot on the world origin."), "mapping/pivot_world_origin");
	add_op_button(s, OP_OBJECT_FLIP, TTR("Flip All Faces"), TTR("Turn the selected meshes inside out."));
	add_op_button(s, OP_OBJECT_MIRROR_X, TTR("Mirror X"), TTR("Mirror the geometry across the local X axis."), "mapping/flip_horizontal");
	add_op_button(s, OP_OBJECT_MIRROR_Y, TTR("Mirror Y"), TTR("Mirror the geometry across the local Y axis."), "mapping/flip_vertical");
	add_op_button(s, OP_OBJECT_MIRROR_Z, TTR("Mirror Z"), TTR("Mirror the geometry across the local Z axis."));
	add_op_button(s, OP_OBJECT_MIRROR_COPY, TTR("Mirror Copy..."), TTR("Click two points to draw a line, then add a mirrored copy of the selected meshes (or of the selected faces in the Face tool) across the plane standing on it."), "mapping/mirror_copy");
	add_op_button(s, OP_OBJECT_CENTER_ORIGIN, TTR("Center Origin"), TTR("Move the node origin to the center of its geometry without moving the geometry."), "mapping/center_origin");
	add_op_button(s, OP_OBJECT_BAKE_SCALE, TTR("Bake Scale"), TTR("Apply the node rotation and scale to the vertices."));
	add_op_button(s, OP_OBJECT_CLEANUP, TTR("Remove Bad Geometry"), TTR("Delete degenerate faces and unused vertices and materials."));
	add_op_button(s, OP_OBJECT_MERGE_BY_EDGE, TTR("Merge Meshes by Edge"), TTR("Merge the selected meshes that touch each other, welding the vertices where they meet."));
	add_op_button(s, OP_OBJECT_ALIGN_TO_NORMAL, TTR("Align to Closest Normal"), TTR("Turn each selected mesh so its up axis follows the surface below it."), "mapping/align_to_normal");
	Label *rotate_help = memnew(Label);
	rotate_help->set_text(TTR("Alt+arrow keys rotate the selection, Alt+Shift+arrow keys rotate a copy."));
	rotate_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	s->add_child(rotate_help);
	_header(s, TTR("Boolean"));
	add_op_button(s, OP_OBJECT_UNION, TTR("Union"), TTR("Merge the second selected mesh into the first, removing the overlap."));
	add_op_button(s, OP_OBJECT_SUBTRACT, TTR("Subtract"), TTR("Carve the second selected mesh out of the first, then delete the second."));
	add_op_button(s, OP_OBJECT_INTERSECT, TTR("Intersect"), TTR("Keep only the overlap of the two selected meshes."));
	add_op_button(s, OP_OBJECT_BAKE_STATIC, TTR("Bake to Static Nodes"), TTR("Replace the selected mapping meshes with plain MeshInstance3D and StaticBody3D nodes."));
	_header(s, TTR("Lightmaps"));
	lightmap_texel = _spin(s, TTR("Texel Size"), TTR("Lightmap texel size in meters used by the unwrap."), 0.2, 0.01, 10, 0.01);
	add_op_button(s, OP_OBJECT_LIGHTMAP_UV2, TTR("Generate Lightmap UV2"), TTR("Unwrap lightmap coordinates for the selected meshes and save them with the mesh, so baked lightmaps also work in the game, where meshes are rebuilt without the editor's unwrapper."));
	add_op_button(s, OP_OBJECT_CLEAR_LIGHTMAP_UV2, TTR("Clear Lightmap UV2"), TTR("Remove the stored lightmap coordinates from the selected meshes."));
	_header(s, TTR("Export"));
	add_op_button(s, OP_OBJECT_EXPORT, TTR("Export Meshes..."), TTR("Write the selected mapping meshes, in world space, to a glTF (.glb, .gltf) or Wavefront OBJ file."));
	add_op_button(s, OP_OBJECT_IMPORT, TTR("Import Mesh..."), TTR("Add the meshes of an OBJ, glTF or FBX file as editable mapping meshes: vertices are welded and coplanar triangles merged into polygons."));
	_header(s, TTR("Analysis"));
	add_op_button(s, OP_ANALYZE_MAP, TTR("Analyze Map"), TTR("List the faces, vertices and triangles of every mapping mesh in the scene, the heaviest meshes, and how much each material is used."));
	add_op_button(s, OP_ANALYZE_HIDDEN_FACES, TTR("Find Hidden Faces"), TTR("List the faces that lie buried inside or pressed against other opaque meshes, where nobody can see them."));
	add_op_button(s, OP_ANALYZE_NODRAW_HIDDEN, TTR("Nodraw Hidden Faces"), TTR("Give the hidden faces the nodraw material, which is not drawn in the game but still collides. One undo step."));
	analysis_report = memnew(Label);
	analysis_report->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	s->add_child(analysis_report);
	add_op_button(s, OP_TEXTURE_APPLY, TTR("Apply Material to All Faces"), TTR("Assign the active material (Texture tool) to every face."));

	s = sections[TOOL_BLOCK];
	_header(s, TTR("Block Tool"));
	add_op_button(s, OP_WORKPLANE_FROM_FACE, TTR("Work Plane From Face"), TTR("Draw on the plane of the selected face instead of the ground: polygons and walls follow it, blocks use its closest axis. Select a face with the Face tool first."), "mapping/workplane_set");
	add_op_button(s, OP_WORKPLANE_RESET, TTR("Reset Work Plane"), TTR("Draw on the ground or surface height again."), "mapping/workplane_reset");
	block_mode = _options(s, TTR("Draw"), { TTR("Shapes"), TTR("Polygon"), TTR("Walls"), TTR("Cable") });
	block_mode->set_tooltip_text(TTR("Drag shapes from their bounds, or click points to draw a polygon, walls or a cable."));
	block_mode->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::_block_mode_selected));
	block_shape = _options(s, TTR("Shape"), { TTR("Block"), TTR("Hollow Block"), TTR("Wedge"), TTR("Cylinder"), TTR("Cone"), TTR("Sphere"), TTR("Stairs"), TTR("Arch"), TTR("Doorway"), TTR("Plane"), TTR("Torus") });
	block_sides = _spin(s, TTR("Sides / Steps"), TTR("Sides of round shapes, steps of stairs or segments of arches."), 16, 3, 64, 1);
	block_height = _spin(s, TTR("Depth"), TTR("Size along the view axis when drawing in a 2D view, and height when drawing in the 3D view. Zero uses the last height."), 0, 0, 10000, 0.0625);
	block_wall = _spin(s, TTR("Wall"), TTR("Wall thickness of hollow blocks and arches."), 0.25, 0.01, 100, 0.0625);
	Label *block_help = memnew(Label);
	block_help->set_text(TTR("Drag in a 2D view to draw the footprint, or on a surface or the ground in the 3D view. Then drag the handles to adjust the shape; Enter or a new drag builds it."));
	block_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	s->add_child(block_help);

	selection_section = memnew(VBoxContainer);
	panel->add_child(selection_section);
	selection_section->hide();
	s = selection_section;
	_header(s, TTR("Selection"));
	move_mode_row = memnew(HBoxContainer);
	s->add_child(move_mode_row);
	static const char *move_names[MOVE_MAX] = { TTRC("Transform"), TTRC("Pivot"), TTRC("Resize"), TTRC("Shear") };
	static const char *move_tips[MOVE_MAX] = {
		TTRC("Move, rotate and scale the selection with the gizmo (W, E, R)."),
		TTRC("Move the point the selection turns and scales about. Hold Space and click to put it on a vertex or the grid."),
		TTRC("Drag a face of the box around the selection to resize it about the opposite face."),
		TTRC("Drag a bar at the end of an arrow to slide the selection along it, further the further along the arrow."),
	};
	static const char *move_paths[MOVE_MAX] = { nullptr, "mapping/move_pivot", "mapping/move_resize", "mapping/move_shear" };
	for (int i = 0; i < MOVE_MAX; i++) {
		Button *b = memnew(Button);
		b->set_toggle_mode(true);
		b->set_text(TTR(move_names[i]));
		b->set_tooltip_text(TTR(move_tips[i]));
		b->set_h_size_flags(Control::SIZE_EXPAND_FILL);
		b->set_clip_text(true);
		if (move_paths[i]) {
			b->set_shortcut(ED_GET_SHORTCUT(move_paths[i]));
			b->set_shortcut_in_tooltip(true);
			b->set_process_shortcut_input(false);
		}
		b->connect(SceneStringName(pressed), callable_mp(this, &MappingEditorPlugin::_move_mode_pressed).bind(i));
		move_mode_row->add_child(b);
		move_mode_buttons[i] = b;
	}
	move_mode_buttons[MOVE_TRANSFORM]->set_pressed_no_signal(true);
	pivot_space = _options(s, TTR("Position In"), { TTR("Global"), TTR("Local") });
	pivot_space->set_tooltip_text(TTR("Show the position of the selection in world space, or relative to the pivot."));
	pivot_space->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::update_pivot_fields).unbind(1));
	static const char *axis_names[3] = { TTRC("Position X"), TTRC("Position Y"), TTRC("Position Z") };
	for (int i = 0; i < 3; i++) {
		pivot_position[i] = _spin(s, TTR(axis_names[i]), TTR("Moves the selection so its center is here."), 0, -100000, 100000, 0.01);
		pivot_position[i]->connect(SceneStringName(value_changed), callable_mp(this, &MappingEditorPlugin::_pivot_position_changed));
	}
	_header(s, TTR("Pivot"));
	add_op_button(s, OP_PIVOT_PREVIOUS, TTR("Previous Pivot"), TTR("Step the pivot back through the center, corners and face centers of the selection."), "mapping/pivot_previous");
	add_op_button(s, OP_PIVOT_NEXT, TTR("Next Pivot"), TTR("Step the pivot on through the center, corners and face centers of the selection."), "mapping/pivot_next");
	add_op_button(s, OP_PIVOT_CLEAR, TTR("Clear Pivot"), TTR("Put the pivot back on the selection."), "mapping/pivot_clear");
	add_op_button(s, OP_PIVOT_CENTER, TTR("Center Pivot"), TTR("Put the pivot on the center of the selection's bounds."), "mapping/pivot_center");
	add_op_button(s, OP_PIVOT_WORLD_ORIGIN, TTR("Pivot To World Origin"), TTR("Put the pivot on the world origin."), "mapping/pivot_world_origin");
	add_op_button(s, OP_SELECT_ALL, TTR("Select All"), TTR("Select every element."), "mapping/select_all");
	add_op_button(s, OP_SELECT_INVERT, TTR("Invert"), TTR("Invert the element selection."), "mapping/invert_selection");
	add_op_button(s, OP_SELECT_GROW, TTR("Grow"), TTR("Add neighboring elements."), "mapping/grow_selection");
	add_op_button(s, OP_SELECT_SHRINK, TTR("Shrink"), TTR("Remove border elements."), "mapping/shrink_selection");
	add_op_button(s, OP_SELECT_LOOP, TTR("Loop"), TTR("Select the edge or face loop through the selection."), "mapping/select_loop");
	add_op_button(s, OP_SELECT_RING, TTR("Ring"), TTR("Select the edge ring through the selected edge."), "mapping/select_ring");
	add_op_button(s, OP_SELECT_CONNECTED, TTR("Connected"), TTR("Select everything connected to the selection. Double-click does the same."), "mapping/select_connected");
	add_op_button(s, OP_SELECT_BY_MATERIAL, TTR("Same Material"), TTR("Select faces that use the material of the selected faces."));
	add_op_button(s, OP_SELECT_RIBS, TTR("Ribs"), TTR("Select the edges that run across the selected edge loops (edge tool)."), "mapping/select_ribs");
	add_op_button(s, OP_SELECT_PATH, TTR("Shortest Path"), TTR("Select the shortest path between the first and last selected elements. Shift+double-click selects the path to the clicked element."), "mapping/select_path");
	add_op_button(s, OP_SELECT_BY_NORMAL, TTR("Same Normal"), TTR("Grow the face selection over connected faces within the normal angle. Alt+double-click selects from the clicked face, Alt+Shift+double-click adds."), "mapping/select_by_normal");
	normal_angle = _spin(s, TTR("Normal Angle"), TTR("Degrees between face normals for Same Normal."), 12, 0, 180, 1);
	select_through = _check(s, TTR("Select Through"), TTR("Box and lasso selection also pick elements hidden behind other faces."), true);
	lasso_partial = _check(s, TTR("Partial Selection"), TTR("Box and lasso selection pick edges and faces that are only partly inside. Alt+Shift+drag lassos into the selection, Alt+Ctrl+drag lassos out of it."), true);
	selection_overlay = _check(s, TTR("Selection Overlay"), TTR("Fill the selected faces with a translucent overlay."), true);
	backface_selection = _check(s, TTR("Backface Selection"), TTR("Clicking picks faces, edges and vertices that are only seen from behind."), true);
	persist_option(selection_overlay, "selection_overlay");
	persist_option(backface_selection, "backface_selection");
	selection_overlay->connect(SceneStringName(toggled), callable_mp(this, &MappingEditorPlugin::_modal_toggled));
	similar_normal = _check(s, TTR("Similar Normal"), TTR("Select Similar only picks faces that face the same way."), false);
	similar_material = _check(s, TTR("Similar Material"), TTR("Select Similar only picks faces that use the same material."), false);
	add_op_button(s, OP_SELECT_SIMILAR, TTR("Select Similar"), TTR("Select the faces with the same corner count and area as the selected ones, and the same normal and material when those options are on."), "mapping/select_similar");
	add_op_button(s, OP_SELECT_BAD_FACES, TTR("Select Bad Faces"), TTR("Select the faces outlined in red: degenerate ones and ones that are not flat."));
	add_op_button(s, OP_HIDE, TTR("Hide"), TTR("Hide the selected faces in the editor. They still render in the game."), "mapping/hide");
	add_op_button(s, OP_ISOLATE, TTR("Isolate"), TTR("Hide every face that is not selected."));
	add_op_button(s, OP_UNHIDE_ALL, TTR("Unhide All"), TTR("Show all hidden faces."), "mapping/unhide_all");
	add_op_button(s, OP_EDGE_CUT, TTR("Edge Cut"), TTR("Cut new edges across faces by clicking points."), "mapping/edge_cut");
	show_selection_bounds = _check(s, TTR("Show Selection Bounds"), TTR("Draw the box around the selected elements with its size (/)."), false);
	show_selection_bounds->connect(SceneStringName(toggled), callable_mp(this, &MappingEditorPlugin::_modal_toggled));
	op_distance = _spin(s, TTR("Distance"), TTR("Distance used by extrude, inset, bevel, extend and arch."), 0.25, -1000, 1000, 0.0625);
	op_segments = _spin(s, TTR("Segments"), TTR("Segments used by vertex bevel and arch."), 1, 1, 32, 1);

	s = sections[TOOL_VERTEX];
	_header(s, TTR("Vertices"));
	add_op_button(s, OP_VERTEX_MERGE, TTR("Merge"), TTR("Merge the selected vertices at their center."), "mapping/vertex_merge");
	weld_distance = _spin(s, TTR("Weld Distance"), TTR("Vertices closer than this are welded."), 0.01, 0.0001, 100, 0.001);
	add_op_button(s, OP_VERTEX_WELD, TTR("Weld by Distance"), TTR("Merge selected vertices that are closer than the weld distance."));
	add_op_button(s, OP_VERTEX_CONNECT, TTR("Connect Path"), TTR("Cut a path of new edges through the selected vertices in the order they were selected. The cut between two vertices may cross several faces; it splits the edges it crosses."), "mapping/vertex_connect");
	add_op_button(s, OP_VERTEX_DISSOLVE, TTR("Dissolve"), TTR("Remove the vertices and merge their faces."), "mapping/dissolve");
	add_op_button(s, OP_VERTEX_BEVEL, TTR("Bevel"), TTR("Chamfer the vertices by Distance."), "mapping/vertex_bevel");
	add_op_button(s, OP_VERTEX_SNAP_TO_GRID, TTR("Snap to Grid"), TTR("Round the selected vertices to the grid."), "mapping/snap_to_grid");
	add_op_button(s, OP_VERTEX_SNAP_TO_LAST, TTR("Snap to Last Vertex"), TTR("Move the selected vertices onto the last selected one."), "mapping/snap_to_vertex");
	add_op_button(s, OP_VERTEX_WELD_UVS, TTR("Weld UVs"), TTR("Average the texture coordinates at the selected vertices."), "mapping/weld_uvs");
	add_op_button(s, OP_FACE_DELETE, TTR("Delete"), TTR("Delete the selected vertices and their faces."), "mapping/delete");

	s = sections[TOOL_EDGE];
	_header(s, TTR("Edges"));
	add_op_button(s, OP_EDGE_SPLIT, TTR("Split"), TTR("Insert a vertex at the middle of each selected edge."));
	add_op_button(s, OP_EDGE_CONNECT, TTR("Connect"), TTR("Cut faces through the midpoints of the selected edges."), "mapping/edge_connect");
	add_op_button(s, OP_EDGE_COLLAPSE, TTR("Collapse"), TTR("Collapse each edge to its midpoint."), "mapping/collapse");
	add_op_button(s, OP_EDGE_DISSOLVE, TTR("Dissolve"), TTR("Remove the edges and merge the faces on both sides."), "mapping/edge_dissolve");
	add_op_button(s, OP_EDGE_BEVEL, TTR("Bevel..."), TTR("Chamfer or round the edges, adjusting the width before applying."), "mapping/bevel");
	add_op_button(s, OP_EDGE_QUICK_BEVEL, TTR("Quick Bevel"), TTR("Bevel the edges at once by the grid step, with Segments, without the tool."), "mapping/quick_bevel");
	add_op_button(s, OP_EDGE_BRIDGE, TTR("Bridge..."), TTR("Connect two groups of open edges with faces, adjusting the shape before applying."), "mapping/bridge");
	add_op_button(s, OP_EDGE_EXTEND, TTR("Extend"), TTR("Extend open edges outward by Distance."), "mapping/extend");
	add_op_button(s, OP_EDGE_MERGE, TTR("Merge"), TTR("Weld two open edges together."));
	add_op_button(s, OP_EDGE_FILL_HOLE, TTR("Fill Hole"), TTR("Create a face in the open loop of the selected edge."), "mapping/fill_hole");
	add_op_button(s, OP_EDGE_ARCH, TTR("Arch"), TTR("Bend the edges into an arch of height Distance with Segments."), "mapping/arch");
	add_op_button(s, OP_EDGE_HARD, TTR("Hard Normals"), TTR("Make the edges sharp."), "mapping/hard_normals");
	add_op_button(s, OP_EDGE_SOFT, TTR("Soft Normals"), TTR("Make the edges smooth."), "mapping/soft_normals");
	add_op_button(s, OP_EDGE_DEFAULT, TTR("Default Normals"), TTR("Use the smoothing angle for the edges."), "mapping/default_normals");
	add_op_button(s, OP_EDGE_DELETE, TTR("Delete"), TTR("Delete the edges and their faces."), "mapping/edge_delete");
	add_op_button(s, OP_EDGE_SNAP_TO_EDGE, TTR("Snap Edge to Edge"), TTR("Move the first selected edge onto the second."), "mapping/snap_edge_to_edge");
	add_op_button(s, OP_EDGE_PATH_EXTRUDE, TTR("Extrude Along Path..."), TTR("Sweep the selected edges along a path you draw, into a new mesh."), "mapping/path_extrude");

	s = sections[TOOL_FACE];
	_header(s, TTR("Faces"));
	Label *face_help = memnew(Label);
	face_help->set_text(TTR("Hold Shift when you start moving faces to extrude them."));
	face_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	s->add_child(face_help);
	add_op_button(s, OP_FACE_EXTRUDE, TTR("Extrude"), TTR("Extrude the selected region by Distance."), "mapping/face_extrude");
	add_op_button(s, OP_FACE_INSET, TTR("Inset"), TTR("Inset the selected region by Distance."), "mapping/face_inset");
	add_op_button(s, OP_FACE_DELETE, TTR("Delete"), TTR("Delete the selected faces."), "mapping/delete");
	add_op_button(s, OP_FACE_DETACH, TTR("Detach"), TTR("Split the faces off so they no longer share vertices."), "mapping/detach");
	add_op_button(s, OP_FACE_EXTRACT, TTR("Extract to New Mesh"), TTR("Move the faces into a new node."), "mapping/extract");
	add_op_button(s, OP_FACE_COMBINE, TTR("Combine"), TTR("Merge adjacent faces into one polygon."), "mapping/combine");
	add_op_button(s, OP_FACE_COLLAPSE, TTR("Collapse"), TTR("Collapse each face to its center."), "mapping/face_collapse");
	add_op_button(s, OP_FACE_FLIP, TTR("Flip"), TTR("Reverse the facing of the faces."), "mapping/flip");
	add_op_button(s, OP_FACE_TRIANGULATE, TTR("Triangulate"), TTR("Split the faces into triangles."));
	slice_x = _spin(s, TTR("Slice X"), TTR("Cuts across the face for Quad Slice."), 1, 0, 64, 1);
	slice_y = _spin(s, TTR("Slice Y"), TTR("Cuts along the face for Quad Slice."), 1, 0, 64, 1);
	add_op_button(s, OP_FACE_QUAD_SLICE, TTR("Quad Slice"), TTR("Cut the faces into a grid."), "mapping/quad_slice");
	add_op_button(s, OP_FACE_SUBDIVIDE, TTR("Subdivide"), TTR("Split each face into quads around its center."));
	add_op_button(s, OP_FACE_SMOOTH, TTR("Subdivide Smooth"), TTR("Catmull-Clark subdivision of the faces."));
	add_op_button(s, OP_FACE_THICKEN, TTR("Thicken"), TTR("Give the faces a thickness of Distance."), "mapping/thicken");
	add_op_button(s, OP_FACE_DUPLICATE, TTR("Duplicate"), TTR("Copy the faces as a detached piece."));
	add_op_button(s, OP_FACE_SNAP_TO_GRID, TTR("Snap to Grid"), TTR("Round the face vertices to the grid."));
	add_op_button(s, OP_FACE_BRIDGE, TTR("Bridge Faces..."), TTR("Delete two groups of faces and connect the holes with a bridge."), "mapping/bridge_faces");
	_header(s, TTR("Copy and Paste"));
	add_op_button(s, OP_FACE_COPY, TTR("Copy Faces"), TTR("Copy the selected faces to the clipboard with their materials and texture mapping."), "mapping/face_copy");
	add_op_button(s, OP_FACE_PASTE, TTR("Paste Faces"), TTR("Add the copied faces to the edited mesh and select them."), "mapping/face_paste");
	paste_copies = _spin(s, TTR("Copies"), TTR("Number of copies Paste Special makes."), 1, 1, 1000, 1);
	paste_center_original = _check(s, TTR("Start at Center of Original"), TTR("The first copy goes where the faces were, the next ones add the offset and rotation. Off starts from the world origin."), true);
	paste_relative = _check(s, TTR("Relative to Last Copy"), TTR("Apply the offset and rotation in the space of the previous copy."), false);
	paste_group = _check(s, TTR("Group Copies"), TTR("Put the copies under one Paste Group node."), false);
	static const char *offset_names[3] = { TTRC("Offset X"), TTRC("Offset Y"), TTRC("Offset Z") };
	static const char *rotation_names[3] = { TTRC("Rotation X"), TTRC("Rotation Y"), TTRC("Rotation Z") };
	for (int i = 0; i < 3; i++) {
		paste_offset[i] = _spin(s, TTR(offset_names[i]), TTR("Added to the position of every copy, in meters."), 0, -100000, 100000, 0.0625);
	}
	for (int i = 0; i < 3; i++) {
		paste_rotation[i] = _spin(s, TTR(rotation_names[i]), TTR("Added to the rotation of every copy, in degrees."), 0, -360, 360, 1);
	}
	add_op_button(s, OP_FACE_PASTE_SPECIAL, TTR("Paste Special"), TTR("Make the copies, each in a new mesh, with the settings above."), "mapping/face_paste_special");

	s = sections[TOOL_CLIP];
	_header(s, TTR("Clipping Tool"));
	clip_keep = _options(s, TTR("Keep"), { TTR("Front"), TTR("Back"), TTR("Both") });
	clip_cap = _check(s, TTR("Cap New Surfaces"), TTR("Close the cut with new faces."), true);
	Label *clip_help = memnew(Label);
	clip_help->set_text(TTR("Drag a line in a 2D view across the selected meshes, then press Enter.\nShift+X cycles which side is kept."));
	clip_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	s->add_child(clip_help);
	add_op_button(s, OP_CLIP_APPLY, TTR("Apply Clip"), TTR("Cut the selected meshes with the clip plane."), "mapping/clip_apply");
	add_op_button(s, OP_CLIP_CYCLE_KEEP, TTR("Cycle Keep Mode"), TTR("Switch between keeping the front, back or both sides."), "mapping/clip_cycle");

	s = sections[TOOL_TEXTURE];
	_header(s, TTR("Texture"));
	Label *tex_help = memnew(Label);
	tex_help->set_text(TTR("Click faces to select them. Ctrl+right-click paints the active material, Alt+right-click wraps the selected face's texture onto a neighbor, Shift+right-click picks a face's material."));
	tex_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	s->add_child(tex_help);
	active_material = memnew(EditorResourcePicker);
	active_material->set_base_type("Material");
	active_material->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	active_material->set_accessibility_name(TTRC("Active Material"));
	s->add_child(active_material);
	palette = memnew(MappingMaterialPalette(this));
	s->add_child(palette);
	add_op_button(s, OP_TEXTURE_APPLY, TTR("Apply Material"), TTR("Assign the active material to the selected faces."), "mapping/apply_material");
	add_op_button(s, OP_TEXTURE_PICK, TTR("Pick Material"), TTR("Make the material of the first selected face active."));
	add_op_button(s, OP_SELECT_BY_MATERIAL, TTR("Select Same Material"), TTR("Select faces that use the material of the selected faces."));
	treat_as_one = _check(s, TTR("Treat as One"), TTR("Fit and justify the selected faces as one rectangle."), false);
	add_op_button(s, OP_TEXTURE_ALIGN_WORLD, TTR("Align to Grid"), TTR("World aligned projection (Hammer world alignment)."), "mapping/texture_align_grid");
	add_op_button(s, OP_TEXTURE_ALIGN_FACE, TTR("Align to Face"), TTR("Project in the plane of each face."), "mapping/texture_align_face");
	add_op_button(s, OP_TEXTURE_ALIGN_VIEW, TTR("Align to View"), TTR("Project from the 3D view camera."), "mapping/texture_align_view");
	fit_repeat_u = _spin(s, TTR("Fit Repeat U"), TTR("Times the texture repeats across the face when fitting."), 1, 0.01, 1000, 0.25);
	fit_repeat_v = _spin(s, TTR("Fit Repeat V"), TTR("Times the texture repeats along the face when fitting."), 1, 0.01, 1000, 0.25);
	add_op_button(s, OP_TEXTURE_FIT, TTR("Fit"), TTR("Fit the texture to the faces."), "mapping/texture_fit");
	HBoxContainer *justify = memnew(HBoxContainer);
	s->add_child(justify);
	VBoxContainer *justify_col = memnew(VBoxContainer);
	justify_col->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	justify->add_child(justify_col);
	add_op_button(justify_col, OP_TEXTURE_JUSTIFY_LEFT, TTR("Left"), TTR("Justify the texture to the left edge."), "mapping/texture_justify_left");
	add_op_button(justify_col, OP_TEXTURE_JUSTIFY_RIGHT, TTR("Right"), TTR("Justify the texture to the right edge."), "mapping/texture_justify_right");
	justify_col = memnew(VBoxContainer);
	justify_col->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	justify->add_child(justify_col);
	add_op_button(justify_col, OP_TEXTURE_JUSTIFY_TOP, TTR("Top"), TTR("Justify the texture to the top edge."), "mapping/texture_justify_top");
	add_op_button(justify_col, OP_TEXTURE_JUSTIFY_BOTTOM, TTR("Bottom"), TTR("Justify the texture to the bottom edge."), "mapping/texture_justify_bottom");
	add_op_button(s, OP_TEXTURE_JUSTIFY_CENTER, TTR("Center"), TTR("Center the texture on the faces."), "mapping/texture_justify_center");
	_header(s, TTR("Decals"));
	decal_place = _check(s, TTR("Place Decal on Click"), TTR("Click a face to add a Decal node lying on it, facing out of it. The active material's albedo texture is used."), false);
	decal_fit = _check(s, TTR("Fit Decal to Face"), TTR("Size the decal to the face instead of the size below."), false);
	decal_size = _spin(s, TTR("Decal Size"), TTR("Width and length of the decal in meters."), 1, 0.01, 100, 0.01);
	decal_depth = _spin(s, TTR("Decal Depth"), TTR("How far the decal reaches into and above the surface, in meters."), 0.25, 0.01, 10, 0.01);
	tex_scale_u = _spin(s, TTR("Scale U"), TTR("Meters per texel along U."), PolygonMesh::DEFAULT_TEXTURE_SCALE, 0.00001, 100, 0.00001);
	tex_scale_v = _spin(s, TTR("Scale V"), TTR("Meters per texel along V."), PolygonMesh::DEFAULT_TEXTURE_SCALE, 0.00001, 100, 0.00001);
	tex_offset_u = _spin(s, TTR("Offset U"), TTR("Texture offset in texels."), 0, -100000, 100000, 1);
	tex_offset_v = _spin(s, TTR("Offset V"), TTR("Texture offset in texels."), 0, -100000, 100000, 1);
	tex_rotation = _spin(s, TTR("Rotate By"), TTR("Degrees to rotate the texture when applying."), 0, -360, 360, 1);
	GridContainer *scale_steps = memnew(GridContainer);
	scale_steps->set_columns(2);
	s->add_child(scale_steps);
	VBoxContainer *scale_a = memnew(VBoxContainer);
	scale_a->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	scale_steps->add_child(scale_a);
	VBoxContainer *scale_b = memnew(VBoxContainer);
	scale_b->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	scale_steps->add_child(scale_b);
	add_op_button(scale_a, OP_TEXTURE_SCALE_U_UP, TTR("Scale U x2"), TTR("Double the texture scale along U (the texture gets bigger)."));
	add_op_button(scale_b, OP_TEXTURE_SCALE_U_DOWN, TTR("Scale U /2"), TTR("Halve the texture scale along U."));
	add_op_button(scale_a, OP_TEXTURE_SCALE_V_UP, TTR("Scale V x2"), TTR("Double the texture scale along V."));
	add_op_button(scale_b, OP_TEXTURE_SCALE_V_DOWN, TTR("Scale V /2"), TTR("Halve the texture scale along V."));
	add_op_button(s, OP_TEXTURE_SET_PARAMETERS, TTR("Apply Scale, Offset and Rotation"), TTR("Write the values above to the selected faces."));
	tex_shift_step = _spin(s, TTR("Shift Step"), TTR("Texels per shift button press."), 16, 1, 4096, 1);
	GridContainer *shift = memnew(GridContainer);
	shift->set_columns(2);
	s->add_child(shift);
	VBoxContainer *shift_a = memnew(VBoxContainer);
	shift_a->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	shift->add_child(shift_a);
	VBoxContainer *shift_b = memnew(VBoxContainer);
	shift_b->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	shift->add_child(shift_b);
	add_op_button(shift_a, OP_TEXTURE_SHIFT_LEFT, TTR("Shift Left"), TTR("Move the texture left by the shift step."));
	add_op_button(shift_b, OP_TEXTURE_SHIFT_RIGHT, TTR("Shift Right"), TTR("Move the texture right by the shift step."));
	add_op_button(shift_a, OP_TEXTURE_SHIFT_UP, TTR("Shift Up"), TTR("Move the texture up by the shift step."));
	add_op_button(shift_b, OP_TEXTURE_SHIFT_DOWN, TTR("Shift Down"), TTR("Move the texture down by the shift step."));
	tex_rotate_step = _spin(s, TTR("Rotate Step"), TTR("Degrees per rotate button press."), 90, 1, 180, 1);
	add_op_button(shift_a, OP_TEXTURE_ROTATE_CCW, TTR("Rotate CCW"), TTR("Rotate the texture counterclockwise."), "mapping/texture_rotate_ccw");
	add_op_button(shift_b, OP_TEXTURE_ROTATE_CW, TTR("Rotate CW"), TTR("Rotate the texture clockwise."), "mapping/texture_rotate_cw");
	add_op_button(s, OP_TEXTURE_WRAP, TTR("Wrap From Neighbor"), TTR("Continue the texture of an adjacent face across the shared edge."));
	add_op_button(s, OP_TEXTURE_GENERATE, TTR("Auto Unwrap"), TTR("Generate texture coordinates by normal groups."));
	hotspot_columns = _spin(s, TTR("Hotspot Columns"), TTR("Hotspot atlas columns. Each cell is one rectangle."), 4, 1, 64, 1);
	hotspot_rows = _spin(s, TTR("Hotspot Rows"), TTR("Hotspot atlas rows."), 4, 1, 64, 1);
	hotspot_rotation = _check(s, TTR("Allow Rotation"), TTR("Hotspot mapping may rotate a face's texture by 90 degrees to fit a rectangle better."), true);
	hotspot_use_active = _check(s, TTR("Use Active Material"), TTR("Apply the active material before hotspot mapping, so its rectangles are used."), false);
	add_op_button(s, OP_TEXTURE_HOTSPOT, TTR("Apply Hotspot"), TTR("Map each face onto the hotspot rectangle that best matches its shape. Uses the material's rectangles, else the grid above."), "mapping/texture_hotspot");
	add_op_button(s, OP_TEXTURE_EDIT_HOTSPOTS, TTR("Edit Hotspot Rectangles"), TTR("Draw the hotspot rectangles of the active material."));
	add_op_button(s, OP_TEXTURE_FAST, TTR("Fast Texture Tool"), TTR("Unwrap the selected faces into a rectangle of the active material."), "mapping/texture_fast");
	hotspot_editor = memnew(MappingHotspotEditor);
	panel->add_child(hotspot_editor);
	fast_texture = memnew(MappingFastTextureDialog);
	panel->add_child(fast_texture);
	_header(s, TTR("Find and Replace"));
	replace_material = memnew(EditorResourcePicker);
	replace_material->set_base_type("Material");
	replace_material->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	replace_material->set_accessibility_name(TTRC("Replacement Material"));
	s->add_child(replace_material);
	add_op_button(s, OP_REPLACE_MATERIAL, TTR("Replace in Scene"), TTR("Replace the active material with this one on every mapping mesh in the scene."));

	// Vertex paint (s&box VertexPaintTool.UI.cs).
	s = sections[TOOL_PAINT];
	_header(s, TTR("Vertex Paint"));
	paint_mode = _options(s, TTR("Paint"), { TTR("Color"), TTR("Blend") });
	paint_mode->set_tooltip_text(TTR("Color paints the vertex color. Blend paints material layer weights."));
	paint_mode->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::update_brush_ui).unbind(1));
	paint_color_row = memnew(HBoxContainer);
	s->add_child(paint_color_row);
	Label *color_label = memnew(Label);
	color_label->set_text(TTR("Color"));
	color_label->set_h_size_flags(Control::SIZE_EXPAND_FILL);
	paint_color_row->add_child(color_label);
	paint_color = memnew(ColorPickerButton);
	paint_color->set_custom_minimum_size(Size2(88, 24) * EDSCALE);
	paint_color->set_accessibility_name(TTRC("Paint Color"));
	paint_color->set_tooltip_text(TTR("Choose the vertex paint color. Ctrl+right-click or Shift+click a mesh to sample it."));
	paint_color->set_edit_alpha(false);
	// Default vertex color written into the mesh, not a UI color.
	paint_color->set_pick_color(Color(0.9, 0.25, 0.1));
	paint_color_row->add_child(paint_color);
	paint_blend_box = memnew(VBoxContainer);
	s->add_child(paint_blend_box);
	paint_layer = _options(paint_blend_box, TTR("Layer"), { TTR("Layer 1 (R)"), TTR("Layer 2 (G)"), TTR("Layer 3 (B)"), TTR("Layer 4 (A)") });
	paint_layer->select(1);
	paint_layer_only = _check(paint_blend_box, TTR("Only This Layer"), TTR("Change only this layer's weight and leave the others as they are.\nOff paints this layer to full weight and the others toward zero."), false);

	_header(s, TTR("Fill"));
	fill_mode = _options(s, TTR("Fill Mode"), { TTR("Flood"), TTR("Noise"), TTR("Occlusion"), TTR("Curvature") });
	fill_mode->set_tooltip_text(TTR("Flood paints everything evenly. Noise paints patches. Occlusion paints corners and creases. Curvature paints convex edges (wear)."));
	fill_mode->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::update_brush_ui).unbind(1));
	fill_noise_box = memnew(VBoxContainer);
	s->add_child(fill_noise_box);
	fill_noise_scale = _spin(fill_noise_box, TTR("Noise Scale"), TTR("Size of the noise pattern in meters. Larger values make bigger patches."), 1, 0.05, 100, 0.05);
	fill_noise_seed = _spin(fill_noise_box, TTR("Noise Seed"), TTR("Change to get a different pattern."), 0, 0, 100, 1);
	fill_noise_contrast = _spin(fill_noise_box, TTR("Noise Contrast"), TTR("Sharpens the transition between painted and unpainted areas."), 0.25, 0, 1, 0.01);
	fill_occlusion_box = memnew(VBoxContainer);
	s->add_child(fill_occlusion_box);
	fill_occlusion_radius = _spin(fill_occlusion_box, TTR("Occlusion Radius"), TTR("Corner size in meters: geometry closer than this counts as occlusion."), 1.6, 0.05, 100, 0.05);
	fill_curvature_box = memnew(VBoxContainer);
	s->add_child(fill_curvature_box);
	fill_curvature_angle = _spin(fill_curvature_box, TTR("Curvature Angle"), TTR("Edges bending at least this many degrees are fully painted, shallower bends fade out."), 45, 5, 180, 1);
	add_op_button(s, OP_PAINT_FILL, TTR("Fill"), TTR("Fill the selected meshes, or the limited elements, with the paint color or layer."), "mapping/paint_fill");
	add_op_button(s, OP_PAINT_INVERT, TTR("Invert"), TTR("Invert the colors or blend weights of the selected meshes, or the limited elements."), "mapping/paint_invert");
	add_op_button(s, OP_PAINT_RESET, TTR("Reset"), TTR("Reset colors to white or blends to the first layer."), "mapping/paint_reset");

	// Displacement (s&box DisplacementTool.UI.cs).
	s = sections[TOOL_DISPLACE];
	_header(s, TTR("Displacement"));
	displace_mode = _options(s, TTR("Brush"), { TTR("Raise"), TTR("Lower"), TTR("Smooth"), TTR("Flatten"), TTR("Pinch"), TTR("Move"), TTR("Noise") });
	displace_mode->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::update_brush_ui).unbind(1));
	displace_normal = _options(s, TTR("Direction"), { TTR("Average Normal"), TTR("Stroke Normal"), TTR("World X"), TTR("World Y"), TTR("World Z"), TTR("View") });
	displace_normal->set_tooltip_text(TTR("Average Normal: the vertex normals under the brush.\nStroke Normal: the face normal where the stroke started.\nWorld X/Y/Z: a fixed axis.\nView: toward the camera."));
	displace_flatten = _options(s, TTR("Flatten"), { TTR("Both Sides"), TTR("Raise Only"), TTR("Lower Only") });
	displace_flatten->set_tooltip_text(TTR("Which vertices flatten toward the plane under the stroke start."));

	VBoxContainer *brush_box = memnew(VBoxContainer);
	panel->add_child(brush_box);
	_header(brush_box, TTR("Brush"));
	brush_radius = _spin(brush_box, TTR("Radius"), TTR("Brush radius in meters. Shift+middle-drag in the viewport to adjust."), 1, 0.01, 1000, 0.05);
	brush_strength = _spin(brush_box, TTR("Strength"), TTR("How strongly each dab paints or displaces. Ctrl+middle-drag up and down to adjust."), 0.5, 0, 1, 0.01);
	brush_hardness = _spin(brush_box, TTR("Hardness"), TTR("Falloff of the brush: 0 fades linearly from the center, 1 is a hard edge. Ctrl+middle-drag sideways to adjust."), 0.5, 0, 1, 0.01);
	brush_limit = _options(brush_box, TTR("Paint On"), { TTR("Everything"), TTR("Selected Objects"), TTR("Selected Faces"), TTR("Selected Edges"), TTR("Selected Vertices") });
	brush_limit->set_tooltip_text(TTR("Controls what the brush can change. Element limits use the faces, edges or vertices selected before switching to the brush.\nShift+right-click adds a face or object."));
	brush_limit->select(BRUSH_LIMIT_OBJECTS);
	brush_limit->connect(SceneStringName(item_selected), callable_mp(this, &MappingEditorPlugin::update_brush_ui).unbind(1));
	brush_limit_label = memnew(Label);
	brush_limit_label->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	brush_limit_label->set_theme_type_variation("HeaderSmall");
	brush_box->add_child(brush_limit_label);
	brush_limit_material = _check(brush_box, TTR("Active Material Only"), TTR("Only change faces that use the active material (Texture tool)."), false);
	brush_backfacing = _check(brush_box, TTR("Paint Backfaces"), TTR("Also change vertices on faces turned away from the brush."), false);
	brush_scale_distance = _check(brush_box, TTR("Scale With Distance"), TTR("Scale the radius with camera distance so the brush keeps its size on screen."), false);
	brush_show_vertices = _check(brush_box, TTR("Show Vertices"), TTR("Mark the vertices the brush can reach."), true);
	Label *brush_help = memnew(Label);
	brush_help->set_text(TTR("Drag to paint or sculpt. Ctrl erases, lowers or reverses pinch; Shift smooths while sculpting. Shift+click or Ctrl+right-click samples the color."));
	brush_help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	brush_box->add_child(brush_help);
	update_brush_ui();

	status = memnew(Label);
	status->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	panel->add_child(status);
}

MappingEditorPlugin::MappingEditorPlugin() {
	singleton = this;
	gizmo_plugin.instantiate(this);
	brush.instantiate();

	// Plain M is Ruler Mode in the 3D editor.
	ED_SHORTCUT("mapping/toggle", TTRC("Toggle Mapping"), KeyModifierMask::SHIFT | Key::M);
	ED_SHORTCUT("mapping/hammer_layout", TTRC("Hammer Viewport Layout"), KeyModifierMask::SHIFT | Key::L);
	ED_SHORTCUT("mapping/grid_smaller", TTRC("Smaller Grid"), Key::BRACKETLEFT);
	ED_SHORTCUT("mapping/grid_larger", TTRC("Larger Grid"), Key::BRACKETRIGHT);
	// s&box: 1 vertex, 2 edge, 3 face, 4 object, 5 paint. Physical keys stay distinct from
	// emulated numpad navigation.
	ED_SHORTCUT("mapping/tool_vertex", TTRC("Vertex Tool"), Key::KEY_1, true);
	ED_SHORTCUT("mapping/tool_edge", TTRC("Edge Tool"), Key::KEY_2, true);
	ED_SHORTCUT("mapping/tool_face", TTRC("Face Tool"), Key::KEY_3, true);
	ED_SHORTCUT("mapping/tool_object", TTRC("Object Tool"), Key::KEY_4, true);
	ED_SHORTCUT("mapping/tool_paint", TTRC("Vertex Paint Tool"), Key::KEY_5, true);
	ED_SHORTCUT("mapping/tool_displace", TTRC("Displacement Tool"), Key::KEY_6, true);
	ED_SHORTCUT("mapping/tool_texture", TTRC("Texture Tool"), Key::KEY_7, true);
	ED_SHORTCUT("mapping/tool_block", TTRC("Block Tool"), KeyModifierMask::SHIFT | Key::B);
	ED_SHORTCUT("mapping/tool_clip", TTRC("Clipping Tool"), KeyModifierMask::SHIFT | Key::X);

	ED_SHORTCUT("mapping/select_all", TTRC("Select All Elements"), KeyModifierMask::CMD_OR_CTRL | Key::A);
	ED_SHORTCUT("mapping/invert_selection", TTRC("Invert Selection"), KeyModifierMask::CMD_OR_CTRL | Key::I);
	ED_SHORTCUT_ARRAY("mapping/grow_selection", TTRC("Grow Selection"), { int32_t(Key::KP_ADD), int32_t(KeyModifierMask::CMD_OR_CTRL | Key::PERIOD) });
	ED_SHORTCUT_ARRAY("mapping/shrink_selection", TTRC("Shrink Selection"), { int32_t(Key::KP_SUBTRACT), int32_t(KeyModifierMask::CMD_OR_CTRL | Key::COMMA) });
	ED_SHORTCUT("mapping/select_loop", TTRC("Select Loop"), Key::L);
	ED_SHORTCUT("mapping/select_ring", TTRC("Select Ring"), Key::G);
	ED_SHORTCUT("mapping/select_connected", TTRC("Select Connected"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::L);
	ED_SHORTCUT("mapping/select_ribs", TTRC("Select Ribs"), KeyModifierMask::CMD_OR_CTRL | Key::G);
	ED_SHORTCUT("mapping/select_path", TTRC("Select Shortest Path"), KeyModifierMask::CMD_OR_CTRL | Key::L);
	ED_SHORTCUT("mapping/select_by_normal", TTRC("Select by Normal"), KeyModifierMask::ALT | Key::G);
	ED_SHORTCUT("mapping/texture_fast", TTRC("Fast Texture Tool"), KeyModifierMask::CMD_OR_CTRL | Key::G);
	ED_SHORTCUT("mapping/hide", TTRC("Hide Selected Faces"), Key::H);
	ED_SHORTCUT("mapping/unhide_all", TTRC("Unhide All Faces"), Key::U);
	ED_SHORTCUT("mapping/vertex_merge", TTRC("Merge Vertices"), Key::M);
	ED_SHORTCUT("mapping/vertex_connect", TTRC("Connect Vertex Path"), Key::V);
	ED_SHORTCUT("mapping/dissolve", TTRC("Dissolve"), Key::BACKSPACE);
	ED_SHORTCUT("mapping/bevel", TTRC("Bevel"), KeyModifierMask::ALT | Key::F);
	ED_SHORTCUT("mapping/vertex_bevel", TTRC("Bevel Vertices"), KeyModifierMask::ALT | Key::F);
	ED_SHORTCUT("mapping/snap_to_grid", TTRC("Snap Selection to Grid"), KeyModifierMask::CMD_OR_CTRL | Key::B);
	ED_SHORTCUT("mapping/snap_to_vertex", TTRC("Snap to Last Selected Vertex"), Key::B);
	ED_SHORTCUT("mapping/edge_connect", TTRC("Connect Edges"), Key::V);
	ED_SHORTCUT("mapping/edge_dissolve", TTRC("Dissolve Edges"), Key::BACKSPACE);
	ED_SHORTCUT("mapping/collapse", TTRC("Collapse"), KeyModifierMask::SHIFT | Key::O);
	ED_SHORTCUT("mapping/face_collapse", TTRC("Collapse Faces"), KeyModifierMask::SHIFT | Key::O);
	ED_SHORTCUT("mapping/bridge", TTRC("Bridge Edges"), Key::B);
	ED_SHORTCUT("mapping/extend", TTRC("Extend Edges"), Key::N);
	ED_SHORTCUT("mapping/fill_hole", TTRC("Fill Hole"), Key::P);
	ED_SHORTCUT("mapping/arch", TTRC("Arch Edges"), Key::Y);
	ED_SHORTCUT("mapping/hard_normals", TTRC("Hard Normals"), Key::H);
	ED_SHORTCUT("mapping/soft_normals", TTRC("Soft Normals"), Key::J);
	ED_SHORTCUT("mapping/default_normals", TTRC("Default Normals"), Key::K);
	ED_SHORTCUT("mapping/edge_delete", TTRC("Delete Edges"), Key::KEY_DELETE);
	ED_SHORTCUT("mapping/edge_cut", TTRC("Edge Cut Tool"), Key::C);
	ED_SHORTCUT("mapping/path_extrude", TTRC("Extrude Along Path"), KeyModifierMask::ALT | Key::X);
	ED_SHORTCUT("mapping/snap_edge_to_edge", TTRC("Snap Edge to Edge"), Key::I);
	ED_SHORTCUT("mapping/bridge_faces", TTRC("Bridge Faces"), KeyModifierMask::ALT | Key::B);
	ED_SHORTCUT("mapping/face_extrude", TTRC("Extrude Faces"), KeyModifierMask::SHIFT | Key::E);
	ED_SHORTCUT("mapping/face_inset", TTRC("Inset Faces"), KeyModifierMask::SHIFT | Key::I);
	ED_SHORTCUT("mapping/delete", TTRC("Delete Selection"), Key::KEY_DELETE);
	ED_SHORTCUT("mapping/detach", TTRC("Detach Faces"), Key::N);
	ED_SHORTCUT("mapping/extract", TTRC("Extract Faces to New Mesh"), KeyModifierMask::ALT | Key::N);
	ED_SHORTCUT("mapping/combine", TTRC("Combine Faces"), Key::BACKSPACE);
	ED_SHORTCUT("mapping/flip", TTRC("Flip Faces"), KeyModifierMask::ALT | Key::F);
	ED_SHORTCUT("mapping/workplane_set", TTRC("Set Work Plane From Face"), KeyModifierMask::SHIFT | Key::Q);
	ED_SHORTCUT("mapping/workplane_reset", TTRC("Reset Work Plane"), KeyModifierMask::ALT | KeyModifierMask::SHIFT | Key::Q);
	ED_SHORTCUT("mapping/quad_slice", TTRC("Quad Slice"), KeyModifierMask::CMD_OR_CTRL | Key::D);
	ED_SHORTCUT("mapping/apply_material", TTRC("Apply Active Material"), KeyModifierMask::SHIFT | Key::T);
	ED_SHORTCUT("mapping/texture_align_grid", TTRC("Align Texture to Grid"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::T);
	ED_SHORTCUT("mapping/texture_align_face", TTRC("Align Texture to Face"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::F);
	ED_SHORTCUT("mapping/texture_align_view", TTRC("Align Texture to View"), Key::V);
	ED_SHORTCUT("mapping/texture_fit", TTRC("Fit Texture"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::KP_PERIOD);
	ED_SHORTCUT("mapping/texture_justify_left", TTRC("Justify Texture Left"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::KP_4);
	ED_SHORTCUT("mapping/texture_justify_right", TTRC("Justify Texture Right"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::KP_6);
	ED_SHORTCUT("mapping/texture_justify_top", TTRC("Justify Texture Top"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::KP_8);
	ED_SHORTCUT("mapping/texture_justify_bottom", TTRC("Justify Texture Bottom"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::KP_2);
	ED_SHORTCUT("mapping/texture_justify_center", TTRC("Justify Texture Center"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::SHIFT | Key::KP_5);
	ED_SHORTCUT("mapping/texture_rotate_cw", TTRC("Rotate Texture Clockwise"), KeyModifierMask::ALT | Key::S);
	ED_SHORTCUT("mapping/texture_rotate_ccw", TTRC("Rotate Texture Counterclockwise"), KeyModifierMask::ALT | Key::Q);
	ED_SHORTCUT("mapping/texture_hotspot", TTRC("Apply Hotspot"), KeyModifierMask::ALT | Key::H);
	ED_SHORTCUT("mapping/paint_fill", TTRC("Fill Vertex Paint"), Key::BACKSPACE);
	ED_SHORTCUT("mapping/paint_invert", TTRC("Invert Vertex Paint"), KeyModifierMask::SHIFT | Key::BACKSPACE);
	ED_SHORTCUT("mapping/paint_reset", TTRC("Reset Vertex Paint"), KeyModifierMask::CMD_OR_CTRL | Key::BACKSPACE);
	ED_SHORTCUT("mapping/merge_meshes", TTRC("Merge Meshes"), Key::M);
	ED_SHORTCUT("mapping/separate", TTRC("Separate Islands"), KeyModifierMask::ALT | Key::N);
	ED_SHORTCUT("mapping/center_origin", TTRC("Center Origin"), Key::END);
	ED_SHORTCUT("mapping/set_origin_to_pivot", TTRC("Set Origin To Pivot"), KeyModifierMask::CMD_OR_CTRL | Key::D);
	// s&box: T pivot, Shift+Y resize. Both take the keys the 3D editor uses for local space and the
	// XZ lock while mapping is on.
	ED_SHORTCUT("mapping/move_pivot", TTRC("Pivot Mode"), Key::T);
	ED_SHORTCUT("mapping/move_resize", TTRC("Resize Mode"), KeyModifierMask::SHIFT | Key::Y);
	ED_SHORTCUT("mapping/move_shear", TTRC("Shear Mode"), KeyModifierMask::SHIFT | Key::U);
	ED_SHORTCUT("mapping/pivot_previous", TTRC("Previous Pivot"), KeyModifierMask::SHIFT | Key::BRACKETLEFT);
	ED_SHORTCUT("mapping/pivot_next", TTRC("Next Pivot"), KeyModifierMask::SHIFT | Key::BRACKETRIGHT);
	ED_SHORTCUT("mapping/pivot_clear", TTRC("Clear Pivot"), Key::HOME);
	ED_SHORTCUT("mapping/pivot_center", TTRC("Center Pivot"), KeyModifierMask::CMD_OR_CTRL | Key::HOME);
	ED_SHORTCUT("mapping/pivot_world_origin", TTRC("Pivot To World Origin"), KeyModifierMask::CMD_OR_CTRL | Key::END);
	ED_SHORTCUT("mapping/flip_horizontal", TTRC("Mirror X"), KeyModifierMask::CMD_OR_CTRL | Key::L);
	ED_SHORTCUT("mapping/flip_vertical", TTRC("Mirror Y"), KeyModifierMask::CMD_OR_CTRL | Key::I);
	ED_SHORTCUT("mapping/align_to_normal", TTRC("Align to Closest Normal"), KeyModifierMask::CMD_OR_CTRL | Key::KP_3);
	ED_SHORTCUT("mapping/mirror_copy", TTRC("Mirror Copy Tool"), KeyModifierMask::SHIFT | Key::F);
	ED_SHORTCUT("mapping/select_similar", TTRC("Select Similar"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::ALT | Key::O);
	ED_SHORTCUT("mapping/quick_bevel", TTRC("Quick Bevel"), Key::F);
	ED_SHORTCUT("mapping/face_copy", TTRC("Copy Faces"), KeyModifierMask::CMD_OR_CTRL | Key::C);
	ED_SHORTCUT("mapping/face_paste", TTRC("Paste Faces"), KeyModifierMask::CMD_OR_CTRL | Key::V);
	ED_SHORTCUT("mapping/face_paste_special", TTRC("Paste Special Faces"), KeyModifierMask::CMD_OR_CTRL | KeyModifierMask::ALT | Key::V);
	ED_SHORTCUT("mapping/weld_uvs", TTRC("Weld UVs"), KeyModifierMask::CMD_OR_CTRL | Key::F);
	ED_SHORTCUT("mapping/thicken", TTRC("Thicken Faces"), Key::G);
	ED_SHORTCUT("mapping/toggle_selection_bounds", TTRC("Toggle Selection Bounds"), Key::SLASH);
	ED_SHORTCUT_ARRAY("mapping/clip_apply", TTRC("Apply Clip"), { int32_t(Key::ENTER), int32_t(Key::KP_ENTER), int32_t(Key::SPACE) });
	ED_SHORTCUT("mapping/clip_cycle", TTRC("Cycle Clip Mode"), KeyModifierMask::SHIFT | Key::X);

	toggle = memnew(Button);
	toggle->set_theme_type_variation(SceneStringName(FlatButton));
	toggle->set_text(TTR("Mapping"));
	toggle->set_toggle_mode(true);
	toggle->set_tooltip_text(TTR("Hammer-style level mapping: draw blocks, edit vertices, edges and faces, clip and texture."));
	// The shortcut is shown in the tooltip only; forward_3d_gui_input() handles it.
	toggle->set_shortcut(ED_GET_SHORTCUT("mapping/toggle"));
	toggle->set_process_shortcut_input(false);
	toggle->connect(SceneStringName(theme_changed), callable_mp(this, &MappingEditorPlugin::_update_theme));
	toggle->connect(SceneStringName(toggled), callable_mp(this, &MappingEditorPlugin::toggled));
	add_control_to_container(CONTAINER_SPATIAL_EDITOR_MENU, toggle);

	layout_button = memnew(Button);
	layout_button->set_theme_type_variation(SceneStringName(FlatButton));
	layout_button->set_tooltip_text(TTR("Hammer layout: perspective, top, front and side views."));
	layout_button->set_accessibility_name(TTRC("Hammer Viewport Layout"));
	layout_button->set_shortcut(ED_GET_SHORTCUT("mapping/hammer_layout"));
	layout_button->set_shortcut_in_tooltip(true);
	layout_button->set_process_shortcut_input(false);
	layout_button->connect(SceneStringName(pressed), callable_mp(this, &MappingEditorPlugin::apply_hammer_layout));
	add_control_to_container(CONTAINER_SPATIAL_EDITOR_MENU, layout_button);
	layout_button->hide();

	_build_ui();
	set_tool(TOOL_OBJECT);
}

MappingEditorPlugin::~MappingEditorPlugin() {
	if (export_dialog) {
		export_dialog->queue_free();
		export_dialog = nullptr;
	}
	if (import_dialog) {
		import_dialog->queue_free();
		import_dialog = nullptr;
	}
	if (singleton == this) {
		singleton = nullptr;
	}
}
