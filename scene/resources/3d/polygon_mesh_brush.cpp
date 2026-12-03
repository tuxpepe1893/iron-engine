// PolygonMeshBrush: vertex paint and displacement brushes for PolygonMesh.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// VertexPaintTool.cs and DisplacementTool.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "polygon_mesh_brush.h"

#include "core/math/plane.h"
#include "core/object/class_db.h"

static _FORCE_INLINE_ uint64_t _corner_key(int p_face, int p_corner) {
	return (uint64_t(uint32_t(p_face)) << 32) | uint32_t(p_corner);
}

// ---------------------------------------------------------------------------
// Gradient noise (lattice gradients picked by an integer hash), 0 to 1.

static _FORCE_INLINE_ uint32_t _hash3(int p_x, int p_y, int p_z) {
	uint32_t h = uint32_t(p_x) * 0x8da6b343u ^ uint32_t(p_y) * 0xd8163841u ^ uint32_t(p_z) * 0xcb1ab31fu;
	h ^= h >> 15;
	h *= 0x2c1b3c6du;
	h ^= h >> 12;
	h *= 0x297a2d39u;
	h ^= h >> 15;
	return h;
}

static _FORCE_INLINE_ real_t _grad(uint32_t p_hash, real_t p_x, real_t p_y, real_t p_z) {
	// The twelve cube edge directions.
	switch (p_hash % 12) {
		case 0:
			return p_x + p_y;
		case 1:
			return -p_x + p_y;
		case 2:
			return p_x - p_y;
		case 3:
			return -p_x - p_y;
		case 4:
			return p_x + p_z;
		case 5:
			return -p_x + p_z;
		case 6:
			return p_x - p_z;
		case 7:
			return -p_x - p_z;
		case 8:
			return p_y + p_z;
		case 9:
			return -p_y + p_z;
		case 10:
			return p_y - p_z;
		default:
			return -p_y - p_z;
	}
}

static _FORCE_INLINE_ real_t _fade(real_t p_t) {
	return p_t * p_t * p_t * (p_t * (p_t * 6 - 15) + 10);
}

real_t PolygonMeshBrush::perlin_noise(const Vector3 &p_position) {
	int xi = int(Math::floor(p_position.x));
	int yi = int(Math::floor(p_position.y));
	int zi = int(Math::floor(p_position.z));
	real_t x = p_position.x - xi;
	real_t y = p_position.y - yi;
	real_t z = p_position.z - zi;
	real_t u = _fade(x), v = _fade(y), w = _fade(z);
	real_t c[8];
	for (int i = 0; i < 8; i++) {
		int dx = i & 1, dy = (i >> 1) & 1, dz = (i >> 2) & 1;
		c[i] = _grad(_hash3(xi + dx, yi + dy, zi + dz), x - dx, y - dy, z - dz);
	}
	real_t x00 = Math::lerp(c[0], c[1], u);
	real_t x10 = Math::lerp(c[2], c[3], u);
	real_t x01 = Math::lerp(c[4], c[5], u);
	real_t x11 = Math::lerp(c[6], c[7], u);
	real_t n = Math::lerp(Math::lerp(x00, x10, v), Math::lerp(x01, x11, v), w);
	// Gradient noise with these gradients stays within about [-1, 1].
	return CLAMP(n * 0.5 + 0.5, real_t(0.0), real_t(1.0));
}

// ---------------------------------------------------------------------------
// Settings

void PolygonMeshBrush::set_radius(real_t p_radius) {
	radius = MAX(p_radius, real_t(0.001));
}

void PolygonMeshBrush::set_strength(real_t p_strength) {
	strength = CLAMP(p_strength, real_t(0.0), real_t(1.0));
}

void PolygonMeshBrush::set_hardness(real_t p_hardness) {
	hardness = CLAMP(p_hardness, real_t(0.0), real_t(1.0));
}

void PolygonMeshBrush::set_spacing(real_t p_spacing) {
	spacing = MAX(p_spacing, real_t(0.0));
}

real_t PolygonMeshBrush::get_falloff(real_t p_distance) const {
	if (p_distance > radius) {
		return 0.0;
	}
	if (hardness >= 1.0) {
		return 1.0;
	}
	real_t t = p_distance / radius;
	return 1.0 - CLAMP((t - hardness) / (1.0 - hardness), real_t(0.0), real_t(1.0));
}

Color PolygonMeshBrush::apply_paint(const Color &p_current, const Color &p_target, const Color &p_mask, real_t p_amount) {
	Color desired = p_current.lerp(p_target, p_amount);
	return Color(
			Math::lerp(p_current.r, desired.r, p_mask.r),
			Math::lerp(p_current.g, desired.g, p_mask.g),
			Math::lerp(p_current.b, desired.b, p_mask.b),
			Math::lerp(p_current.a, desired.a, p_mask.a));
}

Color PolygonMeshBrush::_brush_target(bool p_invert) const {
	if (p_invert) {
		// Erasing goes back to the defaults: white, and the first blend layer.
		return paint_mode == PAINT_COLOR ? Color(1, 1, 1, 1) : Color(1, 0, 0, 0);
	}
	return paint_mode == PAINT_COLOR ? Color(color.r, color.g, color.b, 1) : blend;
}

Color PolygonMeshBrush::_brush_mask() const {
	if (paint_mode == PAINT_COLOR) {
		return Color(1, 1, 1, 0);
	}
	return Color(blend_channels & BLEND_CHANNEL_R ? 1 : 0, blend_channels & BLEND_CHANNEL_G ? 1 : 0, blend_channels & BLEND_CHANNEL_B ? 1 : 0, blend_channels & BLEND_CHANNEL_A ? 1 : 0);
}

