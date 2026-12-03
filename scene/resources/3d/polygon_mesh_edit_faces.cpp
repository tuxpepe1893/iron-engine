// PolygonMesh face operations: extrude, inset, flip, detach, combine, collapse, triangulate,
// quad slice, subdivide, thicken and duplicate.
//
// Portions ported from s&box, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh.cs, PolygonMesh.Inset.cs,
// PolygonMesh.Subdivision.cs and game/addons/tools/Code/Scene/Mesh/Tools/FaceTool.cs,
// FaceTool.UI.cs, InsetTool.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "scene/resources/3d/polygon_mesh.h"

#include "core/math/math_funcs.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"

typedef PolygonMesh::Corner PMCorner;
typedef PolygonMesh::Face PMFace;

namespace {

// ---------------------------------------------------------------------------
// Shared helpers

Vector<int> sorted_valid_faces(const PolygonMesh *p_mesh, const Vector<int> &p_faces) {
	HashSet<int> seen;
	Vector<int> r;
	for (int f : p_faces) {
		if (f >= 0 && f < int(p_mesh->faces.size()) && !seen.has(f)) {
			seen.insert(f);
			r.push_back(f);
		}
	}
	r.sort();
	return r;
}

PMCorner lerp_corner(const PMCorner &p_a, const PMCorner &p_b, real_t p_t, int p_vertex) {
	PMCorner c;
	c.vertex = p_vertex;
	c.uv = p_a.uv.lerp(p_b.uv, p_t);
	c.color = p_a.color.lerp(p_b.color, p_t);
	c.blend = p_a.blend.lerp(p_b.blend, p_t);
	c.edge_smoothing = p_a.edge_smoothing;
	return c;
}

uint64_t directed_key(int p_a, int p_b) {
	return (uint64_t(uint32_t(p_a)) << 32) | uint32_t(p_b);
}

// Reverse a corner loop, keeping each edge's smoothing on the corner that now starts it.
void flip_loop(LocalVector<PMCorner> &r_loop) {
	int n = r_loop.size();
	if (n < 3) {
		return;
	}
	LocalVector<PMCorner> old(r_loop);
	for (int k = 0; k < n; k++) {
		int j = (n - k) % n; // new[k] = old[j], starting at old[0].
		r_loop[k] = old[j];
		// The edge new[k] -> new[k + 1] is old[j] -> old[j - 1], owned by old[j - 1].
		r_loop[k].edge_smoothing = old[(j + n - 1) % n].edge_smoothing;
	}
}

// Picks three corners spanning a large triangle (for affine attribute sampling).
bool face_reference_triangle(const PolygonMesh *p_mesh, const LocalVector<PMCorner> &p_loop, int &r_a, int &r_b, int &r_c) {
	int n = p_loop.size();
	if (n < 3) {
		return false;
	}
	r_a = 0;
	r_b = -1;
	real_t best = -1;
	const Vector3 pa = p_mesh->vertices[p_loop[0].vertex];
	for (int i = 1; i < n; i++) {
		real_t d = pa.distance_squared_to(p_mesh->vertices[p_loop[i].vertex]);
		if (d > best) {
			best = d;
			r_b = i;
		}
	}
	const Vector3 pb = p_mesh->vertices[p_loop[r_b].vertex];
	best = -1;
	r_c = -1;
	for (int i = 1; i < n; i++) {
		if (i == r_b) {
			continue;
		}
		real_t area = (pb - pa).cross(p_mesh->vertices[p_loop[i].vertex] - pa).length_squared();
		if (area > best) {
			best = area;
			r_c = i;
		}
	}
	return r_c >= 0 && best > CMP_EPSILON2 * CMP_EPSILON2;
}

// Samples the corner attributes of a loop at a point on (or near) its plane. Texture
// coordinates are affine across a planar face, so barycentric weights from a large corner
// triangle reproduce them exactly, also outside that triangle. Colors and blends use the
// clamped weights.
PMCorner sample_loop(const PolygonMesh *p_mesh, const LocalVector<PMCorner> &p_loop, const Vector3 &p_point, int p_vertex) {
	PMCorner r;
	r.vertex = p_vertex;
	int a, b, c;
	if (!face_reference_triangle(p_mesh, p_loop, a, b, c)) {
		if (!p_loop.is_empty()) {
			r = p_loop[0];
			r.vertex = p_vertex;
		}
		r.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		return r;
	}
	const Vector3 pa = p_mesh->vertices[p_loop[a].vertex];
	const Vector3 v0 = p_mesh->vertices[p_loop[b].vertex] - pa;
	const Vector3 v1 = p_mesh->vertices[p_loop[c].vertex] - pa;
	const Vector3 v2 = p_point - pa;
	real_t d00 = v0.dot(v0);
	real_t d01 = v0.dot(v1);
	real_t d11 = v1.dot(v1);
	real_t d20 = v2.dot(v0);
	real_t d21 = v2.dot(v1);
	real_t denom = d00 * d11 - d01 * d01;
	if (Math::abs(denom) < CMP_EPSILON2 * CMP_EPSILON2) {
		r = p_loop[a];
		r.vertex = p_vertex;
		r.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		return r;
	}
	real_t wb = (d11 * d20 - d01 * d21) / denom;
	real_t wc = (d00 * d21 - d01 * d20) / denom;
	real_t wa = 1.0 - wb - wc;
	r.uv = p_loop[a].uv * wa + p_loop[b].uv * wb + p_loop[c].uv * wc;
	real_t ca = MAX(wa, 0.0), cb = MAX(wb, 0.0), cc = MAX(wc, 0.0);
	real_t sum = ca + cb + cc;
	if (sum <= CMP_EPSILON) {
		ca = cb = cc = 1.0 / 3.0;
		sum = 1.0;
	}
	ca /= sum;
	cb /= sum;
	cc /= sum;
	r.color = p_loop[a].color * ca + p_loop[b].color * cb + p_loop[c].color * cc;
	r.blend = p_loop[a].blend * ca + p_loop[b].blend * cb + p_loop[c].blend * cc;
	r.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
	return r;
}

// Give new faces grid-aligned texture coordinates. Faces without area (zero-length extrude
// walls the editor drags out afterwards) keep the attributes they were built with.
void align_new_faces(PolygonMesh *p_mesh, const Vector<int> &p_faces) {
	Vector<int> with_area;
	for (int f : p_faces) {
		if (p_mesh->get_face_area(f) > CMP_EPSILON2) {
			with_area.push_back(f);
		}
	}
	if (with_area.is_empty()) {
		return;
	}
	LocalVector<LocalVector<PMCorner>> backup;
	backup.resize(with_area.size());
	for (int i = 0; i < with_area.size(); i++) {
		backup[i] = p_mesh->faces[with_area[i]].corners;
	}
	p_mesh->texture_align_to_grid(with_area);
	for (int i = 0; i < with_area.size(); i++) {
		for (const PMCorner &k : p_mesh->faces[with_area[i]].corners) {
			if (!k.uv.is_finite()) {
				p_mesh->faces[with_area[i]].corners = backup[i];
				break;
			}
		}
	}
}

// Insert a new vertex at parameter t from p_a to p_b into every face using that edge,
// except p_exclude_face. Returns the new vertex.
int split_edge_in_faces(PolygonMesh *p_mesh, int p_a, int p_b, real_t p_t, int p_exclude_face) {
	int v = p_mesh->vertices.size();
	p_mesh->vertices.push_back(p_mesh->vertices[p_a].lerp(p_mesh->vertices[p_b], p_t));
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		if (int(f) == p_exclude_face) {
			continue;
		}
		LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			const PMCorner &c0 = cs[i];
			const PMCorner &c1 = cs[(i + 1) % cs.size()];
			if (c0.vertex == p_a && c1.vertex == p_b) {
				PMCorner nc = lerp_corner(c0, c1, p_t, v);
				cs.insert(i + 1, nc);
				i++;
			} else if (c0.vertex == p_b && c1.vertex == p_a) {
				PMCorner nc = lerp_corner(c0, c1, 1.0 - p_t, v);
				cs.insert(i + 1, nc);
				i++;
			}
		}
	}
	return v;
}

