/**************************************************************************/
/*  scene_mapping_geometry.cpp                                            */
/**************************************************************************/
/*                         This file is part of:                          */
/*                              IRON ENGINE                               */
/*               https://github.com/tuxpepe1893/iron-engine               */
/**************************************************************************/
/* Copyright (c) 2026-present David Tatikashvili and                      */
/*                           Iron Engine contributors (see AUTHORS.md).   */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/

#include "scene_mapping_geometry.h"

#include "core/math/geometry_2d.h"
#include "scene/resources/3d/polygon_mesh.h"
#include "scene/resources/3d/primitive_meshes.h"
#include "scene/resources/material.h"

SceneMappingGeometry SceneMappingGeometry::box() {
	SceneMappingGeometry g;
	g.vertices = { Vector3(-1, -1, -1), Vector3(1, -1, -1), Vector3(1, 1, -1), Vector3(-1, 1, -1), Vector3(-1, -1, 1), Vector3(1, -1, 1), Vector3(1, 1, 1), Vector3(-1, 1, 1) };
	// Clockwise winding, as required by Iron's renderer (Y up, forward -Z).
	const int sides[6][4] = { { 0, 1, 2, 3 }, { 5, 4, 7, 6 }, { 4, 0, 3, 7 }, { 1, 5, 6, 2 }, { 3, 2, 6, 7 }, { 4, 5, 1, 0 } };
	for (const auto &side : sides) {
		Face f;
		for (int v : side) {
			f.vertices.push_back(v);
		}
		g.faces.push_back(f);
		g.project_uv(g.faces.size() - 1);
	}
	g.colors.resize(g.vertices.size());
	g.colors.fill(Color(1, 1, 1));
	return g;
}

SceneMappingGeometry SceneMappingGeometry::primitive(int p_type) {
	if (p_type == 0) {
		return box();
	}
	Ref<PrimitiveMesh> mesh;
	if (p_type == 1) {
		Ref<SphereMesh> sphere;
		sphere.instantiate();
		sphere->set_radial_segments(16);
		sphere->set_rings(8);
		mesh = sphere;
	} else if (p_type == 2) {
		Ref<CylinderMesh> cylinder;
		cylinder.instantiate();
		cylinder->set_radial_segments(16);
		mesh = cylinder;
	} else {
		Ref<PlaneMesh> plane;
		plane.instantiate();
		plane->set_subdivide_width(8);
		plane->set_subdivide_depth(8);
		mesh = plane;
	}
	return from_mesh(mesh);
}

bool SceneMappingGeometry::is_valid() const {
	if (vertices.is_empty() || colors.size() != vertices.size()) {
		return false;
	}
	for (const Vector3 &v : vertices) {
		if (!v.is_finite()) {
			return false;
		}
	}
	for (const Color &c : colors) {
		if (!Math::is_finite(c.r) || !Math::is_finite(c.g) || !Math::is_finite(c.b) || !Math::is_finite(c.a)) {
			return false;
		}
	}
	for (const Face &f : faces) {
		if (f.vertices.size() < 3 || f.uv.size() != f.vertices.size()) {
			return false;
		}
		for (int v : f.vertices) {
			if (v < 0 || v >= vertices.size()) {
				return false;
			}
		}
		for (const Vector2 &uv : f.uv) {
			if (!uv.is_finite()) {
				return false;
			}
		}
	}
	return true;
}

Vector3 SceneMappingGeometry::normal(int p_face) const {
	const Face &f = faces[p_face];
	Vector3 n;
	for (int i = 0; i < f.vertices.size(); i++) {
		const Vector3 &a = vertices[f.vertices[i]];
		const Vector3 &b = vertices[f.vertices[(i + 1) % f.vertices.size()]];
		n += b.cross(a);
	}
	return n.normalized();
}

Vector<int> SceneMappingGeometry::triangles(int p_face) const {
	const Face &f = faces[p_face];
	Vector3 n = normal(p_face).abs();
	int axis = n.max_axis_index();
	Vector<Vector2> polygon;
	for (int v : f.vertices) {
		polygon.push_back(Vector2(vertices[v][(axis + 1) % 3], vertices[v][(axis + 2) % 3]));
	}
	Vector<int> result = Geometry2D::triangulate_polygon(polygon);
	// The triangulator normalizes orientation; restore the original face winding.
	if (result.size() >= 3) {
		Vector3 a = vertices[f.vertices[result[0]]];
		Vector3 b = vertices[f.vertices[result[1]]];
		Vector3 c = vertices[f.vertices[result[2]]];
		if ((c - a).cross(b - a).dot(normal(p_face)) < 0) {
			for (int i = 0; i < result.size(); i += 3) {
				SWAP(result.write[i + 1], result.write[i + 2]);
			}
		}
	}
	return result;
}

void SceneMappingGeometry::project_uv(int p_face) {
	Face &f = faces.write[p_face];
	int axis = normal(p_face).abs().max_axis_index();
	f.uv.clear();
	for (int v : f.vertices) {
		f.uv.push_back(Vector2(vertices[v][(axis + 1) % 3], vertices[v][(axis + 2) % 3]));
	}
}

