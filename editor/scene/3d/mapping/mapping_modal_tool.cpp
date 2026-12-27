// State and results of the mapping editor's modal tools.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (BevelTool.cs, BridgeTool.cs, EdgeCutTool*.cs, PolygonEditor.cs, WallEditor.cs, CableEditor.cs,
// PathExtrudeTool.cs, BlockEditor.cs, ObjectSelection.UI.cs MergeMeshesByEdge) and
// game/addons/tools/Code/Scene/SceneEditorMenus.cs (AlignToClosestNormal).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "mapping_modal_tool.h"

#include "core/math/geometry_2d.h"
#include "core/string/translation.h"

void MappingModalTool::reset() {
	mode = MODE_NONE;
	original.unref();
	edges.clear();
	faces.clear();
	bridge_a.clear();
	bridge_b.clear();
	loop_edge = Vector2i(-1, -1);
	loop_t = 0.5;
	points.clear();
	closed = false;
	plane = Transform3D();
	profile.clear();
	profile_closed = false;
}

String MappingModalTool::get_title() const {
	switch (mode) {
		case MODE_BEVEL:
			return TTR("Bevel");
		case MODE_BRIDGE:
			return TTR("Bridge");
		case MODE_EDGE_CUT:
			return TTR("Edge Cut");
		case MODE_POLYGON:
			return TTR("Draw Polygon");
		case MODE_WALL:
			return TTR("Draw Walls");
		case MODE_CABLE:
			return TTR("Draw Cable");
		case MODE_PATH_EXTRUDE:
			return TTR("Extrude Along Path");
		case MODE_MIRROR:
			return TTR("Mirror");
		default:
			return String();
	}
}

String MappingModalTool::get_help() const {
	switch (mode) {
		case MODE_BEVEL:
			return TTR("Drag left or right in the viewport to change the width. Enter applies, Escape cancels.");
		case MODE_BRIDGE:
			return TTR("Adjust the bridge below. [ and ] change the steps. Enter applies, Escape cancels.");
		case MODE_EDGE_CUT:
			return loop_mode ? TTR("Click an edge to cut the loop through it. V switches to point cuts. Escape cancels.")
							 : TTR("Click points on edges, corners and faces. Each point must share a face with the previous one. Enter applies, Backspace removes the last point, V switches to loop cuts, Escape cancels.");
		case MODE_POLYGON:
			return TTR("Click to place the outline. Click the first point or press Enter to finish. Backspace removes the last point, Escape cancels.");
		case MODE_WALL:
			return TTR("Click to place the wall line. Click the first point to close the loop, or press Enter to finish. Backspace removes the last point, Escape cancels.");
		case MODE_CABLE:
			return TTR("Click on surfaces or the ground to place the cable. Enter finishes, Backspace removes the last point, Escape cancels.");
		case MODE_PATH_EXTRUDE:
			return TTR("Click to place the path, starting from the selected edges. Draw in a 2D view to leave the ground plane. Enter builds a new mesh, Backspace removes the last point, Escape cancels.");
		case MODE_MIRROR:
			return TTR("Click two points to draw the mirror line, on the ground or in a 2D view. A copy of the selection is shown mirrored across the plane standing on the line. Enter applies, Backspace removes a point, Escape cancels.");
		default:
			return String();
	}
}

// ---------------------------------------------------------------------------
// Starting

bool MappingModalTool::begin_bevel(const Ref<PolygonMesh> &p_mesh, const Vector<Vector2i> &p_edges) {
	reset();
	if (p_mesh.is_null() || p_edges.is_empty()) {
		return false;
	}
	original = p_mesh->duplicate_mesh();
	edges = p_edges;
	mode = MODE_BEVEL;
	return true;
}

// Islands of edges connected through shared vertices.
static Vector<Vector<Vector2i>> _edge_islands(const Vector<Vector2i> &p_edges) {
	Vector<Vector<Vector2i>> islands;
	Vector<Vector2i> remaining = p_edges;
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
				if (reached.has(remaining[i].x) || reached.has(remaining[i].y)) {
					reached.insert(remaining[i].x);
					reached.insert(remaining[i].y);
					island.push_back(remaining[i]);
					remaining.remove_at(i);
					grew = true;
				}
			}
		}
		islands.push_back(island);
	}
	return islands;
}