// Remove consecutive corners on the same vertex. The surviving corner takes over the
// outgoing edge smoothing of the removed one.
void remove_consecutive_duplicates(LocalVector<PMCorner> &r_loop) {
	bool found = true;
	while (found && r_loop.size() > 1) {
		found = false;
		int n = r_loop.size();
		for (int i = 0; i < n; i++) {
			int next = (i + 1) % n;
			if (r_loop[i].vertex == r_loop[next].vertex) {
				r_loop[i].edge_smoothing = r_loop[next].edge_smoothing;
				r_loop.remove_at(next);
				found = true;
				break;
			}
		}
	}
}

// Merge two loops that share at least one edge in opposite directions. Shared chains
// collapse into spikes that are then removed. Fails when the result would not be a simple
// loop (the faces share disconnected edge chains, which would leave a hole).
bool merge_loops(const LocalVector<PMCorner> &p_a, const LocalVector<PMCorner> &p_b, LocalVector<PMCorner> &r_out) {
	int na = p_a.size();
	int nb = p_b.size();
	int ia = -1, jb = -1;
	for (int i = 0; i < na && ia < 0; i++) {
		int a0 = p_a[i].vertex;
		int a1 = p_a[(i + 1) % na].vertex;
		for (int j = 0; j < nb; j++) {
			if (p_b[j].vertex == a1 && p_b[(j + 1) % nb].vertex == a0) {
				ia = i;
				jb = j;
				break;
			}
		}
	}
	if (ia < 0) {
		return false;
	}
	r_out.clear();
	// a's loop from its edge end (shared vertex B) around to the edge start (shared vertex A).
	for (int k = 1; k <= na; k++) {
		r_out.push_back(p_a[(ia + k) % na]);
	}
	// The A corner now continues along b's loop.
	r_out[r_out.size() - 1].edge_smoothing = p_b[(jb + 1) % nb].edge_smoothing;
	for (int k = 2; k < nb; k++) {
		r_out.push_back(p_b[(jb + k) % nb]);
	}
	// Remove spikes x, y, x left by shared edge chains.
	bool found = true;
	while (found && r_out.size() >= 3) {
		found = false;
		int n = r_out.size();
		for (int k = 0; k < n; k++) {
			int prev = (k + n - 1) % n;
			int next = (k + 1) % n;
			if (r_out[prev].vertex == r_out[next].vertex) {
				r_out[prev].edge_smoothing = r_out[next].edge_smoothing;
				int hi = MAX(k, next);
				int lo = MIN(k, next);
				r_out.remove_at(hi);
				r_out.remove_at(lo);
				found = true;
				break;
			}
		}
	}
	if (r_out.size() < 3) {
		return false;
	}
	HashSet<int> seen;
	for (const PMCorner &k : r_out) {
		if (seen.has(k.vertex)) {
			return false;
		}
		seen.insert(k.vertex);
	}
	return true;
}

// Groups faces into islands connected through shared edges.
Vector<Vector<int>> find_face_islands(const PolygonMesh *p_mesh, const Vector<int> &p_faces) {
	HashSet<int> remaining;
	for (int f : p_faces) {
		remaining.insert(f);
	}
	HashMap<uint64_t, LocalVector<int>> edge_faces;
	for (int f : p_faces) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			edge_faces[PolygonMesh::edge_key(cs[i].vertex, cs[(i + 1) % cs.size()].vertex)].push_back(f);
		}
	}
	Vector<Vector<int>> islands;
	for (int start : p_faces) {
		if (!remaining.has(start)) {
			continue;
		}
		remaining.erase(start);
		Vector<int> island;
		island.push_back(start);
		for (int i = 0; i < island.size(); i++) {
			const LocalVector<PMCorner> &cs = p_mesh->faces[island[i]].corners;
			for (uint32_t c = 0; c < cs.size(); c++) {
				for (int n : edge_faces[PolygonMesh::edge_key(cs[c].vertex, cs[(c + 1) % cs.size()].vertex)]) {
					if (remaining.has(n)) {
						remaining.erase(n);
						island.push_back(n);
					}
				}
			}
		}
		island.sort();
		islands.push_back(island);
	}
	return islands;
}

// ---------------------------------------------------------------------------
// Region extrusion

