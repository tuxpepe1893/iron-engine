// PolygonMesh core: storage, serialization, adjacency, selection helpers and baking.
//
// Portions ported from s&box, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh.cs, PolygonMesh.Bake.cs,
// PolygonMesh.Serialize.cs and HalfEdgeMesh/HalfEdgeMesh*.cs, and
// game/addons/tools/Code/Scene/Mesh/Tools/EdgeTool.cs and FaceTool.cs (paths, select by normal).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "polygon_mesh.h"

#include "core/config/engine.h"
#include "core/math/geometry_2d.h"
#include "core/math/geometry_3d.h"
#include "core/templates/hash_set.h"
#include "scene/resources/surface_tool.h"
#include "scene/resources/texture.h"

#ifndef PHYSICS_3D_DISABLED
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#endif // PHYSICS_3D_DISABLED

void PolygonMesh::changed() {
	topology_version++;
	emit_changed();
}

void PolygonMesh::_ensure_topology() const {
	if (cache_version == topology_version) {
		return;
	}
	edge_map.clear();
	vertex_faces.clear();
	vertex_faces.resize(vertices.size());
	for (uint32_t f = 0; f < faces.size(); f++) {
		const LocalVector<Corner> &cs = faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			if (a < 0 || a >= int(vertices.size()) || b < 0 || b >= int(vertices.size())) {
				continue;
			}
			HalfEdge he;
			he.face = f;
			he.corner = i;
			edge_map[edge_key(a, b)].push_back(he);
			LocalVector<int> &vf = vertex_faces[a];
			if (vf.is_empty() || vf[vf.size() - 1] != int(f)) {
				if (vf.find(f) < 0) {
					vf.push_back(f);
				}
			}
		}
	}
	cache_version = topology_version;
}

// ---------------------------------------------------------------------------
// Serialization

Dictionary PolygonMesh::get_data() const {
	Dictionary d;
	d["version"] = DATA_VERSION;
	PackedVector3Array vs;
	vs.resize(vertices.size());
	for (uint32_t i = 0; i < vertices.size(); i++) {
		vs.set(i, vertices[i]);
	}
	int corner_count = 0;
	for (const Face &f : faces) {
		corner_count += f.corners.size();
	}
	PackedInt32Array sizes, indices, mats;
	PackedVector2Array uvs;
	PackedColorArray colors, blends;
	PackedByteArray smoothing;
	PackedVector2Array uv2s;
	sizes.resize(faces.size());
	mats.resize(faces.size());
	indices.resize(corner_count);
	uvs.resize(corner_count);
	colors.resize(corner_count);
	blends.resize(corner_count);
	smoothing.resize(corner_count);
	if (lightmap_uv2) {
		uv2s.resize(corner_count);
	}
	bool any_color = false, any_blend = false, any_smoothing = false;
	int c = 0;
	for (uint32_t f = 0; f < faces.size(); f++) {
		sizes.set(f, faces[f].corners.size());
		mats.set(f, faces[f].material);
		for (const Corner &k : faces[f].corners) {
			indices.set(c, k.vertex);
			uvs.set(c, k.uv);
			colors.set(c, k.color);
			blends.set(c, k.blend);
			smoothing.set(c, k.edge_smoothing);
			if (lightmap_uv2) {
				uv2s.set(c, k.uv2);
			}
			any_color = any_color || k.color != Color(1, 1, 1, 1);
			any_blend = any_blend || k.blend != Color(1, 0, 0, 0);
			any_smoothing = any_smoothing || k.edge_smoothing != EDGE_SMOOTHING_DEFAULT;
			c++;
		}
	}
	d["vertices"] = vs;
	d["face_sizes"] = sizes;
	d["face_vertices"] = indices;
	d["face_materials"] = mats;
	d["uvs"] = uvs;
	// Optional streams are omitted when they hold only defaults, keeping scenes small.
	if (any_color) {
		d["colors"] = colors;
	}
	if (any_blend) {
		d["blends"] = blends;
	}
	if (any_smoothing) {
		d["edge_smoothing"] = smoothing;
	}
	if (lightmap_uv2) {
		d["lightmap_uv2"] = uv2s;
		d["lightmap_size_hint"] = lightmap_size_hint;
		d["lightmap_geometry_hash"] = int64_t(lightmap_geometry_hash);
	}
	return d;
}

void PolygonMesh::set_data(const Dictionary &p_data) {
	int version = p_data.get("version", DATA_VERSION);
	ERR_FAIL_COND_MSG(version > DATA_VERSION, vformat("PolygonMesh data version %d is newer than this engine supports (%d).", version, DATA_VERSION));
	PackedVector3Array vs = p_data.get("vertices", PackedVector3Array());
	PackedInt32Array sizes = p_data.get("face_sizes", PackedInt32Array());
	PackedInt32Array indices = p_data.get("face_vertices", PackedInt32Array());
	PackedInt32Array mats = p_data.get("face_materials", PackedInt32Array());
	PackedVector2Array uvs = p_data.get("uvs", PackedVector2Array());
	PackedColorArray colors = p_data.get("colors", PackedColorArray());
	PackedColorArray blends = p_data.get("blends", PackedColorArray());
	PackedByteArray smoothing = p_data.get("edge_smoothing", PackedByteArray());
	PackedVector2Array uv2s = p_data.get("lightmap_uv2", PackedVector2Array());

	int corner_count = 0;
	for (int s : sizes) {
		ERR_FAIL_COND_MSG(s < 3, "PolygonMesh data has a face with fewer than 3 corners.");
		corner_count += s;
	}
	ERR_FAIL_COND_MSG(indices.size() != corner_count, "PolygonMesh data face_vertices does not match face_sizes.");
	ERR_FAIL_COND_MSG(!mats.is_empty() && mats.size() != sizes.size(), "PolygonMesh data face_materials does not match face_sizes.");
	ERR_FAIL_COND_MSG(!uvs.is_empty() && uvs.size() != corner_count, "PolygonMesh data uvs does not match face_vertices.");
	for (int v : indices) {
		ERR_FAIL_COND_MSG(v < 0 || v >= vs.size(), "PolygonMesh data references a missing vertex.");
	}

	vertices.resize(vs.size());
	for (int i = 0; i < vs.size(); i++) {
		vertices[i] = vs[i];
	}
	faces.resize(sizes.size());
	int c = 0;
	for (int f = 0; f < sizes.size(); f++) {
		Face &face = faces[f];
		face.material = mats.is_empty() ? -1 : mats[f];
		face.corners.resize(sizes[f]);
		for (int i = 0; i < sizes[f]; i++) {
			Corner &k = face.corners[i];
			k.vertex = indices[c];
			k.uv = uvs.is_empty() ? Vector2() : uvs[c];
			k.color = colors.size() == corner_count ? colors[c] : Color(1, 1, 1, 1);
			k.blend = blends.size() == corner_count ? blends[c] : Color(1, 0, 0, 0);
			k.edge_smoothing = smoothing.size() == corner_count ? smoothing[c] : uint8_t(EDGE_SMOOTHING_DEFAULT);
			k.uv2 = uv2s.size() == corner_count ? uv2s[c] : Vector2();
			c++;
		}
	}
	lightmap_uv2 = corner_count > 0 && uv2s.size() == corner_count;
	lightmap_size_hint = lightmap_uv2 ? Size2i(p_data.get("lightmap_size_hint", Size2i())) : Size2i();
	lightmap_geometry_hash = lightmap_uv2 ? uint32_t(int64_t(p_data.get("lightmap_geometry_hash", 0))) : 0;
	if (uvs.is_empty()) {
		Vector<int> all;
		for (uint32_t f = 0; f < faces.size(); f++) {
			all.push_back(f);
		}
		texture_align_to_grid(all);
	}
	changed();
}

