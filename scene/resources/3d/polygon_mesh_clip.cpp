// PolygonMesh mesh-wide operations: plane clipping and splitting, mirroring, booleans,
// merging, transforming and island separation.
//
// Portions ported from s&box, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh.Clip.cs, PolygonMesh.Boolean.cs
// and game/addons/tools/Code/Scene/Mesh/Tools/ClipTool.cs, MirrorTool.cs, BooleanTool.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "scene/resources/3d/polygon_mesh.h"

#include "core/math/geometry_2d.h"
#include "core/math/math_funcs.h"
#include "core/math/vector3i.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"
#include "core/templates/pair.h"
#include "core/variant/typed_array.h"

typedef PolygonMesh::Corner ClipCorner;
typedef PolygonMesh::Face ClipFace;

namespace {

// Distance within which a point counts as lying on a cutting plane (meters).
const real_t CLIP_EPSILON = 0.0001;
// Offset of the probe points used to classify boolean fragments (meters).
const real_t BOOLEAN_PROBE = 0.001;
// Welding and T-junction tolerance for boolean results (meters).
const real_t BOOLEAN_WELD = 0.0001;

ClipCorner lerp_attributes(const ClipCorner &p_a, const ClipCorner &p_b, real_t p_t, int p_vertex) {
	ClipCorner c;
	c.vertex = p_vertex;
	c.uv = p_a.uv.lerp(p_b.uv, p_t);
	c.color = p_a.color.lerp(p_b.color, p_t);
	c.blend = p_a.blend.lerp(p_b.blend, p_t);
	c.edge_smoothing = p_a.edge_smoothing;
	return c;
}

// Reverse a corner loop, keeping each edge's smoothing on the corner that now starts it.
void flip_corner_loop(LocalVector<ClipCorner> &r_loop) {
	int n = r_loop.size();
	if (n < 3) {
		return;
	}
	LocalVector<ClipCorner> old(r_loop);
	for (int k = 0; k < n; k++) {
		int j = (n - k) % n;
		r_loop[k] = old[j];
		r_loop[k].edge_smoothing = old[(j + n - 1) % n].edge_smoothing;
	}
}

void plane_basis(const Vector3 &p_normal, Vector3 &r_t, Vector3 &r_b) {
	r_t = p_normal.get_any_perpendicular();
	r_b = p_normal.cross(r_t);
}

// Newell normal for clockwise-from-the-front loops (matches PolygonMesh::get_face_normal).
Vector3 points_normal(const LocalVector<Vector3> &p_points) {
	Vector3 n;
	for (uint32_t i = 0; i < p_points.size(); i++) {
		n += p_points[(i + 1) % p_points.size()].cross(p_points[i]);
	}
	real_t len = n.length();
	return len > CMP_EPSILON2 ? n / len : Vector3();
}

Vector<Vector2> project_points(const LocalVector<Vector3> &p_points, const Vector3 &p_normal) {
	Vector3 t, b;
	plane_basis(p_normal, t, b);
	Vector<Vector2> r;
	r.resize(p_points.size());
	for (uint32_t i = 0; i < p_points.size(); i++) {
		r.write[i] = Vector2(p_points[i].dot(t), p_points[i].dot(b));
	}
	return r;
}

bool point_in_points(const LocalVector<Vector3> &p_points, const Vector3 &p_normal, const Vector3 &p_point) {
	Vector3 t, b;
	plane_basis(p_normal, t, b);
	return Geometry2D::is_point_in_polygon(Vector2(p_point.dot(t), p_point.dot(b)), project_points(p_points, p_normal));
}

LocalVector<Vector3> face_points(const PolygonMesh *p_mesh, int p_face) {
	LocalVector<Vector3> r;
	for (const ClipCorner &k : p_mesh->faces[p_face].corners) {
		r.push_back(p_mesh->vertices[k.vertex]);
	}
	return r;
}

int8_t side_of(real_t p_distance) {
	return p_distance > CLIP_EPSILON ? 1 : (p_distance < -CLIP_EPSILON ? -1 : 0);
}

// Ported from s&box PolygonMesh.Clip.cs FaceCutter (GenerateCrossingPoints, SortCrossingPoints,
// BuildNewEdges). The crossing points must already be in the loop, so every edge between
// the two sides passes through a point on the plane. Points on the plane are sorted along
// the cut line and consecutive pairs whose chord runs inside the polygon split it. Returns
// the pieces as lists of loop indices.
void split_loop_at_plane(const LocalVector<Vector3> &p_points, const LocalVector<int8_t> &p_sides, const Vector3 &p_face_normal, const Vector3 &p_plane_normal, LocalVector<LocalVector<int>> &r_pieces) {
	r_pieces.clear();
	int n = p_points.size();
	LocalVector<int> all;
	for (int i = 0; i < n; i++) {
		all.push_back(i);
	}
	r_pieces.push_back(std::move(all));
	Vector3 dir = p_plane_normal.cross(p_face_normal);
	if (dir.length_squared() < CMP_EPSILON2) {
		return;
	}
	LocalVector<int> on;
	for (int i = 0; i < n; i++) {
		if (p_sides[i] == 0) {
			on.push_back(i);
		}
	}
	for (uint32_t i = 1; i < on.size(); i++) {
		for (uint32_t j = i; j > 0 && p_points[on[j]].dot(dir) < p_points[on[j - 1]].dot(dir); j--) {
			SWAP(on[j], on[j - 1]);
		}
	}
	Vector3 bt, bb;
	plane_basis(p_face_normal, bt, bb);
	for (uint32_t k = 0; k + 1 < on.size(); k++) {
		int a = on[k];
		int b = on[k + 1];
		if (p_points[a].distance_squared_to(p_points[b]) < CMP_EPSILON2) {
			continue;
		}
		for (uint32_t pi = 0; pi < r_pieces.size(); pi++) {
			const LocalVector<int> &piece = r_pieces[pi];
			int m = piece.size();
			int ia = piece.find(a);
			int ib = piece.find(b);
			if (ia < 0 || ib < 0) {
				continue;
			}
			int diff = Math::abs(ia - ib);
			if (diff == 1 || diff == m - 1) {
				continue;
			}
			Vector<Vector2> polygon;
			for (int idx : piece) {
				polygon.push_back(Vector2(p_points[idx].dot(bt), p_points[idx].dot(bb)));
			}
			Vector3 mid = (p_points[a] + p_points[b]) * 0.5;
			if (!Geometry2D::is_point_in_polygon(Vector2(mid.dot(bt), mid.dot(bb)), polygon)) {
				continue;
			}
			LocalVector<int> first, second;
			for (int q = ia;; q = (q + 1) % m) {
				first.push_back(piece[q]);
				if (q == ib) {
					break;
				}
			}
			for (int q = ib;; q = (q + 1) % m) {
				second.push_back(piece[q]);
				if (q == ia) {
					break;
				}
			}
			r_pieces[pi] = first;
			r_pieces.push_back(std::move(second));
			break;
		}
	}
}

// Side of a split piece: +1 front, -1 back, 0 when it lies on the plane.
int8_t piece_side(const LocalVector<int> &p_piece, const LocalVector<int8_t> &p_sides, const LocalVector<Vector3> &p_points, const Plane &p_plane) {
	bool front = false, back = false;
	Vector3 center;
	for (int i : p_piece) {
		front = front || p_sides[i] > 0;
		back = back || p_sides[i] < 0;
		center += p_points[i];
	}
	if (front && back) {
		return p_plane.distance_to(center / p_piece.size()) >= 0 ? 1 : -1;
	}
	return front ? 1 : (back ? -1 : 0);
}

// s&box FaceCutter.Cut: a face lying in the plane belongs to the back when it faces the
// same way as the plane.
int8_t resolve_coplanar(int8_t p_side, const Vector3 &p_face_normal, const Vector3 &p_plane_normal) {
	if (p_side != 0) {
		return p_side;
	}
	return p_face_normal.dot(p_plane_normal) > 0 ? -1 : 1;
}

HashMap<uint64_t, int> count_edges(const PolygonMesh *p_mesh) {
	HashMap<uint64_t, int> counts;
	for (const ClipFace &f : p_mesh->faces) {
		for (uint32_t i = 0; i < f.corners.size(); i++) {
			counts[PolygonMesh::edge_key(f.corners[i].vertex, f.corners[(i + 1) % f.corners.size()].vertex)] += 1;
		}
	}
	return counts;
}

// Proper intersection of two 2D segments (touching endpoints do not count).
bool segments_cross(const Vector2 &p_a, const Vector2 &p_b, const Vector2 &p_c, const Vector2 &p_d) {
	auto orient = [](const Vector2 &p_p, const Vector2 &p_q, const Vector2 &p_r) {
		return (p_q - p_p).cross(p_r - p_p);
	};
	real_t d1 = orient(p_c, p_d, p_a);
	real_t d2 = orient(p_c, p_d, p_b);
	real_t d3 = orient(p_a, p_b, p_c);
	real_t d4 = orient(p_a, p_b, p_d);
	const real_t e = CMP_EPSILON2;
	return ((d1 > e && d2 < -e) || (d1 < -e && d2 > e)) && ((d3 > e && d4 < -e) || (d3 < -e && d4 > e));
}

struct CapEdge {
	int from = -1;
	int to = -1;
	int material = -1;
};

// Ported from s&box PolygonMesh.cs CreateFaceInEdgeLoop, as used by ClipFacesByPlaneAndCap:
// fills the loops formed by the cap edges. Loops wound against the expected cap normal are
// holes; each is joined to the loop around it with a bridge edge (a keyhole polygon).
void cap_loops(PolygonMesh *p_mesh, const LocalVector<CapEdge> &p_edges, const Vector3 &p_normal, Vector<int> &r_new_faces) {
	HashMap<int, LocalVector<int>> outgoing;
	for (uint32_t i = 0; i < p_edges.size(); i++) {
		outgoing[p_edges[i].from].push_back(i);
	}
	LocalVector<bool> used;
	used.resize(p_edges.size());
	for (uint32_t i = 0; i < used.size(); i++) {
		used[i] = false;
	}
	struct Loop {
		LocalVector<int> vertices;
		int material = -1;
	};
	LocalVector<Loop> outers, holes;
	for (uint32_t start = 0; start < p_edges.size(); start++) {
		if (used[start]) {
			continue;
		}
		used[start] = true;
		Loop loop;
		loop.material = p_edges[start].material;
		loop.vertices.push_back(p_edges[start].from);
		int cur = p_edges[start].to;
		bool closed = false;
		for (uint32_t guard = 0; guard <= p_edges.size(); guard++) {
			if (cur == p_edges[start].from) {
				closed = true;
				break;
			}
			loop.vertices.push_back(cur);
			int next_edge = -1;
			LocalVector<int> *outs = outgoing.getptr(cur);
			if (outs) {
				for (int e : *outs) {
					if (!used[e]) {
						next_edge = e;
						break;
					}
				}
			}
			if (next_edge < 0) {
				break;
			}
			used[next_edge] = true;
			cur = p_edges[next_edge].to;
		}
		if (!closed || loop.vertices.size() < 3) {
			continue;
		}
		LocalVector<Vector3> pts;
		for (int v : loop.vertices) {
			pts.push_back(p_mesh->vertices[v]);
		}
		if (points_normal(pts).dot(p_normal) >= 0) {
			outers.push_back(loop);
		} else {
			holes.push_back(loop);
		}
	}

	Vector3 bt, bb;
	plane_basis(p_normal, bt, bb);
	auto to2d = [&](int p_v) {
		const Vector3 &p = p_mesh->vertices[p_v];
		return Vector2(p.dot(bt), p.dot(bb));
	};
	auto loop_polygon = [&](const LocalVector<int> &p_loop) {
		Vector<Vector2> r;
		for (int v : p_loop) {
			r.push_back(to2d(v));
		}
		return r;
	};
	// Each hole belongs to the smallest outer loop around it. With nested shells (a pipe inside a
	// pipe) the cross-section is outer A, hole A', outer B inside A' and hole B' inside B; B' lies
	// inside A too, but only B can be bridged to it.
	LocalVector<Vector<Vector2>> outer_polygons;
	LocalVector<real_t> outer_areas;
	for (const Loop &outer : outers) {
		Vector<Vector2> polygon = loop_polygon(outer.vertices);
		real_t area = 0;
		for (int i = 0; i < polygon.size(); i++) {
			area += polygon[i].cross(polygon[(i + 1) % polygon.size()]);
		}
		outer_polygons.push_back(polygon);
		outer_areas.push_back(Math::abs(area) * 0.5);
	}
	LocalVector<LocalVector<int>> outer_holes;
	outer_holes.resize(outers.size());
	for (uint32_t h = 0; h < holes.size(); h++) {
		Vector2 probe = to2d(holes[h].vertices[0]);
		int best = -1;
		for (uint32_t o = 0; o < outers.size(); o++) {
			if ((best < 0 || outer_areas[o] < outer_areas[best]) && Geometry2D::is_point_in_polygon(probe, outer_polygons[o])) {
				best = o;
			}
		}
		if (best >= 0) {
			outer_holes[best].push_back(h);
		}
	}
	for (uint32_t o = 0; o < outers.size(); o++) {
		LocalVector<int> &outer = outers[o].vertices;
		for (uint32_t hi_index = 0; hi_index < outer_holes[o].size(); hi_index++) {
			const LocalVector<int> &hole = holes[outer_holes[o][hi_index]].vertices;
			// The shortest bridge that crosses no other boundary edge.
			int best_o = -1, best_h = -1;
			real_t best = Math::INF;
			for (uint32_t oi = 0; oi < outer.size(); oi++) {
				for (uint32_t hi = 0; hi < hole.size(); hi++) {
					Vector2 a = to2d(outer[oi]);
					Vector2 b = to2d(hole[hi]);
					real_t d = a.distance_squared_to(b);
					if (d >= best) {
						continue;
					}
					bool blocked = false;
					auto check_loop = [&](const LocalVector<int> &p_loop) {
						for (uint32_t i = 0; i < p_loop.size() && !blocked; i++) {
							int e0 = p_loop[i];
							int e1 = p_loop[(i + 1) % p_loop.size()];
							if (e0 == outer[oi] || e1 == outer[oi] || e0 == hole[hi] || e1 == hole[hi]) {
								continue;
							}
							blocked = segments_cross(a, b, to2d(e0), to2d(e1));
						}
					};
					check_loop(outer);
					for (uint32_t other = 0; other < outer_holes[o].size() && !blocked; other++) {
						check_loop(holes[outer_holes[o][other]].vertices);
					}
					if (!blocked) {
						best = d;
						best_o = oi;
						best_h = hi;
					}
				}
			}
			if (best_o < 0) {
				continue;
			}
			LocalVector<int> merged;
			for (int i = 0; i <= best_o; i++) {
				merged.push_back(outer[i]);
			}
			for (uint32_t i = 0; i <= hole.size(); i++) {
				merged.push_back(hole[(best_h + i) % hole.size()]);
			}
			for (uint32_t i = best_o; i < outer.size(); i++) {
				merged.push_back(outer[i]);
			}
			outer = merged;
		}
		ClipFace face;
		face.material = outers[o].material;
		for (int v : outer) {
			ClipCorner c;
			c.vertex = v;
			face.corners.push_back(c);
		}
		r_new_faces.push_back(p_mesh->faces.size());
		p_mesh->faces.push_back(face);
	}
}

// ---------------------------------------------------------------------------
// Boolean helpers

struct BoolPoly {
	LocalVector<Vector3> points;
	LocalVector<ClipCorner> corners;
	Vector3 normal;
	int material = -1;
	int group = -1;
	AABB aabb;
};

AABB points_aabb(const LocalVector<Vector3> &p_points) {
	AABB r;
	for (uint32_t i = 0; i < p_points.size(); i++) {
		if (i == 0) {
			r.position = p_points[i];
		} else {
			r.expand_to(p_points[i]);
		}
	}
	return r;
}

LocalVector<BoolPoly> mesh_polys(const PolygonMesh *p_mesh, int p_group_base, const LocalVector<int> &p_material_map) {
	LocalVector<BoolPoly> r;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		BoolPoly p;
		p.corners = p_mesh->faces[f].corners;
		p.points = face_points(p_mesh, f);
		p.normal = p_mesh->get_face_normal(f);
		int m = p_mesh->faces[f].material;
		p.material = (m >= 0 && m < int(p_material_map.size())) ? p_material_map[m] : -1;
		p.group = p_group_base + f;
		p.aabb = points_aabb(p.points);
		if (p.normal != Vector3()) {
			r.push_back(p);
		}
	}
	return r;
}