// Ported from s&box PolygonMesh.cs BevelFaces (ExtrudeFaces). The selected faces keep their
// indices and become the moved caps; vertices on the region boundary (or shared with faces
// outside the selection) are duplicated, interior vertices just move. Every boundary edge
// of the region gets a quad joining the old edge to the moved one; edges shared by two
// selected faces get none.
bool extrude_region(PolygonMesh *p_mesh, const Vector<int> &p_faces, const HashMap<int, Vector3> &p_offsets, Vector<int> *r_new_faces, Vector<int> *r_side_faces) {
	if (p_faces.is_empty()) {
		return false;
	}
	HashSet<int> sel;
	for (int f : p_faces) {
		sel.insert(f);
	}
	HashMap<uint64_t, int> selected_edge_count;
	for (int f : p_faces) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			selected_edge_count[PolygonMesh::edge_key(cs[i].vertex, cs[(i + 1) % cs.size()].vertex)] += 1;
		}
	}
	HashSet<int> used_outside;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		if (sel.has(f)) {
			continue;
		}
		for (const PMCorner &k : p_mesh->faces[f].corners) {
			used_outside.insert(k.vertex);
		}
	}

	struct BoundaryEdge {
		int face;
		PMCorner a;
		PMCorner b;
	};
	LocalVector<BoundaryEdge> boundary;
	HashSet<int> boundary_vertices;
	for (int f : p_faces) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			const PMCorner &a = cs[i];
			const PMCorner &b = cs[(i + 1) % cs.size()];
			if (selected_edge_count[PolygonMesh::edge_key(a.vertex, b.vertex)] == 1) {
				boundary.push_back({ f, a, b });
				boundary_vertices.insert(a.vertex);
				boundary_vertices.insert(b.vertex);
			}
		}
	}

	HashMap<int, int> remap;
	for (int f : p_faces) {
		for (const PMCorner &k : p_mesh->faces[f].corners) {
			if (remap.has(k.vertex)) {
				continue;
			}
			const Vector3 *offset = p_offsets.getptr(k.vertex);
			Vector3 o = offset ? *offset : Vector3();
			if (boundary_vertices.has(k.vertex) || used_outside.has(k.vertex)) {
				remap[k.vertex] = p_mesh->vertices.size();
				p_mesh->vertices.push_back(p_mesh->vertices[k.vertex] + o);
			} else {
				remap[k.vertex] = k.vertex;
			}
		}
	}
	// Interior vertices move in place (after all duplicates read the old positions).
	for (const KeyValue<int, int> &kv : remap) {
		if (kv.key == kv.value) {
			const Vector3 *offset = p_offsets.getptr(kv.key);
			if (offset) {
				p_mesh->vertices[kv.key] += *offset;
			}
		}
	}

	Vector<int> sides;
	for (const BoundaryEdge &e : boundary) {
		// The outside neighbor keeps b -> a, the moved cap uses a' -> b'.
		PMFace side;
		side.material = p_mesh->faces[e.face].material;
		PMCorner c0 = e.a;
		PMCorner c1 = e.b;
		PMCorner c2 = e.b;
		PMCorner c3 = e.a;
		c2.vertex = remap[e.b.vertex];
		c3.vertex = remap[e.a.vertex];
		c0.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		c1.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		c2.edge_smoothing = e.a.edge_smoothing;
		c3.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		side.corners.push_back(c0);
		side.corners.push_back(c1);
		side.corners.push_back(c2);
		side.corners.push_back(c3);
		sides.push_back(p_mesh->faces.size());
		p_mesh->faces.push_back(side);
	}
	for (int f : p_faces) {
		for (PMCorner &k : p_mesh->faces[f].corners) {
			k.vertex = remap[k.vertex];
		}
	}
	// Refresh adjacency before texturing the new walls.
	p_mesh->changed();
	align_new_faces(p_mesh, sides);
	if (r_new_faces) {
		*r_new_faces = p_faces;
	}
	if (r_side_faces) {
		*r_side_faces = sides;
	}
	return true;
}

// ---------------------------------------------------------------------------
// Inset

// Ported from s&box PolygonMesh.Inset.cs InsetFaces (BuildInsetBoundary, ClampInsetAmount,
// CreateInsetVertexRings, CreateInsetConnectingQuads, RecreateInsetCenterFaces). The selected
// faces keep their indices as the inner faces; their boundary vertices move to a mitred ring
// and quads join the old boundary to the ring.
bool inset_region(PolygonMesh *p_mesh, const Vector<int> &p_faces, real_t p_amount, Vector<int> *r_ring_vertices) {
	HashSet<uint64_t> directed;
	for (int f : p_faces) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			directed.insert(directed_key(cs[i].vertex, cs[(i + 1) % cs.size()].vertex));
		}
	}
	struct BoundaryEdge {
		int face;
		int corner;
		int a;
		int b;
		Vector3 inward;
	};
	LocalVector<BoundaryEdge> edges;
	HashMap<int, int> incoming, outgoing;
	HashSet<int> boundary_vertices;
	for (int f : p_faces) {
		const LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		Vector3 n = p_mesh->get_face_normal(f);
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			if (directed.has(directed_key(b, a))) {
				continue;
			}
			Vector3 pa = p_mesh->vertices[a];
			Vector3 pb = p_mesh->vertices[b];
			Vector3 dir = (pb - pa).normalized();
			// Faces wind so that n x (b - a) points out of the face (see get_face_normal), so the
			// inward side follows from the winding. The corner average is no inside point on
			// concave faces, so it cannot decide the side.
			Vector3 perp = dir.cross(n).normalized();
			int idx = edges.size();
			edges.push_back({ f, int(i), a, b, perp });
			outgoing[a] = idx;
			incoming[b] = idx;
			boundary_vertices.insert(a);
			boundary_vertices.insert(b);
		}
	}
	if (edges.is_empty()) {
		return false;
	}

	HashMap<int, Vector3> miter_dir;
	HashMap<int, real_t> miter_scale;
	for (int v : boundary_vertices) {
		const int *in_idx = incoming.getptr(v);
		const int *out_idx = outgoing.getptr(v);
		if (!in_idx || !out_idx) {
			continue;
		}
		Vector3 bisector = edges[*in_idx].inward + edges[*out_idx].inward;
		bisector = bisector.length_squared() < 0.0001 ? edges[*out_idx].inward : bisector.normalized();
		real_t dot = bisector.dot(edges[*out_idx].inward);
		miter_dir[v] = bisector;
		miter_scale[v] = MIN(dot > 0.1 ? 1.0 / dot : 1.0, 4.0);
	}

	// Clamp so no boundary edge collapses past zero length.
	real_t max_safe = Math::INF;
	for (const BoundaryEdge &e : edges) {
		if (!miter_dir.has(e.a) || !miter_dir.has(e.b)) {
			continue;
		}
		Vector3 edge_vec = p_mesh->vertices[e.b] - p_mesh->vertices[e.a];
		real_t len = edge_vec.length();
		if (len < 0.0001) {
			continue;
		}
		Vector3 edge_dir = edge_vec / len;
		Vector3 move_a = miter_dir[e.a] * miter_scale[e.a];
		Vector3 move_b = miter_dir[e.b] * miter_scale[e.b];
		real_t shrink = move_a.dot(edge_dir) - move_b.dot(edge_dir);
		if (shrink > 0.0001) {
			max_safe = MIN(max_safe, len / shrink);
		}
	}
	real_t amount = p_amount;
	if (max_safe < Math::INF) {
		amount = amount > 0 ? MIN(amount, max_safe) : MAX(amount, -max_safe);
	}

	HashMap<int, int> ring;
	for (const KeyValue<int, Vector3> &kv : miter_dir) {
		ring[kv.key] = p_mesh->vertices.size();
		if (r_ring_vertices) {
			r_ring_vertices->push_back(p_mesh->vertices.size());
		}
		p_mesh->vertices.push_back(p_mesh->vertices[kv.key] + kv.value * (amount * miter_scale[kv.key]));
	}

	// Sample every new corner from the untouched source faces first.
	LocalVector<PMFace> quads;
	for (const BoundaryEdge &e : edges) {
		if (!ring.has(e.a) || !ring.has(e.b)) {
			continue;
		}
		const LocalVector<PMCorner> &cs = p_mesh->faces[e.face].corners;
		PMFace q;
		q.material = p_mesh->faces[e.face].material;
		PMCorner c0 = cs[e.corner];
		PMCorner c1 = cs[(e.corner + 1) % cs.size()];
		int ra = ring[e.a];
		int rb = ring[e.b];
		PMCorner c2 = sample_loop(p_mesh, cs, p_mesh->vertices[rb], rb);
		PMCorner c3 = sample_loop(p_mesh, cs, p_mesh->vertices[ra], ra);
		c1.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		c3.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		q.corners.push_back(c0);
		q.corners.push_back(c1);
		q.corners.push_back(c2);
		q.corners.push_back(c3);
		quads.push_back(q);
	}
	for (int f : p_faces) {
		LocalVector<PMCorner> source(p_mesh->faces[f].corners);
		LocalVector<PMCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			const int *r = ring.getptr(source[i].vertex);
			if (!r) {
				continue;
			}
			uint8_t smoothing = source[i].edge_smoothing;
			cs[i] = sample_loop(p_mesh, source, p_mesh->vertices[*r], *r);
			// Edges toward the connecting quads were boundary edges; inner edges keep theirs.
			cs[i].edge_smoothing = smoothing;
		}
	}
	for (const PMFace &q : quads) {
		p_mesh->faces.push_back(q);
	}
	return true;
}

