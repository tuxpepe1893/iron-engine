// PolygonMesh vertex and edge operations: merge, weld, connect, dissolve, bevel, extrude and
// snap vertices; split, connect, collapse, dissolve, bevel, bridge, extend, extrude, merge,
// fill, arch, cut along edges, loop cuts, bridging faces and snapping an edge onto another.
//
// Ported from s&box, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh.cs, PolygonMesh.Bevel.cs,
// PolygonMesh.EdgeSpan.cs, PolygonMesh.Connect.cs, HalfEdgeMesh/HalfEdgeMesh.cs and
// game/addons/tools/Code/Scene/Mesh/Tools/ (VertexTool.cs, VertexTool.UI.cs, EdgeTool.cs,
// EdgeTool.UI.cs, BevelTool.cs, BridgeTool.cs, EdgeArchTool.cs, EdgeCutTool*.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
// Synced with s&box 342a97b8 (misc/iron/dependencies.json, sbox-public-mesh).
//
// s&box edits a half-edge structure in place. Here faces are corner loops, so most operations
// rewrite the affected loops directly: merging vertices remaps corners and then cleans the
// loops (collapsed corners are dropped, loops that touch themselves are split and slivers are
// removed), which is what the half-edge collapse/merge primitives achieve topologically.
// Operations that orphan vertices compact the vertex array at the end; returned indices are
// remapped accordingly.

#include "core/math/basis.h"
#include "core/math/geometry_3d.h"
#include "core/math/vector3i.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"
#include "scene/resources/3d/polygon_mesh.h"

using PMCorner = PolygonMesh::Corner;
using PMFace = PolygonMesh::Face;

namespace {

constexpr real_t POSITION_EPSILON = 0.001;

uint64_t _dkey(int p_a, int p_b) {
	return (uint64_t(uint32_t(p_a)) << 32) | uint32_t(p_b);
}

uint64_t _pair_key(int p_a, int p_b) {
	return (uint64_t(uint32_t(p_a)) << 32) | uint32_t(p_b);
}

PMCorner _corner_lerp(const PMCorner &p_a, const PMCorner &p_b, real_t p_t) {
	PMCorner c = p_a;
	c.uv = p_a.uv.lerp(p_b.uv, p_t);
	c.color = p_a.color.lerp(p_b.color, p_t);
	c.blend = p_a.blend.lerp(p_b.blend, p_t);
	return c;
}

// Outward normal of a corner loop (Newell, negated for Godot's clockwise front faces).
Vector3 _loop_normal(const LocalVector<Vector3> &p_vertices, const LocalVector<PMCorner> &p_corners) {
	Vector3 n;
	for (uint32_t i = 0; i < p_corners.size(); i++) {
		const Vector3 &a = p_vertices[p_corners[i].vertex];
		const Vector3 &b = p_vertices[p_corners[(i + 1) % p_corners.size()].vertex];
		n += b.cross(a);
	}
	real_t len = n.length();
	return len > CMP_EPSILON2 ? n / len : Vector3();
}

// Least-squares affine fit of a face's texture coordinates over its plane. Planar texture
// projections are affine, so this reproduces them exactly and lets new points on (or in the
// plane of) the face continue the existing mapping.
struct FaceUVMap {
	bool valid = false;
	Vector3 origin;
	Vector3 axis_t;
	Vector3 axis_b;
	Vector3 coeff_u;
	Vector3 coeff_v;
	Vector2 fallback;

	Vector2 eval(const Vector3 &p_point) const {
		if (!valid) {
			return fallback;
		}
		Vector3 d = p_point - origin;
		Vector3 r(d.dot(axis_t), d.dot(axis_b), 1);
		return Vector2(coeff_u.dot(r), coeff_v.dot(r));
	}
};

FaceUVMap _face_uv_map(const LocalVector<Vector3> &p_vertices, const PMFace &p_face) {
	FaceUVMap m;
	const LocalVector<PMCorner> &cs = p_face.corners;
	if (cs.is_empty()) {
		return m;
	}
	for (const PMCorner &k : cs) {
		m.fallback += k.uv;
	}
	m.fallback /= cs.size();
	Vector3 n = _loop_normal(p_vertices, cs);
	if (n == Vector3() || cs.size() < 3) {
		return m;
	}
	m.origin = p_vertices[cs[0].vertex];
	m.axis_t = n.get_any_perpendicular();
	m.axis_b = n.cross(m.axis_t);
	Basis ata(0, 0, 0, 0, 0, 0, 0, 0, 0);
	Vector3 atu;
	Vector3 atv;
	for (const PMCorner &k : cs) {
		Vector3 d = p_vertices[k.vertex] - m.origin;
		Vector3 r(d.dot(m.axis_t), d.dot(m.axis_b), 1);
		for (int i = 0; i < 3; i++) {
			for (int j = 0; j < 3; j++) {
				ata.rows[i][j] += r[i] * r[j];
			}
		}
		atu += r * k.uv.x;
		atv += r * k.uv.y;
	}
	real_t scale = MAX(ata.rows[0][0] * ata.rows[1][1] * ata.rows[2][2], (real_t)CMP_EPSILON2 * CMP_EPSILON2);
	if (Math::abs(ata.determinant()) <= scale * 1e-6) {
		return m;
	}
	Basis inv = ata.inverse();
	m.coeff_u = inv.xform(atu);
	m.coeff_v = inv.xform(atv);
	m.valid = true;
	return m;
}

// Drop consecutive duplicate corners, then split loops that visit a vertex twice. Loops with
// fewer than three corners (collapsed corners, slivers, spikes) disappear.
void _clean_loop(const LocalVector<PMCorner> &p_loop, LocalVector<LocalVector<PMCorner>> &r_loops) {
	LocalVector<PMCorner> loop;
	for (const PMCorner &c : p_loop) {
		if (!loop.is_empty() && loop[loop.size() - 1].vertex == c.vertex) {
			PMCorner &last = loop[loop.size() - 1];
			last.uv = (last.uv + c.uv) * 0.5;
			last.color = last.color.lerp(c.color, 0.5);
			last.blend = last.blend.lerp(c.blend, 0.5);
			last.edge_smoothing = c.edge_smoothing;
			continue;
		}
		loop.push_back(c);
	}
	while (loop.size() > 1 && loop[0].vertex == loop[loop.size() - 1].vertex) {
		const PMCorner &last = loop[loop.size() - 1];
		loop[0].uv = (loop[0].uv + last.uv) * 0.5;
		loop[0].color = loop[0].color.lerp(last.color, 0.5);
		loop[0].blend = loop[0].blend.lerp(last.blend, 0.5);
		loop.remove_at(loop.size() - 1);
	}
	if (loop.size() < 3) {
		return;
	}
	for (uint32_t i = 0; i < loop.size(); i++) {
		for (uint32_t j = i + 1; j < loop.size(); j++) {
			if (loop[i].vertex != loop[j].vertex) {
				continue;
			}
			LocalVector<PMCorner> a;
			LocalVector<PMCorner> b;
			for (uint32_t k = i; k < j; k++) {
				a.push_back(loop[k]);
			}
			for (uint32_t k = j; k < loop.size(); k++) {
				b.push_back(loop[k]);
			}
			for (uint32_t k = 0; k < i; k++) {
				b.push_back(loop[k]);
			}
			_clean_loop(a, r_loops);
			_clean_loop(b, r_loops);
			return;
		}
	}
	r_loops.push_back(loop);
}

// Replace face p_face with the cleaned loop; extra loops become new faces. Returns false and
// empties the face when nothing survives (empty faces are removed by _remove_empty_faces).
bool _set_face_loop(PolygonMesh *p_mesh, int p_face, const LocalVector<PMCorner> &p_loop, LocalVector<int> *r_added = nullptr) {
	LocalVector<LocalVector<PMCorner>> loops;
	_clean_loop(p_loop, loops);
	if (loops.is_empty()) {
		p_mesh->faces[p_face].corners.clear();
		return false;
	}
	p_mesh->faces[p_face].corners = loops[0];
	for (uint32_t i = 1; i < loops.size(); i++) {
		PMFace f;
		f.material = p_mesh->faces[p_face].material;
		f.corners = loops[i];
		p_mesh->faces.push_back(f);
		if (r_added) {
			r_added->push_back(p_mesh->faces.size() - 1);
		}
	}
	return true;
}

// Removes faces with fewer than three corners. Returns old -> new face indices (-1 if removed).
LocalVector<int> _remove_empty_faces(PolygonMesh *p_mesh) {
	LocalVector<int> remap;
	remap.resize(p_mesh->faces.size());
	LocalVector<PMFace> kept;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		if (p_mesh->faces[f].corners.size() < 3) {
			remap[f] = -1;
			continue;
		}
		remap[f] = kept.size();
		kept.push_back(p_mesh->faces[f]);
	}
	if (kept.size() != p_mesh->faces.size()) {
		p_mesh->faces = kept;
	}
	return remap;
}

// Like remove_unused_vertices(), but returns old -> new vertex indices (-1 if removed) and
// leaves the changed() call to the operation.
LocalVector<int> _compact_vertices(PolygonMesh *p_mesh) {
	LocalVector<int> remap;
	remap.resize(p_mesh->vertices.size());
	for (uint32_t i = 0; i < remap.size(); i++) {
		remap[i] = -1;
	}
	for (const PMFace &f : p_mesh->faces) {
		for (const PMCorner &k : f.corners) {
			remap[k.vertex] = 0;
		}
	}
	LocalVector<Vector3> kept;
	for (uint32_t i = 0; i < p_mesh->vertices.size(); i++) {
		if (remap[i] == 0) {
			remap[i] = kept.size();
			kept.push_back(p_mesh->vertices[i]);
		}
	}
	if (kept.size() != p_mesh->vertices.size()) {
		for (PMFace &f : p_mesh->faces) {
			for (PMCorner &k : f.corners) {
				k.vertex = remap[k.vertex];
			}
		}
		p_mesh->vertices = kept;
	}
	return remap;
}

LocalVector<LocalVector<int>> _build_vertex_faces(const PolygonMesh *p_mesh) {
	LocalVector<LocalVector<int>> vf;
	vf.resize(p_mesh->vertices.size());
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		for (const PMCorner &k : p_mesh->faces[f].corners) {
			LocalVector<int> &list = vf[k.vertex];
			if (list.is_empty() || list[list.size() - 1] != int(f)) {
				list.push_back(f);
			}
		}
	}
	return vf;
}

bool _face_has_vertex(const PMFace &p_face, int p_vertex) {
	for (const PMCorner &k : p_face.corners) {
		if (k.vertex == p_vertex) {
			return true;
		}
	}
	return false;
}

// True when every edge touching p_vertices (within p_faces) has at most two half-edges, in
// opposite directions.
bool _neighbourhood_manifold(const PolygonMesh *p_mesh, const LocalVector<int> &p_faces, const HashSet<int> &p_vertices) {
	HashSet<uint64_t> directed;
	HashMap<uint64_t, int> counts;
	HashSet<int> seen_faces;
	for (int f : p_faces) {
		if (seen_faces.has(f)) {
			continue;
		}
		seen_faces.insert(f);
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			if (!p_vertices.has(a) && !p_vertices.has(b)) {
				continue;
			}
			uint64_t dk = _dkey(a, b);
			if (directed.has(dk)) {
				return false;
			}
			directed.insert(dk);
			int &count = counts[PolygonMesh::edge_key(a, b)];
			count++;
			if (count > 2) {
				return false;
			}
		}
	}
	return true;
}

// Canonical vertex cycle of a face, starting at its smallest vertex.
String _cycle_key(const LocalVector<PMCorner> &p_corners, bool p_reversed) {
	int n = p_corners.size();
	int start = 0;
	for (int i = 1; i < n; i++) {
		if (p_corners[i].vertex < p_corners[start].vertex) {
			start = i;
		}
	}
	String key;
	for (int i = 0; i < n; i++) {
		int idx = p_reversed ? (start - i + n) % n : (start + i) % n;
		key += itos(p_corners[idx].vertex) + ",";
	}
	return key;
}

// Merge vertices in place: p_remap maps each merged vertex to its survivor, p_positions gives
// survivor positions. Faces are rewritten and cleaned, faces that end up back to back (a closed
// pair, e.g. two boxes welded face to face) are removed. When the neighbourhood was manifold and
// the result is not, everything is restored and false is returned.
bool _apply_vertex_merge(PolygonMesh *p_mesh, const HashMap<int, int> &p_remap, const HashMap<int, Vector3> &p_positions, LocalVector<LocalVector<int>> &r_vertex_faces) {
	HashSet<int> group_vertices;
	HashSet<int> survivors;
	for (const KeyValue<int, int> &kv : p_remap) {
		group_vertices.insert(kv.key);
		group_vertices.insert(kv.value);
		survivors.insert(kv.value);
	}
	LocalVector<int> affected;
	HashSet<int> affected_set;
	for (int v : group_vertices) {
		for (int f : r_vertex_faces[v]) {
			if (!affected_set.has(f) && f < int(p_mesh->faces.size()) && _face_has_vertex(p_mesh->faces[f], v)) {
				affected_set.insert(f);
				affected.push_back(f);
			}
		}
	}
	bool before_ok = _neighbourhood_manifold(p_mesh, affected, group_vertices);

	LocalVector<PMFace> backup;
	for (int f : affected) {
		backup.push_back(p_mesh->faces[f]);
	}
	uint32_t old_face_count = p_mesh->faces.size();

	// Pairs that were already back to back (or duplicates) before the merge, such as a
	// double-sided card, are left alone: only pairs this merge creates enclose nothing new.
	HashSet<uint64_t> paired_before;
	{
		HashMap<String, LocalVector<int>> cycles;
		for (int f : affected) {
			const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
			if (cs.size() < 3) {
				continue;
			}
			for (int reversed = 0; reversed < 2; reversed++) {
				const LocalVector<int> *others = cycles.getptr(_cycle_key(cs, reversed));
				if (others) {
					for (int g : *others) {
						paired_before.insert(PolygonMesh::edge_key(f, g));
					}
				}
			}
			cycles[_cycle_key(cs, false)].push_back(f);
		}
	}

	LocalVector<int> added;
	for (int f : affected) {
		LocalVector<PMCorner> loop(p_mesh->faces[f].corners);
		for (PMCorner &k : loop) {
			const int *to = p_remap.getptr(k.vertex);
			if (to) {
				k.vertex = *to;
			}
		}
		_set_face_loop(p_mesh, f, loop, &added);
	}

	LocalVector<int> touched(affected);
	for (int f : added) {
		touched.push_back(f);
	}

	// Back to back faces enclose nothing; remove both. Exact duplicates keep one copy.
	HashMap<String, int> forward;
	for (int f : touched) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		if (cs.size() < 3) {
			continue;
		}
		String rev = _cycle_key(cs, true);
		int *other = forward.getptr(rev);
		if (other && p_mesh->faces[*other].corners.size() >= 3 && !paired_before.has(PolygonMesh::edge_key(f, *other))) {
			p_mesh->faces[*other].corners.clear();
			p_mesh->faces[f].corners.clear();
			continue;
		}
		String fwd = _cycle_key(cs, false);
		int *same = forward.getptr(fwd);
		if (same && p_mesh->faces[*same].corners.size() >= 3 && !paired_before.has(PolygonMesh::edge_key(f, *same))) {
			p_mesh->faces[f].corners.clear();
			continue;
		}
		if (!same || p_mesh->faces[*same].corners.size() < 3) {
			forward[fwd] = f;
		}
	}

	bool after_ok = _neighbourhood_manifold(p_mesh, touched, survivors);
	if (before_ok && !after_ok) {
		for (uint32_t i = 0; i < affected.size(); i++) {
			p_mesh->faces[affected[i]] = backup[i];
		}
		p_mesh->faces.resize(old_face_count);
		return false;
	}

	for (const KeyValue<int, Vector3> &kv : p_positions) {
		p_mesh->vertices[kv.key] = kv.value;
	}
	for (int f : touched) {
		for (const PMCorner &k : p_mesh->faces[f].corners) {
			LocalVector<int> &list = r_vertex_faces[k.vertex];
			if (!list.has(f)) {
				list.push_back(f);
			}
		}
	}
	return true;
}

