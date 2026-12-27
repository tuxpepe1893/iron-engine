// Scripted access to the mapping editor, see mapping_automation.h.

#include "mapping_automation.h"

#include "core/io/resource_loader.h"

#include <iterator>
#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/inspector/editor_resource_picker.h"
#include "editor/scene/3d/mapping/mapping_analysis.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "scene/gui/check_box.h"
#include "scene/gui/label.h"
#include "scene/gui/option_button.h"
#include "scene/gui/spin_box.h"

struct MappingAutomation::Impl {

using Plugin = MappingEditorPlugin;

struct Operation {
	const char *name;
	Plugin::Operation op;
	bool edits; // Changes the scene, so an answer without an undo step is a failure.
};

static inline const Operation operations[] = {
	{ "select_all", Plugin::OP_SELECT_ALL, false },
	{ "select_none", Plugin::OP_SELECT_NONE, false },
	{ "select_invert", Plugin::OP_SELECT_INVERT, false },
	{ "select_grow", Plugin::OP_SELECT_GROW, false },
	{ "select_shrink", Plugin::OP_SELECT_SHRINK, false },
	{ "select_loop", Plugin::OP_SELECT_LOOP, false },
	{ "select_ring", Plugin::OP_SELECT_RING, false },
	{ "select_connected", Plugin::OP_SELECT_CONNECTED, false },
	{ "select_by_material", Plugin::OP_SELECT_BY_MATERIAL, false },
	{ "select_by_normal", Plugin::OP_SELECT_BY_NORMAL, false },
	{ "select_ribs", Plugin::OP_SELECT_RIBS, false },
	{ "select_path", Plugin::OP_SELECT_PATH, false },
	{ "select_similar", Plugin::OP_SELECT_SIMILAR, false },
	{ "select_bad_faces", Plugin::OP_SELECT_BAD_FACES, false },
	{ "vertex_merge", Plugin::OP_VERTEX_MERGE, true },
	{ "vertex_weld", Plugin::OP_VERTEX_WELD, true },
	{ "vertex_connect", Plugin::OP_VERTEX_CONNECT, true },
	{ "vertex_dissolve", Plugin::OP_VERTEX_DISSOLVE, true },
	{ "vertex_bevel", Plugin::OP_VERTEX_BEVEL, true },
	{ "snap_to_grid", Plugin::OP_VERTEX_SNAP_TO_GRID, true },
	{ "edge_split", Plugin::OP_EDGE_SPLIT, true },
	{ "edge_connect", Plugin::OP_EDGE_CONNECT, true },
	{ "edge_collapse", Plugin::OP_EDGE_COLLAPSE, true },
	{ "edge_dissolve", Plugin::OP_EDGE_DISSOLVE, true },
	{ "edge_bevel", Plugin::OP_EDGE_BEVEL, true },
	{ "edge_bridge", Plugin::OP_EDGE_BRIDGE, true },
	{ "edge_extend", Plugin::OP_EDGE_EXTEND, true },
	{ "edge_merge", Plugin::OP_EDGE_MERGE, true },
	{ "edge_fill_hole", Plugin::OP_EDGE_FILL_HOLE, true },
	{ "edge_arch", Plugin::OP_EDGE_ARCH, true },
	{ "edge_hard", Plugin::OP_EDGE_HARD, true },
	{ "edge_soft", Plugin::OP_EDGE_SOFT, true },
	{ "edge_delete", Plugin::OP_EDGE_DELETE, true },
	{ "edge_quick_bevel", Plugin::OP_EDGE_QUICK_BEVEL, true },
	{ "face_extrude", Plugin::OP_FACE_EXTRUDE, true },
	{ "face_inset", Plugin::OP_FACE_INSET, true },
	{ "face_delete", Plugin::OP_FACE_DELETE, true },
	{ "face_detach", Plugin::OP_FACE_DETACH, true },
	{ "face_extract", Plugin::OP_FACE_EXTRACT, true },
	{ "face_combine", Plugin::OP_FACE_COMBINE, true },
	{ "face_collapse", Plugin::OP_FACE_COLLAPSE, true },
	{ "face_flip", Plugin::OP_FACE_FLIP, true },
	{ "face_triangulate", Plugin::OP_FACE_TRIANGULATE, true },
	{ "face_quad_slice", Plugin::OP_FACE_QUAD_SLICE, true },
	{ "face_subdivide", Plugin::OP_FACE_SUBDIVIDE, true },
	{ "face_smooth", Plugin::OP_FACE_SMOOTH, true },
	{ "face_thicken", Plugin::OP_FACE_THICKEN, true },
	{ "face_duplicate", Plugin::OP_FACE_DUPLICATE, true },
	{ "face_bridge", Plugin::OP_FACE_BRIDGE, true },
	{ "texture_align_world", Plugin::OP_TEXTURE_ALIGN_WORLD, true },
	{ "texture_align_face", Plugin::OP_TEXTURE_ALIGN_FACE, true },
	{ "texture_fit", Plugin::OP_TEXTURE_FIT, true },
	{ "texture_justify_left", Plugin::OP_TEXTURE_JUSTIFY_LEFT, true },
	{ "texture_justify_right", Plugin::OP_TEXTURE_JUSTIFY_RIGHT, true },
	{ "texture_justify_top", Plugin::OP_TEXTURE_JUSTIFY_TOP, true },
	{ "texture_justify_bottom", Plugin::OP_TEXTURE_JUSTIFY_BOTTOM, true },
	{ "texture_justify_center", Plugin::OP_TEXTURE_JUSTIFY_CENTER, true },
	{ "texture_set_parameters", Plugin::OP_TEXTURE_SET_PARAMETERS, true },
	{ "texture_shift_left", Plugin::OP_TEXTURE_SHIFT_LEFT, true },
	{ "texture_shift_right", Plugin::OP_TEXTURE_SHIFT_RIGHT, true },
	{ "texture_shift_up", Plugin::OP_TEXTURE_SHIFT_UP, true },
	{ "texture_shift_down", Plugin::OP_TEXTURE_SHIFT_DOWN, true },
	{ "texture_rotate_cw", Plugin::OP_TEXTURE_ROTATE_CW, true },
	{ "texture_rotate_ccw", Plugin::OP_TEXTURE_ROTATE_CCW, true },
	{ "texture_wrap", Plugin::OP_TEXTURE_WRAP, true },
	{ "texture_scale_u_up", Plugin::OP_TEXTURE_SCALE_U_UP, true },
	{ "texture_scale_u_down", Plugin::OP_TEXTURE_SCALE_U_DOWN, true },
	{ "texture_scale_v_up", Plugin::OP_TEXTURE_SCALE_V_UP, true },
	{ "texture_scale_v_down", Plugin::OP_TEXTURE_SCALE_V_DOWN, true },
	{ "object_merge", Plugin::OP_OBJECT_MERGE, true },
	{ "object_separate", Plugin::OP_OBJECT_SEPARATE, true },
	{ "object_flip", Plugin::OP_OBJECT_FLIP, true },
	{ "object_mirror_x", Plugin::OP_OBJECT_MIRROR_X, true },
	{ "object_mirror_y", Plugin::OP_OBJECT_MIRROR_Y, true },
	{ "object_mirror_z", Plugin::OP_OBJECT_MIRROR_Z, true },
	{ "object_center_origin", Plugin::OP_OBJECT_CENTER_ORIGIN, true },
	{ "object_bake_scale", Plugin::OP_OBJECT_BAKE_SCALE, true },
	{ "object_cleanup", Plugin::OP_OBJECT_CLEANUP, true },
	{ "object_union", Plugin::OP_OBJECT_UNION, true },
	{ "object_subtract", Plugin::OP_OBJECT_SUBTRACT, true },
	{ "object_intersect", Plugin::OP_OBJECT_INTERSECT, true },
	{ "object_merge_by_edge", Plugin::OP_OBJECT_MERGE_BY_EDGE, true },
	{ "object_align_to_normal", Plugin::OP_OBJECT_ALIGN_TO_NORMAL, true },
};

// The panel fields the "params" of a run take (the same values the buttons read).
struct SpinParam {
	const char *key;
	SpinBox *Plugin::*field;
};

static inline const SpinParam spin_params[] = {
	{ "distance", &Plugin::op_distance },
	{ "segments", &Plugin::op_segments },
	{ "segments", &Plugin::modal_segments },
	{ "weld_distance", &Plugin::weld_distance },
	{ "slice_x", &Plugin::slice_x },
	{ "slice_y", &Plugin::slice_y },
	{ "width", &Plugin::modal_width },
	{ "steps", &Plugin::modal_steps },
	{ "twist", &Plugin::modal_twist },
	{ "from_bend", &Plugin::modal_from_bend },
	{ "to_bend", &Plugin::modal_to_bend },
	{ "scale_u", &Plugin::tex_scale_u },
	{ "scale_v", &Plugin::tex_scale_v },
	{ "offset_u", &Plugin::tex_offset_u },
	{ "offset_v", &Plugin::tex_offset_v },
	{ "rotation", &Plugin::tex_rotation },
	{ "shift_step", &Plugin::tex_shift_step },
	{ "rotate_step", &Plugin::tex_rotate_step },
	{ "repeat_u", &Plugin::fit_repeat_u },
	{ "repeat_v", &Plugin::fit_repeat_v },
};

struct CheckParam {
	const char *key;
	CheckBox *Plugin::*field;
};

static inline const CheckParam check_params[] = {
	{ "measure_width", &Plugin::modal_measure_width },
	{ "round", &Plugin::modal_round },
	{ "soft", &Plugin::modal_soft },
};

// Primitive shapes in the order of the Block tool's list (MappingEditorPlugin::create_primitive).
static inline const char *const shape_names[] = { "Box", "Room", "Wedge", "Cylinder", "Cone", "Sphere", "Stairs", "Arch", "Doorway", "Plane", "Torus" };
static inline const char *const shape_notes[] = {
	"A box.",
	"A hollow box with walls of 'wall' thickness: floor, walls and ceiling.",
	"A ramp: a box cut along its diagonal.",
	"A cylinder with 'sides' sides.",
	"A cone with 'sides' sides.",
	"A sphere with 'sides' segments.",
	"Stairs with 'sides' steps.",
	"An arch with 'sides' segments and 'wall' thickness.",
	"A wall with a door opening.",
	"A flat plane.",
	"A torus with 'sides' segments.",
};

struct ToolName {
	const char *name;
	Plugin::Tool tool;
};

static inline const ToolName tool_names[] = {
	{ "object", Plugin::TOOL_OBJECT },
	{ "vertex", Plugin::TOOL_VERTEX },
	{ "edge", Plugin::TOOL_EDGE },
	{ "face", Plugin::TOOL_FACE },
	{ "texture", Plugin::TOOL_TEXTURE },
};

static Dictionary fail(const String &p_message, const String &p_code = "invalid_value") {
	Dictionary d;
	d["error"] = p_message;
	d["code"] = p_code;
	return d;
}

static Array vec(const Vector3 &p_v) {
	Array a;
	a.push_back(p_v.x);
	a.push_back(p_v.y);
	a.push_back(p_v.z);
	return a;
}

static bool parse_vec(const Variant &p_value, Vector3 &r_vector) {
	if (p_value.get_type() == Variant::ARRAY) {
		Array a = p_value;
		if (a.size() == 3 && Variant::can_convert(a[0].get_type(), Variant::FLOAT) && Variant::can_convert(a[1].get_type(), Variant::FLOAT) && Variant::can_convert(a[2].get_type(), Variant::FLOAT)) {
			r_vector = Vector3(a[0], a[1], a[2]);
			return true;
		}
	} else if (p_value.get_type() == Variant::DICTIONARY) {
		Dictionary d = p_value;
		if (d.has("x") && d.has("y") && d.has("z")) {
			r_vector = Vector3(d["x"], d["y"], d["z"]);
			return true;
		}
	}
	return false;
}

static String relative_path(const Node *p_node) {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	return root ? String(root->get_path_to(p_node)) : String(p_node->get_name());
}

static String resource_name(const Ref<Material> &p_material) {
	return p_material.is_valid() ? p_material->get_path() : String();
}

static Ref<Material> load_material(const String &p_path) {
	return ResourceLoader::exists(p_path) ? Ref<Material>(ResourceLoader::load(p_path)) : Ref<Material>();
}

// The editor's selection history that holds the edited scene's undo steps.
static UndoRedo *scene_history() {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	return root ? ur->get_history_undo_redo(ur->get_history_id_for_object(root)) : nullptr;
}

// The edited scene's undo steps as the editor's Edit menu counts them.
static EditorUndoRedoManager::History &scene_stacks() {
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	return ur->get_or_create_history(ur->get_history_id_for_object(EditorInterface::get_singleton()->get_edited_scene_root()));
}

static PolygonMeshInstance3D *find_mesh(const String &p_path) {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (!root) {
		return nullptr;
	}
	return Object::cast_to<PolygonMeshInstance3D>(p_path == "." ? root : root->get_node_or_null(NodePath(p_path)));
}

// Reads "node" or "nodes" (scene paths) as meshes. False with r_error set when one is missing.
static bool read_nodes(const Dictionary &p_args, Vector<PolygonMeshInstance3D *> &r_nodes, Dictionary &r_error) {
	PackedStringArray paths;
	if (p_args.has("nodes")) {
		if (p_args["nodes"].get_type() != Variant::ARRAY) {
			r_error = fail("'nodes' expects an array of node paths");
			return false;
		}
		for (const Variant &v : Array(p_args["nodes"])) {
			paths.push_back(v);
		}
	} else if (p_args.has("node")) {
		paths.push_back(p_args["node"]);
	}
	for (const String &path : paths) {
		PolygonMeshInstance3D *node = find_mesh(path);
		if (!node || node->get_polygon_mesh().is_null()) {
			r_error = fail(vformat("No PolygonMeshInstance3D at '%s' in the edited scene", path), "not_found");
			return false;
		}
		r_nodes.push_back(node);
	}
	return true;
}

static void select_nodes(const Vector<PolygonMeshInstance3D *> &p_nodes) {
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	for (PolygonMeshInstance3D *n : p_nodes) {
		selection->add_node(n);
	}
	selection->update(false); // The 3D editor follows the selection now, not on the next frame.
}

static Dictionary mesh_summary(PolygonMeshInstance3D *p_node) {
	Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
	int triangles = 0;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		triangles += mesh->triangulate_face(f).size() / 3;
	}
	AABB bounds = p_node->get_global_transform().xform(mesh->get_aabb());
	Array materials;
	for (const Ref<Material> &m : mesh->get_material_list()) {
		materials.push_back(resource_name(m));
	}
	Dictionary d;
	d["node"] = relative_path(p_node);
	d["vertices"] = mesh->get_vertex_count();
	d["edges"] = mesh->get_edges().size();
	d["faces"] = mesh->get_face_count();
	d["triangles"] = triangles;
	d["bounds_position"] = vec(bounds.position);
	d["bounds_size"] = vec(bounds.size);
	d["materials"] = materials;
	return d;
}

