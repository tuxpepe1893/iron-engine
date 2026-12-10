// Screen-space element selection for the mapping editor.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/SelectionTool.cs
// (LassoSelection, IsVertexOccluded) and game/addons/tools/Code/Scene/Tools/EditorTool.cs
// (IsPointInLasso, ApplyDragSelection).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "mapping_selection.h"

#include "core/math/rect2.h"
#include "scene/3d/camera_3d.h"
#include "scene/main/viewport.h"

MappingScreenProjection MappingScreenProjection::from_camera(const Camera3D *p_camera) {
	MappingScreenProjection r;
	ERR_FAIL_NULL_V(p_camera, r);
	r.camera = p_camera->get_camera_transform();
	r.projection = p_camera->get_camera_projection();
	r.orthogonal = p_camera->get_projection() == Camera3D::PROJECTION_ORTHOGONAL;
	if (p_camera->is_inside_tree()) {
		r.viewport_size = p_camera->get_viewport()->get_visible_rect().size;
	}
	return r;
}

// Camera3D::safe_unproject_position.
bool MappingScreenProjection::project(const Vector3 &p_world, Vector2 &r_screen) const {
	if (get_forward().dot(p_world - camera.origin) <= real_t(1e-4)) {
		return false;
	}
	Plane p(camera.xform_inv(p_world), 1.0);
	p = projection.xform4(p);
	if (Math::abs(p.d) < real_t(1e-12)) {
		return false;
	}
	p.normal /= p.d;
	r_screen = Vector2((p.normal.x * 0.5 + 0.5) * viewport_size.x, (-p.normal.y * 0.5 + 0.5) * viewport_size.y);
	return true;
}

Vector3 MappingScreenProjection::get_ray_origin(const Vector3 &p_world) const {
	if (!orthogonal) {
		return camera.origin;
	}
	Vector3 forward = get_forward();
	return p_world - forward * forward.dot(p_world - camera.origin);
}

// s&box EditorTool.IsPointInLasso (ray casting, even-odd rule).
bool MappingSelection::is_point_in_polygon(const Vector2 &p_point, const Vector<Vector2> &p_polygon) {
	if (p_polygon.size() < 3) {
		return false;
	}
	bool inside = false;
	for (int i = 0, j = p_polygon.size() - 1; i < p_polygon.size(); j = i++) {
		const Vector2 &a = p_polygon[i];
		const Vector2 &b = p_polygon[j];
		if ((a.y > p_point.y) != (b.y > p_point.y) && p_point.x < (b.x - a.x) * (p_point.y - a.y) / (b.y - a.y) + a.x) {
			inside = !inside;
		}
	}
	return inside;
}

// s&box SelectionTool.IsVertexOccluded traces the scene's render meshes; here the edited mesh
// itself is traced, skipping faces hidden in the editor.
bool MappingSelection::is_occluded(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_mesh_transform, const MappingScreenProjection &p_view, const Vector3 &p_world, const HashSet<int> *p_hidden_faces) {
	if (p_mesh.is_null() || Math::is_zero_approx(p_mesh_transform.basis.determinant())) {
		return false;
	}
	const Vector3 from = p_view.get_ray_origin(p_world);
	const real_t distance = from.distance_to(p_world);
	if (distance < CMP_EPSILON) {
		return false;
	}
	const Transform3D inv = p_mesh_transform.affine_inverse();
	Vector3 local_from = inv.xform(from);
	Vector3 local_dir = inv.basis.xform((p_world - from) / distance).normalized();
	Vector3 hit;
	if (p_mesh->intersect_ray(local_from, local_dir, &hit, p_hidden_faces) < 0) {
		return false;
	}
	// The vertex's own faces are hit at the vertex; only a hit clearly in front of it occludes.
	const real_t tolerance = MAX(real_t(0.002), distance * real_t(1e-4));
	return from.distance_to(p_mesh_transform.xform(hit)) < distance - tolerance;
}

