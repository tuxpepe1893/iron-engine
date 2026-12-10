// PolygonMesh primitives: box, hollow box, wedge, cylinder, cone, sphere, stairs, arch,
// doorway, plane, torus, extruded outlines, walls, cables, sweeps along a path, and import
// from triangle meshes and from the earlier mapping tools' ArrayMesh data.
//
// Portions ported from s&box, Facepunch/sbox-public
// game/addons/tools/Code/MeshEditor/Primitives/ (Block.cs, Stairs.cs, Doorway.cs, Quad.cs,
// Cylinder.cs, Sphere.cs, Spike.cs, BoxSidesControlWidget.cs) and
// game/addons/tools/Code/Scene/Mesh/Tools/ (PrimitiveTool.cs, BlockEditor.cs, PolygonEditor.cs,
// WallEditor.cs, CableEditor.cs, PathExtrudeTool.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// s&box builds primitives Z-up in inches with counter-clockwise front faces. Here every
// primitive is built Y-up in meters, and each polygon is given with an outward direction:
// the builder flips it to Iron's clockwise front-face winding so get_face_normal() points
// out of the solid. All primitives get grid-aligned UVs (texture_align_to_grid) and fill
// p_bounds exactly; curved primitives are built in unit space and mapped onto p_bounds.

#include "core/math/math_funcs.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"
#include "scene/resources/3d/polygon_mesh.h"

namespace {

using Corner = PolygonMesh::Corner;
using Face = PolygonMesh::Face;

// A position snapped to a grid of 1 / p_scale meters, for welding. 64-bit and clamped: a 32-bit
// key overflows (undefined behavior, in practice false welds) beyond about 21 km at 0.01 mm.
struct WeldKey {
	int64_t x = 0;
	int64_t y = 0;
	int64_t z = 0;

	static int64_t snap(real_t p_value, double p_scale) {
		double v = Math::round(double(p_value) * p_scale);
		if (Math::is_nan(v)) {
			return 0;
		}
		return int64_t(CLAMP(v, -9.0e18, 9.0e18));
	}

	WeldKey() {}
	WeldKey(const Vector3 &p_position, double p_scale) :
			x(snap(p_position.x, p_scale)), y(snap(p_position.y, p_scale)), z(snap(p_position.z, p_scale)) {}

	bool operator==(const WeldKey &p_other) const { return x == p_other.x && y == p_other.y && z == p_other.z; }
	uint32_t hash() const { return hash_fmix32(hash_murmur3_one_64(uint64_t(x), hash_murmur3_one_64(uint64_t(y), hash_murmur3_one_64(uint64_t(z))))); }
};

// Welds positions on a 0.1 mm grid and adds polygons with a given outward direction.
struct PrimitiveBuilder {
	Ref<PolygonMesh> mesh;
	HashMap<WeldKey, int> lookup;

	PrimitiveBuilder() {
		mesh.instantiate();
	}

	int vertex(const Vector3 &p_position) {
		WeldKey k(p_position, 10000);
		int *existing = lookup.getptr(k);
		if (existing) {
			return *existing;
		}
		mesh->vertices.push_back(p_position);
		int index = mesh->vertices.size() - 1;
		lookup[k] = index;
		return index;
	}

	// Start a new detached part: later vertices are not welded to earlier ones.
	void new_part() {
		lookup.clear();
	}

	// Adds a polygon, reversing it if needed so its front (clockwise) side faces p_outward.
	// Consecutive duplicate corners (collapsed poles) are dropped; fewer than 3 adds nothing.
	int face(const LocalVector<Vector3> &p_points, const Vector3 &p_outward) {
		LocalVector<int> ids;
		for (const Vector3 &p : p_points) {
			int v = vertex(p);
			if (ids.is_empty() || ids[ids.size() - 1] != v) {
				ids.push_back(v);
			}
		}
		while (ids.size() > 1 && ids[0] == ids[ids.size() - 1]) {
			ids.remove_at(ids.size() - 1);
		}
		if (ids.size() < 3) {
			return -1;
		}
		Vector3 n;
		for (uint32_t i = 0; i < ids.size(); i++) {
			n += mesh->vertices[ids[(i + 1) % ids.size()]].cross(mesh->vertices[ids[i]]);
		}
		if (n.dot(p_outward) < 0) {
			ids.reverse();
		}
		Face f;
		for (int v : ids) {
			Corner k;
			k.vertex = v;
			f.corners.push_back(k);
		}
		mesh->faces.push_back(f);
		return mesh->faces.size() - 1;
	}

	// Convex solids: outward is from an interior point to the face center.
	int convex_face(const LocalVector<Vector3> &p_points, const Vector3 &p_interior) {
		Vector3 center;
		for (const Vector3 &p : p_points) {
			center += p;
		}
		center /= real_t(MAX(1u, p_points.size()));
		return face(p_points, center - p_interior);
	}

	// Map the vertices from their current bounds onto p_bounds, per axis.
	void fit_to(const AABB &p_bounds) {
		if (mesh->vertices.is_empty()) {
			return;
		}
		AABB from = mesh->get_aabb();
		Vector3 lo = p_bounds.position;
		Vector3 hi = p_bounds.get_end();
		for (Vector3 &p : mesh->vertices) {
			for (int a = 0; a < 3; a++) {
				if (from.size[a] <= CMP_EPSILON) {
					p[a] = lo[a] + (hi[a] - lo[a]) * 0.5;
					continue;
				}
				real_t t = (p[a] - from.position[a]) / from.size[a];
				p[a] = t <= 0 ? lo[a] : (t >= 1 ? hi[a] : lo[a] + t * (hi[a] - lo[a]));
			}
		}
	}