static Dictionary describe_selection(Plugin &p_plugin) {
	Dictionary d;
	Array nodes;
	for (Node *n : EditorNode::get_singleton()->get_editor_selection()->get_top_selected_node_list()) {
		nodes.push_back(relative_path(n));
	}
	d["nodes"] = nodes;
	d["mode"] = "object";
	for (const ToolName &t : tool_names) {
		if (t.tool == p_plugin.get_tool()) {
			d["mode"] = t.name;
		}
	}
	if (p_plugin.get_edited_mesh() && p_plugin.is_element_mode()) {
		Array ids;
		if (p_plugin.get_tool() == Plugin::TOOL_VERTEX) {
			for (int v : p_plugin.get_selected_vertices()) {
				ids.push_back(v);
			}
			d["vertices"] = ids;
		} else if (p_plugin.get_tool() == Plugin::TOOL_EDGE) {
			for (const Vector2i &e : p_plugin.get_selected_edges()) {
				Array pair;
				pair.push_back(e.x);
				pair.push_back(e.y);
				ids.push_back(pair);
			}
			d["edges"] = ids;
		} else {
			for (int f : p_plugin.get_selected_faces()) {
				ids.push_back(f);
			}
			d["faces"] = ids;
		}
	}
	return d;
}

static void enable(Plugin &p_plugin) {
	if (!p_plugin.is_mapping_enabled()) {
		p_plugin.toggle->set_pressed(true);
	}
}