void PolygonMesh::clear() {
	vertices.clear();
	faces.clear();
	materials.clear();
	lightmap_uv2 = false;
	lightmap_size_hint = Size2i();
	lightmap_geometry_hash = 0;
	changed();
}

void PolygonMesh::copy_mesh_from(const Ref<PolygonMesh> &p_other) {
	ERR_FAIL_COND(p_other.is_null());
	vertices = p_other->vertices;
	faces = p_other->faces;
	materials = p_other->materials;
	smoothing_angle = p_other->smoothing_angle;
	lightmap_uv2 = p_other->lightmap_uv2;
	lightmap_size_hint = p_other->lightmap_size_hint;
	lightmap_geometry_hash = p_other->lightmap_geometry_hash;
	changed();
}

Ref<PolygonMesh> PolygonMesh::duplicate_mesh() const {
	Ref<PolygonMesh> m;
	m.instantiate();
	m->vertices = vertices;
	m->faces = faces;
	m->materials = materials;
	m->smoothing_angle = smoothing_angle;
	m->lightmap_uv2 = lightmap_uv2;
	m->lightmap_size_hint = lightmap_size_hint;
	m->lightmap_geometry_hash = lightmap_geometry_hash;
	m->changed();
	return m;
}

bool PolygonMesh::is_valid() const {
	for (const Vector3 &v : vertices) {
		if (!v.is_finite()) {
			return false;
		}
	}
	for (const Face &f : faces) {
		if (f.corners.size() < 3 || f.material < -1 || f.material >= materials.size()) {
			return false;
		}
		for (const Corner &k : f.corners) {
			if (k.vertex < 0 || k.vertex >= int(vertices.size()) || !k.uv.is_finite()) {
				return false;
			}
		}
	}
	return true;
}

// ---------------------------------------------------------------------------
// Materials

void PolygonMesh::set_materials(const Vector<Ref<Material>> &p_materials) {
	materials = p_materials;
	for (Face &f : faces) {
		if (f.material >= materials.size()) {
			f.material = -1;
		}
	}
	changed();
}

Ref<Material> PolygonMesh::get_material(int p_index) const {
	if (p_index < 0 || p_index >= materials.size()) {
		return Ref<Material>();
	}
	return materials[p_index];
}

int PolygonMesh::find_or_add_material(const Ref<Material> &p_material) {
	if (p_material.is_null()) {
		return -1;
	}
	int i = materials.find(p_material);
	if (i >= 0) {
		return i;
	}
	// Reuse a slot that points at the same file.
	if (!p_material->get_path().is_empty()) {
		for (int j = 0; j < materials.size(); j++) {
			if (materials[j].is_valid() && materials[j]->get_path() == p_material->get_path()) {
				return j;
			}
		}
	}
	materials.push_back(p_material);
	return materials.size() - 1;
}

void PolygonMesh::cleanup_unused_materials() {
	Vector<int> remap;
	remap.resize(materials.size());
	remap.fill(-1);
	Vector<Ref<Material>> used;
	for (Face &f : faces) {
		if (f.material < 0 || f.material >= materials.size()) {
			f.material = -1;
			continue;
		}
		if (remap[f.material] < 0) {
			remap.write[f.material] = used.size();
			used.push_back(materials[f.material]);
		}
		f.material = remap[f.material];
	}
	if (used.size() != materials.size()) {
		materials = used;
		changed();
	}
}

// s&box PolygonMesh.CalculateTextureSize: the first texture's size, else 512.
Vector2 PolygonMesh::get_material_texture_size(int p_material) const {
	Vector2 size(DEFAULT_TEXTURE_SIZE, DEFAULT_TEXTURE_SIZE);
	Ref<BaseMaterial3D> base = get_material(p_material);
	if (base.is_valid()) {
		Ref<Texture2D> tex = base->get_texture(BaseMaterial3D::TEXTURE_ALBEDO);
		if (tex.is_valid() && tex->get_width() > 0 && tex->get_height() > 0) {
			size = Vector2(tex->get_width(), tex->get_height());
		}
	}
	return size;
}

void PolygonMesh::set_smoothing_angle(real_t p_degrees) {
	smoothing_angle = CLAMP(p_degrees, 0.0, 180.0);
	emit_changed();
}

// ---------------------------------------------------------------------------
// Building and queries

int PolygonMesh::add_vertex(const Vector3 &p_position) {
	vertices.push_back(p_position);
	changed();
	return vertices.size() - 1;
}

int PolygonMesh::add_face(const Vector<int> &p_vertices, int p_material) {
	ERR_FAIL_COND_V(p_vertices.size() < 3, -1);
	Face f;
	f.material = p_material;
	for (int v : p_vertices) {
		ERR_FAIL_INDEX_V(v, int(vertices.size()), -1);
		Corner k;
		k.vertex = v;
		f.corners.push_back(k);
	}
	faces.push_back(f);
	int index = faces.size() - 1;
	texture_align_to_grid(Vector<int>({ index }));
	changed();
	return index;
}

int PolygonMesh::add_face_with_uvs(const Vector<int> &p_vertices, const Vector<Vector2> &p_uvs, int p_material) {
	ERR_FAIL_COND_V(p_vertices.size() < 3 || p_uvs.size() != p_vertices.size(), -1);
	Face f;
	f.material = p_material;
	for (int i = 0; i < p_vertices.size(); i++) {
		ERR_FAIL_INDEX_V(p_vertices[i], int(vertices.size()), -1);
		Corner k;
		k.vertex = p_vertices[i];
		k.uv = p_uvs[i];
		f.corners.push_back(k);
	}
	faces.push_back(f);
	changed();
	return faces.size() - 1;
}

Vector3 PolygonMesh::get_vertex_position(int p_vertex) const {
	ERR_FAIL_INDEX_V(p_vertex, int(vertices.size()), Vector3());
	return vertices[p_vertex];
}

void PolygonMesh::set_vertex_position(int p_vertex, const Vector3 &p_position) {
	ERR_FAIL_INDEX(p_vertex, int(vertices.size()));
	vertices[p_vertex] = p_position;
	emit_changed();
}

Vector<int> PolygonMesh::get_face_vertices(int p_face) const {
	Vector<int> r;
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), r);
	for (const Corner &k : faces[p_face].corners) {
		r.push_back(k.vertex);
	}
	return r;
}

// Newell's method. Corners run clockwise seen from the front (Godot's front-face winding),
// so the sum is negated to point the normal out of the front side.
Vector3 PolygonMesh::get_face_normal(int p_face) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), Vector3());
	const LocalVector<Corner> &cs = faces[p_face].corners;
	Vector3 n;
	for (uint32_t i = 0; i < cs.size(); i++) {
		const Vector3 &a = vertices[cs[i].vertex];
		const Vector3 &b = vertices[cs[(i + 1) % cs.size()].vertex];
		n += b.cross(a);
	}
	real_t len = n.length();
	return len > CMP_EPSILON2 ? n / len : Vector3();
}

Vector3 PolygonMesh::get_face_center(int p_face) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), Vector3());
	const LocalVector<Corner> &cs = faces[p_face].corners;
	Vector3 c;
	for (const Corner &k : cs) {
		c += vertices[k.vertex];
	}
	return cs.is_empty() ? c : c / cs.size();
}

Plane PolygonMesh::get_face_plane(int p_face) const {
	return Plane(get_face_normal(p_face), get_face_center(p_face));
}

real_t PolygonMesh::get_face_area(int p_face) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), 0);
	const LocalVector<Corner> &cs = faces[p_face].corners;
	Vector3 n;
	for (uint32_t i = 0; i < cs.size(); i++) {
		n += vertices[cs[(i + 1) % cs.size()].vertex].cross(vertices[cs[i].vertex]);
	}
	return n.length() * 0.5;
}

