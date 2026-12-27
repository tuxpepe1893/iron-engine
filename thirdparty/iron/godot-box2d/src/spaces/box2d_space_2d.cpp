#include "box2d_space_2d.h"
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/classes/project_settings.hpp>

#include "../box2d_project_settings.h"
#include "../joints/box2d_joint_2d.h"
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/variant/utility_functions.hpp>

#include <cmath>

void *enqueue_task_callback(b2TaskCallbackFcn *task, void *taskContext, void *userContext) {
	// Upstream enqueues each work unit as a single task and finishes all of
	// them after enqueueing, so one native task per unit preserves parallelism.
	static const String task_name("Box2D Task");
	WorkerThreadPool::TaskID id = WorkerThreadPool::get_singleton()->add_native_task(task, taskContext, true, task_name);
	return new WorkerThreadPool::TaskID(id);
}

void finish_task_callback(void *taskPtr, void *userContext) {
	if (taskPtr) {
		WorkerThreadPool::TaskID *id = static_cast<WorkerThreadPool::TaskID *>(taskPtr);
		WorkerThreadPool::get_singleton()->wait_for_task_completion(*id);
		delete id;
	}
}

bool box2d_godot_presolve(b2ShapeId shapeIdA, b2ShapeId shapeIdB, b2Manifold *manifold, void *context) {
	Box2DBody2D *body_a = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(shapeIdA)))->as_body();
	Box2DBody2D *body_b = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(shapeIdB)))->as_body();

	if (!body_a || !body_b) {
		return true;
	}

	auto *space = static_cast<Box2DSpace2D *>(context);
	if (space->get_presolve_enabled() && (body_a->is_collision_exception(body_b->get_rid()) ||
			body_b->is_collision_exception(body_a->get_rid()))) {
		return false;
	}

	b2PreSolveContext native_context;
	if (b2GetPreSolveContext(&native_context) && !space->rebuild_hull_contact(shapeIdA, shapeIdB, *manifold, native_context)) {
		return false;
	}
	if (!space->get_presolve_enabled()) {
		return manifold->pointCount > 0;
	}
	Vector2 normal = to_godot_normalized(manifold->normal);

	float depth = 0.0f;

	if (manifold->pointCount == 2) {
		depth = -to_godot(Math::min(manifold->points[0].separation, manifold->points[1].separation));
	} else if (manifold->pointCount == 1) {
		depth = -to_godot(manifold->points[0].separation);
	} else {
		return false;
	}

	const Box2DShapeInstance *shape_a = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shapeIdA));
	const Box2DShapeInstance *shape_b = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(shapeIdB));

	if (shape_a->has_one_way_collision() || shape_b->has_one_way_collision()) {
		// Native normals point from A to B. Each platform needs the normal
		// pointing out of itself, independently of native shape-pair ordering.
		// Simulation chooses the entry side once; motion-query penetration
		// tolerances do not apply to an already-overlapping native contact.
		const bool filtered = shape_a->should_filter_one_way_collision(Vector2(), normal, 0.0f) ||
				shape_b->should_filter_one_way_collision(Vector2(), -normal, 0.0f);
		if (static_cast<Box2DSpace2D *>(context)->filter_one_way_contact(shapeIdA, shapeIdB, filtered, depth)) {
			return false;
		}
	}

	return true;
}

float godot_friction_callback(float frictionA, uint64_t materialA, float frictionB, uint64_t materialB) {
	return Math::abs(Math::min(frictionA, frictionB));
}

float godot_restitution_callback(float restitutionA, uint64_t materialA, float restitutionB, uint64_t materialB) {
	return Math::clamp(restitutionA + restitutionB, 0.0f, 1.0f);
}

Box2DSpace2D::Box2DSpace2D() {
	substeps = Box2DProjectSettings::get_substeps();

	// Gravity is changed by the default area immediately - the value set here doesn't matter.
	default_gravity = Vector2(0.0, 9.8);

	int hardware_thread_count = OS::get_singleton()->get_processor_count();
	int max_thread_count = Box2DProjectSettings::get_max_threads();

	if (max_thread_count < 1) {
		max_tasks = hardware_thread_count;
	} else {
		max_tasks = (max_thread_count < hardware_thread_count) ? max_thread_count : hardware_thread_count;
	}

	max_tasks = Math::clamp(max_tasks, 0, 8);

	world_def.gravity = to_box2d(default_gravity);
	world_def.contactHertz = Box2DProjectSettings::get_contact_hertz();
	world_def.contactDampingRatio = Box2DProjectSettings::get_contact_damping_ratio();
	world_def.jointHertz = Box2DProjectSettings::get_joint_hertz();
	world_def.jointDampingRatio = Box2DProjectSettings::get_joint_damping_ratio();

	if (Box2DProjectSettings::get_friction_mixing_rule() == Box2DMixingRule::MIXING_RULE_GODOT) {
		world_def.frictionCallback = godot_friction_callback;
	}

	if (Box2DProjectSettings::get_restitution_mixing_rule() == Box2DMixingRule::MIXING_RULE_GODOT) {
		world_def.restitutionCallback = godot_restitution_callback;
	}

	world_def.workerCount = max_tasks;
	world_def.userTaskContext = this;
	world_def.enqueueTask = enqueue_task_callback;
	world_def.finishTask = finish_task_callback;

	world_id = b2CreateWorld(&world_def);
	const float sleep_linear = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/sleep_threshold_linear", 2.0);
	const float sleep_angular = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/sleep_threshold_angular", Math::deg_to_rad(8.0));
	if (!b2World_SetSleepThresholds(world_id, to_box2d((float)sleep_linear), sleep_angular)) { ERR_PRINT("Invalid physics/2d sleep thresholds; using native defaults."); }
	const float penetration = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/solver/contact_max_allowed_penetration", 0.3);
	if (!b2World_SetAllowedPenetration(world_id, to_box2d(penetration))) { ERR_PRINT("Invalid physics/2d allowed penetration; using native default."); }
	const float sleep_delay = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/time_before_sleep", 0.5);
	if (!b2World_SetTimeToSleep(world_id, sleep_delay)) { ERR_PRINT("Invalid physics/2d/time_before_sleep; using native default."); }
	contact_recycle_radius = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/solver/contact_recycle_radius", 1.0);
	contact_max_separation = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/solver/contact_max_separation", 1.5);
	contact_default_bias = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/solver/default_contact_bias", 0.8);
	constraint_default_bias = (float)ProjectSettings::get_singleton()->get_setting("physics/2d/solver/default_constraint_bias", 0.2);
	if (!std::isfinite(contact_recycle_radius) || contact_recycle_radius < 0) { ERR_PRINT("Invalid physics/2d contact recycle radius; using native default."); } else { b2World_SetContactRecycleDistance(world_id, to_box2d(contact_recycle_radius)); }
	if (!b2World_SetContactMaximumSeparation(world_id, to_box2d(contact_max_separation))) { ERR_PRINT("Invalid physics/2d contact maximum separation; using native default."); }
	if (!b2World_SetContactBiasScale(world_id, contact_default_bias / 0.8f)) { ERR_PRINT("Invalid physics/2d contact bias; using native default."); }
	if (!b2World_SetJointBiasScale(world_id, constraint_default_bias / 0.2f)) { ERR_PRINT("Invalid physics/2d constraint bias; using native default."); }

	presolve_enabled = Box2DProjectSettings::get_presolve_enabled();
	b2World_SetPreSolveCallback(world_id, box2d_godot_presolve, nullptr, this);
}

