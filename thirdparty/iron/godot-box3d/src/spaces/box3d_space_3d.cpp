#include "box3d_space_3d.hpp"
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/classes/project_settings.hpp>

#include "../joints/box3d_joint_impl_3d.hpp"
#include "../misc/box3d_globals.hpp"
#include "../misc/box3d_shape_contacts.hpp"
#include "../misc/box3d_shape_proxy.hpp"
#include "../misc/type_conversions.hpp"
#include "../objects/box3d_area_impl_3d.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../objects/box3d_physics_direct_body_state_3d.hpp"
#include "../objects/box3d_shaped_object_impl_3d.hpp"
#include "../servers/box3d_physics_server_3d.hpp"
#include "../shapes/box3d_shape_impl_3d.hpp"
#include "box3d_physics_direct_space_state_3d.hpp"

#include <box3d/box3d.h>
#include <box3d/constants.h>

#include <cmath>

namespace {
// Native contacts use either mask. Sensors are directional, so also check the
// sensor's own mask before Box3D compares current and previous overlaps. A
// visitor whose mask still admits the area must not suppress an exit event.
bool area_accepts_shape(b3ShapeId p_sensor, b3ShapeId p_visitor) {
	const auto sensor = b3Shape_GetFilter(p_sensor);
	const auto visitor = b3Shape_GetFilter(p_visitor);
	if (sensor.groupIndex != 0 && sensor.groupIndex == visitor.groupIndex) {
		return sensor.groupIndex > 0;
	}
	return (sensor.maskBits & visitor.categoryBits) != 0;
}

bool filter_sensor_pair(b3ShapeId a, b3ShapeId b, void *) {
	// Sensor queries pass the observing shape first. Continuous casts can reverse the pair.
	if (b3Shape_IsSensor(a)) { return area_accepts_shape(a, b); }
	return !b3Shape_IsSensor(b) || area_accepts_shape(b, a);
}
} // namespace

Box3DSpace3D::Box3DSpace3D() {
	b3WorldDef def = b3DefaultWorldDef();
	contact_tuning = Vector3(def.contactHertz, def.contactDampingRatio, def.contactSpeed);
	// With no task callbacks set, any count above 1 engages Box3D's internal scheduler.
	def.workerCount = box3d_worker_count();
	world_id = b3CreateWorld(&def);
	b3World_SetCustomFilterCallback(world_id, filter_sensor_pair, nullptr);
	const float sleep_linear = (float)ProjectSettings::get_singleton()->get_setting("physics/3d/sleep_threshold_linear", 0.1);
	const float sleep_angular = (float)ProjectSettings::get_singleton()->get_setting("physics/3d/sleep_threshold_angular", Math::deg_to_rad(8.0));
	if (!b3World_SetSleepThresholds(world_id, (float)sleep_linear, sleep_angular)) { ERR_PRINT("Invalid physics/3d sleep thresholds; using native defaults."); }
	const float penetration = (float)ProjectSettings::get_singleton()->get_setting("physics/3d/solver/contact_max_allowed_penetration", 0.01);
	if (!b3World_SetAllowedPenetration(world_id, penetration)) { ERR_PRINT("Invalid physics/3d allowed penetration; using native default."); }
	const float sleep_delay = (float)ProjectSettings::get_singleton()->get_setting("physics/3d/time_before_sleep", 0.5);
	if (!b3World_SetTimeToSleep(world_id, sleep_delay)) { ERR_PRINT("Invalid physics/3d/time_before_sleep; using native default."); }
	const float recycle_radius = (float)ProjectSettings::get_singleton()->get_setting("physics/3d/solver/contact_recycle_radius", 0.01);
	contact_max_separation = (real_t)ProjectSettings::get_singleton()->get_setting("physics/3d/solver/contact_max_separation", 0.05);
	contact_default_bias = (real_t)ProjectSettings::get_singleton()->get_setting("physics/3d/solver/default_contact_bias", 0.8);
	b3World_SetContactRecycleDistance(world_id, recycle_radius);
	if (!b3World_SetContactMaximumSeparation(world_id, (float)contact_max_separation)) { ERR_PRINT("Invalid physics/3d contact maximum separation; using native default."); }
	if (!b3World_SetContactBiasScale(world_id, (float)(contact_default_bias / 0.8))) { ERR_PRINT("Invalid physics/3d contact bias; using native default."); }

	direct_state = memnew(Box3DPhysicsDirectSpaceState3D);
	direct_state->set_space(this);
}

Box3DSpace3D::~Box3DSpace3D() {
	stop_recording();
	clear_recording();
	if (direct_state != nullptr) {
		memdelete(direct_state);
		direct_state = nullptr;
	}
	if (B3_IS_NON_NULL(world_id)) {
		b3DestroyWorld(world_id);
		world_id = b3_nullWorldId;
	}
}

bool Box3DSpace3D::start_recording() {
	if (recording_active || bool(ProjectSettings::get_singleton()->get_setting("physics/3d/run_on_separate_thread", false))) { return false; }
	// This Box3D revision cannot snapshot half-space shapes or their broad-phase proxies.
	auto has_boundary = [](const Box3DShapedObjectImpl3D *object) {
		for (int32_t i = 0; i < object->get_shape_count(); ++i) {
			if (object->has_shape_id(i) && b3Shape_GetType(object->get_shape_id(i)) == b3_halfSpaceShape) { return true; }
		}
		return false;
	};
	for (const auto *body : bodies) {
		if (has_boundary(body)) { return false; }
	}
	for (const auto *area : areas) {
		if (has_boundary(area)) { return false; }
	}
	if (default_area && has_boundary(default_area)) { return false; }

	b3Recording *capture = b3CreateRecording(0);
	b3World_StartRecording(world_id, capture);
	if (!capture || b3Recording_GetSize(capture) == 0) {
		b3DestroyRecording(capture);
		return false;
	}
	clear_recording();
	replay_material_pairs = material_pairs;
	recording = capture;
	recording_active = true;
	return true;
}

