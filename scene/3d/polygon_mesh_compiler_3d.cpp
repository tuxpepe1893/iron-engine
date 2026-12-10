/**************************************************************************/
/*  polygon_mesh_compiler_3d.cpp                                          */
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

// PolygonMeshCompiler3D: compiles PolygonMeshInstance3D sources into chunked static geometry.

#include "polygon_mesh_compiler_3d.h"

#include "core/config/engine.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "scene/3d/polygon_mesh_instance_3d.h"
#include "scene/resources/3d/world_3d.h"
#include "servers/rendering/rendering_server.h"

#ifndef PHYSICS_3D_DISABLED
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#include "servers/physics_3d/physics_server_3d.h"
#endif // PHYSICS_3D_DISABLED

bool PolygonMeshCompiler3D::is_active() const {
	return !Engine::get_singleton()->is_editor_hint() || compile_in_editor;
}

void PolygonMeshCompiler3D::set_chunk_size(real_t p_size) {
	chunk_size = MAX(p_size, real_t(0.0));
	queue_compile();
}

void PolygonMeshCompiler3D::set_compile_in_editor(bool p_enable) {
	if (compile_in_editor == p_enable) {
		return;
	}
	compile_in_editor = p_enable;
	if (!is_inside_tree()) {
		return;
	}
	if (is_active()) {
		compile();
	} else {
		clear();
	}
}

void PolygonMeshCompiler3D::set_lightmap_uv2(bool p_enable) {
	lightmap_uv2 = p_enable;
	queue_compile();
}

void PolygonMeshCompiler3D::_gather_sources(Node *p_node, LocalVector<PolygonMeshInstance3D *> &r_sources) const {
	for (int i = 0; i < p_node->get_child_count(); i++) {
		Node *child = p_node->get_child(i);
		if (Object::cast_to<PolygonMeshCompiler3D>(child)) {
			continue; // A nested compiler owns its own subtree.
		}
		PolygonMeshInstance3D *source = Object::cast_to<PolygonMeshInstance3D>(child);
		if (source && source->get_polygon_mesh().is_valid()) {
			r_sources.push_back(source);
		}
		_gather_sources(child, r_sources);
	}
}

void PolygonMeshCompiler3D::_free_output() {
	RenderingServer *rs = RenderingServer::get_singleton();
	for (Chunk &c : chunks) {
		if (c.instance.is_valid()) {
			rs->free_rid(c.instance);
		}
	}
	chunks.clear();
#ifndef PHYSICS_3D_DISABLED
	for (Body &b : bodies) {
		if (b.rid.is_valid()) {
			PhysicsServer3D::get_singleton()->free_rid(b.rid);
		}
	}
	bodies.clear();
#endif // PHYSICS_3D_DISABLED
}

void PolygonMeshCompiler3D::clear() {
	_free_output();
	LocalVector<ObjectID> old;
	old = sources;
	sources.clear();
	compiled = false;
	for (const ObjectID &id : old) {
		PolygonMeshInstance3D *source = ObjectDB::get_instance<PolygonMeshInstance3D>(id);
		if (source) {
			source->_set_compiler(nullptr);
		}
	}
	update_configuration_warnings();
}

void PolygonMeshCompiler3D::queue_compile() {
	if (compile_queued || !is_inside_tree() || !(compiled || is_active())) {
		return;
	}
	compile_queued = true;
	callable_mp(this, &PolygonMeshCompiler3D::_deferred_compile).call_deferred();
}

void PolygonMeshCompiler3D::_deferred_compile() {
	if (!compile_queued || !is_inside_tree()) {
		compile_queued = false;
		return;
	}
	if (compiled || is_active()) {
		compile();
	} else {
		compile_queued = false;
	}
}

namespace {

// Vertex streams of one (chunk, material) batch, in compiler space.
struct Batch {
	Ref<Material> material;
	PackedVector3Array vertices;
	PackedVector3Array normals;
	PackedFloat32Array tangents;
	PackedColorArray colors;
	PackedVector2Array uvs;
	PackedVector2Array uv2s;
	PackedFloat32Array custom0;
	PackedInt32Array indices;
};

struct SourceInfo {
	PolygonMeshInstance3D *node = nullptr;
	Transform3D xform; // Source to compiler space.
	int chunk = -1;
	bool render = false;
	int tile = -1; // Lightmap tile in the chunk, or -1.
};

struct ChunkBuild {
	Vector3i cell;
	LocalVector<Batch> batches;
	bool uv2 = true;
	int tiles = 0;
	Size2i tile_size;
	int render_sources = 0;
};

} // namespace

