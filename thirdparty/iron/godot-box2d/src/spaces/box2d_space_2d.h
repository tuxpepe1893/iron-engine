#pragma once

#include "../../../box2d/src/pre_solve_context.h"
#include "../bodies/box2d_area_2d.h"
#include "../bodies/box2d_body_2d.h"
#include "../box2d_globals.h"
#include "box2d_physics_direct_space_state_2d.h"

#include <map>
#include <mutex>
#include <tuple>

#include <godot_cpp/classes/worker_thread_pool.hpp>
#include <godot_cpp/templates/hash_set.hpp>
#include <godot_cpp/templates/local_vector.hpp>
#include <godot_cpp/variant/packed_vector2_array.hpp>
#include <godot_cpp/variant/rid.hpp>

using namespace godot;

class Box2DDirectSpaceState2D;

class Box2DSpace2D {
	bool managed_serial = false;
	uint64_t last_step_thread_id = 0;

public:
	bool set_execution_mode(int32_t p_mode);
	int32_t get_execution_mode() const { return managed_serial ? 1 : 0; }
	uint64_t get_last_step_thread_id() const { return last_step_thread_id; }
	Box2DSpace2D();
	~Box2DSpace2D();

	void step(float p_step);
	bool rebuild_hull_contact(b2ShapeId p_a, b2ShapeId p_b, b2Manifold &p_manifold, const b2PreSolveContext &p_context);
	bool get_presolve_enabled() const { return presolve_enabled; }
	bool filter_one_way_contact(b2ShapeId p_a, b2ShapeId p_b, bool p_filtered, float p_depth);

	bool is_locked() const { return locked; }

	int get_max_tasks() const { return max_tasks; }

	void sync_state();

	RID get_rid() const { return rid; }

	void set_rid(const RID &p_rid) { rid = p_rid; }

	Box2DDirectSpaceState2D *get_direct_state();

	b2WorldId get_world_id() const { return world_id; }

	float get_last_step() const { return last_step; }
	int get_substeps() const { return substeps; }
	void set_substeps(int p_substeps) { substeps = p_substeps; }
	Vector3 get_contact_tuning() const { return Vector3(world_def.contactHertz, world_def.contactDampingRatio, to_godot(world_def.contactSpeed)); }
	Vector2 get_joint_tuning() const { return Vector2(world_def.jointHertz, world_def.jointDampingRatio); }
	bool set_standard_param(PhysicsServer2D::SpaceParameter p_param, float p_value);
	float get_standard_param(PhysicsServer2D::SpaceParameter p_param) const;
	void set_contact_tuning(const Vector3 &p_tuning) {
		world_def.contactHertz = p_tuning.x;
		world_def.contactDampingRatio = p_tuning.y;
		world_def.contactSpeed = to_box2d(p_tuning.z);
		b2World_SetContactTuning(world_id, world_def.contactHertz, world_def.contactDampingRatio, world_def.contactSpeed);
	}
	void set_joint_tuning(const Vector2 &p_tuning) {
		world_def.jointHertz = p_tuning.x;
		world_def.jointDampingRatio = p_tuning.y;
		b2World_SetJointTuning(world_id, p_tuning.x, p_tuning.y);
	}

	struct ContactHitEvent {
		RID body_a, body_b;
		uint64_t generation_a, generation_b;
		Vector2 point, normal;
		float approach_speed;
		int material_a = 0, material_b = 0;
	};
	const LocalVector<ContactHitEvent> &get_contact_hit_events() const { return contact_hit_events; }

	struct BodyMotionEvent {
		RID body;
		Transform2D transform;
		bool fell_asleep;
	};
	const LocalVector<BodyMotionEvent> &get_body_motion_events() const { return body_motion_events; }

	int get_debug_contact_count() { return debug_contact_count; }

	PackedVector2Array &get_debug_contacts() { return debug_contacts; }

	void set_max_debug_contacts(int p_count) {
		debug_contacts.resize(p_count);
		debug_contact_count = MIN(debug_contact_count, p_count);
	}

	void add_debug_contact(Vector2 p_contact) {
		if (debug_contact_count < debug_contacts.size()) {
			debug_contacts[debug_contact_count++] = p_contact;
		}
	}

	void set_default_area(Box2DArea2D *p_area) { default_area = p_area; }
	Box2DArea2D *get_default_area() const { return default_area; }

	void set_default_gravity(Vector2 p_gravity);
	Vector2 get_default_gravity() { return default_gravity; }

	void default_area_linear_damp_changed() { linear_damp_changed = true; }
	void default_area_angular_damp_changed() { angular_damp_changed = true; }

	void add_active_area(Box2DArea2D *p_area) {
		areas_to_step.ordered_insert(p_area);
	}
	void remove_active_area(Box2DArea2D *p_area) {
		areas_to_step.erase(p_area);
	}

	void add_constant_force_body(Box2DBody2D *p_body) {
		constant_force_list.push_back(p_body);
	}
	void remove_constant_force_body(Box2DBody2D *p_body) {
		constant_force_list.erase(p_body);
	}

	void add_force_integration_body(Box2DBody2D *p_body) {
		force_integration_list.push_back(p_body);
	}
	void remove_force_integration_body(Box2DBody2D *p_body) {
		force_integration_list.erase(p_body);
	}

	void add_body_with_overrides(Box2DBody2D *p_body) {
		bodies_with_overrides.insert(p_body);
	}
	void add_body(Box2DBody2D *p_body) { bodies.insert(p_body); }
	void remove_body(Box2DBody2D *p_body) {
		bodies.erase(p_body);
		bodies_with_overrides.erase(p_body);
	}

private:
	using HullContactKey = std::tuple<uint64_t, uint64_t, float, float, float, float, float, float, float, float>;
	struct HullContact {
		b2ShapeId a = b2_nullShapeId;
		b2ShapeId b = b2_nullShapeId;
		b2Manifold manifold = {};
	};
	std::map<HullContactKey, HullContact> hull_contacts;
	std::mutex hull_contacts_mutex;
	bool presolve_enabled = true;
	// A one-way decision lasts for the complete overlap, including sleeping bodies.
	std::map<std::pair<uint64_t, uint64_t>, bool> one_way_contacts;
	std::mutex one_way_contacts_mutex;
	void prune_one_way_contacts();
	LocalVector<BodyMotionEvent> body_motion_events;
	LocalVector<ContactHitEvent> contact_hit_events;
	b2WorldDef world_def = b2DefaultWorldDef();
	LocalVector<Box2DBody2D *> constant_force_list;
	LocalVector<Box2DBody2D *> force_integration_list;
	LocalVector<Box2DArea2D *> areas_to_step;
	HashSet<Box2DBody2D *> bodies_with_overrides;
	HashSet<Box2DBody2D *> bodies;

	Box2DArea2D *default_area = nullptr;
	Box2DDirectSpaceState2D *direct_state = nullptr;

	b2WorldId world_id = b2_nullWorldId;
	RID rid;
	float last_step = -1.0;
	b2ContactEvents contact_events;
	PackedVector2Array debug_contacts;
	int debug_contact_count = 0;
	int max_tasks = -1;
	int substeps = 4;
	float contact_recycle_radius = 1.0f;
	float contact_max_separation = 1.5f;
	float contact_default_bias = 0.8f;
	float constraint_default_bias = 0.2f;
	Vector2 default_gravity = Vector2();

	bool linear_damp_changed = false;
	bool angular_damp_changed = false;

	bool locked = false;
};
