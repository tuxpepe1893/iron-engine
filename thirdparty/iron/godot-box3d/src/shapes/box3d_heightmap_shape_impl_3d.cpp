#include "box3d_heightmap_shape_impl_3d.hpp"

#include <box3d/collision.h>

#include <limits>

Box3DHeightMapShapeImpl3D::~Box3DHeightMapShapeImpl3D() {
	if (height_field != nullptr) {
		b3DestroyHeightField(height_field);
		height_field = nullptr;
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
	if (height_field != nullptr) {
		b3DestroyHeightField(height_field);
		height_field = nullptr;
	}

	if (width < 2 || depth < 2 || heights.size() != width * depth) {
		return;
	}

	float min_height = heights[0];
	float max_height = heights[0];
	for (int i = 0; i < heights.size(); i++) {
		const float h = heights[i];
		if (h < min_height) {
			min_height = h;
		}
		if (h > max_height) {
			max_height = h;
		}
	}

	if (min_height == max_height) {
		// Box3D requires a non-degenerate quantization range.
		max_height = min_height + 0.001f;
	}

	b3HeightFieldDef def = {};
	def.heights = heights.ptrw();
	def.materialIndices = nullptr;
	def.scale = b3Vec3{1.0f, 1.0f, 1.0f};
	def.countX = width;
	def.countZ = depth;
	def.globalMinimumHeight = min_height;
	def.globalMaximumHeight = max_height;
	def.clockwiseWinding = false;

	height_field = b3CreateHeightField(&def);

	const float half_x = (float)(width - 1) * 0.5f;
	const float half_z = (float)(depth - 1) * 0.5f;
	aabb = AABB(
		Vector3(-half_x, min_height, -half_z),
		Vector3((float)(width - 1), max_height - min_height, (float)(depth - 1))
	);
}

PackedVector3Array Box3DHeightMapShapeImpl3D::get_faces() const {
	PackedVector3Array faces;
	if (width < 2 || depth < 2 || heights.size() != int64_t(width) * depth) {
		return faces;
	}
	const real_t offset_x = (width - 1) * 0.5;
	const real_t offset_z = (depth - 1) * 0.5;
	for (int z = 0; z < depth - 1; z++) {
		for (int x = 0; x < width - 1; x++) {
			Vector3 corners[4] = {
				Vector3(x - offset_x, heights[z * width + x], z - offset_z),
				Vector3(x + 1 - offset_x, heights[z * width + x + 1], z - offset_z),
				Vector3(x - offset_x, heights[(z + 1) * width + x], z + 1 - offset_z),
				Vector3(x + 1 - offset_x, heights[(z + 1) * width + x + 1], z + 1 - offset_z),
			};
			const int triangles[6] = { 0, 1, 2, 1, 3, 2 };
			for (int t = 0; t < 6; t += 3) {
				if (!corners[triangles[t]].is_finite() || !corners[triangles[t + 1]].is_finite() || !corners[triangles[t + 2]].is_finite()) {
					continue;
				}
				for (int v = 0; v < 3; v++) {
					faces.push_back(corners[triangles[t + v]]);
				}
			}
		}
	}
	return faces;
}
