// PolygonMeshInstance3D: renders and collides an editable PolygonMesh.
//
// Behavior follows s&box MeshComponent, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/MeshComponent.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "polygon_mesh_instance_3d.h"

#include "core/config/engine.h"
#include "core/io/image.h"
#include "core/object/callable_mp.h"
#include "core/os/os.h"
#include "core/object/class_db.h"
#include "scene/3d/polygon_mesh_compiler_3d.h"
#include "scene/resources/image_texture.h"
#include "scene/resources/material.h"

#ifndef PHYSICS_3D_DISABLED
#include "scene/3d/physics/collision_shape_3d.h"
#include "scene/3d/physics/static_body_3d.h"
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#include "scene/resources/3d/world_3d.h"
#include "servers/physics_3d/physics_server_3d.h"
#endif // PHYSICS_3D_DISABLED

Ref<Material> PolygonMeshInstance3D::fallback_material;

#ifndef PHYSICS_3D_DISABLED
// How long the geometry must be still before a stale decomposition is rebaked in the editor.
static constexpr uint64_t DECOMPOSITION_DEBOUNCE_MSEC = 300;
#endif // PHYSICS_3D_DISABLED

// A neutral two-tone grid: 512 texels with a cell every 64, so at the default texture scale
// a cell is 25 cm and a full tile 2 m. Vertex color tints it, which makes vertex paint visible.
Ref<Material> PolygonMeshInstance3D::get_fallback_material() {
	if (fallback_material.is_valid()) {
		return fallback_material;
	}
	const int size = 64;
	Ref<Image> image = Image::create_empty(size, size, true, Image::FORMAT_RGBA8);
	for (int y = 0; y < size; y++) {
		for (int x = 0; x < size; x++) {
			bool cell = ((x / 8) + (y / 8)) % 2 == 0;
			bool line = x == 0 || y == 0;
			float v = line ? 0.42 : (cell ? 0.62 : 0.56);
			image->set_pixel(x, y, Color(v, v, v));
		}
	}
	image->generate_mipmaps();
	Ref<ImageTexture> texture = ImageTexture::create_from_image(image);
	Ref<StandardMaterial3D> material;
	material.instantiate();
	material->set_texture(BaseMaterial3D::TEXTURE_ALBEDO, texture);
	material->set_flag(BaseMaterial3D::FLAG_ALBEDO_FROM_VERTEX_COLOR, true);
	material->set_roughness(0.9);
	fallback_material = material;
	return fallback_material;
}

void PolygonMeshInstance3D::cleanup_fallback_material() {
	fallback_material.unref();
}

void PolygonMeshInstance3D::_polygon_mesh_changed() {
	dirty = true;
	_queue_rebuild();
	_notify_compiler();
}

PolygonMeshCompiler3D *PolygonMeshInstance3D::_find_compiler() const {
	for (Node *p = get_parent(); p; p = p->get_parent()) {
		PolygonMeshCompiler3D *c = Object::cast_to<PolygonMeshCompiler3D>(p);
		if (c) {
			return c;
		}
	}
	return nullptr;
}

void PolygonMeshInstance3D::_notify_compiler() {
	PolygonMeshCompiler3D *c = get_compiler();
	if (c) {
		c->queue_compile();
	}
}

PolygonMeshCompiler3D *PolygonMeshInstance3D::get_compiler() const {
	return compiler.is_valid() ? ObjectDB::get_instance<PolygonMeshCompiler3D>(compiler) : nullptr;
}

void PolygonMeshInstance3D::_set_compiler(PolygonMeshCompiler3D *p_compiler) {
	ObjectID id = p_compiler ? p_compiler->get_instance_id() : ObjectID();
	if (id == compiler) {
		return;
	}
	compiler = id;
	if (is_inside_tree()) {
		rebuild();
	}
}

void PolygonMeshInstance3D::set_tint(const Color &p_tint) {
	if (tint == p_tint) {
		return;
	}
	tint = p_tint;
	_polygon_mesh_changed();
}

void PolygonMeshInstance3D::set_hide_in_game(bool p_hide) {
	if (hide_in_game == p_hide) {
		return;
	}
	hide_in_game = p_hide;
	_polygon_mesh_changed();
}