bool PolygonMesh::is_face_planar(int p_face, real_t p_tolerance) const {
	ERR_FAIL_INDEX_V(p_face, (int)faces.size(), false);
	Plane p = get_face_plane(p_face);
	for (const Corner &k : faces[p_face].corners) {
		if (Math::abs(p.distance_to(vertices[k.vertex])) > p_tolerance) {
			return false;
		}
	}
	return true;
}

Vector<int> PolygonMesh::triangulate_face(int p_face) const {
	Vector<int> result;
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), result);
	const LocalVector<Corner> &cs = faces[p_face].corners;
	if (cs.size() < 3) {
		return result;
	}
	if (cs.size() == 3) {
		return Vector<int>({ 0, 1, 2 });
	}
	Vector3 n = get_face_normal(p_face);
	if (n == Vector3()) {
		for (uint32_t i = 1; i + 1 < cs.size(); i++) {
			result.push_back(0);
			result.push_back(i);
			result.push_back(i + 1);
		}
		return result;
	}
	// Project onto the face plane with a basis whose orientation keeps clockwise loops clockwise.
	Vector3 t = n.get_any_perpendicular();
	Vector3 b = n.cross(t);
	Vector<Vector2> polygon;
	for (const Corner &k : cs) {
		const Vector3 &p = vertices[k.vertex];
		polygon.push_back(Vector2(p.dot(t), p.dot(b)));
	}
	result = Geometry2D::triangulate_polygon(polygon);
	if (result.size() != int(cs.size() - 2) * 3) {
		result.clear();
		for (uint32_t i = 1; i + 1 < cs.size(); i++) {
			result.push_back(0);
			result.push_back(i);
			result.push_back(i + 1);
		}
		return result;
	}
	// The triangulator normalizes orientation; restore the face winding.
	for (int i = 0; i + 2 < result.size(); i += 3) {
		const Vector3 &a = vertices[cs[result[i]].vertex];
		const Vector3 &bb = vertices[cs[result[i + 1]].vertex];
		const Vector3 &c = vertices[cs[result[i + 2]].vertex];
		Vector3 tn = (c - a).cross(bb - a);
		if (tn.length_squared() > CMP_EPSILON2) {
			if (tn.dot(n) < 0) {
				for (int j = 0; j < result.size(); j += 3) {
					SWAP(result.write[j + 1], result.write[j + 2]);
				}
			}
			break;
		}
	}
	return result;
}

AABB PolygonMesh::get_aabb() const {
	AABB aabb;
	for (uint32_t i = 0; i < vertices.size(); i++) {
		if (i == 0) {
			aabb.position = vertices[i];
		} else {
			aabb.expand_to(vertices[i]);
		}
	}
	return aabb;
}

int PolygonMesh::intersect_ray(const Vector3 &p_from, const Vector3 &p_dir, Vector3 *r_point, const HashSet<int> *p_skip_faces, bool p_cull_backfaces) const {
	real_t nearest = Math::INF;
	int found = -1;
	for (uint32_t f = 0; f < faces.size(); f++) {
		if (p_skip_faces && p_skip_faces->has(int(f))) {
			continue;
		}
		if (p_cull_backfaces && get_face_normal(f).dot(p_dir) >= 0) {
			continue;
		}
		const Face &face = faces[f];
		Vector<int> tris = triangulate_face(f);
		for (int i = 0; i + 2 < tris.size(); i += 3) {
			Vector3 hit;
			if (Geometry3D::ray_intersects_triangle(p_from, p_dir, vertices[face.corners[tris[i]].vertex], vertices[face.corners[tris[i + 1]].vertex], vertices[face.corners[tris[i + 2]].vertex], &hit)) {
				real_t d = p_from.distance_squared_to(hit);
				if (d < nearest) {
					nearest = d;
					found = f;
					if (r_point) {
						*r_point = hit;
					}
				}
			}
		}
	}
	return found;
}

// ---------------------------------------------------------------------------
// Adjacency

Vector<Vector2i> PolygonMesh::get_edges() const {
	_ensure_topology();
	Vector<Vector2i> r;
	r.resize(edge_map.size());
	int i = 0;
	for (const KeyValue<uint64_t, LocalVector<HalfEdge>> &kv : edge_map) {
		r.write[i++] = key_edge(kv.key);
	}
	r.sort();
	return r;
}

const LocalVector<PolygonMesh::HalfEdge> *PolygonMesh::get_edge_half_edges(const Vector2i &p_edge) const {
	_ensure_topology();
	return edge_map.getptr(edge_key(p_edge.x, p_edge.y));
}

bool PolygonMesh::has_edge(const Vector2i &p_edge) const {
	return get_edge_half_edges(p_edge) != nullptr;
}

bool PolygonMesh::is_edge_open(const Vector2i &p_edge) const {
	const LocalVector<HalfEdge> *hes = get_edge_half_edges(p_edge);
	return hes && hes->size() == 1;
}

Vector<int> PolygonMesh::get_edge_faces(const Vector2i &p_edge) const {
	Vector<int> r;
	const LocalVector<HalfEdge> *hes = get_edge_half_edges(p_edge);
	if (hes) {
		for (const HalfEdge &he : *hes) {
			if (!r.has(he.face)) {
				r.push_back(he.face);
			}
		}
	}
	return r;
}

Vector<int> PolygonMesh::get_vertex_faces(int p_vertex) const {
	_ensure_topology();
	Vector<int> r;
	if (p_vertex >= 0 && p_vertex < int(vertex_faces.size())) {
		for (int f : vertex_faces[p_vertex]) {
			r.push_back(f);
		}
	}
	return r;
}

Vector<Vector2i> PolygonMesh::get_vertex_edges(int p_vertex) const {
	Vector<Vector2i> r;
	for (int f : get_vertex_faces(p_vertex)) {
		const LocalVector<Corner> &cs = faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			if (cs[i].vertex != p_vertex) {
				continue;
			}
			Vector2i a = make_edge(p_vertex, cs[(i + 1) % cs.size()].vertex);
			Vector2i b = make_edge(p_vertex, cs[(i + cs.size() - 1) % cs.size()].vertex);
			if (!r.has(a)) {
				r.push_back(a);
			}
			if (!r.has(b)) {
				r.push_back(b);
			}
		}
	}
	r.sort();
	return r;
}

Vector<Vector2i> PolygonMesh::get_face_edges(int p_face) const {
	Vector<Vector2i> r;
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), r);
	const LocalVector<Corner> &cs = faces[p_face].corners;
	for (uint32_t i = 0; i < cs.size(); i++) {
		r.push_back(make_edge(cs[i].vertex, cs[(i + 1) % cs.size()].vertex));
	}
	return r;
}

Vector<int> PolygonMesh::get_face_neighbors(int p_face) const {
	Vector<int> r;
	for (const Vector2i &e : get_face_edges(p_face)) {
		for (int f : get_edge_faces(e)) {
			if (f != p_face && !r.has(f)) {
				r.push_back(f);
			}
		}
	}
	r.sort();
	return r;
}

int PolygonMesh::find_corner(int p_face, int p_vertex) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), -1);
	const LocalVector<Corner> &cs = faces[p_face].corners;
	for (uint32_t i = 0; i < cs.size(); i++) {
		if (cs[i].vertex == p_vertex) {
			return i;
		}
	}
	return -1;
}

Vector2i PolygonMesh::get_half_edge_vertices(const HalfEdge &p_half_edge) const {
	ERR_FAIL_INDEX_V(p_half_edge.face, int(faces.size()), Vector2i(-1, -1));
	const LocalVector<Corner> &cs = faces[p_half_edge.face].corners;
	ERR_FAIL_INDEX_V(p_half_edge.corner, int(cs.size()), Vector2i(-1, -1));
	return Vector2i(cs[p_half_edge.corner].vertex, cs[(p_half_edge.corner + 1) % cs.size()].vertex);
}