bool MappingModalTool::begin_bridge_edges(const Ref<PolygonMesh> &p_mesh, const Vector<Vector2i> &p_edges) {
	reset();
	if (p_mesh.is_null()) {
		return false;
	}
	Vector<Vector<Vector2i>> islands = _edge_islands(p_edges);
	if (islands.size() != 2 || islands[0].size() != islands[1].size()) {
		return false;
	}
	for (const Vector2i &e : p_edges) {
		if (!p_mesh->has_edge(e) || !p_mesh->is_edge_open(e)) {
			return false;
		}
	}
	original = p_mesh->duplicate_mesh();
	edges = p_edges;
	bridge_a = islands[0];
	bridge_b = islands[1];
	mode = MODE_BRIDGE;
	if (build().is_null()) {
		reset();
		return false;
	}
	return true;
}

bool MappingModalTool::begin_bridge_faces(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces) {
	reset();
	if (p_mesh.is_null() || p_faces.size() < 2) {
		return false;
	}
	original = p_mesh->duplicate_mesh();
	faces = p_faces;
	mode = MODE_BRIDGE;
	if (build().is_null()) {
		reset();
		return false;
	}
	return true;
}

bool MappingModalTool::begin_edge_cut(const Ref<PolygonMesh> &p_mesh) {
	bool keep_loop = loop_mode;
	reset();
	if (p_mesh.is_null() || p_mesh->get_face_count() == 0) {
		return false;
	}
	original = p_mesh->duplicate_mesh();
	loop_mode = keep_loop;
	mode = MODE_EDGE_CUT;
	return true;
}

void MappingModalTool::begin_polygon(const Transform3D &p_plane) {
	reset();
	plane = p_plane.orthonormalized();
	mode = MODE_POLYGON;
}

void MappingModalTool::begin_wall(const Transform3D &p_plane) {
	reset();
	plane = p_plane.orthonormalized();
	mode = MODE_WALL;
}

void MappingModalTool::begin_mirror() {
	reset();
	mode = MODE_MIRROR;
}

void MappingModalTool::begin_cable() {
	reset();
	mode = MODE_CABLE;
}

// s&box PathExtrudeTool.TryBuildMesh: the profile edges are chained by shared vertices and wound
// along their faces, like the edges an extrude would continue.
bool MappingModalTool::begin_path_extrude(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector<Vector2i> &p_edges) {
	reset();
	if (p_mesh.is_null() || p_edges.is_empty()) {
		return false;
	}
	HashMap<int, Vector<int>> adjacency;
	HashSet<uint64_t> unique;
	for (const Vector2i &e : p_edges) {
		if (!p_mesh->has_edge(e)) {
			return false;
		}
		if (unique.has(PolygonMesh::edge_key(e.x, e.y))) {
			continue;
		}
		unique.insert(PolygonMesh::edge_key(e.x, e.y));
		adjacency[e.x].push_back(e.y);
		adjacency[e.y].push_back(e.x);
	}
	int start = -1;
	for (const KeyValue<int, Vector<int>> &kv : adjacency) {
		if (kv.value.size() > 2) {
			return false; // Branching.
		}
		if (kv.value.size() == 1 && (start < 0 || kv.key < start)) {
			start = kv.key;
		}
	}
	bool loop = start < 0;
	if (loop) {
		start = adjacency.begin()->key;
	}
	Vector<int> chain;
	chain.push_back(start);
	HashSet<uint64_t> walked;
	int current = start;
	while (true) {
		int next = -1;
		for (int n : adjacency[current]) {
			if (!walked.has(PolygonMesh::edge_key(current, n))) {
				next = n;
				break;
			}
		}
		if (next < 0) {
			break;
		}
		walked.insert(PolygonMesh::edge_key(current, next));
		if (next == start) {
			break;
		}
		if (chain.has(next)) {
			return false;
		}
		chain.push_back(next);
		current = next;
	}
	if (walked.size() != unique.size()) {
		return false; // More than one chain.
	}
	// Follow the winding of the first open edge's face.
	int chain_edges = loop ? chain.size() : chain.size() - 1;
	for (int i = 0; i < chain_edges; i++) {
		Vector2i e(chain[i], chain[(i + 1) % chain.size()]);
		const LocalVector<PolygonMesh::HalfEdge> *hes = p_mesh->get_edge_half_edges(PolygonMesh::make_edge(e.x, e.y));
		if (hes && hes->size() == 1) {
			if (p_mesh->get_half_edge_vertices((*hes)[0]) != e) {
				chain.reverse();
			}
			break;
		}
	}
	Vector3 center;
	for (int v : chain) {
		profile.push_back(p_transform.xform(p_mesh->get_vertex_position(v)));
		center += profile[profile.size() - 1];
	}
	center /= profile.size();
	profile_closed = loop;
	points.push_back(center);
	mode = MODE_PATH_EXTRUDE;
	return true;
}