void PolygonMeshInstance3D::_queue_rebuild() {
	if (rebuild_queued || !is_inside_tree()) {
		return;
	}
	rebuild_queued = true;
	callable_mp(this, &PolygonMeshInstance3D::rebuild).call_deferred();
}

void PolygonMeshInstance3D::set_editor_hidden_faces(const PackedInt32Array &p_faces) {
	HashSet<int> faces;
	for (int f : p_faces) {
		faces.insert(f);
	}
	bool same = faces.size() == editor_hidden_faces.size();
	for (int f : faces) {
		same = same && editor_hidden_faces.has(f);
	}
	if (same) {
		return;
	}
	editor_hidden_faces = faces;
	_queue_rebuild();
}

PackedInt32Array PolygonMeshInstance3D::get_editor_hidden_faces() const {
	PackedInt32Array r;
	for (int f : editor_hidden_faces) {
		r.push_back(f);
	}
	r.sort();
	return r;
}

void PolygonMeshInstance3D::rebuild() {
	rebuild_queued = false;
	dirty = false;
	if (baked_mesh.is_null()) {
		baked_mesh.instantiate();
	}
	Ref<Material> default_mat = default_material.is_valid() ? default_material : get_fallback_material();
	// A compiler renders compiled meshes; hide-in-game meshes render only in the editor.
	bool render = compiler.is_null() && !(hide_in_game && !Engine::get_singleton()->is_editor_hint());
	if (polygon_mesh.is_valid() && render) {
		// Hide-in-game meshes bake without UV2, which keeps them out of LightmapGI bakes.
		polygon_mesh->bake_into(baked_mesh, default_mat, editor_hidden_faces.is_empty() ? nullptr : &editor_hidden_faces, tint, !hide_in_game);
	} else {
		baked_mesh->clear_surfaces();
	}
	if (get_mesh() != baked_mesh) {
		set_mesh(baked_mesh);
	} else {
		// Same resource with new surfaces; refresh surface overrides and the AABB.
		_mesh_changed();
	}
#ifndef PHYSICS_3D_DISABLED
	_update_collision();
#endif // PHYSICS_3D_DISABLED
	update_gizmos();
}

#ifndef PHYSICS_3D_DISABLED
void PolygonMeshInstance3D::_create_body() {
	if (body.is_valid() || !is_inside_tree()) {
		return;
	}
	PhysicsServer3D *ps = PhysicsServer3D::get_singleton();
	body = ps->body_create();
	ps->body_set_mode(body, PhysicsServer3DEnums::BODY_MODE_STATIC);
	ps->body_set_state(body, PhysicsServer3DEnums::BODY_STATE_TRANSFORM, get_global_transform());
	ps->body_set_space(body, get_world_3d()->get_space());
	ps->body_attach_object_instance_id(body, get_instance_id());
	ps->body_set_collision_layer(body, collision_layer);
	ps->body_set_collision_mask(body, collision_mask);
	ps->body_set_collision_priority(body, collision_priority);
}

void PolygonMeshInstance3D::_free_body() {
	_finish_decomposition_task();
	decomposition_pending = false;
	if (body.is_valid()) {
		PhysicsServer3D::get_singleton()->free_rid(body);
		body = RID();
	}
	collision_parts.clear();
}

void PolygonMeshInstance3D::_update_collision() {
	if (!is_inside_tree()) {
		return;
	}
	bool want = compiler.is_null() && collision_type != COLLISION_NONE && polygon_mesh.is_valid() && polygon_mesh->get_face_count() > 0;
	if (!want) {
		_free_body();
		return;
	}
	_create_body();
	PhysicsServer3D *ps = PhysicsServer3D::get_singleton();
	if (collision_type == COLLISION_DECOMPOSED && Engine::get_singleton()->is_editor_hint() && !_decomposition_current() && !collision_parts.is_empty() && !decomposition.is_empty() && collision_parts[0].shape == decomposition[0]) {
		// The geometry is being edited: the body keeps the shapes it has until the geometry settles and the
		// worker has the new ones.
		decomposition_pending = true;
		decomposition_due = OS::get_singleton()->get_ticks_msec() + DECOMPOSITION_DEBOUNCE_MSEC;
		set_process_internal(true);
		return;
	}
	ps->body_clear_shapes(body);
	collision_parts = bake_collision_parts();
	for (const CollisionPart &part : collision_parts) {
		ps->body_add_shape(body, part.shape->get_rid(), part.transform);
	}
}