namespace {

// A face, or a vertex or edge whose faces are all hidden, is left out (s&box IsFaceHidden et al.).
bool all_faces_hidden(const Vector<int> &p_faces, const HashSet<int> *p_hidden) {
	if (!p_hidden || p_faces.is_empty()) {
		return false;
	}
	for (int f : p_faces) {
		if (!p_hidden->has(f)) {
			return false;
		}
	}
	return true;
}

// Shared by lasso and box selection: p_inside tells whether a world point (in front of the camera)
// is inside the selection shape.
template <typename InsideFn>
Vector<int> select_elements(const Ref<PolygonMesh> &p_mesh, MappingSelection::ElementKind p_kind, const Transform3D &p_xform, const MappingScreenProjection &p_view, InsideFn p_inside, bool p_partial, bool p_through, const HashSet<int> *p_hidden) {
	Vector<int> r;
	if (p_mesh.is_null()) {
		return r;
	}
	const Vector3 forward = p_view.get_forward();
	auto in_front = [&](const Vector3 &p_world) {
		return forward.dot(p_world - p_view.camera.origin) > real_t(1e-4);
	};
	// Visible and inside, with the occlusion trace only for candidates (it is the expensive part).
	auto selectable = [&](const Vector3 &p_world) {
		if (!in_front(p_world) || !p_inside(p_world)) {
			return false;
		}
		return p_through || !MappingSelection::is_occluded(p_mesh, p_xform, p_view, p_world, p_hidden);
	};
	switch (p_kind) {
		case MappingSelection::ELEMENT_VERTICES: {
			for (int v = 0; v < p_mesh->get_vertex_count(); v++) {
				if (all_faces_hidden(p_mesh->get_vertex_faces(v), p_hidden)) {
					continue;
				}
				if (selectable(p_xform.xform(p_mesh->vertices[v]))) {
					r.push_back(v);
				}
			}
		} break;
		case MappingSelection::ELEMENT_EDGES: {
			Vector<Vector2i> edges = p_mesh->get_edges();
			for (int i = 0; i < edges.size(); i++) {
				if (all_faces_hidden(p_mesh->get_edge_faces(edges[i]), p_hidden)) {
					continue;
				}
				bool a = selectable(p_xform.xform(p_mesh->vertices[edges[i].x]));
				bool b = selectable(p_xform.xform(p_mesh->vertices[edges[i].y]));
				if (p_partial ? (a || b) : (a && b)) {
					r.push_back(i);
				}
			}
		} break;
		case MappingSelection::ELEMENT_FACES: {
			for (int f = 0; f < p_mesh->get_face_count(); f++) {
				if (p_hidden && p_hidden->has(f)) {
					continue;
				}
				const LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[f].corners;
				// A face with no vertex in the shape is never selected, so skip its occlusion traces.
				bool any_inside = false;
				for (const PolygonMesh::Corner &k : cs) {
					Vector3 p = p_xform.xform(p_mesh->vertices[k.vertex]);
					if (in_front(p) && p_inside(p)) {
						any_inside = true;
						break;
					}
				}
				if (!any_inside) {
					continue;
				}
				int visible_count = 0;
				int inside_count = 0;
				for (const PolygonMesh::Corner &k : cs) {
					Vector3 p = p_xform.xform(p_mesh->vertices[k.vertex]);
					if (!in_front(p) || (!p_through && MappingSelection::is_occluded(p_mesh, p_xform, p_view, p, p_hidden))) {
						continue;
					}
					visible_count++;
					inside_count += p_inside(p) ? 1 : 0;
				}
				if (visible_count == 0) {
					continue;
				}
				if (p_partial ? inside_count > 0 : inside_count == int(cs.size())) {
					r.push_back(f);
				}
			}
		} break;
	}
	return r;
}

} // namespace

Vector<int> MappingSelection::select_in_polygon(const Ref<PolygonMesh> &p_mesh, ElementKind p_kind, const Transform3D &p_mesh_transform, const MappingScreenProjection &p_view, const Vector<Vector2> &p_polygon, bool p_partial, bool p_through, const HashSet<int> *p_hidden_faces) {
	if (p_polygon.size() < 3) {
		return Vector<int>();
	}
	Rect2 bounds(p_polygon[0], Vector2());
	for (const Vector2 &p : p_polygon) {
		bounds.expand_to(p);
	}
	auto inside = [&](const Vector3 &p_world) {
		Vector2 screen;
		return p_view.project(p_world, screen) && bounds.has_point(screen) && is_point_in_polygon(screen, p_polygon);
	};
	return select_elements(p_mesh, p_kind, p_mesh_transform, p_view, inside, p_partial, p_through, p_hidden_faces);
}