LocalVector<Vector3> mesh_triangles(const PolygonMesh *p_mesh) {
	LocalVector<Vector3> r;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		const LocalVector<ClipCorner> &cs = p_mesh->faces[f].corners;
		for (int c : p_mesh->triangulate_face(f)) {
			r.push_back(p_mesh->vertices[cs[c].vertex]);
		}
	}
	return r;
}

// Generalized winding number (solid angle sum). About 1 inside a closed mesh, 0 outside,
// independent of the face winding and robust against rays grazing edges.
real_t winding_number(const LocalVector<Vector3> &p_triangles, const Vector3 &p_point) {
	double total = 0;
	for (uint32_t i = 0; i + 2 < p_triangles.size(); i += 3) {
		Vector3 a = p_triangles[i] - p_point;
		Vector3 b = p_triangles[i + 1] - p_point;
		Vector3 c = p_triangles[i + 2] - p_point;
		double la = a.length(), lb = b.length(), lc = c.length();
		double num = a.dot(b.cross(c));
		double den = la * lb * lc + a.dot(b) * lc + a.dot(c) * lb + b.dot(c) * la;
		total += 2.0 * Math::atan2(num, den);
	}
	return Math::abs(total) / (4.0 * Math::PI);
}

bool is_inside(const LocalVector<Vector3> &p_triangles, const AABB &p_aabb, const Vector3 &p_point) {
	if (!p_aabb.grow(BOOLEAN_PROBE).has_point(p_point)) {
		return false;
	}
	return winding_number(p_triangles, p_point) > 0.5;
}