bool Box2DSpace2D::set_standard_param(PhysicsServer2D::SpaceParameter p_param, float p_value) {
	if (!std::isfinite(p_value)) {
		return false;
	}
	switch (p_param) {
		case PhysicsServer2D::SPACE_PARAM_CONTACT_RECYCLE_RADIUS:
			if (p_value < 0) { return false; }
			b2World_SetContactRecycleDistance(world_id, to_box2d(p_value));
			contact_recycle_radius = p_value;
			return true;
		case PhysicsServer2D::SPACE_PARAM_CONTACT_MAX_SEPARATION:
			if (p_value < 0 || !b2World_SetContactMaximumSeparation(world_id, to_box2d(p_value))) { return false; }
			contact_max_separation = p_value;
			return true;
		case PhysicsServer2D::SPACE_PARAM_CONTACT_DEFAULT_BIAS:
			if (p_value < 0 || p_value > 1 || !b2World_SetContactBiasScale(world_id, p_value / 0.8f)) { return false; }
			contact_default_bias = p_value;
			return true;
		case PhysicsServer2D::SPACE_PARAM_CONSTRAINT_DEFAULT_BIAS:
			if (p_value < 0 || p_value > 1 || !b2World_SetJointBiasScale(world_id, p_value / 0.2f)) { return false; }
			constraint_default_bias = p_value;
			return true;
		default:
			return false;
	}
}

float Box2DSpace2D::get_standard_param(PhysicsServer2D::SpaceParameter p_param) const {
	switch (p_param) {
		case PhysicsServer2D::SPACE_PARAM_CONTACT_RECYCLE_RADIUS:
			return contact_recycle_radius;
		case PhysicsServer2D::SPACE_PARAM_CONTACT_MAX_SEPARATION:
			return contact_max_separation;
		case PhysicsServer2D::SPACE_PARAM_CONTACT_DEFAULT_BIAS:
			return contact_default_bias;
		case PhysicsServer2D::SPACE_PARAM_CONSTRAINT_DEFAULT_BIAS:
			return constraint_default_bias;
		default:
			return 0.0f;
	}
}

// A shapeless static body at the origin provides the global frame for one-body joints.
// It is shared by all such joints and destroyed with the native world.
b2BodyId Box2DSpace2D::get_world_anchor() {
	if (B2_IS_NULL(world_anchor)) {
		const b2BodyDef def = b2DefaultBodyDef();
		world_anchor = b2CreateBody(world_id, &def);
	}
	return world_anchor;
}

Box2DSpace2D::~Box2DSpace2D() {
	if (capture.active) { finish_capture(); }
	clear_recording();

	if (direct_state) {
		memdelete(direct_state);
	}

	if (b2World_IsValid(world_id)) {
		b2DestroyWorld(world_id);
	}

	world_id = b2_nullWorldId;
}

namespace {
struct HullProxy {
	LocalVector<b2Vec2> vertices;
	b2ShapeProxy native = {};
	box2d_shape_pair::ProxyView view;
	bool is_plane = false;
	b2Plane plane = {};
	HullProxy(const Box2DShapeInstance *p_shape, b2ShapeId p_id, b2Transform p_transform) {
		const auto &hull = p_shape->get_convex_hull();
		if (!hull.is_empty()) {
			for (b2Vec2 point : hull) {
				vertices.push_back(b2TransformPoint(p_transform, point));
			}
			view = { vertices.ptr(), int(vertices.size()) };
		} else if (b2Shape_GetType(p_id) == b2_halfSpaceShape) {
			is_plane = true;
			plane = b2Shape_GetHalfSpace(p_id);
			plane.normal = b2RotateVector(p_transform.q, plane.normal);
			plane.offset += b2Dot(plane.normal, p_transform.p);
		} else {
			native = Box2DShapePrimitive(p_id).get_proxy();
			native = b2MakeOffsetProxy(native.points, native.count, native.radius, p_transform.p, p_transform.q);
			view = native;
		}
	}
};

bool hull_contacts(const HullProxy &a, const HullProxy &b, box2d_shape_pair::Contacts &r_contacts, float p_distance = 0) {
	if (a.is_plane && b.is_plane) {
		return false;
	}
	if (a.is_plane) {
		return box2d_shape_pair::half_space_contacts(a.plane, b.view, b2Vec2_zero, r_contacts, p_distance);
	}
	if (b.is_plane) {
		const bool hit = box2d_shape_pair::half_space_contacts(b.plane, a.view, b2Vec2_zero, r_contacts, p_distance);
		box2d_shape_pair::reverse_contacts(r_contacts);
		return hit;
	}
	return p_distance > 0 ? box2d_shape_pair::solver_contacts(a.view, b.view, p_distance, r_contacts)
						  : box2d_shape_pair::collide(a.view, b2Vec2_zero, b.view, b2Vec2_zero, r_contacts);
}
}