static bool parse_tool(const String &p_mode, Plugin::Tool &r_tool) {
	for (const ToolName &t : tool_names) {
		if (p_mode == t.name) {
			r_tool = t.tool;
			return true;
		}
	}
	return false;
}

static Vector<int> read_ids(const Variant &p_value) {
	Vector<int> ids;
	if (p_value.get_type() == Variant::ARRAY) {
		for (const Variant &v : Array(p_value)) {
			ids.push_back(v);
		}
	}
	return ids;
}

static Dictionary do_status(Plugin &p) {
	Dictionary d = describe_selection(p);
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	d["mapping_enabled"] = p.is_mapping_enabled();
	d["scene"] = root ? root->get_scene_file_path() : String();
	d["scene_open"] = root != nullptr;
	if (root) {
		d["can_undo"] = !scene_stacks().undo_stack.is_empty();
		d["can_redo"] = !scene_stacks().redo_stack.is_empty();
	}
	d["grid_step"] = p.get_grid_step();
	d["active_material"] = resource_name(p.get_active_material());
	d["message"] = p.status->get_text();
	if (root) {
		Vector<PolygonMeshInstance3D *> nodes;
		p.get_analysis_sources(&nodes);
		d["mesh_count"] = nodes.size();
	}
	return d;
}

static Dictionary do_list_primitives() {
	Array shapes;
	for (int i = 0; i < int(std::size(shape_names)); i++) {
		Dictionary s;
		s["name"] = shape_names[i];
		s["description"] = shape_notes[i];
		shapes.push_back(s);
	}
	Dictionary d;
	d["primitives"] = shapes;
	d["options"] = "sides (sides, segments or steps, default 8) and wall (thickness, default 0.1) of create_primitive";
	return d;
}