// Splits a polygon by a plane. Returns false (and the polygon unchanged) when it does not
// straddle the plane.
bool split_poly(const BoolPoly &p_poly, const Plane &p_plane, LocalVector<BoolPoly> &r_out) {
	int n = p_poly.points.size();
	LocalVector<real_t> d;
	bool front = false, back = false;
	for (int i = 0; i < n; i++) {
		d.push_back(p_plane.distance_to(p_poly.points[i]));
		front = front || d[i] > CLIP_EPSILON;
		back = back || d[i] < -CLIP_EPSILON;
	}
	if (!front || !back) {
		r_out.push_back(p_poly);
		return false;
	}
	LocalVector<Vector3> pts;
	LocalVector<ClipCorner> corners;
	LocalVector<int8_t> sides;
	for (int i = 0; i < n; i++) {
		int j = (i + 1) % n;
		pts.push_back(p_poly.points[i]);
		corners.push_back(p_poly.corners[i]);
		sides.push_back(side_of(d[i]));
		int8_t si = side_of(d[i]);
		int8_t sj = side_of(d[j]);
		if (si * sj < 0) {
			real_t t = d[i] / (d[i] - d[j]);
			pts.push_back(p_poly.points[i].lerp(p_poly.points[j], t));
			corners.push_back(lerp_attributes(p_poly.corners[i], p_poly.corners[j], t, -1));
			sides.push_back(0);
		}
	}
	LocalVector<LocalVector<int>> pieces;
	split_loop_at_plane(pts, sides, p_poly.normal, p_plane.normal, pieces);
	for (const LocalVector<int> &piece : pieces) {
		BoolPoly q;
		q.normal = p_poly.normal;
		q.material = p_poly.material;
		q.group = p_poly.group;
		for (uint32_t k = 0; k < piece.size(); k++) {
			q.points.push_back(pts[piece[k]]);
			ClipCorner c = corners[piece[k]];
			if (piece[(k + 1) % piece.size()] != (piece[k] + 1) % int(pts.size())) {
				c.edge_smoothing = PolygonMesh::EDGE_SMOOTHING_DEFAULT;
			}
			q.corners.push_back(c);
		}
		q.aabb = points_aabb(q.points);
		r_out.push_back(q);
	}
	return true;
}

// Cuts every polygon by the planes of the other operand's faces it overlaps (s&box
// PolygonMesh.Boolean.cs ProcessOperand). Afterwards no fragment crosses the other surface.
LocalVector<BoolPoly> fragment(const LocalVector<BoolPoly> &p_polys, const LocalVector<BoolPoly> &p_cutters) {
	LocalVector<BoolPoly> result;
	for (const BoolPoly &poly : p_polys) {
		LocalVector<BoolPoly> frags;
		frags.push_back(poly);
		AABB box = poly.aabb.grow(CLIP_EPSILON * 10);
		for (const BoolPoly &cutter : p_cutters) {
			if (!cutter.aabb.grow(CLIP_EPSILON * 10).intersects(box)) {
				continue;
			}
			Plane plane(cutter.normal, cutter.points[0]);
			LocalVector<BoolPoly> next;
			for (const BoolPoly &f : frags) {
				split_poly(f, plane, next);
			}
			frags = next;
		}
		for (const BoolPoly &f : frags) {
			result.push_back(f);
		}
	}
	return result;
}