// Merge each group (first entry survives) at the given position. Tries all groups at once so
// coincident shells can close up, then falls back to one group at a time, then one vertex at a
// time. Returns the number of groups that merged at least partly; r_merged_vertices receives the
// number of vertices in them that actually merged, survivors included.
int _merge_groups(PolygonMesh *p_mesh, const LocalVector<LocalVector<int>> &p_groups, const LocalVector<Vector3> &p_positions, int *r_merged_vertices = nullptr) {
	if (r_merged_vertices) {
		*r_merged_vertices = 0;
	}
	LocalVector<LocalVector<int>> vf = _build_vertex_faces(p_mesh);
	HashMap<int, int> remap;
	HashMap<int, Vector3> positions;
	for (uint32_t g = 0; g < p_groups.size(); g++) {
		const LocalVector<int> &group = p_groups[g];
		if (group.size() < 2) {
			continue;
		}
		for (uint32_t i = 1; i < group.size(); i++) {
			remap[group[i]] = group[0];
		}
		positions[group[0]] = p_positions[g];
	}
	if (remap.is_empty()) {
		return 0;
	}
	if (_apply_vertex_merge(p_mesh, remap, positions, vf)) {
		if (r_merged_vertices) {
			*r_merged_vertices = remap.size() + positions.size();
		}
		return positions.size();
	}
	int merged = 0;
	for (uint32_t g = 0; g < p_groups.size(); g++) {
		const LocalVector<int> &group = p_groups[g];
		if (group.size() < 2) {
			continue;
		}
		HashMap<int, int> group_remap;
		HashMap<int, Vector3> group_positions;
		for (uint32_t i = 1; i < group.size(); i++) {
			group_remap[group[i]] = group[0];
		}
		group_positions[group[0]] = p_positions[g];
		if (_apply_vertex_merge(p_mesh, group_remap, group_positions, vf)) {
			merged++;
			if (r_merged_vertices) {
				*r_merged_vertices += group.size();
			}
			continue;
		}
		int singles = 0;
		for (uint32_t i = 1; i < group.size(); i++) {
			HashMap<int, int> single;
			single[group[i]] = group[0];
			if (_apply_vertex_merge(p_mesh, single, group_positions, vf)) {
				singles++;
			}
		}
		if (singles > 0) {
			merged++;
			if (r_merged_vertices) {
				*r_merged_vertices += singles + 1;
			}
		}
	}
	return merged;
}

// Splits face p_face between corners p_ia and p_ib, routing the new boundary through p_chain
// (corners of new vertices, ordered from the p_ia vertex to the p_ib vertex). The face keeps the
// p_ia..p_ib half; the other half is appended. Returns the new face index.
int _split_face(PolygonMesh *p_mesh, int p_face, int p_ia, int p_ib, const LocalVector<PMCorner> &p_chain) {
	const LocalVector<PMCorner> cs(p_mesh->faces[p_face].corners);
	int n = cs.size();
	LocalVector<PMCorner> a;
	LocalVector<PMCorner> b;
	for (int k = p_ia;; k = (k + 1) % n) {
		a.push_back(cs[k]);
		if (k == p_ib) {
			break;
		}
	}
	a[a.size() - 1].edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
	for (int k = int(p_chain.size()) - 1; k >= 0; k--) {
		PMCorner c = p_chain[k];
		c.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		a.push_back(c);
	}
	for (int k = p_ib;; k = (k + 1) % n) {
		b.push_back(cs[k]);
		if (k == p_ia) {
			break;
		}
	}
	b[b.size() - 1].edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
	for (const PMCorner &k : p_chain) {
		PMCorner c = k;
		c.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		b.push_back(c);
	}
	p_mesh->faces[p_face].corners = a;
	PMFace nf;
	nf.material = p_mesh->faces[p_face].material;
	nf.corners = b;
	p_mesh->faces.push_back(nf);
	return p_mesh->faces.size() - 1;
}

// Projection of a face onto its plane, for 2D inside tests.
struct FaceProjection {
	Vector3 axis_u;
	Vector3 axis_v;
	Vector3 normal;
	Vector<Vector2> polygon;

	Vector2 project(const Vector3 &p_point) const { return Vector2(p_point.dot(axis_u), p_point.dot(axis_v)); }
};

FaceProjection _project_face(const PolygonMesh *p_mesh, int p_face) {
	FaceProjection p;
	p.normal = p_mesh->get_face_normal(p_face);
	if (p.normal == Vector3()) {
		p.normal = Vector3(0, 1, 0);
	}
	p.axis_u = p.normal.get_any_perpendicular();
	p.axis_v = p.normal.cross(p.axis_u);
	for (const PMCorner &k : p_mesh->faces[p_face].corners) {
		p.polygon.push_back(p.project(p_mesh->vertices[k.vertex]));
	}
	return p;
}

bool _point_in_polygon(const Vector<Vector2> &p_polygon, const Vector2 &p_point) {
	bool inside = false;
	int n = p_polygon.size();
	for (int i = n - 1, j = 0; j < n; i = j++) {
		const Vector2 &a = p_polygon[i];
		const Vector2 &b = p_polygon[j];
		if (((a.y > p_point.y) != (b.y > p_point.y)) && (p_point.x < (b.x - a.x) * (p_point.y - a.y) / (b.y - a.y + 1e-20) + a.x)) {
			inside = !inside;
		}
	}
	return inside;
}

// Ported from s&box PolygonMesh.cs IsLineBetweenVerticesInsideFace.
bool _is_line_inside_face(const PolygonMesh *p_mesh, int p_face, const Vector3 &p_a, const Vector3 &p_b) {
	FaceProjection proj = _project_face(p_mesh, p_face);
	Vector2 a2 = proj.project(p_a);
	Vector2 b2 = proj.project(p_b);
	const Vector<Vector2> &poly = proj.polygon;
	int n = poly.size();
	if (n < 3) {
		return false;
	}
	for (int i = n - 1, j = 0; j < n; i = j++) {
		const Vector2 &p = poly[i];
		const Vector2 &q = poly[j];
		Vector2 da = b2 - a2;
		Vector2 db = q - p;
		real_t o1 = da.cross(p - a2);
		real_t o2 = da.cross(q - a2);
		real_t o3 = db.cross(a2 - p);
		real_t o4 = db.cross(b2 - p);
		// Only a clear crossing counts; touching an edge or passing through a corner is allowed
		// (s&box IsLineBetweenVerticesInsideFace tolerance, 0.0001 of each segment's length).
		const real_t epsilon_a = real_t(0.0001) * da.length();
		const real_t epsilon_b = real_t(0.0001) * db.length();
		if (((o1 > epsilon_a && o2 < -epsilon_a) || (o1 < -epsilon_a && o2 > epsilon_a)) &&
				((o3 > epsilon_b && o4 < -epsilon_b) || (o3 < -epsilon_b && o4 > epsilon_b))) {
			return false;
		}
	}
	return _point_in_polygon(poly, (a2 + b2) * 0.5);
}

// The face corner whose half-edge runs p_a -> p_b, or -1.
int _find_half_edge_corner(const PMFace &p_face, int p_a, int p_b) {
	const LocalVector<PMCorner> &cs = p_face.corners;
	for (uint32_t i = 0; i < cs.size(); i++) {
		if (cs[i].vertex == p_a && cs[(i + 1) % cs.size()].vertex == p_b) {
			return i;
		}
	}
	return -1;
}

struct OpenHalfEdge {
	int face = -1;
	int corner = -1;
	int from = -1;
	int to = -1;
};

// Finds the single half-edge of an open edge, in its face's winding.
bool _find_open_half_edge(const PolygonMesh *p_mesh, const Vector2i &p_edge, OpenHalfEdge &r_half_edge) {
	const LocalVector<PolygonMesh::HalfEdge> *hes = p_mesh->get_edge_half_edges(p_edge);
	if (!hes || hes->size() != 1) {
		return false;
	}
	const PolygonMesh::HalfEdge &he = (*hes)[0];
	Vector2i v = p_mesh->get_half_edge_vertices(he);
	r_half_edge.face = he.face;
	r_half_edge.corner = he.corner;
	r_half_edge.from = v.x;
	r_half_edge.to = v.y;
	return true;
}

// Orders open half-edges into chains that follow the face winding. Each chain lists the
// half-edges in order; r_closed tells whether it loops.
bool _order_open_chains(const LocalVector<OpenHalfEdge> &p_half_edges, LocalVector<LocalVector<int>> &r_chains, LocalVector<bool> &r_closed) {
	HashMap<int, int> by_from;
	HashMap<int, int> by_to;
	for (uint32_t i = 0; i < p_half_edges.size(); i++) {
		if (by_from.has(p_half_edges[i].from) || by_to.has(p_half_edges[i].to)) {
			return false; // Branching chain.
		}
		by_from[p_half_edges[i].from] = i;
		by_to[p_half_edges[i].to] = i;
	}
	LocalVector<bool> used;
	used.resize(p_half_edges.size());
	for (uint32_t i = 0; i < used.size(); i++) {
		used[i] = false;
	}
	for (int pass = 0; pass < 2; pass++) {
		for (uint32_t i = 0; i < p_half_edges.size(); i++) {
			if (used[i]) {
				continue;
			}
			// First pass starts open chains at their beginning, second pass takes loops.
			if (pass == 0 && by_to.has(p_half_edges[i].from)) {
				continue;
			}
			LocalVector<int> chain;
			int cur = i;
			bool closed = false;
			while (true) {
				used[cur] = true;
				chain.push_back(cur);
				const int *next = by_from.getptr(p_half_edges[cur].to);
				if (!next) {
					break;
				}
				if (used[*next]) {
					closed = *next == int(i);
					break;
				}
				cur = *next;
			}
			r_chains.push_back(chain);
			r_closed.push_back(closed);
		}
	}
	return true;
}

// Vertices of a chain in order (for an open chain one more than its half-edges).
LocalVector<int> _chain_vertices(const LocalVector<OpenHalfEdge> &p_half_edges, const LocalVector<int> &p_chain, bool p_closed) {
	LocalVector<int> r;
	for (int i : p_chain) {
		r.push_back(p_half_edges[i].from);
	}
	if (!p_closed && !p_chain.is_empty()) {
		r.push_back(p_half_edges[p_chain[p_chain.size() - 1]].to);
	}
	return r;
}

// Builds new faces off open edges: each half-edge a -> b of a chain gets a quad [b, a, a', b'],
// the new vertices being shared along the chain. p_offsets gives the displacement of every
// chain vertex (per chain, in chain vertex order). p_continue_uvs continues the source face's
// texture mapping (extend); otherwise new faces are grid aligned (extrude).
bool _build_open_edge_quads(PolygonMesh *p_mesh, const LocalVector<OpenHalfEdge> &p_half_edges, const LocalVector<LocalVector<int>> &p_chains, const LocalVector<bool> &p_closed, const LocalVector<LocalVector<Vector3>> &p_offsets, bool p_continue_uvs, Vector<Vector2i> *r_new_edges, Vector<int> *r_new_faces) {
	Vector<int> new_faces;
	for (uint32_t c = 0; c < p_chains.size(); c++) {
		LocalVector<int> chain_vertices = _chain_vertices(p_half_edges, p_chains[c], p_closed[c]);
		LocalVector<int> new_vertices;
		for (uint32_t i = 0; i < chain_vertices.size(); i++) {
			p_mesh->vertices.push_back(p_mesh->vertices[chain_vertices[i]] + p_offsets[c][i]);
			new_vertices.push_back(p_mesh->vertices.size() - 1);
		}
		int count = p_chains[c].size();
		for (int i = 0; i < count; i++) {
			const OpenHalfEdge &he = p_half_edges[p_chains[c][i]];
			int na = new_vertices[i];
			int nb = new_vertices[p_closed[c] ? (i + 1) % count : i + 1];
			const PMFace &source = p_mesh->faces[he.face];
			const PMCorner &ca = source.corners[he.corner];
			const PMCorner &cb = source.corners[(he.corner + 1) % source.corners.size()];
			FaceUVMap map;
			if (p_continue_uvs) {
				map = _face_uv_map(p_mesh->vertices, source);
			}
			PMFace f;
			f.material = source.material;
			int quad[4] = { he.to, he.from, na, nb };
			const PMCorner *attrs[4] = { &cb, &ca, &ca, &cb };
			for (int k = 0; k < 4; k++) {
				PMCorner corner;
				corner.vertex = quad[k];
				corner.color = attrs[k]->color;
				corner.blend = attrs[k]->blend;
				corner.uv = p_continue_uvs ? map.eval(p_mesh->vertices[quad[k]]) : attrs[k]->uv;
				f.corners.push_back(corner);
			}
			p_mesh->faces.push_back(f);
			new_faces.push_back(p_mesh->faces.size() - 1);
			if (r_new_edges) {
				r_new_edges->push_back(PolygonMesh::make_edge(na, nb));
			}
		}
	}
	if (!p_continue_uvs) {
		p_mesh->texture_align_to_grid(new_faces);
	}
	if (r_new_faces) {
		r_new_faces->append_array(new_faces);
	}
	return !new_faces.is_empty();
}

// Collects the open half-edges among the given edges.
LocalVector<OpenHalfEdge> _collect_open_half_edges(const PolygonMesh *p_mesh, const Vector<Vector2i> &p_edges) {
	LocalVector<OpenHalfEdge> r;
	HashSet<uint64_t> seen;
	for (const Vector2i &e : p_edges) {
		uint64_t k = PolygonMesh::edge_key(e.x, e.y);
		if (seen.has(k)) {
			continue;
		}
		seen.insert(k);
		OpenHalfEdge he;
		if (_find_open_half_edge(p_mesh, e, he)) {
			r.push_back(he);
		}
	}
	return r;
}

// In-plane direction pointing away from the face across the half-edge p_from -> p_to.
Vector3 _outward_direction(const PolygonMesh *p_mesh, int p_face, int p_from, int p_to) {
	Vector3 n = p_mesh->get_face_normal(p_face);
	Vector3 d = n.cross(p_mesh->vertices[p_to] - p_mesh->vertices[p_from]);
	real_t len = d.length();
	return len > CMP_EPSILON ? d / len : Vector3();
}

} // namespace

// ---------------------------------------------------------------------------
// Vertex operations

// Ported from s&box PolygonMesh.cs MergeVertices / CollapseEdge (merge to a single vertex).
int PolygonMesh::merge_vertices(const Vector<int> &p_vertices, MergeTarget p_target) {
	LocalVector<int> group;
	for (int v : p_vertices) {
		if (v >= 0 && v < int(vertices.size()) && !group.has(v)) {
			group.push_back(v);
		}
	}
	if (group.is_empty()) {
		return -1;
	}
	if (group.size() == 1) {
		return group[0];
	}
	Vector3 position;
	switch (p_target) {
		case MERGE_TARGET_FIRST:
			position = vertices[group[0]];
			break;
		case MERGE_TARGET_LAST:
			position = vertices[group[group.size() - 1]];
			break;
		default:
			for (int v : group) {
				position += vertices[v];
			}
			position /= group.size();
			break;
	}
	if (p_target == MERGE_TARGET_LAST) {
		SWAP(group[0], group[group.size() - 1]);
	}
	int survivor = group[0];
	LocalVector<LocalVector<int>> groups;
	groups.push_back(group);
	LocalVector<Vector3> positions;
	positions.push_back(position);
	if (_merge_groups(this, groups, positions) == 0) {
		return -1;
	}
	_remove_empty_faces(this);
	LocalVector<int> remap = _compact_vertices(this);
	changed();
	return remap[survivor];
}

// Ported from s&box PolygonMesh.cs MergeVerticesWithinDistance. Groups are formed greedily in
// input order around the first unassigned vertex; a negative distance merges everything into one
// group. Merged vertices take the group's average position. Returns the number of vertices in
// groups that merged (as s&box does); unused vertices are removed afterwards.
int PolygonMesh::weld_vertices(const Vector<int> &p_vertices, real_t p_distance) {
	int count = _weld_vertices(p_vertices, p_distance, nullptr);
	if (count > 0) {
		changed();
	}
	return count;
}

