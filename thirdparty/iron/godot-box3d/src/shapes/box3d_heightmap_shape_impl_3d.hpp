#pragma once

#include "box3d_shape_impl_3d.hpp"

#include <godot_cpp/variant/packed_float32_array.hpp>

#include <box3d/types.h>

// One centered indexed mesh serves shared untransformed fixtures and contact queries.
// Attachments with a local transform bake their own vertex positions.
class Box3DHeightMapShapeImpl3D final : public Box3DShapeImpl3D {
public:
	~Box3DHeightMapShapeImpl3D() override;

	ShapeType get_type() const override { return PhysicsServer3D::SHAPE_HEIGHTMAP; }

	Variant get_data() const override;

	void set_data(const Variant& p_data) override;

	AABB get_aabb() const override { return aabb; }

	const b3MeshData *get_mesh() const { return mesh; }
	int64_t material_face_count() const {
		return width > 1 && depth > 1 ? int64_t(width - 1) * (depth - 1) * 2 : 0;
	}
	b3MeshData *build_mesh(const Transform3D &p_transform, const uint8_t *p_slots = nullptr) const;

private:
	void _rebuild();

	PackedFloat32Array heights;
	int width = 0;
	int depth = 0;
	b3MeshData *mesh = nullptr;
	AABB aabb;
};