static Dictionary do_create_primitive(Plugin &p, const Dictionary &p_args) {
	Vector3 a, b;
	if (!parse_vec(p_args.get("mins", Variant()), a) || !parse_vec(p_args.get("maxs", Variant()), b)) {
		return fail("create_primitive needs 'mins' and 'maxs' as [x, y, z]");
	}
	String type = String(p_args.get("type", "Box")).to_lower();
	int shape = -1;
	for (int i = 0; i < int(std::size(shape_names)); i++) {
		if (type == String(shape_names[i]).to_lower()) {
			shape = i;
		}
	}
	if (shape < 0) {
		return fail("Unknown primitive '" + type + "', see list_primitives", "not_found");
	}
	AABB bounds(a.min(b), (b - a).abs());
	if (bounds.size.x <= 0 || bounds.size.z <= 0 || (bounds.size.y <= 0 && shape != 9)) {
		return fail("'mins' and 'maxs' must differ along every axis");
	}
	Ref<Material> material = p.get_active_material();
	if (p_args.has("material")) {
		material = load_material(p_args["material"]);
		if (material.is_null()) {
			return fail("No material at '" + String(p_args["material"]) + "'", "not_found");
		}
	}
	const Variant sides = p_args.get("sides", 8), wall = p_args.get("wall", 0.1);
	if ((sides.get_type() != Variant::INT && sides.get_type() != Variant::FLOAT) || !Math::is_finite(double(sides)) || double(sides) != Math::floor(double(sides)) || double(sides) < 3 || double(sides) > 128) {
		return fail("'sides' is an integer from 3 to 128", "invalid_value");
	}
	if ((wall.get_type() != Variant::INT && wall.get_type() != Variant::FLOAT) || !Math::is_finite(double(wall)) || double(wall) <= 0) {
		return fail("'wall' is a positive number", "invalid_value");
	}
	enable(p);
	PolygonMeshInstance3D *node = p.create_primitive(shape, bounds, int(sides), real_t(wall), material);
	if (!node) {
		return fail(p.status->get_text(), "call_failed");
	}
	if (p_args.has("name")) {
		node->set_name(p_args["name"]);
	}
	return mesh_summary(node);
}