int PolygonMesh::_weld_vertices(const Vector<int> &p_vertices, real_t p_distance, LocalVector<int> *r_face_remap) {
	LocalVector<int> input;
	HashSet<int> seen;
	if (p_vertices.is_empty()) {
		for (uint32_t v = 0; v < vertices.size(); v++) {
			input.push_back(v);
		}
	} else {
		for (int v : p_vertices) {
			if (v >= 0 && v < int(vertices.size()) && !seen.has(v)) {
				seen.insert(v);
				input.push_back(v);
			}
		}
	}
	if (input.size() < 2) {
		return 0;
	}

	LocalVector<LocalVector<int>> groups;
	if (p_distance < 0) {
		groups.push_back(input);
	} else {
		real_t cell = MAX(p_distance, (real_t)0.0001);
		real_t max_sq = p_distance * p_distance;
		HashMap<Vector3i, LocalVector<int>> grid;
		for (uint32_t i = 0; i < input.size(); i++) {
			Vector3 p = vertices[input[i]] / cell;
			grid[Vector3i(int(Math::floor(p.x)), int(Math::floor(p.y)), int(Math::floor(p.z)))].push_back(i);
		}
		LocalVector<bool> assigned;
		assigned.resize(input.size());
		for (uint32_t i = 0; i < assigned.size(); i++) {
			assigned[i] = false;
		}
		for (uint32_t i = 0; i < input.size(); i++) {
			if (assigned[i]) {
				continue;
			}
			assigned[i] = true;
			const Vector3 &center = vertices[input[i]];
			Vector3 p = center / cell;
			Vector3i c(int(Math::floor(p.x)), int(Math::floor(p.y)), int(Math::floor(p.z)));
			LocalVector<int> candidates;
			for (int x = -1; x <= 1; x++) {
				for (int y = -1; y <= 1; y++) {
					for (int z = -1; z <= 1; z++) {
						const LocalVector<int> *list = grid.getptr(c + Vector3i(x, y, z));
						if (list) {
							for (int j : *list) {
								candidates.push_back(j);
							}
						}
					}
				}
			}
			candidates.sort();
			LocalVector<int> group;
			group.push_back(input[i]);
			for (int j : candidates) {
				if (assigned[j]) {
					continue;
				}
				if (vertices[input[j]].distance_squared_to(center) <= max_sq) {
					assigned[j] = true;
					group.push_back(input[j]);
				}
			}
			if (group.size() > 1) {
				groups.push_back(group);
			}
		}
	}
	if (groups.is_empty()) {
		return 0;
	}
	LocalVector<Vector3> positions;
	for (const LocalVector<int> &group : groups) {
		Vector3 sum;
		for (int v : group) {
			sum += vertices[v];
		}
		positions.push_back(sum / group.size());
	}
	// Groups whose merge was rolled back (it would have broken a manifold neighbourhood) do not count.
	int count = 0;
	if (_merge_groups(this, groups, positions, &count) == 0) {
		return 0;
	}
	LocalVector<int> face_remap = _remove_empty_faces(this);
	if (r_face_remap) {
		*r_face_remap = face_remap;
	}
	_compact_vertices(this);
	return count;
}

// Ported from s&box PolygonMesh.cs ConnectVertices / AddEdgeToFace.
bool PolygonMesh::connect_vertices(int p_a, int p_b) {
	if (p_a == p_b || p_a < 0 || p_b < 0 || p_a >= int(vertices.size()) || p_b >= int(vertices.size())) {
		return false;
	}
	for (uint32_t f = 0; f < faces.size(); f++) {
		int ia = find_corner(f, p_a);
		int ib = find_corner(f, p_b);
		if (ia < 0 || ib < 0) {
			continue;
		}
		int n = faces[f].corners.size();
		if ((ia + 1) % n == ib || (ib + 1) % n == ia) {
			continue; // Already connected by an edge of this face.
		}
		if (!_is_line_inside_face(this, f, vertices[p_a], vertices[p_b])) {
			continue;
		}
		_split_face(this, f, ia, ib, LocalVector<PMCorner>());
		changed();
		return true;
	}
	return false;
}

// Ported from s&box PolygonMesh.cs ConnectVertices (list): every pair, in order.
int PolygonMesh::connect_vertex_list(const Vector<int> &p_vertices) {
	int count = 0;
	for (int i = 0; i < p_vertices.size(); i++) {
		for (int j = i + 1; j < p_vertices.size(); j++) {
			if (connect_vertices(p_vertices[i], p_vertices[j])) {
				count++;
			}
		}
	}
	return count;
}

// ---------------------------------------------------------------------------
// Connect vertex path

namespace {

// One step of a vertex path: the vertex reached (-1 when the step lands inside an edge, which then
// gets a new vertex at fraction of the way from edge.x to edge.y), and the edge crossed.
struct PathPoint {
	int vertex = -1;
	Vector2i edge;
	real_t fraction = 0;
};

// The edge of a face, in its winding, where a cut leaving p_position along the cut plane's
// face-plane direction exits the face. s&box FindCutEdgeIntersectionInFace.
bool _find_cut_exit_in_face(const PolygonMesh *p_mesh, int p_face, const Vector3 &p_position, const Plane &p_cut_plane, int p_vertex, const Vector2i &p_entry, Vector2i &r_edge, Vector3 &r_position) {
	const LocalVector<PMCorner> &cs = p_mesh->faces[p_face].corners;
	const Vector3 normal = p_mesh->get_face_normal(p_face);
	const Vector3 direction = p_cut_plane.normal.cross(normal).normalized();
	if (direction.length_squared() < CMP_EPSILON2) {
		return false;
	}
	const Plane base_plane(direction, p_position);
	real_t min_distance = Math::INF;
	bool found = false;
	for (uint32_t i = 0; i < cs.size(); i++) {
		int a = cs[i].vertex;
		int b = cs[(i + 1) % cs.size()].vertex;
		if (a == p_vertex || b == p_vertex || (p_entry.x >= 0 && PolygonMesh::make_edge(a, b) == p_entry)) {
			continue;
		}
		const Vector3 &pa = p_mesh->vertices[a];
		const Vector3 &pb = p_mesh->vertices[b];
		Vector3 hit;
		if (!p_cut_plane.intersects_segment(pa, pb, &hit)) {
			continue;
		}
		real_t distance = base_plane.distance_to(hit);
		if (distance < 0 || distance > min_distance) {
			continue;
		}
		// Iron faces wind clockwise around the outward normal, so the cut leaves through the edges
		// it crosses from their left side.
		if (direction.cross(pb - pa).dot(normal) < 0) {
			r_edge = Vector2i(a, b);
			r_position = hit;
			found = true;
		} else if (distance < min_distance) {
			found = false;
		}
		min_distance = distance;
	}
	return found;
}

// The same, for a cut leaving along p_direction (s&box rejects faces the direction is steep to).
bool _find_cut_exit_in_face(const PolygonMesh *p_mesh, int p_face, const Vector3 &p_position, const Vector3 &p_direction, int p_vertex, Vector2i &r_edge, Vector3 &r_position) {
	const Vector3 normal = p_mesh->get_face_normal(p_face);
	if (Math::abs(normal.dot(p_direction)) > 0.5) {
		return false;
	}
	const Vector3 plane_normal = normal.cross(p_direction).normalized();
	if (plane_normal.length_squared() < CMP_EPSILON2) {
		return false;
	}
	return _find_cut_exit_in_face(p_mesh, p_face, p_position, Plane(plane_normal, p_position), p_vertex, Vector2i(-1, -1), r_edge, r_position);
}

// Across the faces around a vertex, the exit whose point lies closest to the target. p_plane is
// null for the first step out of the start vertex, which cuts straight towards the target.
bool _find_vertex_exit(const PolygonMesh *p_mesh, int p_vertex, const Vector3 &p_target, const Plane *p_plane, int &r_face, Vector2i &r_edge, Vector3 &r_position) {
	const Vector3 position = p_mesh->vertices[p_vertex];
	const Vector3 direction = (p_target - position).normalized();
	real_t min_distance = Math::INF;
	r_face = -1;
	for (int face : p_mesh->get_vertex_faces(p_vertex)) {
		Vector2i edge;
		Vector3 hit;
		bool ok = p_plane ? _find_cut_exit_in_face(p_mesh, face, position, *p_plane, p_vertex, Vector2i(-1, -1), edge, hit)
						  : _find_cut_exit_in_face(p_mesh, face, position, direction, p_vertex, edge, hit);
		if (!ok) {
			continue;
		}
		real_t distance = hit.distance_squared_to(p_target);
		if (distance < min_distance) {
			r_face = face;
			r_edge = edge;
			r_position = hit;
			min_distance = distance;
		}
	}
	return r_face >= 0;
}

// s&box FindVertexPath. Walks from p_start to p_end through the faces the straight cut crosses.
// With p_points the steps are recorded; without, the path is only checked.
PolygonMesh::ConnectVerticesResult _find_vertex_path(const PolygonMesh *p_mesh, int p_start, int p_end, LocalVector<PathPoint> *p_points) {
	constexpr real_t tolerance = 0.001;
	if (p_mesh->has_edge(PolygonMesh::make_edge(p_start, p_end))) {
		if (p_points) {
			p_points->push_back({ p_end, Vector2i(-1, -1), 0 });
		}
		return PolygonMesh::CONNECT_ALREADY_CONNECTED;
	}
	const Vector3 target = p_mesh->vertices[p_end];
	int face = -1;
	Vector2i first_edge;
	Vector3 first_hit;
	if (!_find_vertex_exit(p_mesh, p_start, target, nullptr, face, first_edge, first_hit)) {
		return PolygonMesh::CONNECT_NO_SHARED_FACE;
	}
	int current = p_start;
	Vector3 position = p_mesh->vertices[p_start];
	const Vector3 plane_normal = p_mesh->get_face_normal(face).cross(target - position).normalized();
	if (plane_normal.length_squared() < CMP_EPSILON2) {
		return PolygonMesh::CONNECT_NO_SHARED_FACE;
	}
	const Plane plane(plane_normal, position);
	Vector2i entry(-1, -1);
	HashSet<uint64_t> visited;
	PolygonMesh::ConnectVerticesResult result = PolygonMesh::CONNECT_ALREADY_CONNECTED;
	int half_edges = 0;
	for (const PolygonMesh::Face &f : p_mesh->faces) {
		half_edges += f.corners.size();
	}

	for (int step = 0; step < half_edges; step++) {
		Vector2i edge;
		Vector3 hit;
		if (step == 0) {
			edge = first_edge;
			hit = first_hit;
		} else if (current >= 0) {
			if (p_mesh->has_edge(PolygonMesh::make_edge(current, p_end))) {
				if (p_points) {
					p_points->push_back({ p_end, Vector2i(-1, -1), 0 });
				}
				return result;
			}
			if (!_find_vertex_exit(p_mesh, current, target, &plane, face, edge, hit)) {
				return PolygonMesh::CONNECT_NO_SHARED_FACE;
			}
		} else {
			// Inside an edge: continue in the face on the other side of it.
			int next_face = -1;
			for (int f : p_mesh->get_edge_faces(entry)) {
				if (f != face) {
					next_face = f;
					break;
				}
			}
			if (next_face < 0) {
				return PolygonMesh::CONNECT_NO_SHARED_FACE;
			}
			face = next_face;
			if (!_find_cut_exit_in_face(p_mesh, face, position, plane, -1, entry, edge, hit)) {
				return PolygonMesh::CONNECT_NO_SHARED_FACE;
			}
		}
		const Vector2i full_edge = PolygonMesh::make_edge(edge.x, edge.y);
		const uint64_t key = PolygonMesh::edge_key(full_edge.x, full_edge.y);
		if (visited.has(key)) {
			return PolygonMesh::CONNECT_NO_SHARED_FACE;
		}
		visited.insert(key);

		const Vector3 &pa = p_mesh->vertices[edge.x];
		const Vector3 &pb = p_mesh->vertices[edge.y];
		const Vector3 ab = pb - pa;
		const real_t len2 = ab.length_squared();
		const real_t fraction = len2 > CMP_EPSILON2 ? CLAMP((hit - pa).dot(ab) / len2, real_t(0), real_t(1)) : 0;
		const int next = fraction < tolerance ? edge.x : fraction > 1 - tolerance ? edge.y : -1;
		const Vector3 next_position = next >= 0 ? p_mesh->vertices[next] : pa.lerp(pb, fraction);
		const bool existing = current >= 0 && next >= 0 && p_mesh->has_edge(PolygonMesh::make_edge(current, next));
		if (next_position.is_equal_approx(position) || (!existing && !_is_line_inside_face(p_mesh, face, position, next_position))) {
			return PolygonMesh::CONNECT_NO_SHARED_FACE;
		}
		if (!existing) {
			result = PolygonMesh::CONNECT_SUCCESS;
		}
		if (p_points) {
			p_points->push_back({ next, edge, fraction });
		}
		if (next == p_end) {
			return result;
		}
		current = next;
		position = next_position;
		entry = full_edge;
	}
	return PolygonMesh::CONNECT_NO_SHARED_FACE;
}

} // namespace

// Ported from s&box PolygonMesh.Connect.cs CanConnectVertexPath.
PolygonMesh::ConnectVerticesResult PolygonMesh::can_connect_vertex_path(const Vector<int> &p_vertices) const {
	if (p_vertices.size() < 2) {
		return CONNECT_INVALID_VERTICES;
	}
	HashSet<int> distinct;
	for (int v : p_vertices) {
		if (v < 0 || v >= int(vertices.size()) || distinct.has(v)) {
			return CONNECT_INVALID_VERTICES;
		}
		distinct.insert(v);
	}
	ConnectVerticesResult result = CONNECT_ALREADY_CONNECTED;
	for (int i = 1; i < p_vertices.size(); i++) {
		ConnectVerticesResult segment = _find_vertex_path(this, p_vertices[i - 1], p_vertices[i], nullptr);
		if (segment != CONNECT_SUCCESS && segment != CONNECT_ALREADY_CONNECTED) {
			return segment;
		}
		if (segment == CONNECT_SUCCESS) {
			result = segment;
		}
	}
	return result == CONNECT_ALREADY_CONNECTED && p_vertices.size() > 2
			? _find_vertex_path(this, p_vertices[p_vertices.size() - 1], p_vertices[0], nullptr)
			: result;
}

// Ported from s&box PolygonMesh.Connect.cs ConnectVertexPath / CreateVertexPath. Each cut between two
// vertices follows the faces it crosses; edges it crosses get a vertex, and consecutive points of the
// cut are joined with connect_vertices(). The closing segment back to the first vertex is only cut
// when the open path changed nothing, so a loop adds just the missing edge.
bool PolygonMesh::connect_vertex_path(const Vector<int> &p_vertices) {
	if (can_connect_vertex_path(p_vertices) != CONNECT_SUCCESS) {
		return false;
	}
	const uint64_t version = topology_version;
	const int count = p_vertices.size();
	LocalVector<PathPoint> points;
	for (int i = 0; i < count; i++) {
		if (i == count - 1 && (count < 3 || topology_version != version)) {
			break;
		}
		const int start = p_vertices[i];
		const int end = p_vertices[(i + 1) % count];
		points.clear();
		ConnectVerticesResult found = _find_vertex_path(this, start, end, &points);
		if (found != CONNECT_SUCCESS && found != CONNECT_ALREADY_CONNECTED) {
			return topology_version != version;
		}
		int current = start;
		for (const PathPoint &point : points) {
			int next = point.vertex;
			if (next < 0) {
				next = split_edge(point.edge, point.fraction);
				if (next < 0) {
					return topology_version != version;
				}
			}
			if (!has_edge(make_edge(current, next)) && !connect_vertices(current, next)) {
				return topology_version != version;
			}
			current = next;
		}
	}
	return topology_version != version;
}

