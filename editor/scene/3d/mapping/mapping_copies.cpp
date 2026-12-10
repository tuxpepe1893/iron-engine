// Mapping editor copies: select similar meshes, the face clipboard with Paste Special, and the
// mirror tool.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (ObjectSelection.cs SelectSimilar, FaceTool.UI.cs, MirrorTool.cs, MirrorTool.UI.cs) and
// engine/Sandbox.Tools/Scene/ScenePasteSpecialDialog.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "editor/themes/editor_scale.h"
#include "scene/3d/camera_3d.h"
#include "scene/gui/check_box.h"
#include "scene/gui/label.h"
#include "scene/gui/spin_box.h"
#include "servers/display/display_server.h"

// Every mapping mesh under p_root, p_root included.
static void _collect_meshes(Node *p_root, Vector<PolygonMeshInstance3D *> &r_meshes) {
	PolygonMeshInstance3D *mesh = Object::cast_to<PolygonMeshInstance3D>(p_root);
	if (mesh && mesh->get_polygon_mesh().is_valid()) {
		r_meshes.push_back(mesh);
	}
	for (int i = 0; i < p_root->get_child_count(); i++) {
		_collect_meshes(p_root->get_child(i), r_meshes);
	}
}

// ---------------------------------------------------------------------------
// Select similar (s&box mesh.select-similar, Ctrl+Alt+O): meshes with the same counts of vertices,
// edges and faces as a selected one. Face selections go through OP_SELECT_SIMILAR in the element
// tools, which matches faces by area. Node selection is not part of the undo history.

void MappingEditorPlugin::select_similar_meshes() {
	Vector<PolygonMeshInstance3D *> selected = get_selected_meshes();
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (selected.is_empty() || !root) {
		status->set_text(TTR("Select a mapping mesh first."));
		return;
	}
	HashSet<Vector3i> keys;
	for (PolygonMeshInstance3D *n : selected) {
		keys.insert(MappingSelection::get_topology_key(n->get_polygon_mesh()));
	}
	Vector<PolygonMeshInstance3D *> all;
	_collect_meshes(root, all);
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	for (PolygonMeshInstance3D *m : all) {
		if (m->is_visible_in_tree() && keys.has(MappingSelection::get_topology_key(m->get_polygon_mesh()))) {
			selection->add_node(m);
		}
	}
}

// ---------------------------------------------------------------------------
// Face clipboard (s&box editor.copy, editor.paste, mesh.paste.special)

void MappingEditorPlugin::copy_faces() {
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces = get_selected_faces();
	if (!node || node->get_polygon_mesh().is_null() || faces.is_empty() || !(tool == TOOL_FACE || tool == TOOL_TEXTURE)) {
		status->set_text(TTR("Select faces to copy first."));
		return;
	}
	DisplayServer::get_singleton()->clipboard_set(MappingFaceClipboard::from_faces(node->get_polygon_mesh(), faces).to_text());
	status->set_text(vformat(TTR("Copied %d faces."), faces.size()));
}