static Dictionary do_create_mesh(Plugin &p, const Dictionary &p_args) {
	if (p_args.get("vertices", Variant()).get_type() != Variant::ARRAY || p_args.get("faces", Variant()).get_type() != Variant::ARRAY) {
		return fail("create_mesh needs 'vertices' ([x, y, z] each) and 'faces' (vertex index lists)");
	}
	Ref<Material> fallback = p.get_active_material();
	if (p_args.has("material")) {
		fallback = load_material(p_args["material"]);
		if (fallback.is_null()) {
			return fail("No material at '" + String(p_args["material"]) + "'", "not_found");
		}
	}
	Vector<Vector3> points;
	AABB bounds;
	for (const Variant &v : Array(p_args["vertices"])) {
		Vector3 point;
		if (!parse_vec(v, point)) {
			return fail("Every vertex must be [x, y, z]");
		}
		bounds = points.is_empty() ? AABB(point, Vector3()) : bounds.expand(point);
		points.push_back(point);
	}
	Vector3 center = bounds.get_center();
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	for (const Vector3 &point : points) {
		mesh->add_vertex(point - center);
	}
	for (const Variant &entry : Array(p_args["faces"])) {
		Variant indices = entry;
		Ref<Material> material = fallback;
		if (entry.get_type() == Variant::DICTIONARY) {
			Dictionary face = entry;
			indices = face.get("vertices", Variant());
			if (face.has("material")) {
				material = load_material(face["material"]);
				if (material.is_null()) {
					return fail("No material at '" + String(face["material"]) + "'", "not_found");
				}
			}
		}
		Vector<int> face = read_ids(indices);
		if (face.size() < 3) {
			return fail("Every face needs at least 3 vertex indices");
		}
		for (int i : face) {
			if (i < 0 || i >= points.size()) {
				return fail(vformat("Face index %d is outside the %d vertices", i, points.size()));
			}
		}
		if (mesh->add_face(face, mesh->find_or_add_material(material)) < 0) {
			return fail("A face could not be built from its vertices (degenerate or repeated vertices)");
		}
	}
	Vector<int> all;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		all.push_back(f);
	}
	Transform3D xform(Basis(), center);
	mesh->texture_align_to_grid(all, xform);
	enable(p);
	PolygonMeshInstance3D *node = p.add_mesh_node(mesh, xform, p_args.get("name", "Mesh"));
	return node ? mesh_summary(node) : fail(p.status->get_text(), "call_failed");
}

static Dictionary do_list_meshes(Plugin &p) {
	Vector<PolygonMeshInstance3D *> nodes;
	p.get_analysis_sources(&nodes);
	Array meshes;
	for (PolygonMeshInstance3D *n : nodes) {
		meshes.push_back(mesh_summary(n));
	}
	Dictionary d;
	d["meshes"] = meshes;
	return d;
}