// ---------------------------------------------------------------------------
// Quad slice

// Ported from s&box PolygonMesh.cs FindCornerVerticesForFace: corner indices of a face,
// by turning angle, falling back to the four sharpest turns.
Vector<int> find_corner_indices(const PolygonMesh *p_mesh, const LocalVector<PMCorner> &p_loop, real_t p_min_angle_degrees) {
	int n = p_loop.size();
	Vector<int> r;
	if (n == 4) {
		return Vector<int>({ 0, 1, 2, 3 });
	}
	real_t threshold = Math::cos(Math::deg_to_rad(CLAMP(p_min_angle_degrees, 0.0, 180.0)));
	LocalVector<real_t> dots;
	for (int i = 0; i < n; i++) {
		Vector3 prev = p_mesh->vertices[p_loop[(i + n - 1) % n].vertex];
		Vector3 cur = p_mesh->vertices[p_loop[i].vertex];
		Vector3 next = p_mesh->vertices[p_loop[(i + 1) % n].vertex];
		real_t d = (cur - prev).normalized().dot((next - cur).normalized());
		dots.push_back(d);
		if (d <= threshold) {
			r.push_back(i);
		}
	}
	if (r.size() < 4 && n >= 4) {
		LocalVector<int> order;
		for (int i = 0; i < n; i++) {
			order.push_back(i);
		}
		for (int i = 0; i < n; i++) {
			for (int j = i + 1; j < n; j++) {
				if (dots[order[j]] < dots[order[i]]) {
					SWAP(order[i], order[j]);
				}
			}
		}
		r.clear();
		for (int i = 0; i < 4; i++) {
			r.push_back(order[i]);
		}
		r.sort();
	}
	return r;
}

// Builds the corner chain between two face corners and places p_segments + 1 grid points on
// it by arc length, inserting vertices (also into the neighboring faces) where needed.
void build_chain(PolygonMesh *p_mesh, int p_face, const LocalVector<PMCorner> &p_loop, int p_from, int p_to, int p_segments, LocalVector<PMCorner> &r_chain, LocalVector<int> &r_grid) {
	int n = p_loop.size();
	r_chain.clear();
	r_grid.clear();
	for (int i = p_from;; i = (i + 1) % n) {
		r_chain.push_back(p_loop[i]);
		if (i == p_to) {
			break;
		}
	}
	real_t total = 0;
	for (uint32_t i = 0; i + 1 < r_chain.size(); i++) {
		total += p_mesh->vertices[r_chain[i].vertex].distance_to(p_mesh->vertices[r_chain[i + 1].vertex]);
	}
	bool zero_length = total <= CMP_EPSILON;
	if (zero_length) {
		total = r_chain.size() - 1;
	}
	r_grid.push_back(0);
	real_t walked = 0; // Distance at the start of segment `seg`.
	uint32_t seg = 0;
	for (int s = 1; s < p_segments; s++) {
		real_t target = total * s / p_segments;
		while (seg + 1 < r_chain.size()) {
			real_t len = zero_length ? 1.0 : p_mesh->vertices[r_chain[seg].vertex].distance_to(p_mesh->vertices[r_chain[seg + 1].vertex]);
			real_t t = len > 0 ? (target - walked) / len : 1.0;
			if (t <= 1.0 + CMP_EPSILON || seg + 2 >= r_chain.size()) {
				t = CLAMP(t, 0.0, 1.0);
				if (t < 0.01) {
					r_grid.push_back(seg);
				} else if (t > 0.99) {
					r_grid.push_back(seg + 1);
				} else {
					int a = r_chain[seg].vertex;
					int b = r_chain[seg + 1].vertex;
					int v = split_edge_in_faces(p_mesh, a, b, t, p_face);
					PMCorner nc = lerp_corner(r_chain[seg], r_chain[seg + 1], t, v);
					r_chain.insert(seg + 1, nc);
					walked += zero_length ? t : len * t;
					seg++;
					r_grid.push_back(seg);
				}
				break;
			}
			walked += len;
			seg++;
		}
	}
	r_grid.push_back(r_chain.size() - 1);
	// Keep grid indices strictly increasing even on degenerate chains.
	for (uint32_t i = 1; i < r_grid.size(); i++) {
		r_grid[i] = MAX(r_grid[i], r_grid[i - 1]);
	}
}