bool Box3DSpace3D::stop_recording() {
	if (!recording_active) { return false; }
	// Stopping writes the geometry registry. Only finalized clips can be played.
	b3World_StopRecording(world_id);
	recording_bytes = b3Recording_GetSize(recording);
	recording_active = false;
	return true;
}

bool Box3DSpace3D::clear_recording() {
	if (recording_active || (!player && !recording)) { return false; }
	if (player) { b3DestroyPlayer(player); }
	player = nullptr;
	b3DestroyRecording(recording);
	recording = nullptr;
	recording_bytes = 0;
	recorded_frames = 0;
	replay_material_pairs.clear();
	return true;
}

b3RecPlayer *Box3DSpace3D::get_replay_player() {
	if (player || recording_active || !recording) { return player; }
	// Replay needs a separate native world. Keep the clip for retry if no slot is available.
	if (b3GetWorldCount() >= B3_MAX_WORLDS) { return nullptr; }
	player = b3CreatePlayer(b3Recording_GetData(recording), recording_bytes, 1);
	if (!player) { return nullptr; }
	const auto replay_world = b3RecPlayer_GetWorldId(player);
	b3World_SetCustomFilterCallback(replay_world, filter_sensor_pair, nullptr);
	if (!replay_material_pairs.empty() && !configure_material_mixers(replay_world, &replay_material_pairs)) {
		b3DestroyPlayer(player);
		player = nullptr;
		return nullptr;
	}
	// The player owns a copy. Bound its additional seek cache per space.
	b3RecPlayer_SetKeyframePolicy(player, 16 * 1024 * 1024, 16);
	b3DestroyRecording(recording);
	recording = nullptr;
	return player;
}

Dictionary Box3DSpace3D::get_recording_info() {
	get_replay_player();
	const int frame = player ? b3RecPlayer_GetFrame(player) : 0;
	const int frames = player ? b3RecPlayer_GetFrameCount(player) : recorded_frames;
	Dictionary info;
	info["recording"] = recording_active;
	info["bytes"] = recording_active ? b3Recording_GetSize(recording) : recording_bytes;
	info["frame"] = frame;
	info["frames"] = frames;
	info["at_end"] = player && (frame >= frames || b3RecPlayer_IsAtEnd(player));
	info["diverged"] = player && b3RecPlayer_HasDiverged(player);
	info["diverge_frame"] = player ? b3RecPlayer_GetDivergeFrame(player) : -1;
	info["bodies"] = player ? b3RecPlayer_GetBodyCount(player) : 0;
	info["queries"] = player ? b3RecPlayer_GetFrameQueryCount(player) : 0;
	return info;
}

b3BodyId Box3DSpace3D::get_motion_lock_anchor() {
	if (B3_IS_NULL(motion_lock_anchor) || !b3Body_IsValid(motion_lock_anchor)) {
		b3BodyDef def = b3DefaultBodyDef();
		def.type = b3_staticBody;
		motion_lock_anchor = b3CreateBody(world_id, &def);
	}
	return motion_lock_anchor;
}

real_t Box3DSpace3D::get_param(PhysicsServer3D::SpaceParameter p_param) const {
	switch (p_param) {
		case PhysicsServer3D::SPACE_PARAM_CONTACT_RECYCLE_RADIUS:
			return b3World_GetContactRecycleDistance(world_id);
		case PhysicsServer3D::SPACE_PARAM_CONTACT_MAX_SEPARATION:
			return contact_max_separation;
		case PhysicsServer3D::SPACE_PARAM_CONTACT_MAX_ALLOWED_PENETRATION:
			return b3World_GetAllowedPenetration(world_id);
		case PhysicsServer3D::SPACE_PARAM_CONTACT_DEFAULT_BIAS:
			return contact_default_bias;
		case PhysicsServer3D::SPACE_PARAM_BODY_LINEAR_VELOCITY_SLEEP_THRESHOLD:
			return b3World_GetLinearSleepThreshold(world_id);
		case PhysicsServer3D::SPACE_PARAM_BODY_ANGULAR_VELOCITY_SLEEP_THRESHOLD:
			return b3World_GetAngularSleepThreshold(world_id);
		case PhysicsServer3D::SPACE_PARAM_BODY_TIME_TO_SLEEP:
			return b3World_GetTimeToSleep(world_id);
		case PhysicsServer3D::SPACE_PARAM_SOLVER_ITERATIONS:
			return substeps;
		default:
			return 0.0;
	}
}

bool Box3DSpace3D::set_param(PhysicsServer3D::SpaceParameter p_param, real_t p_value) {
	switch (p_param) {
		case PhysicsServer3D::SPACE_PARAM_CONTACT_RECYCLE_RADIUS:
			if (!std::isfinite(p_value) || p_value < 0.0) { return false; }
			b3World_SetContactRecycleDistance(world_id, (float)p_value);
			return true;
		case PhysicsServer3D::SPACE_PARAM_CONTACT_MAX_SEPARATION:
			if (!std::isfinite(p_value) || p_value < 0.0 || !b3World_SetContactMaximumSeparation(world_id, (float)p_value)) { return false; }
			contact_max_separation = p_value;
			return true;
		case PhysicsServer3D::SPACE_PARAM_CONTACT_DEFAULT_BIAS:
			if (!std::isfinite(p_value) || p_value < 0.0 || p_value > 1.0 || !b3World_SetContactBiasScale(world_id, (float)(p_value / 0.8))) { return false; }
			contact_default_bias = p_value;
			return true;
		case PhysicsServer3D::SPACE_PARAM_SOLVER_ITERATIONS: {
			const int iterations = (int)p_value;
			if (!std::isfinite(p_value) || iterations < 1 || iterations > 64 || (real_t)iterations != p_value) { return false; }
			substeps = iterations;
			return true;
		}
		default:
			// No direct Box3D equivalent for the remaining space parameters.
			return false;
	}
}