// A point well inside the polygon: the centroid of its largest triangle.
Vector3 interior_point(const BoolPoly &p_poly) {
	Vector<Vector2> polygon = project_points(p_poly.points, p_poly.normal);
	Vector<int> tris = Geometry2D::triangulate_polygon(polygon);
	Vector3 best_point;
	real_t best = -1;
	for (int i = 0; i + 2 < tris.size(); i += 3) {
		const Vector3 &a = p_poly.points[tris[i]];
		const Vector3 &b = p_poly.points[tris[i + 1]];
		const Vector3 &c = p_poly.points[tris[i + 2]];
		real_t area = (b - a).cross(c - a).length_squared();
		if (area > best) {
			best = area;
			best_point = (a + b + c) / 3.0;
		}
	}
	if (best < 0) {
		for (const Vector3 &p : p_poly.points) {
			best_point += p;
		}
		best_point /= MAX(1, int(p_poly.points.size()));
	}
	return best_point;
}

bool on_surface(const LocalVector<BoolPoly> &p_polys, const Vector3 &p_point) {
	for (const BoolPoly &poly : p_polys) {
		if (Math::abs(poly.normal.dot(p_point - poly.points[0])) > CLIP_EPSILON * 10) {
			continue;
		}
		if (!poly.aabb.grow(CLIP_EPSILON * 10).has_point(p_point)) {
			continue;
		}
		if (point_in_points(poly.points, poly.normal, p_point)) {
			return true;
		}
	}
	return false;
}

class Welder {
	HashMap<Vector3i, LocalVector<int>> grid;
	real_t cell;
	real_t tolerance;

public:
	LocalVector<Vector3> points;

	explicit Welder(real_t p_tolerance) :
			cell(p_tolerance * 4.0), tolerance(p_tolerance) {}

	int add(const Vector3 &p_point) {
		Vector3i key = Vector3i((p_point / cell).floor());
		for (int x = -1; x <= 1; x++) {
			for (int y = -1; y <= 1; y++) {
				for (int z = -1; z <= 1; z++) {
					const LocalVector<int> *bucket = grid.getptr(key + Vector3i(x, y, z));
					if (!bucket) {
						continue;
					}
					for (int i : *bucket) {
						if (points[i].distance_squared_to(p_point) <= tolerance * tolerance) {
							return i;
						}
					}
				}
			}
		}
		int index = points.size();
		points.push_back(p_point);
		grid[key].push_back(index);
		return index;
	}
};

// Remove consecutive corners on the same vertex.
void remove_repeats(LocalVector<ClipCorner> &r_loop) {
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

// Insert vertices that lie inside open edges into those edges, so faces cut independently
// share their edges again.
void fix_t_junctions(PolygonMesh *p_mesh, real_t p_tolerance) {
	for (int iteration = 0; iteration < 8; iteration++) {
		HashMap<uint64_t, int> counts = count_edges(p_mesh);
		HashSet<int> candidates;
		for (const KeyValue<uint64_t, int> &kv : counts) {
			if (kv.value == 1) {
				Vector2i e = PolygonMesh::key_edge(kv.key);
				candidates.insert(e.x);
				candidates.insert(e.y);
			}
		}
		if (candidates.is_empty()) {
			return;
		}
		bool inserted = false;
		for (ClipFace &face : p_mesh->faces) {
			LocalVector<ClipCorner> rebuilt;
			bool touched = false;
			int n = face.corners.size();
			for (int i = 0; i < n; i++) {
				const ClipCorner &c0 = face.corners[i];
				const ClipCorner &c1 = face.corners[(i + 1) % n];
				rebuilt.push_back(c0);
				if (counts[PolygonMesh::edge_key(c0.vertex, c1.vertex)] != 1) {
					continue;
				}
				const Vector3 a = p_mesh->vertices[c0.vertex];
				const Vector3 b = p_mesh->vertices[c1.vertex];
				const Vector3 ab = b - a;
				real_t len2 = ab.length_squared();
				if (len2 < CMP_EPSILON2) {
					continue;
				}
				LocalVector<Pair<real_t, int>> hits;
				for (int v : candidates) {
					if (v == c0.vertex || v == c1.vertex) {
						continue;
					}
					const Vector3 &p = p_mesh->vertices[v];
					real_t t = (p - a).dot(ab) / len2;
					if (t <= 0 || t >= 1) {
						continue;
					}
					if ((a + ab * t).distance_squared_to(p) <= p_tolerance * p_tolerance && (p - a).length() > p_tolerance && (p - b).length() > p_tolerance) {
						hits.push_back(Pair<real_t, int>(t, v));
					}
				}
				for (uint32_t x = 1; x < hits.size(); x++) {
					for (uint32_t y = x; y > 0 && hits[y].first < hits[y - 1].first; y--) {
						SWAP(hits[y], hits[y - 1]);
					}
				}
				for (const Pair<real_t, int> &h : hits) {
					rebuilt.push_back(lerp_attributes(c0, c1, h.first, h.second));
					touched = true;
				}
			}
			if (touched) {
				face.corners = rebuilt;
				inserted = true;
			}
		}
		if (!inserted) {
			return;
		}
	}
}

// Ported from s&box PolygonMesh.Boolean.cs DissolveCoplanarEdges, limited to fragments of the
// same source face so texture mapping stays continuous: fragments sharing edges merge back.
void merge_fragments(PolygonMesh *p_mesh, LocalVector<int> &r_face_groups) {
	HashMap<int, LocalVector<int>> groups;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		groups[r_face_groups[f]].push_back(f);
	}
	HashSet<int> dead;
	for (KeyValue<int, LocalVector<int>> &kv : groups) {
		LocalVector<int> &members = kv.value;
		bool progress = true;
		while (progress) {
			progress = false;
			for (uint32_t i = 0; i < members.size(); i++) {
				if (dead.has(members[i])) {
					continue;
				}
				for (uint32_t j = i + 1; j < members.size(); j++) {
					if (dead.has(members[j])) {
						continue;
					}
					const LocalVector<ClipCorner> &pa = p_mesh->faces[members[i]].corners;
					const LocalVector<ClipCorner> &pb = p_mesh->faces[members[j]].corners;
					int na = pa.size(), nb = pb.size();
					int ia = -1, jb = -1;
					for (int x = 0; x < na && ia < 0; x++) {
						for (int y = 0; y < nb; y++) {
							if (pb[y].vertex == pa[(x + 1) % na].vertex && pb[(y + 1) % nb].vertex == pa[x].vertex) {
								ia = x;
								jb = y;
								break;
							}
						}
					}
					if (ia < 0) {
						continue;
					}
					LocalVector<ClipCorner> out;
					for (int k = 1; k <= na; k++) {
						out.push_back(pa[(ia + k) % na]);
					}
					out[out.size() - 1].edge_smoothing = pb[(jb + 1) % nb].edge_smoothing;
					for (int k = 2; k < nb; k++) {
						out.push_back(pb[(jb + k) % nb]);
					}
					bool found = true;
					while (found && out.size() >= 3) {
						found = false;
						int n = out.size();
						for (int k = 0; k < n; k++) {
							int prev = (k + n - 1) % n;
							int next = (k + 1) % n;
							if (out[prev].vertex == out[next].vertex) {
								out[prev].edge_smoothing = out[next].edge_smoothing;
								out.remove_at(MAX(k, next));
								out.remove_at(MIN(k, next));
								found = true;
								break;
							}
						}
					}
					if (out.size() < 3) {
						continue;
					}
					HashSet<int> seen;
					bool simple = true;
					for (const ClipCorner &c : out) {
						if (seen.has(c.vertex)) {
							simple = false;
							break;
						}
						seen.insert(c.vertex);
					}
					if (!simple) {
						continue;
					}
					p_mesh->faces[members[i]].corners = out;
					dead.insert(members[j]);
					progress = true;
				}
			}
		}
	}
	if (dead.is_empty()) {
		return;
	}
	LocalVector<ClipFace> kept;
	LocalVector<int> kept_groups;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		if (!dead.has(f)) {
			kept.push_back(p_mesh->faces[f]);
			kept_groups.push_back(r_face_groups[f]);
		}
	}
	p_mesh->faces = kept;
	r_face_groups = kept_groups;
}