// Ported from s&box PolygonMesh.cs QuadSliceFace: cuts a face with four corners into a grid
// of (p_cuts_x + 1) x (p_cuts_y + 1) faces. Interior points follow a Coons patch of the
// four sides. Returns the faces (the source face index first).
Vector<int> quad_slice_face(PolygonMesh *p_mesh, int p_face, int p_cuts_x, int p_cuts_y) {
	Vector<int> result;
	LocalVector<PMCorner> loop(p_mesh->faces[p_face].corners);
	Vector<int> k = find_corner_indices(p_mesh, loop, 60.0);
	if (k.size() != 4) {
		return result;
	}
	const int nx = p_cuts_x + 1;
	const int ny = p_cuts_y + 1;
	LocalVector<PMCorner> chain[4];
	LocalVector<int> grid[4];
	const int segments[4] = { nx, ny, nx, ny };
	for (int s = 0; s < 4; s++) {
		build_chain(p_mesh, p_face, loop, k[s], k[(s + 1) % 4], segments[s], chain[s], grid[s]);
	}
	auto boundary_point = [&](int p_i, int p_j) -> Vector3 {
		if (p_j == 0) {
			return p_mesh->vertices[chain[0][grid[0][p_i]].vertex];
		}
		if (p_i == nx) {
			return p_mesh->vertices[chain[1][grid[1][p_j]].vertex];
		}
		if (p_j == ny) {
			return p_mesh->vertices[chain[2][grid[2][nx - p_i]].vertex];
		}
		return p_mesh->vertices[chain[3][grid[3][ny - p_j]].vertex];
	};
	const Vector3 p00 = boundary_point(0, 0);
	const Vector3 p10 = boundary_point(nx, 0);
	const Vector3 p11 = boundary_point(nx, ny);
	const Vector3 p01 = boundary_point(0, ny);
	LocalVector<PMCorner> interior;
	interior.resize((nx + 1) * (ny + 1));
	for (int j = 1; j < ny; j++) {
		for (int i = 1; i < nx; i++) {
			real_t u = real_t(i) / nx;
			real_t v = real_t(j) / ny;
			Vector3 p = boundary_point(i, 0) * (1 - v) + boundary_point(i, ny) * v + boundary_point(0, j) * (1 - u) + boundary_point(nx, j) * u - (p00 * (1 - u) * (1 - v) + p10 * u * (1 - v) + p01 * (1 - u) * v + p11 * u * v);
			int vi = p_mesh->vertices.size();
			p_mesh->vertices.push_back(p);
			interior[j * (nx + 1) + i] = sample_loop(p_mesh, loop, p, vi);
		}
	}
	auto grid_corner = [&](int p_i, int p_j) -> PMCorner {
		PMCorner c;
		if (p_j == 0) {
			c = chain[0][grid[0][p_i]];
		} else if (p_i == nx) {
			c = chain[1][grid[1][p_j]];
		} else if (p_j == ny) {
			c = chain[2][grid[2][nx - p_i]];
		} else if (p_i == 0) {
			c = chain[3][grid[3][ny - p_j]];
		} else {
			c = interior[p_j * (nx + 1) + p_i];
		}
		c.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
		return c;
	};
	auto append_run = [](LocalVector<PMCorner> &r_cell, const LocalVector<PMCorner> &p_chain, int p_from, int p_to) {
		for (int i = p_from; i < p_to; i++) {
			r_cell.push_back(p_chain[i]);
		}
	};
	const int material = p_mesh->faces[p_face].material;
	bool first = true;
	for (int j = 0; j < ny; j++) {
		for (int i = 0; i < nx; i++) {
			LocalVector<PMCorner> cell;
			if (j == 0) {
				append_run(cell, chain[0], grid[0][i], grid[0][i + 1]);
			} else {
				cell.push_back(grid_corner(i, j));
			}
			if (i + 1 == nx) {
				append_run(cell, chain[1], grid[1][j], grid[1][j + 1]);
			} else {
				cell.push_back(grid_corner(i + 1, j));
			}
			if (j + 1 == ny) {
				append_run(cell, chain[2], grid[2][nx - i - 1], grid[2][nx - i]);
			} else {
				cell.push_back(grid_corner(i + 1, j + 1));
			}
			if (i == 0) {
				append_run(cell, chain[3], grid[3][ny - j - 1], grid[3][ny - j]);
			} else {
				cell.push_back(grid_corner(i, j + 1));
			}
			remove_consecutive_duplicates(cell);
			if (cell.size() < 3) {
				continue;
			}
			if (first) {
				p_mesh->faces[p_face].corners = cell;
				result.push_back(p_face);
				first = false;
			} else {
				PMFace nf;
				nf.material = material;
				nf.corners = cell;
				result.push_back(p_mesh->faces.size());
				p_mesh->faces.push_back(nf);
			}
		}
	}
	return result;
}

} // namespace

// ---------------------------------------------------------------------------
// Extrude

// Ported from s&box PolygonMesh.cs ExtrudeFaces / FaceTool.cs ExtrudeSelection. Each vertex
// moves along the average normal of the selected faces around it, scaled so every face
// plane moves p_distance along its own normal.
bool PolygonMesh::extrude_faces(const Vector<int> &p_faces, real_t p_distance, Vector<int> *r_new_faces, Vector<int> *r_side_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	if (sel.is_empty()) {
		return false;
	}
	HashMap<int, LocalVector<Vector3>> vertex_normals;
	for (int f : sel) {
		Vector3 n = get_face_normal(f);
		for (const Corner &k : faces[f].corners) {
			LocalVector<Vector3> &ns = vertex_normals[k.vertex];
			bool dup = false;
			for (const Vector3 &e : ns) {
				if (e.dot(n) > 0.9999) {
					dup = true;
					break;
				}
			}
			if (!dup) {
				ns.push_back(n);
			}
		}
	}
	HashMap<int, Vector3> offsets;
	for (const KeyValue<int, LocalVector<Vector3>> &kv : vertex_normals) {
		Vector3 sum;
		for (const Vector3 &n : kv.value) {
			sum += n;
		}
		if (sum.length_squared() < CMP_EPSILON2) {
			offsets[kv.key] = Vector3();
			continue;
		}
		Vector3 dir = sum.normalized();
		real_t min_dot = 1.0;
		for (const Vector3 &n : kv.value) {
			min_dot = MIN(min_dot, dir.dot(n));
		}
		offsets[kv.key] = dir * (p_distance / MAX(min_dot, 0.25));
	}
	bool ok = extrude_region(this, sel, offsets, r_new_faces, r_side_faces);
	changed();
	return ok;
}

// Ported from s&box PolygonMesh.cs ExtrudeFaces (offset variant).
bool PolygonMesh::extrude_faces_by_offset(const Vector<int> &p_faces, const Vector3 &p_offset, Vector<int> *r_new_faces, Vector<int> *r_side_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	if (sel.is_empty()) {
		return false;
	}
	HashMap<int, Vector3> offsets;
	for (int f : sel) {
		for (const Corner &k : faces[f].corners) {
			offsets[k.vertex] = p_offset;
		}
	}
	bool ok = extrude_region(this, sel, offsets, r_new_faces, r_side_faces);
	changed();
	return ok;
}

// ---------------------------------------------------------------------------
// Inset

// Ported from s&box PolygonMesh.Inset.cs InsetFaces and InsetTool.cs (individual mode insets
// each face as its own region). Returns the inner faces, which keep the selected indices.
bool PolygonMesh::inset_faces(const Vector<int> &p_faces, real_t p_distance, bool p_individual, Vector<int> *r_new_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	if (sel.is_empty()) {
		return false;
	}
	bool any = false;
	Vector<int> ring;
	if (p_individual) {
		for (int f : sel) {
			any = inset_region(this, Vector<int>({ f }), p_distance, &ring) || any;
		}
	} else {
		any = inset_region(this, sel, p_distance, &ring);
	}
	// When the amount was clamped, ring vertices meet (the inner face of a 2 x 1 rectangle
	// shrinks to a line, a square's to a point). Weld them as s&box does, which drops the
	// collapsed inner faces and turns the connecting quads there into triangles.
	LocalVector<int> face_remap;
	Vector<int> inner = sel;
	// An empty list would make _weld_vertices() weld the whole mesh, so only weld when there is a ring.
	if (ring.size() >= 2 && _weld_vertices(ring, 0.001, &face_remap) > 0) {
		inner.clear();
		for (int f : sel) {
			if (face_remap[f] >= 0) {
				inner.push_back(face_remap[f]);
			}
		}
	}
	if (r_new_faces) {
		*r_new_faces = inner;
	}
	changed();
	return any;
}

// ---------------------------------------------------------------------------
// Flip

void PolygonMesh::flip_faces(const Vector<int> &p_faces) {
	for (int f : sorted_valid_faces(this, p_faces)) {
		flip_loop(faces[f].corners);
	}
	changed();
}

// Ported from s&box PolygonMesh.cs FlipAllFaces. Corner texture coordinates stay with their
// vertices, which matches s&box recomputing them from unchanged texture parameters.
void PolygonMesh::flip_all_faces() {
	for (Face &f : faces) {
		flip_loop(f.corners);
	}
	changed();
}

