#include "mapping_decal.h"

MappingDecal::Plan MappingDecal::plan(const Ref<PolygonMesh> &p_mesh, int p_face, const Transform3D &p_mesh_transform, const Vector3 &p_hit, real_t p_size, real_t p_depth, bool p_fit_face) {
	Plan plan;
	ERR_FAIL_COND_V(p_mesh.is_null() || p_face < 0 || p_face >= p_mesh->get_face_count(), plan);
	const LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[p_face].corners;
	Vector3 normal = p_mesh_transform.basis.inverse().transposed().xform(p_mesh->get_face_normal(p_face)).normalized();
	// The first edge sets the direction along the face, so the decal follows the face like its texture does.
	Vector3 x = p_mesh_transform.basis.xform(p_mesh->vertices[cs[1].vertex] - p_mesh->vertices[cs[0].vertex]);
	x = (x - normal * x.dot(normal)).normalized();
	if (x == Vector3()) {
		x = normal.get_any_perpendicular();
	}
	Basis basis;
	basis.set_column(0, x);
	basis.set_column(1, normal);
	basis.set_column(2, x.cross(normal));
	plan.transform = Transform3D(basis, p_hit);
	plan.size = Vector3(p_size, p_depth, p_size);
	if (p_fit_face) {
		Vector3 z = basis.get_column(2);
		Vector2 min(Math::INF, Math::INF);
		Vector2 max(-Math::INF, -Math::INF);
		for (const PolygonMesh::Corner &c : cs) {
			Vector3 v = p_mesh_transform.xform(p_mesh->vertices[c.vertex]);
			Vector2 p(v.dot(x), v.dot(z));
			min = min.min(p);
			max = max.max(p);
		}
		// Center on the bounds, in the face's plane.
		Vector3 on_plane = p_hit - x * p_hit.dot(x) - z * p_hit.dot(z);
		plan.transform.origin = on_plane + x * ((min.x + max.x) * 0.5) + z * ((min.y + max.y) * 0.5);
		plan.size = Vector3(max.x - min.x, p_depth, max.y - min.y);
	}
	return plan;
}
