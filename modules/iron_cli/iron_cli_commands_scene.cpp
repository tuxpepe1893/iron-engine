/**************************************************************************/
/* iron_cli_commands_scene.cpp                                            */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/

// Iron CLI: scene, node and resource editing on disk, without the editor GUI.

#include "iron_cli.h"
#include "iron_cli_util.h"

#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/io/resource.h"
#include "core/io/resource_loader.h"
#include "core/io/resource_saver.h"
#include "core/io/resource_uid.h"
#include "core/object/class_db.h"
#include "core/object/script_language.h"
#include "core/os/os.h"
#include "scene/main/node.h"
#include "scene/resources/packed_scene.h"

#include "modules/modules_enabled.gen.h" // For mcp.

#ifdef MODULE_MCP_ENABLED
#include "modules/mcp/mcp_tools.h"
#endif

using namespace IronCLIArgs;

namespace {

// ---------------------------------------------------------------------------- property helpers

bool _find_property(Object *p_object, const String &p_name, PropertyInfo &r_info) {
	List<PropertyInfo> plist;
	p_object->get_property_list(&plist);
	for (const PropertyInfo &pi : plist) {
		if (pi.name == p_name) {
			r_info = pi;
			return true;
		}
	}
	return false;
}

// Enum properties accept their constant names ("MOTION_MODE_FLOATING" or "Floating").
Variant _enum_from_name(const PropertyInfo &p_info, const Variant &p_value) {
	if (p_info.type != Variant::INT || p_info.hint != PROPERTY_HINT_ENUM || p_value.get_type() != Variant::STRING) {
		return p_value;
	}
	String wanted = String(p_value).to_lower().replace("_", "").replace(" ", "");
	Vector<String> options = p_info.hint_string.split(",");
	int64_t current = 0;
	for (const String &opt : options) {
		String name = opt.get_slicec(':', 0).strip_edges();
		if (opt.contains_char(':')) {
			current = opt.get_slicec(':', 1).to_int();
		}
		String norm = name.to_lower().replace("_", "").replace(" ", "");
		if (norm == wanted || wanted.ends_with(norm)) {
			return current;
		}
		current++;
	}
	return p_value;
}

// Groups are not properties: they are written to the scene as persistent groups. The node ends up in exactly the
// listed groups (the same rule as the MCP scene_action tool).
bool _set_node_groups(Node *p_node, const Variant &p_value, String &r_error) {
	if (p_value.get_type() != Variant::ARRAY) {
		r_error = "'groups' expects an array of group names, e.g. [\"enemies\", \"damageable\"]";
		return false;
	}
	Vector<StringName> wanted;
	for (const Variant &name : Array(p_value)) {
		if ((name.get_type() != Variant::STRING && name.get_type() != Variant::STRING_NAME) || String(name).is_empty()) {
			r_error = "'groups' expects an array of non-empty group names";
			return false;
		}
		wanted.push_back(StringName(String(name)));
	}
	List<Node::GroupInfo> current;
	p_node->get_groups(&current);
	for (const Node::GroupInfo &info : current) {
		if (info.persistent != wanted.has(info.name)) {
			// Not listed any more, or listed but only a runtime group: added again below as a persistent group.
			p_node->remove_from_group(info.name);
		}
	}
	for (const StringName &name : wanted) {
		p_node->add_to_group(name, true);
	}
	return true;
}

Array _persistent_groups(Node *p_node) {
	Array out;
	List<Node::GroupInfo> groups;
	p_node->get_groups(&groups);
	for (const Node::GroupInfo &info : groups) {
		if (info.persistent) {
			out.push_back(String(info.name));
		}
	}
	return out;
}

bool _set_property(Object *p_object, const String &p_name, const Variant &p_raw, String &r_error) {
	if (Node *node = Object::cast_to<Node>(p_object)) {
		if (p_name == "groups") {
			return _set_node_groups(node, p_raw, r_error);
		}
		if (p_name == "metadata/groups") {
			// It is accepted as plain metadata, which puts the node in no group at all.
			r_error = "'metadata/groups' is only metadata and does not put the node in a group: set 'groups' to an array of group names";
			return false;
		}
	}
	PropertyInfo info;
	bool known = _find_property(p_object, p_name, info);
	Variant value = p_raw;
	if (known) {
		value = _enum_from_name(info, value);
		String hint_class = (info.type == Variant::OBJECT && info.hint == PROPERTY_HINT_RESOURCE_TYPE) ? info.hint_string : String();
		value = IronCLI::from_json(value, info.type, r_error, hint_class);
		if (!r_error.is_empty()) {
			r_error = "Property '" + p_name + "': " + r_error;
			return false;
		}
		if (info.type == Variant::OBJECT && value.get_type() == Variant::OBJECT && !hint_class.is_empty()) {
			Object *obj = value;
			bool matches = false;
			for (const String &t : hint_class.split(",")) {
				if (obj && obj->is_class(t.strip_edges())) {
					matches = true;
				}
			}
			if (!matches && obj) {
				Ref<Script> scr = obj->get_script();
				matches = scr.is_valid() && hint_class.contains(String(scr->get_global_name()));
			}
			if (!matches) {
				r_error = vformat("Property '%s' expects %s, got %s", p_name, hint_class, obj ? obj->get_class() : String("null"));
				return false;
			}
		}
	} else {
		value = IronCLI::from_json(value, Variant::NIL, r_error);
		if (!r_error.is_empty()) {
			return false;
		}
	}
	if (p_name == "script") {
		Ref<Script> scr = value;
		if (scr.is_valid() && scr->get_instance_base_type() == StringName()) {
			// A C# script whose class is not loaded yet (the project assembly was not built or loaded) has no base type.
			r_error = vformat("The script %s cannot be attached yet: its class is not loaded, so its base type is unknown. Run `iron build` first so that the project assembly is built, then retry", scr->get_path());
			return false;
		}
		if (scr.is_valid() && !ClassDB::is_parent_class(p_object->get_class_name(), scr->get_instance_base_type())) {
			r_error = vformat("Script extends %s and cannot be attached to a %s", scr->get_instance_base_type(), p_object->get_class());
			return false;
		}
	}
	bool valid = false;
	p_object->set(p_name, value, &valid);
	if (!valid) {
		r_error = known ? vformat("Property '%s' rejected the value", p_name) : vformat("%s has no property '%s'", p_object->get_class(), p_name);
		return false;
	}
	return true;
}

Dictionary _property_entry(Object *p_object, const PropertyInfo &p_info) {
	Dictionary d;
	d["name"] = p_info.name;
	d["type"] = p_info.type == Variant::NIL ? String("Variant") : Variant::get_type_name(p_info.type);
	if (!p_info.class_name.is_empty()) {
		d["class_name"] = String(p_info.class_name);
	}
	if (p_info.hint == PROPERTY_HINT_ENUM || p_info.hint == PROPERTY_HINT_RESOURCE_TYPE || p_info.hint == PROPERTY_HINT_RANGE || p_info.hint == PROPERTY_HINT_FLAGS) {
		d["hint"] = p_info.hint_string;
	}
	d["value"] = p_object->get(p_info.name);
	bool valid = false;
	Variant def = ClassDB::class_get_default_property_value(p_object->get_class_name(), p_info.name, &valid);
	if (valid) {
		d["changed"] = !(def == p_object->get(p_info.name));
	}
	if (p_info.usage & PROPERTY_USAGE_SCRIPT_VARIABLE) {
		d["script"] = true;
	}
	return d;
}

// The resource's uid:// text, or null when it has none.
Variant _uid_text(const String &p_path) {
	const ResourceUID::ID id = ResourceLoader::get_resource_uid(p_path);
	if (id == ResourceUID::INVALID_ID) {
		return Variant();
	}
	return ResourceUID::get_singleton()->id_to_text(id);
}

Array _properties(Object *p_object, bool p_all, const String &p_filter = String()) {
	Array out;
	List<PropertyInfo> plist;
	p_object->get_property_list(&plist);
	for (const PropertyInfo &pi : plist) {
		if (pi.usage & (PROPERTY_USAGE_CATEGORY | PROPERTY_USAGE_GROUP | PROPERTY_USAGE_SUBGROUP)) {
			continue;
		}
		if (!(pi.usage & (PROPERTY_USAGE_EDITOR | PROPERTY_USAGE_STORAGE))) {
			continue;
		}
		if (pi.name == "resource_path") {
			continue; // Where the resource lives, not part of it.
		}
		if (!p_filter.is_empty() && !pi.name.contains(p_filter)) {
			continue;
		}
		Dictionary d = _property_entry(p_object, pi);
		if (!p_all && d.has("changed") && !bool(d["changed"]) && !d.has("script")) {
			continue;
		}
		out.push_back(d);
	}
	return out;
}

// ---------------------------------------------------------------------------- scene helpers

struct EditedScene {
	String path;
	Node *root = nullptr;
	~EditedScene() {
		if (root) {
			memdelete(root);
		}
	}
};

bool _open_scene(const String &p_path, EditedScene &r_scene, IronCLI::Result &r) {
	String path = IronCLI::to_res_path(p_path);
	if (path.begins_with("uid://")) {
		path = ResourceUID::ensure_path(path);
	}
	if (!path.begins_with("res://")) {
		r.fail("invalid_value", "Scenes must be inside the project: " + p_path);
		return false;
	}
	if (!ResourceLoader::exists(path)) {
		r.fail("not_found", "Scene not found: " + path);
		return false;
	}
	// Ignore the cache so a warm shell always edits what is on disk.
	Ref<PackedScene> packed = ResourceLoader::load(path, "PackedScene", ResourceFormatLoader::CACHE_MODE_IGNORE);
	if (packed.is_null()) {
		r.fail("invalid_value", "Not a scene (PackedScene): " + path);
		return false;
	}
	bool inherited = packed->get_state().is_valid() && packed->get_state()->get_base_scene_state().is_valid();
	Node *root = packed->instantiate(inherited ? PackedScene::GEN_EDIT_STATE_MAIN_INHERITED : PackedScene::GEN_EDIT_STATE_MAIN);
	if (!root) {
		r.fail("failed", "Failed to instantiate scene: " + path);
		return false;
	}
	r_scene.path = path;
	r_scene.root = root;
	return true;
}

bool _save_scene(EditedScene &p_scene, IronCLI::Result &r, const String &p_path = String()) {
	String path = p_path.is_empty() ? p_scene.path : p_path;
	Ref<PackedScene> packed;
	packed.instantiate();
	Error err = packed->pack(p_scene.root);
	if (err != OK) {
		r.fail("failed", "Failed to pack the scene: " + itos(err));
		return false;
	}
	err = ResourceSaver::save(packed, path);
	if (err != OK) {
		r.fail("io_error", "Failed to save " + path + ": " + itos(err));
		return false;
	}
	packed->set_path(path, true); // Later loads in this process see the new content.
	return true;
}

String _rel_path(Node *p_root, Node *p_node) {
	return p_node == p_root ? String(".") : String(p_root->get_path_to(p_node));
}

Node *_find_node(Node *p_root, const String &p_path) {
	if (p_path.is_empty() || p_path == "." || p_path == String(p_root->get_name()) || p_path == "/" + String(p_root->get_name())) {
		return p_root;
	}
	String path = p_path;
	if (path.begins_with(String(p_root->get_name()) + "/")) {
		path = path.substr(String(p_root->get_name()).length() + 1);
	}
	return p_root->get_node_or_null(NodePath(path));
}

bool _require_node(EditedScene &p_scene, const String &p_path, Node *&r_node, IronCLI::Result &r) {
	r_node = _find_node(p_scene.root, p_path);
	if (!r_node) {
		Dictionary d;
		d["scene"] = p_scene.path;
		d["node"] = p_path;
		r.fail("not_found", vformat("Node '%s' not found in %s", p_path, p_scene.path), d);
		return false;
	}
	return true;
}

Dictionary _node_tree(Node *p_root, Node *p_node, int p_depth, bool p_props) {
	Dictionary d;
	d["name"] = String(p_node->get_name());
	d["type"] = p_node->get_class();
	d["path"] = _rel_path(p_root, p_node);
	Ref<Script> scr = p_node->get_script();
	if (scr.is_valid()) {
		d["script"] = scr->get_path();
	}
	if (p_node != p_root && !p_node->get_scene_file_path().is_empty()) {
		d["instance"] = p_node->get_scene_file_path();
	}
	List<Node::GroupInfo> groups;
	p_node->get_groups(&groups);
	Array g;
	for (const Node::GroupInfo &gi : groups) {
		if (gi.persistent) {
			g.push_back(String(gi.name));
		}
	}
	if (!g.is_empty()) {
		d["groups"] = g;
	}
	if (p_props) {
		d["properties"] = _properties(p_node, false);
	}
	Array children;
	if (p_depth != 0) {
		for (int i = 0; i < p_node->get_child_count(); i++) {
			Node *child = p_node->get_child(i);
			// Nodes inside an instanced sub-scene belong to that scene (unless editable).
			if (child->get_owner() != p_root && child != p_root) {
				continue;
			}
			children.push_back(_node_tree(p_root, child, p_depth - 1, p_props));
		}
	} else if (p_node->get_child_count() > 0) {
		d["child_count"] = p_node->get_child_count();
	}
	d["children"] = children;
	return d;
}

// ---------------------------------------------------------------------------- scene commands

void cmd_scene_new(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String path = IronCLI::to_res_path(str(p_inv, "path"));
	if (!path.begins_with("res://")) {
		r.fail("invalid_value", "The scene path must be inside the project");
		return;
	}
	if (!path.ends_with(".tscn") && !path.ends_with(".scn")) {
		path += ".tscn";
	}
	if (FileAccess::exists(path) && !boolean(p_inv, "force")) {
		r.fail("already_exists", "Scene already exists: " + path + " (use --force)");
		return;
	}
	String type = str(p_inv, "root-type", "Node3D");
	if (!ClassDB::class_exists(type) || !ClassDB::is_parent_class(type, "Node") || !ClassDB::can_instantiate(type)) {
		r.fail("invalid_value", "--root-type must be an instantiable Node class, got " + type);
		return;
	}
	Node *root = Object::cast_to<Node>(ClassDB::instantiate(type));
	String name = str(p_inv, "root-name");
	root->set_name(name.is_empty() ? path.get_file().get_basename().to_pascal_case() : name);
	EditedScene scene;
	scene.path = path;
	scene.root = root;
	if (has(p_inv, "script")) {
		String err;
		if (!_set_property(root, "script", str(p_inv, "script"), err)) {
			r.fail("invalid_value", err);
			return;
		}
	}
	DirAccess::make_dir_recursive_absolute(ProjectSettings::get_singleton()->globalize_path(path.get_base_dir()));
	if (!_save_scene(scene, r)) {
		return;
	}
	r.result = _node_tree(root, root, -1, false);
	Dictionary out;
	out["scene"] = path;
	out["root"] = r.result;
	r.result = out;
}

void cmd_scene_tree(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *start = scene.root;
	if (has(p_inv, "node") && !_require_node(scene, str(p_inv, "node"), start, r)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["root"] = _node_tree(scene.root, start, integer(p_inv, "depth", -1), boolean(p_inv, "properties"));
	r.result = out;
}

void cmd_scene_list(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String dir = IronCLI::to_res_path(str(p_inv, "dir", "res://"));
	Array scenes;
	List<String> stack;
	stack.push_back(dir);
	while (!stack.is_empty()) {
		String d = stack.front()->get();
		stack.pop_front();
		Ref<DirAccess> da = DirAccess::open(d);
		if (da.is_null()) {
			continue;
		}
		for (const String &sub : da->get_directories()) {
			if (!sub.begins_with(".")) {
				stack.push_back(d.path_join(sub));
			}
		}
		for (const String &f : da->get_files()) {
			if (f.ends_with(".tscn") || f.ends_with(".scn")) {
				Dictionary s;
				s["path"] = d.path_join(f);
				if (boolean(p_inv, "details")) {
					Ref<PackedScene> ps = ResourceLoader::load(d.path_join(f), "PackedScene");
					if (ps.is_valid() && ps->get_state().is_valid() && ps->get_state()->get_node_count() > 0) {
						s["root_type"] = String(ps->get_state()->get_node_type(0));
						s["root_name"] = String(ps->get_state()->get_node_name(0));
						s["node_count"] = ps->get_state()->get_node_count();
					}
				}
				scenes.push_back(s);
			}
		}
	}
	Dictionary out;
	out["count"] = scenes.size();
	out["scenes"] = scenes;
	r.result = out;
}

void cmd_scene_add_node(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *parent = nullptr;
	if (!_require_node(scene, str(p_inv, "parent", "."), parent, r)) {
		return;
	}
	String type = str(p_inv, "type");
	if (!ClassDB::class_exists(type) || !ClassDB::is_parent_class(type, "Node")) {
		r.fail("not_found", "Unknown node class: " + type);
		return;
	}
	if (!ClassDB::can_instantiate(type)) {
		r.fail("invalid_value", type + " cannot be instantiated");
		return;
	}
	Node *node = Object::cast_to<Node>(ClassDB::instantiate(type));
	String name = str(p_inv, "name");
	if (!name.is_empty()) {
		node->set_name(name);
	} else {
		node->set_name(type);
	}
	parent->add_child(node, true);
	node->set_owner(scene.root);
	if (has(p_inv, "script")) {
		String err;
		if (!_set_property(node, "script", str(p_inv, "script"), err)) {
			r.fail("invalid_value", err);
			return;
		}
	}
	Variant props = p_inv.args.get("props", Variant());
	if (props.get_type() == Variant::DICTIONARY) {
		for (const KeyValue<Variant, Variant> &kv : Dictionary(props)) {
			String err;
			if (!_set_property(node, kv.key, kv.value, err)) {
				r.fail("invalid_value", err);
				return;
			}
		}
	} else if (props.get_type() != Variant::NIL) {
		r.fail("usage", "--props must be a JSON object");
		return;
	}
	if (!_save_scene(scene, r)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["node"] = _node_tree(scene.root, node, 0, true);
	r.result = out;
}

void cmd_scene_remove_node(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *node = nullptr;
	if (!_require_node(scene, str(p_inv, "node"), node, r)) {
		return;
	}
	if (node == scene.root) {
		r.fail("invalid_value", "Cannot remove the scene root");
		return;
	}
	if (node->get_owner() != scene.root) {
		r.fail("invalid_value", "The node belongs to an instanced sub-scene; remove the instance instead");
		return;
	}
	String path = _rel_path(scene.root, node);
	node->get_parent()->remove_child(node);
	memdelete(node);
	if (!_save_scene(scene, r)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["removed"] = path;
	r.result = out;
}

void cmd_scene_instance(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *parent = nullptr;
	if (!_require_node(scene, str(p_inv, "parent", "."), parent, r)) {
		return;
	}
	String sub_path = IronCLI::to_res_path(str(p_inv, "instance"));
	if (sub_path == scene.path) {
		r.fail("invalid_value", "A scene cannot instance itself");
		return;
	}
	Ref<PackedScene> sub = ResourceLoader::load(sub_path, "PackedScene");
	if (sub.is_null()) {
		r.fail("not_found", "Scene to instance not found: " + sub_path);
		return;
	}
	Node *instance = sub->instantiate(PackedScene::GEN_EDIT_STATE_INSTANCE);
	if (!instance) {
		r.fail("failed", "Failed to instantiate " + sub_path);
		return;
	}
	if (has(p_inv, "name")) {
		instance->set_name(str(p_inv, "name"));
	}
	parent->add_child(instance, true);
	instance->set_owner(scene.root);
	Variant props = p_inv.args.get("props", Variant());
	if (props.get_type() == Variant::DICTIONARY) {
		for (const KeyValue<Variant, Variant> &kv : Dictionary(props)) {
			String err;
			if (!_set_property(instance, kv.key, kv.value, err)) {
				r.fail("invalid_value", err);
				return;
			}
		}
	}
	if (!_save_scene(scene, r)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["node"] = _node_tree(scene.root, instance, 0, false);
	r.result = out;
}

void cmd_scene_get(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *node = nullptr;
	if (!_require_node(scene, str(p_inv, "node", "."), node, r)) {
		return;
	}
	Dictionary out = _node_tree(scene.root, node, 0, false);
	out["scene"] = scene.path;
	Array children;
	for (int i = 0; i < node->get_child_count(); i++) {
		children.push_back(String(node->get_child(i)->get_name()));
	}
	out["children"] = children;
	out["properties"] = _properties(node, boolean(p_inv, "all"), str(p_inv, "filter"));
	List<MethodInfo> signals;
	node->get_signal_list(&signals);
	Array connections;
	for (const MethodInfo &mi : signals) {
		List<Object::Connection> conns;
		node->get_signal_connection_list(mi.name, &conns);
		for (const Object::Connection &c : conns) {
			if (!(c.flags & Object::CONNECT_PERSIST)) {
				continue;
			}
			Dictionary cd;
			cd["signal"] = String(mi.name);
			Node *target = Object::cast_to<Node>(c.callable.get_object());
			cd["target"] = target ? _rel_path(scene.root, target) : String();
			cd["method"] = String(c.callable.get_method());
			connections.push_back(cd);
		}
	}
	out["connections"] = connections;
	r.result = out;
}

void cmd_scene_set(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *node = nullptr;
	if (!_require_node(scene, str(p_inv, "node"), node, r)) {
		return;
	}
	Variant props = p_inv.args.get("props", Variant());
	if (props.get_type() != Variant::DICTIONARY) {
		r.fail("usage", "props must be a JSON object, e.g. '{\"position\": [0, 1, 0], \"visible\": false}'");
		return;
	}
	Dictionary changed;
	for (const KeyValue<Variant, Variant> &kv : Dictionary(props)) {
		String err;
		if (!_set_property(node, kv.key, kv.value, err)) {
			r.fail("invalid_value", err);
			return;
		}
		changed[kv.key] = String(kv.key) == "groups" ? Variant(_persistent_groups(node)) : node->get(String(kv.key));
	}
	if (!_save_scene(scene, r)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["node"] = _rel_path(scene.root, node);
	out["properties"] = changed;
	r.result = out;
}

void cmd_scene_save(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	String target = scene.path;
	if (has(p_inv, "as")) {
		target = IronCLI::to_res_path(str(p_inv, "as"));
		if (!target.begins_with("res://")) {
			r.fail("invalid_value", "--as must be inside the project");
			return;
		}
		if (FileAccess::exists(target) && !boolean(p_inv, "force")) {
			r.fail("already_exists", target + " exists (use --force)");
			return;
		}
		DirAccess::make_dir_recursive_absolute(ProjectSettings::get_singleton()->globalize_path(target.get_base_dir()));
	}
	if (!_save_scene(scene, r, target)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["saved_as"] = target;
	out["uid"] = _uid_text(target);
	r.result = out;
}

#ifdef MODULE_MCP_ENABLED
// Delegates to the MCP scene_action tool (same semantics as the MCP server).
void _mcp_scene_action(const Dictionary &p_args, IronCLI::Result &r) {
	MCPTools::ToolResult tr = IronCLI::get_mcp_tools()->execute_tool("scene_action", p_args);
	String text;
	for (int i = 0; i < tr.content.size(); i++) {
		text += String(Dictionary(tr.content[i]).get("text", ""));
	}
	if (!tr.success) {
		// scene_action names its failures (not_found, invalid_value, io_error, call_failed); the CLI has the same codes.
		r.fail(IronCLI::get_error_codes().has(tr.error_code) ? tr.error_code : String("failed"), tr.error_message);
		return;
	}
	Dictionary out;
	out["scene"] = p_args["scene_path"];
	out["message"] = text;
	r.result = out;
}
#endif

void cmd_scene_connect(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	String path = IronCLI::to_res_path(str(p_inv, "scene"));
	if (!ResourceLoader::exists(path)) {
		r.fail("not_found", "Scene not found: " + path);
		return;
	}
	Dictionary args;
	args["action"] = "connect";
	args["scene_path"] = path;
	args["node_path"] = str(p_inv, "source");
	args["signal"] = str(p_inv, "signal");
	args["target_node"] = str(p_inv, "target");
	args["method"] = str(p_inv, "method");
	_mcp_scene_action(args, r);
#else
	r.fail("unavailable", "scene connect uses the MCP module, which is not compiled in");
#endif
}

void cmd_scene_reparent(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
#ifdef MODULE_MCP_ENABLED
	String path = IronCLI::to_res_path(str(p_inv, "scene"));
	if (!ResourceLoader::exists(path)) {
		r.fail("not_found", "Scene not found: " + path);
		return;
	}
	Dictionary args;
	args["action"] = "reparent";
	args["scene_path"] = path;
	args["node_path"] = str(p_inv, "node");
	args["target_node"] = str(p_inv, "new-parent");
	_mcp_scene_action(args, r);
#else
	r.fail("unavailable", "scene reparent uses the MCP module, which is not compiled in");
#endif
}

// ---------------------------------------------------------------------------- node commands

void cmd_node_get(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *node = nullptr;
	if (!_require_node(scene, str(p_inv, "node"), node, r)) {
		return;
	}
	String prop = str(p_inv, "property");
	if (prop.is_empty()) {
		Dictionary out;
		out["scene"] = scene.path;
		out["node"] = _rel_path(scene.root, node);
		out["type"] = node->get_class();
		out["groups"] = _persistent_groups(node);
		out["properties"] = _properties(node, boolean(p_inv, "all"));
		r.result = out;
		return;
	}
	if (prop == "groups") {
		Dictionary out;
		out["scene"] = scene.path;
		out["node"] = _rel_path(scene.root, node);
		out["name"] = "groups";
		out["type"] = "Array";
		out["value"] = _persistent_groups(node);
		r.result = out;
		return;
	}
	PropertyInfo info;
	bool valid = false;
	Variant value = node->get(prop, &valid);
	if (!valid && !_find_property(node, prop, info)) {
		r.fail("not_found", vformat("%s has no property '%s'", node->get_class(), prop));
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["node"] = _rel_path(scene.root, node);
	if (_find_property(node, prop, info)) {
		out.merge(_property_entry(node, info));
	} else {
		out["name"] = prop;
		out["value"] = value;
		out["type"] = Variant::get_type_name(value.get_type());
	}
	r.result = out;
}

void cmd_node_set(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	EditedScene scene;
	if (!_open_scene(str(p_inv, "scene"), scene, r)) {
		return;
	}
	Node *node = nullptr;
	if (!_require_node(scene, str(p_inv, "node"), node, r)) {
		return;
	}
	String prop = str(p_inv, "property");
	const bool groups = prop == "groups";
	Variant previous = groups ? Variant(_persistent_groups(node)) : node->get(prop);
	String err;
	if (!_set_property(node, prop, p_inv.args.get("value", Variant()), err)) {
		r.fail(err.contains("has no property") ? "not_found" : "invalid_value", err);
		return;
	}
	if (!_save_scene(scene, r)) {
		return;
	}
	Dictionary out;
	out["scene"] = scene.path;
	out["node"] = _rel_path(scene.root, node);
	out["property"] = prop;
	out["value"] = groups ? Variant(_persistent_groups(node)) : node->get(prop);
	out["previous"] = previous;
	r.result = out;
}

// ---------------------------------------------------------------------------- resource commands

void cmd_resource_create(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String path = IronCLI::to_res_path(str(p_inv, "path"));
	if (!path.begins_with("res://")) {
		r.fail("invalid_value", "The resource path must be inside the project");
		return;
	}
	if (path.get_extension().is_empty()) {
		path += ".tres";
	}
	if (FileAccess::exists(path) && !boolean(p_inv, "force")) {
		r.fail("already_exists", path + " exists (use --force)");
		return;
	}
	String type = str(p_inv, "type");
	if (!ClassDB::class_exists(type) || !ClassDB::is_parent_class(type, "Resource")) {
		r.fail("not_found", "Unknown resource class: " + type);
		return;
	}
	if (!ClassDB::can_instantiate(type)) {
		r.fail("invalid_value", type + " cannot be instantiated");
		return;
	}
	Ref<Resource> res = Object::cast_to<Resource>(ClassDB::instantiate(type));
	Variant props = p_inv.args.get("props", Variant());
	if (props.get_type() == Variant::DICTIONARY) {
		for (const KeyValue<Variant, Variant> &kv : Dictionary(props)) {
			String err;
			if (!_set_property(res.ptr(), kv.key, kv.value, err)) {
				r.fail("invalid_value", err);
				return;
			}
		}
	}
	DirAccess::make_dir_recursive_absolute(ProjectSettings::get_singleton()->globalize_path(path.get_base_dir()));
	Error err = ResourceSaver::save(res, path);
	if (err != OK) {
		r.fail("io_error", "Failed to save " + path + ": " + itos(err));
		return;
	}
	res->set_path(path, true);
	Dictionary out;
	out["path"] = path;
	out["type"] = type;
	out["uid"] = _uid_text(path);
	out["properties"] = _properties(res.ptr(), false);
	r.result = out;
}

void cmd_resource_info(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String path = IronCLI::to_res_path(str(p_inv, "path"));
	if (!ResourceLoader::exists(path)) {
		r.fail("not_found", "Resource not found: " + path);
		return;
	}
	Ref<Resource> res = ResourceLoader::load(path, "", ResourceFormatLoader::CACHE_MODE_IGNORE);
	if (res.is_null()) {
		r.fail("failed", "Failed to load " + path);
		return;
	}
	Dictionary out;
	out["path"] = path;
	out["type"] = res->get_class();
	out["uid"] = _uid_text(path);
	Ref<Script> scr = res->get_script();
	if (scr.is_valid()) {
		out["script"] = scr->get_path();
	}
	List<String> deps;
	ResourceLoader::get_dependencies(path, &deps);
	Array dep_array;
	for (const String &d : deps) {
		dep_array.push_back(d.get_slicec(':', 0) == "uid" ? d : d.get_slicec(':', d.get_slice_count(":") - 1));
	}
	out["dependencies"] = dep_array;
	if (FileAccess::exists(path + ".import")) {
		out["imported"] = true;
	}
	out["properties"] = _properties(res.ptr(), boolean(p_inv, "all"), str(p_inv, "filter"));
	r.result = out;
}

void cmd_resource_set(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String path = IronCLI::to_res_path(str(p_inv, "path"));
	if (!ResourceLoader::exists(path)) {
		r.fail("not_found", "Resource not found: " + path);
		return;
	}
	if (FileAccess::exists(path + ".import")) {
		r.fail("invalid_value", path + " is an imported asset; change its import settings instead");
		return;
	}
	Ref<Resource> res = ResourceLoader::load(path, "", ResourceFormatLoader::CACHE_MODE_IGNORE);
	if (res.is_null()) {
		r.fail("failed", "Failed to load " + path);
		return;
	}
	String prop = str(p_inv, "property");
	Variant previous = res->get(prop);
	String err;
	if (!_set_property(res.ptr(), prop, p_inv.args.get("value", Variant()), err)) {
		r.fail(err.contains("has no property") ? "not_found" : "invalid_value", err);
		return;
	}
	Error e = ResourceSaver::save(res, path);
	if (e != OK) {
		r.fail("io_error", "Failed to save " + path + ": " + itos(e));
		return;
	}
	res->set_path(path, true);
	Dictionary out;
	out["path"] = path;
	out["property"] = prop;
	out["value"] = res->get(prop);
	out["previous"] = previous;
	r.result = out;
}

void cmd_resource_list(const IronCLI::Invocation &p_inv, IronCLI::Result &r) {
	String dir = IronCLI::to_res_path(str(p_inv, "dir", "res://"));
	String type = str(p_inv, "type");
	if (!type.is_empty() && !ClassDB::class_exists(type)) {
		r.fail("not_found", "Unknown class: " + type);
		return;
	}
	int64_t limit = integer(p_inv, "limit", 1000);
	Array items;
	int total = 0;
	List<String> stack;
	stack.push_back(dir);
	while (!stack.is_empty()) {
		String d = stack.front()->get();
		stack.pop_front();
		Ref<DirAccess> da = DirAccess::open(d);
		if (da.is_null()) {
			continue;
		}
		for (const String &sub : da->get_directories()) {
			if (!sub.begins_with(".")) {
				stack.push_back(d.path_join(sub));
			}
		}
		for (const String &f : da->get_files()) {
			if (f.ends_with(".import") || f.ends_with(".uid")) {
				continue;
			}
			String p = d.path_join(f);
			String rtype = ResourceLoader::get_resource_type(p);
			if (rtype.is_empty()) {
				continue;
			}
			if (!type.is_empty() && !(rtype == type || (ClassDB::class_exists(rtype) && ClassDB::is_parent_class(rtype, type)))) {
				continue;
			}
			total++;
			if (items.size() < limit) {
				Dictionary e;
				e["path"] = p;
				e["type"] = rtype;
				items.push_back(e);
			}
		}
	}
	Dictionary out;
	out["count"] = total;
	out["truncated"] = total > items.size();
	out["resources"] = items;
	r.result = out;
}

} // namespace

void iron_cli_register_scene_commands() {
	constexpr IronCLI::ArgType ARG_BOOL = IronCLI::ARG_BOOL;
	constexpr IronCLI::ArgType ARG_INT = IronCLI::ARG_INT;
	constexpr IronCLI::ArgType ARG_JSON = IronCLI::ARG_JSON;
	constexpr IronCLI::ArgType ARG_PATH = IronCLI::ARG_PATH;
	constexpr IronCLI::ArgType ARG_STRING = IronCLI::ARG_STRING;
	auto add = [](const String &p_name, const String &p_group, const String &p_summary, IronCLI::Handler p_handler, const Vector<IronCLI::ArgSpec> &p_pos, const Vector<IronCLI::ArgSpec> &p_flags, const Vector<String> &p_examples, const String &p_output, const String &p_description = String()) {
		IronCLI::CommandSpec c;
		c.name = p_name;
		c.group = p_group;
		c.summary = p_summary;
		c.description = p_description;
		c.positionals = p_pos;
		c.flags = p_flags;
		c.examples = p_examples;
		c.output = p_output;
		c.needs_project = true;
		c.handler = p_handler;
		IronCLI::add_command(c);
	};
	const String scene_doc = "Scenes are loaded from disk (not the cache), edited like the editor does (instanced sub-scenes stay instances) and saved back. Node paths are relative to the root (\".\" is the root). Values are JSON or engine literals; see `iron help --json` \"values\".";

	add("scene new", "scene", "Create a scene file with a root node.", cmd_scene_new,
			{ pos("path", ARG_PATH, "Scene path (res://... or relative); .tscn is added when missing.") },
			{ flag("root-type", ARG_STRING, "Root node class.", "Node3D"), flag("root-name", ARG_STRING, "Root node name (default: file name in PascalCase)."), flag("script", ARG_PATH, "Script to attach to the root."), flag("force", ARG_BOOL, "Overwrite an existing file.") },
			{ "iron scene new res://levels/arena.tscn --root-type Node3D", "iron scene new ui/hud.tscn --root-type Control --script res://ui/Hud.cs" },
			"{scene, root: {name, type, path, children}}", scene_doc);
	add("scene tree", "scene", "Print a scene's node tree (types, scripts, instances, groups).", cmd_scene_tree,
			{ pos("scene", ARG_PATH, "Scene path.") },
			{ flag("node", ARG_STRING, "Start at this node."), flag("depth", ARG_INT, "Maximum depth (-1 = all).", -1), flag("properties", ARG_BOOL, "Include each node's changed properties.") },
			{ "iron scene tree res://main.tscn", "iron scene tree res://main.tscn --node Player --properties" },
			"{scene, root: {name, type, path, script?, instance?, groups?, properties?, children: [...]}}", scene_doc);
	add("scene list", "scene", "List the scene files of the project.", cmd_scene_list,
			{},
			{ flag("dir", ARG_PATH, "Folder to search.", "res://"), flag("details", ARG_BOOL, "Load each scene to report its root type and node count.") },
			{ "iron scene list", "iron scene list --dir res://levels --details" },
			"{count, scenes: [{path, root_type?, root_name?, node_count?}]}");
	add("scene add-node", "scene", "Add a node of a class under a parent and save.", cmd_scene_add_node,
			{ pos("scene", ARG_PATH, "Scene path."), pos("type", ARG_STRING, "Node class, e.g. MeshInstance3D.") },
			{ flag("parent", ARG_STRING, "Parent node path.", "."), flag("name", ARG_STRING, "Node name (default: the class name, made unique)."), flag("props", ARG_JSON, "Properties as a JSON object. \"groups\": [names] puts the node in those groups."), flag("script", ARG_PATH, "Script to attach.") },
			{ "iron scene add-node res://main.tscn Camera3D --name Camera --props '{\"position\": [0, 2, 5], \"current\": true}'", "iron scene add-node res://main.tscn MeshInstance3D --parent World --props '{\"mesh\": \"res://box.tres\"}'" },
			"{scene, node: {name, type, path, properties}}", scene_doc);
	add("scene remove-node", "scene", "Remove a node (and its children) and save.", cmd_scene_remove_node,
			{ pos("scene", ARG_PATH, "Scene path."), pos("node", ARG_STRING, "Node path.") },
			{},
			{ "iron scene remove-node res://main.tscn World/OldLight" },
			"{scene, removed}", scene_doc);
	add("scene instance", "scene", "Instance another scene under a parent and save.", cmd_scene_instance,
			{ pos("scene", ARG_PATH, "Scene to edit."), pos("instance", ARG_PATH, "Scene to instance.") },
			{ flag("parent", ARG_STRING, "Parent node path.", "."), flag("name", ARG_STRING, "Name of the instance."), flag("props", ARG_JSON, "Properties for the instance root as a JSON object.") },
			{ "iron scene instance res://main.tscn res://player.tscn --name Player --props '{\"position\": [0, 1, 0]}'" },
			"{scene, node: {name, type, path, instance}}", scene_doc);
	add("scene get", "scene", "Describe one node: type, script, children, properties and signal connections.", cmd_scene_get,
			{ pos("scene", ARG_PATH, "Scene path."), pos("node", ARG_STRING, "Node path.", false, ".") },
			{ flag("all", ARG_BOOL, "Include properties still at their default."), flag("filter", ARG_STRING, "Only properties whose name contains this.") },
			{ "iron scene get res://main.tscn Player", "iron scene get res://main.tscn . --all --filter transform" },
			"{scene, name, type, path, script?, children, properties: [{name, type, value, changed}], connections}", scene_doc);
	add("scene set", "scene", "Set several properties of a node from a JSON object and save.", cmd_scene_set,
			{ pos("scene", ARG_PATH, "Scene path."), pos("node", ARG_STRING, "Node path."), pos("props", ARG_JSON, "JSON object of property: value. \"groups\": [names] leaves the node in exactly those groups.") },
			{},
			{ "iron scene set res://main.tscn Player '{\"position\": [0, 1, 0], \"visible\": true}'", "iron scene set res://main.tscn Player '{\"groups\": [\"players\", \"damageable\"]}'" },
			"{scene, node, properties}", scene_doc);
	add("scene save", "scene", "Re-save a scene (normalize/upgrade its file) or save a copy with --as.", cmd_scene_save,
			{ pos("scene", ARG_PATH, "Scene path.") },
			{ flag("as", ARG_PATH, "Save to this path instead."), flag("force", ARG_BOOL, "Overwrite the --as target.") },
			{ "iron scene save res://main.tscn", "iron scene save res://main.tscn --as res://main_backup.tscn" },
			"{scene, saved_as, uid}", scene_doc);
	add("scene connect", "scene", "Persistently connect a node's signal to a method on another node (MCP scene_action).", cmd_scene_connect,
			{ pos("scene", ARG_PATH, "Scene path."), pos("source", ARG_STRING, "Emitting node path."), pos("signal", ARG_STRING, "Signal name."), pos("target", ARG_STRING, "Receiving node path."), pos("method", ARG_STRING, "Method name on the target (C# methods must be compiled).") },
			{},
			{ "iron scene connect res://main.tscn Button pressed . OnButtonPressed" },
			"{scene, message}", scene_doc);
	add("scene reparent", "scene", "Move a node under a new parent (MCP scene_action).", cmd_scene_reparent,
			{ pos("scene", ARG_PATH, "Scene path."), pos("node", ARG_STRING, "Node path."), pos("new-parent", ARG_STRING, "New parent node path.") },
			{},
			{ "iron scene reparent res://main.tscn Lamp World" },
			"{scene, message}", scene_doc);
	add("node get", "node", "Read one property of a node in a scene (or list its properties).", cmd_node_get,
			{ pos("scene", ARG_PATH, "Scene path."), pos("node", ARG_STRING, "Node path."), pos("property", ARG_STRING, "Property name (omit to list properties).", false) },
			{ flag("all", ARG_BOOL, "When listing: include properties still at their default.") },
			{ "iron node get res://main.tscn Player position", "iron node get res://main.tscn Player" },
			"{scene, node, name, type, value, changed?} or {scene, node, type, properties}", scene_doc);
	add("node set", "node", "Set one property of a node in a scene and save.", cmd_node_set,
			{ pos("scene", ARG_PATH, "Scene path."), pos("node", ARG_STRING, "Node path."), pos("property", ARG_STRING, "Property name."), pos("value", ARG_JSON, "Value: JSON, engine literal, or a res:// path for resources.") },
			{},
			{ "iron node set res://main.tscn Player position 'Vector3(0, 1, 0)'", "iron node set res://main.tscn Player position '[0, 1, 0]'", "iron node set res://main.tscn Mesh mesh res://box.tres", "iron node set res://main.tscn Player groups '[\"players\"]'" },
			"{scene, node, property, value, previous}", scene_doc);
	add("resource create", "resource", "Create a resource file (.tres) of a class, optionally with properties.", cmd_resource_create,
			{ pos("path", ARG_PATH, "Resource path (.tres added when missing)."), pos("type", ARG_STRING, "Resource class, e.g. StandardMaterial3D.") },
			{ flag("props", ARG_JSON, "Properties as a JSON object."), flag("force", ARG_BOOL, "Overwrite an existing file.") },
			{ "iron resource create res://materials/red.tres StandardMaterial3D --props '{\"albedo_color\": [1, 0, 0, 1]}'" },
			"{path, type, uid, properties}");
	add("resource info", "resource", "Describe a resource: type, uid, dependencies and properties.", cmd_resource_info,
			{ pos("path", ARG_PATH, "Resource path.") },
			{ flag("all", ARG_BOOL, "Include properties still at their default."), flag("filter", ARG_STRING, "Only properties whose name contains this.") },
			{ "iron resource info res://materials/red.tres" },
			"{path, type, uid, script?, dependencies, imported?, properties}");
	add("resource set", "resource", "Set a property of a resource file and save it.", cmd_resource_set,
			{ pos("path", ARG_PATH, "Resource path."), pos("property", ARG_STRING, "Property name."), pos("value", ARG_JSON, "Value (JSON, engine literal or res:// path).") },
			{},
			{ "iron resource set res://materials/red.tres roughness 0.25", "iron resource set res://materials/red.tres albedo_texture res://icon.svg" },
			"{path, property, value, previous}");
	add("resource list", "resource", "List the project's resources, optionally of a class (subclasses included).", cmd_resource_list,
			{},
			{ flag("dir", ARG_PATH, "Folder to search.", "res://"), flag("type", ARG_STRING, "Only resources of this class, e.g. Material or PackedScene."), flag("limit", ARG_INT, "Maximum entries returned.", 1000) },
			{ "iron resource list --type Material", "iron resource list --dir res://audio" },
			"{count, truncated, resources: [{path, type}]}");
}