Color PolygonMeshBrush::_corner_value(const PolygonMesh::Corner &p_corner) const {
	return paint_mode == PAINT_COLOR ? p_corner.color : p_corner.blend;
}

void PolygonMeshBrush::_set_corner_value(PolygonMesh::Corner &p_corner, const Color &p_value) const {
	if (paint_mode == PAINT_COLOR) {
		p_corner.color = Color(p_value.r, p_value.g, p_value.b, 1);
	} else {
		p_corner.blend = p_value;
	}
}

// ---------------------------------------------------------------------------
// Limits

HashSet<uint64_t> PolygonMeshBrush::get_allowed_corners(const Ref<PolygonMesh> &p_mesh) const {
	HashSet<uint64_t> r;
	if (p_mesh.is_null() || limit_mode == LIMIT_NONE) {
		return r;
	}
	auto add_vertex_corners = [&](int p_vertex) {
		for (int f : p_mesh->get_vertex_faces(p_vertex)) {
			int c = p_mesh->find_corner(f, p_vertex);
			if (c >= 0) {
				r.insert(_corner_key(f, c));
			}
		}
	};
	switch (limit_mode) {
		case LIMIT_FACES:
			for (int f : limit_faces) {
				if (f >= 0 && f < p_mesh->get_face_count()) {
					for (uint32_t c = 0; c < p_mesh->faces[f].corners.size(); c++) {
						r.insert(_corner_key(f, c));
					}
				}
			}
			break;
		case LIMIT_EDGES:
			for (int i = 0; i < limit_edges.size(); i++) {
				Vector2i e = limit_edges[i];
				if (p_mesh->has_edge(e)) {
					add_vertex_corners(e.x);
					add_vertex_corners(e.y);
				}
			}
			break;
		case LIMIT_VERTICES:
			for (int v : limit_vertices) {
				if (v >= 0 && v < p_mesh->get_vertex_count()) {
					add_vertex_corners(v);
				}
			}
			break;
		default:
			break;
	}
	return r;
}

HashSet<int> PolygonMeshBrush::get_allowed_vertices(const Ref<PolygonMesh> &p_mesh) const {
	HashSet<int> r;
	if (p_mesh.is_null() || limit_mode == LIMIT_NONE) {
		return r;
	}
	switch (limit_mode) {
		case LIMIT_FACES:
			for (int f : limit_faces) {
				if (f >= 0 && f < p_mesh->get_face_count()) {
					for (const PolygonMesh::Corner &k : p_mesh->faces[f].corners) {
						r.insert(k.vertex);
					}
				}
			}
			break;
		case LIMIT_EDGES:
			for (int i = 0; i < limit_edges.size(); i++) {
				Vector2i e = limit_edges[i];
				if (p_mesh->has_edge(e)) {
					r.insert(e.x);
					r.insert(e.y);
				}
			}
			break;
		case LIMIT_VERTICES:
			for (int v : limit_vertices) {
				if (v >= 0 && v < p_mesh->get_vertex_count()) {
					r.insert(v);
				}
			}
			break;
		default:
			break;
	}
	return r;
}

bool PolygonMeshBrush::_corner_material_allowed(const Ref<PolygonMesh> &p_mesh, int p_face) const {
	return !limit_to_material || p_mesh->get_face_material(p_face) == material;
}

bool PolygonMeshBrush::is_corner_allowed(const Ref<PolygonMesh> &p_mesh, int p_face, int p_corner) const {
	ERR_FAIL_COND_V(p_mesh.is_null(), false);
	ERR_FAIL_INDEX_V(p_face, p_mesh->get_face_count(), false);
	if (!_corner_material_allowed(p_mesh, p_face)) {
		return false;
	}
	return limit_mode == LIMIT_NONE || get_allowed_corners(p_mesh).has(_corner_key(p_face, p_corner));
}

bool PolygonMeshBrush::is_vertex_allowed(const Ref<PolygonMesh> &p_mesh, int p_vertex) const {
	ERR_FAIL_COND_V(p_mesh.is_null(), false);
	return limit_mode == LIMIT_NONE || get_allowed_vertices(p_mesh).has(p_vertex);
}

// s&box TraceSelectedFace / IsFaceAllowed: a face can be brushed when it touches the limit.
bool PolygonMeshBrush::is_face_allowed(const Ref<PolygonMesh> &p_mesh, int p_face) const {
	ERR_FAIL_COND_V(p_mesh.is_null(), false);
	ERR_FAIL_INDEX_V(p_face, p_mesh->get_face_count(), false);
	if (limit_mode == LIMIT_NONE) {
		return true;
	}
	HashSet<int> allowed = get_allowed_vertices(p_mesh);
	for (const PolygonMesh::Corner &k : p_mesh->faces[p_face].corners) {
		if (allowed.has(k.vertex)) {
			return true;
		}
	}
	return false;
}

// ---------------------------------------------------------------------------
// Strokes

PolygonMeshBrush::LocalHit PolygonMeshBrush::_to_local(const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal) {
	LocalHit h;
	h.inverse = p_transform.affine_inverse();
	h.position = h.inverse.xform(p_position);
	Vector3 n = p_transform.basis.transposed().xform(p_normal); // Normals use the inverse transpose.
	h.normal = n.length_squared() > CMP_EPSILON2 ? n.normalized() : Vector3(0, 1, 0);
	return h;
}