// Removes one vertex. A vertex on exactly two edges is taken out of its edge (the faces keep
// their shape); otherwise the faces around it merge into one polygon without it.
static bool _dissolve_vertex(PolygonMesh *p_mesh, int p_vertex) {
	struct Use {
		int face;
		int corner;
	};
	LocalVector<Use> uses;
	HashSet<int> neighbors;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		int count = 0;
		for (uint32_t i = 0; i < cs.size(); i++) {
			if (cs[i].vertex == p_vertex) {
				uses.push_back({ int(f), int(i) });
				neighbors.insert(cs[(i + 1) % cs.size()].vertex);
				neighbors.insert(cs[(i + cs.size() - 1) % cs.size()].vertex);
				count++;
			}
		}
		if (count > 1) {
			return false; // The face touches the vertex twice; leave it alone.
		}
	}
	if (uses.is_empty()) {
		return false;
	}
	if (neighbors.size() == 2) {
		for (const Use &u : uses) {
			LocalVector<PMCorner> &cs = p_mesh->faces[u.face].corners;
			if (cs.size() <= 3) {
				cs.clear();
			} else {
				cs.remove_at(u.corner);
			}
		}
		return true;
	}

	// The rest of each face, from the corner after the vertex round to the one before it.
	struct Part {
		int face;
		LocalVector<PMCorner> corners;
	};
	LocalVector<Part> parts;
	HashMap<int, int> by_start;
	HashSet<int> ends;
	for (const Use &u : uses) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[u.face].corners;
		Part part;
		part.face = u.face;
		for (uint32_t k = 1; k < cs.size(); k++) {
			part.corners.push_back(cs[(u.corner + k) % cs.size()]);
		}
		int start = part.corners[0].vertex;
		if (by_start.has(start)) {
			return false; // Non-manifold fan.
		}
		by_start[start] = parts.size();
		ends.insert(part.corners[part.corners.size() - 1].vertex);
		parts.push_back(part);
	}
	int first = 0;
	for (uint32_t i = 0; i < parts.size(); i++) {
		if (!ends.has(parts[i].corners[0].vertex)) {
			first = i; // Open fan: start where no face precedes.
			break;
		}
	}
	FaceUVMap map = _face_uv_map(p_mesh->vertices, p_mesh->faces[parts[first].face]);
	Vector3 first_normal = p_mesh->get_face_normal(parts[first].face);

	LocalVector<PMCorner> merged;
	LocalVector<bool> used;
	used.resize(parts.size());
	for (uint32_t i = 0; i < used.size(); i++) {
		used[i] = false;
	}
	int cur = first;
	bool closed = false;
	while (true) {
		used[cur] = true;
		const Part &part = parts[cur];
		bool coplanar = cur != first && p_mesh->get_face_normal(part.face).dot(first_normal) > 0.999;
		for (uint32_t k = 0; k < part.corners.size(); k++) {
			PMCorner c = part.corners[k];
			if (coplanar) {
				c.uv = map.eval(p_mesh->vertices[c.vertex]);
			}
			if (k == 0 && !merged.is_empty()) {
				merged[merged.size() - 1].edge_smoothing = c.edge_smoothing;
				continue;
			}
			merged.push_back(c);
		}
		int end = part.corners[part.corners.size() - 1].vertex;
		const int *next = by_start.getptr(end);
		if (!next) {
			break;
		}
		if (used[*next]) {
			closed = *next == first;
			break;
		}
		cur = *next;
	}
	for (uint32_t i = 0; i < used.size(); i++) {
		if (!used[i]) {
			return false; // The faces around the vertex do not form one fan.
		}
	}
	if (closed) {
		merged.remove_at(merged.size() - 1);
	} else {
		merged[merged.size() - 1].edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
	}
	int keep = parts[first].face;
	for (const Part &part : parts) {
		if (part.face != keep) {
			p_mesh->faces[part.face].corners.clear();
		}
	}
	_set_face_loop(p_mesh, keep, merged);
	return true;
}

// Ported from s&box PolygonMesh.cs RemoveVertex (HalfEdgeMesh.RemoveVertex), dissolving rather
// than deleting: the faces around each vertex merge so no hole is left.
void PolygonMesh::dissolve_vertices(const Vector<int> &p_vertices) {
	bool any = false;
	for (int v : p_vertices) {
		if (v >= 0 && v < int(vertices.size())) {
			any = _dissolve_vertex(this, v) || any;
		}
	}
	if (!any) {
		return;
	}
	_remove_empty_faces(this);
	_compact_vertices(this);
	changed();
}

namespace {

// For a vertex, the new vertex placed p_distance along each of its edges (shared by the faces on
// either side), and the faces using it. Used by bevel and extrude of vertices.
struct VertexRing {
	HashMap<int, int> edge_vertex; // Neighbor -> new vertex on the edge to it.
	LocalVector<int> new_vertices;
	LocalVector<int> faces;
	LocalVector<int> corners;
};

bool _build_vertex_ring(PolygonMesh *p_mesh, int p_vertex, real_t p_distance, real_t p_max_param, VertexRing &r_ring) {
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		int count = 0;
		int corner = -1;
		for (uint32_t i = 0; i < cs.size(); i++) {
			if (cs[i].vertex == p_vertex) {
				count++;
				corner = i;
			}
		}
		if (count > 1) {
			return false;
		}
		if (count == 1) {
			r_ring.faces.push_back(f);
			r_ring.corners.push_back(corner);
		}
	}
	if (r_ring.faces.is_empty()) {
		return false;
	}
	const Vector3 origin = p_mesh->vertices[p_vertex];
	for (uint32_t i = 0; i < r_ring.faces.size(); i++) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[r_ring.faces[i]].corners;
		int c = r_ring.corners[i];
		int ns[2] = { cs[(c + cs.size() - 1) % cs.size()].vertex, cs[(c + 1) % cs.size()].vertex };
		for (int w : ns) {
			if (r_ring.edge_vertex.has(w)) {
				continue;
			}
			const Vector3 &other = p_mesh->vertices[w];
			real_t len = origin.distance_to(other);
			real_t t = len > CMP_EPSILON ? MIN(p_distance / len, p_max_param) : p_max_param;
			if (t >= 1.0 - CMP_EPSILON) {
				r_ring.edge_vertex[w] = w;
				continue;
			}
			p_mesh->vertices.push_back(origin.lerp(other, t));
			int nv = p_mesh->vertices.size() - 1;
			r_ring.edge_vertex[w] = nv;
			r_ring.new_vertices.push_back(nv);
		}
	}
	return true;
}

// Corner for the new vertex on the edge from corner p_corner of a face to its neighbor p_other.
PMCorner _ring_corner(const PolygonMesh *p_mesh, const PMCorner &p_corner, const PMCorner &p_other, int p_new_vertex) {
	const Vector3 &a = p_mesh->vertices[p_corner.vertex];
	const Vector3 &b = p_mesh->vertices[p_other.vertex];
	real_t len = a.distance_to(b);
	real_t t = len > CMP_EPSILON ? a.distance_to(p_mesh->vertices[p_new_vertex]) / len : 0.0;
	PMCorner c = _corner_lerp(p_corner, p_other, t);
	c.vertex = p_new_vertex;
	return c;
}

} // namespace

// Ported from s&box PolygonMesh.cs BevelVertices / BevelVertex (replaceVertexWithFace). Each
// face around the vertex loses its corner, and the corners close up into a new face. Open
// (border) vertices with a single face just get the corner cut.
bool PolygonMesh::bevel_vertices(const Vector<int> &p_vertices, real_t p_distance, Vector<int> *r_new_vertices) {
	if (p_distance <= 0) {
		return false;
	}
	LocalVector<int> new_vertices;
	Vector<int> new_faces;
	bool success = !p_vertices.is_empty();
	HashSet<int> done;
	for (int v : p_vertices) {
		if (v < 0 || v >= int(vertices.size()) || done.has(v)) {
			continue;
		}
		done.insert(v);
		VertexRing ring;
		uint32_t vertex_count = vertices.size();
		if (!_build_vertex_ring(this, v, p_distance, 1.0, ring)) {
			vertices.resize(vertex_count);
			success = false;
			continue;
		}
		HashMap<int, int> cap_next; // Directed cap edges: start -> end.
		HashSet<int> cap_ends;
		int material = faces[ring.faces[0]].material;
		for (uint32_t i = 0; i < ring.faces.size(); i++) {
			int f = ring.faces[i];
			const LocalVector<PMCorner> cs(faces[f].corners);
			int c = ring.corners[i];
			const PMCorner &prev = cs[(c + cs.size() - 1) % cs.size()];
			const PMCorner &next = cs[(c + 1) % cs.size()];
			int xp = ring.edge_vertex[prev.vertex];
			int xn = ring.edge_vertex[next.vertex];
			LocalVector<PMCorner> loop;
			for (uint32_t k = 0; k < cs.size(); k++) {
				if (int(k) != c) {
					loop.push_back(cs[k]);
					continue;
				}
				PMCorner a = _ring_corner(this, cs[c], prev, xp);
				PMCorner b = _ring_corner(this, cs[c], next, xn);
				a.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				b.edge_smoothing = cs[c].edge_smoothing;
				loop.push_back(a);
				loop.push_back(b);
			}
			_set_face_loop(this, f, loop);
			if (xn != xp) {
				cap_next[xn] = xp;
				cap_ends.insert(xp);
			}
		}
		// Chain the cap edges; an open fan starts where no edge leads in.
		int start = -1;
		for (const KeyValue<int, int> &kv : cap_next) {
			if (!cap_ends.has(kv.key)) {
				start = kv.key;
				break;
			}
		}
		if (start < 0 && !cap_next.is_empty()) {
			start = cap_next.begin()->key;
		}
		Vector<int> cap;
		int cur = start;
		while (cur >= 0 && cap.size() <= int(cap_next.size())) {
			cap.push_back(cur);
			const int *next = cap_next.getptr(cur);
			if (!next || *next == start) {
				break; // End of an open chain, or back at the start of a closed one.
			}
			cur = *next;
		}
		if (cap.size() >= 3) {
			PMFace face;
			face.material = material;
			for (int cv : cap) {
				PMCorner k;
				k.vertex = cv;
				face.corners.push_back(k);
			}
			faces.push_back(face);
			new_faces.push_back(faces.size() - 1);
		}
		for (int nv : ring.new_vertices) {
			new_vertices.push_back(nv);
		}
	}
	texture_align_to_grid(new_faces);
	_remove_empty_faces(this);
	LocalVector<int> remap = _compact_vertices(this);
	if (r_new_vertices) {
		r_new_vertices->clear();
		for (int nv : new_vertices) {
			if (nv < int(remap.size()) && remap[nv] >= 0) {
				r_new_vertices->push_back(remap[nv]);
			}
		}
	}
	changed();
	return success && !new_vertices.is_empty();
}

// Ported from s&box PolygonMesh.cs ExtendOrExtrudeVertices, ExtrudeVertex and
// HalfEdgeMesh.ExtendVertices. Border vertices with two open edges are extended: pairs joined by
// an open edge extend that edge by p_offset, single ones get a quad across their corner whose
// new vertex sits p_offset outward. Other vertices are extruded: a ring of new vertices is cut
// p_base_width along each edge and the vertex moves p_offset along its average normal, raising a
// spike. r_new_vertices receives the moved tips and the new border vertices.
bool PolygonMesh::extrude_vertices(const Vector<int> &p_vertices, real_t p_offset, real_t p_base_width, Vector<int> *r_new_vertices) {
	LocalVector<int> to_extend;
	LocalVector<int> to_extrude;
	HashSet<int> seen;
	for (int v : p_vertices) {
		if (v < 0 || v >= int(vertices.size()) || seen.has(v)) {
			continue;
		}
		seen.insert(v);
		int open = 0;
		for (const Vector2i &e : get_vertex_edges(v)) {
			open += is_edge_open(e) ? 1 : 0;
		}
		if (open == 2) {
			to_extend.push_back(v);
		} else {
			to_extrude.push_back(v);
		}
	}
	Vector<int> result;
	bool any = false;
	LocalVector<Vector3> normals;
	for (int v : to_extrude) {
		Vector3 normal;
		for (int f : get_vertex_faces(v)) {
			normal += get_face_normal(f);
		}
		normals.push_back(normal.length() > CMP_EPSILON ? normal.normalized() : Vector3());
	}

	if (!to_extend.is_empty()) {
		HashSet<int> extend_set;
		for (int v : to_extend) {
			extend_set.insert(v);
		}
		// Open edges between two extended vertices are extended as edges.
		Vector<Vector2i> edges;
		HashSet<int> in_edge;
		for (int v : to_extend) {
			for (const Vector2i &e : get_vertex_edges(v)) {
				int other = e.x == v ? e.y : e.x;
				if (extend_set.has(other) && is_edge_open(e) && !edges.has(e)) {
					edges.push_back(e);
					in_edge.insert(v);
					in_edge.insert(other);
				}
			}
		}
		// Single border vertices: a quad across the corner.
		struct CornerQuad {
			int prev;
			int vertex;
			int next;
			int face;
			Vector3 position;
		};
		LocalVector<CornerQuad> quads;
		for (int v : to_extend) {
			if (in_edge.has(v)) {
				continue;
			}
			int into = -1; // Open half-edge into v: a -> v.
			int out = -1; // Open half-edge out of v: v -> b.
			int face = -1;
			int out_face = -1;
			for (const Vector2i &e : get_vertex_edges(v)) {
				OpenHalfEdge he;
				if (!_find_open_half_edge(this, e, he)) {
					continue;
				}
				if (he.to == v) {
					into = he.from;
					face = he.face;
				} else {
					out = he.to;
					out_face = he.face;
				}
			}
			if (into < 0 || out < 0) {
				continue;
			}
			Vector3 origin = vertices[v];
			Vector3 dir = -((vertices[into] - origin).normalized() + (vertices[out] - origin).normalized());
			// The bisector points away from the face only at convex corners. At a reflex corner it
			// points into the face, so orient it by the outward sides of the two open edges.
			Vector3 outward = _outward_direction(this, face, into, v) + _outward_direction(this, out_face, v, out);
			if (dir.length() < 0.01) {
				dir = _outward_direction(this, face, into, out);
			} else if (dir.dot(outward) < 0) {
				dir = -dir;
			}
			quads.push_back({ into, v, out, face, origin + dir.normalized() * p_offset });
		}
		if (!edges.is_empty()) {
			Vector<Vector2i> new_edges;
			if (extend_edges(edges, p_offset, &new_edges)) {
				any = true;
				for (const Vector2i &e : new_edges) {
					if (!result.has(e.x)) {
						result.push_back(e.x);
					}
					if (!result.has(e.y)) {
						result.push_back(e.y);
					}
				}
			}
		}
		Vector<int> new_faces;
		for (const CornerQuad &q : quads) {
			vertices.push_back(q.position);
			int nv = vertices.size() - 1;
			// The new face lies across the two open edges: it contains out -> v and v -> into.
			PMFace face;
			face.material = faces[q.face].material;
			int loop[4] = { q.next, q.vertex, q.prev, nv };
			for (int k : loop) {
				PMCorner c;
				c.vertex = k;
				face.corners.push_back(c);
			}
			faces.push_back(face);
			new_faces.push_back(faces.size() - 1);
			result.push_back(nv);
			any = true;
		}
		texture_align_to_grid(new_faces);
	}

	for (uint32_t e = 0; e < to_extrude.size(); e++) {
		int v = to_extrude[e];
		const Vector3 &normal = normals[e];
		Vector<int> tips;
		if (p_base_width > 0) {
			VertexRing ring;
			uint32_t vertex_count = vertices.size();
			if (!_build_vertex_ring(this, v, p_base_width, 0.5, ring)) {
				vertices.resize(vertex_count);
				continue;
			}
			for (uint32_t i = 0; i < ring.faces.size(); i++) {
				int f = ring.faces[i];
				const LocalVector<PMCorner> cs(faces[f].corners);
				int c = ring.corners[i];
				const PMCorner &prev = cs[(c + cs.size() - 1) % cs.size()];
				const PMCorner &next = cs[(c + 1) % cs.size()];
				PMCorner a = _ring_corner(this, cs[c], prev, ring.edge_vertex[prev.vertex]);
				PMCorner b = _ring_corner(this, cs[c], next, ring.edge_vertex[next.vertex]);
				a.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				LocalVector<PMCorner> loop;
				for (uint32_t k = 0; k < cs.size(); k++) {
					if (int(k) != c) {
						loop.push_back(cs[k]);
						continue;
					}
					loop.push_back(a);
					loop.push_back(b);
				}
				// The cut-off corner keeps the face's winding: a -> v -> b.
				PMFace tip;
				tip.material = faces[f].material;
				PMCorner tv = cs[c];
				tv.edge_smoothing = cs[c].edge_smoothing;
				PMCorner tb = b;
				tb.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				PMCorner ta = a;
				ta.edge_smoothing = prev.edge_smoothing;
				tip.corners.push_back(ta);
				tip.corners.push_back(tv);
				tip.corners.push_back(tb);
				_set_face_loop(this, f, loop);
				if (ta.vertex != tv.vertex && tb.vertex != tv.vertex && ta.vertex != tb.vertex) {
					faces.push_back(tip);
					tips.push_back(faces.size() - 1);
				}
			}
		}
		vertices[v] += normal * p_offset;
		texture_align_to_grid(tips);
		result.push_back(v);
		any = true;
	}

	_remove_empty_faces(this);
	LocalVector<int> remap = _compact_vertices(this);
	if (r_new_vertices) {
		r_new_vertices->clear();
		for (int v : result) {
			if (v < int(remap.size()) && remap[v] >= 0) {
				r_new_vertices->push_back(remap[v]);
			}
		}
	}
	changed();
	return any;
}