// ---------------------------------------------------------------------------
// Edge cut

void MappingModalTool::set_loop_mode(bool p_enabled) {
	loop_mode = p_enabled;
	loop_edge = Vector2i(-1, -1);
	points.clear();
}

void MappingModalTool::set_loop_hover(const Vector2i &p_edge, real_t p_t) {
	loop_edge = p_edge;
	loop_t = p_t;
}

Vector<Vector3> MappingModalTool::get_loop_preview(bool *r_closed) const {
	if (original.is_null() || loop_edge.x < 0 || !original->has_edge(loop_edge)) {
		if (r_closed) {
			*r_closed = false;
		}
		return Vector<Vector3>();
	}
	return original->get_loop_cut_points(loop_edge, loop_t, r_closed);
}

bool MappingModalTool::can_add_cut_point(const Vector3 &p_point) const {
	if (mode != MODE_EDGE_CUT || original.is_null()) {
		return false;
	}
	for (int f = 0; f < original->get_face_count(); f++) {
		bool boundary = false;
		if (!original->is_point_on_face(f, p_point, &boundary)) {
			continue;
		}
		if (points.is_empty()) {
			if (boundary) {
				return true; // The first point must sit on an edge or a corner.
			}
		} else if (!points[points.size() - 1].is_equal_approx(p_point) && original->is_point_on_face(f, points[points.size() - 1])) {
			return true;
		}
	}
	return false;
}

// ---------------------------------------------------------------------------
// Points

bool MappingModalTool::add_point(const Vector3 &p_point, real_t p_close_distance) {
	Vector3 point = p_point;
	switch (mode) {
		case MODE_EDGE_CUT:
			if (loop_mode || !can_add_cut_point(point)) {
				return false;
			}
			points.push_back(point);
			return false;
		case MODE_POLYGON:
		case MODE_WALL: {
			if (closed) {
				return true;
			}
			point = Plane(plane.basis.get_column(1), plane.origin).project(point);
			if (points.is_empty()) {
				plane.origin = point;
			} else if (points[points.size() - 1].distance_to(point) <= p_close_distance) {
				return false;
			}
			if (points.size() >= 3 && points[0].distance_to(point) <= p_close_distance) {
				closed = true;
				return true;
			}
			points.push_back(point);
			return false;
		}
		case MODE_CABLE:
		case MODE_PATH_EXTRUDE:
			if (!points.is_empty() && points[points.size() - 1].distance_to(point) <= p_close_distance) {
				return false;
			}
			points.push_back(point);
			return false;
		case MODE_MIRROR:
			if (points.size() == 2) {
				points.clear();
			}
			points.push_back(point);
			return false;
		default:
			return false;
	}
}

void MappingModalTool::remove_last_point() {
	closed = false;
	int keep = mode == MODE_PATH_EXTRUDE ? 1 : 0; // The path starts at the profile.
	if (points.size() > keep) {
		points.remove_at(points.size() - 1);
	}
}

Vector<Vector2> MappingModalTool::plane_points() const {
	Transform3D to_plane = get_result_transform().affine_inverse();
	Vector<Vector2> r;
	for (const Vector3 &p : points) {
		Vector3 l = to_plane.xform(p);
		r.push_back(Vector2(l.x, l.z));
	}
	return r;
}

// ---------------------------------------------------------------------------
// Results