PolygonMesh::EdgeSmoothing PolygonMesh::get_edge_smoothing(const Vector2i &p_edge) const {
	const LocalVector<HalfEdge> *hes = get_edge_half_edges(p_edge);
	if (!hes) {
		return EDGE_SMOOTHING_DEFAULT;
	}
	EdgeSmoothing mode = EDGE_SMOOTHING_DEFAULT;
	for (const HalfEdge &he : *hes) {
		uint8_t s = faces[he.face].corners[he.corner].edge_smoothing;
		if (s == EDGE_SMOOTHING_HARD) {
			return EDGE_SMOOTHING_HARD;
		}
		if (s == EDGE_SMOOTHING_SOFT) {
			mode = EDGE_SMOOTHING_SOFT;
		}
	}
	return mode;
}

// s&box PolygonMesh.IsEdgeSmooth: open edges are never smooth, flags win, else the angle decides.
bool PolygonMesh::is_edge_smooth(const Vector2i &p_edge) const {
	const LocalVector<HalfEdge> *hes = get_edge_half_edges(p_edge);
	if (!hes || hes->size() != 2) {
		return false;
	}
	EdgeSmoothing mode = get_edge_smoothing(p_edge);
	if (mode != EDGE_SMOOTHING_DEFAULT) {
		return mode == EDGE_SMOOTHING_SOFT;
	}
	Vector3 a = get_face_normal((*hes)[0].face);
	Vector3 b = get_face_normal((*hes)[1].face);
	real_t angle = Math::rad_to_deg(Math::acos(CLAMP(a.dot(b), -1.0, 1.0)));
	return angle <= smoothing_angle + 0.00001;
}

void PolygonMesh::set_edge_smoothing(const Vector<Vector2i> &p_edges, EdgeSmoothing p_mode) {
	for (const Vector2i &e : p_edges) {
		const LocalVector<HalfEdge> *hes = get_edge_half_edges(e);
		if (!hes) {
			continue;
		}
		for (const HalfEdge &he : *hes) {
			faces[he.face].corners[he.corner].edge_smoothing = p_mode;
		}
	}
	emit_changed();
}

// ---------------------------------------------------------------------------
// Selection helpers (s&box SelectionTool / MeshTool selection commands)

static Vector<int> _sorted_unique(const HashSet<int> &p_set) {
	Vector<int> r;
	for (int v : p_set) {
		r.push_back(v);
	}
	r.sort();
	return r;
}

static Vector<Vector2i> _sorted_unique_edges(const HashSet<uint64_t> &p_set) {
	Vector<Vector2i> r;
	for (uint64_t k : p_set) {
		r.push_back(PolygonMesh::key_edge(k));
	}
	r.sort();
	return r;
}

Vector<int> PolygonMesh::find_connected_faces(const Vector<int> &p_faces, const HashSet<int> *p_skip_faces) const {
	HashSet<int> seen;
	Vector<int> stack;
	for (int f : p_faces) {
		if (f >= 0 && f < int(faces.size()) && !seen.has(f) && !(p_skip_faces && p_skip_faces->has(f))) {
			seen.insert(f);
			stack.push_back(f);
		}
	}
	while (!stack.is_empty()) {
		int f = stack[stack.size() - 1];
		stack.remove_at(stack.size() - 1);
		for (int n : get_face_neighbors(f)) {
			if (!seen.has(n) && !(p_skip_faces && p_skip_faces->has(n))) {
				seen.insert(n);
				stack.push_back(n);
			}
		}
	}
	return _sorted_unique(seen);
}

Vector<int> PolygonMesh::find_connected_vertices(const Vector<int> &p_vertices, const HashSet<int> *p_skip_faces) const {
	Vector<int> start_faces;
	for (int v : p_vertices) {
		start_faces.append_array(get_vertex_faces(v));
	}
	HashSet<int> result;
	for (int v : p_vertices) {
		result.insert(v);
	}
	for (int v : faces_to_vertices(find_connected_faces(start_faces, p_skip_faces))) {
		result.insert(v);
	}
	return _sorted_unique(result);
}

// Edge loop: walk through vertices with exactly four edges, taking the edge opposite the
// incoming one (s&box FindEdgeLoopForEdges). Stops at poles, borders or when the loop closes.
Vector<Vector2i> PolygonMesh::find_edge_loop(const Vector2i &p_edge) const {
	HashSet<uint64_t> loop;
	if (!has_edge(p_edge)) {
		return Vector<Vector2i>();
	}
	loop.insert(edge_key(p_edge.x, p_edge.y));
	for (int dir = 0; dir < 2; dir++) {
		int prev = dir == 0 ? p_edge.x : p_edge.y;
		int cur = dir == 0 ? p_edge.y : p_edge.x;
		for (int guard = 0; guard < int(vertices.size()) + 1; guard++) {
			Vector<Vector2i> ves = get_vertex_edges(cur);
			Vector<int> vfs = get_vertex_faces(cur);
			if (ves.size() != 4 || vfs.size() != 4) {
				break;
			}
			// The opposite edge shares no face with the incoming edge.
			Vector<int> incoming_faces = get_edge_faces(make_edge(prev, cur));
			int next = -1;
			for (const Vector2i &e : ves) {
				int other = e.x == cur ? e.y : e.x;
				if (other == prev) {
					continue;
				}
				bool shares = false;
				for (int f : get_edge_faces(e)) {
					if (incoming_faces.has(f)) {
						shares = true;
						break;
					}
				}
				if (!shares) {
					next = other;
					break;
				}
			}
			if (next < 0) {
				break;
			}
			uint64_t k = edge_key(cur, next);
			if (loop.has(k)) {
				break;
			}
			loop.insert(k);
			prev = cur;
			cur = next;
		}
	}
	return _sorted_unique_edges(loop);
}

// Edge ring: step across quads to the opposite edge (s&box FindEdgeRing).
Vector<Vector2i> PolygonMesh::find_edge_ring(const Vector2i &p_edge) const {
	HashSet<uint64_t> ring;
	if (!has_edge(p_edge)) {
		return Vector<Vector2i>();
	}
	ring.insert(edge_key(p_edge.x, p_edge.y));
	Vector<int> start_faces = get_edge_faces(p_edge);
	for (int start : start_faces) {
		Vector2i e = p_edge;
		int f = start;
		for (int guard = 0; guard < int(faces.size()) + 1; guard++) {
			const LocalVector<Corner> &cs = faces[f].corners;
			if (cs.size() != 4) {
				break;
			}
			int ci = -1;
			for (int i = 0; i < 4; i++) {
				if (make_edge(cs[i].vertex, cs[(i + 1) % 4].vertex) == make_edge(e.x, e.y)) {
					ci = i;
					break;
				}
			}
			if (ci < 0) {
				break;
			}
			Vector2i opposite = make_edge(cs[(ci + 2) % 4].vertex, cs[(ci + 3) % 4].vertex);
			uint64_t k = edge_key(opposite.x, opposite.y);
			if (ring.has(k)) {
				break;
			}
			ring.insert(k);
			int next_face = -1;
			for (int nf : get_edge_faces(opposite)) {
				if (nf != f) {
					next_face = nf;
					break;
				}
			}
			if (next_face < 0) {
				break;
			}
			e = opposite;
			f = next_face;
		}
	}
	return _sorted_unique_edges(ring);
}

Vector<int> PolygonMesh::find_face_loop(const Vector2i &p_edge) const {
	HashSet<int> result;
	for (const Vector2i &e : find_edge_ring(p_edge)) {
		for (int f : get_edge_faces(e)) {
			if (faces[f].corners.size() == 4) {
				// A face belongs to the loop when two of its opposite edges are in the ring.
				result.insert(f);
			}
		}
	}
	Vector<Vector2i> ring = find_edge_ring(p_edge);
	HashSet<uint64_t> ring_set;
	for (const Vector2i &e : ring) {
		ring_set.insert(edge_key(e.x, e.y));
	}
	HashSet<int> filtered;
	for (int f : result) {
		int count = 0;
		for (const Vector2i &e : get_face_edges(f)) {
			count += ring_set.has(edge_key(e.x, e.y)) ? 1 : 0;
		}
		if (count >= 2) {
			filtered.insert(f);
		}
	}
	return _sorted_unique(filtered);
}