	Ref<PolygonMesh> finish(const Ref<Material> &p_material) {
		if (p_material.is_valid()) {
			mesh->set_materials(Vector<Ref<Material>>({ p_material }));
			for (Face &f : mesh->faces) {
				f.material = 0;
			}
		}
		Vector<int> all;
		for (uint32_t i = 0; i < mesh->faces.size(); i++) {
			all.push_back(i);
		}
		mesh->texture_align_to_grid(all);
		mesh->changed();
		return mesh;
	}
};

LocalVector<Vector3> pts(std::initializer_list<Vector3> p_points) {
	LocalVector<Vector3> r;
	for (const Vector3 &p : p_points) {
		r.push_back(p);
	}
	return r;
}

// Ported from s&box Block.cs BlockPrimitive.Build (all sides, Solid or Hollow).
void add_box(PrimitiveBuilder &r_builder, const Vector3 &p_lo, const Vector3 &p_hi, bool p_inward = false) {
	Vector3 c[8];
	for (int i = 0; i < 8; i++) {
		c[i] = Vector3((i & 1) ? p_hi.x : p_lo.x, (i & 2) ? p_hi.y : p_lo.y, (i & 4) ? p_hi.z : p_lo.z);
	}
	const int sides[6][4] = { { 0, 2, 6, 4 }, { 1, 3, 7, 5 }, { 0, 1, 5, 4 }, { 2, 3, 7, 6 }, { 0, 1, 3, 2 }, { 4, 5, 7, 6 } };
	const Vector3 normals[6] = { Vector3(-1, 0, 0), Vector3(1, 0, 0), Vector3(0, -1, 0), Vector3(0, 1, 0), Vector3(0, 0, -1), Vector3(0, 0, 1) };
	for (int s = 0; s < 6; s++) {
		LocalVector<Vector3> quad;
		for (int i = 0; i < 4; i++) {
			quad.push_back(c[sides[s][i]]);
		}
		r_builder.face(quad, p_inward ? -normals[s] : normals[s]);
	}
}

// Intersection of the 2D lines p0 + d0 * s and p1 + d1 * u (XZ plane, stored as x/z of Vector3).
bool intersect_lines_xz(const Vector3 &p_p0, const Vector3 &p_d0, const Vector3 &p_p1, const Vector3 &p_d1, Vector3 &r_hit) {
	real_t denom = p_d0.x * p_d1.z - p_d0.z * p_d1.x;
	if (Math::abs(denom) < real_t(1e-6)) {
		return false;
	}
	Vector3 diff = p_p1 - p_p0;
	real_t s = (diff.x * p_d1.z - diff.z * p_d1.x) / denom;
	r_hit = p_p0 + p_d0 * s;
	return true;
}

// Right of the travel direction seen from above (Y up, -Z forward).
Vector3 right_of(const Vector3 &p_dir) {
	return Vector3(-p_dir.z, 0, p_dir.x);
}

Vector<Vector2> remove_duplicate_points(const Vector<Vector2> &p_points, bool p_closed) {
	Vector<Vector2> r;
	for (const Vector2 &p : p_points) {
		if (r.is_empty() || !r[r.size() - 1].is_equal_approx(p)) {
			r.push_back(p);
		}
	}
	if (p_closed) {
		while (r.size() > 1 && r[0].is_equal_approx(r[r.size() - 1])) {
			r.remove_at(r.size() - 1);
		}
	}
	return r;
}

// Consecutive duplicates removed; a path that returns to its start keeps its last point.
Vector<Vector3> remove_duplicate_points_3d(const Vector<Vector3> &p_points) {
	Vector<Vector3> r;
	for (const Vector3 &p : p_points) {
		if (r.is_empty() || !r[r.size() - 1].is_equal_approx(p)) {
			r.push_back(p);
		}
	}
	return r;
}

// UV gradients of a triangle (zero when the UVs carry no mapping).
void triangle_uv_gradients(const Vector3 p_pos[3], const Vector2 p_uv[3], Vector3 &r_gu, Vector3 &r_gv) {
	r_gu = Vector3();
	r_gv = Vector3();
	Vector3 e0 = p_pos[1] - p_pos[0];
	Vector3 e1 = p_pos[2] - p_pos[0];
	Vector2 t0 = p_uv[1] - p_uv[0];
	Vector2 t1 = p_uv[2] - p_uv[0];
	real_t det = t0.x * t1.y - t1.x * t0.y;
	if (Math::abs(det) < real_t(1e-12)) {
		return;
	}
	Vector3 tu = (t1.y * e0 - t0.y * e1) / det;
	Vector3 tv = (-t1.x * e0 + t0.x * e1) / det;
	Vector3 tn = tu.cross(tv);
	if (tn.length_squared() < real_t(1e-20)) {
		return;
	}
	Basis m;
	m.set_columns(tu, tv, tn);
	Basis inv = m.inverse();
	r_gu = inv.rows[0];
	r_gv = inv.rows[1];
}

struct ImportCorner {
	int vertex = -1;
	Vector2 uv;
	Color color = Color(1, 1, 1, 1);
};

struct ImportTriangle {
	ImportCorner corners[3];
	int material = -1;
	Vector3 normal;
};

} // namespace

// ---------------------------------------------------------------------------
// Boxes

// Ported from s&box Block.cs BlockPrimitive.Build (Solid, all sides).
Ref<PolygonMesh> PolygonMesh::create_box(const AABB &p_bounds, const Ref<Material> &p_material) {
	AABB b = p_bounds.abs();
	PrimitiveBuilder builder;
	add_box(builder, b.position, b.get_end());
	return builder.finish(p_material);
}

// Ported from s&box Block.cs BlockPrimitive.Build (Hollow option) and Hammer's Make Hollow.
// With p_wall > 0 the result is two closed shells: the outer box facing out and an inner box
// p_wall smaller on every side facing in, so normals always point away from the solid walls.
// p_wall <= 0 gives a single inward-facing box (s&box Hollow).
Ref<PolygonMesh> PolygonMesh::create_hollow_box(const AABB &p_bounds, real_t p_wall, const Ref<Material> &p_material) {
	AABB b = p_bounds.abs();
	PrimitiveBuilder builder;
	real_t min_size = MIN(b.size.x, MIN(b.size.y, b.size.z));
	real_t wall = MIN(p_wall, min_size * real_t(0.49));
	if (wall <= CMP_EPSILON) {
		add_box(builder, b.position, b.get_end(), true);
		return builder.finish(p_material);
	}
	add_box(builder, b.position, b.get_end());
	builder.new_part();
	add_box(builder, b.position + Vector3(wall, wall, wall), b.get_end() - Vector3(wall, wall, wall), true);
	return builder.finish(p_material);
}

// A ramp: full-height back face at -Z, sloping down toward +Z.
Ref<PolygonMesh> PolygonMesh::create_wedge(const AABB &p_bounds, const Ref<Material> &p_material) {
	AABB b = p_bounds.abs();
	Vector3 lo = b.position;
	Vector3 hi = b.get_end();
	PrimitiveBuilder builder;
	Vector3 c0(lo.x, lo.y, lo.z), c1(hi.x, lo.y, lo.z), c2(hi.x, lo.y, hi.z), c3(lo.x, lo.y, hi.z);
	Vector3 t0(lo.x, hi.y, lo.z), t1(hi.x, hi.y, lo.z);
	builder.face(pts({ c0, c1, c2, c3 }), Vector3(0, -1, 0));
	builder.face(pts({ c0, c1, t1, t0 }), Vector3(0, 0, -1));
	builder.face(pts({ t0, t1, c2, c3 }), Vector3(0, b.size.z, b.size.y));
	builder.face(pts({ c0, c3, t0 }), Vector3(-1, 0, 0));
	builder.face(pts({ c1, c2, t1 }), Vector3(1, 0, 0));
	return builder.finish(p_material);
}

// ---------------------------------------------------------------------------
// Round primitives

// Clamps a segment, side, step or cut count to [p_min, MAX_PRIMITIVE_COUNT]; a larger request is
// reported as an error and capped, so a script cannot hang the editor with millions of faces.
static int _primitive_count(int p_value, int p_min, const char *p_name) {
	if (p_value > PolygonMesh::MAX_PRIMITIVE_COUNT) {
		ERR_PRINT(vformat("PolygonMesh primitive %s %d is above the maximum of %d; using %d.", p_name, p_value, PolygonMesh::MAX_PRIMITIVE_COUNT, PolygonMesh::MAX_PRIMITIVE_COUNT));
		return PolygonMesh::MAX_PRIMITIVE_COUNT;
	}
	return MAX(p_min, p_value);
}

// Ported from s&box Cylinder.cs CylinderPrimitive.Build. Without caps the tube is open.
Ref<PolygonMesh> PolygonMesh::create_cylinder(const AABB &p_bounds, int p_sides, bool p_caps, const Ref<Material> &p_material) {
	int sides = _primitive_count(p_sides, 3, "sides");
	PrimitiveBuilder builder;
	LocalVector<Vector3> ring;
	for (int i = 0; i < sides; i++) {
		real_t angle = i * (Math::TAU / sides);
		ring.push_back(Vector3(Math::sin(angle), 0, Math::cos(angle)));
	}
	const Vector3 up(0, 1, 0);
	if (p_caps) {
		LocalVector<Vector3> top, bottom;
		for (const Vector3 &p : ring) {
			top.push_back(p + up);
			bottom.push_back(p - up);
		}
		builder.face(top, up);
		builder.face(bottom, -up);
	}
	for (int i = 0; i < sides; i++) {
		const Vector3 &a = ring[i];
		const Vector3 &b = ring[(i + 1) % sides];
		builder.face(pts({ a + up, b + up, b - up, a - up }), a + b);
	}
	builder.fit_to(p_bounds.abs());
	return builder.finish(p_material);
}

