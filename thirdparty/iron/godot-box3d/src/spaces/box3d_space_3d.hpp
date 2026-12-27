#pragma once

#include <godot_cpp/classes/physics_server3d.hpp>
#include <godot_cpp/templates/hash_map.hpp>
#include <godot_cpp/templates/hash_set.hpp>
#include <godot_cpp/templates/local_vector.hpp>
#include <godot_cpp/variant/callable.hpp>
#include <godot_cpp/variant/rid.hpp>
#include <godot_cpp/variant/transform3d.hpp>
#include <godot_cpp/variant/packed_vector3_array.hpp>

#include <box3d/id.h>
#include <map>

using namespace godot;

struct b3Recording;
struct b3RecPlayer;
class Box3DAreaImpl3D;
class Box3DBodyImpl3D;
class Box3DPhysicsDirectSpaceState3D;
class Box3DShapedObjectImpl3D;

// Wraps one b3WorldId 1:1. Owns per-step event draining: b3World_Step's event arrays are
// transient (Box3D documents them as becoming invalid once bodies/shapes are destroyed),
// and _step()/_flush_queries() are separate engine-driven calls, so every event is
// converted into a queued descriptor immediately after b3World_Step returns rather than
// held onto across the _step/_flush_queries boundary (see step()).
class Box3DSpace3D {
	bool managed_serial = false;
	int substeps = 4;
	Vector3 contact_tuning;
	real_t contact_max_separation = 0.05;
	real_t contact_default_bias = 0.8;
	uint64_t last_step_thread_id = 0;

public:
	Array get_sensor_visitors(const Box3DAreaImpl3D *p_area, b3ShapeId p_sensor, int p_limit) const;
	bool set_execution_mode(int32_t p_mode);
	int32_t get_execution_mode() const { return managed_serial ? 1 : 0; }
	uint64_t get_last_step_thread_id() const { return last_step_thread_id; }
	int get_substeps() const { return substeps; }
	void set_substeps(int p_value) { substeps = p_value; }
	Vector3 get_contact_tuning() const { return contact_tuning; }
	void set_contact_tuning(const Vector3 &p_value);
	using MaterialPair = std::pair<uint64_t, uint64_t>;
	static MaterialPair pair_key(uint64_t a, uint64_t b) { return a < b ? MaterialPair(a, b) : MaterialPair(b, a); }
	// The main thread updates these only outside a step. Worker callbacks use const access.
	using MaterialPairs = std::map<MaterialPair, Vector2>;
	MaterialPairs material_pairs;
	static bool configure_material_mixers(b3WorldId p_world, MaterialPairs *p_pairs);

	bool start_recording();
	bool stop_recording();
	bool clear_recording();
	b3RecPlayer *get_replay_player();
	Dictionary get_recording_info();

	explicit Box3DSpace3D();

	~Box3DSpace3D();

	b3WorldId get_world_id() const { return world_id; }

	// Static body at the world origin that motion lock joints use as their fixed frame body. Created on first use.
	b3BodyId get_motion_lock_anchor();

	RID get_rid() const { return rid; }

	void set_rid(const RID& p_rid) { rid = p_rid; }

	bool is_active() const { return active; }

	void set_active(bool p_active) { active = p_active; }

	real_t get_param(PhysicsServer3D::SpaceParameter p_param) const;

	bool set_param(PhysicsServer3D::SpaceParameter p_param, real_t p_value);

	Box3DAreaImpl3D* get_default_area() const { return default_area; }

	void set_default_area(Box3DAreaImpl3D* p_area);

	Box3DPhysicsDirectSpaceState3D* get_direct_state() const { return direct_state; }

	float get_last_step() const { return last_step; }
	bool is_locked() const { return locked; }

	struct JointEvent {
		RID joint;
		b3JointId native_id;
		Vector3 force, torque;
	};
	const LocalVector<JointEvent> &get_joint_events() const { return joint_events; }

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

	struct ContactHitEvent {
		RID body_a, body_b;
		uint64_t generation_a, generation_b;
		Vector3 point, normal;
		float approach_speed;
		uint64_t material_a = 0, material_b = 0;
	};
	const LocalVector<ContactHitEvent> &get_contact_hit_events() const { return contact_hit_events; }

	struct BodyMotionEvent {
		RID body;
		Transform3D transform;
		bool fell_asleep;
	};
	const LocalVector<BodyMotionEvent> &get_body_motion_events() const { return body_motion_events; }
	void set_max_debug_contacts(int p_count) {
		debug_contacts.resize(p_count);
		debug_contact_count = MIN(debug_contact_count, p_count);
	}
	int get_debug_contact_count() const { return debug_contact_count; }
	PackedVector3Array get_debug_contacts() const {
		PackedVector3Array result = debug_contacts;
		result.resize(debug_contact_count);
		return result;
	}