Vector<int> PolygonMesh::grow_faces(const Vector<int> &p_faces) const {
	HashSet<int> r;
	for (int f : p_faces) {
		if (f < 0 || f >= int(faces.size())) {
			continue;
		}
		r.insert(f);
		for (const Corner &k : faces[f].corners) {
			for (int n : get_vertex_faces(k.vertex)) {
				r.insert(n);
			}
		}
	}
	return _sorted_unique(r);
}

Vector<int> PolygonMesh::shrink_faces(const Vector<int> &p_faces) const {
	HashSet<int> sel;
	for (int f : p_faces) {
		sel.insert(f);
	}
	HashSet<int> r;
	for (int f : p_faces) {
		if (f < 0 || f >= int(faces.size())) {
			continue;
		}
		bool interior = true;
		for (const Corner &k : faces[f].corners) {
			for (int n : get_vertex_faces(k.vertex)) {
				if (!sel.has(n)) {
					interior = false;
					break;
				}
			}
			if (!interior) {
				break;
			}
		}
		if (interior) {
			r.insert(f);
		}
	}
	return _sorted_unique(r);
}

Vector<int> PolygonMesh::grow_vertices(const Vector<int> &p_vertices) const {
	HashSet<int> r;
	for (int v : p_vertices) {
		r.insert(v);
		for (const Vector2i &e : get_vertex_edges(v)) {
			r.insert(e.x);
			r.insert(e.y);
		}
	}
	return _sorted_unique(r);
}

Vector<int> PolygonMesh::shrink_vertices(const Vector<int> &p_vertices) const {
	HashSet<int> sel;
	for (int v : p_vertices) {
		sel.insert(v);
	}
	HashSet<int> r;
	for (int v : p_vertices) {
		bool interior = true;
		for (const Vector2i &e : get_vertex_edges(v)) {
			if (!sel.has(e.x) || !sel.has(e.y)) {
				interior = false;
				break;
			}
		}
		if (interior) {
			r.insert(v);
		}
	}
	return _sorted_unique(r);
}

Vector<Vector2i> PolygonMesh::grow_edges(const Vector<Vector2i> &p_edges) const {
	HashSet<uint64_t> r;
	for (const Vector2i &e : p_edges) {
		r.insert(edge_key(e.x, e.y));
		for (int v : { e.x, e.y }) {
			for (const Vector2i &n : get_vertex_edges(v)) {
				r.insert(edge_key(n.x, n.y));
			}
		}
	}
	return _sorted_unique_edges(r);
}

Vector<Vector2i> PolygonMesh::shrink_edges(const Vector<Vector2i> &p_edges) const {
	HashSet<uint64_t> sel;
	for (const Vector2i &e : p_edges) {
		sel.insert(edge_key(e.x, e.y));
	}
	HashSet<uint64_t> r;
	for (const Vector2i &e : p_edges) {
		bool interior = true;
		for (int v : { e.x, e.y }) {
			for (const Vector2i &n : get_vertex_edges(v)) {
				if (!sel.has(edge_key(n.x, n.y))) {
					interior = false;
				}
			}
		}
		if (interior) {
			r.insert(edge_key(e.x, e.y));
		}
	}
	return _sorted_unique_edges(r);
}

Vector<Vector2i> PolygonMesh::find_boundary_edges(const Vector<int> &p_faces) const {
	HashSet<int> sel;
	for (int f : p_faces) {
		sel.insert(f);
	}
	HashSet<uint64_t> r;
	for (int f : p_faces) {
		if (f < 0 || f >= int(faces.size())) {
			continue;
		}
		for (const Vector2i &e : get_face_edges(f)) {
			int inside = 0;
			Vector<int> efs = get_edge_faces(e);
			for (int n : efs) {
				inside += sel.has(n) ? 1 : 0;
			}
			if (inside == 1 || efs.size() == 1) {
				r.insert(edge_key(e.x, e.y));
			}
		}
	}
	return _sorted_unique_edges(r);
}

Vector<Vector2i> PolygonMesh::find_open_edges() const {
	_ensure_topology();
	HashSet<uint64_t> r;
	for (const KeyValue<uint64_t, LocalVector<HalfEdge>> &kv : edge_map) {
		if (kv.value.size() == 1) {
			r.insert(kv.key);
		}
	}
	return _sorted_unique_edges(r);
}

Vector<int> PolygonMesh::find_faces_by_material(int p_material) const {
	Vector<int> r;
	for (uint32_t f = 0; f < faces.size(); f++) {
		if (faces[f].material == p_material) {
			r.push_back(f);
		}
	}
	return r;
}

// Ported from s&box FaceTool.cs SelectFacesByNormal: flood fill across shared edges, keeping
// faces whose normal is within the threshold of the start face's normal (and, optionally, that
// use the same material).
Vector<int> PolygonMesh::find_faces_by_normal(int p_face, real_t p_max_angle, bool p_same_material, const HashSet<int> *p_skip_faces) const {
	if (p_face < 0 || p_face >= int(faces.size()) || (p_skip_faces && p_skip_faces->has(p_face))) {
		return Vector<int>();
	}
	const Vector3 target = get_face_normal(p_face);
	const real_t min_dot = Math::cos(Math::deg_to_rad(CLAMP(p_max_angle, real_t(0), real_t(180))));
	const int material = faces[p_face].material;
	HashSet<int> visited;
	HashSet<int> matching;
	LocalVector<int> queue;
	queue.push_back(p_face);
	visited.insert(p_face);
	for (uint32_t q = 0; q < queue.size(); q++) {
		int f = queue[q];
		// The start face always matches itself, even when it is degenerate.
		bool matches = f == p_face || get_face_normal(f).dot(target) >= min_dot - real_t(1e-6);
		if (matches && p_same_material) {
			matches = faces[f].material == material;
		}
		if (!matches) {
			continue;
		}
		matching.insert(f);
		for (int n : get_face_neighbors(f)) {
			if (!visited.has(n) && !(p_skip_faces && p_skip_faces->has(n))) {
				visited.insert(n);
				queue.push_back(n);
			}
		}
	}
	return _sorted_unique(matching);
}