bool MappingModalTool::can_apply() const {
	switch (mode) {
		case MODE_BEVEL:
		case MODE_BRIDGE:
			return true;
		case MODE_EDGE_CUT:
			return loop_mode ? loop_edge.x >= 0 : !points.is_empty();
		case MODE_POLYGON:
			return points.size() >= 3;
		case MODE_WALL:
		case MODE_CABLE:
		case MODE_PATH_EXTRUDE:
			return points.size() >= 2;
		case MODE_MIRROR: {
			Plane mirror;
			return points.size() == 2 && get_mirror_plane(get_mirror_normal(), points[0], points[1], mirror);
		}
		default:
			return false;
	}
}

Ref<PolygonMesh> MappingModalTool::build(String *r_error, Vector<Vector2i> *r_new_edges, Vector<int> *r_new_faces) const {
	Ref<PolygonMesh> result;
	String error;
	Vector<Vector2i> new_edges;
	Vector<int> new_faces;
	switch (mode) {
		case MODE_BEVEL: {
			result = original->duplicate_mesh();
			PolygonMesh::BevelShape shape = settings.bevel_round ? PolygonMesh::BEVEL_SHAPE_ROUND : PolygonMesh::BEVEL_SHAPE_LINEAR;
			if (!result->bevel_edges(edges, MAX(real_t(0.0001), settings.bevel_width), MAX(1, settings.bevel_segments), shape, &new_faces, settings.bevel_measure_width)) {
				error = TTR("These edges cannot be beveled by this width.");
				result.unref();
				break;
			}
			// s&box BevelTool.UpdateBevel: the edges inside the bevel are soft when Soft Edges is on.
			Vector<Vector2i> inner;
			HashSet<int> bevel_faces;
			for (int f : new_faces) {
				bevel_faces.insert(f);
			}
			for (const Vector2i &e : result->faces_to_edges(new_faces)) {
				Vector<int> around = result->get_edge_faces(e);
				if (around.size() == 2 && bevel_faces.has(around[0]) && bevel_faces.has(around[1])) {
					inner.push_back(e);
				}
			}
			if (settings.bevel_soft) {
				result->set_edge_smoothing(inner, PolygonMesh::EDGE_SMOOTHING_SOFT);
			}
			new_edges = inner;
		} break;
		case MODE_BRIDGE: {
			result = original->duplicate_mesh();
			PolygonMesh::BridgeParameters parameters;
			parameters.steps = settings.bridge_steps;
			parameters.twist = settings.bridge_twist;
			parameters.from_bend = settings.bridge_from_bend;
			parameters.to_bend = settings.bridge_to_bend;
			bool ok = faces.is_empty() ? result->bridge_edges_interpolated(bridge_a, bridge_b, parameters, &new_faces, &new_edges)
									   : result->bridge_faces(faces, parameters, &new_faces);
			if (!ok) {
				error = faces.is_empty() ? TTR("Select two open edge chains or loops with the same number of edges.") : TTR("Select two separate groups of faces with the same number of border edges.");
				result.unref();
			}
		} break;
		case MODE_EDGE_CUT: {
			result = original->duplicate_mesh();
			bool ok = loop_mode ? result->loop_cut(loop_edge, loop_t, &new_edges) : result->cut_path(points, &new_edges);
			if (!ok) {
				error = TTR("Nothing to cut.");
				result.unref();
			}
		} break;
		case MODE_POLYGON: {
			if (points.size() < 3) {
				error = TTR("Place at least three points.");
				break;
			}
			Vector<Vector2> outline = plane_points();
			if (Geometry2D::triangulate_polygon(outline).size() < 3) {
				error = TTR("The outline crosses itself.");
				break;
			}
			result = PolygonMesh::create_from_outline(outline, settings.polygon_height, settings.material);
		} break;
		case MODE_WALL: {
			if (points.size() < 2) {
				error = TTR("Place at least two points.");
				break;
			}
			Vector<Vector2> line = plane_points();
			real_t offset = 0;
			if (settings.wall_alignment != WALL_ALIGN_CENTER) {
				real_t area = 0;
				for (int i = 0; i < line.size(); i++) {
					area += line[i].cross(line[(i + 1) % line.size()]);
				}
				// With a positive (x, z) area the inside lies to the right of the line, where a
				// positive offset moves the wall.
				real_t inward = area >= 0 ? 1.0 : -1.0;
				real_t half = MAX(real_t(0.001), settings.wall_thickness) * 0.5;
				offset = settings.wall_alignment == WALL_ALIGN_OUTSIDE ? inward * half : -inward * half;
			}
			result = PolygonMesh::create_walls(line, settings.wall_height, settings.wall_thickness, closed, settings.material, offset);
		} break;
		case MODE_CABLE: {
			if (points.size() < 2) {
				error = TTR("Place at least two points.");
				break;
			}
			Vector<Vector3> local;
			for (const Vector3 &p : points) {
				local.push_back(p - points[0]);
			}
			result = PolygonMesh::create_cable(local, settings.cable_radius, settings.cable_sides, settings.cable_detail, settings.cable_slack, settings.cable_caps, settings.material);
		} break;
		case MODE_PATH_EXTRUDE: {
			if (points.size() < 2) {
				error = TTR("Place at least one path point.");
				break;
			}
			Vector<Vector3> local_profile, local_path;
			for (const Vector3 &p : profile) {
				local_profile.push_back(p - points[0]);
			}
			for (const Vector3 &p : points) {
				local_path.push_back(p - points[0]);
			}
			result = PolygonMesh::create_sweep(local_profile, local_path, profile_closed, settings.material);
		} break;
		default:
			break;
	}
	if (result.is_valid() && result->get_face_count() == 0) {
		result.unref();
		if (error.is_empty()) {
			error = TTR("This shape cannot be built.");
		}
	}
	if (r_error) {
		*r_error = error;
	}
	if (r_new_edges) {
		*r_new_edges = new_edges;
	}
	if (r_new_faces) {
		*r_new_faces = new_faces;
	}
	return result;
}