namespace {
// Snapshots preserve fixture slots and generations but intentionally omit host
// pointers. Rebind only the world component of an ID for this synchronous fork.
template <typename Id>
Id snapshot_id(Id p_id, b2WorldId p_world) {
	p_id.world0 = uint16_t(p_world.index1 - 1);
	return p_id;
}

struct PredictedForce {
	b2BodyId body;
	b2Vec2 force;
	float torque;
};

bool sample_contact(b2BodyId p_target, Dictionary &r_sample, LocalVector<b2ContactData> &r_contacts) {
	const int capacity = b2Body_GetContactCapacity(p_target);
	if (!capacity) { return false; }
	r_contacts.resize(capacity);
	const int count = b2Body_GetContactData(p_target, r_contacts.ptr(), capacity);
	float strongest = -1;
	for (int i = 0; i < count; ++i) {
		const auto &contact = r_contacts[i];
		const auto &manifold = contact.manifold;
		const bool target_a = B2_ID_EQUALS(p_target, b2Shape_GetBody(contact.shapeIdA));
		const auto local = target_a ? contact.shapeIdA : contact.shapeIdB;
		const auto other = target_a ? contact.shapeIdB : contact.shapeIdA;
		const auto *own_shape = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(local));
		const auto *collider = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(other));
		if (!own_shape || !collider) { continue; }
		for (int j = 0; j < manifold.pointCount; ++j) {
			const auto &point = manifold.points[j];
			// A speculative gap alone is not an impact.
			if ((point.separation > 0 && point.totalNormalImpulse <= 0) || point.totalNormalImpulse <= strongest) { continue; }
			strongest = point.totalNormalImpulse;
			r_sample["generation"] = own_shape->get_generation();
			r_sample["collider"] = collider->get_collision_object()->get_rid();
			r_sample["collider_generation"] = collider->get_generation();
			r_sample["material_id"] = b2Shape_GetUserMaterial(other);
			r_sample["normal"] = to_godot_normalized(target_a ? b2Neg(manifold.normal) : manifold.normal);
			r_sample["point"] = to_godot(b2OffsetPos(b2Body_GetWorldCenter(p_target), target_a ? point.anchorA : point.anchorB));
			r_sample["normal_impulse"] = to_godot(strongest);
		}
	}
	return strongest >= 0;
}
} // namespace

Array Box2DSpace2D::predict_trajectory(b2BodyId p_target, int p_steps, float p_delta, b2Vec2 p_impulse,
		b2Vec2 p_offset, bool p_stop, b2MaterialPairFcn *p_lookup) {
	const int bytes = b2World_GetSnapshot(world_id, nullptr, 0);
	if (bytes <= 0) { return {}; }
	LocalVector<uint8_t> image;
	image.resize(bytes);
	if (b2World_GetSnapshot(world_id, image.ptr(), bytes) != bytes) { return {}; }
	const b2WorldId copy = b2CreateWorldFromSnapshot(image.ptr(), bytes, 0);
	if (!b2World_IsValid(copy)) { return {}; }
	// Use independent caches and lifetime management. Never run the live
	// adapter's step, scene callbacks or event delivery on a prediction.
	Box2DSpace2D preview(copy);
	const b2BodyId target = snapshot_id(p_target, copy);
	if (!b2Body_IsValid(target)) { return {}; }

	// Iron tuning and callback configuration are outside the upstream snapshot.
	// Do not reapply global joint tuning: it overwrites per-joint settings.
	b2World_SetAllowedPenetration(copy, b2World_GetAllowedPenetration(world_id));
	b2World_SetSleepThresholds(copy, b2World_GetLinearSleepThreshold(world_id), b2World_GetAngularSleepThreshold(world_id));
	b2World_SetTimeToSleep(copy, b2World_GetTimeToSleep(world_id));
	b2World_SetContactMaximumSeparation(copy, b2World_GetContactMaximumSeparation(world_id));
	b2World_SetContactBiasScale(copy, b2World_GetContactBiasScale(world_id));
	b2World_SetJointBiasScale(copy, b2World_GetJointBiasScale(world_id));
	if (world_def.frictionCallback) { b2World_SetFrictionCallback(copy, world_def.frictionCallback); }
	if (world_def.restitutionCallback) { b2World_SetRestitutionCallback(copy, world_def.restitutionCallback); }
	if (!material_pairs.empty()) { b2World_SetMaterialPairCallback(copy, p_lookup, this); }
	preview.presolve_enabled = presolve_enabled;
	for (const auto &entry : one_way_contacts) {
		auto a = snapshot_id(b2LoadShapeId(entry.first.first), copy);
		auto b = snapshot_id(b2LoadShapeId(entry.first.second), copy);
		preview.filter_one_way_contact(a, b, entry.second, 0);
	}

	LocalVector<PredictedForce> forces;
	for (Box2DBody2D *body : bodies) {
		const b2BodyId original = body->get_body_id();
		const b2BodyId id = snapshot_id(original, copy);
		if (!b2Body_IsValid(id)) { return {}; }
		// Borrow immutable attachment metadata for collision exceptions, full
		// hull reconstruction, one-way platforms and returned RID identities.
		b2Body_SetUserData(id, b2Body_GetUserData(original));
		for (const b2ShapeId shape : BodyShapeRange(original)) {
			const auto fixture = snapshot_id(shape, copy);
			if (!b2Shape_IsValid(fixture)) { return {}; }
			b2Shape_SetUserData(fixture, b2Shape_GetUserData(shape));
		}
		if (!body->is_dynamic() || !body->is_simulation_enabled() || body->is_omitting_force_integration()) { continue; }
		const Vector2 force = body->get_constant_force() +
				body->area_overrides.total_gravity * body->get_gravity_scale() * body->get_mass();
		const float torque = body->get_constant_torque();
		if (!force.is_zero_approx() || !Math::is_zero_approx(torque)) {
			forces.push_back({ id, to_box2d(force), to_box2d_squared(torque) });
		}
	}
	b2World_SetPreSolveCallback(copy, box2d_godot_presolve, nullptr, &preview);
	if (b2LengthSquared(p_impulse) > 0) {
		b2Body_ApplyLinearImpulse(target, p_impulse, b2OffsetPos(b2Body_GetWorldCenter(target), p_offset), true);
	}

	Array samples;
	LocalVector<b2ContactData> contacts;
	for (int i = 1; i <= p_steps; ++i) {
		for (const auto &load : forces) {
			b2Body_ApplyForceToCenter(load.body, load.force, true);
			b2Body_ApplyTorque(load.body, load.torque, true);
		}
		preview.hull_contacts.clear();
		preview.prune_one_way_contacts();
		b2World_StepSerial(copy, p_delta, substeps);
		const b2WorldTransform pose = b2Body_GetTransform(target);
		Dictionary sample;
		sample["time"] = i * p_delta;
		sample["transform"] = Transform2D(b2Rot_GetAngle(pose.q), to_godot(b2ToVec2(pose.p)));
		sample["linear_velocity"] = to_godot(b2Body_GetLinearVelocity(target));
		sample["angular_velocity"] = b2Body_GetAngularVelocity(target);
		sample["awake"] = b2Body_IsAwake(target);
		const bool touched = sample_contact(target, sample, contacts);
		samples.push_back(sample);
		if (p_stop && touched) { break; }
	}
	return samples;
}