// ---------------------------------------------------------------------------
// Detach

// Ported from s&box PolygonMesh.cs DetachFaces (BevelFaces without connecting faces):
// vertices shared with unselected faces are duplicated for the selection.
void PolygonMesh::detach_faces(const Vector<int> &p_faces, Vector<int> *r_new_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	HashSet<int> sel_set;
	for (int f : sel) {
		sel_set.insert(f);
	}
	HashSet<int> used_outside;
	for (uint32_t f = 0; f < faces.size(); f++) {
		if (!sel_set.has(f)) {
			for (const Corner &k : faces[f].corners) {
				used_outside.insert(k.vertex);
			}
		}
	}
	HashMap<int, int> remap;
	for (int f : sel) {
		for (Corner &k : faces[f].corners) {
			if (!used_outside.has(k.vertex)) {
				continue;
			}
			int *existing = remap.getptr(k.vertex);
			if (existing) {
				k.vertex = *existing;
			} else {
				int v = vertices.size();
				vertices.push_back(vertices[k.vertex]);
				remap[k.vertex] = v;
				k.vertex = v;
			}
		}
	}
	if (r_new_faces) {
		*r_new_faces = sel;
	}
	changed();
}

// ---------------------------------------------------------------------------
// Combine

// Ported from s&box PolygonMesh.cs CombineFaces / DissolveEdges: edges shared by coplanar
// selected faces are dissolved, then vertices left between two colinear edges are removed.
// Returns the index of the first combined face, or -1 if nothing was merged.
int PolygonMesh::combine_faces(const Vector<int> &p_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	if (sel.size() < 2) {
		return -1;
	}
	struct Group {
		LocalVector<Corner> loop;
		Vector3 normal;
		int index = -1;
		int material = -1;
		bool alive = true;
		bool merged = false;
	};
	LocalVector<Group> groups;
	for (int f : sel) {
		Group g;
		g.loop = faces[f].corners;
		g.normal = get_face_normal(f);
		g.index = f;
		g.material = faces[f].material;
		groups.push_back(g);
	}
	const real_t planar_tolerance = 0.01;
	bool progress = true;
	while (progress) {
		progress = false;
		for (uint32_t i = 0; i < groups.size(); i++) {
			if (!groups[i].alive) {
				continue;
			}
			for (uint32_t j = i + 1; j < groups.size(); j++) {
				if (!groups[j].alive || groups[i].normal.dot(groups[j].normal) < 1.0 - planar_tolerance) {
					continue;
				}
				LocalVector<Corner> merged;
				if (!merge_loops(groups[i].loop, groups[j].loop, merged)) {
					continue;
				}
				groups[i].loop = merged;
				groups[i].index = MIN(groups[i].index, groups[j].index);
				groups[i].merged = true;
				groups[j].alive = false;
				progress = true;
			}
		}
	}
	Vector<int> remove;
	Vector<int> kept_indices;
	for (Group &g : groups) {
		if (!g.alive) {
			continue;
		}
		if (g.merged) {
			kept_indices.push_back(g.index);
		}
	}
	// Assign merged loops to their lowest original index and drop the other members.
	HashSet<int> keep_set;
	for (Group &g : groups) {
		if (g.alive) {
			faces[g.index].corners = g.loop;
			faces[g.index].material = g.material;
			keep_set.insert(g.index);
		}
	}
	for (int f : sel) {
		if (!keep_set.has(f)) {
			remove.push_back(f);
		}
	}
	if (kept_indices.is_empty()) {
		return -1;
	}
	kept_indices.sort();
	int first = kept_indices[0];
	int shift = 0;
	for (int f : remove) {
		if (f < first) {
			shift++;
		}
	}
	first -= shift;
	Vector<int> merged_faces;
	for (int f : kept_indices) {
		int s = 0;
		for (int r : remove) {
			if (r < f) {
				s++;
			}
		}
		merged_faces.push_back(f - s);
	}
	remove_faces(remove);

	// Remove vertices between two colinear edges (s&box DissolveRemoveVertexCondition.Colinear).
	const real_t colinear_cos = Math::cos(Math::deg_to_rad(5.0));
	bool removed_any = true;
	while (removed_any) {
		removed_any = false;
		for (int f : merged_faces) {
			for (uint32_t i = 0; i < faces[f].corners.size() && !removed_any; i++) {
				int v = faces[f].corners[i].vertex;
				Vector<Vector2i> ves = get_vertex_edges(v);
				if (ves.size() != 2) {
					continue;
				}
				int u = ves[0].x == v ? ves[0].y : ves[0].x;
				int w = ves[1].x == v ? ves[1].y : ves[1].x;
				Vector3 d0 = (vertices[v] - vertices[u]).normalized();
				Vector3 d1 = (vertices[w] - vertices[v]).normalized();
				if (d0.dot(d1) < colinear_cos) {
					continue;
				}
				Vector<int> vfs = get_vertex_faces(v);
				bool ok = true;
				for (int vf : vfs) {
					if (faces[vf].corners.size() <= 3) {
						ok = false;
					}
				}
				if (!ok) {
					continue;
				}
				for (int vf : vfs) {
					LocalVector<Corner> &cs = faces[vf].corners;
					int c = find_corner(vf, v);
					if (c >= 0) {
						// The previous corner's edge now runs to the next corner.
						cs.remove_at(c);
					}
				}
				changed();
				removed_any = true;
			}
			if (removed_any) {
				break;
			}
		}
	}
	remove_unused_vertices();
	changed();
	return first;
}

// ---------------------------------------------------------------------------
// Collapse

// Ported from s&box PolygonMesh.cs CollapseFace: each face becomes one vertex at the center
// of its corners. Faces sharing vertices collapse together. Neighboring faces lose the
// collapsed corners; faces left with fewer than three corners are removed, as are vertices
// no face uses any more.
void PolygonMesh::collapse_faces(const Vector<int> &p_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	if (sel.is_empty()) {
		return;
	}
	LocalVector<int> parent;
	parent.resize(vertices.size());
	for (uint32_t i = 0; i < parent.size(); i++) {
		parent[i] = i;
	}
	auto find_root = [&](int p_v) {
		while (parent[p_v] != p_v) {
			parent[p_v] = parent[parent[p_v]];
			p_v = parent[p_v];
		}
		return p_v;
	};
	for (int f : sel) {
		const LocalVector<Corner> &cs = faces[f].corners;
		int r0 = find_root(cs[0].vertex);
		for (uint32_t i = 1; i < cs.size(); i++) {
			int r = find_root(cs[i].vertex);
			if (r != r0) {
				parent[r] = r0;
			}
		}
	}
	HashMap<int, Vector3> sums;
	HashMap<int, int> counts;
	HashSet<int> members;
	for (int f : sel) {
		for (const Corner &k : faces[f].corners) {
			if (members.has(k.vertex)) {
				continue;
			}
			members.insert(k.vertex);
			int r = find_root(k.vertex);
			sums[r] += vertices[k.vertex];
			counts[r] += 1;
		}
	}
	for (const KeyValue<int, Vector3> &kv : sums) {
		vertices[kv.key] = kv.value / counts[kv.key];
	}
	HashSet<int> sel_set;
	for (int f : sel) {
		sel_set.insert(f);
	}
	LocalVector<Face> kept;
	for (uint32_t f = 0; f < faces.size(); f++) {
		if (sel_set.has(f)) {
			continue;
		}
		Face face = faces[f];
		for (Corner &k : face.corners) {
			if (members.has(k.vertex)) {
				k.vertex = find_root(k.vertex);
			}
		}
		remove_consecutive_duplicates(face.corners);
		if (face.corners.size() >= 3) {
			kept.push_back(face);
		}
	}
	faces = kept;
	changed();
	remove_unused_vertices();
	changed();
}