// Drop vertices that only sit between two colinear edges (left over from cutting planes).
void remove_colinear_vertices(PolygonMesh *p_mesh) {
	HashMap<int, HashSet<int>> neighbors;
	HashMap<int, LocalVector<int>> vertex_faces;
	for (uint32_t f = 0; f < p_mesh->faces.size(); f++) {
		const LocalVector<ClipCorner> &cs = p_mesh->faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			neighbors[a].insert(b);
			neighbors[b].insert(a);
			vertex_faces[a].push_back(f);
		}
	}
	const real_t colinear_cos = Math::cos(Math::deg_to_rad(1.0));
	for (KeyValue<int, HashSet<int>> &kv : neighbors) {
		if (kv.value.size() != 2) {
			continue;
		}
		int v = kv.key;
		HashSet<int>::Iterator it = kv.value.begin();
		int u = *it;
		++it;
		int w = *it;
		Vector3 d0 = (p_mesh->vertices[v] - p_mesh->vertices[u]).normalized();
		Vector3 d1 = (p_mesh->vertices[w] - p_mesh->vertices[v]).normalized();
		if (d0.dot(d1) < colinear_cos) {
			continue;
		}
		bool ok = true;
		for (int f : vertex_faces[v]) {
			if (p_mesh->faces[f].corners.size() <= 3) {
				ok = false;
			}
		}
		if (!ok) {
			continue;
		}
		for (int f : vertex_faces[v]) {
			LocalVector<ClipCorner> &cs = p_mesh->faces[f].corners;
			for (uint32_t i = 0; i < cs.size(); i++) {
				if (cs[i].vertex == v) {
					cs.remove_at(i);
					break;
				}
			}
		}
		// Keep the neighbor sets valid for the vertices on either side.
		neighbors[u].erase(v);
		neighbors[u].insert(w);
		neighbors[w].erase(v);
		neighbors[w].insert(u);
	}
}

// Texture coordinates of a planar face as an affine function of position:
// uv = (p . u, p . v) + offset with u and v lying in the face plane.
struct FaceUVMap {
	Vector3 u;
	Vector3 v;
	Vector2 offset;
	bool valid = false;
};

FaceUVMap face_uv_map(const PolygonMesh *p_mesh, int p_face) {
	FaceUVMap r;
	const LocalVector<ClipCorner> &cs = p_mesh->faces[p_face].corners;
	int n = cs.size();
	if (n < 3) {
		return r;
	}
	const Vector3 pa = p_mesh->vertices[cs[0].vertex];
	int b = -1;
	real_t best = -1;
	for (int i = 1; i < n; i++) {
		real_t d = pa.distance_squared_to(p_mesh->vertices[cs[i].vertex]);
		if (d > best) {
			best = d;
			b = i;
		}
	}
	const Vector3 e1 = p_mesh->vertices[cs[b].vertex] - pa;
	int c = -1;
	best = -1;
	for (int i = 1; i < n; i++) {
		if (i == b) {
			continue;
		}
		real_t area = e1.cross(p_mesh->vertices[cs[i].vertex] - pa).length_squared();
		if (area > best) {
			best = area;
			c = i;
		}
	}
	if (c < 0) {
		return r;
	}
	const Vector3 e2 = p_mesh->vertices[cs[c].vertex] - pa;
	real_t g11 = e1.dot(e1), g12 = e1.dot(e2), g22 = e2.dot(e2);
	real_t det = g11 * g22 - g12 * g12;
	if (Math::abs(det) < CMP_EPSILON2 * CMP_EPSILON2) {
		return r;
	}
	Vector2 du1 = cs[b].uv - cs[0].uv;
	Vector2 du2 = cs[c].uv - cs[0].uv;
	real_t au = (du1.x * g22 - du2.x * g12) / det;
	real_t bu = (du2.x * g11 - du1.x * g12) / det;
	real_t av = (du1.y * g22 - du2.y * g12) / det;
	real_t bv = (du2.y * g11 - du1.y * g12) / det;
	r.u = e1 * au + e2 * bu;
	r.v = e1 * av + e2 * bv;
	r.offset = cs[0].uv - Vector2(pa.dot(r.u), pa.dot(r.v));
	r.valid = true;
	return r;
}

} // namespace

// ---------------------------------------------------------------------------
// Clip