Vector3 PolygonMeshBrush::_vertex_normal(const Ref<PolygonMesh> &p_mesh, int p_vertex) {
	Vector3 n;
	for (int f : p_mesh->get_vertex_faces(p_vertex)) {
		n += p_mesh->get_face_normal(f);
	}
	return n.length_squared() > 0.001 ? n.normalized() : Vector3(0, 1, 0);
}

void PolygonMeshBrush::begin_stroke(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal) {
	LocalHit h = _to_local(p_transform, p_position, p_normal);
	stroke_active = true;
	stroke_first = true;
	stroke_last_position = p_position;
	stroke_distance = 0.0;
	stroke_normal = h.normal;
	flatten_point = h.position;
	flatten_normal = h.normal;
	move_last_position = p_position;
}

void PolygonMeshBrush::end_stroke() {
	stroke_active = false;
	stroke_first = false;
}

// s&box drops a dab each time the cursor travels DropSpacing along the surface.
bool PolygonMeshBrush::_stroke_step(const Vector3 &p_position, bool p_always) {
	if (!stroke_active) {
		return true; // Single dabs outside a stroke always apply.
	}
	stroke_distance += p_position.distance_to(stroke_last_position);
	stroke_last_position = p_position;
	if (!stroke_first && !p_always && stroke_distance < spacing) {
		return false;
	}
	stroke_first = false;
	stroke_distance = 0.0;
	return true;
}

int PolygonMeshBrush::paint(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, bool p_invert) {
	ERR_FAIL_COND_V(p_mesh.is_null(), 0);
	if (!_stroke_step(p_position, false)) {
		return 0;
	}
	LocalHit h = _to_local(p_transform, p_position, p_normal);
	HashSet<uint64_t> allowed = get_allowed_corners(p_mesh);
	Color target = _brush_target(p_invert);
	Color mask = _brush_mask();
	int changed = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (!_corner_material_allowed(p_mesh, f)) {
			continue;
		}
		Vector3 face_normal = p_mesh->get_face_normal(f);
		if (!paint_backfacing && h.normal.dot(face_normal) <= 0.0) {
			continue;
		}
		LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
		for (uint32_t c = 0; c < cs.size(); c++) {
			if (limit_mode != LIMIT_NONE && !allowed.has(_corner_key(f, c))) {
				continue;
			}
			real_t d = p_transform.xform(p_mesh->vertices[cs[c].vertex]).distance_to(p_position);
			if (d > radius) {
				continue;
			}
			Color current = _corner_value(cs[c]);
			Color next = apply_paint(current, target, mask, strength * get_falloff(d));
			if (next != current) {
				_set_corner_value(cs[c], next);
				changed++;
			}
		}
	}
	if (changed) {
		p_mesh->changed();
	}
	return changed;
}

HashSet<int> PolygonMeshBrush::_boundary_vertices(const Ref<PolygonMesh> &p_mesh) const {
	HashSet<int> r;
	for (const Vector2i &e : p_mesh->find_open_edges()) {
		r.insert(e.x);
		r.insert(e.y);
	}
	return r;
}

Vector3 PolygonMeshBrush::get_displace_normal(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, const Vector3 &p_ray_direction) const {
	ERR_FAIL_COND_V(p_mesh.is_null(), Vector3(0, 1, 0));
	LocalHit h = _to_local(p_transform, p_position, p_normal);
	auto world_axis = [&](const Vector3 &p_axis) {
		Vector3 n = h.inverse.basis.xform(p_axis);
		return n.length_squared() > CMP_EPSILON2 ? n.normalized() : p_axis;
	};
	switch (normal_mode) {
		case NORMAL_AVERAGE: {
			Vector3 sum;
			for (int v = 0; v < p_mesh->get_vertex_count(); v++) {
				if (p_transform.xform(p_mesh->vertices[v]).distance_to(p_position) <= radius) {
					sum += _vertex_normal(p_mesh, v);
				}
			}
			return sum.length_squared() > 0.001 ? sum.normalized() : h.normal;
		}
		case NORMAL_STROKE:
			return stroke_active && stroke_normal.length_squared() > 0.001 ? stroke_normal : h.normal;
		case NORMAL_X:
			return world_axis(Vector3(1, 0, 0));
		case NORMAL_Y:
			return world_axis(Vector3(0, 1, 0));
		case NORMAL_Z:
			return world_axis(Vector3(0, 0, 1));
		case NORMAL_VIEW:
			return p_ray_direction.length_squared() > CMP_EPSILON2 ? world_axis(-p_ray_direction.normalized()) : h.normal;
	}
	return h.normal;
}

