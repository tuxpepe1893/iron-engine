#pragma once

#include <godot_cpp/variant/transform3d.hpp>
#include <godot_cpp/variant/packed_byte_array.hpp>
#include <vector>

#include <box3d/types.h>

typedef struct b3MeshData b3MeshData;

class Box3DShapeImpl3D;
class Box3DShapedObjectImpl3D;

// Bridges one body/area attachment (an index inside the owning object's LocalVector) to
// one live b3ShapeId. Engine calls use indices; public instance handles additionally
// verify the owning RID and an attachment generation that survives index changes.
//
// Box3D bakes local geometry (sphere center, capsule endpoints, hull vertices/scale) at
// shape-creation time; there is no generic transform setter. So whenever the local
// transform changes, the shape must be destroyed and its geometry rebuilt & recreated
// (or, for sphere/capsule/hull, updated in place via the matching b3Shape_Set* call).
class Box3DShapeInstance3D {
public:
	Box3DShapeInstance3D() = default;

	Box3DShapeInstance3D(Box3DShapeImpl3D* p_shape, const Transform3D& p_transform) :
			shape(p_shape), transform(p_transform) {}

	Box3DShapeImpl3D* get_shape() const { return shape; }

	void set_shape(Box3DShapeImpl3D* p_shape) { shape = p_shape; }

	const Transform3D& get_transform() const { return transform; }

	void set_transform(const Transform3D& p_transform) { transform = p_transform; }

	struct EventFlags {
		bool contacts = true;
		bool hits = false;
		bool sensors = true;
		bool overridden = false;
	};
	EventFlags get_events(bool p_default_hits) const {
		return events.overridden ? events : EventFlags{ true, p_default_hits, true, false };
	}
	void set_events(EventFlags p_events) { events = p_events; }

	float get_density() const { return density; }
	void set_density(float p_density) { density = p_density; }

	bool is_disabled() const { return disabled; }

	void set_disabled(bool p_disabled) { disabled = p_disabled; }

	b3ShapeId get_shape_id() const { return shape_id; }

	void set_shape_id(b3ShapeId p_id) { shape_id = p_id; }

	bool has_shape_id() const { return B3_IS_NON_NULL(shape_id); }

	void set_generation(uint64_t p_generation) { generation = p_generation; }
	uint64_t get_generation() const { return generation; }

	uint32_t get_index() const { return index; }

	void set_index(uint32_t p_index) { index = p_index; }

	// Set when a trimesh instance needs its local transform baked into its own mesh copy.
	b3MeshData* get_owned_mesh() const { return owned_mesh; }

	void set_owned_mesh(b3MeshData* p_mesh) { owned_mesh = p_mesh; }

	const b3Filter* get_filter_override() const { return has_filter_override ? &filter_override : nullptr; }
	void set_filter_override(const b3Filter* p_filter) {
		has_filter_override = p_filter != nullptr;
		if (p_filter) { filter_override = *p_filter; }
	}

	const b3SurfaceMaterial* get_surface_override() const { return has_override ? &surface_override : nullptr; }
	void set_surface_override(const b3SurfaceMaterial* p_material) {
		has_override = p_material != nullptr;
		if (p_material) {
			surface_override = *p_material;
		}
	}

	const PackedByteArray &get_slots() const { return slots; }
	int slot_count() const { return 1 + int(extra_materials.size()); }
	void set_slots(const PackedByteArray &p_slots) {
		slots = p_slots;
		int highest = 0;
		for (int64_t i = 0; i < slots.size(); ++i) { highest = MAX(highest, int(slots[i])); }
		extra_materials.resize(highest);
	}
	const b3SurfaceMaterial *slot_override(int p_slot) const {
		if (!p_slot) { return get_surface_override(); }
		const auto &entry = extra_materials[p_slot - 1];
		return entry.overridden ? &entry.material : nullptr;
	}
	void set_slot_override(int p_slot, const b3SurfaceMaterial *p_surface) {
		if (!p_slot) { set_surface_override(p_surface); return; }
		auto &entry = extra_materials[p_slot - 1];
		entry.overridden = p_surface != nullptr;
		if (p_surface) { entry.material = *p_surface; }
	}

private:
	struct ExtraMaterial {
		b3SurfaceMaterial material{};
		bool overridden = false;
	};
	PackedByteArray slots;
	std::vector<ExtraMaterial> extra_materials;
	EventFlags events;
	b3Filter filter_override = {};
	bool has_filter_override = false;
	b3SurfaceMaterial surface_override = {};
	bool has_override = false;
	Box3DShapeImpl3D* shape = nullptr;
	Transform3D transform;
	b3ShapeId shape_id = b3_nullShapeId;
	b3MeshData* owned_mesh = nullptr;
	uint64_t generation = 0;
	uint32_t index = 0;
	float density = 1.0f;
	bool disabled = false;
};