void Box3DSpace3D::set_default_area(Box3DAreaImpl3D* p_area) {
	default_area = p_area;
}

bool Box3DSpace3D::set_execution_mode(int32_t p_mode) {
	if (is_locked() || p_mode < 0 || p_mode > 1) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	if (p_mode == 1 && bool(ProjectSettings::get_singleton()->get_setting("physics/3d/run_on_separate_thread", false))) { return false; }
	managed_serial = p_mode == 1;
	return true;
}

void Box3DSpace3D::step(float p_step, int p_substeps) {
	last_step_thread_id = OS::get_singleton()->get_thread_caller_id();
	ERR_FAIL_COND_MSG(managed_serial && last_step_thread_id != OS::get_singleton()->get_main_thread_id(), "ManagedSerial physics must step on the main thread.");
	last_step = p_step;

	if (default_area != nullptr) {
		b3World_SetGravity(world_id, godot_to_b3(default_area->compute_gravity(Vector3())));
	}

	_apply_area_overrides();

	for (Box3DBodyImpl3D* body : bodies) {
		body->pre_step();
	}

	locked = true;
	if (managed_serial) { b3World_StepSerial(world_id, p_step, p_substeps); } else { b3World_Step(world_id, p_step, p_substeps); }
	if (recording_active) { ++recorded_frames; }
	locked = false;
	debug_contact_count = 0;
	if (!debug_contacts.is_empty()) {
		LocalVector<b3ContactData> pairs;
		for (Box3DBodyImpl3D *body : bodies) {
			if (debug_contact_count == debug_contacts.size()) {
				break;
			}
			if (!body->has_body_id()) {
				continue;
			}
			const b3BodyId body_id = body->get_body_id();
			const int capacity = b3Body_GetContactCapacity(body_id);
			pairs.resize(capacity);
			const int count = b3Body_GetContactData(body_id, pairs.ptr(), capacity);
			for (int i = 0; i < count; ++i) {
				const b3ContactData &pair = pairs[i];
				// Both bodies enumerate the pair. Only A copies its points.
				const b3BodyId a = b3Shape_GetBody(pair.shapeIdA);
				if (!B3_ID_EQUALS(a, body_id)) {
					continue;
				}
				const b3Vec3 center_a = b3Body_GetWorldCenter(a);
				const b3Vec3 center_b = b3Body_GetWorldCenter(b3Shape_GetBody(pair.shapeIdB));
				for (int m = 0; m < pair.manifoldCount; ++m) {
					const b3Manifold &manifold = pair.manifolds[m];
					for (int p = 0; p < manifold.pointCount && debug_contact_count < debug_contacts.size(); ++p) {
						const b3ManifoldPoint &point = manifold.points[p];
						const Vector3 pa = b3_to_godot(b3Add(center_a, point.anchorA));
						const Vector3 pb = b3_to_godot(b3Add(center_b, point.anchorB));
						debug_contacts.set(debug_contact_count++, (pa + pb) * 0.5f);
					}
				}
			}
		}
	}

	++contact_step;
	_pull_body_events();
	_pull_sensor_events();

	// Manifold pointers are only valid until the next step, so cache contacts now.
	for (Box3DBodyImpl3D* body : bodies) {
		body->refresh_contacts();
	}

	contact_hit_events.clear();
	const b3ContactEvents contacts = b3World_GetContactEvents(world_id);
	_pull_contact_events(contacts);
	for (int i = 0; i < contacts.hitCount; ++i) {
		const b3ContactHitEvent &event = contacts.hitEvents[i];
		if (!b3Shape_IsValid(event.shapeIdA) || !b3Shape_IsValid(event.shapeIdB)) { continue; }
		const auto *a = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(event.shapeIdA)));
		const auto *b = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(event.shapeIdB)));
		if (!a || !b) { continue; }
		const int index_a = a->find_shape_index(event.shapeIdA), index_b = b->find_shape_index(event.shapeIdB);
		if (index_a < 0 || index_b < 0) { continue; }
		contact_hit_events.push_back({ a->get_rid(), b->get_rid(), a->get_shape_generation(index_a), b->get_shape_generation(index_b), b3_to_godot(event.point), b3_to_godot(event.normal), event.approachSpeed, event.userMaterialIdA, event.userMaterialIdB });
	}
	// Box3D invalidates its event buffer when a joint is destroyed. Snapshot reactions before callbacks can rebind a RID.
	joint_events.clear();
	const b3JointEvents events = b3World_GetJointEvents(world_id);
	for (int i = 0; i < events.count; ++i) {
		const b3JointEvent &event = events.jointEvents[i];
		if (!event.userData || !b3Joint_IsValid(event.jointId)) { continue; }
		const auto *joint = static_cast<const Box3DJointImpl3D *>(event.userData);
		if (!joint->get_rid().is_valid() || !B3_ID_EQUALS(joint->get_joint_id(), event.jointId)) { continue; }
		joint_events.push_back({ joint->get_rid(), event.jointId, b3_to_godot(b3Joint_GetConstraintForce(event.jointId)), b3_to_godot(b3Joint_GetConstraintTorque(event.jointId)) });
	}
}

