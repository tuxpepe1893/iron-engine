#include "mapping_analysis.h"

#include "scene/resources/material.h"

namespace {

// s&box measures in inches; these are the same distances in meters.
const real_t RAY_TIE = 0.0025;
const real_t SAMPLE_LIFT = 0.0127;
const real_t MIN_FACE_AREA = 0.00001;
const real_t MAX_RAY_DISTANCE = 400;
const real_t BOUNDS_MARGIN = 0.0025;

struct Triangle {
	Vector3 a;
	Vector3 edge1;
	Vector3 edge2;
	Vector3 normal;
};

struct Group {
	AABB bounds;
	LocalVector<Triangle> triangles;
};

// Whether a material blocks the view: opaque, and not nodraw (a tools material). Shaders are unknown, so they do not.
bool is_occluder(const Ref<Material> &p_material) {
	if (p_material.is_null()) {
		return true;
	}
	Ref<BaseMaterial3D> base = p_material;
	return base.is_valid() && !PolygonMesh::is_nodraw_material(p_material) && base->get_transparency() == BaseMaterial3D::TRANSPARENCY_DISABLED;
}

Ref<Material> face_material(const Ref<PolygonMesh> &p_mesh, int p_face) {
	int m = p_mesh->faces[p_face].material;
	return m >= 0 && m < p_mesh->get_material_count() ? p_mesh->get_material_list()[m] : Ref<Material>();
}

Vector3 world_normal(const Transform3D &p_transform, const Vector3 &p_normal) {
	return p_transform.basis.inverse().transposed().xform(p_normal).normalized();
}

// The area of a face as placed.
real_t world_area(const MappingAnalysis::Source &p_source, int p_face) {
	const LocalVector<PolygonMesh::Corner> &cs = p_source.mesh->faces[p_face].corners;
	Vector3 sum;
	for (uint32_t i = 0; i < cs.size(); i++) {
		sum += p_source.transform.xform(p_source.mesh->vertices[cs[i].vertex]).cross(p_source.transform.xform(p_source.mesh->vertices[cs[(i + 1) % cs.size()].vertex]));
	}
	return sum.length() * 0.5;
}

// Two sided Moller-Trumbore, with a little slack on the edges so a ray down a shared edge still hits.
bool intersect(const Vector3 &p_origin, const Vector3 &p_direction, const Triangle &p_triangle, real_t &r_distance) {
	const real_t slack = 1e-5;
	Vector3 p = p_direction.cross(p_triangle.edge2);
	real_t det = p_triangle.edge1.dot(p);
	if (Math::abs(det) < 1e-12) {
		return false;
	}
	real_t inv = 1 / det;
	Vector3 s = p_origin - p_triangle.a;
	real_t u = s.dot(p) * inv;
	if (u < -slack || u > 1 + slack) {
		return false;
	}
	Vector3 q = s.cross(p_triangle.edge1);
	real_t v = p_direction.dot(q) * inv;
	if (v < -slack || u + v > 1 + slack) {
		return false;
	}
	r_distance = p_triangle.edge2.dot(q) * inv;
	return r_distance > 1e-6;
}

// Whether the ray leaves through the back of a face before it reaches the front of any, which is what
// happens when it starts inside a closed solid. A front and a back face at the same distance, like a
// two sided sheet, do not count.
bool starts_inside(const LocalVector<Group> &p_groups, const Vector3 &p_start, const Vector3 &p_direction) {
	real_t nearest_front = Math::INF;
	real_t nearest_back = Math::INF;
	for (const Group &group : p_groups) {
		if (!group.bounds.intersects_segment(p_start, p_start + p_direction * MAX_RAY_DISTANCE)) {
			continue;
		}
		for (const Triangle &t : group.triangles) {
			real_t d;
			if (!intersect(p_start, p_direction, t, d) || d > MAX_RAY_DISTANCE) {
				continue;
			}
			real_t &nearest = t.normal.dot(p_direction) > 0 ? nearest_back : nearest_front;
			nearest = MIN(nearest, d);
		}
	}
	return nearest_back < Math::INF && nearest_back < nearest_front - RAY_TIE;
}

String material_name(const Ref<Material> &p_material) {
	if (p_material.is_null()) {
		return "(default)";
	}
	if (!p_material->get_path().is_empty() && !p_material->get_path().contains("::")) {
		return p_material->get_path();
	}
	return p_material->get_name().is_empty() ? vformat("%s #%d", p_material->get_class(), (int64_t)p_material->get_instance_id()) : p_material->get_name();
}

} // namespace

