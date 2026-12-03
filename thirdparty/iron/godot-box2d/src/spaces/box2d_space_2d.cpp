#include "box2d_space_2d.h"
#include <godot_cpp/classes/os.hpp>
#include <godot_cpp/classes/project_settings.hpp>

#include "../box2d_project_settings.h"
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

Box2DSpace2D::~Box2DSpace2D() {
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
	uint64_t key_a = b2StoreShapeId(full_a ? a->get_shape_ids()[0] : p_a);
	uint64_t key_b = b2StoreShapeId(full_b ? b->get_shape_ids()[0] : p_b);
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
				const b2ShapeId id_a = full_a ? a->get_shape_ids()[i] : p_a;
				for (int j = 0; j < (full_b ? int(b->get_shape_ids().size()) : 1); ++j) {
					const b2ShapeId id_b = full_b ? b->get_shape_ids()[j] : p_b;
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

	// Recompute environment for every body, including bodies that just left an
	// area and existing bodies after the world's gravity/damping changes.
	for (Box2DBody2D *body : bodies) {
		body->area_overrides = Box2DBody2D::AreaOverrideAccumulator();
	}
	linear_damp_changed = false;
	angular_damp_changed = false;

	for (Box2DArea2D *area : areas_to_step) {
		area->apply_overrides();
	}

	for (Box2DBody2D *body : bodies) {
		body->apply_area_overrides(true);
	}
	bodies_with_overrides.clear();
	for (Box2DBody2D *body : constant_force_list) {
		body->apply_constant_forces();
	}

	hull_contacts.clear();
	prune_one_way_contacts();
	if (managed_serial) { b2World_StepSerial(world_id, p_step, substeps); } else { b2World_Step(world_id, p_step, substeps); }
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
	contact_hit_events.clear();
	const b2ContactEvents contacts = b2World_GetContactEvents(world_id);
	for (int i = 0; i < contacts.hitCount; ++i) {
		const b2ContactHitEvent &event = contacts.hitEvents[i];
		if (!b2Shape_IsValid(event.shapeIdA) || !b2Shape_IsValid(event.shapeIdB)) { continue; }
		const auto *a = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(event.shapeIdA));
		const auto *b = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(event.shapeIdB));
		if (!a || !b) { continue; }
		contact_hit_events.push_back({ a->get_collision_object()->get_rid(), b->get_collision_object()->get_rid(), a->get_generation(), b->get_generation(), to_godot(event.point), to_godot_normalized(event.normal), to_godot(event.approachSpeed), (int)b2Shape_GetUserMaterial(event.shapeIdA), (int)b2Shape_GetUserMaterial(event.shapeIdB) });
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

void Box2DSpace2D::sync_state() {
	TracyZoneScoped("Box2DSpace2D::sync_state");

	for (Box2DBody2D *body : force_integration_list) {
		body->call_force_integration_callback();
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
		body->sync_state(event->transform, event->fellAsleep);
	}

	b2SensorEvents sensor_events = b2World_GetSensorEvents(world_id);

	for (int i = 0; i < sensor_events.beginCount; ++i) {
		const b2SensorBeginTouchEvent *begin_event = sensor_events.beginEvents + i;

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