Vector<PolygonMeshInstance3D::CollisionPart> PolygonMeshInstance3D::bake_collision_parts() const {
	Vector<CollisionPart> parts;
	if (polygon_mesh.is_null() || collision_type == COLLISION_NONE) {
		return parts;
	}
	switch (collision_type) {
		case COLLISION_HULL: {
			parts.push_back({ polygon_mesh->bake_convex_shape(), Transform3D() });
		} break;
		case COLLISION_BOX: {
			parts.push_back({ polygon_mesh->bake_box_shape(), Transform3D(Basis(), polygon_mesh->get_aabb().get_center()) });
		} break;
		case COLLISION_SIMPLIFIED_HULL: {
			uint32_t hash = polygon_mesh->get_geometry_hash();
			if (simplified_hull.is_null() || simplified_hash != hash || simplified_tolerance != collision_tolerance) {
				simplified_hull = polygon_mesh->bake_simplified_convex_shape(collision_tolerance);
				simplified_hash = hash;
				simplified_tolerance = collision_tolerance;
			}
			parts.push_back({ simplified_hull, Transform3D() });
		} break;
		case COLLISION_DECOMPOSED: {
			if (!_decomposition_current()) {
				decomposition = polygon_mesh->bake_decomposed_shapes(collision_max_hulls);
				decomposition_hash = polygon_mesh->get_geometry_hash();
				decomposition_hulls = collision_max_hulls;
				decomposition_bakes++;
			}
			for (const Ref<Shape3D> &shape : decomposition) {
				parts.push_back({ shape, Transform3D() });
			}
		} break;
		default: {
			parts.push_back({ polygon_mesh->bake_collision_shape(), Transform3D() });
		} break;
	}
	return parts;
}

bool PolygonMeshInstance3D::_decomposition_current() const {
	return !decomposition.is_empty() && polygon_mesh.is_valid() && decomposition_hash == polygon_mesh->get_geometry_hash() && decomposition_hulls == collision_max_hulls;
}

void PolygonMeshInstance3D::_run_decomposition_job() {
	decomposition_job.result = PolygonMesh::decompose_faces(decomposition_job.faces, decomposition_job.hulls);
}

void PolygonMeshInstance3D::_finish_decomposition_task() {
	if (decomposition_task != WorkerThreadPool::INVALID_TASK_ID) {
		WorkerThreadPool::get_singleton()->wait_for_task_completion(decomposition_task);
		decomposition_task = WorkerThreadPool::INVALID_TASK_ID;
	}
}

// Called every frame while a bake is pending or running. A result for geometry that has changed since is dropped.
void PolygonMeshInstance3D::_update_decomposition() {
	if (decomposition_task != WorkerThreadPool::INVALID_TASK_ID) {
		if (!WorkerThreadPool::get_singleton()->is_task_completed(decomposition_task)) {
			return;
		}
		_finish_decomposition_task();
		if (collision_type == COLLISION_DECOMPOSED && polygon_mesh.is_valid() && !_decomposition_current() && decomposition_job.hash == polygon_mesh->get_geometry_hash() && decomposition_job.hulls == collision_max_hulls) {
			decomposition = polygon_mesh->make_decomposed_shapes(decomposition_job.result);
			decomposition_hash = decomposition_job.hash;
			decomposition_hulls = decomposition_job.hulls;
			decomposition_bakes++;
			decomposition_pending = false;
			_update_collision();
		}
		decomposition_job = DecompositionJob();
	}
	if (!decomposition_pending) {
		set_process_internal(false);
	} else if (collision_type != COLLISION_DECOMPOSED || polygon_mesh.is_null() || _decomposition_current()) {
		decomposition_pending = false;
		set_process_internal(false);
		if (collision_type == COLLISION_DECOMPOSED && polygon_mesh.is_valid() && !collision_parts.is_empty() && collision_parts[0].shape != decomposition[0]) {
			// A synchronous bake (scene save, export) made the cache current while the body kept older shapes.
			_update_collision();
		}
	} else if (OS::get_singleton()->get_ticks_msec() >= decomposition_due) {
		decomposition_pending = false;
		decomposition_job.hash = polygon_mesh->get_geometry_hash();
		decomposition_job.hulls = collision_max_hulls;
		decomposition_job.faces = polygon_mesh->get_collision_faces();
		decomposition_task = WorkerThreadPool::get_singleton()->add_task(callable_mp(this, &PolygonMeshInstance3D::_run_decomposition_job), false, "PolygonMesh decomposition");
	}
}