SceneMappingGeometry SceneMappingGeometry::from_mesh(const Ref<Mesh> &p_mesh) {
	SceneMappingGeometry g;
	if (p_mesh.is_null()) {
		return g;
	}
	if (PolygonMesh::has_legacy_mapping_meta(p_mesh)) {
		Dictionary data = PolygonMesh::get_legacy_mapping_meta(p_mesh);
		if (int(data.get("version", 0)) == 1) {
			g.vertices = data.get("vertices", PackedVector3Array());
			g.colors = data.get("colors", PackedColorArray());
			Array fs = data.get("faces", Array());
			for (int i = 0; i < fs.size(); i++) {
				Dictionary fd = fs[i];
				Face f;
				f.vertices = fd.get("vertices", PackedInt32Array());
				f.uv = fd.get("uv", PackedVector2Array());
				f.material = fd.get("material", Variant());
				g.faces.push_back(f);
			}
			if (g.is_valid()) {
				return g;
			}
			g = SceneMappingGeometry();
		}
	}
	// Preserve UV seams as per-corner data, weld coincident vertices for editing.
	HashMap<Vector3, int> welded;
	for (int s = 0; s < p_mesh->get_surface_count(); s++) {
		if (p_mesh->surface_get_primitive_type(s) != Mesh::PRIMITIVE_TRIANGLES) {
			continue;
		}
		Array arrays = p_mesh->surface_get_arrays(s);
		if (arrays.size() != Mesh::ARRAY_MAX) {
			continue;
		}
		Vector<Vector3> vs = arrays[Mesh::ARRAY_VERTEX];
		Vector<Vector2> uvs = arrays[Mesh::ARRAY_TEX_UV];
		Vector<Color> cs = arrays[Mesh::ARRAY_COLOR];
		Vector<int> ids = arrays[Mesh::ARRAY_INDEX];
		if (ids.is_empty()) {
			for (int i = 0; i < vs.size(); i++) {
				ids.push_back(i);
			}
		}
		for (int i = 0; i + 2 < ids.size(); i += 3) {
			Face f;
			f.material = p_mesh->surface_get_material(s);
			for (int j = 0; j < 3; j++) {
				int v = ids[i + j];
				if (v < 0 || v >= vs.size()) {
					return SceneMappingGeometry();
				}
				if (!welded.has(vs[v])) {
					welded[vs[v]] = g.vertices.size();
					g.vertices.push_back(vs[v]);
					g.colors.push_back(cs.size() == vs.size() ? cs[v] : Color(1, 1, 1));
				}
				f.vertices.push_back(welded[vs[v]]);
				f.uv.push_back(uvs.size() == vs.size() ? uvs[v] : Vector2());
			}
			if (f.vertices[0] != f.vertices[1] && f.vertices[1] != f.vertices[2] && f.vertices[0] != f.vertices[2]) {
				g.faces.push_back(f);
			}
		}
	}
	return g;
}

Ref<ArrayMesh> SceneMappingGeometry::to_mesh() const {
	Ref<ArrayMesh> mesh;
	mesh.instantiate();
	ERR_FAIL_COND_V(!is_valid(), mesh);
	Vector<Ref<Material>> materials;
	for (const Face &f : faces) {
		if (!materials.has(f.material)) {
			materials.push_back(f.material);
		}
	}
	for (const Ref<Material> &material : materials) {
		Vector<Vector3> vs, ns;
		Vector<Vector2> uvs;
		Vector<Color> cs;
		for (int fi = 0; fi < faces.size(); fi++) {
			const Face &f = faces[fi];
			if (f.material != material) {
				continue;
			}
			Vector<int> ts = triangles(fi);
			for (int c : ts) {
				vs.push_back(vertices[f.vertices[c]]);
				ns.push_back(normal(fi));
				uvs.push_back(f.uv[c]);
				cs.push_back(colors[f.vertices[c]]);
			}
		}
		if (vs.is_empty()) {
			continue;
		}
		Array arrays;
		arrays.resize(Mesh::ARRAY_MAX);
		arrays[Mesh::ARRAY_VERTEX] = vs;
		arrays[Mesh::ARRAY_NORMAL] = ns;
		arrays[Mesh::ARRAY_TEX_UV] = uvs;
		arrays[Mesh::ARRAY_COLOR] = cs;
		mesh->add_surface_from_arrays(Mesh::PRIMITIVE_TRIANGLES, arrays);
		Ref<Material> display_material = material;
		if (display_material.is_null()) {
			Ref<StandardMaterial3D> fallback;
			fallback.instantiate();
			fallback->set_flag(BaseMaterial3D::FLAG_ALBEDO_FROM_VERTEX_COLOR, true);
			display_material = fallback;
		}
		mesh->surface_set_material(mesh->get_surface_count() - 1, display_material);
	}
	Dictionary data;
	data["version"] = 1;
	data["vertices"] = vertices;
	data["colors"] = colors;
	Array fs;
	for (const Face &f : faces) {
		Dictionary fd;
		fd["vertices"] = f.vertices;
		fd["uv"] = f.uv;
		fd["material"] = f.material;
		fs.push_back(fd);
	}
	data["faces"] = fs;
	mesh->set_meta("_iron_mapping", data);
	return mesh;
}