// Godot walks areas highest priority first, so a REPLACE there wins; ties stay stable.
struct AreaPriorityComparator {
	bool operator()(Box3DAreaImpl3D* p_a, Box3DAreaImpl3D* p_b) const {
		if (p_a->get_priority() != p_b->get_priority()) {
			return p_a->get_priority() > p_b->get_priority();
		}
		return p_a->get_rid().get_id() > p_b->get_rid().get_id();
	}
};

Box3DSpace3D::AreaOverrides Box3DSpace3D::compute_area_overrides(Box3DBodyImpl3D* p_body) const {
	AreaOverrides result;

	LocalVector<Box3DAreaImpl3D*> overlapping;
	for (Box3DAreaImpl3D* area : areas) {
		if (area->get_gravity_mode() == PhysicsServer3D::AREA_SPACE_OVERRIDE_DISABLED &&
				area->get_linear_damp_mode() == PhysicsServer3D::AREA_SPACE_OVERRIDE_DISABLED &&
				area->get_angular_damp_mode() == PhysicsServer3D::AREA_SPACE_OVERRIDE_DISABLED) {
			continue;
		}
		if (!area->get_overlaps().has(p_body->get_rid())) { continue; }
		// Check only actual pairs, since another attachment can still pass the
		// mask test without overlapping. Removed shapes must stop contributing now.
		bool accepted = false;
		for (int i = 0; i < area->get_shape_count() && !accepted; ++i) {
			if (!area->has_shape_id(i)) { continue; }
			const auto sensor = area->get_shape_id(i);
			for (int j = 0; j < p_body->get_shape_count(); ++j) {
				if (!p_body->has_shape_id(j) || !p_body->get_shape_events(j).sensors) { continue; }
				const auto visitor = p_body->get_shape_id(j);
				const SensorPairKey key{ b3StoreShapeId(sensor), b3StoreShapeId(visitor) };
				if ((sensor_pairs.has(key) || concave_overlaps.has(key)) && area_accepts_shape(sensor, visitor)) {
					accepted = true;
					break;
				}
			}
		}
		if (accepted) { overlapping.push_back(area); }
	}
	overlapping.sort_custom<AreaPriorityComparator>();

	bool gravity_done = false;
	bool linear_done = false;
	bool angular_done = false;

	for (Box3DAreaImpl3D* area : overlapping) {
		const PhysicsServer3D::AreaSpaceOverrideMode gravity_mode = area->get_gravity_mode();
		if (!gravity_done && gravity_mode != PhysicsServer3D::AREA_SPACE_OVERRIDE_DISABLED) {
			const Vector3 gravity = area->compute_gravity(p_body->get_transform().origin);
			result.affects_gravity = true;
			switch (gravity_mode) {
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_COMBINE:
					result.gravity += gravity;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_COMBINE_REPLACE:
					result.gravity += gravity;
					result.replaces_world_gravity = true;
					gravity_done = true;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_REPLACE:
					result.gravity = gravity;
					result.replaces_world_gravity = true;
					gravity_done = true;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_REPLACE_COMBINE:
					result.gravity = gravity;
					result.replaces_world_gravity = true;
					break;
				default:
					break;
			}
		}

		const PhysicsServer3D::AreaSpaceOverrideMode linear_mode = area->get_linear_damp_mode();
		if (!linear_done && linear_mode != PhysicsServer3D::AREA_SPACE_OVERRIDE_DISABLED) {
			const real_t damp = area->get_linear_damp();
			switch (linear_mode) {
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_COMBINE:
					result.linear_damp += damp;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_COMBINE_REPLACE:
					result.linear_damp += damp;
					linear_done = true;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_REPLACE:
					result.linear_damp = damp;
					linear_done = true;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_REPLACE_COMBINE:
					result.linear_damp = damp;
					break;
				default:
					break;
			}
		}

		const PhysicsServer3D::AreaSpaceOverrideMode angular_mode = area->get_angular_damp_mode();
		if (!angular_done && angular_mode != PhysicsServer3D::AREA_SPACE_OVERRIDE_DISABLED) {
			const real_t damp = area->get_angular_damp();
			switch (angular_mode) {
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_COMBINE:
					result.angular_damp += damp;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_COMBINE_REPLACE:
					result.angular_damp += damp;
					angular_done = true;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_REPLACE:
					result.angular_damp = damp;
					angular_done = true;
					break;
				case PhysicsServer3D::AREA_SPACE_OVERRIDE_REPLACE_COMBINE:
					result.angular_damp = damp;
					break;
				default:
					break;
			}
		}
	}

	if (!linear_done && default_area != nullptr) {
		result.linear_damp += default_area->get_linear_damp();
	}
	if (!angular_done && default_area != nullptr) {
		result.angular_damp += default_area->get_angular_damp();
	}

	if (p_body->get_linear_damp_mode() == PhysicsServer3D::BODY_DAMP_MODE_REPLACE) {
		result.linear_damp = p_body->get_linear_damping();
	} else {
		result.linear_damp += p_body->get_linear_damping();
	}
	if (p_body->get_angular_damp_mode() == PhysicsServer3D::BODY_DAMP_MODE_REPLACE) {
		result.angular_damp = p_body->get_angular_damping();
	} else {
		result.angular_damp += p_body->get_angular_damping();
	}

	return result;
}