// ---------------------------------------------------------------------------
// Triangulate

void PolygonMesh::triangulate_faces(const Vector<int> &p_faces) {
	for (int f : sorted_valid_faces(this, p_faces)) {
		const LocalVector<Corner> old(faces[f].corners);
		int n = old.size();
		if (n <= 3) {
			continue;
		}
		Vector<int> tris = triangulate_face(f);
		if (tris.size() < 3) {
			continue;
		}
		for (int t = 0; t + 2 < tris.size(); t += 3) {
			Face tri;
			tri.material = faces[f].material;
			for (int c = 0; c < 3; c++) {
				int ci = tris[t + c];
				int cn = tris[t + (c + 1) % 3];
				Corner k = old[ci];
				// Original edges keep their smoothing; new diagonals use the default.
				k.edge_smoothing = (ci + 1) % n == cn ? old[ci].edge_smoothing : uint8_t(EDGE_SMOOTHING_DEFAULT);
				tri.corners.push_back(k);
			}
			if (t == 0) {
				faces[f] = tri;
			} else {
				faces.push_back(tri);
			}
		}
	}
	changed();
}

// ---------------------------------------------------------------------------
// Quad slice

// Ported from s&box PolygonMesh.cs QuadSliceFaces. Edge vertices are shared with the
// neighboring faces, so the slice leaves no T-junctions.
void PolygonMesh::quad_slice_faces(const Vector<int> &p_faces, int p_cuts_x, int p_cuts_y, Vector<int> *r_new_faces) {
	int cuts_x = MAX(p_cuts_x, 0);
	int cuts_y = MAX(p_cuts_y, 0);
	Vector<int> result;
	for (int f : sorted_valid_faces(this, p_faces)) {
		result.append_array(quad_slice_face(this, f, cuts_x, cuts_y));
	}
	if (r_new_faces) {
		result.sort();
		*r_new_faces = result;
	}
	changed();
}

// ---------------------------------------------------------------------------
// Subdivide

// Ported from s&box PolygonMesh.Subdivision.cs SubdivideFace: each face splits into quads
// joining its corners, edge midpoints and center. Midpoints are inserted into unselected
// neighbors too, so no T-junctions remain. With p_smooth the new and old points take
// Catmull-Clark positions (s&box only builds the topology); boundary vertices of the
// selection stay put and open mesh borders use the crease rules.
void PolygonMesh::subdivide_faces(const Vector<int> &p_faces, bool p_smooth) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	if (sel.is_empty()) {
		return;
	}
	HashSet<int> sel_set;
	for (int f : sel) {
		sel_set.insert(f);
	}
	const LocalVector<Vector3> original(vertices);

	// Original adjacency, for smoothing.
	HashMap<uint64_t, LocalVector<int>> edge_faces;
	HashMap<int, LocalVector<int>> vertex_faces_map;
	HashMap<int, HashSet<int>> vertex_neighbors;
	for (uint32_t f = 0; f < faces.size(); f++) {
		const LocalVector<Corner> &cs = faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			edge_faces[edge_key(a, b)].push_back(f);
			LocalVector<int> &vf = vertex_faces_map[a];
			if (!vf.has(f)) {
				vf.push_back(f);
			}
			vertex_neighbors[a].insert(b);
			vertex_neighbors[b].insert(a);
		}
	}
	HashMap<int, Vector3> face_points;
	for (uint32_t f = 0; f < faces.size(); f++) {
		face_points[f] = get_face_center(f);
	}

	// Edge midpoints.
	HashMap<uint64_t, int> edge_mid;
	for (int f : sel) {
		const LocalVector<Corner> &cs = faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			uint64_t key = edge_key(a, b);
			if (!edge_mid.has(key)) {
				edge_mid[key] = vertices.size();
				vertices.push_back((original[a] + original[b]) * 0.5);
			}
		}
	}

	// Smoothed positions, from the original geometry.
	HashMap<int, Vector3> new_positions;
	if (p_smooth) {
		for (const KeyValue<uint64_t, int> &kv : edge_mid) {
			const LocalVector<int> &efs = edge_faces[kv.key];
			Vector2i e = key_edge(kv.key);
			if (efs.size() == 2 && sel_set.has(efs[0]) && sel_set.has(efs[1])) {
				new_positions[kv.value] = (original[e.x] + original[e.y] + face_points[efs[0]] + face_points[efs[1]]) * 0.25;
			}
		}
		HashSet<int> sel_vertices;
		for (int f : sel) {
			for (const Corner &k : faces[f].corners) {
				sel_vertices.insert(k.vertex);
			}
		}
		for (int v : sel_vertices) {
			const LocalVector<int> &vfs = vertex_faces_map[v];
			bool all_selected = true;
			for (int f : vfs) {
				if (!sel_set.has(f)) {
					all_selected = false;
					break;
				}
			}
			if (!all_selected) {
				continue;
			}
			LocalVector<int> open_neighbors;
			int edge_count = 0;
			Vector3 r_sum;
			for (int n : vertex_neighbors[v]) {
				edge_count++;
				r_sum += (original[v] + original[n]) * 0.5;
				if (edge_faces[edge_key(v, n)].size() == 1) {
					open_neighbors.push_back(n);
				}
			}
			if (open_neighbors.is_empty()) {
				int valence = edge_count;
				if (valence < 3 || vfs.is_empty()) {
					continue;
				}
				Vector3 f_avg;
				for (int f : vfs) {
					f_avg += face_points[f];
				}
				f_avg /= vfs.size();
				Vector3 r_avg = r_sum / edge_count;
				new_positions[v] = (f_avg + r_avg * 2.0 + original[v] * (valence - 3)) / valence;
			} else if (open_neighbors.size() == 2) {
				new_positions[v] = (original[open_neighbors[0]] + original[v] * 6.0 + original[open_neighbors[1]]) / 8.0;
			}
		}
	}

	// Insert midpoints into unselected faces using subdivided edges.
	for (uint32_t f = 0; f < faces.size(); f++) {
		if (sel_set.has(f)) {
			continue;
		}
		LocalVector<Corner> &cs = faces[f].corners;
		bool touched = false;
		LocalVector<Corner> rebuilt;
		for (uint32_t i = 0; i < cs.size(); i++) {
			const Corner &c0 = cs[i];
			const Corner &c1 = cs[(i + 1) % cs.size()];
			rebuilt.push_back(c0);
			const int *mid = edge_mid.getptr(edge_key(c0.vertex, c1.vertex));
			if (mid) {
				rebuilt.push_back(lerp_corner(c0, c1, 0.5, *mid));
				touched = true;
			}
		}
		if (touched) {
			cs = rebuilt;
		}
	}

	// Split the selected faces.
	for (int f : sel) {
		const LocalVector<Corner> cs(faces[f].corners);
		int n = cs.size();
		int center = vertices.size();
		vertices.push_back(face_points[f]);
		if (p_smooth) {
			new_positions[center] = face_points[f];
		}
		Corner cc;
		cc.vertex = center;
		cc.uv = Vector2();
		cc.color = Color(0, 0, 0, 0);
		cc.blend = Color(0, 0, 0, 0);
		for (const Corner &k : cs) {
			cc.uv += k.uv / n;
			cc.color += k.color * (1.0 / n);
			cc.blend += k.blend * (1.0 / n);
		}
		cc.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
		int material = faces[f].material;
		for (int i = 0; i < n; i++) {
			const Corner &prev = cs[(i + n - 1) % n];
			const Corner &cur = cs[i];
			const Corner &next = cs[(i + 1) % n];
			Face q;
			q.material = material;
			Corner c0 = cur;
			Corner c1 = lerp_corner(cur, next, 0.5, edge_mid[edge_key(cur.vertex, next.vertex)]);
			c1.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
			Corner c3 = lerp_corner(prev, cur, 0.5, edge_mid[edge_key(prev.vertex, cur.vertex)]);
			c3.edge_smoothing = prev.edge_smoothing;
			q.corners.push_back(c0);
			q.corners.push_back(c1);
			q.corners.push_back(cc);
			q.corners.push_back(c3);
			if (i == 0) {
				faces[f] = q;
			} else {
				faces.push_back(q);
			}
		}
	}
	for (const KeyValue<int, Vector3> &kv : new_positions) {
		vertices[kv.key] = kv.value;
	}
	changed();
}