// Ported from s&box HalfEdgeMesh.Edges.cs FindEdgeIslands, ClassifyEdgeListConnectivity and
// FindEdgeRibs. The selected edges are split into islands of edges sharing vertices; an island
// that is a chain or a loop is a spine. From every spine edge, on each side, the walk crosses quads
// to the opposite edge, and the two other edges of each crossed quad are ribs. A walk stops at a
// face that is not a quad, at an open edge, or when it comes back to where it started.
Vector<Vector2i> PolygonMesh::find_edge_ribs(const Vector<Vector2i> &p_edges) const {
	HashSet<uint64_t> ribs;
	LocalVector<Vector2i> remaining;
	for (const Vector2i &e : p_edges) {
		if (has_edge(e)) {
			remaining.push_back(make_edge(e.x, e.y));
		}
	}
	while (!remaining.is_empty()) {
		// Grow one island from the first remaining edge.
		LocalVector<Vector2i> island;
		island.push_back(remaining[0]);
		remaining.remove_at(0);
		for (uint32_t i = 0; i < island.size(); i++) {
			const Vector2i cur = island[i];
			for (uint32_t j = 0; j < remaining.size();) {
				const Vector2i &o = remaining[j];
				if (o.x == cur.x || o.x == cur.y || o.y == cur.x || o.y == cur.y) {
					island.push_back(o);
					remaining.remove_at(j);
				} else {
					j++;
				}
			}
		}
		// A list or a loop uses every vertex at most twice (s&box ComponentConnectivityType).
		HashMap<int, int> valence;
		bool spine = true;
		for (const Vector2i &e : island) {
			for (int v : { e.x, e.y }) {
				int &count = valence[v];
				count++;
				spine = spine && count <= 2;
			}
		}
		if (!spine) {
			continue;
		}
		for (const Vector2i &e : island) {
			const LocalVector<HalfEdge> *start_hes = get_edge_half_edges(e);
			if (!start_hes) {
				continue;
			}
			for (const HalfEdge &start : *start_hes) {
				HalfEdge cur = start;
				for (uint32_t guard = 0; guard <= faces.size(); guard++) {
					const LocalVector<Corner> &cs = faces[cur.face].corners;
					if (cs.size() != 4) {
						break;
					}
					const int c = cur.corner;
					ribs.insert(edge_key(cs[(c + 3) % 4].vertex, cs[c].vertex));
					ribs.insert(edge_key(cs[(c + 1) % 4].vertex, cs[(c + 2) % 4].vertex));
					// Cross the opposite edge into the next face.
					const Vector2i opposite(cs[(c + 2) % 4].vertex, cs[(c + 3) % 4].vertex);
					const LocalVector<HalfEdge> *hes = get_edge_half_edges(opposite);
					HalfEdge next;
					if (hes) {
						for (const HalfEdge &he : *hes) {
							if (he.face != cur.face) {
								next = he;
								break;
							}
						}
					}
					if (next.face < 0 || (next.face == start.face && next.corner == start.corner)) {
						break;
					}
					cur = next;
				}
			}
		}
	}
	return _sorted_unique_edges(ribs);
}

// True when every face using the edge is hidden; an edge with no face is never hidden.
static bool _all_faces_skipped(const Vector<int> &p_faces, const HashSet<int> *p_skip) {
	if (!p_skip || p_faces.is_empty()) {
		return false;
	}
	for (int f : p_faces) {
		if (!p_skip->has(f)) {
			return false;
		}
	}
	return true;
}

Vector<int> PolygonMesh::find_shortest_vertex_path(int p_from, int p_to, const HashSet<int> *p_skip_faces) const {
	if (p_from < 0 || p_to < 0 || p_from >= int(vertices.size()) || p_to >= int(vertices.size())) {
		return Vector<int>();
	}
	if (_all_faces_skipped(get_vertex_faces(p_from), p_skip_faces) || _all_faces_skipped(get_vertex_faces(p_to), p_skip_faces)) {
		return Vector<int>();
	}
	HashMap<int, int> parent;
	LocalVector<int> queue;
	queue.push_back(p_from);
	parent[p_from] = -1;
	for (uint32_t q = 0; q < queue.size(); q++) {
		int v = queue[q];
		if (v == p_to) {
			Vector<int> path;
			for (int step = v; step >= 0; step = parent[step]) {
				path.push_back(step);
			}
			path.reverse();
			return path;
		}
		for (const Vector2i &e : get_vertex_edges(v)) {
			int n = e.x == v ? e.y : e.x;
			if (!parent.has(n) && !_all_faces_skipped(get_edge_faces(e), p_skip_faces)) {
				parent[n] = v;
				queue.push_back(n);
			}
		}
	}
	return Vector<int>();
}

// Ported from s&box EdgeTool.cs FindShortestEdgePath: edges are neighbors when they share a vertex.
Vector<Vector2i> PolygonMesh::find_shortest_edge_path(const Vector2i &p_from, const Vector2i &p_to, const HashSet<int> *p_skip_faces) const {
	const Vector2i from = make_edge(p_from.x, p_from.y);
	const Vector2i to = make_edge(p_to.x, p_to.y);
	if (!has_edge(from) || !has_edge(to) || _all_faces_skipped(get_edge_faces(from), p_skip_faces) || _all_faces_skipped(get_edge_faces(to), p_skip_faces)) {
		return Vector<Vector2i>();
	}
	HashMap<uint64_t, uint64_t> parent;
	const uint64_t none = UINT64_MAX;
	LocalVector<uint64_t> queue;
	queue.push_back(edge_key(from.x, from.y));
	parent[queue[0]] = none;
	const uint64_t target = edge_key(to.x, to.y);
	for (uint32_t q = 0; q < queue.size(); q++) {
		uint64_t k = queue[q];
		if (k == target) {
			Vector<Vector2i> path;
			for (uint64_t step = k; step != none; step = parent[step]) {
				path.push_back(key_edge(step));
			}
			path.reverse();
			return path;
		}
		Vector2i e = key_edge(k);
		for (int v : { e.x, e.y }) {
			for (const Vector2i &n : get_vertex_edges(v)) {
				uint64_t nk = edge_key(n.x, n.y);
				if (!parent.has(nk) && !_all_faces_skipped(get_edge_faces(n), p_skip_faces)) {
					parent[nk] = k;
					queue.push_back(nk);
				}
			}
		}
	}
	return Vector<Vector2i>();
}

// Ported from s&box FaceTool.cs FindShortestFacePath: faces are neighbors across shared edges;
// hidden faces are skipped.
Vector<int> PolygonMesh::find_shortest_face_path(int p_from, int p_to, const HashSet<int> *p_skip_faces) const {
	if (p_from < 0 || p_to < 0 || p_from >= int(faces.size()) || p_to >= int(faces.size())) {
		return Vector<int>();
	}
	HashMap<int, int> parent;
	LocalVector<int> queue;
	queue.push_back(p_from);
	parent[p_from] = -1;
	for (uint32_t q = 0; q < queue.size(); q++) {
		int f = queue[q];
		if (f == p_to) {
			Vector<int> path;
			for (int step = f; step >= 0; step = parent[step]) {
				path.push_back(step);
			}
			path.reverse();
			return path;
		}
		for (int n : get_face_neighbors(f)) {
			if (!parent.has(n) && !(p_skip_faces && p_skip_faces->has(n))) {
				parent[n] = f;
				queue.push_back(n);
			}
		}
	}
	return Vector<int>();
}

Vector<int> PolygonMesh::faces_to_vertices(const Vector<int> &p_faces) const {
	HashSet<int> r;
	for (int f : p_faces) {
		if (f >= 0 && f < int(faces.size())) {
			for (const Corner &k : faces[f].corners) {
				r.insert(k.vertex);
			}
		}
	}
	return _sorted_unique(r);
}

Vector<Vector2i> PolygonMesh::faces_to_edges(const Vector<int> &p_faces) const {
	HashSet<uint64_t> r;
	for (int f : p_faces) {
		if (f >= 0 && f < int(faces.size())) {
			for (const Vector2i &e : get_face_edges(f)) {
				r.insert(edge_key(e.x, e.y));
			}
		}
	}
	return _sorted_unique_edges(r);
}

Vector<int> PolygonMesh::edges_to_vertices(const Vector<Vector2i> &p_edges) const {
	HashSet<int> r;
	for (const Vector2i &e : p_edges) {
		r.insert(e.x);
		r.insert(e.y);
	}
	return _sorted_unique(r);
}

Vector<int> PolygonMesh::vertices_to_faces(const Vector<int> &p_vertices, bool p_all_vertices_selected) const {
	HashSet<int> sel;
	for (int v : p_vertices) {
		sel.insert(v);
	}
	HashSet<int> r;
	for (int v : p_vertices) {
		for (int f : get_vertex_faces(v)) {
			if (r.has(f)) {
				continue;
			}
			bool ok = true;
			if (p_all_vertices_selected) {
				for (const Corner &k : faces[f].corners) {
					if (!sel.has(k.vertex)) {
						ok = false;
						break;
					}
				}
			}
			if (ok) {
				r.insert(f);
			}
		}
	}
	return _sorted_unique(r);
}