Transform3D MappingModalTool::get_result_transform() const {
	switch (mode) {
		case MODE_POLYGON:
		case MODE_WALL:
			return plane;
		case MODE_CABLE:
		case MODE_PATH_EXTRUDE:
			return Transform3D(Basis(), points.is_empty() ? Vector3() : points[0]);
		default:
			return Transform3D();
	}
}

String MappingModalTool::get_result_name() const {
	switch (mode) {
		case MODE_POLYGON:
			return "Polygon";
		case MODE_WALL:
			return "Walls";
		case MODE_CABLE:
			return "Cable";
		case MODE_PATH_EXTRUDE:
			return "Extrusion";
		default:
			return "Mesh";
	}
}

Vector<Vector3> MappingModalTool::get_cable_path() const {
	return PolygonMesh::get_cable_path(points, settings.cable_detail, settings.cable_slack);
}

// ---------------------------------------------------------------------------
// Helpers

AABB MappingModalTool::resize_box(const AABB &p_box, int p_face, real_t p_coordinate, real_t p_min_size) {
	ERR_FAIL_INDEX_V(p_face, 6, p_box);
	AABB box = p_box.abs();
	int axis = p_face / 2;
	real_t start = box.position[axis];
	real_t end = start + box.size[axis];
	real_t min_size = MAX(p_min_size, real_t(0));
	if (p_face % 2 == 1) {
		end = MAX(p_coordinate, start + min_size);
	} else {
		start = MIN(p_coordinate, end - min_size);
	}
	box.position[axis] = start;
	box.size[axis] = end - start;
	return box;
}

Vector3 MappingModalTool::get_box_face_center(const AABB &p_box, int p_face) {
	ERR_FAIL_INDEX_V(p_face, 6, Vector3());
	Vector3 c = p_box.get_center();
	int axis = p_face / 2;
	c[axis] = p_face % 2 == 1 ? p_box.position[axis] + p_box.size[axis] : p_box.position[axis];
	return c;
}