// Ported from s&box Spike.cs SpikePrimitive.Build.
Ref<PolygonMesh> PolygonMesh::create_cone(const AABB &p_bounds, int p_sides, const Ref<Material> &p_material) {
	int sides = _primitive_count(p_sides, 3, "sides");
	PrimitiveBuilder builder;
	LocalVector<Vector3> ring;
	for (int i = 0; i < sides; i++) {
		real_t angle = i * (Math::TAU / sides);
		ring.push_back(Vector3(Math::sin(angle), -1, Math::cos(angle)));
	}
	const Vector3 interior(0, -0.5, 0);
	const Vector3 apex(0, 1, 0);
	builder.convex_face(ring, interior);
	for (int i = 0; i < sides; i++) {
		builder.convex_face(pts({ apex, ring[(i + 1) % sides], ring[i] }), interior);
	}
	builder.fit_to(p_bounds.abs());
	return builder.finish(p_material);
}

// Ported from s&box Sphere.cs SpherePrimitive.Build (slices at constant angular intervals;
// the first and last slices are triangle fans). s&box uses one count for both directions.
Ref<PolygonMesh> PolygonMesh::create_sphere(const AABB &p_bounds, int p_segments, int p_rings, const Ref<Material> &p_material) {
	int segments = _primitive_count(p_segments, 3, "segments");
	int rings = _primitive_count(p_rings, 2, "rings");
	PrimitiveBuilder builder;
	auto point = [&](int p_segment, int p_ring) {
		if (p_ring == 0) {
			return Vector3(0, 1, 0);
		}
		if (p_ring == rings) {
			return Vector3(0, -1, 0);
		}
		real_t latitude = p_ring * (Math::PI / rings);
		real_t longitude = (p_segment % segments) * (Math::TAU / segments);
		real_t r = Math::sin(latitude);
		return Vector3(Math::sin(longitude) * r, Math::cos(latitude), Math::cos(longitude) * r);
	};
	for (int ring = 0; ring < rings; ring++) {
		for (int i = 0; i < segments; i++) {
			builder.convex_face(pts({ point(i, ring), point(i + 1, ring), point(i + 1, ring + 1), point(i, ring + 1) }), Vector3());
		}
	}
	builder.fit_to(p_bounds.abs());
	return builder.finish(p_material);
}

// A ring around Y: p_segments around the ring, p_sides around the tube, the tube radius being
// p_tube_ratio of the outer radius. Mapped onto p_bounds like the other round primitives.
Ref<PolygonMesh> PolygonMesh::create_torus(const AABB &p_bounds, int p_segments, int p_sides, real_t p_tube_ratio, const Ref<Material> &p_material) {
	int segments = _primitive_count(p_segments, 3, "segments");
	int sides = _primitive_count(p_sides, 3, "sides");
	real_t tube = CLAMP(p_tube_ratio, real_t(0.01), real_t(0.49));
	real_t major = 1 - tube;
	PrimitiveBuilder builder;
	auto point = [&](int p_segment, int p_side) {
		real_t phi = (p_segment % segments) * (Math::TAU / segments);
		real_t psi = (p_side % sides) * (Math::TAU / sides);
		real_t r = major + tube * Math::cos(psi);
		return Vector3(Math::sin(phi) * r, tube * Math::sin(psi), Math::cos(phi) * r);
	};
	for (int i = 0; i < segments; i++) {
		real_t phi = (i + 0.5) * (Math::TAU / segments);
		Vector3 tube_center(Math::sin(phi) * major, 0, Math::cos(phi) * major);
		for (int j = 0; j < sides; j++) {
			builder.convex_face(pts({ point(i, j), point(i + 1, j), point(i + 1, j + 1), point(i, j + 1) }), tube_center);
		}
	}
	builder.fit_to(p_bounds.abs());
	return builder.finish(p_material);
}

// ---------------------------------------------------------------------------
// Architectural primitives

// Ported from s&box Stairs.cs StairsPrimitive.Build. The stairs ascend toward -Z (away from the
// default camera, like s&box's AlignToCamera default) across the full X width. s&box leaves the
// underside open and its side faces form T-junctions; here a solid staircase is one closed mesh
// with a single stepped polygon on each side. p_solid = false builds one closed block per step
// (floating steps), as separate parts.
Ref<PolygonMesh> PolygonMesh::create_stairs(const AABB &p_bounds, int p_steps, bool p_solid, const Ref<Material> &p_material) {
	AABB b = p_bounds.abs();
	Vector3 lo = b.position;
	Vector3 hi = b.get_end();
	int steps = _primitive_count(p_steps, 1, "steps");
	PrimitiveBuilder builder;
	auto depth_at = [&](int p_i) {
		return p_i >= steps ? lo.z : hi.z - b.size.z * p_i / steps;
	};
	auto height_at = [&](int p_i) {
		return p_i >= steps ? hi.y : lo.y + b.size.y * p_i / steps;
	};

	if (!p_solid) {
		for (int i = 0; i < steps; i++) {
			builder.new_part();
			add_box(builder, Vector3(lo.x, height_at(i), depth_at(i + 1)), Vector3(hi.x, height_at(i + 1), depth_at(i)));
		}
		return builder.finish(p_material);
	}

	// Side profile in (z, y): front bottom, then riser/tread pairs, then back top and back bottom.
	LocalVector<Vector2> profile;
	profile.push_back(Vector2(hi.z, lo.y));
	for (int i = 0; i < steps; i++) {
		profile.push_back(Vector2(depth_at(i), height_at(i + 1)));
		profile.push_back(Vector2(depth_at(i + 1), height_at(i + 1)));
	}
	profile.push_back(Vector2(lo.z, lo.y));
	int count = profile.size();

	LocalVector<Vector3> left, right;
	for (const Vector2 &p : profile) {
		left.push_back(Vector3(lo.x, p.y, p.x));
		right.push_back(Vector3(hi.x, p.y, p.x));
	}
	builder.face(left, Vector3(-1, 0, 0));
	builder.face(right, Vector3(1, 0, 0));
	for (int j = 0; j < count; j++) {
		int k = (j + 1) % count;
		Vector3 outward;
		if (j == count - 1) {
			outward = Vector3(0, -1, 0); // Bottom.
		} else if (j == count - 2) {
			outward = Vector3(0, 0, -1); // Back.
		} else if (j % 2 == 0) {
			outward = Vector3(0, 0, 1); // Riser.
		} else {
			outward = Vector3(0, 1, 0); // Tread.
		}
		builder.face(pts({ left[j], left[k], right[k], right[j] }), outward);
	}
	return builder.finish(p_material);
}