void PolygonMeshCompiler3D::compile() {
	compile_queued = false;
	ERR_FAIL_COND_MSG(!is_inside_tree(), "PolygonMeshCompiler3D can only compile inside the scene tree.");
	// Keep sources that stay compiled claimed, so they do not rebuild their own mesh and body
	// in between.
	LocalVector<ObjectID> previous;
	previous = sources;
	_free_output();
	sources.clear();

	LocalVector<PolygonMeshInstance3D *> found;
	_gather_sources(this, found);
	bool in_game = !Engine::get_singleton()->is_editor_hint();
	Transform3D to_local = get_global_transform().affine_inverse();

	// Assign each source to the chunk holding the center of its bounds.
	LocalVector<SourceInfo> infos;
	LocalVector<ChunkBuild> builds;
	HashMap<Vector3i, int> chunk_index;
	for (PolygonMeshInstance3D *node : found) {
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		if (mesh->get_face_count() == 0 || !mesh->is_valid()) {
			if (node->get_compiler() == this) {
				node->_set_compiler(nullptr);
			}
			continue;
		}
		SourceInfo info;
		info.node = node;
		info.xform = to_local * node->get_global_transform();
		info.render = node->is_visible_in_tree() && !(in_game && node->is_hide_in_game());
		Vector3 center = info.xform.xform(mesh->get_aabb().get_center());
		Vector3i cell = chunk_size > 0.0 ? Vector3i((center / chunk_size).floor()) : Vector3i();
		int *existing = chunk_index.getptr(cell);
		if (existing) {
			info.chunk = *existing;
		} else {
			info.chunk = builds.size();
			chunk_index[cell] = info.chunk;
			ChunkBuild b;
			b.cell = cell;
			builds.push_back(b);
		}
		ChunkBuild &b = builds[info.chunk];
		if (info.render) {
			b.render_sources++;
			// Hide-in-game sources render in the editor but stay out of lightmaps.
			bool has_uv2 = lightmap_uv2 && mesh->has_lightmap_uv2() && !node->is_hide_in_game();
			b.uv2 = b.uv2 && has_uv2;
			if (has_uv2) {
				info.tile = b.tiles++;
				Size2i hint = mesh->get_lightmap_size_hint();
				b.tile_size = Size2i(MAX(b.tile_size.x, hint.x), MAX(b.tile_size.y, hint.y));
			}
		}
		infos.push_back(info);
	}

	// Render geometry.
	for (SourceInfo &info : infos) {
		info.node->_set_compiler(this);
		sources.push_back(info.node->get_instance_id());
		if (!info.render) {
			continue;
		}
		ChunkBuild &b = builds[info.chunk];
		bool uv2 = b.uv2 && b.tiles > 0;
		int columns = uv2 ? int(Math::ceil(Math::sqrt(real_t(b.tiles)))) : 1;
		int rows = uv2 ? (b.tiles + columns - 1) / columns : 1;
		// Half a texel of padding per tile edge at the chunk's lightmap size.
		Vector2 tile_scale(1.0 / columns, 1.0 / rows);
		Vector2 padding = b.tile_size.x > 0 && b.tile_size.y > 0 ? Vector2(1.0 / b.tile_size.x, 1.0 / b.tile_size.y) : Vector2();
		Vector2 tile_origin = uv2 ? Vector2(info.tile % columns, info.tile / columns) * tile_scale : Vector2();

		Ref<ArrayMesh> baked;
		baked.instantiate();
		Ref<Material> default_mat = info.node->get_default_material().is_valid() ? info.node->get_default_material() : PolygonMeshInstance3D::get_fallback_material();
		info.node->get_polygon_mesh()->bake_into(baked, default_mat, nullptr, info.node->get_tint(), uv2);

		Basis normal_basis = info.xform.basis.inverse().transposed();
		bool flip = info.xform.basis.determinant() < 0;
		for (int s = 0; s < baked->get_surface_count(); s++) {
			Array arrays = baked->surface_get_arrays(s);
			Ref<Material> mat = baked->surface_get_material(s);
			Batch *batch = nullptr;
			for (Batch &existing : b.batches) {
				if (existing.material == mat) {
					batch = &existing;
					break;
				}
			}
			if (!batch) {
				Batch nb;
				nb.material = mat;
				b.batches.push_back(nb);
				batch = &b.batches[b.batches.size() - 1];
			}
			int base = batch->vertices.size();
			PackedVector3Array vs = arrays[Mesh::ARRAY_VERTEX];
			PackedVector3Array ns = arrays[Mesh::ARRAY_NORMAL];
			PackedFloat32Array ts = arrays[Mesh::ARRAY_TANGENT];
			PackedColorArray cs = arrays[Mesh::ARRAY_COLOR];
			PackedVector2Array us = arrays[Mesh::ARRAY_TEX_UV];
			PackedVector2Array u2s = arrays[Mesh::ARRAY_TEX_UV2];
			PackedFloat32Array c0 = arrays[Mesh::ARRAY_CUSTOM0];
			PackedInt32Array is = arrays[Mesh::ARRAY_INDEX];
			for (int i = 0; i < vs.size(); i++) {
				batch->vertices.push_back(info.xform.xform(vs[i]));
				batch->normals.push_back(i < ns.size() ? normal_basis.xform(ns[i]).normalized() : Vector3(0, 1, 0));
				if (ts.size() >= (i + 1) * 4) {
					Vector3 t = info.xform.basis.xform(Vector3(ts[i * 4], ts[i * 4 + 1], ts[i * 4 + 2])).normalized();
					batch->tangents.push_back(t.x);
					batch->tangents.push_back(t.y);
					batch->tangents.push_back(t.z);
					batch->tangents.push_back(flip ? -ts[i * 4 + 3] : ts[i * 4 + 3]);
				} else {
					batch->tangents.push_back(1);
					batch->tangents.push_back(0);
					batch->tangents.push_back(0);
					batch->tangents.push_back(1);
				}
				batch->colors.push_back(i < cs.size() ? cs[i] : Color(1, 1, 1, 1));
				batch->uvs.push_back(i < us.size() ? us[i] : Vector2());
				if (uv2) {
					Vector2 u = i < u2s.size() ? u2s[i] : Vector2();
					batch->uv2s.push_back(tile_origin + (padding + u * (Vector2(1, 1) - padding * 2)) * tile_scale);
				}
				for (int k = 0; k < 4; k++) {
					batch->custom0.push_back(c0.size() >= (i + 1) * 4 ? c0[i * 4 + k] : (k == 0 ? 1.0f : 0.0f));
				}
			}
			for (int i = 0; i + 2 < is.size(); i += 3) {
				batch->indices.push_back(base + is[i]);
				batch->indices.push_back(base + is[flip ? i + 2 : i + 1]);
				batch->indices.push_back(base + is[flip ? i + 1 : i + 2]);
			}
		}
	}

	RenderingServer *rs = RenderingServer::get_singleton();
	RID scenario = get_world_3d().is_valid() ? get_world_3d()->get_scenario() : RID();
	for (ChunkBuild &b : builds) {
		if (b.batches.is_empty()) {
			continue;
		}
		Chunk chunk;
		chunk.cell = b.cell;
		chunk.source_count = b.render_sources;
		chunk.mesh.instantiate();
		bool uv2 = b.uv2 && b.tiles > 0;
		for (Batch &batch : b.batches) {
			if (batch.indices.is_empty()) {
				continue;
			}
			Array arrays;
			arrays.resize(Mesh::ARRAY_MAX);
			arrays[Mesh::ARRAY_VERTEX] = batch.vertices;
			arrays[Mesh::ARRAY_NORMAL] = batch.normals;
			arrays[Mesh::ARRAY_TANGENT] = batch.tangents;
			arrays[Mesh::ARRAY_COLOR] = batch.colors;
			arrays[Mesh::ARRAY_TEX_UV] = batch.uvs;
			if (uv2) {
				arrays[Mesh::ARRAY_TEX_UV2] = batch.uv2s;
			}
			arrays[Mesh::ARRAY_CUSTOM0] = batch.custom0;
			arrays[Mesh::ARRAY_INDEX] = batch.indices;
			uint64_t flags = uint64_t(Mesh::ARRAY_CUSTOM_RGBA_FLOAT) << Mesh::ARRAY_FORMAT_CUSTOM0_SHIFT;
			chunk.mesh->add_surface_from_arrays(Mesh::PRIMITIVE_TRIANGLES, arrays, TypedArray<Array>(), Dictionary(), flags);
			chunk.mesh->surface_set_material(chunk.mesh->get_surface_count() - 1, batch.material);
		}
		if (uv2) {
			int columns = int(Math::ceil(Math::sqrt(real_t(b.tiles))));
			int rows = (b.tiles + columns - 1) / columns;
			Size2i tile = b.tile_size.x > 0 && b.tile_size.y > 0 ? b.tile_size : Size2i(64, 64);
			chunk.mesh->set_lightmap_size_hint(Size2i(tile.x * columns, tile.y * rows));
		}
		chunk.mesh->set_name(vformat("Chunk %d,%d,%d", b.cell.x, b.cell.y, b.cell.z));
		chunk.instance = rs->instance_create();
		rs->instance_set_base(chunk.instance, chunk.mesh->get_rid());
		rs->instance_attach_object_instance_id(chunk.instance, get_instance_id());
		rs->instance_set_scenario(chunk.instance, scenario);
		rs->instance_set_transform(chunk.instance, get_global_transform());
		rs->instance_set_visible(chunk.instance, is_visible_in_tree());
		chunks.push_back(chunk);
	}

#ifndef PHYSICS_3D_DISABLED
	// One static body per chunk and collision settings: one concave shape for the mesh
	// colliders, one convex shape per hull collider.
	PhysicsServer3D *ps = PhysicsServer3D::get_singleton();
	RID space = get_world_3d().is_valid() ? get_world_3d()->get_space() : RID();
	struct BodyKey {
		int chunk;
		uint32_t layer;
		uint32_t mask;
		real_t priority;
	};
	LocalVector<BodyKey> keys;
	LocalVector<PackedVector3Array> concave;
	for (const SourceInfo &info : infos) {
		PolygonMeshInstance3D *node = info.node;
		if (node->get_collision_type() == PolygonMeshInstance3D::COLLISION_NONE) {
			continue;
		}
		int body = -1;
		for (uint32_t k = 0; k < keys.size(); k++) {
			if (keys[k].chunk == info.chunk && keys[k].layer == node->get_collision_layer() && keys[k].mask == node->get_collision_mask() && keys[k].priority == node->get_collision_priority()) {
				body = k;
				break;
			}
		}
		if (body < 0) {
			body = keys.size();
			keys.push_back({ info.chunk, node->get_collision_layer(), node->get_collision_mask(), node->get_collision_priority() });
			concave.push_back(PackedVector3Array());
			Body b;
			b.rid = ps->body_create();
			ps->body_set_mode(b.rid, PhysicsServer3DEnums::BODY_MODE_STATIC);
			ps->body_set_state(b.rid, PhysicsServer3DEnums::BODY_STATE_TRANSFORM, get_global_transform());
			ps->body_set_space(b.rid, space);
			ps->body_attach_object_instance_id(b.rid, get_instance_id());
			ps->body_set_collision_layer(b.rid, node->get_collision_layer());
			ps->body_set_collision_mask(b.rid, node->get_collision_mask());
			ps->body_set_collision_priority(b.rid, node->get_collision_priority());
			bodies.push_back(b);
		}
		Ref<PolygonMesh> mesh = node->get_polygon_mesh();
		if (node->get_collision_type() != PolygonMeshInstance3D::COLLISION_MESH) {
			for (const PolygonMeshInstance3D::CollisionPart &part : node->bake_collision_parts()) {
				ps->body_add_shape(bodies[body].rid, part.shape->get_rid(), info.xform * part.transform);
				bodies[body].shapes.push_back(part.shape);
			}
		} else {
			PackedVector3Array faces = mesh->get_collision_faces();
			PackedVector3Array &out = concave[body];
			for (const Vector3 &v : faces) {
				out.push_back(info.xform.xform(v));
			}
			if (info.xform.basis.determinant() < 0) {
				for (int i = out.size() - faces.size(); i + 2 < out.size(); i += 3) {
					Vector3 t = out[i + 1];
					out.set(i + 1, out[i + 2]);
					out.set(i + 2, t);
				}
			}
		}
	}
	for (uint32_t k = 0; k < keys.size(); k++) {
		if (concave[k].is_empty()) {
			continue;
		}
		Ref<ConcavePolygonShape3D> shape;
		shape.instantiate();
		shape->set_faces(concave[k]);
		ps->body_add_shape(bodies[k].rid, shape->get_rid());
		bodies[k].shapes.push_back(shape);
	}
#endif // PHYSICS_3D_DISABLED

	compiled = true;
	for (const ObjectID &id : previous) {
		PolygonMeshInstance3D *old = ObjectDB::get_instance<PolygonMeshInstance3D>(id);
		if (old && old->get_compiler() == this && !sources.has(id)) {
			old->_set_compiler(nullptr);
		}
	}
	update_configuration_warnings();
}