MappingAnalysis::Report MappingAnalysis::analyze(const Vector<Source> &p_sources) {
	Report report;
	HashMap<String, int> by_name;
	for (const Source &source : p_sources) {
		if (source.mesh.is_null()) {
			continue;
		}
		const Ref<PolygonMesh> &mesh = source.mesh;
		MeshCost cost;
		cost.name = source.name;
		cost.faces = mesh->get_face_count();
		cost.vertices = mesh->get_vertex_count();
		cost.size = source.transform.xform(mesh->get_aabb()).size;
		HashSet<String> used;
		HashSet<String> counted;
		for (int f = 0; f < cost.faces; f++) {
			int triangles = MAX(0, int(mesh->faces[f].corners.size()) - 2);
			cost.triangles += triangles;
			String name = material_name(face_material(mesh, f));
			used.insert(name);
			int *index = by_name.getptr(name);
			if (!index) {
				by_name[name] = report.materials.size();
				index = by_name.getptr(name);
				report.materials.push_back(MaterialUse());
				report.materials.write[*index].name = name;
			}
			MaterialUse &use = report.materials.write[*index];
			if (!counted.has(name)) {
				counted.insert(name);
				use.meshes++;
			}
			use.faces++;
			use.triangles += triangles;
			use.area += world_area(source, f);
		}
		cost.materials = used.size();
		report.faces += cost.faces;
		report.vertices += cost.vertices;
		report.triangles += cost.triangles;
		report.meshes.push_back(cost);
	}
	struct ByTriangles {
		bool operator()(const MeshCost &a, const MeshCost &b) const { return a.triangles > b.triangles; }
	};
	struct UseByTriangles {
		bool operator()(const MaterialUse &a, const MaterialUse &b) const { return a.triangles > b.triangles; }
	};
	report.meshes.sort_custom<ByTriangles>();
	report.materials.sort_custom<UseByTriangles>();
	return report;
}

String MappingAnalysis::Report::to_text(int p_limit) const {
	String text = vformat("%d meshes, %d faces, %d vertices, %d triangles\n", meshes.size(), faces, vertices, triangles);
	text += "Heaviest meshes:\n";
	for (int i = 0; i < MIN(p_limit, meshes.size()); i++) {
		const MeshCost &m = meshes[i];
		text += vformat("  %s: %d triangles, %d faces, %d vertices, %d materials, %.2f x %.2f x %.2f m\n", m.name, m.triangles, m.faces, m.vertices, m.materials, m.size.x, m.size.y, m.size.z);
	}
	text += "Materials:\n";
	for (int i = 0; i < MIN(p_limit, materials.size()); i++) {
		const MaterialUse &m = materials[i];
		text += vformat("  %s: %d faces, %d triangles, %.2f m2, %d meshes\n", m.name, m.faces, m.triangles, m.area, m.meshes);
	}
	return text;
}

Vector<Vector<int>> MappingAnalysis::find_hidden_faces(const Vector<Source> &p_sources) {
	LocalVector<Group> groups;
	for (const Source &source : p_sources) {
		if (source.mesh.is_null()) {
			continue;
		}
		Group group;
		bool first = true;
		for (uint32_t f = 0; f < source.mesh->faces.size(); f++) {
			const LocalVector<PolygonMesh::Corner> &cs = source.mesh->faces[f].corners;
			if (cs.size() < 3 || !is_occluder(face_material(source.mesh, f))) {
				continue;
			}
			Vector3 normal = world_normal(source.transform, source.mesh->get_face_normal(f));
			Vector3 a = source.transform.xform(source.mesh->vertices[cs[0].vertex]);
			for (uint32_t i = 1; i + 1 < cs.size(); i++) {
				Vector3 b = source.transform.xform(source.mesh->vertices[cs[i].vertex]);
				Vector3 c = source.transform.xform(source.mesh->vertices[cs[i + 1].vertex]);
				group.triangles.push_back({ a, b - a, c - a, normal });
				if (first) {
					group.bounds = AABB(a, Vector3());
					first = false;
				}
				group.bounds.expand_to(a);
				group.bounds.expand_to(b);
				group.bounds.expand_to(c);
			}
		}
		if (!group.triangles.is_empty()) {
			group.bounds = group.bounds.grow(BOUNDS_MARGIN);
			groups.push_back(group);
		}
	}

	Vector<Vector<int>> result;
	for (const Source &source : p_sources) {
		Vector<int> hidden;
		if (source.mesh.is_valid() && !groups.is_empty()) {
			for (uint32_t f = 0; f < source.mesh->faces.size(); f++) {
				const LocalVector<PolygonMesh::Corner> &cs = source.mesh->faces[f].corners;
				if (cs.size() < 3 || PolygonMesh::is_nodraw_material(face_material(source.mesh, f))) {
					continue;
				}
				if (world_area(source, f) < MIN_FACE_AREA) {
					continue;
				}
				Vector3 normal = world_normal(source.transform, source.mesh->get_face_normal(f));
				Vector3 center = source.transform.xform(source.mesh->get_face_center(f));
				Vector3 tangent = source.transform.basis.xform(source.mesh->vertices[cs[1].vertex] - source.mesh->vertices[cs[0].vertex]).normalized();
				Vector3 tilted = (normal + tangent * 0.7).normalized();
				// The center and each corner pulled slightly inwards, tested in two directions so a lone one sided plane is less likely to count as solid.
				bool hidden_face = true;
				for (uint32_t i = 0; i <= cs.size() && hidden_face; i++) {
					Vector3 sample = i == 0 ? center : source.transform.xform(source.mesh->vertices[cs[i - 1].vertex]).lerp(center, 0.1);
					Vector3 start = sample + normal * SAMPLE_LIFT;
					hidden_face = starts_inside(groups, start, normal) && starts_inside(groups, start, tilted);
				}
				if (hidden_face) {
					hidden.push_back(f);
				}
			}
		}
		result.push_back(hidden);
	}
	return result;
}