void Box3DSpace3D::_apply_area_overrides() {
	for (Box3DBodyImpl3D* body : bodies) {
		if (!body->is_simulation_enabled() || !body->has_body_id() || body->get_mode() < PhysicsServer3D::BODY_MODE_RIGID || body->is_omitting_force_integration()) {
			continue;
		}

		const AreaOverrides overrides = compute_area_overrides(body);

		b3Body_SetLinearDamping(body->get_body_id(), (float)overrides.linear_damp);
		b3Body_SetAngularDamping(body->get_body_id(), (float)overrides.angular_damp);

		if (!overrides.affects_gravity) {
			b3Body_SetGravityScale(body->get_body_id(), (float)body->get_gravity_scale());
			continue;
		}

		// Box3D has no per-body gravity vector, so contribute the area gravity as an
		// equivalent velocity delta. A force would divide by mass and damp differently.
		const float world_scale = overrides.replaces_world_gravity ? 0.0f : (float)body->get_gravity_scale();
		b3Body_SetGravityScale(body->get_body_id(), world_scale);
		const Vector3 delta = overrides.gravity * body->get_gravity_scale() * last_step;
		const b3Vec3 velocity = b3Body_GetLinearVelocity(body->get_body_id());
		b3Body_SetLinearVelocity(body->get_body_id(), b3Add(velocity, godot_to_b3(delta)));
	}
}

void Box3DSpace3D::_pull_contact_events(const b3ContactEvents &p_contacts) {
	contact_events.clear();
	auto contact_key = [](b3ContactId p_id) {
		uint32_t parts[3];
		b3StoreContactId(p_id, parts);
		// The space owns this map. Use the same space-local key as body_get_contact_manifolds.
		return (uint64_t(parts[2]) << 32) | parts[0];
	};

	// End events can reference freed bodies or shapes. A replacement can already
	// occupy the same native slot. Resolve the original identities from the begin.
	for (int i = 0; i < p_contacts.endCount; ++i) {
		const uint64_t key = contact_key(p_contacts.endEvents[i].contactId);
		if (const auto *pair = touching_pairs.getptr(key)) {
			contact_events.push_back({ *pair, contact_step, false });
			touching_pairs.erase(key);
		}
	}
	for (int i = 0; i < p_contacts.beginCount; ++i) {
		const auto &event = p_contacts.beginEvents[i];
		if (!b3Shape_IsValid(event.shapeIdA) || !b3Shape_IsValid(event.shapeIdB)) {
			continue;
		}
		const auto *a = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(event.shapeIdA)));
		const auto *b = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(event.shapeIdB)));
		if (!a || !b || a->get_space() != this || b->get_space() != this) {
			continue;
		}
		const auto generation_a = a->get_shape_generation(a->find_shape_index(event.shapeIdA));
		const auto generation_b = b->get_shape_generation(b->find_shape_index(event.shapeIdB));
		if (!generation_a || !generation_b) {
			continue;
		}
		const uint64_t key = contact_key(event.contactId);
		const ContactPair pair{ key, contact_step, a->get_rid(), b->get_rid(), generation_a, generation_b,
			a->get_instance_id(), b->get_instance_id(), b3Shape_GetSurfaceMaterial(event.shapeIdA).userMaterialId,
			b3Shape_GetSurfaceMaterial(event.shapeIdB).userMaterialId };
		touching_pairs.insert(key, pair);
		contact_events.push_back({ pair, contact_step, true });
	}
}

void Box3DSpace3D::_pull_body_events() {
	// event.userData is set to the raw C++ object pointer at body creation time (see
	// Box3DBodyImpl3D::_create_body_id / Box3DAreaImpl3D::_create_body_id), but both
	// regular bodies AND area-backing kinematic bodies generate move events (areas move
	// too). The two are sibling classes under Box3DShapedObjectImpl3D, not related to
	// each other, so a blind static_cast<Box3DBodyImpl3D*> on an area's userData produces
	// a garbage pointer and crashes. dynamic_cast safely yields nullptr for area bodies.
	const b3BodyEvents events = b3World_GetBodyEvents(world_id);
	body_motion_events.clear();
	for (int i = 0; i < events.moveCount; i++) {
		const b3BodyMoveEvent& event = events.moveEvents[i];
		auto* body = dynamic_cast<Box3DBodyImpl3D*>(static_cast<Box3DShapedObjectImpl3D*>(event.userData));
		if (body == nullptr) {
			continue;
		}
		body_motion_events.push_back({ body->get_rid(), b3_to_godot(event.transform), event.fellAsleep });
		if (body->get_state_sync_callback().is_valid()) {
			body->set_needs_state_sync(true);
		}
	}
}

Array Box3DSpace3D::get_sensor_visitors(const Box3DAreaImpl3D *p_area, b3ShapeId p_sensor, int p_limit) const {
	Array hits;
	auto append = [&](b3ShapeId p_visitor) {
		// Sensor data describes the last completed step. A visitor may have been
		// destroyed or its shape index may have changed since then.
		if (!b3Shape_IsValid(p_visitor)) {
			return;
		}
		auto *other = static_cast<Box3DShapedObjectImpl3D *>(b3Body_GetUserData(b3Shape_GetBody(p_visitor)));
		if (!other || other == p_area || other->get_space() != this || !area_accepts_shape(p_sensor, p_visitor)) {
			return;
		}
		auto *area = dynamic_cast<Box3DAreaImpl3D *>(other);
		const int index = other->find_shape_index(p_visitor);
		if (index < 0 || (area && !area->is_monitorable())) {
			return;
		}
		Dictionary hit;
		hit["rid"] = other->get_rid();
		hit["collider_id"] = other->get_instance_id();
		hit["is_area"] = area != nullptr;
		hit["shape"] = index;
		hit["generation"] = other->get_shape_generation(index);
		hits.push_back(hit);
	};

	LocalVector<b3ShapeId> visitors;
	visitors.resize(b3Shape_GetSensorCapacity(p_sensor));
	const int count = b3Shape_GetSensorData(p_sensor, visitors.ptr(), visitors.size());
	for (int i = 0; i < count && hits.size() < p_limit; ++i) {
		append(visitors[i]);
	}
	// The native overlap array never includes mesh and height-map visitors.
	const uint64_t key = b3StoreShapeId(p_sensor);
	for (const auto &pair : concave_overlaps) {
		if (hits.size() >= p_limit) {
			break;
		}
		if (pair.key.sensor == key) {
			append(b3LoadShapeId(pair.key.visitor));
		}
	}
	return hits;
}