// s&box VertexTool snapping: round positions to the grid. All vertices when the list is empty.
void PolygonMesh::snap_vertices(const Vector<int> &p_vertices, real_t p_grid) {
	if (p_grid <= 0) {
		return;
	}
	Vector3 step(p_grid, p_grid, p_grid);
	if (p_vertices.is_empty()) {
		for (Vector3 &v : vertices) {
			v = v.snapped(step);
		}
	} else {
		for (int v : p_vertices) {
			if (v >= 0 && v < int(vertices.size())) {
				vertices[v] = vertices[v].snapped(step);
			}
		}
	}
	changed();
}

// ---------------------------------------------------------------------------
// Edge operations

// Ported from s&box PolygonMesh.cs AddVertexToEdge: every face using the edge gets the new
// corner, with its attributes interpolated along the edge. p_t runs from p_edge.x to p_edge.y.
int PolygonMesh::split_edge(const Vector2i &p_edge, real_t p_t) {
	ERR_FAIL_INDEX_V(p_edge.x, int(vertices.size()), -1);
	ERR_FAIL_INDEX_V(p_edge.y, int(vertices.size()), -1);
	if (p_edge.x == p_edge.y) {
		return -1;
	}
	int nv = vertices.size();
	bool found = false;
	for (PMFace &f : faces) {
		LocalVector<PMCorner> &cs = f.corners;
		for (int i = int(cs.size()) - 1; i >= 0; i--) {
			const PMCorner &a = cs[i];
			const PMCorner &b = cs[(i + 1) % cs.size()];
			real_t t;
			if (a.vertex == p_edge.x && b.vertex == p_edge.y) {
				t = p_t;
			} else if (a.vertex == p_edge.y && b.vertex == p_edge.x) {
				t = 1.0 - p_t;
			} else {
				continue;
			}
			PMCorner c = _corner_lerp(a, b, t);
			c.vertex = nv;
			c.edge_smoothing = a.edge_smoothing;
			cs.insert(i + 1, c);
			found = true;
		}
	}
	if (!found) {
		return -1;
	}
	vertices.push_back(vertices[p_edge.x].lerp(vertices[p_edge.y], p_t));
	changed();
	return nv;
}

// Each edge gets p_cuts evenly spaced vertices (s&box EdgeArchTool SubdivideEdge, applied to
// any edge). Returns the new vertices, per edge from p_edge.x to p_edge.y.
Vector<int> PolygonMesh::split_edges(const Vector<Vector2i> &p_edges, int p_cuts) {
	Vector<int> r;
	int cuts = MAX(p_cuts, 1);
	for (const Vector2i &e : p_edges) {
		int start = e.x;
		for (int i = 0; i < cuts; i++) {
			// Each cut is a fraction of what is left of the edge.
			int v = split_edge(Vector2i(start, e.y), 1.0 / real_t(cuts - i + 1));
			if (v < 0) {
				break;
			}
			r.push_back(v);
			start = v;
		}
	}
	return r;
}

// Ported from s&box PolygonMesh.cs ConnectEdges: edges that share a face with another selected
// edge get a midpoint, then every pair of midpoints sharing a face is connected.
bool PolygonMesh::connect_edges(const Vector<Vector2i> &p_edges, Vector<Vector2i> *r_new_edges) {
	if (p_edges.size() < 2) {
		return false;
	}
	Vector<Vector2i> to_cut;
	for (int i = 0; i < p_edges.size(); i++) {
		Vector2i ei = make_edge(p_edges[i].x, p_edges[i].y);
		if (!has_edge(ei) || to_cut.has(ei)) {
			continue;
		}
		Vector<int> fi = get_edge_faces(ei);
		for (int j = 0; j < p_edges.size(); j++) {
			if (j == i || make_edge(p_edges[j].x, p_edges[j].y) == ei) {
				continue;
			}
			bool shared = false;
			for (int f : get_edge_faces(p_edges[j])) {
				if (fi.has(f)) {
					shared = true;
					break;
				}
			}
			if (shared) {
				to_cut.push_back(ei);
				break;
			}
		}
	}
	if (to_cut.is_empty()) {
		return false;
	}
	// Splitting changes the mesh before we know whether any cut connects; keep a copy so a
	// failed call leaves the mesh unchanged.
	Dictionary backup = get_data();
	Vector<int> midpoints;
	for (const Vector2i &e : to_cut) {
		int v = split_edge(e, 0.5);
		if (v >= 0) {
			midpoints.push_back(v);
		}
	}
	bool connected = false;
	for (int i = 0; i < midpoints.size(); i++) {
		for (int j = i + 1; j < midpoints.size(); j++) {
			if (connect_vertices(midpoints[i], midpoints[j])) {
				connected = true;
				if (r_new_edges) {
					r_new_edges->push_back(make_edge(midpoints[i], midpoints[j]));
				}
			}
		}
	}
	if (!connected) {
		set_data(backup);
	}
	return connected;
}

// Ported from s&box PolygonMesh.cs CollapseEdges: connected edges form islands, each island
// collapses to the average of its vertices.
void PolygonMesh::collapse_edges(const Vector<Vector2i> &p_edges) {
	HashMap<int, int> parent;
	auto root = [&](int p_v) {
		int r = p_v;
		while (parent[r] != r) {
			r = parent[r];
		}
		while (parent[p_v] != r) {
			int next = parent[p_v];
			parent[p_v] = r;
			p_v = next;
		}
		return r;
	};
	LocalVector<int> order;
	for (const Vector2i &e : p_edges) {
		if (!has_edge(e)) {
			continue;
		}
		for (int v : { e.x, e.y }) {
			if (!parent.has(v)) {
				parent[v] = v;
				order.push_back(v);
			}
		}
		int a = root(e.x);
		int b = root(e.y);
		if (a != b) {
			parent[b] = a;
		}
	}
	HashMap<int, int> group_of;
	LocalVector<LocalVector<int>> groups;
	for (int v : order) {
		int r = root(v);
		int *g = group_of.getptr(r);
		if (!g) {
			group_of[r] = groups.size();
			groups.push_back(LocalVector<int>());
			g = group_of.getptr(r);
		}
		groups[*g].push_back(v);
	}
	if (groups.is_empty()) {
		return;
	}
	LocalVector<Vector3> positions;
	for (const LocalVector<int> &group : groups) {
		Vector3 sum;
		for (int v : group) {
			sum += vertices[v];
		}
		positions.push_back(sum / group.size());
	}
	if (_merge_groups(this, groups, positions) == 0) {
		return;
	}
	_remove_empty_faces(this);
	_compact_vertices(this);
	changed();
}

namespace {

// Removes a vertex that sits between exactly two collinear edges (s&box RemoveColinearVertex).
void _remove_collinear_vertex(PolygonMesh *p_mesh, int p_vertex, real_t p_angle_degrees) {
	HashSet<int> neighbors;
	for (const PMFace &f : p_mesh->faces) {
		const LocalVector<PMCorner> &cs = f.corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			if (cs[i].vertex == p_vertex) {
				neighbors.insert(cs[(i + 1) % cs.size()].vertex);
				neighbors.insert(cs[(i + cs.size() - 1) % cs.size()].vertex);
			}
		}
	}
	if (neighbors.size() != 2) {
		return;
	}
	HashSet<int>::Iterator it = neighbors.begin();
	int a = *it;
	++it;
	int b = *it;
	const Vector3 &v = p_mesh->vertices[p_vertex];
	Vector3 da = (p_mesh->vertices[a] - v).normalized();
	Vector3 db = (p_mesh->vertices[b] - v).normalized();
	if (da.dot(db) > -Math::cos(Math::deg_to_rad(p_angle_degrees))) {
		return;
	}
	for (const PMFace &f : p_mesh->faces) {
		if (f.corners.size() <= 3 && _face_has_vertex(f, p_vertex)) {
			return;
		}
	}
	for (PMFace &f : p_mesh->faces) {
		for (int i = int(f.corners.size()) - 1; i >= 0; i--) {
			if (f.corners[i].vertex == p_vertex) {
				f.corners.remove_at(i);
			}
		}
	}
}

} // namespace

// Ported from s&box PolygonMesh.cs DissolveEdges (HalfEdgeMesh.DissolveEdge, colinear vertex
// removal): the faces on either side of each edge merge, and endpoints left between two
// collinear edges are removed. Open edges are skipped.
void PolygonMesh::dissolve_edges(const Vector<Vector2i> &p_edges) {
	bool any = false;
	LocalVector<int> endpoints;
	for (const Vector2i &e : p_edges) {
		int a = e.x;
		int b = e.y;
		int f1 = -1, i1 = -1, f2 = -1, i2 = -1;
		int uses = 0;
		for (uint32_t f = 0; f < faces.size(); f++) {
			int c = _find_half_edge_corner(faces[f], a, b);
			if (c >= 0) {
				f1 = f;
				i1 = c;
				uses++;
			}
			c = _find_half_edge_corner(faces[f], b, a);
			if (c >= 0) {
				f2 = f;
				i2 = c;
				uses++;
			}
		}
		if (uses != 2 || f1 < 0 || f2 < 0 || f1 == f2) {
			continue;
		}
		const LocalVector<PMCorner> c1(faces[f1].corners);
		const LocalVector<PMCorner> c2(faces[f2].corners);
		int n1 = c1.size();
		int n2 = c2.size();
		FaceUVMap map = _face_uv_map(vertices, faces[f1]);
		bool coplanar = get_face_normal(f1).dot(get_face_normal(f2)) > 0.999;
		// f1: b ... a (all its corners from after a -> b); f2: a ... b, without its ends.
		LocalVector<PMCorner> merged;
		for (int k = 0; k < n1; k++) {
			merged.push_back(c1[(i1 + 1 + k) % n1]);
		}
		merged[merged.size() - 1].edge_smoothing = c2[(i2 + 1) % n2].edge_smoothing;
		for (int k = 1; k < n2 - 1; k++) {
			PMCorner c = c2[(i2 + 1 + k) % n2];
			if (coplanar) {
				c.uv = map.eval(vertices[c.vertex]);
			}
			merged.push_back(c);
		}
		faces[f2].corners.clear();
		_set_face_loop(this, f1, merged);
		endpoints.push_back(a);
		endpoints.push_back(b);
		any = true;
	}
	if (!any) {
		return;
	}
	for (int v : endpoints) {
		_remove_collinear_vertex(this, v, 5.0);
	}
	_remove_empty_faces(this);
	_compact_vertices(this);
	changed();
}

// ---------------------------------------------------------------------------
// Bevel
//
// Faithful in spirit to s&box PolygonMesh.Bevel.cs BevelEdges: every face beside a beveled edge
// is pulled back by p_distance, and the gap is spanned by a strip of p_segments rows whose
// cross-section is straight (linear) or a quarter ellipse tangent to both faces (round, exact
// circle on right angles). Around each endpoint the faces are walked in order and split into
// sectors by the beveled edges:
// - a sector of one face gets the point where both offset lines meet inside it,
// - a sector of two faces gets a point sliding along the edge between them,
// - a longer sector gets a point on its first and last edge and keeps the original vertex.
// With one beveled edge at a vertex of three faces (a box corner) the middle face takes the
// strip's profile into its outline, as Hammer and s&box do. Where three or more beveled edges
// meet, or the original vertex is kept, the remaining hole is capped with a polygon (a fan
// around a center on the rounded surface for round multi-segment bevels).
// Limits: only edges with exactly two faces are beveled, and every endpoint must have a closed,
// manifold fan of faces (no border vertices); a vertex with a single beveled edge needs at least
// three faces. The distance is not clamped against the faces' size beyond keeping sliding points
// inside their edge, so very large distances can fold geometry.

namespace {

struct BevelFan {
	int vertex = -1;
	LocalVector<int> faces; // f_0 .. f_n-1 in rotational order.
	LocalVector<int> out_vertex; // E_i = (vertex, out_vertex[i]) lies between f_i and f_i+1.
	LocalVector<bool> beveled;
};

bool _build_bevel_fan(const PolygonMesh *p_mesh, int p_vertex, const HashSet<uint64_t> &p_bevel_edges, BevelFan &r_fan) {
	r_fan.vertex = p_vertex;
	LocalVector<int> fs;
	LocalVector<int> prev_v;
	LocalVector<int> next_v;
	HashMap<int, int> by_prev;
	for (int f : p_mesh->get_vertex_faces(p_vertex)) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		int corner = -1;
		for (uint32_t i = 0; i < cs.size(); i++) {
			if (cs[i].vertex == p_vertex) {
				if (corner >= 0) {
					return false;
				}
				corner = i;
			}
		}
		if (corner < 0) {
			continue;
		}
		int p = cs[(corner + cs.size() - 1) % cs.size()].vertex;
		int n = cs[(corner + 1) % cs.size()].vertex;
		if (by_prev.has(p)) {
			return false;
		}
		by_prev[p] = fs.size();
		fs.push_back(f);
		prev_v.push_back(p);
		next_v.push_back(n);
	}
	if (fs.size() < 2) {
		return false;
	}
	int cur = 0;
	for (uint32_t step = 0; step < fs.size(); step++) {
		r_fan.faces.push_back(fs[cur]);
		r_fan.out_vertex.push_back(next_v[cur]);
		r_fan.beveled.push_back(p_bevel_edges.has(PolygonMesh::edge_key(p_vertex, next_v[cur])));
		const int *next = by_prev.getptr(next_v[cur]);
		if (!next) {
			return false; // Open fan.
		}
		if (*next == 0) {
			return step == fs.size() - 1;
		}
		cur = *next;
	}
	return false;
}

struct BevelBuilder {
	HashMap<uint64_t, real_t> edge_offsets;

	real_t offset(int p_a, int p_b) const {
		const real_t *value = edge_offsets.getptr(PolygonMesh::edge_key(p_a, p_b));
		return value ? *value : distance;
	}

	PolygonMesh *mesh = nullptr;
	real_t distance = 0;
	int segments = 1;
	bool round = false;
	int base = 0; // First new vertex index.
	LocalVector<Vector3> positions; // New vertices.
	LocalVector<int> owner; // Bevel vertex each new vertex belongs to.
	HashMap<uint64_t, LocalVector<int>> replacement; // (vertex, face) -> corner vertices.
	HashMap<uint64_t, int> side; // (vertex, face) -> point that replaces the vertex in that face.
	HashMap<String, LocalVector<int>> profiles; // Intermediate profile vertices, low id -> high id.
	HashSet<int> kept; // Bevel vertices that stay in the mesh.
	HashSet<int> project_profiles; // Vertices where three or more beveled edges meet.
	HashMap<int, Vector3> cap_centres;

	int add_vertex(const Vector3 &p_position, int p_owner) {
		positions.push_back(p_position);
		owner.push_back(p_owner);
		return base + positions.size() - 1;
	}

	Vector3 position(int p_vertex) const {
		return p_vertex >= base ? positions[p_vertex - base] : mesh->vertices[p_vertex];
	}