bool Box2DSpace2D::rebuild_hull_contact(b2ShapeId p_a, b2ShapeId p_b, b2Manifold &p_manifold, const b2PreSolveContext &p_context) {
	auto *a = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(p_a));
	auto *b = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(p_b));
	bool full_a = !a->get_convex_hull().is_empty();
	bool full_b = !b->get_convex_hull().is_empty();
	if (!full_a && !full_b) {
		return true;
	}
	if (p_context.continuous) {
		// A body already overlapping the parent hull must not be arrested by
		// an internal triangle while the discrete solver pushes it outward.
		HullProxy proxy_a(a, p_a, p_context.startTransformA), proxy_b(b, p_b, p_context.startTransformB);
		box2d_shape_pair::Contacts contacts;
		return !::hull_contacts(proxy_a, proxy_b, contacts);
	}
	b2Transform xa = p_context.transformA, xb = p_context.transformB;
	uint64_t key_a = b2StoreShapeId(full_a ? snapshot_id(a->get_shape_ids()[0], world_id) : p_a);
	uint64_t key_b = b2StoreShapeId(full_b ? snapshot_id(b->get_shape_ids()[0], world_id) : p_b);
	const bool swapped = key_b < key_a;
	if (swapped) {
		std::swap(a, b); std::swap(p_a, p_b); std::swap(xa, xb);
		std::swap(full_a, full_b); std::swap(key_a, key_b);
	}
	const HullContactKey key{ key_a, key_b, xa.p.x, xa.p.y, xa.q.c, xa.q.s, xb.p.x, xb.p.y, xb.q.c, xb.q.s };
	std::lock_guard<std::mutex> guard(hull_contacts_mutex);
	auto found = hull_contacts.find(key);
	if (found == hull_contacts.end()) {
		HullContact contact;
		HullProxy proxy_a(a, p_a, xa), proxy_b(b, p_b, xb);
		box2d_shape_pair::Contacts points;
		if (::hull_contacts(proxy_a, proxy_b, points, p_context.speculativeDistance)) {
			// Choose one actual native contact to carry the complete manifold.
			// The choice depends on geometry, never worker callback order.
			for (int i = 0; i < (full_a ? int(a->get_shape_ids().size()) : 1) && B2_IS_NULL(contact.a); ++i) {
				const b2ShapeId id_a = full_a ? snapshot_id(a->get_shape_ids()[i], world_id) : p_a;
				for (int j = 0; j < (full_b ? int(b->get_shape_ids().size()) : 1); ++j) {
					const b2ShapeId id_b = full_b ? snapshot_id(b->get_shape_ids()[j], world_id) : p_b;
					if (box2d_collide_shapes(id_a, xa, id_b, xb).point_count > 0) {
						contact.a = id_a; contact.b = id_b;
						break;
					}
				}
			}
			if (B2_IS_NON_NULL(contact.a)) {
				contact.manifold.normal = points.normal;
				contact.manifold.pointCount = points.count;
				for (int i = 0; i < points.count; ++i) {
					const b2Vec2 point_a = points.points[2 * i];
					const b2Vec2 point_b = points.points[2 * i + 1];
					auto &point = contact.manifold.points[i];
					const b2Vec2 point_pos = b2MulSV(0.5f, b2Add(point_a, point_b));
					point.anchorA = b2Sub(point_pos, xa.p);
					point.anchorB = b2Sub(point_pos, xb.p);
					point.separation = b2Dot(b2Sub(point_b, point_a), contact.manifold.normal);
					// Preserve feature identity when a tilted face changes support order.
					point.id = points.ids[i];
				}
			}
		}
		found = hull_contacts.emplace(key, contact).first;
	}
	const HullContact &contact = found->second;
	if (!B2_ID_EQUALS(contact.a, p_a) || !B2_ID_EQUALS(contact.b, p_b)) {
		return false;
	}
	p_manifold = contact.manifold;
	if (swapped) {
		p_manifold.normal = b2Neg(p_manifold.normal);
		for (int i = 0; i < p_manifold.pointCount; ++i) {
			std::swap(p_manifold.points[i].anchorA, p_manifold.points[i].anchorB);
		}
	}
	return p_manifold.pointCount > 0;
}

bool Box2DSpace2D::filter_one_way_contact(b2ShapeId p_a, b2ShapeId p_b, bool p_filtered, float p_depth) {
	uint64_t a = b2StoreShapeId(p_a);
	uint64_t b = b2StoreShapeId(p_b);
	const auto key = std::make_pair(Math::min(a, b), Math::max(a, b));
	std::lock_guard<std::mutex> guard(one_way_contacts_mutex);
	auto existing = one_way_contacts.find(key);
	if (existing != one_way_contacts.end()) {
		return existing->second;
	}
	// Speculative contacts have not entered an overlap yet.
	if (p_depth >= 0.0f) {
		one_way_contacts.emplace(key, p_filtered);
	}
	return p_filtered;
}