int PolygonMeshBrush::displace(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, const Vector3 &p_ray_origin, const Vector3 &p_ray_direction, bool p_invert, bool p_smooth) {
	ERR_FAIL_COND_V(p_mesh.is_null(), 0);
	DisplaceMode mode = displace_mode;
	if (p_smooth) {
		mode = DISPLACE_SMOOTH;
	} else if (p_invert && (mode == DISPLACE_RAISE || mode == DISPLACE_LOWER)) {
		mode = mode == DISPLACE_RAISE ? DISPLACE_LOWER : DISPLACE_RAISE;
	}
	if (!_stroke_step(p_position, mode == DISPLACE_MOVE)) {
		return 0;
	}
	LocalHit h = _to_local(p_transform, p_position, p_normal);
	Vector3 normal = get_displace_normal(p_mesh, p_transform, p_position, p_normal, p_ray_direction);
	HashSet<int> allowed = get_allowed_vertices(p_mesh);
	HashSet<int> boundary;
	if (mode == DISPLACE_SMOOTH) {
		boundary = _boundary_vertices(p_mesh);
	}

	Vector3 move_delta;
	if (mode == DISPLACE_MOVE) {
		// Drag along the plane facing the camera through the last cursor position.
		if (!stroke_active) {
			return 0;
		}
		Vector3 view = p_ray_direction.normalized();
		Plane plane(view, move_last_position);
		Vector3 hit;
		if (view.length_squared() > CMP_EPSILON2 && plane.intersects_ray(p_ray_origin, view, &hit)) {
			move_delta = h.inverse.xform(hit) - h.inverse.xform(move_last_position);
			move_last_position = hit;
		}
		if (move_delta.length_squared() < CMP_EPSILON2) {
			return 0;
		}
	}

	// Smoothing reads neighbours, so compute from a snapshot of the positions.
	LocalVector<Vector3> start;
	start = p_mesh->vertices;
	int changed = 0;
	for (int v = 0; v < p_mesh->get_vertex_count(); v++) {
		if (limit_mode != LIMIT_NONE && !allowed.has(v)) {
			continue;
		}
		Vector3 current = start[v];
		real_t d = p_transform.xform(current).distance_to(p_position);
		if (d > radius) {
			continue;
		}
		if (p_mesh->get_vertex_faces(v).is_empty()) {
			continue;
		}
		if (!paint_backfacing && h.normal.dot(_vertex_normal(p_mesh, v)) < 0.0) {
			continue;
		}
		real_t falloff = get_falloff(d);
		Vector3 next = current;
		switch (mode) {
			case DISPLACE_RAISE:
			case DISPLACE_LOWER:
				next += normal * ((mode == DISPLACE_RAISE ? 1.0 : -1.0) * displace_amplitude * strength * falloff);
				break;
			case DISPLACE_SMOOTH: {
				bool on_boundary = boundary.has(v);
				Vector3 sum;
				int count = 0;
				for (const Vector2i &e : p_mesh->get_vertex_edges(v)) {
					int other = e.x == v ? e.y : e.x;
					if (on_boundary && !boundary.has(other)) {
						continue; // Boundary vertices slide along the boundary only.
					}
					sum += start[other];
					count++;
				}
				if (count > 0) {
					next = current.lerp(sum / count, strength * falloff);
				}
			} break;
			case DISPLACE_FLATTEN: {
				real_t dist = (current - flatten_point).dot(flatten_normal);
				if ((flatten_mode == FLATTEN_RAISE_ONLY && dist >= 0.0) || (flatten_mode == FLATTEN_LOWER_ONLY && dist <= 0.0)) {
					continue;
				}
				next = current.lerp(current - flatten_normal * dist, strength * falloff);
			} break;
			case DISPLACE_PINCH: {
				Vector3 to_center = h.position - current;
				real_t dist = to_center.length();
				if (dist < 0.001) {
					continue;
				}
				Vector3 movement = to_center / dist * ((p_invert ? -1.0 : 1.0) * displace_amplitude * strength * falloff);
				if (movement.length() > dist) {
					movement = to_center;
				}
				next += movement;
			} break;
			case DISPLACE_MOVE:
				next += move_delta * falloff;
				break;
			case DISPLACE_NOISE: {
				real_t n = perlin_noise(p_transform.xform(current) / noise_scale + Vector3(noise_seed * 137.31, noise_seed * 269.17, noise_seed * 419.53));
				next += normal * ((n * 2.0 - 1.0) * displace_amplitude * strength * falloff * (p_invert ? -1.0 : 1.0));
			} break;
		}
		if (!next.is_equal_approx(current)) {
			p_mesh->vertices[v] = next;
			changed++;
		}
	}
	if (changed) {
		p_mesh->changed();
	}
	return changed;
}

PackedInt32Array PolygonMeshBrush::get_brush_vertices(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, real_t p_radius_scale) const {
	PackedInt32Array r;
	ERR_FAIL_COND_V(p_mesh.is_null(), r);
	LocalHit h = _to_local(p_transform, p_position, p_normal);
	HashSet<int> allowed = get_allowed_vertices(p_mesh);
	real_t reach = radius * p_radius_scale;
	for (int v = 0; v < p_mesh->get_vertex_count(); v++) {
		if (limit_mode != LIMIT_NONE && !allowed.has(v)) {
			continue;
		}
		if (p_transform.xform(p_mesh->vertices[v]).distance_to(p_position) > reach) {
			continue;
		}
		bool reachable = false;
		for (int f : p_mesh->get_vertex_faces(v)) {
			if (_corner_material_allowed(p_mesh, f) && (paint_backfacing || h.normal.dot(p_mesh->get_face_normal(f)) > 0.0)) {
				reachable = true;
				break;
			}
		}
		if (reachable) {
			r.push_back(v);
		}
	}
	return r;
}

// ---------------------------------------------------------------------------
// Fills

real_t PolygonMeshBrush::get_noise_falloff(const Vector3 &p_world_position) const {
	Vector3 p = p_world_position / MAX(noise_scale, real_t(0.01));
	real_t n = perlin_noise(p + Vector3(noise_seed * 137.31, noise_seed * 269.17, noise_seed * 419.53));
	real_t sharpness = Math::lerp(real_t(1.0), real_t(8.0), noise_contrast);
	return CLAMP((n - 0.5) * sharpness + 0.5, real_t(0.0), real_t(1.0));
}

