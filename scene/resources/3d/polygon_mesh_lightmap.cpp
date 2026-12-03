/**************************************************************************/
/*  polygon_mesh_lightmap.cpp                                             */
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

// PolygonMesh lightmap UV2: unwrap once in the editor (xatlas), store the result per corner.
//
// Godot's lightmap unwrapper is an editor-only module, so a mesh rebuilt at runtime cannot
// unwrap itself. Storing the UV2 in the polygon data lets every rebuild (editor, game,
// exported project) write the same lightmap coordinates that LightmapGI baked against.

#include "scene/resources/3d/polygon_mesh.h"

#include "core/templates/hashfuncs.h"

extern bool (*array_mesh_lightmap_unwrap_callback)(float p_texel_size, const float *p_vertices, const float *p_normals, int p_vertex_count, const int *p_indices, int p_index_count, const uint8_t *p_cache_data, bool *r_use_cache, uint8_t **r_mesh_cache, int *r_mesh_cache_size, float **r_uv, int **r_vertex, int *r_vertex_count, int **r_index, int *r_index_count, int *r_size_hint_x, int *r_size_hint_y);

bool PolygonMesh::is_lightmap_unwrap_available() {
	return array_mesh_lightmap_unwrap_callback != nullptr;
}

uint32_t PolygonMesh::get_geometry_hash() const {
	uint32_t h = hash_murmur3_one_32(vertices.size());
	for (const Vector3 &v : vertices) {
		h = hash_murmur3_one_real(v.x, h);
		h = hash_murmur3_one_real(v.y, h);
		h = hash_murmur3_one_real(v.z, h);
	}
	h = hash_murmur3_one_32(faces.size(), h);
	for (const Face &f : faces) {
		h = hash_murmur3_one_32(f.corners.size(), h);
		for (const Corner &k : f.corners) {
			h = hash_murmur3_one_32(k.vertex, h);
		}
	}
	return hash_fmix32(h);
}

bool PolygonMesh::is_lightmap_uv2_current() const {
	return lightmap_uv2 && lightmap_geometry_hash == get_geometry_hash();
}

void PolygonMesh::clear_lightmap_uv2() {
	if (!lightmap_uv2) {
		return;
	}
	lightmap_uv2 = false;
	lightmap_size_hint = Size2i();
	lightmap_geometry_hash = 0;
	for (Face &f : faces) {
		for (Corner &k : f.corners) {
			k.uv2 = Vector2();
		}
	}
	emit_changed();
}

Error PolygonMesh::generate_lightmap_uv2(real_t p_texel_size) {
	ERR_FAIL_COND_V_MSG(array_mesh_lightmap_unwrap_callback == nullptr, ERR_UNAVAILABLE, "Lightmap UV2 unwrapping needs the xatlas unwrapper, which only editor builds include. Unwrap in the editor; the UV2 is saved with the mesh.");
	ERR_FAIL_COND_V_MSG(p_texel_size <= 0.0, ERR_PARAMETER_RANGE_ERROR, "Texel size must be greater than 0.");
	ERR_FAIL_COND_V(!is_valid(), ERR_INVALID_DATA);

	// One unwrap vertex per face corner with the flat face normal, so charts follow faces and
	// each output vertex maps back to exactly one corner.
	LocalVector<float> positions;
	LocalVector<float> normals;
	LocalVector<int> indices;
	LocalVector<Vector2i> corner_of; // Unwrap vertex -> (face, corner).
	for (uint32_t f = 0; f < faces.size(); f++) {
		const LocalVector<Corner> &cs = faces[f].corners;
		Vector3 n = get_face_normal(f);
		int base = corner_of.size();
		for (uint32_t c = 0; c < cs.size(); c++) {
			const Vector3 &p = vertices[cs[c].vertex];
			positions.push_back(p.x);
			positions.push_back(p.y);
			positions.push_back(p.z);
			normals.push_back(n.x);
			normals.push_back(n.y);
			normals.push_back(n.z);
			corner_of.push_back(Vector2i(f, c));
		}
		for (int c : triangulate_face(f)) {
			indices.push_back(base + c);
		}
	}
	if (indices.is_empty()) {
		clear_lightmap_uv2();
		return OK;
	}

	float *gen_uvs = nullptr;
	int *gen_vertices = nullptr;
	int *gen_indices = nullptr;
	int gen_vertex_count = 0;
	int gen_index_count = 0;
	int size_x = 0;
	int size_y = 0;
	bool use_cache = false;
	uint8_t *gen_cache = nullptr;
	int gen_cache_size = 0;
	bool ok = array_mesh_lightmap_unwrap_callback(p_texel_size, positions.ptr(), normals.ptr(), corner_of.size(), indices.ptr(), indices.size(), nullptr, &use_cache, &gen_cache, &gen_cache_size, &gen_uvs, &gen_vertices, &gen_vertex_count, &gen_indices, &gen_index_count, &size_x, &size_y);
	if (gen_cache_size > 0) {
		memfree(gen_cache);
	}
	ERR_FAIL_COND_V_MSG(!ok, ERR_CANT_CREATE, "Lightmap UV2 unwrap failed.");

	// xatlas may split a corner across charts; the first output vertex for it wins, which keeps
	// each corner's UV2 inside one chart.
	LocalVector<bool> assigned;
	assigned.resize(corner_of.size());
	for (uint32_t i = 0; i < assigned.size(); i++) {
		assigned[i] = false;
	}
	for (int i = 0; i < gen_vertex_count; i++) {
		int source = gen_vertices[i];
		if (source < 0 || source >= int(corner_of.size()) || assigned[source]) {
			continue;
		}
		assigned[source] = true;
		const Vector2i &fc = corner_of[source];
		faces[fc.x].corners[fc.y].uv2 = Vector2(gen_uvs[i * 2 + 0], gen_uvs[i * 2 + 1]);
	}
	if (!use_cache) {
		memfree(gen_vertices);
		memfree(gen_indices);
		memfree(gen_uvs);
	}
	lightmap_uv2 = true;
	lightmap_size_hint = Size2i(size_x, size_y);
	lightmap_geometry_hash = get_geometry_hash();
	emit_changed();
	return OK;
}