	// The profile at bevel vertex p_vertex from point p_from to point p_to (inclusive), for the
	// beveled edge towards p_edge_other. The round profile is the quarter ellipse inscribed in the
	// parallelogram spanned by the two points and a corner point: the original vertex where one or
	// two beveled edges meet (exact on the miter of two right-angled roundings), else the point of
	// the edge level with the profile (exact for a rounding ending in a corner cap).
	LocalVector<int> profile(int p_vertex, int p_from, int p_to, int p_edge_other) {
		LocalVector<int> chain;
		int lo = MIN(p_from, p_to);
		int hi = MAX(p_from, p_to);
		String key = itos(p_vertex) + ":" + itos(lo) + ":" + itos(hi);
		LocalVector<int> *mid = profiles.getptr(key);
		if (!mid) {
			LocalVector<int> created;
			Vector3 p0 = position(lo);
			Vector3 p1 = position(hi);
			Vector3 v = mesh->vertices[p_vertex];
			if (p_edge_other >= 0 && project_profiles.has(p_vertex)) {
				Vector3 dir = (mesh->vertices[p_edge_other] - v).normalized();
				v += dir * dir.dot((p0 + p1) * 0.5 - v);
			}
			Vector3 c = p0 + p1 - v;
			for (int k = 1; k < segments; k++) {
				real_t t = real_t(k) / segments;
				Vector3 p;
				if (round) {
					real_t a = t * Math::PI * 0.5;
					p = c + (p0 - c) * Math::cos(a) + (p1 - c) * Math::sin(a);
				} else {
					p = p0.lerp(p1, t);
				}
				created.push_back(add_vertex(p, p_vertex));
			}
			profiles[key] = created;
			mid = profiles.getptr(key);
		}
		chain.push_back(p_from);
		if (p_from == lo) {
			for (int id : *mid) {
				chain.push_back(id);
			}
		} else {
			for (int i = int(mid->size()) - 1; i >= 0; i--) {
				chain.push_back((*mid)[i]);
			}
		}
		chain.push_back(p_to);
		return chain;
	}

	Vector3 edge_direction(int p_vertex, int p_other) const {
		return (mesh->vertices[p_other] - mesh->vertices[p_vertex]).normalized();
	}

	// Distance along edge (v, p_slide) that keeps p_distance from the line of edge (v, p_edge).
	bool slide_distance(int p_vertex, int p_slide, int p_edge, const HashSet<int> &p_bevel_vertices, real_t &r_distance) const {
		Vector3 us = edge_direction(p_vertex, p_slide);
		Vector3 ue = edge_direction(p_vertex, p_edge);
		real_t s = us.cross(ue).length();
		if (s < 0.05) {
			return false;
		}
		real_t len = mesh->vertices[p_vertex].distance_to(mesh->vertices[p_slide]);
		real_t limit = len * (p_bevel_vertices.has(p_slide) ? 0.45 : 0.95);
		r_distance = MIN(offset(p_vertex, p_edge) / s, limit);
		return true;
	}
};

uint64_t _vf_key(int p_vertex, int p_face) {
	return _pair_key(p_vertex, p_face);
}

bool _bevel_plan_vertex(BevelBuilder &b, const BevelFan &p_fan, const HashSet<int> &p_bevel_vertices) {
	int v = p_fan.vertex;
	int n = p_fan.faces.size();
	LocalVector<int> bev;
	for (int i = 0; i < n; i++) {
		if (p_fan.beveled[i]) {
			bev.push_back(i);
		}
	}
	int k = bev.size();
	if (k == 0) {
		return false;
	}
	if (k >= 3) {
		b.project_profiles.insert(v);
	}
	Vector3 origin = b.mesh->vertices[v];
	bool all_single = true;
	Vector3 side_sum;
	for (int s = 0; s < k; s++) {
		int i = bev[s];
		int j = bev[(s + 1) % k];
		int m = (j - i + n) % n;
		if (m == 0) {
			m = n;
		}
		auto face_at = [&](int p_offset) { return p_fan.faces[(i + p_offset) % n]; };
		auto edge_at = [&](int p_offset) { return p_fan.out_vertex[(i + p_offset) % n]; };
		int ei = edge_at(0);
		int ej = edge_at(m);
		if (m == 1) {
			Vector3 ui = b.edge_direction(v, ei);
			Vector3 uj = b.edge_direction(v, ej);
			real_t s_angle = ui.cross(uj).length();
			if (s_angle < 0.05) {
				return false;
			}
			// Moving along either edge sets the inset from the other edge.
			int p = b.add_vertex(origin + (ui * b.offset(v, ej) + uj * b.offset(v, ei)) / s_angle, v);
			int f = face_at(1);
			b.replacement[_vf_key(v, f)] = LocalVector<int>({ p });
			b.side[_vf_key(v, f)] = p;
			side_sum += b.position(p) - origin;
		} else if (m == 2) {
			if (k == 1) {
				return false;
			}
			int x = edge_at(1);
			real_t da, db;
			if (!b.slide_distance(v, x, ei, p_bevel_vertices, da) || !b.slide_distance(v, x, ej, p_bevel_vertices, db)) {
				return false;
			}
			int p = b.add_vertex(origin + b.edge_direction(v, x) * ((da + db) * 0.5), v);
			for (int o = 1; o <= 2; o++) {
				b.replacement[_vf_key(v, face_at(o))] = LocalVector<int>({ p });
				b.side[_vf_key(v, face_at(o))] = p;
			}
			all_single = false;
		} else {
			int x_first = edge_at(1);
			int x_last = edge_at(m - 1);
			real_t da, db;
			if (!b.slide_distance(v, x_first, ei, p_bevel_vertices, da) || !b.slide_distance(v, x_last, ej, p_bevel_vertices, db)) {
				return false;
			}
			int s_first = b.add_vertex(origin + b.edge_direction(v, x_first) * da, v);
			int s_last = b.add_vertex(origin + b.edge_direction(v, x_last) * db, v);
			b.replacement[_vf_key(v, face_at(1))] = LocalVector<int>({ s_first });
			b.side[_vf_key(v, face_at(1))] = s_first;
			b.replacement[_vf_key(v, face_at(m))] = LocalVector<int>({ s_last });
			b.side[_vf_key(v, face_at(m))] = s_last;
			if (k == 1 && m == 3) {
				// Box corner: the middle face takes the whole profile.
				b.replacement[_vf_key(v, face_at(2))] = b.profile(v, s_first, s_last, -1);
			} else if (m == 3) {
				b.replacement[_vf_key(v, face_at(2))] = LocalVector<int>({ s_first, v, s_last });
				b.kept.insert(v);
			} else {
				b.replacement[_vf_key(v, face_at(2))] = LocalVector<int>({ s_first, v });
				b.replacement[_vf_key(v, face_at(m - 1))] = LocalVector<int>({ v, s_last });
				b.kept.insert(v);
			}
			all_single = false;
		}
	}
	// Center for a rounded corner cap where three or more single-face sectors meet: on the
	// sphere-like surface through the side points (exact for right-angled corners).
	if (b.round && b.segments > 1 && k >= 3 && all_single) {
		Vector3 center = origin + side_sum / real_t(k - 1);
		real_t radius = 0;
		for (int s = 0; s < k; s++) {
			int f = p_fan.faces[(bev[s] + 1) % n];
			radius += b.position(b.side[_vf_key(v, f)]).distance_to(center);
		}
		radius /= k;
		Vector3 dir = origin - center;
		if (dir.length() > CMP_EPSILON) {
			b.cap_centres[v] = center + dir.normalized() * radius;
		}
	}
	return true;
}

} // namespace

bool PolygonMesh::bevel_edges(const Vector<Vector2i> &p_edges, real_t p_distance, int p_segments, BevelShape p_shape, Vector<int> *r_new_faces) {
	return bevel_edges(p_edges, p_distance, p_segments, p_shape, r_new_faces, false);
}

bool PolygonMesh::bevel_edges(const Vector<Vector2i> &p_edges, real_t p_distance, int p_segments, BevelShape p_shape, Vector<int> *r_new_faces, bool p_measure_width) {
	if (p_distance <= 0 || p_edges.is_empty()) {
		return false;
	}
	struct BevelEdge {
		int a;
		int b;
		int f1; // Has a -> b.
		int f2; // Has b -> a.
	};
	LocalVector<BevelEdge> edges;
	HashSet<uint64_t> bevel_set;
	HashSet<int> bevel_vertices;
	LocalVector<int> vertex_order;
	for (const Vector2i &e : p_edges) {
		uint64_t key = edge_key(e.x, e.y);
		if (bevel_set.has(key)) {
			continue;
		}
		const LocalVector<HalfEdge> *hes = get_edge_half_edges(e);
		if (!hes || hes->size() != 2 || (*hes)[0].face == (*hes)[1].face) {
			continue;
		}
		Vector2i h0 = get_half_edge_vertices((*hes)[0]);
		Vector2i h1 = get_half_edge_vertices((*hes)[1]);
		if (h0.x != h1.y || h0.y != h1.x) {
			continue;
		}
		bevel_set.insert(key);
		edges.push_back({ h0.x, h0.y, (*hes)[0].face, (*hes)[1].face });
		for (int v : { h0.x, h0.y }) {
			if (!bevel_vertices.has(v)) {
				bevel_vertices.insert(v);
				vertex_order.push_back(v);
			}
		}
	}
	if (edges.is_empty()) {
		return false;
	}

	BevelBuilder b;
	b.mesh = this;
	b.distance = p_distance;
	if (p_measure_width) {
		// s&box PolygonMesh.Bevel.cs (41ce7bed): a unit inset on both sides
		// spans the length of the sum of the two adjacent unit normals.
		for (const BevelEdge &edge : edges) {
			const real_t span = (get_face_normal(edge.f1) + get_face_normal(edge.f2)).length();
			if (span > 0.0001) {
				b.edge_offsets[edge_key(edge.a, edge.b)] = p_distance / span;
			}
		}
	}
	b.segments = CLAMP(p_segments, 1, 64);
	b.round = p_shape == BEVEL_SHAPE_ROUND;
	b.base = vertices.size();
	for (int v : vertex_order) {
		BevelFan fan;
		if (!_build_bevel_fan(this, v, bevel_set, fan)) {
			return false;
		}
		if (!_bevel_plan_vertex(b, fan, bevel_vertices)) {
			return false;
		}
	}

	// Strip rows, from the f1 side to the f2 side at both ends.
	struct StripRow {
		LocalVector<int> loop;
		int material;
	};
	LocalVector<StripRow> strips;
	for (const BevelEdge &e : edges) {
		const int *a1 = b.side.getptr(_vf_key(e.a, e.f1));
		const int *a2 = b.side.getptr(_vf_key(e.a, e.f2));
		const int *b1 = b.side.getptr(_vf_key(e.b, e.f1));
		const int *b2 = b.side.getptr(_vf_key(e.b, e.f2));
		if (!a1 || !a2 || !b1 || !b2 || *a1 == *a2 || *b1 == *b2) {
			return false;
		}
		LocalVector<int> pa = b.profile(e.a, *a1, *a2, e.b);
		LocalVector<int> pb = b.profile(e.b, *b1, *b2, e.a);
		for (int k = 0; k < b.segments; k++) {
			StripRow row;
			row.loop = LocalVector<int>({ pa[k], pa[k + 1], pb[k + 1], pb[k] });
			row.material = faces[e.f1].material;
			strips.push_back(row);
		}
	}

	// Commit: new vertices, rebuilt faces, strips, caps.
	LocalVector<Vector3> old_vertices(vertices);
	for (const Vector3 &p : b.positions) {
		vertices.push_back(p);
	}
	LocalVector<PMFace> old_faces(faces);
	faces.clear();
	for (uint32_t f = 0; f < old_faces.size(); f++) {
		const PMFace &face = old_faces[f];
		LocalVector<PMCorner> loop;
		FaceUVMap map;
		bool have_map = false;
		for (const PMCorner &c : face.corners) {
			const LocalVector<int> *rep = bevel_vertices.has(c.vertex) ? b.replacement.getptr(_vf_key(c.vertex, f)) : nullptr;
			if (!rep) {
				loop.push_back(c);
				continue;
			}
			if (!have_map) {
				map = _face_uv_map(old_vertices, face);
				have_map = true;
			}
			for (uint32_t i = 0; i < rep->size(); i++) {
				int id = (*rep)[i];
				PMCorner nc = c;
				if (id != c.vertex) {
					nc.vertex = id;
					nc.uv = map.eval(vertices[id]);
				}
				nc.edge_smoothing = i + 1 == rep->size() ? c.edge_smoothing : uint8_t(EDGE_SMOOTHING_DEFAULT);
				loop.push_back(nc);
			}
		}
		LocalVector<LocalVector<PMCorner>> loops;
		_clean_loop(loop, loops);
		for (const LocalVector<PMCorner> &l : loops) {
			PMFace nf;
			nf.material = face.material;
			nf.corners = l;
			faces.push_back(nf);
		}
	}
	Vector<int> new_faces;
	for (const StripRow &row : strips) {
		LocalVector<PMCorner> loop;
		for (int id : row.loop) {
			PMCorner c;
			c.vertex = id;
			loop.push_back(c);
		}
		LocalVector<LocalVector<PMCorner>> loops;
		_clean_loop(loop, loops);
		for (const LocalVector<PMCorner> &l : loops) {
			PMFace nf;
			nf.material = row.material;
			nf.corners = l;
			faces.push_back(nf);
			new_faces.push_back(faces.size() - 1);
		}
	}

	// Caps: open half-edges between points of the same bevel vertex form the holes left where
	// several strips meet.
	auto owner_of = [&](int p_vertex) {
		if (p_vertex >= b.base) {
			return b.owner[p_vertex - b.base];
		}
		return b.kept.has(p_vertex) ? p_vertex : -1;
	};
	HashSet<uint64_t> directed;
	for (const PMFace &f : faces) {
		for (uint32_t i = 0; i < f.corners.size(); i++) {
			directed.insert(_dkey(f.corners[i].vertex, f.corners[(i + 1) % f.corners.size()].vertex));
		}
	}
	HashMap<int, HashMap<int, int>> holes; // Owner -> (from -> to).
	HashMap<int, int> strip_material; // Hole half-edge start -> material of the strip face it belongs to.
	HashSet<int> strip_faces;
	for (int f : new_faces) {
		strip_faces.insert(f);
	}
	for (uint32_t fi = 0; fi < faces.size(); fi++) {
		const PMFace &f = faces[fi];
		for (uint32_t i = 0; i < f.corners.size(); i++) {
			int from = f.corners[i].vertex;
			int to = f.corners[(i + 1) % f.corners.size()].vertex;
			int o = owner_of(from);
			if (o < 0 || o != owner_of(to) || directed.has(_dkey(to, from))) {
				continue;
			}
			holes[o][from] = to;
			if (strip_faces.has(fi)) {
				strip_material[from] = f.material;
			}
		}
	}
	for (KeyValue<int, HashMap<int, int>> &kv : holes) {
		HashMap<int, int> &next = kv.value;
		HashSet<int> used;
		for (const KeyValue<int, int> &start : next) {
			if (used.has(start.key)) {
				continue;
			}
			LocalVector<int> loop;
			int cur = start.key;
			while (!used.has(cur)) {
				used.insert(cur);
				loop.push_back(cur);
				const int *to = next.getptr(cur);
				if (!to) {
					break;
				}
				cur = *to;
			}
			if (cur != start.key || loop.size() < 3) {
				continue;
			}
			// The cap runs against the hole's half-edges.
			loop.reverse();
			// A cap takes the material of the strip it closes, as s&box does (PolygonMesh.Bevel.cs).
			int material = faces[new_faces.is_empty() ? 0 : new_faces[0]].material;
			for (int from : loop) {
				if (const int *m = strip_material.getptr(from)) {
					material = *m;
					break;
				}
			}
			const Vector3 *center = b.cap_centres.getptr(kv.key);
			if (center && loop.size() > 4) {
				vertices.push_back(*center);
				int cv = vertices.size() - 1;
				for (uint32_t i = 0; i < loop.size(); i++) {
					PMFace nf;
					nf.material = material;
					for (int id : { cv, loop[i], loop[(i + 1) % loop.size()] }) {
						PMCorner c;
						c.vertex = id;
						nf.corners.push_back(c);
					}
					faces.push_back(nf);
					new_faces.push_back(faces.size() - 1);
				}
			} else {
				PMFace nf;
				nf.material = material;
				for (int id : loop) {
					PMCorner c;
					c.vertex = id;
					nf.corners.push_back(c);
				}
				faces.push_back(nf);
				new_faces.push_back(faces.size() - 1);
			}
		}
	}

	texture_align_to_grid(new_faces);
	_compact_vertices(this);
	changed();
	if (r_new_faces) {
		*r_new_faces = new_faces;
	}
	return true;
}