real_t PolygonMeshBrush::get_curvature_falloff(const Ref<PolygonMesh> &p_mesh, int p_vertex) const {
	ERR_FAIL_COND_V(p_mesh.is_null(), 0.0);
	real_t max_convex = 0.0;
	for (const Vector2i &e : p_mesh->get_vertex_edges(p_vertex)) {
		Vector<int> fs = p_mesh->get_edge_faces(e);
		if (fs.size() != 2) {
			continue;
		}
		Vector3 na = p_mesh->get_face_normal(fs[0]);
		Vector3 nb = p_mesh->get_face_normal(fs[1]);
		// Only convex edges wear: the other face bends away from this face's normal.
		if (na.dot(p_mesh->get_face_center(fs[1]) - p_mesh->get_face_center(fs[0])) >= 0.0) {
			continue;
		}
		real_t angle = Math::rad_to_deg(Math::acos(CLAMP(na.dot(nb), real_t(-1.0), real_t(1.0))));
		max_convex = MAX(max_convex, angle);
	}
	return CLAMP(max_convex / MAX(curvature_angle, real_t(1.0)), real_t(0.0), real_t(1.0));
}

real_t PolygonMeshBrush::get_occlusion_falloff(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_world_position, const Vector3 &p_world_normal, const Array &p_occluders) const {
	struct Occluder {
		Ref<PolygonMesh> mesh;
		Transform3D transform;
		Transform3D inverse;
	};
	LocalVector<Occluder> occluders;
	if (p_mesh.is_valid()) {
		occluders.push_back({ p_mesh, p_transform, p_transform.affine_inverse() });
	}
	for (int i = 0; i + 1 < p_occluders.size(); i += 2) {
		Ref<PolygonMesh> m = p_occluders[i];
		if (m.is_valid() && m != p_mesh) {
			Transform3D t = p_occluders[i + 1];
			occluders.push_back({ m, t, t.affine_inverse() });
		}
	}
	Vector3 n = p_world_normal.length_squared() > CMP_EPSILON2 ? p_world_normal.normalized() : Vector3(0, 1, 0);
	Vector3 u = (Math::abs(n.y) > 0.9 ? Vector3(1, 0, 0) : Vector3(0, 1, 0)).cross(n).normalized();
	Vector3 w = n.cross(u);
	Vector3 origin = p_world_position + n * OCCLUSION_LIFT;
	int hits = 0;
	for (int i = 0; i < OCCLUSION_RAY_COUNT; i++) {
		// Fibonacci hemisphere around the normal (s&box OcclusionRays).
		real_t x = (i + 0.5) / OCCLUSION_RAY_COUNT;
		real_t r = Math::sqrt(1.0 - x * x);
		real_t a = i * Math::PI * (3.0 - Math::sqrt(5.0));
		Vector3 dir = n * x + u * (Math::cos(a) * r) + w * (Math::sin(a) * r);
		for (const Occluder &o : occluders) {
			Vector3 local_hit;
			if (o.mesh->intersect_ray(o.inverse.xform(origin), o.inverse.basis.xform(dir), &local_hit) >= 0 && o.transform.xform(local_hit).distance_to(origin) <= occlusion_radius) {
				hits++;
				break;
			}
		}
	}
	// A two-plane corner blocks about half of the hemisphere, which counts as fully painted.
	return CLAMP(2.0 * hits / OCCLUSION_RAY_COUNT, 0.0, 1.0);
}

real_t PolygonMeshBrush::_fill_falloff(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, int p_vertex, const Array &p_occluders) const {
	switch (fill_mode) {
		case FILL_NOISE:
			return get_noise_falloff(p_transform.xform(p_mesh->vertices[p_vertex]));
		case FILL_OCCLUSION: {
			Vector3 n = p_transform.basis.inverse().transposed().xform(_vertex_normal(p_mesh, p_vertex));
			return get_occlusion_falloff(p_mesh, p_transform, p_transform.xform(p_mesh->vertices[p_vertex]), n, p_occluders);
		}
		case FILL_CURVATURE:
			return get_curvature_falloff(p_mesh, p_vertex);
		default:
			return 1.0;
	}
}

int PolygonMeshBrush::fill(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Array &p_occluders) {
	ERR_FAIL_COND_V(p_mesh.is_null(), 0);
	HashSet<uint64_t> allowed = get_allowed_corners(p_mesh);
	HashMap<int, real_t> falloff_cache;
	Color target = _brush_target(false);
	Color mask = _brush_mask();
	int changed = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (!_corner_material_allowed(p_mesh, f)) {
			continue;
		}
		LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
		for (uint32_t c = 0; c < cs.size(); c++) {
			if (limit_mode != LIMIT_NONE && !allowed.has(_corner_key(f, c))) {
				continue;
			}
			int v = cs[c].vertex;
			real_t *cached = falloff_cache.getptr(v);
			real_t falloff = cached ? *cached : _fill_falloff(p_mesh, p_transform, v, p_occluders);
			if (!cached) {
				falloff_cache[v] = falloff;
			}
			Color current = _corner_value(cs[c]);
			Color next = apply_paint(current, target, mask, strength * falloff);
			if (next != current) {
				_set_corner_value(cs[c], next);
				changed++;
			}
		}
	}
	if (changed) {
		p_mesh->changed();
	}
	return changed;
}

int PolygonMeshBrush::invert_fill(const Ref<PolygonMesh> &p_mesh) {
	ERR_FAIL_COND_V(p_mesh.is_null(), 0);
	HashSet<uint64_t> allowed = get_allowed_corners(p_mesh);
	int changed = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (!_corner_material_allowed(p_mesh, f)) {
			continue;
		}
		LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
		for (uint32_t c = 0; c < cs.size(); c++) {
			if (limit_mode != LIMIT_NONE && !allowed.has(_corner_key(f, c))) {
				continue;
			}
			Color current = _corner_value(cs[c]);
			_set_corner_value(cs[c], Color(1, 1, 1, 1) - current);
			changed++;
		}
	}
	if (changed) {
		p_mesh->changed();
	}
	return changed;
}