// An arch in the XY plane spanning X, rising in Y, with the bounds' Z depth. The outer edge is
// an elliptical arc of p_arc_degrees centered on +Y, fitted to the bounds; the inner edge is
// p_thickness inside it (exact at 180 and 360 degrees; other arcs are rescaled slightly so the
// inner ends stay inside the bounds). 360 degrees makes a closed ring without end caps.
Ref<PolygonMesh> PolygonMesh::create_arch(const AABB &p_bounds, int p_segments, real_t p_thickness, real_t p_arc_degrees, const Ref<Material> &p_material) {
	AABB b = p_bounds.abs();
	Vector3 lo = b.position;
	Vector3 hi = b.get_end();
	real_t arc = CLAMP(p_arc_degrees, real_t(1), real_t(360));
	bool full = arc >= real_t(359.999);
	int segments = _primitive_count(p_segments, full ? 3 : 2, "segments");
	real_t arc_rad = Math::deg_to_rad(arc);
	real_t start = Math::PI * 0.5 + arc_rad * 0.5;

	int count = full ? segments : segments + 1;
	LocalVector<Vector2> unit;
	Vector2 mn, mx;
	for (int k = 0; k < count; k++) {
		real_t angle = start - arc_rad * k / segments;
		Vector2 p(Math::cos(angle), Math::sin(angle));
		unit.push_back(p);
		mn = k == 0 ? p : mn.min(p);
		mx = k == 0 ? p : mx.max(p);
	}
	Vector2 range = (mx - mn).max(Vector2(CMP_EPSILON, CMP_EPSILON));
	Vector2 radius(b.size.x / range.x, b.size.y / range.y);
	Vector2 center(lo.x - mn.x * radius.x, lo.y - mn.y * radius.y);
	real_t thickness = CLAMP(p_thickness, real_t(0.001), MIN(radius.x, radius.y) * real_t(0.999));
	Vector2 inner_radius = radius - Vector2(thickness, thickness);

	LocalVector<Vector2> outer, inner;
	for (int k = 0; k < count; k++) {
		outer.push_back(center + unit[k] * radius);
		inner.push_back(center + unit[k] * inner_radius);
	}
	auto at = [](const Vector2 &p_p, real_t p_z) {
		return Vector3(p_p.x, p_p.y, p_z);
	};

	PrimitiveBuilder builder;
	for (int k = 0; k < segments; k++) {
		int n = (k + 1) % count;
		Vector3 block_center = (at(outer[k], lo.z) + at(outer[n], lo.z) + at(inner[k], lo.z) + at(inner[n], lo.z) +
									   at(outer[k], hi.z) + at(outer[n], hi.z) + at(inner[k], hi.z) + at(inner[n], hi.z)) /
				8;
		builder.face(pts({ at(outer[k], hi.z), at(outer[n], hi.z), at(inner[n], hi.z), at(inner[k], hi.z) }), Vector3(0, 0, 1));
		builder.face(pts({ at(outer[k], lo.z), at(outer[n], lo.z), at(inner[n], lo.z), at(inner[k], lo.z) }), Vector3(0, 0, -1));
		builder.convex_face(pts({ at(outer[k], hi.z), at(outer[n], hi.z), at(outer[n], lo.z), at(outer[k], lo.z) }), block_center);
		builder.convex_face(pts({ at(inner[k], hi.z), at(inner[n], hi.z), at(inner[n], lo.z), at(inner[k], lo.z) }), block_center);
		if (!full && k == 0) {
			builder.convex_face(pts({ at(outer[k], hi.z), at(inner[k], hi.z), at(inner[k], lo.z), at(outer[k], lo.z) }), block_center);
		}
		if (!full && k == segments - 1) {
			builder.convex_face(pts({ at(outer[n], hi.z), at(inner[n], hi.z), at(inner[n], lo.z), at(outer[n], lo.z) }), block_center);
		}
	}
	// Under 180 degrees the inner ends hang below the outer ones; map everything onto the bounds.
	builder.fit_to(b);
	return builder.finish(p_material);
}

// Ported from s&box Doorway.cs DoorwayPrimitive.Build (all outer sides). The wall runs along X
// with its faces toward +Z and -Z; the opening is centered on X and starts at the floor.
// p_arched rounds the top of the opening with a half ellipse as tall as half the door width
// (s&box ArchHeight, clamped to the opening).
Ref<PolygonMesh> PolygonMesh::create_doorway(const AABB &p_bounds, const Vector2 &p_door_size, bool p_arched, int p_arch_segments, const Ref<Material> &p_material) {
	const real_t minimum_section = 0.01;
	AABB b = p_bounds.abs();
	PrimitiveBuilder builder;
	if (b.size.x <= minimum_section * 3 || b.size.y <= minimum_section * 2 || b.size.z <= minimum_section) {
		return create_box(p_bounds, p_material);
	}
	real_t x0 = b.position.x, x1 = b.get_end().x;
	real_t y0 = b.position.y, y1 = b.get_end().y;
	real_t z0 = b.position.z, z1 = b.get_end().z;

	real_t opening_width = CLAMP(p_door_size.x, minimum_section, b.size.x - minimum_section * 2);
	real_t opening_height = CLAMP(p_door_size.y, minimum_section, b.size.y - minimum_section);
	real_t center_x = (x0 + x1) * 0.5;
	real_t half_width = opening_width * 0.5;
	real_t door_left = center_x - half_width;
	real_t door_right = center_x + half_width;
	real_t door_top = y0 + opening_height;

	real_t arch_height = p_arched ? CLAMP(half_width, real_t(0), MAX(real_t(0), opening_height - minimum_section)) : 0;
	bool has_arch = arch_height > 0;
	int arch_segments = has_arch ? CLAMP(p_arch_segments, 2, 64) : 1;
	real_t spring = door_top - arch_height;

	LocalVector<Vector2> arch;
	for (int i = 0; i <= arch_segments; i++) {
		real_t angle = Math::PI * (real_t(i) / arch_segments);
		arch.push_back(Vector2(center_x - half_width * Math::cos(angle), spring + Math::sin(angle) * arch_height));
	}
	arch[0] = Vector2(door_left, spring);
	arch[arch_segments] = Vector2(door_right, spring);
	int crown = arch_segments / 2;

	auto xy = [](real_t p_x, real_t p_y, real_t p_z) {
		return Vector3(p_x, p_y, p_z);
	};

	// Wall faces, front (+Z) and back (-Z).
	for (int side = 0; side < 2; side++) {
		real_t z = side == 0 ? z1 : z0;
		Vector3 out(0, 0, side == 0 ? 1 : -1);
		builder.face(pts({ xy(x0, y0, z), xy(door_left, y0, z), xy(door_left, spring, z), xy(x0, spring, z) }), out);
		builder.face(pts({ xy(x0, spring, z), xy(door_left, spring, z), xy(door_left, y1, z), xy(x0, y1, z) }), out);
		if (has_arch) {
			// The spandrels fan out from the top corners of the opening and meet at the crown.
			for (int i = 0; i < crown; i++) {
				builder.face(pts({ xy(door_left, y1, z), xy(arch[i].x, arch[i].y, z), xy(arch[i + 1].x, arch[i + 1].y, z) }), out);
			}
			for (int i = crown; i < arch_segments; i++) {
				builder.face(pts({ xy(door_right, y1, z), xy(arch[i].x, arch[i].y, z), xy(arch[i + 1].x, arch[i + 1].y, z) }), out);
			}
			builder.face(pts({ xy(door_left, y1, z), xy(arch[crown].x, arch[crown].y, z), xy(door_right, y1, z) }), out);
		} else {
			builder.face(pts({ xy(door_left, spring, z), xy(door_right, spring, z), xy(door_right, y1, z), xy(door_left, y1, z) }), out);
		}
		builder.face(pts({ xy(door_right, y0, z), xy(x1, y0, z), xy(x1, spring, z), xy(door_right, spring, z) }), out);
		builder.face(pts({ xy(door_right, spring, z), xy(x1, spring, z), xy(x1, y1, z), xy(door_right, y1, z) }), out);
	}

	// Outer ends, split at the spring line to match the wall faces.
	for (int side = 0; side < 2; side++) {
		real_t x = side == 0 ? x0 : x1;
		Vector3 out(side == 0 ? -1 : 1, 0, 0);
		builder.face(pts({ xy(x, y0, z0), xy(x, y0, z1), xy(x, spring, z1), xy(x, spring, z0) }), out);
		builder.face(pts({ xy(x, spring, z0), xy(x, spring, z1), xy(x, y1, z1), xy(x, y1, z0) }), out);
	}

	// Top of the wall and the bottoms of the two legs.
	const Vector3 up(0, 1, 0);
	builder.face(pts({ xy(x0, y1, z0), xy(door_left, y1, z0), xy(door_left, y1, z1), xy(x0, y1, z1) }), up);
	builder.face(pts({ xy(door_left, y1, z0), xy(door_right, y1, z0), xy(door_right, y1, z1), xy(door_left, y1, z1) }), up);
	builder.face(pts({ xy(door_right, y1, z0), xy(x1, y1, z0), xy(x1, y1, z1), xy(door_right, y1, z1) }), up);
	builder.face(pts({ xy(x0, y0, z0), xy(door_left, y0, z0), xy(door_left, y0, z1), xy(x0, y0, z1) }), -up);
	builder.face(pts({ xy(door_right, y0, z0), xy(x1, y0, z0), xy(x1, y0, z1), xy(door_right, y0, z1) }), -up);

	// Jambs, facing into the opening.
	builder.face(pts({ xy(door_left, y0, z0), xy(door_left, y0, z1), xy(door_left, spring, z1), xy(door_left, spring, z0) }), Vector3(1, 0, 0));
	builder.face(pts({ xy(door_right, y0, z0), xy(door_right, y0, z1), xy(door_right, spring, z1), xy(door_right, spring, z0) }), Vector3(-1, 0, 0));

	// Underside of the lintel or arch, sweeping through the opening.
	for (int i = 0; i < arch_segments; i++) {
		Vector2 mid = (arch[i] + arch[i + 1]) * 0.5;
		Vector3 out(center_x - mid.x, spring - mid.y, 0);
		if (out.length_squared() < CMP_EPSILON2) {
			out = -up;
		}
		builder.face(pts({ xy(arch[i].x, arch[i].y, z1), xy(arch[i + 1].x, arch[i + 1].y, z1), xy(arch[i + 1].x, arch[i + 1].y, z0), xy(arch[i].x, arch[i].y, z0) }), out);
	}
	return builder.finish(p_material);
}