void PolygonMeshInstance3D::flush_collision() {
	_finish_decomposition_task();
	decomposition_job = DecompositionJob();
	decomposition_pending = false;
	if (collision_type == COLLISION_DECOMPOSED) {
		bake_collision_parts(); // Bakes if the geometry changed since the last bake.
		_update_collision();
	}
}

void PolygonMeshInstance3D::set_collision_layer(uint32_t p_layer) {
	collision_layer = p_layer;
	if (body.is_valid()) {
		PhysicsServer3D::get_singleton()->body_set_collision_layer(body, p_layer);
	}
}

void PolygonMeshInstance3D::set_collision_mask(uint32_t p_mask) {
	collision_mask = p_mask;
	if (body.is_valid()) {
		PhysicsServer3D::get_singleton()->body_set_collision_mask(body, p_mask);
	}
}

void PolygonMeshInstance3D::set_collision_layer_value(int p_layer_number, bool p_value) {
	ERR_FAIL_COND_MSG(p_layer_number < 1 || p_layer_number > 32, "Collision layer number must be between 1 and 32 inclusive.");
	uint32_t layer = collision_layer;
	if (p_value) {
		layer |= 1 << (p_layer_number - 1);
	} else {
		layer &= ~(1 << (p_layer_number - 1));
	}
	set_collision_layer(layer);
}

bool PolygonMeshInstance3D::get_collision_layer_value(int p_layer_number) const {
	ERR_FAIL_COND_V_MSG(p_layer_number < 1 || p_layer_number > 32, false, "Collision layer number must be between 1 and 32 inclusive.");
	return collision_layer & (1 << (p_layer_number - 1));
}

void PolygonMeshInstance3D::set_collision_mask_value(int p_layer_number, bool p_value) {
	ERR_FAIL_COND_MSG(p_layer_number < 1 || p_layer_number > 32, "Collision layer number must be between 1 and 32 inclusive.");
	uint32_t mask = collision_mask;
	if (p_value) {
		mask |= 1 << (p_layer_number - 1);
	} else {
		mask &= ~(1 << (p_layer_number - 1));
	}
	set_collision_mask(mask);
}

bool PolygonMeshInstance3D::get_collision_mask_value(int p_layer_number) const {
	ERR_FAIL_COND_V_MSG(p_layer_number < 1 || p_layer_number > 32, false, "Collision layer number must be between 1 and 32 inclusive.");
	return collision_mask & (1 << (p_layer_number - 1));
}

void PolygonMeshInstance3D::set_collision_priority(real_t p_priority) {
	collision_priority = p_priority;
	if (body.is_valid()) {
		PhysicsServer3D::get_singleton()->body_set_collision_priority(body, p_priority);
	}
}
#endif // PHYSICS_3D_DISABLED

void PolygonMeshInstance3D::set_polygon_mesh(const Ref<PolygonMesh> &p_mesh) {
	if (polygon_mesh == p_mesh) {
		return;
	}
	if (polygon_mesh.is_valid()) {
		polygon_mesh->disconnect_changed(callable_mp(this, &PolygonMeshInstance3D::_polygon_mesh_changed));
	}
	polygon_mesh = p_mesh;
	if (polygon_mesh.is_valid()) {
		polygon_mesh->connect_changed(callable_mp(this, &PolygonMeshInstance3D::_polygon_mesh_changed));
	}
	dirty = true;
	if (is_inside_tree()) {
		// Rebuild immediately so callers (and the editor) see the new geometry and collision.
		rebuild();
	}
	update_configuration_warnings();
}

void PolygonMeshInstance3D::set_default_material(const Ref<Material> &p_material) {
	default_material = p_material;
	_polygon_mesh_changed();
}

void PolygonMeshInstance3D::set_collision_tolerance(real_t p_tolerance) {
	collision_tolerance = MAX(p_tolerance, 0);
#ifndef PHYSICS_3D_DISABLED
	if (collision_type == COLLISION_SIMPLIFIED_HULL) {
		_update_collision();
	}
#endif // PHYSICS_3D_DISABLED
	_notify_compiler();
}