void PolygonMeshCompiler3D::_update_transforms() {
	Transform3D t = get_global_transform();
	for (const Chunk &c : chunks) {
		RenderingServer::get_singleton()->instance_set_transform(c.instance, t);
	}
#ifndef PHYSICS_3D_DISABLED
	for (const Body &b : bodies) {
		PhysicsServer3D::get_singleton()->body_set_state(b.rid, PhysicsServer3DEnums::BODY_STATE_TRANSFORM, t);
	}
#endif // PHYSICS_3D_DISABLED
}

void PolygonMeshCompiler3D::_update_visibility() {
	bool visible = is_visible_in_tree();
	for (const Chunk &c : chunks) {
		RenderingServer::get_singleton()->instance_set_visible(c.instance, visible);
	}
}

Ref<ArrayMesh> PolygonMeshCompiler3D::get_chunk_mesh(int p_index) const {
	ERR_FAIL_INDEX_V(p_index, int(chunks.size()), Ref<ArrayMesh>());
	return chunks[p_index].mesh;
}

Vector3i PolygonMeshCompiler3D::get_chunk_cell(int p_index) const {
	ERR_FAIL_INDEX_V(p_index, int(chunks.size()), Vector3i());
	return chunks[p_index].cell;
}

RID PolygonMeshCompiler3D::get_chunk_instance(int p_index) const {
	ERR_FAIL_INDEX_V(p_index, int(chunks.size()), RID());
	return chunks[p_index].instance;
}