Vector<Vector2i> PolygonMesh::vertices_to_edges(const Vector<int> &p_vertices, bool p_both_vertices_selected) const {
	HashSet<int> sel;
	for (int v : p_vertices) {
		sel.insert(v);
	}
	HashSet<uint64_t> r;
	for (int v : p_vertices) {
		for (const Vector2i &e : get_vertex_edges(v)) {
			if (!p_both_vertices_selected || (sel.has(e.x) && sel.has(e.y))) {
				r.insert(edge_key(e.x, e.y));
			}
		}
	}
	return _sorted_unique_edges(r);
}

Vector<int> PolygonMesh::edges_to_faces(const Vector<Vector2i> &p_edges, bool p_all_edges_selected) const {
	HashSet<uint64_t> sel;
	for (const Vector2i &e : p_edges) {
		sel.insert(edge_key(e.x, e.y));
	}
	HashSet<int> r;
	for (const Vector2i &e : p_edges) {
		for (int f : get_edge_faces(e)) {
			if (r.has(f)) {
				continue;
			}
			bool ok = true;
			if (p_all_edges_selected) {
				for (const Vector2i &fe : get_face_edges(f)) {
					if (!sel.has(edge_key(fe.x, fe.y))) {
						ok = false;
						break;
					}
				}
			}
			if (ok) {
				r.insert(f);
			}
		}
	}
	return _sorted_unique(r);
}

// ---------------------------------------------------------------------------
// Cleanup

void PolygonMesh::remove_faces(const Vector<int> &p_faces) {
	if (p_faces.is_empty()) {
		return;
	}
	HashSet<int> remove;
	for (int f : p_faces) {
		remove.insert(f);
	}
	LocalVector<Face> kept;
	for (uint32_t f = 0; f < faces.size(); f++) {
		if (!remove.has(f)) {
			kept.push_back(faces[f]);
		}
	}
	faces = kept;
	changed();
}

int PolygonMesh::remove_unused_vertices() {
	LocalVector<int> remap;
	remap.resize(vertices.size());
	for (uint32_t i = 0; i < remap.size(); i++) {
		remap[i] = -1;
	}
	for (const Face &f : faces) {
		for (const Corner &k : f.corners) {
			remap[k.vertex] = 0;
		}
	}
	LocalVector<Vector3> kept;
	for (uint32_t i = 0; i < vertices.size(); i++) {
		if (remap[i] == 0) {
			remap[i] = kept.size();
			kept.push_back(vertices[i]);
		}
	}
	int removed = vertices.size() - kept.size();
	if (removed == 0) {
		return 0;
	}
	for (Face &f : faces) {
		for (Corner &k : f.corners) {
			k.vertex = remap[k.vertex];
		}
	}
	vertices = kept;
	changed();
	return removed;
}

Vector<int> PolygonMesh::find_bad_faces(real_t p_planar_tolerance) const {
	Vector<int> bad;
	for (uint32_t f = 0; f < faces.size(); f++) {
		const LocalVector<Corner> &cs = faces[f].corners;
		bool repeated = false;
		for (uint32_t i = 0; i < cs.size() && !repeated; i++) {
			repeated = cs[i].vertex == cs[(i + 1) % cs.size()].vertex;
		}
		if (cs.size() < 3 || repeated || get_face_area(f) <= CMP_EPSILON2 || !is_face_planar(f, p_planar_tolerance)) {
			bad.push_back(f);
		}
	}
	return bad;
}

int PolygonMesh::remove_degenerate_faces() {
	Vector<int> bad;
	for (uint32_t f = 0; f < faces.size(); f++) {
		LocalVector<Corner> &cs = faces[f].corners;
		// Drop consecutive duplicate corners first.
		for (int i = int(cs.size()) - 1; i >= 0 && cs.size() > 1; i--) {
			int next = (i + 1) % cs.size();
			if (next != i && cs[i].vertex == cs[next].vertex) {
				cs.remove_at(i);
			}
		}
		if (cs.size() < 3 || get_face_area(f) <= CMP_EPSILON2) {
			bad.push_back(f);
		}
	}
	remove_faces(bad);
	if (bad.is_empty()) {
		changed();
	}
	return bad.size();
}

void PolygonMesh::remove_bad_geometry() {
	remove_degenerate_faces();
	// Faces using the exact same vertex set twice (duplicates) are removed as well.
	HashSet<String> seen;
	Vector<int> duplicates;
	for (uint32_t f = 0; f < faces.size(); f++) {
		Vector<int> vs = get_face_vertices(f);
		vs.sort();
		String key;
		for (int v : vs) {
			key += itos(v) + ",";
		}
		if (seen.has(key)) {
			duplicates.push_back(f);
		} else {
			seen.insert(key);
		}
	}
	remove_faces(duplicates);
	remove_unused_vertices();
	cleanup_unused_materials();
}

// ---------------------------------------------------------------------------
// Baking (s&box PolygonMesh.Bake.cs / Rebuild): one surface per material, normals smoothed
// across edges that are smooth by angle or flags, flat across hard and open edges.

void PolygonMesh::bake_into(const Ref<ArrayMesh> &p_mesh, const Ref<Material> &p_default_material, const HashSet<int> *p_skip_faces, const Color &p_tint, bool p_lightmap_uv2) const {
	ERR_FAIL_COND(p_mesh.is_null());
	p_mesh->clear_surfaces();
	if (!is_valid() || faces.is_empty()) {
		return;
	}
	_ensure_topology();

	// Per-corner normals. A corner averages the area-weighted normals of the faces reachable
	// around its vertex without crossing a hard edge.
	LocalVector<Vector3> face_normals;
	face_normals.resize(faces.size());
	for (uint32_t f = 0; f < faces.size(); f++) {
		face_normals[f] = get_face_normal(f);
	}
	HashMap<uint64_t, bool> smooth_cache;
	auto smooth = [&](int p_a, int p_b) {
		uint64_t k = edge_key(p_a, p_b);
		bool *cached = smooth_cache.getptr(k);
		if (cached) {
			return *cached;
		}
		bool s = is_edge_smooth(Vector2i(p_a, p_b));
		smooth_cache[k] = s;
		return s;
	};

	LocalVector<LocalVector<Vector3>> corner_normals;
	corner_normals.resize(faces.size());
	for (uint32_t f = 0; f < faces.size(); f++) {
		const LocalVector<Corner> &cs = faces[f].corners;
		corner_normals[f].resize(cs.size());
		for (uint32_t i = 0; i < cs.size(); i++) {
			int v = cs[i].vertex;
			Vector3 n = face_normals[f] * MAX(get_face_area(f), CMP_EPSILON);
			// Walk both ways around the vertex through smooth edges.
			HashSet<int> visited;
			visited.insert(f);
			for (int dir = 0; dir < 2; dir++) {
				int cur_face = f;
				int cur_corner = i;
				for (int guard = 0; guard < 64; guard++) {
					const LocalVector<Corner> &ccs = faces[cur_face].corners;
					int other = dir == 0 ? ccs[(cur_corner + 1) % ccs.size()].vertex : ccs[(cur_corner + ccs.size() - 1) % ccs.size()].vertex;
					if (!smooth(v, other)) {
						break;
					}
					const LocalVector<HalfEdge> *hes = edge_map.getptr(edge_key(v, other));
					int next_face = -1;
					if (hes) {
						for (const HalfEdge &he : *hes) {
							if (he.face != cur_face) {
								next_face = he.face;
								break;
							}
						}
					}
					if (next_face < 0 || visited.has(next_face)) {
						break;
					}
					visited.insert(next_face);
					int nc = find_corner(next_face, v);
					if (nc < 0) {
						break;
					}
					n += face_normals[next_face] * MAX(get_face_area(next_face), CMP_EPSILON);
					cur_face = next_face;
					cur_corner = nc;
				}
			}
			corner_normals[f][i] = n.length_squared() > CMP_EPSILON2 ? n.normalized() : face_normals[f];
		}
	}

	HashSet<int> nodraw;
	if (!Engine::get_singleton()->is_editor_hint()) {
		for (int f : find_nodraw_faces()) {
			nodraw.insert(f);
		}
	}
	Vector<int> material_order;
	for (const Face &f : faces) {
		if (!material_order.has(f.material)) {
			material_order.push_back(f.material);
		}
	}
	material_order.sort();
	for (int material : material_order) {
		Ref<SurfaceTool> st;
		st.instantiate();
		st->begin(Mesh::PRIMITIVE_TRIANGLES);
		st->set_custom_format(0, SurfaceTool::CUSTOM_RGBA_FLOAT);
		bool write_uv2 = p_lightmap_uv2 && lightmap_uv2;
		bool any = false;
		for (uint32_t f = 0; f < faces.size(); f++) {
			if (faces[f].material != material || (p_skip_faces && p_skip_faces->has(f)) || nodraw.has(f)) {
				continue;
			}
			const LocalVector<Corner> &cs = faces[f].corners;
			Vector<int> tris = triangulate_face(f);
			for (int c : tris) {
				const Corner &k = cs[c];
				st->set_normal(corner_normals[f][c]);
				st->set_uv(k.uv);
				st->set_color(k.color * p_tint);
				st->set_custom(0, k.blend);
				if (write_uv2) {
					st->set_uv2(k.uv2);
				}
				st->add_vertex(vertices[k.vertex]);
				any = true;
			}
		}
		if (!any) {
			continue;
		}
		st->index();
		st->generate_tangents();
		Ref<Material> mat = get_material(material);
		if (mat.is_null()) {
			mat = p_default_material;
		}
		st->set_material(mat);
		st->commit(p_mesh);
	}
	p_mesh->set_lightmap_size_hint(p_lightmap_uv2 && lightmap_uv2 ? lightmap_size_hint : Size2i());
}

