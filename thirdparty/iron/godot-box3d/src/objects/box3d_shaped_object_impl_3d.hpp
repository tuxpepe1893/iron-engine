#pragma once

#include "box3d_object_impl_3d.hpp"

#include "../shapes/box3d_shape_instance_3d.hpp"

#include <godot_cpp/templates/local_vector.hpp>
#include <godot_cpp/variant/transform3d.hpp>

#include <box3d/id.h>

class Box3DShapeImpl3D;

// Base for anything backed by one b3BodyId with a list of shape attachments: bodies and
// areas (areas are backed by a kinematic body whose shapes are all sensors, see
// Box3DAreaImpl3D). Owns the b3BodyId lifecycle relative to shape (re)creation: Box3D
// requires a valid world before a body can be created, so the b3BodyId only exists while
// this object has a space (see set_space()).
class Box3DShapedObjectImpl3D : public Box3DObjectImpl3D {
public:
	~Box3DShapedObjectImpl3D() override;

	b3BodyId get_body_id() const { return body_id; }

	bool has_body_id() const { return B3_IS_NON_NULL(body_id); }

	Transform3D get_transform() const;

	void set_transform(const Transform3D& p_transform);
	void set_collision_filter(uint64_t p_layer, uint64_t p_mask, int32_t p_group);
	b3Filter get_shape_filter(int32_t p_index) const;
	bool has_shape_filter_override(int32_t p_index) const { return shapes[p_index].get_filter_override() != nullptr; }
	void set_shape_filter(int32_t p_index, const b3Filter *p_filter);
	int32_t get_collision_group() const { return collision_group; }
	Basis get_shape_basis() const { return shape_basis; }

	void set_collision_layer(uint64_t p_layer) override;
	void set_collision_mask(uint64_t p_mask) override;

	Box3DShapeInstance3D::EventFlags get_shape_events(int32_t p_index) const { return shapes[p_index].get_events(hit_events_enabled); }
	void set_shape_events(int32_t p_index, Box3DShapeInstance3D::EventFlags p_events);
	void set_hit_events_enabled(bool p_enabled);
	bool get_hit_events_enabled() const { return hit_events_enabled; }
	void add_shape(Box3DShapeImpl3D* p_shape, const Transform3D& p_transform, bool p_disabled);

	void remove_shape(const Box3DShapeImpl3D* p_shape);

	void remove_shape(int32_t p_index);

	void set_shape(int32_t p_index, Box3DShapeImpl3D* p_shape);

	void clear_shapes();

	uint64_t get_shape_generation(int p_index) const {
		return p_index >= 0 && p_index < int(shapes.size()) ? shapes[p_index].get_generation() : 0;
	}
	int find_shape_generation(uint64_t p_generation) const {
		if (p_generation == 0) { return -1; }
		for (int i = 0; i < int(shapes.size()); ++i) {
			if (shapes[i].get_generation() == p_generation) { return i; }
		}
		return -1;
	}

	// Shared Shape3D resources own geometry buffers that Box3D fixtures may reference. Drop
	// those fixtures before the data changes, then recreate every matching attachment.
	void shape_data_will_change(const Box3DShapeImpl3D* p_shape);

	void shape_data_changed(const Box3DShapeImpl3D* p_shape);

	int32_t get_shape_count() const { return (int32_t)shapes.size(); }

	Box3DShapeImpl3D* get_shape(int32_t p_index) const;

	Transform3D get_shape_transform(int32_t p_index) const;

	b3ShapeId get_shape_id(int32_t p_index) const;

	float get_shape_density(int32_t p_index) const;
	void set_shape_density(int32_t p_index, float p_density);

	bool set_mesh_slots(int32_t p_index, const PackedByteArray &p_slots);
	const PackedByteArray &get_mesh_slots(int32_t p_index) const { return shapes[p_index].get_slots(); }
	int slot_count(int32_t p_index) const { return shapes[p_index].slot_count(); }
	b3SurfaceMaterial get_shape_surface(int32_t p_index, bool &r_overridden, int p_slot = 0) const;
	void set_shape_surface(int32_t p_index, const b3SurfaceMaterial* p_material, int p_slot = 0);

	int32_t find_shape_index(b3ShapeId p_shape_id) const;

	bool has_shape_id(int32_t p_index) const;

	void set_shape_transform(int32_t p_index, const Transform3D& p_transform);

	bool is_shape_disabled(int32_t p_index) const;

	void set_shape_disabled(int32_t p_index, bool p_disabled);

	void set_space(Box3DSpace3D* p_space) override;

	// Rebuilds every live b3ShapeId for the current body (used after (re)attaching to a
	// space, and after body type transitions that need shapes recreated).
	void rebuild_shapes();
	void invalidate_shape(const Box3DShapeImpl3D* p_shape);

protected:
	int32_t collision_group = 0;
	// Creates the underlying b3BodyId in the given world using the cached construction
	// state (transform, velocities, ...). Subclasses fill in body-type-specific fields.
	virtual b3BodyId _create_body_id(b3WorldId p_world_id) = 0;

	// Areas back themselves with a kinematic body whose every shape is a Box3D sensor
	// shape (see Box3DAreaImpl3D); regular bodies return false.
	virtual bool _is_sensor_body() const { return false; }

	// Invoked after any change to the live b3 shape set. Box3D recomputes mass data from
	// shape density on every such change, so bodies use this to re-apply their explicit
	// Godot mass/inertia/center-of-mass on top of the shape-derived values.
	virtual void _shapes_changed() {}

	// Bodies override these with their BODY_PARAM_FRICTION/BOUNCE values; areas keep the
	// Box3D defaults since sensors never generate a collision response.
	virtual float _get_shape_friction() const { return 0.6f; }

	virtual float _get_shape_restitution() const { return 0.0f; }

	void _refresh_inherited_surfaces();
	void _destroy_body_id();

	b3BodyId body_id = b3_nullBodyId;

private:
	Basis shape_basis;
	void _create_shape_instance(Box3DShapeInstance3D& p_instance);

	void _destroy_shape_instance(Box3DShapeInstance3D& p_instance);

	LocalVector<Box3DShapeInstance3D> shapes;
	uint64_t next_shape_generation = 1;
	bool hit_events_enabled = false;

	// Cached so the transform is available even while detached from a space (no body_id).
	Transform3D cached_transform;
};