// Ported from s&box PolygonMesh.Clip.cs ClipFacesByPlaneAndCap and ClipTool.cs. Edges crossing
// the plane are split in every face that uses them (no T-junctions), crossing faces are cut
// along the plane, and the removed side is dropped. With p_cap the open loops left on the
// plane are filled; CLIP_KEEP_BOTH with p_cap separates the halves and caps each one.
// Vertices no longer used are removed. Caps are aligned to the world grid through p_transform
// (the mesh's global transform), as s&box does with the mesh's world transform.
bool PolygonMesh::clip(const Plane &p_plane, ClipKeep p_keep, bool p_cap, const Vector<int> &p_faces, const Transform3D &p_transform) {
	real_t len = p_plane.normal.length();
	ERR_FAIL_COND_V(len < CMP_EPSILON, false);
	const Plane plane(p_plane.normal / len, p_plane.d / len);

	HashSet<int> target;
	if (p_faces.is_empty()) {
		for (uint32_t f = 0; f < faces.size(); f++) {
			target.insert(f);
		}
	} else {
		for (int f : p_faces) {
			if (f >= 0 && f < int(faces.size())) {
				target.insert(f);
			}
		}
	}
	if (target.is_empty()) {
		return false;
	}
	HashSet<uint64_t> open_before;
	if (p_cap) {
		for (const KeyValue<uint64_t, int> &kv : count_edges(this)) {
			if (kv.value == 1) {
				open_before.insert(kv.key);
			}
		}
	}

	LocalVector<real_t> dist;
	LocalVector<int8_t> side;
	for (const Vector3 &v : vertices) {
		real_t d = plane.distance_to(v);
		dist.push_back(d);
		side.push_back(side_of(d));
	}
	const uint32_t original_vertex_count = vertices.size();

	// Split crossing edges once, shared by all faces using them.
	HashMap<uint64_t, int> split_vertex;
	for (int f : target) {
		const LocalVector<Corner> &cs = faces[f].corners;
		for (uint32_t i = 0; i < cs.size(); i++) {
			int a = cs[i].vertex;
			int b = cs[(i + 1) % cs.size()].vertex;
			if (side[a] * side[b] >= 0) {
				continue;
			}
			uint64_t key = edge_key(a, b);
			if (split_vertex.has(key)) {
				continue;
			}
			real_t t = dist[a] / (dist[a] - dist[b]);
			split_vertex[key] = vertices.size();
			vertices.push_back(vertices[a].lerp(vertices[b], t));
			dist.push_back(0);
			side.push_back(0);
		}
	}
	bool changed_any = !split_vertex.is_empty();
	if (changed_any) {
		for (Face &face : faces) {
			LocalVector<Corner> rebuilt;
			bool touched = false;
			int n = face.corners.size();
			for (int i = 0; i < n; i++) {
				const Corner &c0 = face.corners[i];
				const Corner &c1 = face.corners[(i + 1) % n];
				rebuilt.push_back(c0);
				const int *v = split_vertex.getptr(edge_key(c0.vertex, c1.vertex));
				if (v && uint32_t(c0.vertex) < original_vertex_count && uint32_t(c1.vertex) < original_vertex_count) {
					real_t t = dist[c0.vertex] / (dist[c0.vertex] - dist[c1.vertex]);
					rebuilt.push_back(lerp_attributes(c0, c1, t, *v));
					touched = true;
				}
			}
			if (touched) {
				face.corners = rebuilt;
			}
		}
	}

	// Cut the crossing faces and classify every target face (and piece).
	Vector<int> target_list;
	for (int f : target) {
		target_list.push_back(f);
	}
	target_list.sort();
	HashMap<int, int8_t> face_side;
	for (int f : target_list) {
		const LocalVector<Corner> loop(faces[f].corners);
		LocalVector<Vector3> pts;
		LocalVector<int8_t> sides;
		bool front = false, back = false;
		for (const Corner &k : loop) {
			pts.push_back(vertices[k.vertex]);
			sides.push_back(side[k.vertex]);
			front = front || side[k.vertex] > 0;
			back = back || side[k.vertex] < 0;
		}
		Vector3 normal = get_face_normal(f);
		if (!(front && back)) {
			face_side[f] = resolve_coplanar(front ? 1 : (back ? -1 : 0), normal, plane.normal);
			continue;
		}
		LocalVector<LocalVector<int>> pieces;
		split_loop_at_plane(pts, sides, normal, plane.normal, pieces);
		for (uint32_t p = 0; p < pieces.size(); p++) {
			const LocalVector<int> &piece = pieces[p];
			LocalVector<Corner> corners;
			for (uint32_t k = 0; k < piece.size(); k++) {
				Corner c = loop[piece[k]];
				if (piece[(k + 1) % piece.size()] != (piece[k] + 1) % int(loop.size())) {
					c.edge_smoothing = EDGE_SMOOTHING_DEFAULT;
				}
				corners.push_back(c);
			}
			int8_t s = resolve_coplanar(piece_side(piece, sides, pts, plane), normal, plane.normal);
			if (p == 0) {
				faces[f].corners = corners;
				face_side[f] = s;
			} else {
				Face nf;
				nf.material = faces[f].material;
				nf.corners = corners;
				face_side[faces.size()] = s;
				faces.push_back(nf);
				changed_any = true;
			}
		}
	}

	if (p_keep == CLIP_KEEP_BOTH && p_cap) {
		// Classify the remaining faces too, then give the back half its own on-plane vertices.
		for (uint32_t f = 0; f < faces.size(); f++) {
			if (face_side.has(f)) {
				continue;
			}
			bool front = false, back = false;
			for (const Corner &k : faces[f].corners) {
				front = front || side[k.vertex] > 0;
				back = back || side[k.vertex] < 0;
			}
			face_side[f] = resolve_coplanar(front ? 1 : (back ? -1 : 0), get_face_normal(f), plane.normal);
		}
		HashSet<int> used_front;
		for (uint32_t f = 0; f < faces.size(); f++) {
			if (face_side[f] > 0) {
				for (const Corner &k : faces[f].corners) {
					used_front.insert(k.vertex);
				}
			}
		}
		HashMap<int, int> duplicate;
		HashMap<int, int> original_of;
		for (uint32_t f = 0; f < faces.size(); f++) {
			if (face_side[f] > 0) {
				continue;
			}
			for (Corner &k : faces[f].corners) {
				if (side[k.vertex] != 0 || !used_front.has(k.vertex)) {
					continue;
				}
				int *d = duplicate.getptr(k.vertex);
				if (!d) {
					int nv = vertices.size();
					vertices.push_back(vertices[k.vertex]);
					dist.push_back(dist[k.vertex]);
					side.push_back(0);
					duplicate[k.vertex] = nv;
					original_of[nv] = k.vertex;
					d = duplicate.getptr(k.vertex);
				}
				k.vertex = *d;
				changed_any = true;
			}
		}
		HashMap<uint64_t, int> counts = count_edges(this);
		LocalVector<CapEdge> front_edges, back_edges;
		for (uint32_t f = 0; f < faces.size(); f++) {
			const LocalVector<Corner> &cs = faces[f].corners;
			for (uint32_t i = 0; i < cs.size(); i++) {
				int a = cs[i].vertex;
				int b = cs[(i + 1) % cs.size()].vertex;
				if (side[a] != 0 || side[b] != 0 || counts[edge_key(a, b)] != 1) {
					continue;
				}
				int oa = original_of.has(a) ? original_of[a] : a;
				int ob = original_of.has(b) ? original_of[b] : b;
				if (open_before.has(edge_key(oa, ob))) {
					continue;
				}
				CapEdge e;
				e.from = b;
				e.to = a;
				e.material = faces[f].material;
				(face_side[f] > 0 ? front_edges : back_edges).push_back(e);
			}
		}
		Vector<int> caps;
		cap_loops(this, front_edges, -plane.normal, caps);
		cap_loops(this, back_edges, plane.normal, caps);
		if (!caps.is_empty()) {
			texture_align_to_grid(caps, p_transform);
			changed_any = true;
		}
	} else if (p_keep != CLIP_KEEP_BOTH) {
		int8_t removed_side = p_keep == CLIP_KEEP_FRONT ? -1 : 1;
		LocalVector<Face> kept;
		for (uint32_t f = 0; f < faces.size(); f++) {
			const int8_t *s = face_side.getptr(f);
			if (s && *s == removed_side) {
				changed_any = true;
				continue;
			}
			kept.push_back(faces[f]);
		}
		faces = kept;
		if (p_cap) {
			HashMap<uint64_t, int> counts = count_edges(this);
			LocalVector<CapEdge> edges;
			for (const Face &face : faces) {
				const LocalVector<Corner> &cs = face.corners;
				for (uint32_t i = 0; i < cs.size(); i++) {
					int a = cs[i].vertex;
					int b = cs[(i + 1) % cs.size()].vertex;
					uint64_t key = edge_key(a, b);
					if (side[a] != 0 || side[b] != 0 || counts[key] != 1 || open_before.has(key)) {
						continue;
					}
					CapEdge e;
					e.from = b;
					e.to = a;
					e.material = face.material;
					edges.push_back(e);
				}
			}
			Vector<int> caps;
			cap_loops(this, edges, p_keep == CLIP_KEEP_FRONT ? -plane.normal : plane.normal, caps);
			if (!caps.is_empty()) {
				texture_align_to_grid(caps, p_transform);
				changed_any = true;
			}
		}
	}
	changed();
	remove_unused_vertices();
	changed();
	return changed_any;
}