// Ported from s&box Quad.cs QuadPrimitive.Build (XZ plane), with an optional grid of cuts.
// The plane faces +Y at the vertical center of the bounds; it is open (single sided).
Ref<PolygonMesh> PolygonMesh::create_plane(const AABB &p_bounds, int p_cuts_x, int p_cuts_z, const Ref<Material> &p_material) {
	AABB b = p_bounds.abs();
	int nx = _primitive_count(p_cuts_x, 0, "cuts_x") + 1;
	int nz = _primitive_count(p_cuts_z, 0, "cuts_z") + 1;
	real_t y = b.position.y + b.size.y * 0.5;
	PrimitiveBuilder builder;
	auto at = [&](int p_i, int p_j) {
		real_t x = p_i >= nx ? b.get_end().x : b.position.x + b.size.x * p_i / nx;
		real_t z = p_j >= nz ? b.get_end().z : b.position.z + b.size.z * p_j / nz;
		return Vector3(x, y, z);
	};
	for (int j = 0; j < nz; j++) {
		for (int i = 0; i < nx; i++) {
			builder.face(pts({ at(i, j), at(i + 1, j), at(i + 1, j + 1), at(i, j + 1) }), Vector3(0, 1, 0));
		}
	}
	return builder.finish(p_material);
}

// ---------------------------------------------------------------------------
// Drawn shapes

// Ported from s&box PolygonEditor.cs PolygonEditor.Build. The outline may wind either way.
// A zero height gives a single upward face.
Ref<PolygonMesh> PolygonMesh::create_from_outline(const Vector<Vector2> &p_outline, real_t p_height, const Ref<Material> &p_material) {
	PrimitiveBuilder builder;
	Vector<Vector2> outline = remove_duplicate_points(p_outline, true);
	ERR_FAIL_COND_V_MSG(outline.size() < 3, builder.mesh, "PolygonMesh outline needs at least 3 distinct points.");
	int count = outline.size();
	real_t signed_area = 0;
	for (int i = 0; i < count; i++) {
		const Vector2 &a = outline[i];
		const Vector2 &b = outline[(i + 1) % count];
		signed_area += a.x * b.y - a.y * b.x;
	}
	ERR_FAIL_COND_V_MSG(Math::is_zero_approx(signed_area), builder.mesh, "PolygonMesh outline has no area.");

	LocalVector<Vector3> base;
	for (const Vector2 &p : outline) {
		base.push_back(Vector3(p.x, 0, p.y));
	}
	if (Math::is_zero_approx(p_height)) {
		builder.face(base, Vector3(0, 1, 0));
		return builder.finish(p_material);
	}

	real_t y0 = MIN(real_t(0), p_height);
	real_t y1 = MAX(real_t(0), p_height);
	LocalVector<Vector3> bottom, top;
	for (const Vector3 &p : base) {
		bottom.push_back(Vector3(p.x, y0, p.z));
		top.push_back(Vector3(p.x, y1, p.z));
	}
	builder.face(bottom, Vector3(0, -1, 0));
	builder.face(top, Vector3(0, 1, 0));
	for (int i = 0; i < count; i++) {
		int n = (i + 1) % count;
		Vector3 d = base[n] - base[i];
		// With a positive (x, z) signed area the interior lies on the side (-dz, dx).
		Vector3 out = signed_area > 0 ? Vector3(d.z, 0, -d.x) : Vector3(-d.z, 0, d.x);
		builder.face(pts({ bottom[i], bottom[n], top[n], top[i] }), out);
	}
	return builder.finish(p_material);
}

// Ported from s&box WallEditor.cs WallEditor.Build (thick walls, top and bottom). p_offset shifts
// the wall off the line like s&box's Inside and Outside alignments (half the thickness either way). Corners are mitred (clamped to three times the thickness, as in s&box) and open
// ends are capped. Crossing segments are not split into junctions.
Ref<PolygonMesh> PolygonMesh::create_walls(const Vector<Vector2> &p_points, real_t p_height, real_t p_thickness, bool p_closed, const Ref<Material> &p_material, real_t p_offset) {
	PrimitiveBuilder builder;
	Vector<Vector2> points = remove_duplicate_points(p_points, p_closed);
	bool closed = p_closed && points.size() >= 3;
	ERR_FAIL_COND_V_MSG(points.size() < 2, builder.mesh, "PolygonMesh walls need at least 2 distinct points.");
	ERR_FAIL_COND_V_MSG(Math::is_zero_approx(p_height), builder.mesh, "PolygonMesh walls need a height.");
	real_t thickness = MAX(real_t(0.001), Math::abs(p_thickness));
	real_t half = thickness * 0.5;
	real_t y0 = MIN(real_t(0), p_height);
	real_t y1 = MAX(real_t(0), p_height);
	int count = points.size();
	int segment_count = closed ? count : count - 1;

	LocalVector<Vector3> nodes, dirs;
	for (const Vector2 &p : points) {
		nodes.push_back(Vector3(p.x, 0, p.y));
	}
	for (int s = 0; s < segment_count; s++) {
		dirs.push_back((nodes[(s + 1) % count] - nodes[s]).normalized());
	}

	// Corners on the right and left of the path at every node.
	LocalVector<Vector3> right, left;
	for (int i = 0; i < count; i++) {
		bool has_in = closed || i > 0;
		bool has_out = closed || i < count - 1;
		Vector3 d_in = has_in ? dirs[(i + segment_count - 1) % segment_count] : dirs[0];
		Vector3 d_out = has_out ? dirs[i % segment_count] : d_in;
		if (!has_in) {
			d_in = d_out;
		}
		Vector3 corners[2];
		for (int side = 0; side < 2; side++) {
			real_t offset = (side == 0 ? half : -half) + p_offset;
			Vector3 a = nodes[i] + right_of(d_in) * offset;
			Vector3 b = nodes[i] + right_of(d_out) * offset;
			Vector3 hit;
			if (!intersect_lines_xz(a, d_in, b, d_out, hit)) {
				hit = b;
			}
			real_t max_distance = thickness * 3 + Math::abs(p_offset) * 3;
			if (hit.distance_to(nodes[i]) > max_distance) {
				hit = nodes[i] + (hit - nodes[i]).normalized() * max_distance;
			}
			corners[side] = hit;
		}
		right.push_back(corners[0]);
		left.push_back(corners[1]);
	}

	const Vector3 lift0(0, y0, 0), lift1(0, y1, 0);
	for (int s = 0; s < segment_count; s++) {
		int a = s;
		int b = (s + 1) % count;
		Vector3 r = right_of(dirs[s]);
		builder.face(pts({ right[a] + lift0, right[b] + lift0, right[b] + lift1, right[a] + lift1 }), r);
		builder.face(pts({ left[a] + lift0, left[b] + lift0, left[b] + lift1, left[a] + lift1 }), -r);
		builder.face(pts({ right[a] + lift1, right[b] + lift1, left[b] + lift1, left[a] + lift1 }), Vector3(0, 1, 0));
		builder.face(pts({ right[a] + lift0, right[b] + lift0, left[b] + lift0, left[a] + lift0 }), Vector3(0, -1, 0));
	}
	if (!closed) {
		builder.face(pts({ left[0] + lift0, right[0] + lift0, right[0] + lift1, left[0] + lift1 }), -dirs[0]);
		int e = count - 1;
		builder.face(pts({ left[e] + lift0, right[e] + lift0, right[e] + lift1, left[e] + lift1 }), dirs[segment_count - 1]);
	}
	return builder.finish(p_material);
}