void PolygonMeshInstance3D::set_collision_max_hulls(int p_max_hulls) {
	collision_max_hulls = CLAMP(p_max_hulls, 1, 64);
#ifndef PHYSICS_3D_DISABLED
	if (collision_type == COLLISION_DECOMPOSED) {
		_update_collision();
	}
#endif // PHYSICS_3D_DISABLED
	_notify_compiler();
}

void PolygonMeshInstance3D::set_collision_type(CollisionType p_type) {
	collision_type = p_type;
#ifndef PHYSICS_3D_DISABLED
	_update_collision();
#endif // PHYSICS_3D_DISABLED
	_notify_compiler();
	notify_property_list_changed();
}

Node3D *PolygonMeshInstance3D::create_baked_node() const {
	MeshInstance3D *mi = memnew(MeshInstance3D);
	mi->set_name(get_name());
	mi->set_transform(get_transform());
	Ref<Material> default_mat = default_material.is_valid() ? default_material : get_fallback_material();
	if (polygon_mesh.is_valid() && !hide_in_game) {
		Ref<ArrayMesh> new_mesh;
		new_mesh.instantiate();
		HashSet<int> nodraw;
		for (int f : polygon_mesh->find_nodraw_faces()) {
			nodraw.insert(f);
		}
		polygon_mesh->bake_into(new_mesh, default_mat, &nodraw, tint);
		mi->set_mesh(new_mesh);
	}
#ifndef PHYSICS_3D_DISABLED
	if (polygon_mesh.is_valid() && collision_type != COLLISION_NONE) {
		StaticBody3D *sb = memnew(StaticBody3D);
		sb->set_name("StaticBody3D");
		sb->set_collision_layer(collision_layer);
		sb->set_collision_mask(collision_mask);
		sb->set_collision_priority(collision_priority);
		mi->add_child(sb);
		sb->set_owner(mi);
		for (const CollisionPart &part : bake_collision_parts()) {
			CollisionShape3D *cs = memnew(CollisionShape3D);
			cs->set_name("CollisionShape3D");
			cs->set_transform(part.transform);
			cs->set_shape(part.shape);
			sb->add_child(cs, true);
			cs->set_owner(mi);
		}
	}
#endif // PHYSICS_3D_DISABLED
	return mi;
}

void PolygonMeshInstance3D::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_ENTER_TREE: {
			// Scenes saved by the earlier mapping tools store an ArrayMesh with "_iron_mapping" data.
			// Converting the node (Change Type) keeps that mesh; adopt it as the polygon source.
			if (polygon_mesh.is_null() && PolygonMesh::has_legacy_mapping_meta(get_mesh())) {
				Ref<PolygonMesh> migrated = PolygonMesh::create_from_legacy_mapping_mesh(get_mesh());
				if (migrated.is_valid() && migrated->get_face_count() > 0) {
					set_polygon_mesh(migrated);
				}
			}
			// A compiler that compiles when it becomes ready claims the mesh now, so it does not
			// build a render mesh and body only to drop them.
			PolygonMeshCompiler3D *c = _find_compiler();
			if (c && c->is_active() && !c->is_compiled() && !c->is_ready()) {
				compiler = c->get_instance_id();
			} else if (c && c->is_compiled()) {
				c->queue_compile();
			}
			// Build synchronously so physics, navigation baking and scripts see the geometry
			// from the first frame.
			rebuild();
		} break;
		case NOTIFICATION_EXIT_TREE: {
			_notify_compiler();
			compiler = ObjectID();
#ifndef PHYSICS_3D_DISABLED
			_free_body();
#endif // PHYSICS_3D_DISABLED
		} break;
#ifndef PHYSICS_3D_DISABLED
		case NOTIFICATION_INTERNAL_PROCESS: {
			_update_decomposition();
		} break;
#endif // PHYSICS_3D_DISABLED
		case NOTIFICATION_VISIBILITY_CHANGED: {
			_notify_compiler();
		} break;
		case NOTIFICATION_TRANSFORM_CHANGED: {
			_notify_compiler();
#ifndef PHYSICS_3D_DISABLED
			if (body.is_valid()) {
				PhysicsServer3D::get_singleton()->body_set_state(body, PhysicsServer3DEnums::BODY_STATE_TRANSFORM, get_global_transform());
			}
#endif // PHYSICS_3D_DISABLED
		} break;
	}
}