int PolygonMeshCompiler3D::get_body_count() const {
#ifndef PHYSICS_3D_DISABLED
	return bodies.size();
#else
	return 0;
#endif // PHYSICS_3D_DISABLED
}

RID PolygonMeshCompiler3D::get_body(int p_index) const {
#ifndef PHYSICS_3D_DISABLED
	ERR_FAIL_INDEX_V(p_index, int(bodies.size()), RID());
	return bodies[p_index].rid;
#else
	return RID();
#endif // PHYSICS_3D_DISABLED
}

TypedArray<Node> PolygonMeshCompiler3D::get_sources() const {
	TypedArray<Node> r;
	for (const ObjectID &id : sources) {
		Node *n = ObjectDB::get_instance<Node>(id);
		if (n) {
			r.push_back(n);
		}
	}
	return r;
}

Array PolygonMeshCompiler3D::get_bake_meshes() {
	// LightmapGI visits this node before its children: compiling here also takes the sources'
	// own render meshes away, so they are not baked twice.
	if (!compiled && is_inside_tree()) {
		compile();
	}
	Array r;
	for (const Chunk &c : chunks) {
		bool has_uv2 = c.mesh->get_surface_count() > 0 && (c.mesh->surface_get_format(0) & Mesh::ARRAY_FORMAT_TEX_UV2);
		r.push_back(has_uv2 ? Ref<Mesh>(c.mesh) : Ref<Mesh>());
		r.push_back(Transform3D());
	}
	return r;
}