Vector<Vector<int>> MappingModalTool::find_touching_groups(const Vector<Ref<PolygonMesh>> &p_meshes, const Vector<Transform3D> &p_transforms, real_t p_threshold) {
	int count = p_meshes.size();
	ERR_FAIL_COND_V(p_transforms.size() != count, Vector<Vector<int>>());
	LocalVector<LocalVector<Vector3>> world;
	LocalVector<AABB> bounds;
	for (int i = 0; i < count; i++) {
		LocalVector<Vector3> pts;
		AABB box;
		if (p_meshes[i].is_valid()) {
			for (int v = 0; v < p_meshes[i]->get_vertex_count(); v++) {
				Vector3 p = p_transforms[i].xform(p_meshes[i]->get_vertex_position(v));
				if (pts.is_empty()) {
					box = AABB(p, Vector3());
				} else {
					box.expand_to(p);
				}
				pts.push_back(p);
			}
		}
		world.push_back(pts);
		bounds.push_back(box.grow(p_threshold));
	}
	LocalVector<int> parent;
	for (int i = 0; i < count; i++) {
		parent.push_back(i);
	}
	auto find = [&](int p_x) {
		while (parent[p_x] != p_x) {
			parent[p_x] = parent[parent[p_x]];
			p_x = parent[p_x];
		}
		return p_x;
	};
	for (int i = 0; i < count; i++) {
		for (int j = i + 1; j < count; j++) {
			if (world[i].is_empty() || world[j].is_empty() || !bounds[i].intersects(bounds[j])) {
				continue;
			}
			bool touching = false;
			for (uint32_t a = 0; a < world[i].size() && !touching; a++) {
				for (uint32_t b = 0; b < world[j].size(); b++) {
					if (world[i][a].distance_to(world[j][b]) < p_threshold) {
						touching = true;
						break;
					}
				}
			}
			if (touching) {
				parent[find(i)] = find(j);
			}
		}
	}
	Vector<Vector<int>> groups;
	HashMap<int, int> group_of_root;
	for (int i = 0; i < count; i++) {
		int root = find(i);
		if (!group_of_root.has(root)) {
			group_of_root[root] = groups.size();
			groups.push_back(Vector<int>());
		}
		groups.write[group_of_root[root]].push_back(i);
	}
	Vector<Vector<int>> result;
	for (const Vector<int> &g : groups) {
		if (g.size() > 1) {
			result.push_back(g);
		}
	}
	return result;
}

Basis MappingModalTool::align_to_normal(const Basis &p_basis, const Vector3 &p_normal) {
	Vector3 up = p_normal.normalized();
	if (up == Vector3()) {
		return p_basis;
	}
	Vector3 scale = p_basis.get_scale();
	Basis rotation = p_basis.orthonormalized();
	Vector3 back = rotation.get_column(2);
	back -= up * back.dot(up);
	if (back.length() < 0.001) {
		back = rotation.get_column(0).cross(up);
		if (back.length() < 0.001) {
			back = up.get_any_perpendicular();
		}
	}
	back.normalize();
	Basis aligned;
	aligned.set_column(1, up);
	aligned.set_column(2, back);
	aligned.set_column(0, up.cross(back).normalized());
	aligned.scale_local(scale);
	return aligned;
}

bool MappingModalTool::get_mirror_plane(const Vector3 &p_up, const Vector3 &p_a, const Vector3 &p_b, Plane &r_plane) {
	Vector3 forward = p_up.cross(p_b - p_a);
	if (forward.length_squared() < CMP_EPSILON2) {
		return false;
	}
	forward.normalize();
	r_plane = Plane(forward, p_a.dot(forward));
	return true;
}

Transform3D MappingModalTool::mirror_transform(const Transform3D &p_world, const Plane &p_plane) {
	Vector3 n = p_plane.normal.normalized();
	Basis reflect(Vector3(1, 0, 0) - n * (2 * n.x), Vector3(0, 1, 0) - n * (2 * n.y), Vector3(0, 0, 1) - n * (2 * n.z));
	return Transform3D(reflect * p_world.basis * Basis::from_scale(Vector3(-1, 1, 1)), p_world.origin - n * (2 * p_plane.distance_to(p_world.origin)));
}

Transform3D MappingModalTool::rotate_about(const Transform3D &p_transform, const Vector3 &p_pivot, const Vector3 &p_axis, real_t p_degrees) {
	if (p_axis == Vector3()) {
		return p_transform;
	}
	Basis turn(p_axis.normalized(), Math::deg_to_rad(p_degrees));
	Transform3D t = p_transform;
	t.basis = turn * t.basis;
	t.origin = p_pivot + turn.xform(p_transform.origin - p_pivot);
	return t;
}