void Box2DSpace2D::prune_one_way_contacts() {
	// Runs before native workers start. IDs include generations so deleted or
	// replaced shapes cannot transfer a previous contact's decision.
	for (auto it = one_way_contacts.begin(); it != one_way_contacts.end();) {
		const b2ShapeId a = b2LoadShapeId(it->first.first);
		const b2ShapeId b = b2LoadShapeId(it->first.second);
		bool separated = !b2Shape_IsValid(a) || !b2Shape_IsValid(b);
		if (!separated) {
			const auto *shape_a = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(a));
			const auto *shape_b = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(b));
			separated = !shape_a->has_one_way_collision() && !shape_b->has_one_way_collision();
			if (!separated) {
				if (b2Shape_GetType(a) == b2_halfSpaceShape || b2Shape_GetType(b) == b2_halfSpaceShape) {
					HullProxy proxy_a(shape_a, a, b2Body_GetTransform(b2Shape_GetBody(a)));
					HullProxy proxy_b(shape_b, b, b2Body_GetTransform(b2Shape_GetBody(b)));
					box2d_shape_pair::Contacts contacts;
					separated = !::hull_contacts(proxy_a, proxy_b, contacts);
				} else {
					b2DistanceInput input = {};
					input.proxyA = Box2DShapePrimitive(a).get_proxy();
					input.proxyB = Box2DShapePrimitive(b).get_proxy();
					input.transform = b2InvMulWorldTransforms(b2Body_GetTransform(b2Shape_GetBody(a)), b2Body_GetTransform(b2Shape_GetBody(b)));
					input.useRadii = true;
					b2SimplexCache cache = {};
					separated = b2ComputeShapeDistance(&input, &cache, nullptr, 0).distance > 0.0f;
				}
			}
		}
		if (separated) {
			it = one_way_contacts.erase(it);
		} else {
			++it;
		}
	}
}

bool Box2DSpace2D::set_execution_mode(int32_t p_mode) {
	if (is_locked() || p_mode < 0 || p_mode > 1) { return false; }
	const auto *os = OS::get_singleton();
	if (os->get_thread_caller_id() != os->get_main_thread_id()) { return false; }
	if (p_mode == 1 && bool(ProjectSettings::get_singleton()->get_setting("physics/2d/run_on_separate_thread", false))) { return false; }
	managed_serial = p_mode == 1;
	return true;
}

void Box2DSpace2D::step(float p_step) {
	last_step_thread_id = OS::get_singleton()->get_thread_caller_id();
	ERR_FAIL_COND_MSG(managed_serial && last_step_thread_id != OS::get_singleton()->get_main_thread_id(), "ManagedSerial physics must step on the main thread.");
	locked = true;
	// Never step without the live contact callback if a newly added feature needs it.
	// Finalize here, leaving allocation of the independent player to the main thread.
	if (capture.active && !can_record()) { finish_capture(); }

	// Recompute environment for every body, including bodies that just left an
	// area and existing bodies after the world's gravity/damping changes.
	for (Box2DBody2D *body : bodies) {
		// Static and sleeping bodies do not necessarily receive a move event.
		body->invalidate_contacts();
		body->area_overrides = Box2DBody2D::AreaOverrideAccumulator();
	}
	linear_damp_changed = false;
	angular_damp_changed = false;

	for (Box2DArea2D *area : areas_to_step) {
		area->apply_overrides();
	}

	for (Box2DBody2D *body : bodies) {
		if (body->is_simulation_enabled()) { body->apply_area_overrides(true); }
	}
	bodies_with_overrides.clear();
	for (Box2DBody2D *body : constant_force_list) {
		if (body->is_simulation_enabled()) { body->apply_constant_forces(); }
	}

	hull_contacts.clear();
	prune_one_way_contacts();
	if (managed_serial) { b2World_StepSerial(world_id, p_step, substeps); } else { b2World_Step(world_id, p_step, substeps); }
	if (capture.active) { ++capture.frames; }
	debug_contact_count = 0;
	if (!debug_contacts.is_empty()) {
		// Copy native contact positions after workers finish. Collecting through
		// native debug draw avoids duplicate body-pair enumeration and is opt-in.
		b2DebugDraw draw = {};
		draw.drawContacts = true;
		draw.context = this;
		draw.DrawPointFcn = [](b2Vec2 p_point, float, b2HexColor, void *p_context) {
			static_cast<Box2DSpace2D *>(p_context)->add_debug_contact(to_godot(p_point));
		};
		b2World_Draw(world_id, &draw);
	}
	// Copy reactions while the native event buffer and joint user data are still valid.
	joint_events.clear();
	const b2JointEvents threshold_events = b2World_GetJointEvents(world_id);
	for (int i = 0; i < threshold_events.count; ++i) {
		const auto &event = threshold_events.jointEvents[i];
		const auto *joint = static_cast<const Box2DJoint2D *>(event.userData);
		if (!joint || !b2Joint_IsValid(event.jointId)) { continue; }
		joint_events.push_back(JointEvent{ joint->get_rid(), event.jointId,
				to_godot(b2Joint_GetConstraintForce(event.jointId)), to_godot_squared(b2Joint_GetConstraintTorque(event.jointId)) });
	}
	contact_hit_events.clear();
	const b2ContactEvents contacts = b2World_GetContactEvents(world_id);
	pull_contact_events(contacts);
	pull_sensor_events(b2World_GetSensorEvents(world_id));
	for (int i = 0; i < contacts.hitCount; ++i) {
		const b2ContactHitEvent &event = contacts.hitEvents[i];
		if (!b2Shape_IsValid(event.shapeIdA) || !b2Shape_IsValid(event.shapeIdB)) { continue; }
		const auto *a = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(event.shapeIdA));
		const auto *b = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(event.shapeIdB));
		if (!a || !b) { continue; }
		contact_hit_events.push_back({ a->get_collision_object()->get_rid(), b->get_collision_object()->get_rid(), a->get_generation(), b->get_generation(), to_godot(event.point), to_godot_normalized(event.normal), to_godot(event.approachSpeed), b2Shape_GetUserMaterial(event.shapeIdA), b2Shape_GetUserMaterial(event.shapeIdB) });
	}
	body_motion_events.clear();
	const b2BodyEvents events = b2World_GetBodyEvents(world_id);
	for (int i = 0; i < events.moveCount; ++i) {
		const b2BodyMoveEvent &event = events.moveEvents[i];
		auto *object = static_cast<Box2DCollisionObject2D *>(event.userData);
		if (object && object->as_body()) {
			body_motion_events.push_back({ object->get_rid(), Transform2D(b2Rot_GetAngle(event.transform.q), to_godot(event.transform.p)), event.fellAsleep });
		}
	}

	locked = false;
	last_step = p_step;
}