RID PolygonMeshCompiler3D::get_bake_mesh_instance(int p_index) {
	if (!compiled && is_inside_tree()) {
		compile();
	}
	ERR_FAIL_INDEX_V(p_index, int(chunks.size()), RID());
	return chunks[p_index].instance;
}

PackedStringArray PolygonMeshCompiler3D::get_configuration_warnings() const {
	PackedStringArray warnings = Node3D::get_configuration_warnings();
	if (!lightmap_uv2) {
		return warnings;
	}
	LocalVector<PolygonMeshInstance3D *> found;
	_gather_sources(const_cast<PolygonMeshCompiler3D *>(this), found);
	int missing = 0, stale = 0;
	for (PolygonMeshInstance3D *source : found) {
		Ref<PolygonMesh> mesh = source->get_polygon_mesh();
		if (source->is_hide_in_game()) {
			continue;
		}
		if (!mesh->has_lightmap_uv2()) {
			missing++;
		} else if (!mesh->is_lightmap_uv2_current()) {
			stale++;
		}
	}
	if (missing > 0 && missing < int(found.size())) {
		warnings.push_back(vformat(RTR("%d source mesh(es) have no lightmap UV2, so the chunks holding them cannot be lightmapped. Generate Lightmap UV2 in the mapping tools."), missing));
	}
	if (stale > 0) {
		warnings.push_back(vformat(RTR("%d source mesh(es) changed after their lightmap UV2 was generated. Generate it again before baking lightmaps."), stale));
	}
	return warnings;
}