void MappingEditorPlugin::paste_faces(bool p_special) {
	MappingFaceClipboard clipboard;
	PolygonMeshInstance3D *node = get_edited();
	if (!MappingFaceClipboard::from_text(DisplayServer::get_singleton()->clipboard_get(), clipboard) || !node || node->get_polygon_mesh().is_null() || !(tool == TOOL_FACE || tool == TOOL_TEXTURE)) {
		status->set_text(TTR("Copy faces first, then select a mapping mesh in the Face tool to paste them."));
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	if (!p_special) {
		// The faces go into the edited mesh where they were copied from, and become the selection.
		Array before = mesh_state(mesh);
		Vector<int> added = clipboard.paste_into(mesh);
		mesh->changed();
		commit_mesh_change(node, before, TTR("Paste Faces"));
		select_faces(added);
		return;
	}
	MappingFaceClipboard::PasteSpecial options;
	options.copies = int(paste_copies->get_value());
	options.center_original = paste_center_original->is_pressed();
	options.relative_to_last = paste_relative->is_pressed();
	options.group = paste_group->is_pressed();
	for (int i = 0; i < 3; i++) {
		options.offset[i] = paste_offset[i]->get_value();
		options.rotation[i] = paste_rotation[i]->get_value();
	}
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	Node3D *root_3d = Object::cast_to<Node3D>(root);
	Vector3 center = clipboard.get_center();
	Vector<Transform3D> placements = MappingFaceClipboard::copy_transforms(options, node->get_global_transform(), center);
	Transform3D to_root = root_3d ? root_3d->get_global_transform().affine_inverse() : Transform3D();
	Node3D *group = nullptr;
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(vformat(TTR("Paste Special Faces (%d copies)"), options.copies), UndoRedo::MERGE_DISABLE, root);
	if (options.group) {
		group = memnew(Node3D);
		group->set_name("Paste Group");
		ur->add_do_method(root, "add_child", group, true);
		ur->add_do_method(group, "set_owner", root);
		ur->add_do_reference(group);
		ur->add_undo_method(root, "remove_child", group);
	}
	Vector<Node *> created;
	for (int i = 0; i < options.copies; i++) {
		PolygonMeshInstance3D *copy = memnew(PolygonMeshInstance3D);
		copy->set_name("Pasted Mesh");
		Ref<PolygonMesh> copy_mesh;
		copy_mesh.instantiate();
		clipboard.paste_into(copy_mesh, -center);
		copy->set_polygon_mesh(copy_mesh);
		Node *parent = group ? group : root;
		ur->add_do_method(parent, "add_child", copy, true);
		ur->add_do_method(copy, "set_transform", to_root * placements[i]);
		ur->add_do_method(copy, "set_owner", root);
		ur->add_do_reference(copy);
		ur->add_undo_method(parent, "remove_child", copy);
		created.push_back(group ? group : copy);
	}
	ur->commit_action();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	for (Node *n : created) {
		selection->add_node(n);
	}
}

// ---------------------------------------------------------------------------
// Mirror tool (s&box MirrorTool, Shift+F)

// A copy of p_mesh with only p_faces left.
static Ref<PolygonMesh> faces_only(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces) {
	Ref<PolygonMesh> part = p_mesh->duplicate_mesh();
	HashSet<int> keep;
	for (int f : p_faces) {
		keep.insert(f);
	}
	Vector<int> drop;
	for (int f = 0; f < part->get_face_count(); f++) {
		if (!keep.has(f)) {
			drop.push_back(f);
		}
	}
	part->remove_faces(drop);
	return part;
}

// The selected top nodes that are, or hold, mapping meshes: meshes and the groups around them.
Vector<Node3D *> MappingEditorPlugin::get_mirror_roots() const {
	Vector<Node3D *> roots;
	for (Node *n : EditorNode::get_singleton()->get_editor_selection()->get_top_selected_node_list()) {
		Vector<PolygonMeshInstance3D *> meshes;
		_collect_meshes(n, meshes);
		if (Node3D *node = Object::cast_to<Node3D>(n); node && !meshes.is_empty()) {
			roots.push_back(node);
		}
	}
	return roots;
}

bool MappingEditorPlugin::start_mirror() {
	mirror_sources.clear();
	PolygonMeshInstance3D *node = get_edited();
	Vector<int> faces = get_selected_faces();
	if ((tool == TOOL_FACE || tool == TOOL_TEXTURE) && node && node->get_polygon_mesh().is_valid() && !faces.is_empty()) {
		// Selected faces: the mirrored copy is a new mesh of just those faces.
		mirror_sources.push_back({ faces_only(node->get_polygon_mesh(), faces), node->get_global_transform() });
	} else {
		for (Node3D *selected : get_mirror_roots()) {
			Vector<PolygonMeshInstance3D *> subtree;
			_collect_meshes(selected, subtree);
			for (PolygonMeshInstance3D *m : subtree) {
				mirror_sources.push_back({ m->get_polygon_mesh(), m->get_global_transform() });
			}
		}
	}
	if (mirror_sources.is_empty()) {
		status->set_text(TTR("Select the meshes or faces to mirror first."));
		return false;
	}
	modal.begin_mirror();
	return true;
}

bool MappingEditorPlugin::get_mirror_plane(Plane &r_plane) const {
	const Vector<Vector3> &points = modal.get_points();
	if (points.size() == 2) {
		return MappingModalTool::get_mirror_plane(modal.get_mirror_normal(), points[0], points[1], r_plane);
	}
	return points.size() == 1 && modal_hover_valid && MappingModalTool::get_mirror_plane(modal.get_mirror_normal(), points[0], modal_hover, r_plane);
}

// A mirrored copy of p_original and of its Node3D descendants. The copies keep their parent's
// space: p_parent_global is the world transform their parent has once placed.
static void _mirror_subtree(Node3D *p_original, Node3D *p_copy, const Plane &p_plane, const Transform3D &p_parent_global) {
	Transform3D global = MappingModalTool::mirror_transform(p_original->get_global_transform(), p_plane);
	p_copy->set_transform(p_parent_global.affine_inverse() * global);
	PolygonMeshInstance3D *mapping_mesh = Object::cast_to<PolygonMeshInstance3D>(p_copy);
	if (mapping_mesh && mapping_mesh->get_polygon_mesh().is_valid()) {
		Ref<PolygonMesh> mesh = mapping_mesh->get_polygon_mesh()->duplicate_mesh();
		mesh->apply_transform(Transform3D(Basis::from_scale(Vector3(-1, 1, 1)), Vector3()));
		mapping_mesh->set_polygon_mesh(mesh);
	}
	for (int i = 0; i < MIN(p_original->get_child_count(), p_copy->get_child_count()); i++) {
		Node3D *child = Object::cast_to<Node3D>(p_original->get_child(i));
		Node3D *child_copy = Object::cast_to<Node3D>(p_copy->get_child(i));
		if (child && child_copy) {
			_mirror_subtree(child, child_copy, p_plane, global);
		}
	}
}

void MappingEditorPlugin::apply_mirror(const Plane &p_plane) {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	PolygonMeshInstance3D *edited = get_edited();
	Vector<int> faces = get_selected_faces();
	if (!root) {
		return;
	}
	if ((tool == TOOL_FACE || tool == TOOL_TEXTURE) && edited && !faces.is_empty()) {
		// The selected faces become a new mesh (add_mesh_node is undoable and selects it).
		Ref<PolygonMesh> part = faces_only(edited->get_polygon_mesh(), faces);
		part->remove_unused_vertices();
		part->cleanup_unused_materials();
		part->apply_transform(Transform3D(Basis::from_scale(Vector3(-1, 1, 1)), Vector3()));
		add_mesh_node(part, MappingModalTool::mirror_transform(edited->get_global_transform(), p_plane), edited->get_name());
		return;
	}
	Vector<Node3D *> nodes = get_mirror_roots();
	if (nodes.is_empty()) {
		return;
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Mirror Selection"), UndoRedo::MERGE_DISABLE, nodes[0]);
	Vector<Node *> copies;
	for (Node3D *n : nodes) {
		Node3D *copy = Object::cast_to<Node3D>(n->duplicate());
		if (!copy) {
			continue;
		}
		Node3D *parent = Object::cast_to<Node3D>(n->get_parent());
		_mirror_subtree(n, copy, p_plane, parent ? parent->get_global_transform() : Transform3D());
		ur->add_do_method(n->get_parent(), "add_child", copy, true);
		ur->add_do_method(n->get_parent(), "move_child", copy, n->get_index() + 1);
		ur->add_do_method(copy, "set_owner", root);
		// duplicate() leaves the descendants without an owner, so they would not show or be saved.
		for (Variant descendant : copy->find_children("*", "", true, false)) {
			ur->add_do_method(Object::cast_to<Node>(descendant), "set_owner", root);
		}
		ur->add_do_reference(copy);
		ur->add_undo_method(n->get_parent(), "remove_child", copy);
		copies.push_back(copy);
	}
	ur->commit_action();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	for (Node *c : copies) {
		selection->add_node(c);
	}
}

static void _mirror_line(Control *p_overlay, Camera3D *p_camera, const Vector3 &p_a, const Vector3 &p_b, const Color &p_color, real_t p_width) {
	if (!p_camera->is_position_behind(p_a) && !p_camera->is_position_behind(p_b)) {
		p_overlay->draw_line(p_camera->unproject_position(p_a), p_camera->unproject_position(p_b), p_color, p_width, true);
	}
}

void MappingEditorPlugin::draw_mirror(Control *p_overlay, Camera3D *p_camera) {
	const Vector<Vector3> &points = modal.get_points();
	Color color(0.35, 0.8, 1.0);
	Vector3 end;
	bool have_end = points.size() == 2 || (points.size() == 1 && modal_hover_valid);
	if (have_end) {
		end = points.size() == 2 ? points[1] : modal_hover;
	}
	for (const Vector3 &p : points) {
		if (!p_camera->is_position_behind(p)) {
			Vector2 s = p_camera->unproject_position(p);
			p_overlay->draw_rect(Rect2(s - Vector2(3, 3) * EDSCALE, Vector2(6, 6) * EDSCALE), color);
		}
	}
	Plane plane;
	if (!have_end || !get_mirror_plane(plane)) {
		return;
	}
	// The line, and the plane standing on it (s&box mirror_plane: as long as the line, half as high).
	_mirror_line(p_overlay, p_camera, points[0], end, color, 2 * EDSCALE);
	Vector3 up = modal.get_mirror_normal();
	Vector3 half = (end - points[0]) * 0.5;
	Vector3 lift = up * half.length();
	Vector3 center = points[0] + half;
	Vector3 corners[4] = { center - half - lift, center + half - lift, center + half + lift, center - half + lift };
	for (int i = 0; i < 4; i++) {
		_mirror_line(p_overlay, p_camera, corners[i], corners[(i + 1) % 4], Color(color, 0.5), 1 * EDSCALE);
	}
	// The mirrored copy as a wireframe: the selected meshes' edges reflected across the plane.
	for (const MirrorSource &source : mirror_sources) {
		for (const Vector2i &e : source.mesh->get_edges()) {
			Vector3 a = source.transform.xform(source.mesh->vertices[e.x]);
			Vector3 b = source.transform.xform(source.mesh->vertices[e.y]);
			_mirror_line(p_overlay, p_camera, a - plane.normal * (2 * plane.distance_to(a)), b - plane.normal * (2 * plane.distance_to(b)), Color(color, 0.8), 1 * EDSCALE);
		}
	}
}