Ref<ArrayMesh> PolygonMesh::bake_mesh(const Ref<Material> &p_default_material) const {
	Ref<ArrayMesh> mesh;
	mesh.instantiate();
	bake_into(mesh, p_default_material);
	return mesh;
}

Ref<Material> PolygonMesh::create_nodraw_material() {
	Ref<StandardMaterial3D> m;
	m.instantiate();
	m->set_name("nodraw");
	m->set_albedo(Color(0.8, 0.1, 0.8, 0.4));
	m->set_transparency(BaseMaterial3D::TRANSPARENCY_ALPHA);
	m->set_shading_mode(BaseMaterial3D::SHADING_MODE_UNSHADED);
	m->set_meta("nodraw", true);
	return m;
}

bool PolygonMesh::is_nodraw_material(const Ref<Material> &p_material) {
	return p_material.is_valid() && p_material->get_meta("nodraw", false);
}

Vector<int> PolygonMesh::find_nodraw_faces() const {
	Vector<int> result;
	for (uint32_t f = 0; f < faces.size(); f++) {
		int m = faces[f].material;
		if (m >= 0 && m < materials.size() && is_nodraw_material(materials[m])) {
			result.push_back(f);
		}
	}
	return result;
}

PackedVector3Array PolygonMesh::get_collision_faces() const {
	PackedVector3Array r;
	for (uint32_t f = 0; f < faces.size(); f++) {
		const LocalVector<Corner> &cs = faces[f].corners;
		Vector<int> tris = triangulate_face(f);
		for (int c : tris) {
			r.push_back(vertices[cs[c].vertex]);
		}
	}
	return r;
}

#ifndef PHYSICS_3D_DISABLED
Ref<ConcavePolygonShape3D> PolygonMesh::bake_collision_shape() const {
	Ref<ConcavePolygonShape3D> shape;
	shape.instantiate();
	shape->set_faces(get_collision_faces());
	return shape;
}

Ref<ConvexPolygonShape3D> PolygonMesh::bake_convex_shape() const {
	Ref<ConvexPolygonShape3D> shape;
	shape.instantiate();
	PackedVector3Array points;
	for (const Vector3 &v : vertices) {
		points.push_back(v);
	}
	shape->set_points(points);
	return shape;
}
#endif // PHYSICS_3D_DISABLED

// Ported in spirit from s&box MeshExportDialog / Utility.ExportMesh (OBJ). s&box exports the baked
// triangle model; here the polygons are written as they are edited.
static String _obj_name(const String &p_name, const String &p_fallback) {
	String r = p_name.strip_edges();
	if (r.is_empty()) {
		r = p_fallback;
	}
	return r.replace(" ", "_");
}

String PolygonMesh::export_obj(const Vector<Ref<PolygonMesh>> &p_meshes, const Vector<String> &p_names, const Vector<Transform3D> &p_transforms) {
	String out = "# Iron Engine PolygonMesh export\n";
	int v_offset = 0;
	int vt_offset = 0;
	int vn_offset = 0;
	for (int m = 0; m < p_meshes.size(); m++) {
		const Ref<PolygonMesh> &mesh = p_meshes[m];
		if (mesh.is_null()) {
			continue;
		}
		const Transform3D xform = m < p_transforms.size() ? p_transforms[m] : Transform3D();
		out += "o " + _obj_name(m < p_names.size() ? p_names[m] : String(), vformat("mesh_%d", m)) + "\n";
		for (const Vector3 &v : mesh->vertices) {
			Vector3 w = xform.xform(v);
			out += "v " + String::num(w.x, 6) + " " + String::num(w.y, 6) + " " + String::num(w.z, 6) + "\n";
		}
		// One texture coordinate and one normal per corner and per face, in face order.
		int vt_count = 0;
		int vn_count = 0;
		for (const Face &f : mesh->faces) {
			for (const Corner &c : f.corners) {
				out += "vt " + String::num(c.uv.x, 6) + " " + String::num(1.0 - c.uv.y, 6) + "\n";
				vt_count++;
			}
		}
		for (uint32_t fi = 0; fi < mesh->faces.size(); fi++) {
			Vector3 n = xform.basis.xform(mesh->get_face_normal(fi));
			n = n.length_squared() > CMP_EPSILON2 ? n.normalized() : n;
			out += "vn " + String::num(n.x, 6) + " " + String::num(n.y, 6) + " " + String::num(n.z, 6) + "\n";
			vn_count++;
		}
		int vt = vt_offset;
		int last_material = -2;
		for (uint32_t fi = 0; fi < mesh->faces.size(); fi++) {
			const Face &f = mesh->faces[fi];
			if (f.corners.size() < 3) {
				vt += f.corners.size();
				continue;
			}
			if (f.material != last_material) {
				last_material = f.material;
				Ref<Material> material = mesh->get_material(f.material);
				String name = "default";
				if (material.is_valid()) {
					name = material->get_name();
					if (name.is_empty() && !material->get_path().is_empty()) {
						name = material->get_path().get_file().get_basename();
					}
					name = _obj_name(name, vformat("material_%d", f.material));
				}
				out += "usemtl " + name + "\n";
			}
			// OBJ faces wind counter-clockwise; Iron's wind clockwise, so the loop is written reversed.
			String line = "f";
			for (int i = int(f.corners.size()) - 1; i >= 0; i--) {
				line += vformat(" %d/%d/%d", f.corners[i].vertex + 1 + v_offset, vt + i + 1, int(fi) + 1 + vn_offset);
			}
			out += line + "\n";
			vt += f.corners.size();
		}
		v_offset += mesh->vertices.size();
		vt_offset += vt_count;
		vn_offset += vn_count;
	}
	return out;
}

String PolygonMesh::to_obj(const String &p_name, const Transform3D &p_transform) const {
	Vector<Ref<PolygonMesh>> meshes;
	meshes.push_back(Ref<PolygonMesh>(const_cast<PolygonMesh *>(this)));
	return export_obj(meshes, Vector<String>({ p_name }), Vector<Transform3D>({ p_transform }));
}
