/**************************************************************************/
/*  world_partition_3d.cpp                                                */
/**************************************************************************/
/*                         This file is part of:                          */
/*                              IRON ENGINE                               */
/*               https://github.com/tuxpepe1893/iron-engine               */
/**************************************************************************/
/* Copyright (c) 2026-present David Tatikashvili and                      */
/*                           Iron Engine contributors (see AUTHORS.md).   */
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

#include "world_partition_3d.h"

#include "core/config/engine.h"
#include "core/io/resource_loader.h"
#include "core/object/class_db.h"
#include "core/os/os.h"
#include "core/templates/hash_set.h"
#include "scene/3d/camera_3d.h"
#include "scene/main/viewport.h"
#include "scene/resources/packed_scene.h"

WorldPartition3D::WorldPartition3D() {
	set_process_internal(true);
}
WorldPartition3D::~WorldPartition3D() {
	// Balance every threaded request. Shutdown may wait for outstanding I/O, gameplay never does.
	for (const Pending &item : pending) {
		ResourceLoader::load_threaded_get(item.path);
	}
}
void WorldPartition3D::clear_resident() {
	for (const KeyValue<Vector3i, ObjectID> &entry : resident) {
		Node *node = Object::cast_to<Node>(ObjectDB::get_instance(entry.value));
		if (node) {
			remove_child(node);
			node->queue_free();
		}
	}
	resident.clear();
	retry_after.clear();
	generation++;
	last_scan = 0;
}
void WorldPartition3D::set_cells(const Dictionary &value) {
	Dictionary validated;
	for (const Variant *key = value.next(); key; key = value.next(key)) {
		ERR_FAIL_COND_MSG(key->get_type() != Variant::VECTOR3I || value[*key].get_type() != Variant::STRING, "World cells require Vector3i coordinates and PackedScene file paths.");
		String path = value[*key];
		ERR_FAIL_COND_MSG(path.is_empty(), "World cell path cannot be empty.");
		validated[*key] = path;
	}
	clear_resident();
	cells = validated;
}
void WorldPartition3D::set_cell_size(real_t value) {
	ERR_FAIL_COND(!Math::is_finite(value) || value < 1 || value > 65536);
	ERR_FAIL_COND_MSG(origin_cell != Vector3i(), "Cell size cannot change after rebasing the world.");
	clear_resident();
	cell_size = value;
}
Vector3i WorldPartition3D::coordinate_for(const Vector3 &local) const {
	return origin_cell + Vector3i(Math::floor(local.x / cell_size + 0.5), Math::floor(local.y / cell_size + 0.5), Math::floor(local.z / cell_size + 0.5));
}
Vector3 WorldPartition3D::local_for(const Vector3i &coordinate) const {
	return Vector3(double(coordinate.x) - origin_cell.x, double(coordinate.y) - origin_cell.y, double(coordinate.z) - origin_cell.z) * cell_size;
}
PackedFloat64Array WorldPartition3D::get_world_position(const Vector3 &local) const {
	PackedFloat64Array result;
	for (int axis = 0; axis < 3; axis++) {
		result.push_back(double(origin_cell[axis]) * cell_size + local[axis]);
	}
	return result;
}
void WorldPartition3D::update_streaming() {
	if (!enabled || (Engine::get_singleton()->is_editor_hint() && !editor_preview)) {
		return;
	}
	Node3D *focus = focus_path.is_empty() ? get_viewport()->get_camera_3d() : Object::cast_to<Node3D>(get_node_or_null(focus_path));
	if (!focus || !focus->is_inside_tree()) {
		return;
	}
	Vector3 local = to_local(focus->get_global_position());
	if (!local.is_finite()) {
		return;
	}
	Vector3i center = coordinate_for(local);
	// All moving actors must be descendants when rebasing is enabled. Integer cell
	// coordinates retain absolute placement; physics/render transforms stay nearby.
	if (rebase_origin && is_ancestor_of(focus) && local.length() > cell_size * 8) {
		Vector3 shift = local_for(center);
		origin_cell = center;
		for (int i = 0; i < get_child_count(); i++) {
			Node3D *node = Object::cast_to<Node3D>(get_child(i));
			if (node) {
				node->set_position(node->get_position() - shift);
				node->reset_physics_interpolation();
			}
		}
		emit_signal("origin_shifted", shift);
	}
	uint64_t now = OS::get_singleton()->get_ticks_msec();
	uint64_t start = OS::get_singleton()->get_ticks_usec();
	int changes = 0;
	int retain = resident.size() + pending.size() >= uint32_t(max_resident) ? load_radius : MAX(unload_radius, load_radius + 1);
	Vector<Vector3i> obsolete;
	for (const KeyValue<Vector3i, ObjectID> &entry : resident) {
		Vector3i delta = (entry.key - center).abs();
		if (MAX(delta.x, MAX(delta.y, delta.z)) > retain || !ObjectDB::get_instance(entry.value)) {
			obsolete.push_back(entry.key);
		}
	}
	if (resident.size() > uint32_t(max_resident) + obsolete.size()) {
		Vector<Vector3i> candidates;
		HashSet<Vector3i> scheduled;
		for (const Vector3i &coordinate : obsolete) {
			scheduled.insert(coordinate);
		}
		for (const KeyValue<Vector3i, ObjectID> &entry : resident) {
			if (!scheduled.has(entry.key)) {
				candidates.push_back(entry.key);
			}
		}
		auto farther = [center](const Vector3i &a, const Vector3i &b) {
			return (Vector3(a) - Vector3(center)).length_squared() > (Vector3(b) - Vector3(center)).length_squared();
		};
		candidates.sort_custom<decltype(farther)>(farther);
		for (const Vector3i &coordinate : candidates) {
			if (resident.size() <= uint32_t(max_resident) + obsolete.size()) {
				break;
			}
			obsolete.push_back(coordinate);
		}
	}
	for (const Vector3i &coordinate : obsolete) {
		Node *node = Object::cast_to<Node>(ObjectDB::get_instance(resident[coordinate]));
		if (node) {
			emit_signal("cell_unloading", coordinate, node);
			remove_child(node);
			node->queue_free();
		}
		resident.erase(coordinate);
		changes++;
		if (OS::get_singleton()->get_ticks_usec() - start >= activation_budget_ms * 1000) {
			break;
		}
	}
	for (int i = pending.size() - 1; i >= 0; i--) {
		if (changes && OS::get_singleton()->get_ticks_usec() - start >= activation_budget_ms * 1000) {
			break;
		}
		Pending item = pending[i];
		auto status = ResourceLoader::load_threaded_get_status(item.path);
		if (status == ResourceLoader::THREAD_LOAD_IN_PROGRESS) {
			continue;
		}
		Ref<PackedScene> scene = ResourceLoader::load_threaded_get(item.path);
		pending.remove_at(i);
		if (item.generation != generation) {
			continue;
		}
		Vector3i delta = (item.coordinate - center).abs();
		if (MAX(delta.x, MAX(delta.y, delta.z)) > load_radius || resident.size() >= uint32_t(max_resident)) {
			continue;
		}
		if (scene.is_null()) {
			retry_after[item.coordinate] = now + 5000;
			emit_signal("cell_failed", item.coordinate, item.path);
			continue;
		}
		Node *instance = scene->instantiate();
		Node3D *node = Object::cast_to<Node3D>(instance);
		if (!node) {
			if (instance) {
				memdelete(instance);
			}
			retry_after[item.coordinate] = now + 5000;
			emit_signal("cell_failed", item.coordinate, item.path);
			continue;
		}
		node->set_position(node->get_position() + local_for(item.coordinate));
		resident[item.coordinate] = node->get_instance_id();
		add_child(node);
		emit_signal("cell_loaded", item.coordinate, node);
		changes++;
	}
	last_activation_ms = (OS::get_singleton()->get_ticks_usec() - start) / 1000.0;
	if (pending.size() >= max_requests || resident.size() + pending.size() >= uint32_t(max_resident)) {
		return;
	}
	if (last_scan && now - last_scan < 100 && center == last_focus_cell) {
		return;
	}
	last_scan = now;
	last_focus_cell = center;
	candidate_checks = 0;
	// Expanding rings query only the nearby grid, independent of total world size.
	for (int ring = 0; ring <= load_radius; ring++) {
		for (int z = -ring; z <= ring; z++) {
			for (int y = -ring; y <= ring; y++) {
				for (int x = -ring; x <= ring; x++) {
					if (MAX(Math::abs(x), MAX(Math::abs(y), Math::abs(z))) != ring) {
						continue;
					}
					Vector3i coordinate = center + Vector3i(x, y, z);
					candidate_checks++;
					if (!cells.has(coordinate) || resident.has(coordinate)) {
						continue;
					}
					const uint64_t *retry = retry_after.getptr(coordinate);
					if (retry && now < *retry) {
						continue;
					}
					bool requested = false;
					for (const Pending &item : pending) {
						if (item.coordinate == coordinate && item.generation == generation) {
							requested = true;
							break;
						}
					}
					if (requested) {
						continue;
					}
					String path = cells[coordinate];
					if (ResourceLoader::load_threaded_request(path, "PackedScene", false, ResourceLoader::CACHE_MODE_IGNORE) == OK) {
						pending.push_back({ coordinate, path, generation });
					} else {
						retry_after[coordinate] = now + 5000;
						emit_signal("cell_failed", coordinate, path);
					}
					if (pending.size() >= max_requests || resident.size() + pending.size() >= uint32_t(max_resident)) {
						return;
					}
				}
			}
		}
	}
}
Dictionary WorldPartition3D::get_streaming_stats() const {
	Dictionary stats;
	stats["manifest_cells"] = cells.size();
	stats["resident_cells"] = resident.size();
	stats["pending_cells"] = pending.size();
	stats["candidate_checks"] = candidate_checks;
	stats["activation_ms"] = last_activation_ms;
	stats["origin_cell"] = origin_cell;
	return stats;
}
void WorldPartition3D::_notification(int what) {
	if (what == NOTIFICATION_INTERNAL_PROCESS && is_inside_tree()) {
		update_streaming();
	}
}
void WorldPartition3D::_bind_methods() {
#define WORLD_PROPERTY(type, name) \
	ClassDB::bind_method(D_METHOD("set_" #name, "value"), &WorldPartition3D::set_##name); \
	ClassDB::bind_method(D_METHOD("get_" #name), &WorldPartition3D::get_##name); \
	ADD_PROPERTY(PropertyInfo(type, #name), "set_" #name, "get_" #name)
	WORLD_PROPERTY(Variant::DICTIONARY, cells);
	WORLD_PROPERTY(Variant::NODE_PATH, focus_path);
	WORLD_PROPERTY(Variant::FLOAT, cell_size);
	WORLD_PROPERTY(Variant::INT, load_radius);
	WORLD_PROPERTY(Variant::INT, unload_radius);
	WORLD_PROPERTY(Variant::INT, max_resident);
	WORLD_PROPERTY(Variant::INT, max_requests);
	WORLD_PROPERTY(Variant::FLOAT, activation_budget_ms);
	WORLD_PROPERTY(Variant::BOOL, enabled);
	WORLD_PROPERTY(Variant::BOOL, editor_preview);
	WORLD_PROPERTY(Variant::BOOL, rebase_origin);
#undef WORLD_PROPERTY
	ClassDB::bind_method(D_METHOD("get_streaming_stats"), &WorldPartition3D::get_streaming_stats);
	ClassDB::bind_method(D_METHOD("get_world_position", "local_position"), &WorldPartition3D::get_world_position);
	ADD_SIGNAL(MethodInfo("cell_loaded", PropertyInfo(Variant::VECTOR3I, "coordinate"), PropertyInfo(Variant::OBJECT, "node", PROPERTY_HINT_NODE_TYPE, "Node3D")));
	ADD_SIGNAL(MethodInfo("cell_unloading", PropertyInfo(Variant::VECTOR3I, "coordinate"), PropertyInfo(Variant::OBJECT, "node", PROPERTY_HINT_NODE_TYPE, "Node3D")));
	ADD_SIGNAL(MethodInfo("cell_failed", PropertyInfo(Variant::VECTOR3I, "coordinate"), PropertyInfo(Variant::STRING, "path")));
	ADD_SIGNAL(MethodInfo("origin_shifted", PropertyInfo(Variant::VECTOR3, "shift")));
}