// ---------------------------------------------------------------------------
// Import

// Welds positions (0.01 mm), keeps per-corner UVs, colors and surface materials, and with
// p_merge_coplanar grows polygons from adjacent coplanar triangles of the same material whose
// UVs continue affinely across the shared edge. A triangle joins a polygon only across one
// boundary edge with a new vertex, or by filling a notch of two consecutive boundary edges,
// so every result stays a simple polygon. Boundary vertices left collinear and used by no other
// face are dropped, then unused vertices are removed.
Ref<PolygonMesh> PolygonMesh::create_from_mesh(const Ref<Mesh> &p_mesh, bool p_merge_coplanar) {
	Ref<PolygonMesh> result;
	result.instantiate();
	ERR_FAIL_COND_V(p_mesh.is_null(), result);

	HashMap<WeldKey, int> welded;
	LocalVector<ImportTriangle> triangles;
	for (int s = 0; s < p_mesh->get_surface_count(); s++) {
		if (p_mesh->surface_get_primitive_type(s) != Mesh::PRIMITIVE_TRIANGLES) {
			continue;
		}
		Array arrays = p_mesh->surface_get_arrays(s);
		if (arrays.size() != Mesh::ARRAY_MAX) {
			continue;
		}
		PackedVector3Array positions = arrays[Mesh::ARRAY_VERTEX];
		PackedVector2Array uvs = arrays[Mesh::ARRAY_TEX_UV];
		PackedColorArray colors = arrays[Mesh::ARRAY_COLOR];
		PackedInt32Array indices = arrays[Mesh::ARRAY_INDEX];
		if (indices.is_empty()) {
			for (int i = 0; i < positions.size(); i++) {
				indices.push_back(i);
			}
		}
		int material = result->find_or_add_material(p_mesh->surface_get_material(s));
		for (int i = 0; i + 2 < indices.size(); i += 3) {
			ImportTriangle t;
			t.material = material;
			bool ok = true;
			for (int j = 0; j < 3; j++) {
				int v = indices[i + j];
				if (v < 0 || v >= positions.size()) {
					ok = false;
					break;
				}
				const Vector3 &p = positions[v];
				WeldKey key(p, 100000);
				int *existing = welded.getptr(key);
				if (existing) {
					t.corners[j].vertex = *existing;
				} else {
					result->vertices.push_back(p);
					t.corners[j].vertex = result->vertices.size() - 1;
					welded[key] = t.corners[j].vertex;
				}
				t.corners[j].uv = uvs.size() == positions.size() ? uvs[v] : Vector2();
				t.corners[j].color = colors.size() == positions.size() ? colors[v] : Color(1, 1, 1, 1);
			}
			if (!ok || t.corners[0].vertex == t.corners[1].vertex || t.corners[1].vertex == t.corners[2].vertex || t.corners[0].vertex == t.corners[2].vertex) {
				continue;
			}
			const Vector3 &a = result->vertices[t.corners[0].vertex];
			const Vector3 &b = result->vertices[t.corners[1].vertex];
			const Vector3 &c = result->vertices[t.corners[2].vertex];
			Vector3 n = b.cross(a) + c.cross(b) + a.cross(c);
			if (n.length_squared() < CMP_EPSILON2 * CMP_EPSILON2) {
				continue;
			}
			t.normal = n.normalized();
			triangles.push_back(t);
		}
	}

	// Directed edge -> triangles using it.
	HashMap<uint64_t, LocalVector<int>> directed;
	auto directed_key = [](int p_a, int p_b) {
		return (uint64_t(uint32_t(p_a)) << 32) | uint32_t(p_b);
	};
	for (uint32_t t = 0; t < triangles.size(); t++) {
		for (int j = 0; j < 3; j++) {
			directed[directed_key(triangles[t].corners[j].vertex, triangles[t].corners[(j + 1) % 3].vertex)].push_back(t);
		}
	}

	LocalVector<bool> used;
	used.resize(triangles.size());
	for (uint32_t t = 0; t < triangles.size(); t++) {
		used[t] = false;
	}
	const real_t uv_tolerance = 0.0001;
	const real_t plane_tolerance = 0.0001;
	auto same_corner = [&](const ImportCorner &p_a, const ImportCorner &p_b) {
		return p_a.uv.distance_to(p_b.uv) <= uv_tolerance && p_a.color.is_equal_approx(p_b.color);
	};

	for (uint32_t seed = 0; seed < triangles.size(); seed++) {
		if (used[seed]) {
			continue;
		}
		used[seed] = true;
		const ImportTriangle &st = triangles[seed];
		LocalVector<ImportCorner> loop;
		for (int j = 0; j < 3; j++) {
			loop.push_back(st.corners[j]);
		}
		Vector3 normal = st.normal;
		Vector3 origin = result->vertices[st.corners[0].vertex];
		Vector3 tri_pos[3] = { origin, result->vertices[st.corners[1].vertex], result->vertices[st.corners[2].vertex] };
		Vector2 tri_uv[3] = { st.corners[0].uv, st.corners[1].uv, st.corners[2].uv };
		Vector3 grad_u, grad_v;
		triangle_uv_gradients(tri_pos, tri_uv, grad_u, grad_v);

		bool grew = p_merge_coplanar;
		while (grew) {
			grew = false;
			for (uint32_t j = 0; j < loop.size() && !grew; j++) {
				const ImportCorner u = loop[j];
				const ImportCorner v = loop[(j + 1) % loop.size()];
				LocalVector<int> *candidates = directed.getptr(directed_key(v.vertex, u.vertex));
				if (!candidates) {
					continue;
				}
				for (int c : *candidates) {
					if (used[c]) {
						continue;
					}
					const ImportTriangle &ct = triangles[c];
					if (ct.material != st.material || ct.normal.dot(normal) < real_t(1 - 1e-5)) {
						continue;
					}
					// Corners of the candidate: the shared edge runs v -> u, w is the third corner.
					int cv = -1;
					for (int k = 0; k < 3; k++) {
						if (ct.corners[k].vertex == v.vertex) {
							cv = k;
						}
					}
					if (cv < 0 || ct.corners[(cv + 1) % 3].vertex != u.vertex) {
						continue;
					}
					const ImportCorner &cu = ct.corners[(cv + 1) % 3];
					const ImportCorner &cw = ct.corners[(cv + 2) % 3];
					if (!same_corner(cu, u) || !same_corner(ct.corners[cv], v)) {
						continue;
					}
					Vector3 wp = result->vertices[cw.vertex];
					if (Math::abs(normal.dot(wp - origin)) > plane_tolerance) {
						continue;
					}
					Vector2 predicted = tri_uv[0] + Vector2(grad_u.dot(wp - origin), grad_v.dot(wp - origin));
					if (predicted.distance_to(cw.uv) > uv_tolerance) {
						continue;
					}
					int size = loop.size();
					int at = -1;
					for (int k = 0; k < size; k++) {
						if (loop[k].vertex == cw.vertex) {
							at = k;
						}
					}
					int next = (j + 2) % size;
					int prev = (j + size - 1) % size;
					if (at < 0) {
						loop.insert(j + 1, cw);
					} else if (size > 3 && at == next && same_corner(loop[next], cw)) {
						loop.remove_at((j + 1) % size); // Fill the notch at v.
					} else if (size > 3 && at == prev && same_corner(loop[prev], cw)) {
						loop.remove_at(j); // Fill the notch at u.
					} else {
						continue;
					}
					used[c] = true;
					grew = true;
					break;
				}
			}
		}

		Face f;
		f.material = st.material;
		for (const ImportCorner &k : loop) {
			Corner corner;
			corner.vertex = k.vertex;
			corner.uv = k.uv;
			corner.color = k.color;
			f.corners.push_back(corner);
		}
		result->faces.push_back(f);
	}
	result->changed();

	if (p_merge_coplanar) {
		// Drop straight-through boundary vertices that no other face uses.
		for (uint32_t fi = 0; fi < result->faces.size(); fi++) {
			LocalVector<Corner> &cs = result->faces[fi].corners;
			for (uint32_t i = 0; i < cs.size() && cs.size() > 3;) {
				const Vector3 &prev = result->vertices[cs[(i + cs.size() - 1) % cs.size()].vertex];
				const Vector3 &cur = result->vertices[cs[i].vertex];
				const Vector3 &next = result->vertices[cs[(i + 1) % cs.size()].vertex];
				Vector3 d0 = cur - prev;
				Vector3 d1 = next - cur;
				bool straight = d0.cross(d1).length() <= real_t(1e-6) * MAX(real_t(1), d0.length() * d1.length()) && d0.dot(d1) > 0;
				if (straight && result->get_vertex_faces(cs[i].vertex).size() == 1) {
					cs.remove_at(i);
				} else {
					i++;
				}
			}
		}
		result->changed();
	}
	result->remove_unused_vertices();
	result->changed();
	return result;
}