void PolygonMeshInstance3D::_validate_property(PropertyInfo &p_property) const {
	if ((p_property.name == "collision_tolerance" && collision_type != COLLISION_SIMPLIFIED_HULL) || (p_property.name == "collision_max_hulls" && collision_type != COLLISION_DECOMPOSED)) {
		p_property.usage = PROPERTY_USAGE_NO_EDITOR;
	}
	// The render mesh is derived from polygon_mesh and is not saved.
	if (p_property.name == "mesh") {
		p_property.usage = PROPERTY_USAGE_NONE;
	}
#ifndef PHYSICS_3D_DISABLED
	if (collision_type == COLLISION_NONE && (p_property.name == "collision_layer" || p_property.name == "collision_mask" || p_property.name == "collision_priority")) {
		p_property.usage = PROPERTY_USAGE_NO_EDITOR;
	}
#endif // PHYSICS_3D_DISABLED
}

void PolygonMeshInstance3D::_bind_methods() {
#ifndef PHYSICS_3D_DISABLED
	ClassDB::bind_method(D_METHOD("flush_collision"), &PolygonMeshInstance3D::flush_collision);
	ClassDB::bind_method(D_METHOD("get_decomposition_bake_count"), &PolygonMeshInstance3D::get_decomposition_bake_count);
#endif // PHYSICS_3D_DISABLED
	ClassDB::bind_method(D_METHOD("set_polygon_mesh", "polygon_mesh"), &PolygonMeshInstance3D::set_polygon_mesh);
	ClassDB::bind_method(D_METHOD("get_polygon_mesh"), &PolygonMeshInstance3D::get_polygon_mesh);
	ClassDB::bind_method(D_METHOD("set_default_material", "material"), &PolygonMeshInstance3D::set_default_material);
	ClassDB::bind_method(D_METHOD("get_default_material"), &PolygonMeshInstance3D::get_default_material);
	ClassDB::bind_method(D_METHOD("set_collision_type", "type"), &PolygonMeshInstance3D::set_collision_type);
	ClassDB::bind_method(D_METHOD("get_collision_type"), &PolygonMeshInstance3D::get_collision_type);
	ClassDB::bind_method(D_METHOD("set_collision_tolerance", "tolerance"), &PolygonMeshInstance3D::set_collision_tolerance);
	ClassDB::bind_method(D_METHOD("get_collision_tolerance"), &PolygonMeshInstance3D::get_collision_tolerance);
	ClassDB::bind_method(D_METHOD("set_collision_max_hulls", "max_hulls"), &PolygonMeshInstance3D::set_collision_max_hulls);
	ClassDB::bind_method(D_METHOD("get_collision_max_hulls"), &PolygonMeshInstance3D::get_collision_max_hulls);
	ClassDB::bind_method(D_METHOD("set_tint", "tint"), &PolygonMeshInstance3D::set_tint);
	ClassDB::bind_method(D_METHOD("get_tint"), &PolygonMeshInstance3D::get_tint);
	ClassDB::bind_method(D_METHOD("set_hide_in_game", "hide"), &PolygonMeshInstance3D::set_hide_in_game);
	ClassDB::bind_method(D_METHOD("is_hide_in_game"), &PolygonMeshInstance3D::is_hide_in_game);
	ClassDB::bind_method(D_METHOD("get_compiler"), &PolygonMeshInstance3D::get_compiler);
	ClassDB::bind_method(D_METHOD("is_compiled"), &PolygonMeshInstance3D::is_compiled);
	ClassDB::bind_method(D_METHOD("set_editor_hidden_faces", "faces"), &PolygonMeshInstance3D::set_editor_hidden_faces);
	ClassDB::bind_method(D_METHOD("get_editor_hidden_faces"), &PolygonMeshInstance3D::get_editor_hidden_faces);
	ClassDB::bind_method(D_METHOD("rebuild"), &PolygonMeshInstance3D::rebuild);
	ClassDB::bind_method(D_METHOD("get_baked_mesh"), &PolygonMeshInstance3D::get_baked_mesh);
	ClassDB::bind_method(D_METHOD("create_baked_node"), &PolygonMeshInstance3D::create_baked_node);

	ADD_PROPERTY(PropertyInfo(Variant::OBJECT, "polygon_mesh", PROPERTY_HINT_RESOURCE_TYPE, "PolygonMesh"), "set_polygon_mesh", "get_polygon_mesh");
	ADD_PROPERTY(PropertyInfo(Variant::OBJECT, "default_material", PROPERTY_HINT_RESOURCE_TYPE, "BaseMaterial3D,ShaderMaterial"), "set_default_material", "get_default_material");
	ADD_PROPERTY(PropertyInfo(Variant::COLOR, "tint"), "set_tint", "get_tint");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "hide_in_game"), "set_hide_in_game", "is_hide_in_game");

	ADD_GROUP("Collision", "collision_");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "collision_type", PROPERTY_HINT_ENUM, "None,Mesh,Hull,Box,Simplified Hull,Convex Decomposition"), "set_collision_type", "get_collision_type");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "collision_tolerance", PROPERTY_HINT_RANGE, "0,10,0.001,or_greater,suffix:m"), "set_collision_tolerance", "get_collision_tolerance");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "collision_max_hulls", PROPERTY_HINT_RANGE, "1,64,1"), "set_collision_max_hulls", "get_collision_max_hulls");