	bool is_flushing_queries() const { return flushing_queries; }

	void register_body(Box3DBodyImpl3D* p_body) { bodies.insert(p_body); }

	void unregister_body(Box3DBodyImpl3D* p_body);

	void register_area(Box3DAreaImpl3D* p_area) { areas.insert(p_area); }

	void unregister_area(Box3DAreaImpl3D* p_area);

	// Applies area gravity/damp overrides + constant-force accumulators, steps the world,
	// then immediately drains every Box3D event array into the pending queues below.
	void step(float p_step, int p_substeps = 4);

	// Drains the pending queues, invoking every queued callable directly (this call *is*
	// the deferred point, so callables run synchronously here rather than via
	// call_deferred).
	void flush_queries();

	struct AreaOverrides {
		// Area contribution only; world gravity is added on top unless replaces_world is set.
		Vector3 gravity;
		real_t linear_damp = 0.0;
		real_t angular_damp = 0.0;
		bool affects_gravity = false;
		bool replaces_world_gravity = false;
	};

	// Resolves the areas overlapping a body into the gravity and damping it should feel.
	AreaOverrides compute_area_overrides(Box3DBodyImpl3D* p_body) const;

private:
	bool recording_active = false;
	int32_t recording_bytes = 0;
	int32_t recorded_frames = 0;
	b3Recording *recording = nullptr;
	b3RecPlayer *player = nullptr;
	MaterialPairs replay_material_pairs;

	PackedVector3Array debug_contacts;
	int debug_contact_count = 0;
	LocalVector<BodyMotionEvent> body_motion_events;
	LocalVector<JointEvent> joint_events;
	LocalVector<ContactHitEvent> contact_hit_events;
	uint64_t contact_step = 0;
	HashMap<uint64_t, ContactPair> touching_pairs;
	LocalVector<ContactEvent> contact_events;
	void _pull_contact_events(const struct b3ContactEvents &p_contacts);
	// Removals can happen outside a step, even after monitor callbacks are flushed.
	LocalVector<SensorEvent> sensor_events;
	LocalVector<SensorIdentity> sensor_exits;
	SensorIdentity _begin_overlap(Box3DAreaImpl3D *p_area, int p_local, Box3DShapedObjectImpl3D *p_other, int p_index, bool p_is_area);

	struct PendingAreaEvent {
		SensorIdentity identity;
		RID area_rid;
		bool other_is_area = false;
		int32_t other_shape = 0;
		int32_t local_shape = 0;
		PhysicsServer3D::AreaBodyStatus status = PhysicsServer3D::AREA_BODY_ADDED;
		RID other_rid;
		uint64_t other_instance_id = 0;
	};

	// End events can name shapes that were already destroyed, so pairs are resolved from begin time.
	struct SensorPairKey {
		uint64_t sensor = 0;
		uint64_t visitor = 0;

		static uint32_t hash(const SensorPairKey& p_key) {
			return hash_fmix32(hash_murmur3_one_64(p_key.visitor, hash_murmur3_one_64(p_key.sensor)));
		}

		bool operator==(const SensorPairKey& p_other) const {
			return sensor == p_other.sensor && visitor == p_other.visitor;
		}
	};

	struct SensorPair {
		SensorIdentity identity;
		RID area;
		RID other;
		uint64_t other_instance_id = 0;
		bool other_is_area = false;
		int32_t local_shape = -1;
		int32_t other_shape = -1;
	};

	void _call_body_queries();

	void _apply_area_overrides();

	void _pull_body_events();

	void _pull_sensor_events();
	void _refresh_sensor_pair_indices();
	void _pull_concave_sensor_visitors();

	void _forget_object(Box3DShapedObjectImpl3D* p_object);

	// Concave (mesh/height) visitors are invisible to native sensor events, so the
	// supplement below tracks them with value-only shape-pair snapshots.
	HashMap<SensorPairKey, PendingAreaEvent, SensorPairKey> concave_overlaps;

	void _queue_area_event(const SensorPair& p_pair, PhysicsServer3D::AreaBodyStatus p_status);

	RID rid;
	b3WorldId world_id = b3_nullWorldId;
	Box3DPhysicsDirectSpaceState3D* direct_state = nullptr;
	Box3DAreaImpl3D* default_area = nullptr;

	b3BodyId motion_lock_anchor = b3_nullBodyId;

	HashSet<Box3DBodyImpl3D*> bodies;
	HashSet<Box3DAreaImpl3D*> areas;

	HashMap<SensorPairKey, SensorPair, SensorPairKey> sensor_pairs;
	LocalVector<PendingAreaEvent> pending_area_events;

	bool locked = false;
	float last_step = 0.0f;
	bool active = false;
	bool flushing_queries = false;
};