// Ported from s&box PolygonMesh.cs BridgeEdges / BridgeEdgesInterpolated (CorrelateOpenEdges,
// BuildBridgeEdgeSets) and BridgeTool.cs (ComputeEdgeListNormal, ComputeInterpolationTangentBasis).
// Both selections must be open edges forming one chain or loop each, with the same number of
// edges. Chain A is matched against B running the other way (so the new faces keep a consistent
// winding); loops pick the rotation with the shortest connections, then p_parameters.twist shifts
// it. Each pair of matched vertices is joined by a cubic curve: straight when both bends are zero,
// otherwise leaving each side along its extend direction (away from its faces for a chain, the
// loop normal for a loop, turned toward the other side). steps rows of quads are built along the
// curves. New faces are grid aligned.
bool PolygonMesh::bridge_edges_interpolated(const Vector<Vector2i> &p_edges_a, const Vector<Vector2i> &p_edges_b, const BridgeParameters &p_parameters, Vector<int> *r_new_faces, Vector<Vector2i> *r_new_edges) {
	int steps = CLAMP(p_parameters.steps, 1, 128);
	LocalVector<OpenHalfEdge> ha = _collect_open_half_edges(this, p_edges_a);
	LocalVector<OpenHalfEdge> hb = _collect_open_half_edges(this, p_edges_b);
	if (ha.is_empty() || ha.size() != hb.size()) {
		return false;
	}
	LocalVector<LocalVector<int>> chains_a, chains_b;
	LocalVector<bool> closed_a, closed_b;
	if (!_order_open_chains(ha, chains_a, closed_a) || !_order_open_chains(hb, chains_b, closed_b)) {
		return false;
	}
	if (chains_a.size() != 1 || chains_b.size() != 1 || closed_a[0] != closed_b[0]) {
		return false;
	}
	bool closed = closed_a[0];
	LocalVector<int> va = _chain_vertices(ha, chains_a[0], closed);
	LocalVector<int> vb = _chain_vertices(hb, chains_b[0], closed);
	for (int v : va) {
		if (vb.has(v)) {
			return false; // The two sides touch.
		}
	}
	int n = va.size();
	LocalVector<int> partner;
	partner.resize(n);
	if (closed) {
		int best = 0;
		real_t best_cost = Math::INF;
		for (int k = 0; k < n; k++) {
			real_t cost = 0;
			for (int i = 0; i < n; i++) {
				cost += vertices[va[i]].distance_to(vertices[vb[((k - i) % n + n) % n]]);
			}
			if (cost < best_cost) {
				best_cost = cost;
				best = k;
			}
		}
		int twist = p_parameters.twist % n;
		for (int i = 0; i < n; i++) {
			partner[i] = vb[((best + twist - i) % n + n) % n];
		}
	} else {
		for (int i = 0; i < n; i++) {
			partner[i] = vb[n - 1 - i];
		}
	}

	// Extend direction of each side, turned toward the other side.
	Vector3 center_a, center_b;
	for (int i = 0; i < n; i++) {
		center_a += vertices[va[i]];
		center_b += vertices[vb[i]];
	}
	center_a /= n;
	center_b /= n;
	auto side_direction = [&](const LocalVector<OpenHalfEdge> &p_half_edges, const LocalVector<int> &p_vertices, const Vector3 &p_center, const Vector3 &p_other) {
		Vector3 d;
		if (closed) {
			// Newell normal of the loop.
			for (uint32_t i = 0; i < p_vertices.size(); i++) {
				d += vertices[p_vertices[i]].cross(vertices[p_vertices[(i + 1) % p_vertices.size()]]);
			}
		} else {
			for (const OpenHalfEdge &he : p_half_edges) {
				d += _outward_direction(this, he.face, he.from, he.to);
			}
		}
		if (d.length() < CMP_EPSILON) {
			d = p_other - p_center;
		}
		d.normalize();
		return d.dot(p_other - p_center) < 0 ? -d : d;
	};
	Vector3 dir_a = side_direction(ha, va, center_a, center_b);
	Vector3 dir_b = side_direction(hb, vb, center_b, center_a);

	LocalVector<LocalVector<int>> rows;
	rows.push_back(va);
	for (int s = 1; s < steps; s++) {
		rows.push_back(LocalVector<int>());
	}
	for (int i = 0; i < n; i++) {
		Vector3 p0 = vertices[va[i]];
		Vector3 p3 = vertices[partner[i]];
		real_t gap = p0.distance_to(p3);
		Vector3 p1 = p0 + (p3 - p0) / 3.0 + dir_a * (p_parameters.from_bend * gap);
		Vector3 p2 = p3 + (p0 - p3) / 3.0 + dir_b * (p_parameters.to_bend * gap);
		for (int s = 1; s < steps; s++) {
			real_t t = real_t(s) / steps;
			real_t u = 1.0 - t;
			vertices.push_back(p0 * (u * u * u) + p1 * (3 * u * u * t) + p2 * (3 * u * t * t) + p3 * (t * t * t));
			rows[s].push_back(vertices.size() - 1);
		}
	}
	rows.push_back(partner);

	int material = faces[ha[0].face].material;
	int edge_count = closed ? n : n - 1;
	Vector<int> new_faces;
	for (int s = 0; s < steps; s++) {
		const LocalVector<int> &r0 = rows[s];
		const LocalVector<int> &r1 = rows[s + 1];
		for (int i = 0; i < edge_count; i++) {
			int i1 = (i + 1) % n;
			LocalVector<PMCorner> loop;
			for (int id : { r0[i1], r0[i], r1[i], r1[i1] }) {
				PMCorner c;
				c.vertex = id;
				loop.push_back(c);
			}
			LocalVector<LocalVector<PMCorner>> loops;
			_clean_loop(loop, loops);
			for (const LocalVector<PMCorner> &l : loops) {
				PMFace f;
				f.material = material;
				f.corners = l;
				faces.push_back(f);
				new_faces.push_back(faces.size() - 1);
			}
		}
		if (r_new_edges && s > 0) {
			for (int i = 0; i < edge_count; i++) {
				r_new_edges->push_back(make_edge(r0[i], r0[(i + 1) % n]));
			}
		}
	}
	texture_align_to_grid(new_faces);
	changed();
	if (r_new_faces) {
		*r_new_faces = new_faces;
	}
	return !new_faces.is_empty();
}

bool PolygonMesh::bridge_edges(const Vector<Vector2i> &p_edges_a, const Vector<Vector2i> &p_edges_b, int p_steps, Vector<int> *r_new_faces) {
	BridgeParameters parameters;
	parameters.steps = p_steps;
	return bridge_edges_interpolated(p_edges_a, p_edges_b, parameters, r_new_faces);
}

// Ported from s&box BridgeTool.cs OnEnabled (faces): FindBoundaryEdgesConnectedToFaces, remove the
// faces, FindOpenEdgeIslands, then bridge the two islands.
bool PolygonMesh::bridge_faces(const Vector<int> &p_faces, const BridgeParameters &p_parameters, Vector<int> *r_new_faces) {
	Vector<int> selected;
	for (int f : p_faces) {
		if (f >= 0 && f < int(faces.size()) && !selected.has(f)) {
			selected.push_back(f);
		}
	}
	if (selected.size() < 2) {
		return false;
	}
	Vector<Vector2i> boundary = find_boundary_edges(selected);
	// Split the boundary into islands of edges connected through shared vertices.
	Vector<Vector<Vector2i>> islands;
	Vector<Vector2i> remaining = boundary;
	while (!remaining.is_empty()) {
		Vector<Vector2i> island;
		HashSet<int> reached;
		island.push_back(remaining[0]);
		reached.insert(remaining[0].x);
		reached.insert(remaining[0].y);
		remaining.remove_at(0);
		bool grew = true;
		while (grew) {
			grew = false;
			for (int i = remaining.size() - 1; i >= 0; i--) {
				const Vector2i &e = remaining[i];
				if (reached.has(e.x) || reached.has(e.y)) {
					reached.insert(e.x);
					reached.insert(e.y);
					island.push_back(e);
					remaining.remove_at(i);
					grew = true;
				}
			}
		}
		islands.push_back(island);
	}
	if (islands.size() != 2 || islands[0].size() != islands[1].size()) {
		return false;
	}
	// The boundary edges must have a face left on the other side once the selection is removed.
	for (const Vector<Vector2i> &island : islands) {
		for (const Vector2i &e : island) {
			if (get_edge_faces(e).size() != 2) {
				return false;
			}
		}
	}
	Dictionary backup = get_data();
	Vector<Ref<Material>> backup_materials = materials;
	remove_faces(selected);
	if (!bridge_edges_interpolated(islands[0], islands[1], p_parameters, r_new_faces)) {
		materials = backup_materials;
		set_data(backup);
		return false;
	}
	return true;
}

// Ported from s&box PolygonMesh.cs ExtendEdges (HalfEdgeMesh.ExtendEdges): open edges grow new
// quads outward in their face's plane by p_amount. Vertices shared by two extended edges are
// mitred so both edges move by the same amount. The texture continues from the source faces.
bool PolygonMesh::extend_edges(const Vector<Vector2i> &p_edges, real_t p_amount, Vector<Vector2i> *r_new_edges) {
	LocalVector<OpenHalfEdge> hes = _collect_open_half_edges(this, p_edges);
	if (hes.is_empty()) {
		return false;
	}
	LocalVector<LocalVector<int>> chains;
	LocalVector<bool> closed;
	if (!_order_open_chains(hes, chains, closed)) {
		return false;
	}
	LocalVector<LocalVector<Vector3>> offsets;
	for (uint32_t c = 0; c < chains.size(); c++) {
		int count = chains[c].size();
		LocalVector<Vector3> dirs;
		for (int i : chains[c]) {
			dirs.push_back(_outward_direction(this, hes[i].face, hes[i].from, hes[i].to));
		}
		int vertex_count = closed[c] ? count : count + 1;
		LocalVector<Vector3> chain_offsets;
		for (int i = 0; i < vertex_count; i++) {
			bool has_prev = closed[c] || i > 0;
			bool has_next = closed[c] || i < count;
			Vector3 d_prev = has_prev ? dirs[(i - 1 + count) % count] : Vector3();
			Vector3 d_next = has_next ? dirs[i % count] : Vector3();
			Vector3 offset;
			if (has_prev && has_next) {
				real_t denom = 1.0 + d_prev.dot(d_next);
				offset = denom > 0.1 ? (d_prev + d_next) / denom : d_next;
			} else {
				offset = has_prev ? d_prev : d_next;
			}
			chain_offsets.push_back(offset * p_amount);
		}
		offsets.push_back(chain_offsets);
	}
	if (!_build_open_edge_quads(this, hes, chains, closed, offsets, true, r_new_edges, nullptr)) {
		return false;
	}
	changed();
	return true;
}

// s&box EdgeTool shift-drag extrude: open edges grow quads to a copy moved by p_offset.
bool PolygonMesh::extrude_edges(const Vector<Vector2i> &p_edges, const Vector3 &p_offset, Vector<Vector2i> *r_new_edges) {
	LocalVector<OpenHalfEdge> hes = _collect_open_half_edges(this, p_edges);
	if (hes.is_empty()) {
		return false;
	}
	LocalVector<LocalVector<int>> chains;
	LocalVector<bool> closed;
	if (!_order_open_chains(hes, chains, closed)) {
		return false;
	}
	LocalVector<LocalVector<Vector3>> offsets;
	for (uint32_t c = 0; c < chains.size(); c++) {
		LocalVector<Vector3> chain_offsets;
		int vertex_count = closed[c] ? chains[c].size() : chains[c].size() + 1;
		for (int i = 0; i < vertex_count; i++) {
			chain_offsets.push_back(p_offset);
		}
		offsets.push_back(chain_offsets);
	}
	if (!_build_open_edge_quads(this, hes, chains, closed, offsets, false, r_new_edges, nullptr)) {
		return false;
	}
	changed();
	return true;
}

// Ported from s&box PolygonMesh.cs MergeEdges (HalfEdgeMesh.GetEdgeMergeVertexPairs): two open
// edges become one. Edges sharing a vertex merge their other vertices; otherwise each end merges
// with the end it meets when the faces are joined, at the midpoint.
bool PolygonMesh::merge_edges(const Vector2i &p_a, const Vector2i &p_b) {
	OpenHalfEdge a;
	OpenHalfEdge b;
	if (!_find_open_half_edge(this, p_a, a) || !_find_open_half_edge(this, p_b, b)) {
		return false;
	}
	if (make_edge(a.from, a.to) == make_edge(b.from, b.to)) {
		return false;
	}
	LocalVector<LocalVector<int>> groups;
	LocalVector<Vector3> positions;
	auto add_pair = [&](int p_keep, int p_merge) {
		groups.push_back(LocalVector<int>({ p_keep, p_merge }));
		positions.push_back((vertices[p_keep] + vertices[p_merge]) * 0.5);
	};
	if (a.from == b.to) {
		add_pair(a.to, b.from);
	} else if (a.to == b.from) {
		add_pair(a.from, b.to);
	} else if (a.from == b.from || a.to == b.to) {
		return false; // Same winding at the shared vertex: the faces would overlap.
	} else {
		add_pair(a.from, b.to);
		add_pair(a.to, b.from);
	}
	LocalVector<LocalVector<int>> vf = _build_vertex_faces(this);
	HashMap<int, int> remap;
	HashMap<int, Vector3> pos;
	for (uint32_t g = 0; g < groups.size(); g++) {
		remap[groups[g][1]] = groups[g][0];
		pos[groups[g][0]] = positions[g];
	}
	if (!_apply_vertex_merge(this, remap, pos, vf)) {
		return false;
	}
	_remove_empty_faces(this);
	_compact_vertices(this);
	changed();
	return true;
}

// Ported from s&box PolygonMesh.cs CreateFaceInEdgeLoop: walks the border from the open edge
// and fills it with one face, wound against the border. Returns the new face or -1.
int PolygonMesh::fill_hole(const Vector2i &p_open_edge) {
	OpenHalfEdge start;
	if (!_find_open_half_edge(this, p_open_edge, start)) {
		return -1;
	}
	HashSet<uint64_t> directed;
	for (const PMFace &f : faces) {
		for (uint32_t i = 0; i < f.corners.size(); i++) {
			directed.insert(_dkey(f.corners[i].vertex, f.corners[(i + 1) % f.corners.size()].vertex));
		}
	}
	HashMap<int, LocalVector<int>> open_from;
	for (const PMFace &f : faces) {
		for (uint32_t i = 0; i < f.corners.size(); i++) {
			int a = f.corners[i].vertex;
			int b = f.corners[(i + 1) % f.corners.size()].vertex;
			if (!directed.has(_dkey(b, a))) {
				open_from[a].push_back(b);
			}
		}
	}
	LocalVector<int> loop;
	HashSet<int> visited;
	loop.push_back(start.from);
	visited.insert(start.from);
	int cur = start.to;
	bool closed = false;
	for (uint32_t guard = 0; guard <= vertices.size(); guard++) {
		if (cur == start.from) {
			closed = true;
			break;
		}
		if (visited.has(cur)) {
			break;
		}
		visited.insert(cur);
		loop.push_back(cur);
		const LocalVector<int> *outs = open_from.getptr(cur);
		if (!outs) {
			break;
		}
		int next = -1;
		for (int w : *outs) {
			if (w == start.from || !visited.has(w)) {
				next = w;
				break;
			}
		}
		if (next < 0) {
			break;
		}
		cur = next;
	}
	if (!closed || loop.size() < 3) {
		return -1;
	}
	PMFace face;
	face.material = faces[start.face].material;
	PMCorner first;
	first.vertex = loop[0];
	face.corners.push_back(first);
	for (int i = int(loop.size()) - 1; i >= 1; i--) {
		PMCorner c;
		c.vertex = loop[i];
		face.corners.push_back(c);
	}
	faces.push_back(face);
	int index = faces.size() - 1;
	texture_align_to_grid(Vector<int>({ index }));
	changed();
	return index;
}