// Reads the "_iron_mapping" meta written by the earlier mapping tools
// (editor/scene/3d/scene_mapping_geometry.cpp SceneMappingGeometry::to_mesh):
// {version: 1, vertices: PackedVector3Array, colors: PackedColorArray (per vertex),
//  faces: Array of {vertices: PackedInt32Array, uv: PackedVector2Array, material: Material}}.
// Its faces already use clockwise front-face winding. Without usable meta the triangles are
// imported with create_from_mesh.
bool PolygonMesh::has_legacy_mapping_meta(const Ref<Mesh> &p_mesh) {
	return p_mesh.is_valid() && p_mesh->has_meta("_iron_mapping");
}

Dictionary PolygonMesh::get_legacy_mapping_meta(const Ref<Mesh> &p_mesh) {
	ERR_FAIL_COND_V(p_mesh.is_null(), Dictionary());
	return p_mesh->get_meta("_iron_mapping", Dictionary());
}

Ref<PolygonMesh> PolygonMesh::create_from_legacy_mapping_mesh(const Ref<Mesh> &p_mesh) {
	Ref<PolygonMesh> result;
	result.instantiate();
	ERR_FAIL_COND_V(p_mesh.is_null(), result);
	if (!has_legacy_mapping_meta(p_mesh)) {
		return create_from_mesh(p_mesh, true);
	}
	Dictionary data = get_legacy_mapping_meta(p_mesh);
	if (int(data.get("version", 0)) != 1) {
		return create_from_mesh(p_mesh, true);
	}
	PackedVector3Array vs = data.get("vertices", PackedVector3Array());
	PackedColorArray colors = data.get("colors", PackedColorArray());
	Array fs = data.get("faces", Array());
	if (vs.is_empty() || fs.is_empty()) {
		return create_from_mesh(p_mesh, true);
	}
	for (int i = 0; i < vs.size(); i++) {
		if (!vs[i].is_finite()) {
			return create_from_mesh(p_mesh, true);
		}
		result->vertices.push_back(vs[i]);
	}
	Vector<int> needs_uvs;
	for (int i = 0; i < fs.size(); i++) {
		Dictionary fd = fs[i];
		PackedInt32Array ids = fd.get("vertices", PackedInt32Array());
		PackedVector2Array uv = fd.get("uv", PackedVector2Array());
		Ref<Material> material = fd.get("material", Variant());
		if (ids.size() < 3) {
			return create_from_mesh(p_mesh, true);
		}
		Face f;
		f.material = result->find_or_add_material(material);
		for (int j = 0; j < ids.size(); j++) {
			int v = ids[j];
			if (v < 0 || v >= vs.size()) {
				return create_from_mesh(p_mesh, true);
			}
			Corner k;
			k.vertex = v;
			k.uv = uv.size() == ids.size() ? uv[j] : Vector2();
			k.color = colors.size() == vs.size() ? colors[v] : Color(1, 1, 1, 1);
			f.corners.push_back(k);
		}
		result->faces.push_back(f);
		if (uv.size() != ids.size()) {
			needs_uvs.push_back(result->faces.size() - 1);
		}
	}
	if (!needs_uvs.is_empty()) {
		result->texture_align_to_grid(needs_uvs);
	}
	result->changed();
	return result;
}

// ---------------------------------------------------------------------------
// Paths

// Ported from s&box CableEditor.cs BuildPathPoints (Catmull-Rom spans with a parabolic sag).
// Godot is Y up, so the sag pulls toward -Y.
Vector<Vector3> PolygonMesh::get_cable_path(const Vector<Vector3> &p_points, int p_detail, real_t p_slack) {
	int count = p_points.size();
	int detail = CLAMP(p_detail, 0, 16);
	if (count <= 1 || (detail <= 0 && Math::abs(p_slack) <= real_t(0.0001))) {
		return p_points;
	}
	int steps = MAX(Math::abs(p_slack) > real_t(0.0001) ? 2 : 1, detail + 1);
	Vector<Vector3> points;
	for (int i = 0; i < count - 1; i++) {
		const Vector3 &p0 = p_points[MAX(i - 1, 0)];
		const Vector3 &p1 = p_points[i];
		const Vector3 &p2 = p_points[i + 1];
		const Vector3 &p3 = p_points[MIN(i + 2, count - 1)];
		for (int s = 0; s < steps; s++) {
			real_t t = real_t(s) / steps;
			real_t t2 = t * t;
			real_t t3 = t2 * t;
			Vector3 p = 0.5 * ((2.0 * p1) + (p2 - p0) * t + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2 + (3.0 * p1 - p0 - 3.0 * p2 + p3) * t3);
			real_t sag = 4.0 * t * (1.0 - t);
			points.push_back(p + Vector3(0, -sag * p_slack, 0));
		}
	}
	points.push_back(p_points[count - 1]);
	return points;
}

