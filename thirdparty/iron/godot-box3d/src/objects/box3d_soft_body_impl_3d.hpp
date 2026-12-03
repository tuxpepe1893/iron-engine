#pragma once

#include "../shapes/box3d_sphere_shape_impl_3d.hpp"
#include "box3d_body_impl_3d.hpp"

#include <godot_cpp/classes/physics_server3d_rendering_server_handler.hpp>
#include <godot_cpp/templates/hash_set.hpp>
#include <godot_cpp/variant/packed_int32_array.hpp>
#include <godot_cpp/variant/packed_vector3_array.hpp>

// A deformable triangle mesh backed by Box3D particles and distance constraints.
// Particles share the rigid-body world, including contacts, areas and gravity.
class Box3DSoftBodyImpl3D {
public:
	~Box3DSoftBodyImpl3D();
	RID rid;
	uint64_t instance_id = 0;
	void set_instance_id(uint64_t p_id);
	void set_ray_pickable(bool p_enable);
	Box3DSpace3D *space = nullptr;
	uint32_t layer = 1, mask = 1;
	bool ray_pickable = true;
	int precision = 5;
	real_t shrinking = 0;
	void set_shrinking(real_t p_value) {
		shrinking = p_value;
		rebuild_joints();
	}
	real_t mass = 1, stiffness = 0.5, pressure = 0, damping = 0.01, drag = 0;
	HashSet<RID> exceptions;
	Transform3D transform;
	void set_mesh(RID p_mesh);
	void set_space(Box3DSpace3D *p_space);
	void configure();
	void set_transform(const Transform3D &p_transform);
	void move_point(int p_index, const Vector3 &p_position);
	Vector3 point_position(int p_index) const;
	void pin_point(int p_index, bool p_pin);
	bool is_pinned(int p_index) const;
	void unpin_all();
	void update_rendering(PhysicsServer3DRenderingServerHandler *p_handler) const;
	AABB bounds() const;
	void pre_step();

private:
	struct Edge {
		int a, b;
		real_t length;
	};
	Box3DSphereShapeImpl3D particle_shape;
	LocalVector<Box3DBodyImpl3D *> particles;
	LocalVector<b3JointId> joints;
	LocalVector<b3JointId> filter_joints;
	LocalVector<Edge> edges;
	PackedVector3Array vertices;
	PackedInt32Array indices;
	PackedInt32Array visual_to_particle;
	HashSet<int> pins;
	void clear();
	void rebuild_joints();
	void rebuild_exceptions();
	int particle_index(int p_visual) const;
};