Box3DSpace3D::SensorIdentity Box3DSpace3D::_begin_overlap(Box3DAreaImpl3D *p_area, int p_local, Box3DShapedObjectImpl3D *p_other, int p_index, bool p_is_area) {
	const SensorIdentity pair{ p_area->get_rid(), p_other->get_rid(), p_area->get_shape_generation(p_local),
		p_other->get_shape_generation(p_index), p_area->get_instance_id(), p_other->get_instance_id(), contact_step, p_is_area };
	sensor_events.push_back({ pair, contact_step, true });
	return pair;
}

void Box3DSpace3D::_pull_sensor_events() {
	sensor_events.clear();
	const b3SensorEvents events = b3World_GetSensorEvents(world_id);

	for (int i = 0; i < events.beginCount; i++) {
		const b3SensorBeginTouchEvent& event = events.beginEvents[i];
		if (!b3Shape_IsValid(event.sensorShapeId) || !b3Shape_IsValid(event.visitorShapeId)) {
			continue;
		}
		const b3BodyId sensor_body_id = b3Shape_GetBody(event.sensorShapeId);
		const b3BodyId visitor_body_id = b3Shape_GetBody(event.visitorShapeId);
		auto* area = static_cast<Box3DAreaImpl3D*>(b3Body_GetUserData(sensor_body_id));
		auto* other = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(visitor_body_id));
		if (area == nullptr || other == nullptr || other == area) {
			continue;
		}
		// A removed/disabled shape or a changed mask must stop contributing.
		if (!area_accepts_shape(event.sensorShapeId, event.visitorShapeId)) {
			continue;
		}
		auto* other_area = dynamic_cast<Box3DAreaImpl3D*>(other);
		if (other_area != nullptr && !other_area->is_monitorable()) {
			continue;
		}
		const SensorPairKey key{ b3StoreShapeId(event.sensorShapeId), b3StoreShapeId(event.visitorShapeId) };
		if (sensor_pairs.has(key)) {
			continue;
		}

		SensorPair pair;
		pair.area = area->get_rid();
		pair.other = other->get_rid();
		pair.other_instance_id = other->get_instance_id();
		pair.other_is_area = other_area != nullptr;
		pair.local_shape = area->find_shape_index(event.sensorShapeId);
		pair.other_shape = other->find_shape_index(event.visitorShapeId);
		pair.identity = _begin_overlap(area, pair.local_shape, other, pair.other_shape, pair.other_is_area);
		sensor_pairs.insert(key, pair);

		// Monitor callbacks report every shape pair; Area3D derives entered/exited from them.
		area->add_overlap(pair.other);
		_queue_area_event(pair, PhysicsServer3D::AREA_BODY_ADDED);
	}

	for (int i = 0; i < events.endCount; i++) {
		const b3SensorEndTouchEvent& event = events.endEvents[i];
		const SensorPairKey key{b3StoreShapeId(event.sensorShapeId), b3StoreShapeId(event.visitorShapeId)};
		const SensorPair* pair = sensor_pairs.getptr(key);
		if (pair == nullptr) {
			continue;
		}

		Box3DAreaImpl3D* area = Box3DPhysicsServer3D::get_singleton()->get_area(pair->area);
		if (area != nullptr) {
			area->remove_overlap(pair->other);
			_queue_area_event(*pair, PhysicsServer3D::AREA_BODY_REMOVED);
		}
		sensor_exits.push_back(pair->identity);
		sensor_pairs.erase(key);
	}
	_refresh_sensor_pair_indices();
	_pull_concave_sensor_visitors();
	// Reindexing alone can produce monitor callbacks, but does not end an attachment overlap.
	for (const auto &pair : sensor_exits) {
		sensor_events.push_back({ pair, contact_step, false });
	}
	sensor_exits.clear();
}

void Box3DSpace3D::_refresh_sensor_pair_indices() {
	// Removing a shape reindexes the shapes after it without native sensor events. Godot
	// reports such a pair as removed under its old indices and added under its new ones.
	for (auto it = sensor_pairs.begin(); it != sensor_pairs.end(); ++it) {
		const b3ShapeId sensor = b3LoadShapeId(it->key.sensor);
		const b3ShapeId visitor = b3LoadShapeId(it->key.visitor);
		if (!b3Shape_IsValid(sensor) || !b3Shape_IsValid(visitor)) {
			continue;
		}
		auto* area = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(b3Shape_GetBody(sensor)));
		auto* other = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(b3Shape_GetBody(visitor)));
		if (area == nullptr || other == nullptr) {
			continue;
		}
		SensorPair& pair = it->value;
		const int32_t local_shape = area->find_shape_index(sensor);
		const int32_t other_shape = other->find_shape_index(visitor);
		if (local_shape == pair.local_shape && other_shape == pair.other_shape) {
			continue;
		}
		_queue_area_event(pair, PhysicsServer3D::AREA_BODY_REMOVED);
		pair.local_shape = local_shape;
		pair.other_shape = other_shape;
		_queue_area_event(pair, PhysicsServer3D::AREA_BODY_ADDED);
	}
}