void PolygonMeshCompiler3D::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_READY: {
			if (is_active() && !compiled) {
				compile();
			}
		} break;
		case NOTIFICATION_EXIT_TREE: {
			compile_queued = false;
			clear();
		} break;
		case NOTIFICATION_TRANSFORM_CHANGED: {
			_update_transforms();
		} break;
		case NOTIFICATION_VISIBILITY_CHANGED: {
			_update_visibility();
		} break;
	}
}

void PolygonMeshCompiler3D::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_chunk_size", "size"), &PolygonMeshCompiler3D::set_chunk_size);
	ClassDB::bind_method(D_METHOD("get_chunk_size"), &PolygonMeshCompiler3D::get_chunk_size);
	ClassDB::bind_method(D_METHOD("set_compile_in_editor", "enable"), &PolygonMeshCompiler3D::set_compile_in_editor);
	ClassDB::bind_method(D_METHOD("is_compile_in_editor"), &PolygonMeshCompiler3D::is_compile_in_editor);
	ClassDB::bind_method(D_METHOD("set_lightmap_uv2", "enable"), &PolygonMeshCompiler3D::set_lightmap_uv2);
	ClassDB::bind_method(D_METHOD("get_lightmap_uv2"), &PolygonMeshCompiler3D::get_lightmap_uv2);
	ClassDB::bind_method(D_METHOD("is_active"), &PolygonMeshCompiler3D::is_active);
	ClassDB::bind_method(D_METHOD("compile"), &PolygonMeshCompiler3D::compile);
	ClassDB::bind_method(D_METHOD("clear"), &PolygonMeshCompiler3D::clear);
	ClassDB::bind_method(D_METHOD("is_compiled"), &PolygonMeshCompiler3D::is_compiled);
	ClassDB::bind_method(D_METHOD("queue_compile"), &PolygonMeshCompiler3D::queue_compile);
	ClassDB::bind_method(D_METHOD("get_chunk_count"), &PolygonMeshCompiler3D::get_chunk_count);
	ClassDB::bind_method(D_METHOD("get_chunk_mesh", "index"), &PolygonMeshCompiler3D::get_chunk_mesh);
	ClassDB::bind_method(D_METHOD("get_chunk_cell", "index"), &PolygonMeshCompiler3D::get_chunk_cell);
	ClassDB::bind_method(D_METHOD("get_chunk_instance", "index"), &PolygonMeshCompiler3D::get_chunk_instance);
	ClassDB::bind_method(D_METHOD("get_body_count"), &PolygonMeshCompiler3D::get_body_count);
	ClassDB::bind_method(D_METHOD("get_body", "index"), &PolygonMeshCompiler3D::get_body);
	ClassDB::bind_method(D_METHOD("get_sources"), &PolygonMeshCompiler3D::get_sources);
	ClassDB::bind_method(D_METHOD("get_bake_meshes"), &PolygonMeshCompiler3D::get_bake_meshes);
	ClassDB::bind_method(D_METHOD("get_bake_mesh_instance", "index"), &PolygonMeshCompiler3D::get_bake_mesh_instance);

	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "chunk_size", PROPERTY_HINT_RANGE, "0,1024,0.5,or_greater,suffix:m"), "set_chunk_size", "get_chunk_size");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "compile_in_editor"), "set_compile_in_editor", "is_compile_in_editor");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "lightmap_uv2"), "set_lightmap_uv2", "get_lightmap_uv2");
}

PolygonMeshCompiler3D::PolygonMeshCompiler3D() {
	set_notify_transform(true);
}

PolygonMeshCompiler3D::~PolygonMeshCompiler3D() {
	_free_output();
}