Vector<int> MappingSelection::select_in_frustum(const Ref<PolygonMesh> &p_mesh, ElementKind p_kind, const Transform3D &p_mesh_transform, const MappingScreenProjection &p_view, const Vector<Plane> &p_frustum, bool p_partial, bool p_through, const HashSet<int> *p_hidden_faces) {
	auto inside = [&](const Vector3 &p_world) {
		for (const Plane &plane : p_frustum) {
			if (plane.is_point_over(p_world)) {
				return false;
			}
		}
		return true;
	};
	return select_elements(p_mesh, p_kind, p_mesh_transform, p_view, inside, p_partial, p_through, p_hidden_faces);
}

Vector<int> MappingSelection::remove_hidden(const Ref<PolygonMesh> &p_mesh, ElementKind p_kind, const Vector<int> &p_ids, const HashSet<int> *p_hidden_faces) {
	if (p_mesh.is_null() || !p_hidden_faces || p_hidden_faces->is_empty()) {
		return p_ids;
	}
	Vector<Vector2i> edges;
	if (p_kind == ELEMENT_EDGES) {
		edges = p_mesh->get_edges();
	}
	Vector<int> r;
	for (int id : p_ids) {
		bool hidden = false;
		switch (p_kind) {
			case ELEMENT_VERTICES:
				hidden = all_faces_hidden(p_mesh->get_vertex_faces(id), p_hidden_faces);
				break;
			case ELEMENT_EDGES:
				hidden = id >= 0 && id < edges.size() && all_faces_hidden(p_mesh->get_edge_faces(edges[id]), p_hidden_faces);
				break;
			case ELEMENT_FACES:
				hidden = p_hidden_faces->has(id);
				break;
		}
		if (!hidden) {
			r.push_back(id);
		}
	}
	return r;
}

Vector<int> MappingSelection::apply_drag_selection(const Vector<int> &p_current, const Vector<int> &p_inside, bool p_add, bool p_remove) {
	HashSet<int> inside;
	for (int id : p_inside) {
		inside.insert(id);
	}
	Vector<int> r;
	if (p_remove) {
		for (int id : p_current) {
			if (!inside.has(id)) {
				r.push_back(id);
			}
		}
		return r;
	}
	if (p_add) {
		r = p_current;
	}
	for (int id : p_inside) {
		if (!r.has(id)) {
			r.push_back(id);
		}
	}
	return r;
}

Vector<int> MappingSelection::find_similar_faces(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces, real_t p_tolerance, const HashSet<int> *p_hidden_faces, bool p_same_normal, bool p_same_material) {
	Vector<int> r;
	for (int f = 0; f < p_mesh->get_face_count(); f++) {
		if (p_hidden_faces && p_hidden_faces->has(f)) {
			continue;
		}
		int corners = p_mesh->get_face_vertices(f).size();
		real_t area = p_mesh->get_face_area(f);
		for (int seed : p_faces) {
			if (seed < 0 || seed >= p_mesh->get_face_count() || p_mesh->get_face_vertices(seed).size() != corners || Math::abs(p_mesh->get_face_area(seed) - area) > p_tolerance * MAX(area, p_mesh->get_face_area(seed))) {
				continue;
			}
			if ((p_same_normal && !p_mesh->get_face_normal(seed).is_equal_approx(p_mesh->get_face_normal(f))) || (p_same_material && p_mesh->get_face_material(seed) != p_mesh->get_face_material(f))) {
				continue;
			}
			r.push_back(f);
			break;
		}
	}
	return r;
}

Vector3i MappingSelection::get_topology_key(const Ref<PolygonMesh> &p_mesh) {
	return Vector3i(p_mesh->get_vertex_count(), p_mesh->get_edges().size(), p_mesh->get_face_count());
}