static Dictionary do_mesh_info(const Dictionary &p_args) {
	Vector<PolygonMeshInstance3D *> nodes;
	Dictionary error;
	if (!read_nodes(p_args, nodes, error)) {
		return error;
	}
	if (nodes.size() != 1) {
		return fail("mesh_info needs one 'node'");
	}
	PolygonMeshInstance3D *node = nodes[0];
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Transform3D xform = node->get_global_transform();
	Dictionary d = mesh_summary(node);
	Array faces;
	int limit = CLAMP(int(p_args.get("limit", 500)), 1, 5000);
	for (int f = 0; f < mesh->get_face_count() && f < limit; f++) {
		Dictionary face;
		Array corners;
		for (int v : mesh->get_face_vertices(f)) {
			corners.push_back(v);
		}
		face["index"] = f;
		face["material"] = resource_name(mesh->get_face_material(f));
		face["normal"] = vec(xform.basis.xform(mesh->get_face_normal(f)).normalized());
		face["center"] = vec(xform.xform(mesh->get_face_center(f)));
		face["area"] = mesh->get_face_area(f);
		face["triangles"] = mesh->triangulate_face(f).size() / 3;
		face["vertices"] = corners;
		PolygonMesh::TextureParameters texture = mesh->get_face_texture_parameters(f);
		face["texture_u_axis"] = vec(texture.u_axis);
		face["texture_v_axis"] = vec(texture.v_axis);
		face["texture_scale"] = Array({ texture.scale.x, texture.scale.y });
		face["texture_offset"] = Array({ texture.offset.x, texture.offset.y });
		faces.push_back(face);
	}
	d["face_list"] = faces;
	// Everything the mesh holds (set_data and the materials) in one number, to tell whether two states are the same.
	Array state;
	state.push_back(d["materials"]);
	state.push_back(mesh->get_data());
	d["data_hash"] = String::num_uint64(state.hash());
	if (bool(p_args.get("include_vertices", false))) {
		Array points;
		for (int v = 0; v < mesh->get_vertex_count(); v++) {
			points.push_back(vec(xform.xform(mesh->get_vertex_position(v))));
		}
		d["vertex_list"] = points;
	}
	return d;
}

// Everything is validated before the editor's selection or tool changes, so a rejected call changes nothing.
static Dictionary do_select(Plugin &p, const Dictionary &p_args) {
	Vector<PolygonMeshInstance3D *> nodes;
	Dictionary error;
	if (!read_nodes(p_args, nodes, error)) {
		return error;
	}
	Plugin::Tool tool = p.get_tool();
	if (p_args.has("mode") && !parse_tool(p_args["mode"], tool)) {
		return fail("'mode' is one of object, vertex, edge, face, texture");
	}
	const bool want_vertices = p_args.has("vertices"), want_edges = p_args.has("edges"), want_faces = p_args.has("faces");
	if ((want_vertices && tool != Plugin::TOOL_VERTEX) || (want_edges && tool != Plugin::TOOL_EDGE) || (want_faces && tool != Plugin::TOOL_FACE && tool != Plugin::TOOL_TEXTURE)) {
		return fail("'vertices' goes with mode vertex, 'edges' with edge, 'faces' with face or texture");
	}
	Vector<int> ids;
	Vector<Vector2i> edges;
	const bool add = p_args.get("add", false);
	if (want_vertices || want_edges || want_faces) {
		PolygonMeshInstance3D *target = nodes.is_empty() ? p.get_edited_mesh() : (nodes.size() == 1 ? nodes[0] : nullptr);
		if (!target) {
			return fail("Select one PolygonMeshInstance3D with 'node' to select its elements", "unavailable");
		}
		Ref<PolygonMesh> mesh = target->get_polygon_mesh();
		if (want_vertices) {
			ids = read_ids(p_args["vertices"]);
			for (int v : ids) {
				if (v < 0 || v >= mesh->get_vertex_count()) {
					return fail(vformat("Vertex %d does not exist (%d vertices)", v, mesh->get_vertex_count()), "not_found");
				}
			}
		} else if (want_edges) {
			for (const Variant &pair : Array(p_args["edges"])) {
				Vector<int> ends = read_ids(pair);
				if (ends.size() != 2 || !mesh->has_edge(PolygonMesh::make_edge(ends[0], ends[1]))) {
					return fail("Every edge must be a pair of vertex indices that share an edge", "not_found");
				}
				edges.push_back(PolygonMesh::make_edge(ends[0], ends[1]));
			}
		} else {
			ids = read_ids(p_args["faces"]);
			for (int f : ids) {
				if (f < 0 || f >= mesh->get_face_count()) {
					return fail(vformat("Face %d does not exist (%d faces)", f, mesh->get_face_count()), "not_found");
				}
			}
		}
	}
	if (!nodes.is_empty()) {
		select_nodes(nodes);
	}
	enable(p);
	if (tool != p.get_tool()) {
		p.set_tool(tool);
	}
	if (want_vertices) {
		if (add) {
			Vector<int> kept = p.get_ordered_selection_ids(); // The new ids follow the selected ones in selection order.
			kept.append_array(ids);
			ids = kept;
		}
		p.select_vertices(ids);
	} else if (want_edges) {
		if (add) {
			edges.append_array(p.get_selected_edges());
		}
		p.select_edges(edges);
	} else if (want_faces) {
		if (add) {
			ids.append_array(p.get_selected_faces());
		}
		p.select_faces(ids);
	}
	return describe_selection(p);
}