// Ported from s&box CableEditor.cs CableEditor.Build. Rings are carried along the path by
// projecting the previous ring's normal (no twist), sides wrap the texture once around and repeat
// it along the path every DEFAULT_TEXTURE_SIZE texels, and the whole tube is smooth shaded.
Ref<PolygonMesh> PolygonMesh::create_cable(const Vector<Vector3> &p_points, real_t p_radius, int p_sides, int p_detail, real_t p_slack, bool p_cap_ends, const Ref<Material> &p_material) {
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	Vector<Vector3> raw = remove_duplicate_points_3d(p_points);
	ERR_FAIL_COND_V_MSG(raw.size() < 2, mesh, "PolygonMesh cable needs at least 2 distinct points.");
	Vector<Vector3> path = remove_duplicate_points_3d(get_cable_path(raw, p_detail, p_slack));
	int sides = CLAMP(p_sides, 3, 64);
	real_t radius = MAX(real_t(0.001), p_radius);
	int count = path.size();
	auto tangent_at = [&](int i) {
		if (i == 0) {
			return (path[1] - path[0]).normalized();
		}
		if (i == count - 1) {
			return (path[count - 1] - path[count - 2]).normalized();
		}
		Vector3 a = (path[i] - path[i - 1]).normalized();
		Vector3 b = (path[i + 1] - path[i]).normalized();
		Vector3 t = a + b;
		return t.length_squared() > real_t(0.0001) ? t.normalized() : b;
	};
	auto initial_normal = [](const Vector3 &p_tangent) {
		Vector3 up = Math::abs(p_tangent.dot(Vector3(0, 1, 0))) > 0.98 ? Vector3(1, 0, 0) : Vector3(0, 1, 0);
		return p_tangent.cross(up).normalized();
	};
	Vector3 normal = initial_normal(tangent_at(0));
	real_t repeat = DEFAULT_TEXTURE_SIZE * DEFAULT_TEXTURE_SCALE;
	LocalVector<real_t> along;
	real_t length = 0;
	for (int i = 0; i < count; i++) {
		if (i > 0) {
			length += path[i].distance_to(path[i - 1]);
		}
		along.push_back(length / repeat);
		Vector3 tangent = tangent_at(i);
		Vector3 projected = normal - tangent * normal.dot(tangent);
		normal = projected.length_squared() > real_t(0.0001) ? projected.normalized() : initial_normal(tangent);
		Vector3 bitangent = tangent.cross(normal).normalized();
		for (int j = 0; j < sides; j++) {
			real_t angle = Math::TAU * j / sides;
			mesh->vertices.push_back(path[i] + (normal * Math::cos(angle) + bitangent * Math::sin(angle)) * radius);
		}
	}
	for (int i = 0; i < count - 1; i++) {
		for (int j = 0; j < sides; j++) {
			int next = (j + 1) % sides;
			// Rings turn counter-clockwise around the tangent, so this order is clockwise seen from outside.
			Vector<int> ids = { i * sides + j, (i + 1) * sides + j, (i + 1) * sides + next, i * sides + next };
			real_t v0 = real_t(j) / sides;
			real_t v1 = real_t(j + 1) / sides;
			Vector<Vector2> uvs = { Vector2(along[i], v0), Vector2(along[i + 1], v0), Vector2(along[i + 1], v1), Vector2(along[i], v1) };
			mesh->add_face_with_uvs(ids, uvs);
		}
	}
	if (p_cap_ends) {
		Vector<int> start, end;
		for (int j = 0; j < sides; j++) {
			start.push_back(j);
			end.push_back((count - 1) * sides + (sides - 1 - j));
		}
		mesh->add_face(start);
		mesh->add_face(end);
	}
	// Guard the winding: the first side face must point away from the path.
	if (mesh->get_face_count() > 0 && mesh->get_face_normal(0).dot(mesh->get_face_center(0) - (path[0] + path[1]) * 0.5) < 0) {
		mesh->flip_all_faces();
	}
	if (p_material.is_valid()) {
		mesh->set_materials(Vector<Ref<Material>>({ p_material }));
		for (Face &f : mesh->faces) {
			f.material = 0;
		}
	}
	mesh->set_smoothing_angle(180);
	mesh->changed();
	return mesh;
}

// Ported from s&box PathExtrudeTool.cs TryBuildMesh: the first ring is the profile turned from its
// plane normal onto the first path direction around the first path point; each next ring is the
// previous one carried by double reflection (rotation minimizing, so the profile does not twist)
// and sheared onto the corner's bisector plane so the strip keeps its width. A path that ends on its
// first point reuses the first ring and welds the seam.
Ref<PolygonMesh> PolygonMesh::create_sweep(const Vector<Vector3> &p_profile, const Vector<Vector3> &p_path, bool p_profile_closed, const Ref<Material> &p_material) {
	Ref<PolygonMesh> mesh;
	mesh.instantiate();
	Vector<Vector3> profile = remove_duplicate_points_3d(p_profile);
	Vector<Vector3> path = remove_duplicate_points_3d(p_path);
	bool path_closed = path.size() > 3 && path[0].is_equal_approx(path[path.size() - 1]);
	ERR_FAIL_COND_V_MSG(profile.size() < 2, mesh, "PolygonMesh sweep needs a profile of at least 2 distinct points.");
	ERR_FAIL_COND_V_MSG(path.size() < 2, mesh, "PolygonMesh sweep needs a path of at least 2 distinct points.");
	bool profile_closed = p_profile_closed && profile.size() >= 3;
	int pc = path.size();
	int rc = profile.size();
	auto tangent = [&](int i) {
		if (i < pc - 1) {
			return (path[i + 1] - path[i]).normalized();
		}
		return path_closed ? (path[1] - path[0]).normalized() : (path[i] - path[i - 1]).normalized();
	};
	auto in_tangent = [&](int i) {
		if (i > 0) {
			return (path[i] - path[i - 1]).normalized();
		}
		return path_closed ? (path[0] - path[pc - 2]).normalized() : tangent(0);
	};
	auto reflect = [](const Vector3 &p_v, const Vector3 &p_axis) {
		return p_v - p_axis * (2.0 / p_axis.dot(p_axis) * p_axis.dot(p_v));
	};
	auto miter = [&](const Vector3 &p_point, int i) {
		Vector3 dir = tangent(i);
		Vector3 n = in_tangent(i) + dir;
		n = n.length_squared() < CMP_EPSILON2 ? dir : n.normalized();
		return p_point + dir * ((path[i] - p_point).dot(n) / dir.dot(n));
	};

	Vector3 center;
	for (const Vector3 &p : profile) {
		center += p;
	}
	center /= rc;
	Vector3 profile_normal;
	for (int k = 0; k < (profile_closed ? rc : rc - 1); k++) {
		Vector3 cross = (profile[k] - center).cross(profile[(k + 1) % rc] - center);
		profile_normal += cross.dot(profile_normal) < 0 ? -cross : cross;
	}
	Vector3 dir0 = tangent(0);
	LocalVector<Vector3> ring;
	if (profile_normal.length() < CMP_EPSILON) {
		for (const Vector3 &p : profile) {
			ring.push_back(p + dir0 * (path[0] - p).dot(dir0));
		}
	} else {
		profile_normal.normalize();
		if (profile_normal.dot(dir0) < 0) {
			profile_normal = -profile_normal;
		}
		Quaternion turn(profile_normal, dir0);
		for (const Vector3 &p : profile) {
			ring.push_back(path[0] + turn.xform(p - path[0]));
		}
	}
	LocalVector<LocalVector<int>> ids;
	for (int i = 0; i < pc; i++) {
		if (i > 0) {
			for (Vector3 &p : ring) {
				Vector3 segment = path[i] - path[i - 1];
				Vector3 r = reflect(p - path[i - 1], segment);
				Vector3 reflected_tangent = reflect(tangent(i - 1), segment);
				Vector3 correction = tangent(i) - reflected_tangent;
				if (correction.dot(correction) > real_t(1e-8)) {
					r = reflect(r, correction);
				}
				p = path[i] + r;
			}
		}
		LocalVector<int> row;
		if (path_closed && i == pc - 1) {
			row = ids[0];
		} else {
			for (const Vector3 &p : ring) {
				mesh->vertices.push_back(miter(p, i));
				row.push_back(mesh->vertices.size() - 1);
			}
		}
		ids.push_back(row);
	}
	int segments = profile_closed ? rc : rc - 1;
	Vector<int> all;
	for (int i = 1; i < pc; i++) {
		for (int k = 0; k < segments; k++) {
			int k1 = (k + 1) % rc;
			int f = mesh->add_face(Vector<int>({ ids[i - 1][k1], ids[i - 1][k], ids[i][k], ids[i][k1] }));
			if (f >= 0) {
				all.push_back(f);
			}
		}
	}
	if (p_material.is_valid()) {
		mesh->set_materials(Vector<Ref<Material>>({ p_material }));
		for (Face &f : mesh->faces) {
			f.material = 0;
		}
	}
	mesh->texture_align_to_grid(all);
	mesh->changed();
	return mesh;
}