int PolygonMeshBrush::reset_fill(const Ref<PolygonMesh> &p_mesh) {
	ERR_FAIL_COND_V(p_mesh.is_null(), 0);
	HashSet<uint64_t> allowed = get_allowed_corners(p_mesh);
	int changed = 0;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (!_corner_material_allowed(p_mesh, f)) {
			continue;
		}
		LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
		for (uint32_t c = 0; c < cs.size(); c++) {
			if (limit_mode != LIMIT_NONE && !allowed.has(_corner_key(f, c))) {
				continue;
			}
			Color current = _corner_value(cs[c]);
			Color reset = paint_mode == PAINT_COLOR ? Color(1, 1, 1, 1) : Color(1, 0, 0, 0);
			if (current != reset) {
				_set_corner_value(cs[c], reset);
				changed++;
			}
		}
	}
	if (changed) {
		p_mesh->changed();
	}
	return changed;
}

// ---------------------------------------------------------------------------
// Binding

void PolygonMeshBrush::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_radius", "radius"), &PolygonMeshBrush::set_radius);
	ClassDB::bind_method(D_METHOD("get_radius"), &PolygonMeshBrush::get_radius);
	ClassDB::bind_method(D_METHOD("set_strength", "strength"), &PolygonMeshBrush::set_strength);
	ClassDB::bind_method(D_METHOD("get_strength"), &PolygonMeshBrush::get_strength);
	ClassDB::bind_method(D_METHOD("set_hardness", "hardness"), &PolygonMeshBrush::set_hardness);
	ClassDB::bind_method(D_METHOD("get_hardness"), &PolygonMeshBrush::get_hardness);
	ClassDB::bind_method(D_METHOD("set_spacing", "spacing"), &PolygonMeshBrush::set_spacing);
	ClassDB::bind_method(D_METHOD("get_spacing"), &PolygonMeshBrush::get_spacing);
	ClassDB::bind_method(D_METHOD("set_paint_backfacing", "enable"), &PolygonMeshBrush::set_paint_backfacing);
	ClassDB::bind_method(D_METHOD("get_paint_backfacing"), &PolygonMeshBrush::get_paint_backfacing);
	ClassDB::bind_method(D_METHOD("set_paint_mode", "mode"), &PolygonMeshBrush::set_paint_mode);
	ClassDB::bind_method(D_METHOD("get_paint_mode"), &PolygonMeshBrush::get_paint_mode);
	ClassDB::bind_method(D_METHOD("set_color", "color"), &PolygonMeshBrush::set_color);
	ClassDB::bind_method(D_METHOD("get_color"), &PolygonMeshBrush::get_color);
	ClassDB::bind_method(D_METHOD("set_blend", "blend"), &PolygonMeshBrush::set_blend);
	ClassDB::bind_method(D_METHOD("get_blend"), &PolygonMeshBrush::get_blend);
	ClassDB::bind_method(D_METHOD("set_blend_channels", "channels"), &PolygonMeshBrush::set_blend_channels);
	ClassDB::bind_method(D_METHOD("get_blend_channels"), &PolygonMeshBrush::get_blend_channels);
	ClassDB::bind_method(D_METHOD("set_limit_mode", "mode"), &PolygonMeshBrush::set_limit_mode);
	ClassDB::bind_method(D_METHOD("get_limit_mode"), &PolygonMeshBrush::get_limit_mode);
	ClassDB::bind_method(D_METHOD("set_limit_faces", "faces"), &PolygonMeshBrush::set_limit_faces);
	ClassDB::bind_method(D_METHOD("get_limit_faces"), &PolygonMeshBrush::get_limit_faces);
	ClassDB::bind_method(D_METHOD("set_limit_edges", "edges"), &PolygonMeshBrush::set_limit_edges);
	ClassDB::bind_method(D_METHOD("get_limit_edges"), &PolygonMeshBrush::get_limit_edges);
	ClassDB::bind_method(D_METHOD("set_limit_vertices", "vertices"), &PolygonMeshBrush::set_limit_vertices);
	ClassDB::bind_method(D_METHOD("get_limit_vertices"), &PolygonMeshBrush::get_limit_vertices);
	ClassDB::bind_method(D_METHOD("set_limit_to_material", "enable"), &PolygonMeshBrush::set_limit_to_material);
	ClassDB::bind_method(D_METHOD("get_limit_to_material"), &PolygonMeshBrush::get_limit_to_material);
	ClassDB::bind_method(D_METHOD("set_material", "material"), &PolygonMeshBrush::set_material);
	ClassDB::bind_method(D_METHOD("get_material"), &PolygonMeshBrush::get_material);
	ClassDB::bind_method(D_METHOD("set_fill_mode", "mode"), &PolygonMeshBrush::set_fill_mode);
	ClassDB::bind_method(D_METHOD("get_fill_mode"), &PolygonMeshBrush::get_fill_mode);
	ClassDB::bind_method(D_METHOD("set_noise_scale", "scale"), &PolygonMeshBrush::set_noise_scale);
	ClassDB::bind_method(D_METHOD("get_noise_scale"), &PolygonMeshBrush::get_noise_scale);
	ClassDB::bind_method(D_METHOD("set_noise_seed", "seed"), &PolygonMeshBrush::set_noise_seed);
	ClassDB::bind_method(D_METHOD("get_noise_seed"), &PolygonMeshBrush::get_noise_seed);
	ClassDB::bind_method(D_METHOD("set_noise_contrast", "contrast"), &PolygonMeshBrush::set_noise_contrast);
	ClassDB::bind_method(D_METHOD("get_noise_contrast"), &PolygonMeshBrush::get_noise_contrast);
	ClassDB::bind_method(D_METHOD("set_occlusion_radius", "radius"), &PolygonMeshBrush::set_occlusion_radius);
	ClassDB::bind_method(D_METHOD("get_occlusion_radius"), &PolygonMeshBrush::get_occlusion_radius);
	ClassDB::bind_method(D_METHOD("set_curvature_angle", "degrees"), &PolygonMeshBrush::set_curvature_angle);
	ClassDB::bind_method(D_METHOD("get_curvature_angle"), &PolygonMeshBrush::get_curvature_angle);
	ClassDB::bind_method(D_METHOD("set_displace_mode", "mode"), &PolygonMeshBrush::set_displace_mode);
	ClassDB::bind_method(D_METHOD("get_displace_mode"), &PolygonMeshBrush::get_displace_mode);
	ClassDB::bind_method(D_METHOD("set_normal_mode", "mode"), &PolygonMeshBrush::set_normal_mode);
	ClassDB::bind_method(D_METHOD("get_normal_mode"), &PolygonMeshBrush::get_normal_mode);
	ClassDB::bind_method(D_METHOD("set_flatten_mode", "mode"), &PolygonMeshBrush::set_flatten_mode);
	ClassDB::bind_method(D_METHOD("get_flatten_mode"), &PolygonMeshBrush::get_flatten_mode);
	ClassDB::bind_method(D_METHOD("set_displace_amplitude", "amplitude"), &PolygonMeshBrush::set_displace_amplitude);
	ClassDB::bind_method(D_METHOD("get_displace_amplitude"), &PolygonMeshBrush::get_displace_amplitude);

	ClassDB::bind_method(D_METHOD("get_falloff", "distance"), &PolygonMeshBrush::get_falloff);
	ClassDB::bind_method(D_METHOD("is_corner_allowed", "mesh", "face", "corner"), &PolygonMeshBrush::is_corner_allowed);
	ClassDB::bind_method(D_METHOD("is_vertex_allowed", "mesh", "vertex"), &PolygonMeshBrush::is_vertex_allowed);
	ClassDB::bind_method(D_METHOD("is_face_allowed", "mesh", "face"), &PolygonMeshBrush::is_face_allowed);
	ClassDB::bind_method(D_METHOD("begin_stroke", "mesh", "transform", "position", "normal"), &PolygonMeshBrush::begin_stroke);
	ClassDB::bind_method(D_METHOD("end_stroke"), &PolygonMeshBrush::end_stroke);
	ClassDB::bind_method(D_METHOD("is_stroke_active"), &PolygonMeshBrush::is_stroke_active);
	ClassDB::bind_method(D_METHOD("paint", "mesh", "transform", "position", "normal", "invert"), &PolygonMeshBrush::paint, DEFVAL(false));
	ClassDB::bind_method(D_METHOD("displace", "mesh", "transform", "position", "normal", "ray_origin", "ray_direction", "invert", "smooth"), &PolygonMeshBrush::displace, DEFVAL(false), DEFVAL(false));
	ClassDB::bind_method(D_METHOD("get_displace_normal", "mesh", "transform", "position", "normal", "ray_direction"), &PolygonMeshBrush::get_displace_normal);
	ClassDB::bind_method(D_METHOD("get_brush_vertices", "mesh", "transform", "position", "normal", "radius_scale"), &PolygonMeshBrush::get_brush_vertices, DEFVAL(1.0));
	ClassDB::bind_method(D_METHOD("fill", "mesh", "transform", "occluders"), &PolygonMeshBrush::fill, DEFVAL(Transform3D()), DEFVAL(Array()));
	ClassDB::bind_method(D_METHOD("invert_fill", "mesh"), &PolygonMeshBrush::invert_fill);
	ClassDB::bind_method(D_METHOD("reset_fill", "mesh"), &PolygonMeshBrush::reset_fill);
	ClassDB::bind_method(D_METHOD("get_noise_falloff", "world_position"), &PolygonMeshBrush::get_noise_falloff);
	ClassDB::bind_method(D_METHOD("get_curvature_falloff", "mesh", "vertex"), &PolygonMeshBrush::get_curvature_falloff);
	ClassDB::bind_method(D_METHOD("get_occlusion_falloff", "mesh", "transform", "world_position", "world_normal", "occluders"), &PolygonMeshBrush::get_occlusion_falloff, DEFVAL(Array()));
	ClassDB::bind_static_method("PolygonMeshBrush", D_METHOD("apply_paint", "current", "target", "mask", "amount"), &PolygonMeshBrush::apply_paint);
	ClassDB::bind_static_method("PolygonMeshBrush", D_METHOD("perlin_noise", "position"), &PolygonMeshBrush::perlin_noise);

	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "radius", PROPERTY_HINT_RANGE, "0.001,100,0.01,or_greater,suffix:m"), "set_radius", "get_radius");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "strength", PROPERTY_HINT_RANGE, "0,1,0.01"), "set_strength", "get_strength");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "hardness", PROPERTY_HINT_RANGE, "0,1,0.01"), "set_hardness", "get_hardness");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "spacing", PROPERTY_HINT_RANGE, "0,10,0.01,or_greater,suffix:m"), "set_spacing", "get_spacing");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "paint_backfacing"), "set_paint_backfacing", "get_paint_backfacing");

	ADD_GROUP("Paint", "");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "paint_mode", PROPERTY_HINT_ENUM, "Color,Blend"), "set_paint_mode", "get_paint_mode");
	ADD_PROPERTY(PropertyInfo(Variant::COLOR, "color", PROPERTY_HINT_COLOR_NO_ALPHA), "set_color", "get_color");
	ADD_PROPERTY(PropertyInfo(Variant::COLOR, "blend"), "set_blend", "get_blend");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "blend_channels", PROPERTY_HINT_FLAGS, "R,G,B,A"), "set_blend_channels", "get_blend_channels");

	ADD_GROUP("Limit", "limit_");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "limit_mode", PROPERTY_HINT_ENUM, "None,Faces,Edges,Vertices"), "set_limit_mode", "get_limit_mode");
	ADD_PROPERTY(PropertyInfo(Variant::PACKED_INT32_ARRAY, "limit_faces"), "set_limit_faces", "get_limit_faces");
	ADD_PROPERTY(PropertyInfo(Variant::ARRAY, "limit_edges", PROPERTY_HINT_ARRAY_TYPE, "Vector2i"), "set_limit_edges", "get_limit_edges");
	ADD_PROPERTY(PropertyInfo(Variant::PACKED_INT32_ARRAY, "limit_vertices"), "set_limit_vertices", "get_limit_vertices");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "limit_to_material"), "set_limit_to_material", "get_limit_to_material");
	ADD_GROUP("", "");
	ADD_PROPERTY(PropertyInfo(Variant::OBJECT, "material", PROPERTY_HINT_RESOURCE_TYPE, "Material"), "set_material", "get_material");

	ADD_GROUP("Fill", "");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "fill_mode", PROPERTY_HINT_ENUM, "Flood,Noise,Occlusion,Curvature"), "set_fill_mode", "get_fill_mode");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "noise_scale", PROPERTY_HINT_RANGE, "0.01,100,0.01,or_greater,suffix:m"), "set_noise_scale", "get_noise_scale");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "noise_seed"), "set_noise_seed", "get_noise_seed");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "noise_contrast", PROPERTY_HINT_RANGE, "0,1,0.01"), "set_noise_contrast", "get_noise_contrast");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "occlusion_radius", PROPERTY_HINT_RANGE, "0.01,10,0.01,or_greater,suffix:m"), "set_occlusion_radius", "get_occlusion_radius");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "curvature_angle", PROPERTY_HINT_RANGE, "1,180,1,degrees"), "set_curvature_angle", "get_curvature_angle");

	ADD_GROUP("Displacement", "");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "displace_mode", PROPERTY_HINT_ENUM, "Raise,Lower,Smooth,Flatten,Pinch,Move,Noise"), "set_displace_mode", "get_displace_mode");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "normal_mode", PROPERTY_HINT_ENUM, "Average,Stroke,X,Y,Z,View"), "set_normal_mode", "get_normal_mode");
	ADD_PROPERTY(PropertyInfo(Variant::INT, "flatten_mode", PROPERTY_HINT_ENUM, "Center,Raise Only,Lower Only"), "set_flatten_mode", "get_flatten_mode");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "displace_amplitude", PROPERTY_HINT_RANGE, "0.001,10,0.001,or_greater,suffix:m"), "set_displace_amplitude", "get_displace_amplitude");

	BIND_ENUM_CONSTANT(PAINT_COLOR);
	BIND_ENUM_CONSTANT(PAINT_BLEND);
	BIND_ENUM_CONSTANT(LIMIT_NONE);
	BIND_ENUM_CONSTANT(LIMIT_FACES);
	BIND_ENUM_CONSTANT(LIMIT_EDGES);
	BIND_ENUM_CONSTANT(LIMIT_VERTICES);
	BIND_ENUM_CONSTANT(FILL_FLOOD);
	BIND_ENUM_CONSTANT(FILL_NOISE);
	BIND_ENUM_CONSTANT(FILL_OCCLUSION);
	BIND_ENUM_CONSTANT(FILL_CURVATURE);
	BIND_ENUM_CONSTANT(DISPLACE_RAISE);
	BIND_ENUM_CONSTANT(DISPLACE_LOWER);
	BIND_ENUM_CONSTANT(DISPLACE_SMOOTH);
	BIND_ENUM_CONSTANT(DISPLACE_FLATTEN);
	BIND_ENUM_CONSTANT(DISPLACE_PINCH);
	BIND_ENUM_CONSTANT(DISPLACE_MOVE);
	BIND_ENUM_CONSTANT(DISPLACE_NOISE);
	BIND_ENUM_CONSTANT(NORMAL_AVERAGE);
	BIND_ENUM_CONSTANT(NORMAL_STROKE);
	BIND_ENUM_CONSTANT(NORMAL_X);
	BIND_ENUM_CONSTANT(NORMAL_Y);
	BIND_ENUM_CONSTANT(NORMAL_Z);
	BIND_ENUM_CONSTANT(NORMAL_VIEW);
	BIND_ENUM_CONSTANT(FLATTEN_CENTER);
	BIND_ENUM_CONSTANT(FLATTEN_RAISE_ONLY);
	BIND_ENUM_CONSTANT(FLATTEN_LOWER_ONLY);
	BIND_ENUM_CONSTANT(BLEND_CHANNEL_R);
	BIND_ENUM_CONSTANT(BLEND_CHANNEL_G);
	BIND_ENUM_CONSTANT(BLEND_CHANNEL_B);
	BIND_ENUM_CONSTANT(BLEND_CHANNEL_A);
}