static Dictionary do_run(Plugin &p, const Dictionary &p_args) {
	const Operation *operation = nullptr;
	for (const Operation &o : operations) {
		if (String(o.name) == String(p_args.get("operation", ""))) {
			operation = &o;
		}
	}
	if (!operation) {
		return fail("Unknown operation '" + String(p_args.get("operation", "")) + "', see the operation enum", "unknown_action");
	}
	if (!EditorInterface::get_singleton()->get_edited_scene_root()) {
		return fail("No scene is open in the editor", "unavailable");
	}
	// Params are checked first and put back after the run: they are this call's, not the panel's.
	Dictionary params = p_args.get("params", Dictionary());
	for (const Variant &key : params.keys()) {
		const Variant::Type type = params[key].get_type();
		bool known = false;
		for (const SpinParam &s : spin_params) {
			if (String(key) == s.key) {
				known = true;
				if ((type != Variant::INT && type != Variant::FLOAT) || !Math::is_finite(double(params[key]))) {
					return fail("Param '" + String(key) + "' expects a number");
				}
			}
		}
		for (const CheckParam &c : check_params) {
			if (String(key) == c.key) {
				known = true;
				if (type != Variant::BOOL) {
					return fail("Param '" + String(key) + "' expects true or false");
				}
			}
		}
		if (!known) {
			return fail("Unknown param '" + String(key) + "'");
		}
	}
	Dictionary selected = do_select(p, p_args);
	if (selected.has("error")) {
		return selected;
	}
	Vector<Pair<SpinBox *, double>> spin_restore;
	Vector<Pair<CheckBox *, bool>> check_restore;
	for (const Variant &key : params.keys()) {
		for (const SpinParam &s : spin_params) {
			if (String(key) == s.key) {
				spin_restore.push_back({ p.*s.field, (p.*s.field)->get_value() });
				(p.*s.field)->set_value(params[key]);
			}
		}
		for (const CheckParam &c : check_params) {
			if (String(key) == c.key) {
				check_restore.push_back({ p.*c.field, (p.*c.field)->is_pressed() });
				(p.*c.field)->set_pressed(params[key]);
			}
		}
	}
	UndoRedo *history = scene_history();
	const uint64_t version = history->get_version();
	p.run_operation(operation->op);
	if (p.modal.is_active()) {
		p.apply_modal(); // Bevel and bridge adjust a preview; the call applies it with the params.
	}
	for (const Pair<SpinBox *, double> &e : spin_restore) {
		e.first->set_value(e.second);
	}
	for (const Pair<CheckBox *, bool> &e : check_restore) {
		e.first->set_pressed(e.second);
	}
	const bool changed = history->get_version() != version;
	if (operation->edits && !changed) {
		return fail(p.status->get_text(), "call_failed");
	}
	Dictionary d = describe_selection(p);
	d["operation"] = operation->name;
	d["changed"] = changed;
	d["message"] = p.status->get_text();
	return d;
}

static Dictionary do_set_material(Plugin &p, const Dictionary &p_args) {
	Ref<Material> material = load_material(p_args.get("material", ""));
	if (material.is_null()) {
		return fail("No material at '" + String(p_args.get("material", "")) + "'", "not_found");
	}
	Dictionary args = p_args;
	if (!p_args.has("mode") && (p_args.has("faces") || p_args.has("node") || p_args.has("nodes"))) {
		args["mode"] = p_args.has("faces") ? "face" : "object"; // A node without faces is painted whole.
	}
	Dictionary selected = do_select(p, args);
	if (selected.has("error")) {
		return selected;
	}
	UndoRedo *history = scene_history();
	if (!history) {
		return fail("No scene is open in the editor", "unavailable");
	}
	const uint64_t version = history->get_version();
	const Ref<Resource> previous = p.active_material->get_edited_resource();
	p.active_material->set_edited_resource(material);
	p.run_operation(Plugin::OP_TEXTURE_APPLY);
	p.active_material->set_edited_resource(previous);
	if (history->get_version() == version) {
		return fail(p.status->get_text(), "call_failed");
	}
	return describe_selection(p);
}