void Box2DSpace2D::pull_contact_events(const b2ContactEvents &p_contacts) {
	++contact_step;
	contact_events.clear();
	// Ending fixtures may already be destroyed. Never resolve their handles.
	for (int i = 0; i < p_contacts.endCount; ++i) {
		const uint64_t key = contact_key(p_contacts.endEvents[i].contactId);
		if (const auto *pair = touching_pairs.getptr(key)) {
			contact_events.push_back({ *pair, contact_step, false });
			touching_pairs.erase(key);
		}
	}
	for (int i = 0; i < p_contacts.beginCount; ++i) {
		const auto &event = p_contacts.beginEvents[i];
		if (!b2Shape_IsValid(event.shapeIdA) || !b2Shape_IsValid(event.shapeIdB)) { continue; }
		const auto *shape_a = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(event.shapeIdA));
		const auto *shape_b = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(event.shapeIdB));
		if (!shape_a || !shape_b || shape_a->is_separation_ray() || shape_b->is_separation_ray()) { continue; }
		const auto *a = shape_a->get_collision_object();
		const auto *b = shape_b->get_collision_object();
		if (!a || !b || !a->is_body() || !b->is_body() || a->get_space() != this || b->get_space() != this) { continue; }
		const uint64_t key = contact_key(event.contactId);
		const ContactPair pair{ key, contact_step, a->get_rid(), b->get_rid(),
			shape_a->get_generation(), shape_b->get_generation(),
			uint64_t(a->get_instance_id()), uint64_t(b->get_instance_id()),
			b2Shape_GetUserMaterial(event.shapeIdA), b2Shape_GetUserMaterial(event.shapeIdB) };
		touching_pairs.insert(key, pair);
		contact_events.push_back({ pair, contact_step, true });
	}
}

void Box2DSpace2D::pull_sensor_events(const b2SensorEvents &p_events) {
	sensor_events.clear();

	// Native fixtures can disappear between steps. Recover both attachment identities
	// from the entry snapshot without touching either shape in an end event.
	LocalVector<SensorKey> possible_exits;
	auto leave = [&](const FixtureKey &p_key) {
		auto fixture = sensor_fixtures.find(p_key);
		if (fixture == sensor_fixtures.end()) { return; }
		auto &pair = sensor_pairs.at(fixture->second);
		if (--pair.count == 0) {
			possible_exits.push_back(fixture->second);
		}
		sensor_fixtures.erase(fixture);
	};
	for (int i = 0; i < p_events.endCount; ++i) {
		const auto &event = p_events.endEvents[i];
		const FixtureKey key{ b2StoreShapeId(event.sensorShapeId), b2StoreShapeId(event.visitorShapeId) };
		area_visitors.erase(key);
		leave(key);
	}

	auto enter = [&](const FixtureKey &p_key, bool p_refresh) {
		const b2ShapeId sensor = b2LoadShapeId(p_key.first);
		const b2ShapeId visitor = b2LoadShapeId(p_key.second);
		if (!b2Shape_IsValid(sensor) || !b2Shape_IsValid(visitor)) { return; }
		const auto *local = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(sensor));
		const auto *other = static_cast<const Box2DShapeInstance *>(b2Shape_GetUserData(visitor));
		if (!local || !other || local->is_separation_ray() || other->is_separation_ray()) { return; }
		const auto *area = local->get_collision_object();
		const auto *object = other->get_collision_object();
		if (!area || !area->is_area() || !object || area == object || area->get_space() != this || object->get_space() != this) { return; }
		if (object->is_area()) {
			if (!p_refresh) { area_visitors.insert(p_key); }
			if (!object->as_area()->get_monitorable()) {
				leave(p_key);
				return;
			}
		}
		const SensorKey key{ area->get_rid().get_id(), local->get_generation(), object->get_rid().get_id(), other->get_generation() };
		if (!sensor_fixtures.emplace(p_key, key).second) { return; }
		auto entry = sensor_pairs.try_emplace(key);
		auto &pair = entry.first->second;
		++pair.count;
		if (entry.second) {
			pair.identity = { area->get_rid(), object->get_rid(), local->get_generation(), other->get_generation(),
				uint64_t(area->get_instance_id()), uint64_t(object->get_instance_id()), contact_step, object->is_area() };
			sensor_events.push_back({ pair.identity, contact_step, true });
		}
	};

	// A monitorable flag can change without a corresponding native overlap change.
	if (monitorability_changed) {
		for (const auto &key : area_visitors) {
			enter(key, true);
		}
		monitorability_changed = false;
	}
	for (int i = 0; i < p_events.beginCount; ++i) {
		const auto &event = p_events.beginEvents[i];
		enter({ b2StoreShapeId(event.sensorShapeId), b2StoreShapeId(event.visitorShapeId) }, false);
	}

	// Another fixture of the same compound attachment may have entered this step.
	for (const auto &key : possible_exits) {
		auto pair = sensor_pairs.find(key);
		if (pair != sensor_pairs.end() && pair->second.count == 0) {
			sensor_events.push_back({ pair->second.identity, contact_step, false });
			sensor_pairs.erase(pair);
		}
	}
}