void Box3DSpace3D::_pull_concave_sensor_visitors() {
	// Native sensor events skip mesh/height visitors, so concave overlap is rebuilt
	// here from the broad phase plus exact contact geometry. Pairs are tracked in
	// concave_overlaps so removals fire when contact is lost. Convex and half-space
	// visitors are covered by native events and are skipped below.
	HashMap<SensorPairKey, PendingAreaEvent, SensorPairKey> current;
	for (Box3DAreaImpl3D* area : areas) {
		for (int local = 0; local < area->get_shape_count(); local++) {
			if (!area->has_shape_id(local)) {
				continue;
			}
			const b3ShapeId sensor_id = area->get_shape_id(local);
			const Transform3D transform = area->get_transform() * area->get_shape_transform(local);
			Box3DShapeProxy3D proxy(area->get_shape(local), transform);
			if (!proxy.is_supported()) {
				continue;
			}
			struct Context {
				Box3DAreaImpl3D* area;
				int local;
				b3ShapeId sensor;
				const b3ShapeProxy& proxy;
				HashMap<SensorPairKey, PendingAreaEvent, SensorPairKey>& current;
				Box3DSpace3D* self;
			} context{ area, local, sensor_id, proxy.get_proxy(), current, this };
			auto visit = [](b3ShapeId id, void* data) -> bool {
				auto& ctx = *static_cast<Context*>(data);
				const auto type = b3Shape_GetType(id);
				if (type != b3_meshShape && type != b3_heightShape) {
					return true;
				}
				auto* body = dynamic_cast<Box3DBodyImpl3D*>(static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(b3Shape_GetBody(id))));
				if (body == nullptr || !area_accepts_shape(ctx.sensor, id)) {
					return true;
				}
				const int other = body->find_shape_index(id);
				if (other < 0 || !body->get_shape_events(other).sensors) {
					return true;
				}
				LocalVector<Box3DShapeContact> contacts;
				box3d_shape_contacts(ctx.proxy, body->get_shape(other), body->get_transform() * body->get_shape_transform(other), contacts, 1);
				if (contacts.is_empty()) {
					return true;
				}
				const SensorPairKey key{ b3StoreShapeId(ctx.sensor), b3StoreShapeId(id) };
				const PendingAreaEvent* known = ctx.self->concave_overlaps.getptr(key);
				if (known == nullptr) {
					ctx.area->add_overlap(body->get_rid());
					PendingAreaEvent event;
					event.identity = ctx.self->_begin_overlap(ctx.area, ctx.local, body, other, false);
					event.area_rid = ctx.area->get_rid();
					event.other_is_area = false;
					event.other_shape = other;
					event.local_shape = ctx.local;
					event.other_rid = body->get_rid();
					event.other_instance_id = body->get_instance_id();
					ctx.self->pending_area_events.push_back(event);
					ctx.current.insert(key, event);
				} else {
					PendingAreaEvent refreshed = *known;
					if (refreshed.local_shape != ctx.local || refreshed.other_shape != other) {
						PendingAreaEvent removed = refreshed;
						removed.status = PhysicsServer3D::AREA_BODY_REMOVED;
						ctx.self->pending_area_events.push_back(removed);
						refreshed.local_shape = ctx.local;
						refreshed.other_shape = other;
						ctx.self->pending_area_events.push_back(refreshed);
					}
					ctx.current.insert(key, refreshed);
				}
				return true;
			};
			const AABB bounds = transform.xform(area->get_shape(local)->get_aabb()).grow(CMP_EPSILON);
			// Query all categories; exact layer/group semantics are checked in visit.
			b3World_OverlapAABB(world_id, godot_to_b3(bounds), godot_to_b3_query_filter(UINT64_MAX), visit, &context);
			// The tree filters out category zero. A positive shared group still
			// admits those shapes, so retain that rare exception explicitly.
			const auto sensor_filter = area->get_shape_filter(local);
			if (sensor_filter.groupIndex > 0) {
				for (Box3DBodyImpl3D* body : bodies) {
					if (!body->is_simulation_enabled()) {
						continue;
					}
					for (int other = 0; other < body->get_shape_count(); other++) {
						const auto visitor_filter = body->get_shape_filter(other);
						if (visitor_filter.categoryBits != 0 || visitor_filter.groupIndex != sensor_filter.groupIndex) { continue; }
						if (body->has_shape_id(other) && bounds.intersects((body->get_transform() * body->get_shape_transform(other)).xform(body->get_shape(other)->get_aabb()))) {
							visit(body->get_shape_id(other), &context);
						}
					}
				}
			}
		}
	}
	for (auto it = concave_overlaps.begin(); it != concave_overlaps.end(); ++it) {
		if (!current.has(it->key)) {
			const PendingAreaEvent& gone = it->value;
			sensor_exits.push_back(gone.identity);
			Box3DAreaImpl3D* area = Box3DPhysicsServer3D::get_singleton()->get_area(gone.area_rid);
			if (area != nullptr) {
				area->remove_overlap(gone.other_rid);
				PendingAreaEvent removed = gone;
				removed.status = PhysicsServer3D::AREA_BODY_REMOVED;
				pending_area_events.push_back(removed);
			}
		}
	}
	concave_overlaps.clear();
	for (auto it = current.begin(); it != current.end(); ++it) {
		concave_overlaps.insert(it->key, it->value);
	}
}