static Dictionary do_clip(Plugin &p, const Dictionary &p_args) {
	Vector<PolygonMeshInstance3D *> nodes;
	Dictionary error;
	if (!read_nodes(p_args, nodes, error)) {
		return error;
	}
	Vector3 point, normal;
	if (nodes.is_empty() || !parse_vec(p_args.get("point", Variant()), point) || !parse_vec(p_args.get("normal", Variant()), normal) || normal.is_zero_approx()) {
		return fail("clip needs 'node' or 'nodes' and a world plane as 'point' and 'normal' ([x, y, z])");
	}
	String keep = p_args.get("keep", "front");
	if (keep != "front" && keep != "back" && keep != "both") {
		return fail("'keep' is front, back or both");
	}
	select_nodes(nodes);
	enable(p);
	p.set_tool(Plugin::TOOL_OBJECT);
	p.clip_keep->select(keep == "front" ? PolygonMesh::CLIP_KEEP_FRONT : (keep == "back" ? PolygonMesh::CLIP_KEEP_BACK : PolygonMesh::CLIP_KEEP_BOTH));
	p.clip_cap->set_pressed(p_args.get("cap", true));
	p.clip_plane_world = Plane(normal.normalized(), point);
	p.clip_ready = true;
	UndoRedo *history = scene_history();
	const uint64_t version = history->get_version();
	p.apply_clip();
	if (history->get_version() == version) {
		return fail(p.status->get_text(), "call_failed");
	}
	return do_list_meshes(p);
}

static Dictionary do_analyze(Plugin &p, const Dictionary &p_args) {
	String kind = p_args.get("kind", "cost");
	Dictionary d;
	if (kind == "cost") {
		MappingAnalysis::Report report = MappingAnalysis::analyze(p.get_analysis_sources());
		Array meshes, materials;
		for (const MappingAnalysis::MeshCost &m : report.meshes) {
			Dictionary e;
			e["name"] = m.name;
			e["faces"] = m.faces;
			e["vertices"] = m.vertices;
			e["triangles"] = m.triangles;
			e["materials"] = m.materials;
			e["size"] = vec(m.size);
			meshes.push_back(e);
		}
		for (const MappingAnalysis::MaterialUse &m : report.materials) {
			Dictionary e;
			e["name"] = m.name;
			e["meshes"] = m.meshes;
			e["faces"] = m.faces;
			e["triangles"] = m.triangles;
			e["area"] = m.area;
			materials.push_back(e);
		}
		d["meshes"] = meshes;
		d["materials"] = materials;
		d["faces"] = report.faces;
		d["vertices"] = report.vertices;
		d["triangles"] = report.triangles;
	} else if (kind == "hidden_faces" || kind == "nodraw_hidden") {
		d["hidden_faces"] = p.find_hidden_faces(kind == "nodraw_hidden");
		d["report"] = p.analysis_report->get_text();
	} else {
		return fail("'kind' is cost, hidden_faces or nodraw_hidden");
	}
	return d;
}

static Dictionary do_history(const String &p_action) {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (!root) {
		return fail("No scene is open in the editor", "unavailable");
	}
	// Through the manager so Edit > Undo, Redo and the scene's saved marker follow.
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	EditorUndoRedoManager::History &history = scene_stacks();
	Dictionary d;
	const bool stack_has_step = p_action == "undo" ? !history.undo_stack.is_empty() : !history.redo_stack.is_empty();
	d["done"] = stack_has_step && (p_action == "undo" ? ur->undo_history(history.id) : ur->redo_history(history.id));
	return d;
}

static Array get_operation_names() {
	Array names;
	for (const Operation &o : operations) {
		names.push_back(o.name);
	}
	return names;
}

static Dictionary call(MappingEditorPlugin *p_plugin, const String &p_action, const Dictionary &p_args) {
	if (!p_plugin) {
		return fail("The mapping editor is not available in this engine session", "unavailable");
	}
	Plugin &p = *p_plugin;
	if (p_action == "status") {
		return do_status(p);
	}
	if (p_action == "list_primitives") {
		return do_list_primitives();
	}
	if (!EditorInterface::get_singleton()->get_edited_scene_root()) {
		return fail("No scene is open in the editor: open a 3D scene first (engine_api EditorInterface open_scene_from_path)", "unavailable");
	}
	if (p_action == "create_primitive") {
		return do_create_primitive(p, p_args);
	}
	if (p_action == "create_mesh") {
		return do_create_mesh(p, p_args);
	}
	if (p_action == "list_meshes") {
		return do_list_meshes(p);
	}
	if (p_action == "mesh_info") {
		return do_mesh_info(p_args);
	}
	if (p_action == "select") {
		return do_select(p, p_args);
	}
	if (p_action == "run") {
		return do_run(p, p_args);
	}
	if (p_action == "set_material") {
		return do_set_material(p, p_args);
	}
	if (p_action == "clip") {
		return do_clip(p, p_args);
	}
	if (p_action == "analyze") {
		return do_analyze(p, p_args);
	}
	if (p_action == "undo" || p_action == "redo") {
		return do_history(p_action);
	}
	return fail("Unknown action '" + p_action + "'", "unknown_action");
}
};

Array MappingAutomation::get_operation_names() {
	return Impl::get_operation_names();
}

Dictionary MappingAutomation::call(MappingEditorPlugin *p_plugin, const String &p_action, const Dictionary &p_args) {
	return Impl::call(p_plugin, p_action, p_args);
}