void Box2DSpace2D::sync_state() {
	TracyZoneScoped("Box2DSpace2D::sync_state");

	for (Box2DBody2D *body : force_integration_list) {
		if (body->is_simulation_enabled()) { body->call_force_integration_callback(); }
	}

	b2BodyEvents body_events = b2World_GetBodyEvents(world_id);

	for (int i = 0; i < body_events.moveCount; ++i) {
		const b2BodyMoveEvent *event = body_events.moveEvents + i;
		if (!b2Body_IsValid(event->bodyId)) {
			continue;
		}
		Box2DCollisionObject2D *object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(event->bodyId));
		if (!object) {
			continue;
		}
		Box2DBody2D *body = object->as_body();
		if (!body) {
			continue;
		}
		if (body->is_simulation_enabled()) { body->sync_state(event->transform, event->fellAsleep); }
	}

	b2SensorEvents sensor_events = b2World_GetSensorEvents(world_id);

	for (int i = 0; i < sensor_events.beginCount; ++i) {
		const b2SensorBeginTouchEvent *begin_event = sensor_events.beginEvents + i;
		if (!b2Shape_IsValid(begin_event->sensorShapeId) || !b2Shape_IsValid(begin_event->visitorShapeId)) { continue; }

		Box2DShapeInstance *self_shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(begin_event->sensorShapeId));
		Box2DCollisionObject2D *self_object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(begin_event->sensorShapeId)));
		ERR_CONTINUE_MSG(!self_object->is_area(), "Received a sensor event from a Rigidbody. This should never happen!");

		Box2DArea2D *area = self_object->as_area();

		Box2DShapeInstance *other_shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(begin_event->visitorShapeId));

		area->add_overlap(other_shape, self_shape);
	}

	HashSet<Box2DArea2D *> areas_with_destroyed_overlaps;

	for (int i = 0; i < sensor_events.endCount; ++i) {
		const b2SensorEndTouchEvent *end_event = sensor_events.endEvents + i;

		// Sensor end events can occur when overlapping shapes are destroyed or moved.
		bool sensor_shape_exists = b2Shape_IsValid(end_event->sensorShapeId);
		bool other_shape_exists = b2Shape_IsValid(end_event->visitorShapeId);

		if (!sensor_shape_exists && !other_shape_exists) {
			continue;
		}

		if (!sensor_shape_exists && other_shape_exists) {
			// Areas update overlaps on their own when destroyed or modified.
			continue;
		}

		if (sensor_shape_exists && !other_shape_exists) {
			// Notify the Area that a shape has been destroyed
			Box2DArea2D *area = static_cast<Box2DArea2D *>(b2Body_GetUserData(b2Shape_GetBody(end_event->sensorShapeId)));
			areas_with_destroyed_overlaps.insert(area);
			continue;
		}

		Box2DShapeInstance *self_shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(end_event->sensorShapeId));
		Box2DCollisionObject2D *self_object = static_cast<Box2DCollisionObject2D *>(b2Body_GetUserData(b2Shape_GetBody(end_event->sensorShapeId)));
		ERR_CONTINUE_MSG(!self_object->is_area(), "Received a sensor event from a Rigidbody. This should never happen!");

		Box2DArea2D *area = static_cast<Box2DArea2D *>(self_object);

		Box2DShapeInstance *other_shape = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(end_event->visitorShapeId));

		area->remove_overlap(other_shape, self_shape);
	}

	for (Box2DArea2D *area : areas_with_destroyed_overlaps) {
		area->update_overlaps();
	}
}

Box2DDirectSpaceState2D *Box2DSpace2D::get_direct_state() {
	if (!direct_state) {
		direct_state = memnew(Box2DDirectSpaceState2D(this));
	}
	return direct_state;
}

void Box2DSpace2D::set_default_gravity(Vector2 p_gravity) {
	default_gravity = p_gravity;
	b2World_SetGravity(world_id, to_box2d(default_gravity));
}

// The Iron half-space extension has neither a native create opcode nor
// snapshot broad-phase entries. End the log before adding such a fixture.
b2ShapeId Box2DSpace2D::create_boundary(b2BodyId p_body, const b2ShapeDef &p_def, b2Plane p_plane) {
	if (capture.active) { finish_capture(); }
	const b2ShapeId id = b2CreateHalfSpaceShape(p_body, &p_def, p_plane);
	if (B2_IS_NON_NULL(id)) {
		for (auto &entry : boundaries) {
			if (!b2Shape_IsValid(entry)) {
				entry = id;
				return id;
			}
		}
		boundaries.push_back(id);
	}
	return id;
}

bool Box2DSpace2D::can_record() const {
	for (const b2ShapeId id : boundaries) {
		if (b2Shape_IsValid(id) && b2Shape_GetType(id) == b2_halfSpaceShape) { return false; }
	}
	for (const Box2DBody2D *body : bodies) {
		if (body->requires_presolve(presolve_enabled)) { return false; }
	}
	return true;
}

bool Box2DSpace2D::start_recording() {
	if (capture.active || !b2World_IsValid(world_id) || !can_record() ||
			bool(ProjectSettings::get_singleton()->get_setting("physics/2d/run_on_separate_thread", false))) { return false; }
	b2Recording *buffer = b2CreateRecording(0);
	if (!buffer) { return false; }

	// Box2D rejects captures with a pre-solve callback. The compatibility test
	// ensures our callback would be a no-op for the duration of each recorded step.
	b2World_SetPreSolveCallback(world_id, nullptr, nullptr, nullptr);
	b2World_StartRecording(world_id, buffer);
	if (b2Recording_GetSize(buffer) <= 0) {
		b2World_SetPreSolveCallback(world_id, box2d_godot_presolve, nullptr, this);
		b2DestroyRecording(buffer);
		return false;
	}
	clear_recording();
	capture.active = true;
	capture.buffer = buffer;
	capture.penetration = b2World_GetAllowedPenetration(world_id);
	capture.linear_sleep = b2World_GetLinearSleepThreshold(world_id);
	capture.angular_sleep = b2World_GetAngularSleepThreshold(world_id);
	capture.sleep_time = b2World_GetTimeToSleep(world_id);
	capture.max_separation = b2World_GetContactMaximumSeparation(world_id);
	capture.contact_bias = b2World_GetContactBiasScale(world_id);
	capture.joint_bias = b2World_GetJointBiasScale(world_id);
	capture.pairs = material_pairs;
	return true;
}

void Box2DSpace2D::finish_capture() {
	b2World_StopRecording(world_id);
	b2World_SetPreSolveCallback(world_id, box2d_godot_presolve, nullptr, this);
	capture.active = false;
	capture.bytes = b2Recording_GetSize(capture.buffer);
}

bool Box2DSpace2D::stop_recording() {
	if (!capture.active) { return false; }
	finish_capture();
	return true;
}

bool Box2DSpace2D::clear_recording() {
	if (capture.active || (!capture.buffer && !capture.player)) { return false; }
	if (capture.player) { b2DestroyReplay(capture.player); }
	if (capture.buffer) { b2DestroyRecording(capture.buffer); }
	capture = Capture{};
	return true;
}