// Ported from s&box EdgeArchTool (ComputeArc, SubdivideEdge, UpdateArch): each open edge is cut
// into p_segments pieces laid on a cubic bezier that bows away from its face, in the face plane.
// p_height is the height of the arch at its middle (s&box lifts the bezier controls by its Arc
// Height, which peaks at 3/4 of it; the controls are lifted by 4/3 p_height here). Edges with
// faces on both sides have nothing to bow away from and are skipped, as in s&box.
bool PolygonMesh::arch_edges(const Vector<Vector2i> &p_edges, real_t p_height, int p_segments) {
	int segments = MAX(p_segments, 1);
	LocalVector<OpenHalfEdge> hes = _collect_open_half_edges(this, p_edges);
	if (hes.is_empty()) {
		return false;
	}
	struct Arc {
		int face;
		int from;
		int to;
		Vector3 start;
		Vector3 control_a;
		Vector3 control_b;
		Vector3 end;
	};
	LocalVector<Arc> arcs;
	HashMap<int, FaceUVMap> maps;
	for (const OpenHalfEdge &he : hes) {
		Arc arc;
		arc.face = he.face;
		arc.from = he.from;
		arc.to = he.to;
		arc.start = vertices[he.from];
		arc.end = vertices[he.to];
		Vector3 lift = _outward_direction(this, he.face, he.from, he.to) * (p_height * 4.0 / 3.0);
		arc.control_a = arc.start + lift;
		arc.control_b = arc.end + lift;
		arcs.push_back(arc);
		if (!maps.has(he.face)) {
			maps[he.face] = _face_uv_map(vertices, faces[he.face]);
		}
	}
	bool any = false;
	HashMap<int, int> moved_face; // Vertex -> face whose mapping gives its texture coordinates.
	for (const Arc &arc : arcs) {
		int current = arc.from;
		for (int i = 1; i < segments; i++) {
			int v = split_edge(Vector2i(current, arc.to), 1.0 / real_t(segments - i + 1));
			if (v < 0) {
				break;
			}
			real_t t = real_t(i) / segments;
			real_t u = 1.0 - t;
			vertices[v] = arc.start * (u * u * u) + arc.control_a * (3 * u * u * t) + arc.control_b * (3 * u * t * t) + arc.end * (t * t * t);
			moved_face[v] = arc.face;
			current = v;
			any = true;
		}
	}
	for (const KeyValue<int, int> &kv : moved_face) {
		PMFace &f = faces[kv.value];
		const FaceUVMap &map = maps[kv.value];
		for (PMCorner &c : f.corners) {
			if (c.vertex == kv.key) {
				c.uv = map.eval(vertices[kv.key]);
			}
		}
	}
	changed();
	return any;
}

// s&box EdgeCutTool (ApplyCut / AddCutToEdge / CreateEdgesConnectingVertexToPoint) for one face:
// points on the face's edges or corners anchor the cut, points inside it become new vertices.
// Each run of interior points between two anchors splits the face (or the piece of it a previous
// run produced) along that path. Interior points before the first or after the last anchor are
// dropped, like s&box removes a dangling last segment. A single point on an edge just splits the
// edge. Points outside the face fail the cut without changes.
bool PolygonMesh::cut_face(int p_face, const Vector<Vector3> &p_points, Vector<Vector2i> *r_new_edges) {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), false);
	if (p_points.is_empty()) {
		return false;
	}
	enum Kind {
		KIND_VERTEX,
		KIND_EDGE,
		KIND_INTERIOR,
	};
	FaceProjection proj = _project_face(this, p_face);
	Plane plane = get_face_plane(p_face);
	FaceUVMap map = _face_uv_map(vertices, faces[p_face]);
	Color color = faces[p_face].corners[0].color;
	Color blend = faces[p_face].corners[0].blend;

	LocalVector<Kind> kinds;
	LocalVector<Vector3> points;
	for (const Vector3 &raw : p_points) {
		Vector3 p = plane.project(raw);
		const LocalVector<PMCorner> &cs = faces[p_face].corners;
		Kind kind = KIND_INTERIOR;
		bool on_boundary = false;
		for (uint32_t i = 0; i < cs.size() && !on_boundary; i++) {
			const Vector3 &a = vertices[cs[i].vertex];
			const Vector3 &b = vertices[cs[(i + 1) % cs.size()].vertex];
			if (p.distance_to(a) < POSITION_EPSILON) {
				kind = KIND_VERTEX;
				p = a;
				on_boundary = true;
			} else {
				Vector3 closest = Geometry3D::get_closest_point_to_segment(p, a, b);
				if (closest.distance_to(p) < POSITION_EPSILON) {
					kind = p.distance_to(b) < POSITION_EPSILON ? KIND_VERTEX : KIND_EDGE;
					p = kind == KIND_VERTEX ? b : closest;
					on_boundary = true;
				}
			}
		}
		if (!on_boundary && !_point_in_polygon(proj.polygon, proj.project(p))) {
			return false;
		}
		kinds.push_back(kind);
		points.push_back(p);
	}

	// Anchors: existing corners, or new vertices on the face's edges (shared with the neighbor).
	LocalVector<int> ids;
	bool any = false;
	for (uint32_t i = 0; i < points.size(); i++) {
		int id = -1;
		if (kinds[i] != KIND_INTERIOR) {
			const LocalVector<PMCorner> &cs = faces[p_face].corners;
			for (uint32_t k = 0; k < cs.size() && id < 0; k++) {
				if (vertices[cs[k].vertex].distance_to(points[i]) < POSITION_EPSILON) {
					id = cs[k].vertex;
				}
			}
			for (uint32_t k = 0; k < cs.size() && id < 0; k++) {
				int a = cs[k].vertex;
				int b = cs[(k + 1) % cs.size()].vertex;
				Vector3 pa = vertices[a];
				Vector3 pb = vertices[b];
				Vector3 closest = Geometry3D::get_closest_point_to_segment(points[i], pa, pb);
				if (closest.distance_to(points[i]) < POSITION_EPSILON) {
					real_t len = pa.distance_to(pb);
					real_t t = len > CMP_EPSILON ? pa.distance_to(points[i]) / len : 0.5;
					id = split_edge(Vector2i(a, b), t);
					any = any || id >= 0;
				}
			}
		}
		ids.push_back(id);
	}
	if (points.size() == 1) {
		return any;
	}

	LocalVector<int> candidates;
	candidates.push_back(p_face);
	int prev_anchor = -1;
	for (uint32_t i = 0; i < points.size(); i++) {
		if (kinds[i] == KIND_INTERIOR) {
			continue;
		}
		if (prev_anchor >= 0 && ids[prev_anchor] >= 0 && ids[i] >= 0 && ids[prev_anchor] != ids[i]) {
			int va = ids[prev_anchor];
			int vb = ids[i];
			LocalVector<Vector3> inner;
			for (uint32_t k = prev_anchor + 1; k < i; k++) {
				inner.push_back(points[k]);
			}
			Vector3 probe = inner.is_empty() ? (vertices[va] + vertices[vb]) * 0.5 : (vertices[va] + inner[0]) * 0.5;
			int added_face = -1;
			for (int f : candidates) {
				int ia = find_corner(f, va);
				int ib = find_corner(f, vb);
				if (ia < 0 || ib < 0) {
					continue;
				}
				int n = faces[f].corners.size();
				if (inner.is_empty() && ((ia + 1) % n == ib || (ib + 1) % n == ia)) {
					break; // Already an edge.
				}
				FaceProjection fp = _project_face(this, f);
				if (!_point_in_polygon(fp.polygon, fp.project(probe))) {
					continue;
				}
				LocalVector<PMCorner> chain;
				Vector<int> path;
				path.push_back(va);
				for (const Vector3 &p : inner) {
					vertices.push_back(p);
					PMCorner c;
					c.vertex = vertices.size() - 1;
					c.uv = map.eval(p);
					c.color = color;
					c.blend = blend;
					chain.push_back(c);
					path.push_back(c.vertex);
				}
				path.push_back(vb);
				added_face = _split_face(this, f, ia, ib, chain);
				if (r_new_edges) {
					for (int k = 0; k + 1 < path.size(); k++) {
						r_new_edges->push_back(make_edge(path[k], path[k + 1]));
					}
				}
				any = true;
				break;
			}
			if (added_face >= 0) {
				candidates.push_back(added_face);
			}
		}
		prev_anchor = i;
	}
	changed();
	return any;
}

namespace {

// Whether a point lies on face p_face: on its plane and inside it or on its boundary.
bool _point_on_face(const PolygonMesh *p_mesh, int p_face, const Vector3 &p_point, bool *r_on_boundary) {
	Plane plane = p_mesh->get_face_plane(p_face);
	if (Math::abs(plane.distance_to(p_point)) > POSITION_EPSILON * 10) {
		return false;
	}
	const LocalVector<PMCorner> &cs = p_mesh->faces[p_face].corners;
	for (uint32_t i = 0; i < cs.size(); i++) {
		const Vector3 &a = p_mesh->vertices[cs[i].vertex];
		const Vector3 &b = p_mesh->vertices[cs[(i + 1) % cs.size()].vertex];
		if (Geometry3D::get_closest_point_to_segment(p_point, a, b).distance_to(p_point) < POSITION_EPSILON) {
			*r_on_boundary = true;
			return true;
		}
	}
	*r_on_boundary = false;
	FaceProjection proj = _project_face(p_mesh, p_face);
	return _point_in_polygon(proj.polygon, proj.project(p_point));
}

} // namespace

bool PolygonMesh::is_point_on_face(int p_face, const Vector3 &p_point, bool *r_on_boundary) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), false);
	bool boundary = false;
	bool on = _point_on_face(this, p_face, p_point, &boundary);
	if (r_on_boundary) {
		*r_on_boundary = on && boundary;
	}
	return on;
}

// Ported from s&box EdgeCutTool.Apply.cs ApplyCut. s&box walks the cut from vertex to vertex with
// CreateEdgesConnectingVertexToPoint; here each run between two anchors (points on edges or corners)
// lies on one face, so it is handed to cut_face() on that face. Interior points before the first or
// after the last anchor are dropped like s&box drops a dangling last segment. A single point on an
// edge splits the edge.
bool PolygonMesh::cut_path(const Vector<Vector3> &p_points, Vector<Vector2i> *r_new_edges) {
	if (p_points.is_empty()) {
		return false;
	}
	if (p_points.size() == 1) {
		for (uint32_t f = 0; f < faces.size(); f++) {
			bool boundary = false;
			if (_point_on_face(this, f, p_points[0], &boundary) && boundary) {
				return cut_face(f, p_points, r_new_edges);
			}
		}
		return false;
	}
	bool any = false;
	int i = 0;
	int count = p_points.size();
	while (i < count - 1) {
		// Find a face holding this anchor and the next point, preferring one the segment crosses.
		int face = -1;
		bool start_boundary = false;
		for (uint32_t f = 0; f < faces.size() && face < 0; f++) {
			bool b0 = false, b1 = false;
			if (!_point_on_face(this, f, p_points[i], &b0) || !b0 || !_point_on_face(this, f, p_points[i + 1], &b1)) {
				continue;
			}
			bool mid_boundary = false;
			Vector3 mid = (p_points[i] + p_points[i + 1]) * 0.5;
			if (_point_on_face(this, f, mid, &mid_boundary) && (!mid_boundary || !b1)) {
				face = f;
				start_boundary = b0;
			}
		}
		if (face < 0 || !start_boundary) {
			i++;
			continue;
		}
		Vector<Vector3> run;
		run.push_back(p_points[i]);
		int k = i + 1;
		bool closed_run = false;
		while (k < count) {
			bool boundary = false;
			if (!_point_on_face(this, face, p_points[k], &boundary)) {
				break;
			}
			run.push_back(p_points[k]);
			if (boundary) {
				closed_run = true;
				break;
			}
			k++;
		}
		if (closed_run) {
			any = cut_face(face, run, r_new_edges) || any;
			i = k;
		} else {
			i = k;
		}
	}
	return any;
}

// Ported from s&box EdgeCutTool.Loop.cs BuildLoopCutPoints / WalkLoop: from the edge, step across
// quads to the opposite edge at the mirrored parameter, in both directions, until the walk returns
// to the start (closed) or leaves the quads.
Vector<Vector3> PolygonMesh::get_loop_cut_points(const Vector2i &p_edge, real_t p_t, bool *r_closed) const {
	Vector<Vector3> points;
	if (r_closed) {
		*r_closed = false;
	}
	Vector2i edge = make_edge(p_edge.x, p_edge.y);
	Vector<int> edge_faces = get_edge_faces(edge);
	if (edge_faces.is_empty()) {
		return points;
	}
	real_t t = CLAMP(p_t, real_t(0.01), real_t(0.99));
	Vector3 start = vertices[p_edge.x].lerp(vertices[p_edge.y], t);
	HashSet<uint64_t> visited;
	visited.insert(edge_key(edge.x, edge.y));
	points.push_back(start);

	// Returns true when the walk closed on the start edge.
	auto walk = [&](int p_face, bool p_append) {
		int face = p_face;
		Vector2i entry = edge;
		Vector3 point = start;
		while (true) {
			const LocalVector<PMCorner> &cs = faces[face].corners;
			if (cs.size() != 4) {
				return false;
			}
			int k = -1;
			for (int c = 0; c < 4; c++) {
				if (make_edge(cs[c].vertex, cs[(c + 1) % 4].vertex) == entry) {
					k = c;
					break;
				}
			}
			if (k < 0) {
				return false;
			}
			const Vector3 &a = vertices[cs[k].vertex];
			const Vector3 &b = vertices[cs[(k + 1) % 4].vertex];
			real_t len = a.distance_to(b);
			real_t s = len > CMP_EPSILON ? a.distance_to(point) / len : 0.5;
			int oa = cs[(k + 2) % 4].vertex;
			int ob = cs[(k + 3) % 4].vertex;
			Vector2i next = make_edge(oa, ob);
			if (visited.has(edge_key(next.x, next.y))) {
				return next == edge;
			}
			visited.insert(edge_key(next.x, next.y));
			Vector3 q = vertices[oa].lerp(vertices[ob], 1.0 - s);
			if (p_append) {
				points.push_back(q);
			} else {
				points.insert(0, q);
			}
			Vector<int> across = get_edge_faces(next);
			int other = -1;
			for (int f : across) {
				if (f != face) {
					other = f;
				}
			}
			if (other < 0 || across.size() != 2) {
				return false;
			}
			face = other;
			entry = next;
			point = q;
		}
	};
	bool closed = walk(edge_faces[0], true);
	if (!closed && edge_faces.size() == 2) {
		walk(edge_faces[1], false);
	}
	if (r_closed) {
		*r_closed = closed;
	}
	if (points.size() < 2) {
		points.clear();
	}
	return points;
}

bool PolygonMesh::loop_cut(const Vector2i &p_edge, real_t p_t, Vector<Vector2i> *r_new_edges) {
	bool closed = false;
	Vector<Vector3> points = get_loop_cut_points(p_edge, p_t, &closed);
	if (points.size() < 2) {
		return false;
	}
	if (closed) {
		points.push_back(points[0]);
	}
	return cut_path(points, r_new_edges);
}

// Ported from s&box EdgeTool.UI.cs SnapEdgeToEdge, within one mesh.
bool PolygonMesh::snap_edge_to_edge(const Vector2i &p_edge, const Vector2i &p_target) {
	if (!has_edge(p_edge) || !has_edge(p_target) || make_edge(p_edge.x, p_edge.y) == make_edge(p_target.x, p_target.y)) {
		return false;
	}
	Vector3 target_a = vertices[p_target.x];
	Vector3 target_b = vertices[p_target.y];
	Vector3 dir_a = vertices[p_edge.y] - vertices[p_edge.x];
	if (dir_a.dot(target_b - target_a) < 0) {
		SWAP(target_a, target_b);
	}
	vertices[p_edge.x] = target_a;
	vertices[p_edge.y] = target_b;
	changed();
	return true;
}
