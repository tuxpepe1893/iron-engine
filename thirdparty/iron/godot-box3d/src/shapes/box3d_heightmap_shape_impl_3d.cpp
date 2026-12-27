#include "box3d_heightmap_shape_impl_3d.hpp"

#include <box3d/collision.h>

#include "../misc/type_conversions.hpp"
#include <godot_cpp/templates/local_vector.hpp>

Box3DHeightMapShapeImpl3D::~Box3DHeightMapShapeImpl3D() {
	if (mesh != nullptr) {
		b3DestroyMesh(mesh);
		mesh = nullptr;
	}
}

Variant Box3DHeightMapShapeImpl3D::get_data() const {
	Dictionary data;
	data["width"] = width;
	data["depth"] = depth;
	data["heights"] = heights;
	return data;
}

void Box3DHeightMapShapeImpl3D::set_data(const Variant& p_data) {
	ERR_FAIL_COND(p_data.get_type() != Variant::DICTIONARY);

	const Dictionary data = p_data;

	const Variant maybe_heights = data.get("heights", Variant());
	ERR_FAIL_COND(maybe_heights.get_type() != Variant::PACKED_FLOAT32_ARRAY && maybe_heights.get_type() != Variant::PACKED_FLOAT64_ARRAY);

	const Variant maybe_width = data.get("width", Variant());
	ERR_FAIL_COND(maybe_width.get_type() != Variant::INT);

	const Variant maybe_depth = data.get("depth", Variant());
	ERR_FAIL_COND(maybe_depth.get_type() != Variant::INT);

	if (maybe_heights.get_type() == Variant::PACKED_FLOAT64_ARRAY) {
		const PackedFloat64Array heights64 = maybe_heights;
		heights.resize(heights64.size());
		for (int i = 0; i < heights64.size(); i++) {
			heights.set(i, (float)heights64[i]);
		}
	} else {
		heights = maybe_heights;
	}

	width = maybe_width;
	depth = maybe_depth;

	_rebuild();
}

void Box3DHeightMapShapeImpl3D::_rebuild() {
	if (mesh) { b3DestroyMesh(mesh); }
	mesh = build_mesh(Transform3D());
	aabb = mesh ? b3_to_godot(mesh->bounds) : AABB();
}

b3MeshData *Box3DHeightMapShapeImpl3D::build_mesh(const Transform3D &p_transform, const uint8_t *p_slots) const {
	if (width < 2 || depth < 2 || heights.size() != int64_t(width) * depth ||
			int64_t(width - 1) * (depth - 1) > INT32_MAX / 12) {
		return nullptr;
	}
	const real_t offset_x = (width - 1) * 0.5;
	const real_t offset_z = (depth - 1) * 0.5;
	LocalVector<b3Vec3> vertices;
	vertices.resize(heights.size());
	for (int z = 0; z < depth; ++z) {
		for (int x = 0; x < width; ++x) {
			const int i = z * width + x;
			// Missing samples have no incident faces. Never pass NaNs to the native builder.
			vertices[i] = Math::is_finite(heights[i]) ?
					godot_to_b3(p_transform.xform(Vector3(x - offset_x, heights[i], z - offset_z))) : b3Vec3_zero;
		}
	}

	LocalVector<int32_t> indices;
	indices.reserve(12 * (width - 1) * (depth - 1));
	LocalVector<uint8_t> materials;
	int face = 0;
	auto emit = [&](int a, int b, int c) {
		// Keep slots stable when a height sample becomes a hole.
		const int source = face++;
		if (!Math::is_finite(heights[a]) || !Math::is_finite(heights[b]) || !Math::is_finite(heights[c])) { return; }
		if (p_slots) {
			materials.push_back(p_slots[source]);
			materials.push_back(p_slots[source]);
		}
		// Front triangles have index2 > index3, matching the ray filter for
		// concave polygons. The reverse winding shares the same three vertices.
		indices.push_back(a);
		indices.push_back(b);
		indices.push_back(c);
		indices.push_back(a);
		indices.push_back(c);
		indices.push_back(b);
	};
	for (int z = 0; z < depth - 1; ++z) {
		for (int x = 0; x < width - 1; ++x) {
			const int i = z * width + x;
			emit(i, i + width, i + 1);
			emit(i + width, i + width + 1, i + 1);
		}
	}
	if (indices.is_empty()) { return nullptr; }

	b3MeshDef def{};
	def.materialIndices = p_slots ? materials.ptr() : nullptr;
	def.vertices = vertices.ptr();
	def.vertexCount = vertices.size();
	def.indices = indices.ptr();
	def.triangleCount = indices.size() / 3;
	return b3CreateMesh(&def, nullptr, 0);
}