bool Box2DSpace2D::open_replay() {
	if (capture.player) { return true; }
	if (capture.active || !capture.buffer || capture.bytes <= 0) { return false; }
	capture.player = b2CreateReplay(b2Recording_GetData(capture.buffer), capture.bytes, 0);
	if (!capture.player) { return false; }
	// The player owns a private copy. No native handles or byte buffers escape the space.
	b2DestroyRecording(capture.buffer);
	capture.buffer = nullptr;
	capture.frames = b2Replay_GetInfo(capture.player).frameCount;
	b2Replay_SetKeyframePolicy(capture.player, 16 * 1024 * 1024, 16);
	const b2WorldId copy = b2Replay_GetWorldId(capture.player);
	// Iron-specific settings and material mixing are outside the snapshot. Restore
	// their starting values without exposing live bodies or shape user data to replay.
	b2World_SetAllowedPenetration(copy, capture.penetration);
	b2World_SetSleepThresholds(copy, capture.linear_sleep, capture.angular_sleep);
	b2World_SetTimeToSleep(copy, capture.sleep_time);
	b2World_SetContactMaximumSeparation(copy, capture.max_separation);
	b2World_SetContactBiasScale(copy, capture.contact_bias);
	b2World_SetJointBiasScale(copy, capture.joint_bias);
	if (world_def.frictionCallback) { b2World_SetFrictionCallback(copy, world_def.frictionCallback); }
	if (world_def.restitutionCallback) { b2World_SetRestitutionCallback(copy, world_def.restitutionCallback); }
	if (!capture.pairs.empty()) {
		b2World_SetMaterialPairCallback(copy, [](uint64_t a, uint64_t b, float *friction, float *restitution, void *context) {
			const auto &pairs = static_cast<const Capture *>(context)->pairs;
			auto it = pairs.find(pair_key(a, b));
			if (it == pairs.end()) { return false; }
			*friction = it->second.x;
			*restitution = it->second.y;
			return true;
		}, &capture);
	}
	return true;
}

bool Box2DSpace2D::replay_seek(int64_t p_frame) {
	if (p_frame < 0 || !open_replay() || p_frame > capture.frames) { return false; }
	b2Replay_SeekFrame(capture.player, int(p_frame));
	return b2Replay_GetFrame(capture.player) == p_frame;
}

bool Box2DSpace2D::replay_step() {
	return open_replay() && b2Replay_GetFrame(capture.player) < capture.frames && b2Replay_StepFrame(capture.player);
}

bool Box2DSpace2D::replay_restart() {
	if (!open_replay()) { return false; }
	b2Replay_Restart(capture.player);
	return b2Replay_GetFrame(capture.player) == 0;
}

Dictionary Box2DSpace2D::get_recording_info() {
	const bool ready = open_replay();
	const int frame = ready ? b2Replay_GetFrame(capture.player) : 0;
	Dictionary info;
	info["recording"] = capture.active;
	info["bytes"] = capture.active ? b2Recording_GetSize(capture.buffer) : capture.bytes;
	info["frame"] = frame;
	info["frames"] = capture.frames;
	info["at_end"] = ready && (frame >= capture.frames || b2Replay_IsAtEnd(capture.player));
	info["diverged"] = ready && b2Replay_HasDiverged(capture.player);
	info["diverge_frame"] = ready ? b2Replay_GetDivergeFrame(capture.player) : -1;
	info["bodies"] = ready ? b2Replay_GetBodyCount(capture.player) : 0;
	info["queries"] = ready ? b2Replay_GetFrameQueryCount(capture.player) : 0;
	return info;
}

Dictionary Box2DSpace2D::get_replay_query(int64_t p_index) {
	if (p_index < 0 || !open_replay() || p_index >= b2Replay_GetFrameQueryCount(capture.player)) { return {}; }
	const b2ReplayQueryInfo query = b2Replay_GetFrameQuery(capture.player, int(p_index));
	int type;
	Rect2 bounds;
	switch (query.type) {
		case b2_replayQueryOverlapAABB:
			type = 0;
			// Box2D stores the box relative to the query origin. Compute the
			// extent locally to preserve small widths at large world coordinates.
			bounds = Rect2(to_godot(b2ToVec2(b2OffsetPos(query.origin, query.aabb.lowerBound))),
					to_godot(b2Sub(query.aabb.upperBound, query.aabb.lowerBound)));
			break;
		case b2_replayQueryOverlapShape: type = 1; break;
		case b2_replayQueryCastRay: type = 2; break;
		case b2_replayQueryCastShape: type = 3; break;
		case b2_replayQueryCollideMover: type = 4; break;
		case b2_replayQueryCastRayClosest: type = 5; break;
		case b2_replayQueryCastMover: type = 6; break;
		default: return {};
	}
	Dictionary info;
	info["type"] = type;
	info["category_bits"] = query.filter.categoryBits;
	info["mask_bits"] = query.filter.maskBits;
	info["bounds"] = bounds;
	info["origin"] = to_godot(b2ToVec2(query.origin));
	info["translation"] = to_godot(query.translation);
	info["hits"] = query.hitCount;
	return info;
}

Dictionary Box2DSpace2D::get_replay_query_hit(int64_t p_index, int64_t p_hit) {
	if (p_index < 0 || p_hit < 0 || !open_replay() || p_index >= b2Replay_GetFrameQueryCount(capture.player)) { return {}; }
	const b2ReplayQueryInfo query = b2Replay_GetFrameQuery(capture.player, int(p_index));
	if (p_hit >= query.hitCount) { return {}; }
	const b2ReplayQueryHit hit = b2Replay_GetFrameQueryHit(capture.player, int(p_index), int(p_hit));
	// Overlap and mover dispatchers reuse hit storage without writing the
	// cast fields. Never return stale values from a preceding ray or shape cast.
	const bool cast = query.type == b2_replayQueryCastRay || query.type == b2_replayQueryCastRayClosest ||
			query.type == b2_replayQueryCastShape;
	Dictionary info;
	info["point"] = cast ? to_godot(b2ToVec2(hit.point)) : Vector2();
	info["normal"] = cast ? Vector2(hit.normal.x, hit.normal.y) : Vector2();
	info["fraction"] = cast ? hit.fraction : 0.0f;
	// A later operation in this same frame may have deleted the hit shape.
	// Keep its historical replay identity without dereferencing it.
	info["shape"] = b2StoreShapeId(hit.shapeId);
	return info;
}

Variant Box2DSpace2D::get_replay_body_transform(int64_t p_index) {
	if (p_index < 0 || !open_replay() || p_index >= b2Replay_GetBodyCount(capture.player)) { return {}; }
	const b2BodyId body = b2Replay_GetBodyId(capture.player, int(p_index));
	if (B2_IS_NULL(body) || !b2Body_IsValid(body)) { return {}; }
	const b2WorldTransform pose = b2Body_GetTransform(body);
	return Transform2D(b2Rot_GetAngle(pose.q), to_godot(b2ToVec2(pose.p)));
}