void SceneMappingGeometry::extrude(const Vector<int> &p_faces, real_t p_distance) {
	for (int fi : p_faces) {
		if (fi < 0 || fi >= faces.size()) {
			continue;
		}
		Face original = faces[fi];
		Face cap = original;
		Vector3 offset = normal(fi) * p_distance;
		for (int i = 0; i < original.vertices.size(); i++) {
			cap.vertices.write[i] = vertices.size();
			vertices.push_back(vertices[original.vertices[i]] + offset);
			colors.push_back(colors[original.vertices[i]]);
		}
		faces.write[fi] = cap;
		for (int i = 0; i < original.vertices.size(); i++) {
			int j = (i + 1) % original.vertices.size();
			Face side;
			side.vertices = { original.vertices[i], original.vertices[j], cap.vertices[j], cap.vertices[i] };
			side.material = original.material;
			faces.push_back(side);
			project_uv(faces.size() - 1);
		}
	}
}

void SceneMappingGeometry::inset(const Vector<int> &p_faces, real_t p_amount) {
	for (int fi : p_faces) {
		if (fi < 0 || fi >= faces.size()) {
			continue;
		}
		Face old = faces[fi];
		Vector3 center;
		Vector2 uv_center;
		for (int i = 0; i < old.vertices.size(); i++) {
			center += vertices[old.vertices[i]];
			uv_center += old.uv[i];
		}
		center /= old.vertices.size();
		uv_center /= old.vertices.size();
		int first_side = faces.size();
		extrude(Vector<int>({ fi }), 0);
		Face &cap = faces.write[fi];
		for (int i = 0; i < cap.vertices.size(); i++) {
			vertices.write[cap.vertices[i]] = vertices[cap.vertices[i]].lerp(center, CLAMP(p_amount, 0.001, 0.999));
			cap.uv.write[i] = cap.uv[i].lerp(uv_center, CLAMP(p_amount, 0.001, 0.999));
		}
		for (int side = first_side; side < faces.size(); side++) {
			project_uv(side);
		}
	}
}

void SceneMappingGeometry::subdivide(const Vector<int> &p_faces) {
	HashMap<uint64_t, int> midpoints;
	int original_face_count = faces.size();
	for (int fi : p_faces) {
		if (fi < 0 || fi >= faces.size()) {
			continue;
		}
		Face old = faces[fi];
		Vector3 center;
		Vector2 uv_center;
		Color color(0, 0, 0, 0);
		Vector<int> mids;
		for (int i = 0; i < old.vertices.size(); i++) {
			int a = old.vertices[i], b = old.vertices[(i + 1) % old.vertices.size()];
			center += vertices[a];
			uv_center += old.uv[i];
			color += colors[a];
			uint64_t key = (uint64_t(MIN(a, b)) << 32) | uint32_t(MAX(a, b));
			if (!midpoints.has(key)) {
				midpoints[key] = vertices.size();
				vertices.push_back((vertices[a] + vertices[b]) * 0.5);
				colors.push_back(colors[a].lerp(colors[b], 0.5));
			}
			mids.push_back(midpoints[key]);
		}
		center /= old.vertices.size();
		uv_center /= old.vertices.size();
		int ci = vertices.size();
		vertices.push_back(center);
		colors.push_back(color / old.vertices.size());
		for (int i = 0; i < old.vertices.size(); i++) {
			int prev = (i + old.vertices.size() - 1) % old.vertices.size();
			int next = (i + 1) % old.vertices.size();
			Face f;
			f.vertices = { old.vertices[i], mids[i], ci, mids[prev] };
			f.uv = { old.uv[i], (old.uv[i] + old.uv[next]) * 0.5, uv_center, (old.uv[prev] + old.uv[i]) * 0.5 };
			f.material = old.material;
			if (i == 0) {
				faces.write[fi] = f;
			} else {
				faces.push_back(f);
			}
		}
	}
	// Split adjacent unselected edges too, avoiding cracks and T-junctions.
	for (int fi = 0; fi < original_face_count; fi++) {
		if (p_faces.has(fi)) {
			continue;
		}
		Face original = faces[fi];
		Face &face = faces.write[fi];
		face.vertices.clear();
		face.uv.clear();
		for (int i = 0; i < original.vertices.size(); i++) {
			int j = (i + 1) % original.vertices.size();
			int a = original.vertices[i], b = original.vertices[j];
			uint64_t key = (uint64_t(MIN(a, b)) << 32) | uint32_t(MAX(a, b));
			face.vertices.push_back(a);
			face.uv.push_back(original.uv[i]);
			if (midpoints.has(key)) {
				face.vertices.push_back(midpoints[key]);
				face.uv.push_back((original.uv[i] + original.uv[j]) * 0.5);
			}
		}
	}
}

void SceneMappingGeometry::erase_faces(const Vector<int> &p_faces) {
	for (int i = faces.size() - 1; i >= 0; i--) {
		if (p_faces.has(i)) {
			faces.remove_at(i);
		}
	}
}
