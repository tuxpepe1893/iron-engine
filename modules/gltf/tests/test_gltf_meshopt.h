/**************************************************************************/
/*  test_gltf_meshopt.h                                                   */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

#pragma once

#include "tests/test_macros.h"

#include "modules/modules_enabled.gen.h"

#if defined(TOOLS_ENABLED) && defined(MODULE_MESHOPTIMIZER_ENABLED)

#include "../gltf_document.h"
#include "../gltf_state.h"

#include "core/crypto/crypto_core.h"
#include "core/io/json.h"
#include "scene/resources/3d/importer_mesh.h"

#include <thirdparty/meshoptimizer/meshoptimizer.h>

namespace TestGltf {

// A grid of GRID x GRID vertices, indexed as two triangles per cell.
static constexpr int MESHOPT_GRID = 9;

static Vector<float> _meshopt_grid_positions() {
	Vector<float> positions;
	for (int y = 0; y < MESHOPT_GRID; y++) {
		for (int x = 0; x < MESHOPT_GRID; x++) {
			positions.push_back(x * 0.25f - 1.0f);
			positions.push_back(y * 0.25f - 1.0f);
			positions.push_back(Math::sin(x * 0.7f) * Math::cos(y * 0.5f) * 0.25f);
		}
	}
	return positions;
}

static Vector<uint16_t> _meshopt_grid_indices() {
	Vector<uint16_t> indices;
	for (int y = 0; y < MESHOPT_GRID - 1; y++) {
		for (int x = 0; x < MESHOPT_GRID - 1; x++) {
			const uint16_t a = y * MESHOPT_GRID + x;
			const uint16_t b = a + 1;
			const uint16_t c = a + MESHOPT_GRID;
			const uint16_t d = c + 1;
			for (uint16_t i : { a, c, b, b, c, d }) {
				indices.push_back(i);
			}
		}
	}
	return indices;
}

// Builds a one-mesh glTF whose positions and indices are meshopt streams. The positions optionally use the
// EXPONENTIAL filter. The returned JSON is complete, with its data embedded as base64.
static PackedByteArray _meshopt_document(const String &p_extension, bool p_filter, bool p_corrupt) {
	const Vector<float> positions = _meshopt_grid_positions();
	const Vector<uint16_t> indices = _meshopt_grid_indices();
	const size_t vertex_count = positions.size() / 3;

	Vector<uint8_t> position_source;
	position_source.resize(positions.size() * 4);
	if (p_filter) {
		// Exponential filter: 8-bit exponent (-16) and 24-bit signed mantissa per 32-bit word.
		uint32_t *words = reinterpret_cast<uint32_t *>(position_source.ptrw());
		for (int i = 0; i < positions.size(); i++) {
			const int32_t mantissa = int32_t(Math::round(positions[i] * 65536.0f));
			words[i] = (uint32_t(int32_t(-16)) << 24) | (uint32_t(mantissa) & 0xffffff);
		}
	} else {
		memcpy(position_source.ptrw(), positions.ptr(), position_source.size());
	}

	Vector<uint8_t> packed_positions;
	packed_positions.resize(meshopt_encodeVertexBufferBound(vertex_count, 12));
	packed_positions.resize(meshopt_encodeVertexBuffer(packed_positions.ptrw(), packed_positions.size(), position_source.ptr(), vertex_count, 12));
	Vector<uint8_t> packed_indices;
	packed_indices.resize(meshopt_encodeIndexBufferBound(indices.size(), vertex_count));
	packed_indices.resize(meshopt_encodeIndexBuffer(packed_indices.ptrw(), packed_indices.size(), indices.ptr(), indices.size()));

	Vector<uint8_t> data = packed_positions;
	while (data.size() % 4) {
		data.push_back(0);
	}
	const int index_offset = data.size();
	data.append_array(packed_indices);
	if (p_corrupt) {
		for (int i = 0; i < 8 && i < packed_positions.size(); i++) {
			data.write[i] = 0xff;
		}
	}

	Dictionary position_extension;
	position_extension["buffer"] = 0;
	position_extension["byteOffset"] = 0;
	position_extension["byteLength"] = packed_positions.size();
	position_extension["byteStride"] = 12;
	position_extension["count"] = int(vertex_count);
	position_extension["mode"] = "ATTRIBUTES";
	if (p_filter) {
		position_extension["filter"] = "EXPONENTIAL";
	}
	Dictionary index_extension;
	index_extension["buffer"] = 0;
	index_extension["byteOffset"] = index_offset;
	index_extension["byteLength"] = packed_indices.size();
	index_extension["byteStride"] = 2;
	index_extension["count"] = indices.size();
	index_extension["mode"] = "TRIANGLES";

	Dictionary position_view;
	position_view["buffer"] = 1;
	position_view["byteOffset"] = 0;
	position_view["byteLength"] = int(vertex_count) * 12;
	position_view["byteStride"] = 12;
	Dictionary position_view_extensions;
	position_view_extensions[p_extension] = position_extension;
	position_view["extensions"] = position_view_extensions;
	Dictionary index_view;
	index_view["buffer"] = 1;
	index_view["byteOffset"] = int(vertex_count) * 12;
	index_view["byteLength"] = indices.size() * 2;
	Dictionary index_view_extensions;
	index_view_extensions[p_extension] = index_extension;
	index_view["extensions"] = index_view_extensions;

	Dictionary data_buffer;
	data_buffer["byteLength"] = data.size();
	data_buffer["uri"] = "data:application/octet-stream;base64," + CryptoCore::b64_encode_str(data.ptr(), data.size());
	Dictionary fallback_extension;
	fallback_extension["fallback"] = true;
	Dictionary fallback_extensions;
	fallback_extensions[p_extension] = fallback_extension;
	Dictionary fallback_buffer;
	fallback_buffer["byteLength"] = int(vertex_count) * 12 + indices.size() * 2;
	fallback_buffer["extensions"] = fallback_extensions;

	Dictionary position_accessor;
	position_accessor["bufferView"] = 0;
	position_accessor["componentType"] = 5126;
	position_accessor["count"] = int(vertex_count);
	position_accessor["type"] = "VEC3";
	Dictionary index_accessor;
	index_accessor["bufferView"] = 1;
	index_accessor["componentType"] = 5123;
	index_accessor["count"] = indices.size();
	index_accessor["type"] = "SCALAR";

	Dictionary attributes;
	attributes["POSITION"] = 0;
	Dictionary primitive;
	primitive["attributes"] = attributes;
	primitive["indices"] = 1;
	Dictionary mesh;
	mesh["primitives"] = Array({ primitive });
	Dictionary node;
	node["mesh"] = 0;
	Dictionary scene;
	scene["nodes"] = Array({ 0 });
	Dictionary asset;
	asset["version"] = "2.0";

	Dictionary document;
	document["asset"] = asset;
	document["scene"] = 0;
	document["scenes"] = Array({ scene });
	document["nodes"] = Array({ node });
	document["meshes"] = Array({ mesh });
	document["buffers"] = Array({ data_buffer, fallback_buffer });
	document["bufferViews"] = Array({ position_view, index_view });
	document["accessors"] = Array({ position_accessor, index_accessor });
	document["extensionsUsed"] = Array({ p_extension });
	document["extensionsRequired"] = Array({ p_extension });
	return JSON::stringify(document).to_utf8_buffer();
}

static Error _meshopt_import(const PackedByteArray &p_bytes, Ref<GLTFState> &r_state) {
	r_state.instantiate();
	Ref<GLTFDocument> document;
	document.instantiate();
	return document->append_from_buffer(p_bytes, "", r_state);
}

TEST_CASE("[GLTF] KHR_meshopt_compression and EXT_meshopt_compression decode vertices and triangles") {
	const Vector<float> expected_positions = _meshopt_grid_positions();
	const Vector<uint16_t> expected_indices = _meshopt_grid_indices();
	for (const String extension : { "KHR_meshopt_compression", "EXT_meshopt_compression" }) {
		Ref<GLTFState> state;
		REQUIRE_MESSAGE(_meshopt_import(_meshopt_document(extension, false, false), state) == OK, vformat("%s imports.", extension));
		REQUIRE(state->get_meshes().size() == 1);
		Ref<ImporterMesh> mesh = state->get_meshes()[0]->get_mesh();
		REQUIRE(mesh.is_valid());
		REQUIRE(mesh->get_surface_count() == 1);
		const Array arrays = mesh->get_surface_arrays(0);
		const PackedVector3Array vertices = arrays[Mesh::ARRAY_VERTEX];
		REQUIRE(vertices.size() == MESHOPT_GRID * MESHOPT_GRID);
		for (int i = 0; i < vertices.size(); i++) {
			CHECK(vertices[i] == Vector3(expected_positions[i * 3], expected_positions[i * 3 + 1], expected_positions[i * 3 + 2]));
		}
		const PackedInt32Array decoded_indices = arrays[Mesh::ARRAY_INDEX];
		REQUIRE(decoded_indices.size() == expected_indices.size());
		// The importer may reverse the winding order of each triangle, so compare the set of vertices per triangle.
		for (int i = 0; i < decoded_indices.size(); i += 3) {
			Vector<int> got = { decoded_indices[i], decoded_indices[i + 1], decoded_indices[i + 2] };
			Vector<int> want = { expected_indices[i], expected_indices[i + 1], expected_indices[i + 2] };
			got.sort();
			want.sort();
			CHECK(got == want);
		}
	}
}

TEST_CASE("[GLTF] meshopt exponential filter is applied to decoded vertices") {
	const Vector<float> expected_positions = _meshopt_grid_positions();
	Ref<GLTFState> state;
	REQUIRE(_meshopt_import(_meshopt_document("KHR_meshopt_compression", true, false), state) == OK);
	const PackedVector3Array vertices = state->get_meshes()[0]->get_mesh()->get_surface_arrays(0)[Mesh::ARRAY_VERTEX];
	REQUIRE(vertices.size() == MESHOPT_GRID * MESHOPT_GRID);
	for (int i = 0; i < vertices.size(); i++) {
		CHECK(vertices[i].distance_to(Vector3(expected_positions[i * 3], expected_positions[i * 3 + 1], expected_positions[i * 3 + 2])) < 1.0f / 65536.0f);
	}
}

TEST_CASE("[GLTF] corrupt meshopt data fails the import") {
	Ref<GLTFState> state;
	ERR_PRINT_OFF
	CHECK(_meshopt_import(_meshopt_document("KHR_meshopt_compression", false, true), state) != OK);
	ERR_PRINT_ON
}

} // namespace TestGltf

#endif // TOOLS_ENABLED && MODULE_MESHOPTIMIZER_ENABLED