#ifndef PHYSICS_3D_DISABLED
	ClassDB::bind_method(D_METHOD("set_collision_layer", "layer"), &PolygonMeshInstance3D::set_collision_layer);
	ClassDB::bind_method(D_METHOD("get_collision_layer"), &PolygonMeshInstance3D::get_collision_layer);
	ClassDB::bind_method(D_METHOD("set_collision_mask", "mask"), &PolygonMeshInstance3D::set_collision_mask);
	ClassDB::bind_method(D_METHOD("get_collision_mask"), &PolygonMeshInstance3D::get_collision_mask);
	ClassDB::bind_method(D_METHOD("set_collision_layer_value", "layer_number", "value"), &PolygonMeshInstance3D::set_collision_layer_value);
	ClassDB::bind_method(D_METHOD("get_collision_layer_value", "layer_number"), &PolygonMeshInstance3D::get_collision_layer_value);
	ClassDB::bind_method(D_METHOD("set_collision_mask_value", "layer_number", "value"), &PolygonMeshInstance3D::set_collision_mask_value);
	ClassDB::bind_method(D_METHOD("get_collision_mask_value", "layer_number"), &PolygonMeshInstance3D::get_collision_mask_value);
	ClassDB::bind_method(D_METHOD("set_collision_priority", "priority"), &PolygonMeshInstance3D::set_collision_priority);
	ClassDB::bind_method(D_METHOD("get_collision_priority"), &PolygonMeshInstance3D::get_collision_priority);
	ClassDB::bind_method(D_METHOD("get_collision_rid"), &PolygonMeshInstance3D::get_collision_rid);
	ClassDB::bind_method(D_METHOD("get_collision_shape"), &PolygonMeshInstance3D::get_collision_shape);
	ADD_PROPERTY(PropertyInfo(Variant::INT, "collision_layer", PROPERTY_HINT_LAYERS_3D_PHYSICS), "set_collision_layer", "get_collision_layer");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "collision_mask", PROPERTY_HINT_LAYERS_3D_PHYSICS), "set_collision_mask", "get_collision_mask");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "collision_priority"), "set_collision_priority", "get_collision_priority");
#endif // PHYSICS_3D_DISABLED

	BIND_ENUM_CONSTANT(COLLISION_NONE);
	BIND_ENUM_CONSTANT(COLLISION_MESH);
	BIND_ENUM_CONSTANT(COLLISION_HULL);
	BIND_ENUM_CONSTANT(COLLISION_BOX);
	BIND_ENUM_CONSTANT(COLLISION_SIMPLIFIED_HULL);
	BIND_ENUM_CONSTANT(COLLISION_DECOMPOSED);
}

PolygonMeshInstance3D::PolygonMeshInstance3D() {
	set_notify_transform(true);
}

PolygonMeshInstance3D::~PolygonMeshInstance3D() {
#ifndef PHYSICS_3D_DISABLED
	_free_body();
#endif // PHYSICS_3D_DISABLED
}