void Box3DSpace3D::_forget_object(Box3DShapedObjectImpl3D* p_object) {
	const RID rid = p_object->get_rid();
	for (Box3DAreaImpl3D* area : areas) {
		area->forget_overlap(rid);
	}
	// Those pairs can no longer end natively, so report each one as removed now.
	LocalVector<SensorPairKey> stale;
	for (auto it = sensor_pairs.begin(); it != sensor_pairs.end(); ++it) {
		if (it->value.area == rid || it->value.other == rid) {
			sensor_exits.push_back(it->value.identity);
			_queue_area_event(it->value, PhysicsServer3D::AREA_BODY_REMOVED);
			stale.push_back(it->key);
		}
	}
	for (const SensorPairKey& key : stale) {
		sensor_pairs.erase(key);
	}
	stale.clear();
	for (auto it = concave_overlaps.begin(); it != concave_overlaps.end(); ++it) {
		if (it->value.area_rid == rid || it->value.other_rid == rid) {
			sensor_exits.push_back(it->value.identity);
			PendingAreaEvent removed = it->value;
			removed.status = PhysicsServer3D::AREA_BODY_REMOVED;
			pending_area_events.push_back(removed);
			stale.push_back(it->key);
		}
	}
	for (const SensorPairKey& key : stale) {
		concave_overlaps.erase(key);
	}
}

void Box3DSpace3D::unregister_body(Box3DBodyImpl3D* p_body) {
	_forget_object(p_body);
	bodies.erase(p_body);
}

void Box3DSpace3D::unregister_area(Box3DAreaImpl3D* p_area) {
	_forget_object(p_area);
	p_area->clear_overlaps();
	areas.erase(p_area);
}

void Box3DSpace3D::_queue_area_event(const SensorPair& p_pair, PhysicsServer3D::AreaBodyStatus p_status) {
	// Callbacks are resolved at flush time: the area may be freed between the step
	// and the flush, and flush_queries re-resolves it safely by RID.
	PendingAreaEvent event;
	event.area_rid = p_pair.area;
	event.other_is_area = p_pair.other_is_area;
	event.other_shape = p_pair.other_shape;
	event.local_shape = p_pair.local_shape;
	event.status = p_status;
	event.other_rid = p_pair.other;
	event.other_instance_id = p_pair.other_instance_id;
	pending_area_events.push_back(event);
}

// Mirrors GodotBody3D::call_queries: force integration then state sync, back to back, so a
// node that applies forces from its state-sync callback has them picked up by the next step.
void Box3DSpace3D::_call_body_queries() {
	LocalVector<RID> body_rids;
	body_rids.reserve(bodies.size());
	for (Box3DBodyImpl3D* body : bodies) {
		if (body->get_force_integration_callback().is_valid() || body->get_state_sync_callback().is_valid()) {
			body_rids.push_back(body->get_rid());
		}
	}

	// Callbacks may detach or free bodies, so re-resolve each RID instead of holding a
	// pointer across the call.
	for (const RID& body_rid : body_rids) {
		Box3DBodyImpl3D* body = Box3DPhysicsServer3D::get_singleton()->get_body(body_rid);
		if (body == nullptr || body->get_space() != this || !body->is_simulation_enabled()) {
			continue;
		}

		const Callable integration_callback = body->get_force_integration_callback();
		if (integration_callback.is_valid()) {
			const Variant userdata = body->get_force_integration_userdata();
			Array arguments;
			if (userdata.get_type() == Variant::NIL) {
				arguments.resize(1);
				arguments[0] = body->get_direct_state_or_null();
			} else {
				arguments.resize(2);
				arguments[0] = body->get_direct_state_or_null();
				arguments[1] = userdata;
			}
			integration_callback.callv(arguments);
		}

		body = Box3DPhysicsServer3D::get_singleton()->get_body(body_rid);
		if (body == nullptr || body->get_space() != this || !body->is_simulation_enabled()) {
			continue;
		}
		// Godot syncs every awake body, not just ones Box3D reported as moved: nodes like
		// VehicleBody3D drive themselves from this callback and would never start moving.
		if (body->is_sleeping() && !body->needs_state_sync()) {
			continue;
		}
		const Callable sync_callback = body->get_state_sync_callback();
		if (sync_callback.is_valid()) {
			Array arguments;
			arguments.resize(1);
			arguments[0] = body->get_direct_state_or_null();
			body->set_needs_state_sync(false);
			sync_callback.callv(arguments);
		}
	}
}

void Box3DSpace3D::flush_queries() {
	flushing_queries = true;

	_call_body_queries();

	// Callbacks may append removal events or free their receiving area. Never keep a
	// container reference or an object pointer across a callback.
	LocalVector<PendingAreaEvent> events;
	events = std::move(pending_area_events);
	for (const PendingAreaEvent& event : events) {
		auto* area = Box3DPhysicsServer3D::get_singleton()->get_area(event.area_rid);
		if (area == nullptr) {
			continue;
		}
		const Callable callback = event.other_is_area ? area->get_area_monitor_callback() : area->get_body_monitor_callback();
		if (!callback.is_valid()) {
			continue;
		}
		Array arguments;
		arguments.resize(5);
		arguments[0] = event.status;
		arguments[1] = event.other_rid;
		arguments[2] = event.other_instance_id;
		arguments[3] = event.other_shape;
		arguments[4] = event.local_shape;
		callback.callv(arguments);
	}

	flushing_queries = false;
}

void Box3DSpace3D::set_contact_tuning(const Vector3 &p_value) {
	contact_tuning = p_value;
	b3World_SetContactTuning(world_id, p_value.x, p_value.y, p_value.z);
}
