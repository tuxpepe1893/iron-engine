#pragma once

#include "../../../box2d/src/pre_solve_context.h"
#include "../../../box2d/src/engine_material.h"
#include "../bodies/box2d_area_2d.h"
#include "../bodies/box2d_body_2d.h"
#include "../box2d_globals.h"
#include "box2d_physics_direct_space_state_2d.h"

#include <map>
#include <mutex>
#include <set>
#include <tuple>

#include <godot_cpp/classes/worker_thread_pool.hpp>
#include <godot_cpp/templates/hash_map.hpp>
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

	using MaterialPair = std::pair<uint64_t, uint64_t>;
	static MaterialPair pair_key(uint64_t a, uint64_t b) { return a < b ? MaterialPair(a, b) : MaterialPair(b, a); }
	// The server only mutates the table outside a step. Workers use const lookup.
	std::map<MaterialPair, Vector2> material_pairs;

	b2ShapeId create_boundary(b2BodyId p_body, const b2ShapeDef &p_def, b2Plane p_plane);
	bool start_recording();
	bool stop_recording();
	bool clear_recording();
	bool replay_seek(int64_t p_frame);
	bool replay_step();
	bool replay_restart();
	Dictionary get_recording_info();
	Dictionary get_replay_query(int64_t p_index);
	Dictionary get_replay_query_hit(int64_t p_index, int64_t p_hit);
	Variant get_replay_body_transform(int64_t p_index);

	void step(float p_step);
	Array predict_trajectory(b2BodyId p_target, int p_steps, float p_delta, b2Vec2 p_impulse,
			b2Vec2 p_offset, bool p_stop, b2MaterialPairFcn *p_lookup);
	bool rebuild_hull_contact(b2ShapeId p_a, b2ShapeId p_b, b2Manifold &p_manifold, const b2PreSolveContext &p_context);
	bool get_presolve_enabled() const { return presolve_enabled; }
	bool filter_one_way_contact(b2ShapeId p_a, b2ShapeId p_b, bool p_filtered, float p_depth);

	bool is_locked() const { return locked; }

	int get_max_tasks() const { return b2World_GetWorkerCount(world_id); }

	void sync_state();

	RID get_rid() const { return rid; }

	void set_rid(const RID &p_rid) { rid = p_rid; }

	Box2DDirectSpaceState2D *get_direct_state();

	b2BodyId get_world_anchor();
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

	// Store identities only. Never retain native handles or owner pointers after a step.
	struct SensorIdentity {
		RID area, visitor;
		uint64_t sensor_generation = 0, visitor_generation = 0;
		uint64_t area_instance_id = 0, visitor_instance_id = 0;
		uint64_t begin_step = 0;
		bool visitor_is_area = false;
	};
	struct SensorEvent {
		SensorIdentity pair;
		uint64_t step;
		bool began;
	};
	const LocalVector<SensorEvent> &get_sensor_events() const { return sensor_events; }

	void mark_monitorability_changed() { monitorability_changed = true; }

	struct ContactPair {
		uint64_t contact_id, begin_step;
		RID body_a, body_b;
		uint64_t generation_a, generation_b;
		uint64_t instance_id_a, instance_id_b;
		uint64_t material_a, material_b;
	};
	struct ContactEvent {
		ContactPair pair;
		uint64_t step;
		bool began;
	};
	const LocalVector<ContactEvent> &get_contact_events() const { return contact_events; }
	const HashMap<uint64_t, ContactPair> &get_touching_pairs() const { return touching_pairs; }

	// World identity is implicit in the space. The generation distinguishes
	// successive contacts reusing the same native slot.
	static uint64_t contact_key(b2ContactId p_id) {
		uint32_t parts[3];
		b2StoreContactId(p_id, parts);
		return (uint64_t(parts[2]) << 32) | parts[0];
	}

	struct ContactHitEvent {
		RID body_a, body_b;
		uint64_t generation_a, generation_b;
		Vector2 point, normal;
		float approach_speed;
		uint64_t material_a = 0, material_b = 0;
	};
	const LocalVector<ContactHitEvent> &get_contact_hit_events() const { return contact_hit_events; }
	struct JointEvent {
		RID joint;
		b2JointId native_id;
		Vector2 force;
		float torque;
	};
	const LocalVector<JointEvent> &get_joint_events() const { return joint_events; }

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
	struct Capture {
		b2Recording *buffer = nullptr;
		b2Replay *player = nullptr;
		bool active = false;
		int bytes = 0;
		int frames = 0;
		float penetration, linear_sleep, angular_sleep, sleep_time, max_separation, contact_bias, joint_bias;
		std::map<MaterialPair, Vector2> pairs;
	};
	Capture capture{};
	LocalVector<b2ShapeId> boundaries;
	bool can_record() const;
	void finish_capture();
	bool open_replay();

	explicit Box2DSpace2D(b2WorldId p_snapshot) : world_id(p_snapshot) {}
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
	LocalVector<JointEvent> joint_events;
	b2WorldDef world_def = b2DefaultWorldDef();
	LocalVector<Box2DBody2D *> constant_force_list;
	LocalVector<Box2DBody2D *> force_integration_list;
	LocalVector<Box2DArea2D *> areas_to_step;
	HashSet<Box2DBody2D *> bodies_with_overrides;
	HashSet<Box2DBody2D *> bodies;

	Box2DArea2D *default_area = nullptr;
	Box2DDirectSpaceState2D *direct_state = nullptr;

	b2BodyId world_anchor = b2_nullBodyId;
	b2WorldId world_id = b2_nullWorldId;
	RID rid;
	float last_step = -1.0;
	using FixtureKey = std::pair<uint64_t, uint64_t>;
	struct SensorKey {
		int64_t area;
		uint64_t sensor_generation;
		int64_t visitor;
		uint64_t visitor_generation;
		bool operator<(const SensorKey &p_other) const {
			return std::tie(area, sensor_generation, visitor, visitor_generation) <
					std::tie(p_other.area, p_other.sensor_generation, p_other.visitor, p_other.visitor_generation);
		}
	};
	struct SensorState {
		SensorIdentity identity;
		uint32_t count = 0;
	};
	std::map<FixtureKey, SensorKey> sensor_fixtures;
	std::map<SensorKey, SensorState> sensor_pairs;
	std::set<FixtureKey> area_visitors;
	bool monitorability_changed = false;
	LocalVector<SensorEvent> sensor_events;
	void pull_sensor_events(const b2SensorEvents &p_events);

	uint64_t contact_step = 0;
	HashMap<uint64_t, ContactPair> touching_pairs;
	LocalVector<ContactEvent> contact_events;
	void pull_contact_events(const b2ContactEvents &p_contacts);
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