// Ported from s&box ClipTool.cs (keep both, as separate objects): this mesh keeps the front
// part, the back part is returned as a new mesh.
Ref<PolygonMesh> PolygonMesh::split(const Plane &p_plane, bool p_cap, const Transform3D &p_transform) {
	Ref<PolygonMesh> back = duplicate_mesh();
	clip(p_plane, CLIP_KEEP_FRONT, p_cap, Vector<int>(), p_transform);
	back->clip(p_plane, CLIP_KEEP_BACK, p_cap, Vector<int>(), p_transform);
	return back;
}

// ---------------------------------------------------------------------------
// Mirror

// Ported from s&box MirrorTool.cs BuildMesh (FlipAllFaces + reflection). Without the original
// the mesh is reflected in place. With it, a reflected copy with reversed winding is added;
// vertices within p_weld_distance of the plane are snapped onto it and shared by both halves,
// and faces lying in the plane (which would end up inside) are removed. Geometry crossing
// the plane is not clipped first.
void PolygonMesh::mirror(const Plane &p_plane, bool p_keep_original, real_t p_weld_distance) {
	real_t len = p_plane.normal.length();
	ERR_FAIL_COND(len < CMP_EPSILON);
	const Plane plane(p_plane.normal / len, p_plane.d / len);
	auto reflect = [&](const Vector3 &p_point) {
		return p_point - plane.normal * (2.0 * plane.distance_to(p_point));
	};
	if (!p_keep_original) {
		for (Vector3 &v : vertices) {
			v = reflect(v);
		}
		for (Face &f : faces) {
			flip_corner_loop(f.corners);
		}
		changed();
		return;
	}
	real_t weld = MAX(p_weld_distance, real_t(0));
	auto on_plane = [&](int p_v) {
		return Math::abs(plane.distance_to(vertices[p_v])) <= weld;
	};
	LocalVector<Face> kept;
	for (const Face &f : faces) {
		bool all_on = true;
		for (const Corner &k : f.corners) {
			if (!on_plane(k.vertex)) {
				all_on = false;
				break;
			}
		}
		if (!all_on) {
			kept.push_back(f);
		}
	}
	faces = kept;
	changed();
	remove_unused_vertices();

	const uint32_t vertex_count = vertices.size();
	LocalVector<int> remap;
	remap.resize(vertex_count);
	for (uint32_t v = 0; v < vertex_count; v++) {
		if (on_plane(v)) {
			vertices[v] -= plane.normal * plane.distance_to(vertices[v]);
			remap[v] = v;
		} else {
			remap[v] = vertices.size();
			vertices.push_back(reflect(vertices[v]));
		}
	}
	const uint32_t face_count = faces.size();
	for (uint32_t f = 0; f < face_count; f++) {
		Face copy = faces[f];
		for (Corner &k : copy.corners) {
			k.vertex = remap[k.vertex];
		}
		flip_corner_loop(copy.corners);
		faces.push_back(copy);
	}
	changed();
}

// ---------------------------------------------------------------------------
// Boolean

// Ported from s&box PolygonMesh.Boolean.cs PerformBoolean and BooleanTool.cs. Each operand's
// faces are cut by the planes of the other operand's faces they overlap, so no fragment
// crosses the other surface. Fragments are classified with probe points just in front of
// and behind them, tested with the generalized winding number of the other operand, then
// kept (and for subtraction the other operand's fragments flipped) per operation. Fragments
// of the other operand lying on this mesh's surface are dropped so coplanar faces appear
// once. The result is welded, T-junctions are closed, fragments of the same source face are
// merged back and leftover colinear vertices are removed.
// Limits: both meshes should be closed and consistently wound; the result is exact for
// convex brushes and works for concave ones, but concave inputs fragment more and a merged
// face never gets a hole (it stays split in that case). Faces of either mesh that touch
// along a plane are treated as coplanar within 1 mm.
bool PolygonMesh::boolean(const Ref<PolygonMesh> &p_other, const Transform3D &p_other_transform, BooleanOperation p_operation) {
	ERR_FAIL_COND_V(p_other.is_null(), false);
	Ref<PolygonMesh> other;
	other.instantiate();
	other->merge_mesh(p_other, p_other_transform);

	const AABB aabb_a = get_aabb();
	const AABB aabb_b = other->get_aabb();
	bool overlap = !faces.is_empty() && !other->faces.is_empty() && aabb_a.grow(CLIP_EPSILON).intersects(aabb_b.grow(CLIP_EPSILON));
	if (!overlap) {
		switch (p_operation) {
			case BOOLEAN_UNION:
				merge_mesh(other);
				break;
			case BOOLEAN_SUBTRACT:
				break;
			case BOOLEAN_INTERSECT:
				faces.clear();
				vertices.clear();
				changed();
				break;
		}
		return true;
	}

	LocalVector<int> map_a;
	for (int i = 0; i < get_material_count(); i++) {
		map_a.push_back(i);
	}
	LocalVector<int> map_b;
	for (int i = 0; i < other->get_material_count(); i++) {
		map_b.push_back(find_or_add_material(other->get_material(i)));
	}
	const int group_b = faces.size();
	LocalVector<BoolPoly> polys_a = mesh_polys(this, 0, map_a);
	LocalVector<BoolPoly> polys_b = mesh_polys(other.ptr(), group_b, map_b);
	LocalVector<Vector3> tris_a = mesh_triangles(this);
	LocalVector<Vector3> tris_b = mesh_triangles(other.ptr());

	LocalVector<BoolPoly> frags_a = fragment(polys_a, polys_b);
	LocalVector<BoolPoly> frags_b = fragment(polys_b, polys_a);

	struct Kept {
		const BoolPoly *poly;
		bool flip;
	};
	LocalVector<Kept> kept;
	for (const BoolPoly &f : frags_a) {
		Vector3 p = interior_point(f);
		bool keep = false;
		switch (p_operation) {
			case BOOLEAN_UNION:
				keep = !is_inside(tris_b, aabb_b, p + f.normal * BOOLEAN_PROBE);
				break;
			case BOOLEAN_SUBTRACT:
				keep = !is_inside(tris_b, aabb_b, p - f.normal * BOOLEAN_PROBE);
				break;
			case BOOLEAN_INTERSECT:
				keep = is_inside(tris_b, aabb_b, p - f.normal * BOOLEAN_PROBE);
				break;
		}
		if (keep) {
			kept.push_back({ &f, false });
		}
	}
	for (const BoolPoly &f : frags_b) {
		Vector3 p = interior_point(f);
		if (on_surface(polys_a, p)) {
			continue;
		}
		bool keep = false;
		switch (p_operation) {
			case BOOLEAN_UNION:
				keep = !is_inside(tris_a, aabb_a, p + f.normal * BOOLEAN_PROBE);
				break;
			case BOOLEAN_SUBTRACT:
				keep = is_inside(tris_a, aabb_a, p + f.normal * BOOLEAN_PROBE);
				break;
			case BOOLEAN_INTERSECT:
				keep = is_inside(tris_a, aabb_a, p - f.normal * BOOLEAN_PROBE);
				break;
		}
		if (keep) {
			kept.push_back({ &f, p_operation == BOOLEAN_SUBTRACT });
		}
	}

	Welder welder(BOOLEAN_WELD);
	LocalVector<Face> new_faces;
	LocalVector<int> face_groups;
	for (const Kept &k : kept) {
		Face face;
		face.material = k.poly->material;
		for (uint32_t i = 0; i < k.poly->points.size(); i++) {
			Corner c = k.poly->corners[i];
			c.vertex = welder.add(k.poly->points[i]);
			face.corners.push_back(c);
		}
		remove_repeats(face.corners);
		if (face.corners.size() < 3) {
			continue;
		}
		if (k.flip) {
			flip_corner_loop(face.corners);
		}
		new_faces.push_back(face);
		face_groups.push_back(k.poly->group);
	}
	vertices = welder.points;
	faces = new_faces;

	fix_t_junctions(this, BOOLEAN_WELD * 10);
	merge_fragments(this, face_groups);
	remove_colinear_vertices(this);
	LocalVector<Face> valid;
	for (uint32_t f = 0; f < faces.size(); f++) {
		remove_repeats(faces[f].corners);
		if (faces[f].corners.size() >= 3 && get_face_area(f) > CMP_EPSILON2) {
			valid.push_back(faces[f]);
		}
	}
	faces = valid;
	changed();
	remove_unused_vertices();
	changed();
	return true;
}