// ---------------------------------------------------------------------------
// Thicken

// Ported from s&box PolygonMesh.cs ThickenFaces. Each island of faces whose border is open
// gets a reversed copy p_amount behind it (along the averaged vertex normals) and walls along
// the border, closing it into a shell. A negative amount grows the shell in front of the
// faces instead. Islands with a border shared with other faces are skipped. Returns the
// source faces of the thickened islands, like s&box.
bool PolygonMesh::thicken_faces(const Vector<int> &p_faces, real_t p_amount, Vector<int> *r_new_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	Vector<int> result;
	bool any = false;
	if (sel.is_empty() || Math::is_zero_approx(p_amount)) {
		if (r_new_faces) {
			*r_new_faces = result;
		}
		return false;
	}
	for (const Vector<int> &island : find_face_islands(this, sel)) {
		HashMap<uint64_t, int> island_edge_count;
		for (int f : island) {
			const LocalVector<Corner> &cs = faces[f].corners;
			for (uint32_t i = 0; i < cs.size(); i++) {
				island_edge_count[edge_key(cs[i].vertex, cs[(i + 1) % cs.size()].vertex)] += 1;
			}
		}
		// Every border edge must be open in the whole mesh.
		HashMap<uint64_t, int> mesh_edge_count;
		for (const Face &face : faces) {
			for (uint32_t i = 0; i < face.corners.size(); i++) {
				uint64_t key = edge_key(face.corners[i].vertex, face.corners[(i + 1) % face.corners.size()].vertex);
				if (island_edge_count.has(key)) {
					mesh_edge_count[key] += 1;
				}
			}
		}
		bool has_border = false;
		bool all_open = true;
		for (const KeyValue<uint64_t, int> &kv : island_edge_count) {
			if (kv.value == 1) {
				has_border = true;
				if (mesh_edge_count[kv.key] != 1) {
					all_open = false;
					break;
				}
			}
		}
		if (!has_border || !all_open) {
			continue;
		}
		real_t amount = p_amount;
		if (amount < 0) {
			for (int f : island) {
				flip_loop(faces[f].corners);
			}
			amount = -amount;
		}
		HashMap<int, Vector3> normals;
		for (int f : island) {
			Vector3 n = get_face_normal(f);
			for (const Corner &k : faces[f].corners) {
				normals[k.vertex] += n;
			}
		}
		HashMap<int, int> back;
		for (const KeyValue<int, Vector3> &kv : normals) {
			Vector3 n = kv.value.length_squared() > CMP_EPSILON2 ? kv.value.normalized() : Vector3();
			back[kv.key] = vertices.size();
			vertices.push_back(vertices[kv.key] - n * amount);
		}
		Vector<int> new_faces;
		for (int f : island) {
			Face copy = faces[f];
			for (Corner &k : copy.corners) {
				k.vertex = back[k.vertex];
			}
			flip_loop(copy.corners);
			faces.push_back(copy);
		}
		for (int f : island) {
			const LocalVector<Corner> cs(faces[f].corners);
			for (uint32_t i = 0; i < cs.size(); i++) {
				const Corner &a = cs[i];
				const Corner &b = cs[(i + 1) % cs.size()];
				if (island_edge_count[edge_key(a.vertex, b.vertex)] != 1) {
					continue;
				}
				// The face has a -> b, the back copy b' -> a'; the wall is b, a, a', b'.
				Face wall;
				wall.material = faces[f].material;
				Corner c0 = b, c1 = a, c2 = a, c3 = b;
				c2.vertex = back[a.vertex];
				c3.vertex = back[b.vertex];
				c0.edge_smoothing = a.edge_smoothing;
				c1.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				c2.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				c3.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				wall.corners.push_back(c0);
				wall.corners.push_back(c1);
				wall.corners.push_back(c2);
				wall.corners.push_back(c3);
				new_faces.push_back(faces.size());
				faces.push_back(wall);
			}
		}
		changed();
		align_new_faces(this, new_faces);
		result.append_array(island);
		any = true;
	}
	if (r_new_faces) {
		result.sort();
		*r_new_faces = result;
	}
	changed();
	return any;
}

// ---------------------------------------------------------------------------
// Duplicate

// Copies of the faces on their own vertices, moved by p_offset (s&box FaceTool duplicate).
void PolygonMesh::duplicate_faces(const Vector<int> &p_faces, const Vector3 &p_offset, Vector<int> *r_new_faces) {
	Vector<int> sel = sorted_valid_faces(this, p_faces);
	Vector<int> result;
	HashMap<int, int> remap;
	for (int f : sel) {
		Face copy = faces[f];
		for (Corner &k : copy.corners) {
			int *existing = remap.getptr(k.vertex);
			if (existing) {
				k.vertex = *existing;
			} else {
				int v = vertices.size();
				vertices.push_back(vertices[k.vertex] + p_offset);
				remap[k.vertex] = v;
				k.vertex = v;
			}
		}
		result.push_back(faces.size());
		faces.push_back(copy);
	}
	if (r_new_faces) {
		*r_new_faces = result;
	}
	changed();
}