// ---------------------------------------------------------------------------
// Merge, transform, islands

// Ported from s&box PolygonMesh.cs MergeMesh: appends the other mesh, placed by p_transform.
// Materials are matched or added; mirroring transforms reverse the winding.
void PolygonMesh::merge_mesh(const Ref<PolygonMesh> &p_other, const Transform3D &p_transform) {
	ERR_FAIL_COND(p_other.is_null());
	Ref<PolygonMesh> source = p_other;
	if (p_other.ptr() == this) {
		source = duplicate_mesh();
	}
	const int base = vertices.size();
	for (const Vector3 &v : source->vertices) {
		vertices.push_back(p_transform.xform(v));
	}
	LocalVector<int> material_map;
	for (int i = 0; i < source->get_material_count(); i++) {
		material_map.push_back(find_or_add_material(source->get_material(i)));
	}
	const bool flip = p_transform.basis.determinant() < 0;
	for (const Face &f : source->faces) {
		Face copy = f;
		copy.material = (f.material >= 0 && f.material < int(material_map.size())) ? material_map[f.material] : -1;
		for (Corner &k : copy.corners) {
			k.vertex += base;
		}
		if (flip) {
			flip_corner_loop(copy.corners);
		}
		faces.push_back(copy);
	}
	changed();
}

// p_texture_lock keeps the corner texture coordinates, so the texture moves with the mesh.
// Without it each face's texture mapping is re-derived: its axes turn with the face (keeping
// their texel density) while the offset stays put, so translation slides the face under a
// world-fixed texture (the s&box "texture parameters with transformed axes" behavior).
void PolygonMesh::apply_transform(const Transform3D &p_transform, bool p_texture_lock) {
	LocalVector<FaceUVMap> maps;
	if (!p_texture_lock) {
		maps.resize(faces.size());
		for (uint32_t f = 0; f < faces.size(); f++) {
			maps[f] = face_uv_map(this, f);
		}
	}
	for (Vector3 &v : vertices) {
		v = p_transform.xform(v);
	}
	if (p_transform.basis.determinant() < 0) {
		for (Face &f : faces) {
			flip_corner_loop(f.corners);
		}
	}
	if (!p_texture_lock) {
		const Basis &basis = p_transform.basis;
		for (uint32_t f = 0; f < faces.size(); f++) {
			const FaceUVMap &m = maps[f];
			if (!m.valid) {
				continue;
			}
			Vector3 u = basis.xform(m.u);
			Vector3 v = basis.xform(m.v);
			if (u.length_squared() > CMP_EPSILON2 * CMP_EPSILON2) {
				u = u.normalized() * m.u.length();
			}
			if (v.length_squared() > CMP_EPSILON2 * CMP_EPSILON2) {
				v = v.normalized() * m.v.length();
			}
			for (Corner &k : faces[f].corners) {
				const Vector3 &p = vertices[k.vertex];
				k.uv = Vector2(p.dot(u), p.dot(v)) + m.offset;
			}
		}
	}
	changed();
}

// One mesh per group of faces connected through shared vertices. Each keeps the material
// list and smoothing angle; vertex indices are compacted.
TypedArray<PolygonMesh> PolygonMesh::separate_islands() const {
	TypedArray<PolygonMesh> result;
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
	for (const Face &f : faces) {
		int r0 = find_root(f.corners[0].vertex);
		for (uint32_t i = 1; i < f.corners.size(); i++) {
			int r = find_root(f.corners[i].vertex);
			if (r != r0) {
				parent[r] = r0;
			}
		}
	}
	HashMap<int, int> island_of_root;
	LocalVector<LocalVector<int>> islands;
	for (uint32_t f = 0; f < faces.size(); f++) {
		int root = find_root(faces[f].corners[0].vertex);
		int *island = island_of_root.getptr(root);
		if (!island) {
			island_of_root[root] = islands.size();
			islands.push_back(LocalVector<int>());
			island = island_of_root.getptr(root);
		}
		islands[*island].push_back(f);
	}
	for (const LocalVector<int> &island : islands) {
		Ref<PolygonMesh> m;
		m.instantiate();
		m->set_materials(materials);
		m->set_smoothing_angle(smoothing_angle);
		HashMap<int, int> remap;
		for (int f : island) {
			Face copy = faces[f];
			for (Corner &k : copy.corners) {
				int *nv = remap.getptr(k.vertex);
				if (!nv) {
					remap[k.vertex] = m->vertices.size();
					m->vertices.push_back(vertices[k.vertex]);
					nv = remap.getptr(k.vertex);
				}
				k.vertex = *nv;
			}
			m->faces.push_back(copy);
		}
		m->changed();
		result.push_back(m);
	}
	return result;
}
