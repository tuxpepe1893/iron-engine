#include "box2d_body_2d.h"
#include "../../../box2d/src/engine_ccd.h"

#include "../joints/box2d_damped_spring_joint_2d.h"
#include "../joints/box2d_joint_2d.h"
#include "../spaces/box2d_space_2d.h"
#include "box2d_area_2d.h"

#include <godot_cpp/classes/animatable_body2d.hpp>
#include <godot_cpp/classes/engine.hpp>
#include <godot_cpp/classes/rigid_body2d.hpp>
#include <godot_cpp/variant/utility_functions.hpp>

Box2DBody2D::Box2DBody2D() :
		Box2DCollisionObject2D(Type::RIGIDBODY) {
	if (Box2DProjectSettings::get_presolve_enabled()) {
		shape_def.enablePreSolveEvents = true;
	}
	// Track solid contact transitions independently of impact events or
	// Godot's per-body limit on reported contact points.
	shape_def.enableContactEvents = true;
	shape_def.material.restitution = 0.0;
	shape_def.material.friction = 1.0;

	const uint32_t default_bitmask = 1u << 0;
	set_collision_layer(default_bitmask);
	set_collision_mask(default_bitmask);
}

Box2DBody2D::~Box2DBody2D() {
	if (direct_state) {
		memdelete(direct_state);
	}
}

void Box2DBody2D::set_bullet(bool p_bullet) {
	set_ccd_mode(p_bullet ? PhysicsServer2D::CCD_MODE_CAST_SHAPE : PhysicsServer2D::CCD_MODE_DISABLED);
}

void Box2DBody2D::set_ccd_mode(PhysicsServer2D::CCDMode p_mode) {
	ERR_FAIL_COND(p_mode < PhysicsServer2D::CCD_MODE_DISABLED || p_mode > PhysicsServer2D::CCD_MODE_CAST_SHAPE);
	ERR_FAIL_COND(in_space() && space->is_locked());
	ccd_mode = p_mode;
	body_def.isBullet = p_mode != PhysicsServer2D::CCD_MODE_DISABLED;

	if (!in_space()) {
		return;
	}

	b2Body_SetBullet(body_id, body_def.isBullet);
	ERR_FAIL_COND(!b2Body_SetRayCastCcd(body_id, p_mode == PhysicsServer2D::CCD_MODE_CAST_RAY));
}

void Box2DBody2D::set_bounce(float p_bounce) {
	shape_def.material.restitution = p_bounce;

	if (!in_space()) {
		return;
	}

	for (auto &shape : shapes) {
		if (shape.has_material_override()) { continue; }
		for (uint32_t i = 0; i < shape.get_shape_ids().size(); ++i) {
			if (shape.has_segment_material(i)) { continue; }
			const b2ShapeId id = shape.get_shape_ids()[i];
			b2Shape_SetRestitution(id, shape_def.material.restitution);
		}
	}
}

void Box2DBody2D::set_friction(float p_friction) {
	shape_def.material.friction = p_friction;

	if (!in_space()) {
		return;
	}

	for (auto &shape : shapes) {
		if (shape.has_material_override()) { continue; }
		for (uint32_t i = 0; i < shape.get_shape_ids().size(); ++i) {
			if (shape.has_segment_material(i)) { continue; }
			const b2ShapeId id = shape.get_shape_ids()[i];
			b2Shape_SetFriction(id, shape_def.material.friction);
		}
	}
}

void Box2DBody2D::reset_mass() {
	override_inertia = false;
	override_center_of_mass = false;

	if (!in_space()) {
		return;
	}

	update_mass();
}

void Box2DBody2D::set_mass(float p_mass) {
	mass = p_mass;

	if (!in_space()) {
		return;
	}

	update_mass();
}

void Box2DBody2D::set_inertia(float p_inertia) {
	if (p_inertia == 0.0) {
		override_inertia = false;
	} else {
		inertia = p_inertia;
		override_inertia = true;
	}

	if (!in_space()) {
		return;
	}

	update_mass();
}

Vector2 Box2DBody2D::get_center_of_mass_global() const {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	return to_godot(b2Body_GetWorldCenter(body_id));
}

void Box2DBody2D::set_center_of_mass(const Vector2 &p_center) {
	center_of_mass = p_center;
	override_center_of_mass = true;

	if (!in_space()) {
		return;
	}

	update_mass();
}

void Box2DBody2D::set_gravity_scale(float p_scale) {
	body_def.gravityScale = p_scale;

	if (!in_space()) {
		return;
	}

	apply_area_overrides();
}

void Box2DBody2D::set_omit_force_integration(bool p_enable) {
	omit_force_integration = p_enable;
	apply_area_overrides();
}

void Box2DBody2D::set_linear_damping(float p_damping) {
	linear_damping = p_damping;
	update_linear_damping();
}

void Box2DBody2D::set_angular_damping(float p_damping) {
	angular_damping = p_damping;
	update_angular_damping();
}

void Box2DBody2D::update_linear_damping() {
	if (!in_space()) {
		return;
	}

	body_def.linearDamping = linear_damping;

	if (linear_damp_mode == PhysicsServer2D::BODY_DAMP_MODE_COMBINE) {
		Box2DArea2D *default_area = space->get_default_area();
		ERR_FAIL_NULL(default_area);
		body_def.linearDamping += default_area->get_linear_damp();
	}

	b2Body_SetLinearDamping(body_id, omit_force_integration ? 0.0f : body_def.linearDamping);
}

void Box2DBody2D::update_angular_damping() {
	if (!in_space()) {
		return;
	}

	body_def.angularDamping = angular_damping;

	if (angular_damp_mode == PhysicsServer2D::BODY_DAMP_MODE_COMBINE) {
		Box2DArea2D *default_area = space->get_default_area();
		ERR_FAIL_NULL(default_area);
		body_def.angularDamping += space->get_default_area()->get_angular_damp();
	}

	b2Body_SetAngularDamping(body_id, omit_force_integration ? 0.0f : body_def.angularDamping);
}

void Box2DBody2D::apply_impulse(const Vector2 &p_impulse, const Vector2 &p_position) {
	ERR_FAIL_COND(!in_space());
	Vector2 point = current_transform.get_origin() + p_position;
	b2Body_ApplyLinearImpulse(body_id, to_box2d(p_impulse), to_box2d(point), true);
}

void Box2DBody2D::apply_impulse_global_point(const Vector2 &p_impulse, const Vector2 &p_position) {
	ERR_FAIL_COND(!in_space());
	b2Body_ApplyLinearImpulse(body_id, to_box2d(p_impulse), to_box2d(p_position), true);
}

void Box2DBody2D::apply_impulse_center(const Vector2 &p_impulse) {
	ERR_FAIL_COND(!in_space());
	b2Body_ApplyLinearImpulseToCenter(body_id, to_box2d(p_impulse), true);
}

void Box2DBody2D::apply_torque(float p_torque) {
	if (omit_force_integration) {
		return;
	}
	ERR_FAIL_COND(!in_space());
	b2Body_ApplyTorque(body_id, to_box2d_squared(p_torque), true);
}

void Box2DBody2D::apply_torque_impulse(float p_impulse) {
	ERR_FAIL_COND(!in_space());
	b2Body_ApplyAngularImpulse(body_id, to_box2d_squared(p_impulse), true);
}

void Box2DBody2D::apply_force(const Vector2 &p_force, const Vector2 &p_position) {
	if (omit_force_integration) {
		return;
	}
	ERR_FAIL_COND(!in_space());
	Vector2 point = current_transform.get_origin() + p_position;
	b2Body_ApplyForce(body_id, to_box2d(p_force), to_box2d(point), true);
}

void Box2DBody2D::apply_central_force(const Vector2 &p_force) {
	if (omit_force_integration) {
		return;
	}
	ERR_FAIL_COND(!in_space());
	b2Body_ApplyForceToCenter(body_id, to_box2d(p_force), true);
}

void Box2DBody2D::set_linear_velocity(const Vector2 &p_velocity) {
	if (is_static()) {
		static_linear_velocity = p_velocity;
		update_constant_forces_list();
		return;
	}
	if (!in_space()) {
		initial_linear_velocity = p_velocity;
		return;
	}
	b2Body_SetLinearVelocity(body_id, to_box2d(p_velocity));
}

Vector2 Box2DBody2D::get_linear_velocity() const {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	return to_godot(b2Body_GetLinearVelocity(body_id));
}

Vector2 Box2DBody2D::get_velocity_at_local_point(const Vector2 &p_point) const {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	return get_velocity_at_point(current_transform.get_origin() + p_point);
}

Vector2 Box2DBody2D::get_velocity_at_point(const Vector2 &p_point) const {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	return to_godot(b2Body_GetWorldPointVelocity(body_id, to_box2d(p_point)));
}

void Box2DBody2D::set_angular_velocity(float p_velocity) {
	if (is_static()) {
		static_angular_velocity = p_velocity;
		update_constant_forces_list();
		return;
	}
	if (!in_space()) {
		initial_angular_velocity = p_velocity;
		return;
	}
	b2Body_SetAngularVelocity(body_id, (float)p_velocity);
}

float Box2DBody2D::get_angular_velocity() const {
	ERR_FAIL_COND_V(!in_space(), 0.0);
	float angular_velocity = b2Body_GetAngularVelocity(body_id);
	return angular_velocity;
}

void Box2DBody2D::set_collision_tuning(float p_safety_factor, bool p_allow_fast_rotation, bool p_enable_contact_recycling) {
	body_def.safetyFactor = p_safety_factor;
	body_def.allowFastRotation = p_allow_fast_rotation;
	body_def.enableContactRecycling = p_enable_contact_recycling;
	if (in_space()) {
		b2Body_SetSafetyFactor(body_id, p_safety_factor);
		b2Body_SetAllowFastRotation(body_id, p_allow_fast_rotation);
		b2Body_EnableContactRecycling(body_id, p_enable_contact_recycling);
	}
}

float Box2DBody2D::get_safety_factor() const {
	return in_space() ? b2Body_GetSafetyFactor(body_id) : body_def.safetyFactor;
}

bool Box2DBody2D::is_fast_rotation_allowed() const {
	return in_space() ? b2Body_IsFastRotationAllowed(body_id) : body_def.allowFastRotation;
}

bool Box2DBody2D::is_contact_recycling_enabled() const {
	return in_space() ? b2Body_IsContactRecyclingEnabled(body_id) : body_def.enableContactRecycling;
}

void Box2DBody2D::set_sleep_threshold(float p_value) {
	body_def.sleepThreshold = to_box2d(p_value);
	if (in_space()) { b2Body_SetSleepThreshold(body_id, body_def.sleepThreshold); }
}

void Box2DBody2D::set_use_world_sleep_thresholds(bool p_enabled) {
	use_world_sleep_thresholds = p_enabled;
	if (in_space()) { b2Body_SetUseWorldSleepThresholds(body_id, p_enabled); }
}

void Box2DBody2D::set_simulation_enabled(bool p_enabled) {
	if (body_def.isEnabled == p_enabled) { return; }
	body_def.isEnabled = p_enabled;
	sleeping = false;
	body_def.isAwake = true;
	if (!p_enabled) {
		initial_linear_velocity = Vector2();
		initial_angular_velocity = 0.0f;
	}
	if (!in_space()) { return; }

	invalidate_contacts();
	contacts.clear();
	if (p_enabled) {
		b2Body_Enable(body_id);
	} else {
		// Box2D drops velocity on transfer but retains accumulated forces in the body sim.
		b2Body_ClearForces(body_id);
		b2Body_Disable(body_id);
	}
}

void Box2DBody2D::set_sleep_state(bool p_sleeping) {
	sleeping = p_sleeping;

	if (!in_space()) {
		// Sleep state can be set before the body is created.
		body_def.isAwake = !p_sleeping;
		return;
	}

	b2Body_SetAwake(body_id, !p_sleeping);
}

void Box2DBody2D::set_sleep_enabled(bool p_can_sleep) {
	body_def.enableSleep = p_can_sleep;

	if (!in_space()) {
		return;
	}

	b2Body_EnableSleeping(body_id, p_can_sleep);
}

/// Optimized function for updating rotation and position while preserving scale and skew.
/// The tradeoff is that values for scale and skew are subject to slight precision loss.
static void set_rotation_and_position_fast(Transform2D &p_xf, b2Rot p_rot, Vector2 p_pos) {
	TracyZoneScoped("Box2DBody2D::sync_state::set_rotation_and_position (fast)");

	b2Rot b = p_rot;
	b2Rot a = { p_xf.columns[0].x, p_xf.columns[0].y };

	float delta_angle = b2RelativeAngle(b, a);

	p_xf.columns[0] = p_xf.columns[0].rotated(delta_angle);
	p_xf.columns[1] = p_xf.columns[1].rotated(delta_angle);
	p_xf.columns[2] = p_pos;
}

/// Slower function for updating rotation and position. Consistent with Godot Physics.
static void set_rotation_and_position(Transform2D &p_xf, float p_rot, Vector2 p_pos) {
	TracyZoneScoped("Box2DBody2D::sync_state::set_rotation_and_position");

	real_t det_sign = Math::sign(p_xf.determinant());
	Vector2 scale = Vector2(p_xf.columns[0].length(), det_sign * p_xf.columns[1].length());
	real_t skew = Math::acos(p_xf.columns[0].normalized().dot(det_sign * p_xf.columns[1].normalized())) - (real_t)Math::PI * 0.5f;

	p_xf = Transform2D(p_rot, scale, skew, p_pos);
}

void Box2DBody2D::sync_state(const b2Transform &p_transform, bool p_fell_asleep) {
	TracyZoneScoped("Box2DBody2D::sync_state");

	if (!in_space()) {
		return;
	}

	queried_contacts = false;
	sleeping = p_fell_asleep;

	set_rotation_and_position(current_transform, b2Rot_GetAngle(p_transform.q), to_godot(p_transform.p));

	if (body_state_callback_is_valid || body_state_callback.is_valid()) {
		TracyZoneScoped("Body State Callback");

		static thread_local Array arguments = []() {
			Array array;
			array.resize(1);
			return array;
		}();

		arguments[0] = get_direct_state();

		body_state_callback.callv(arguments);
	}
}

/// Lazily update contacts. This will only run when the user queries contact info once per step.
void Box2DBody2D::update_contacts() {
	if (!in_space() || queried_contacts) {
		return;
	}

	if (max_contact_count <= 0) {
		contacts.clear();
		return;
	}

	get_contacts(max_contact_count);

	queried_contacts = true;
}

void Box2DBody2D::get_contacts(int p_max_count) {
	ERR_FAIL_COND(!in_space());

	contacts.clear();

	const bool ignore_speculative = p_max_count < 0 || contact_ignore_speculative;
	int manifold_count = b2Body_GetContactCapacity(body_id);

	if (p_max_count < 0) {
		p_max_count = manifold_count * 2;
	} else {
		p_max_count = Math::min(p_max_count, manifold_count * 2);
	}

	static LocalVector<b2ContactData> data;
	data.resize(manifold_count);
	int contact_count = b2Body_GetContactData(body_id, data.ptr(), manifold_count);

	for (int i = 0; i < contact_count; i++) {
		b2ContactData box2d_contact = data[i];

		Box2DShapeInstance *shape_a = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(box2d_contact.shapeIdA));
		Box2DShapeInstance *shape_b = static_cast<Box2DShapeInstance *>(b2Shape_GetUserData(box2d_contact.shapeIdB));

		bool owns_shape_a = shape_a->get_collision_object() == this;
		Box2DShapeInstance *local_shape = owns_shape_a ? shape_a : shape_b;
		Box2DShapeInstance *other_shape = owns_shape_a ? shape_b : shape_a;

		Box2DBody2D *other_body = other_shape->get_collision_object()->as_body();

		ERR_FAIL_NULL(other_body);

		// Each world-oriented anchor is relative to its body's center of mass.
		const b2Pos local_center = b2Body_GetWorldCenter(body_id);
		const b2Pos other_center = b2Body_GetWorldCenter(other_body->get_body_id());
		const Vector2 normal = to_godot_normalized(box2d_contact.manifold.normal) * (owns_shape_a ? -1 : 1);

		for (int point_index = 0; point_index < box2d_contact.manifold.pointCount; point_index++) {
			b2ManifoldPoint point = box2d_contact.manifold.points[point_index];

			float depth = -to_godot(point.separation);

			if (ignore_speculative && point.totalNormalImpulse <= 0.0) {
				// contact is speculative
				continue;
			}

			if (depth < contact_depth_threshold) {
				continue;
			}

			Contact contact;
			contact.body = other_body;
			contact.normal_impulse = to_godot(point.normalImpulse);
			// Recycled contacts retain their original anchors while separation
			// changes. Average the two current estimates of the midpoint, then
			// separate the surface points along the normal.
			const Vector2 local_anchor = to_godot(b2OffsetPos(local_center, owns_shape_a ? point.anchorA : point.anchorB));
			const Vector2 other_anchor = to_godot(b2OffsetPos(other_center, owns_shape_a ? point.anchorB : point.anchorA));
			const Vector2 midpoint = local_anchor.lerp(other_anchor, 0.5f);
			const Vector2 half_depth = normal * (0.5f * depth);
			contact.local_position = midpoint - half_depth;
			contact.local_velocity = get_velocity_at_point(contact.local_position);
			contact.local_normal = normal;
			contact.depth = depth;
			contact.local_shape = local_shape->get_index();
			contact.collider_position = midpoint + half_depth;
			contact.collider_shape = other_shape->get_index();
			contact.collider_instance_id = other_body->get_instance_id();
			contact.collider = other_body->get_rid();
			contact.collider_velocity = other_body->get_velocity_at_point(contact.collider_position);

			contact.impulse = normal * contact.normal_impulse + normal.orthogonal() * to_godot(point.tangentImpulse);

			contacts.push_back(contact);

			if (contacts.size() >= p_max_count) {
				return;
			}
		}

		if (contacts.size() >= p_max_count) {
			return;
		}
	}
}

int32_t Box2DBody2D::get_contact_count() {
	ERR_FAIL_COND_V(!in_space(), 0);
	update_contacts();
	return contacts.size();
}

Vector2 Box2DBody2D::get_contact_local_velocity_at_position(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), Vector2());
	return contacts[p_contact_idx].local_velocity;
}

Vector2 Box2DBody2D::get_contact_local_position(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), Vector2());
	return contacts[p_contact_idx].local_position;
}

Vector2 Box2DBody2D::get_contact_local_normal(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), Vector2());
	return contacts[p_contact_idx].local_normal;
}

int Box2DBody2D::get_contact_local_shape(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), -1);
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), -1);
	return contacts[p_contact_idx].local_shape;
}

RID Box2DBody2D::get_contact_collider(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), RID());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), RID());
	return contacts[p_contact_idx].collider;
}

Vector2 Box2DBody2D::get_contact_collider_position(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), Vector2());
	return contacts[p_contact_idx].collider_position;
}

uint64_t Box2DBody2D::get_contact_collider_id(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), -1);
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), -1);
	return contacts[p_contact_idx].collider_instance_id;
}

int Box2DBody2D::get_contact_collider_shape(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), -1);
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), -1);
	return contacts[p_contact_idx].collider_shape;
}

Vector2 Box2DBody2D::get_contact_impulse(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), Vector2());
	return contacts[p_contact_idx].impulse;
}

Vector2 Box2DBody2D::get_contact_collider_velocity_at_position(int p_contact_idx) {
	ERR_FAIL_COND_V(!in_space(), Vector2());
	update_contacts();
	ERR_FAIL_INDEX_V(p_contact_idx, contacts.size(), Vector2());
	return contacts[p_contact_idx].collider_velocity;
}

void Box2DBody2D::add_collision_exception(RID p_rid) {
	exceptions.insert(p_rid);
}

void Box2DBody2D::remove_collision_exception(RID p_rid) {
	exceptions.erase(p_rid);
}

TypedArray<RID> Box2DBody2D::get_collision_exceptions() const {
	TypedArray<RID> result;
	result.resize(exceptions.size());

	int index = 0;
	for (RID rid : exceptions) {
		result[index] = rid;
		index++;
	}

	return result;
}

void Box2DBody2D::set_shape_one_way_collision(int p_index, bool p_one_way, float p_margin, const Vector2 &p_direction) {
	ERR_FAIL_INDEX(p_index, shapes.size());
	Box2DShapeInstance &shape = shapes[p_index];
	shape.set_one_way_collision(p_one_way);
	shape.set_one_way_collision_margin(p_margin);
	shape.set_one_way_collision_direction(p_direction);
}

bool Box2DBody2D::get_shape_one_way_collision(int p_index) {
	ERR_FAIL_INDEX_V(p_index, shapes.size(), false);
	Box2DShapeInstance &shape = shapes[p_index];
	return shape.has_one_way_collision();
}

void Box2DBody2D::update_mass() {
	if (!in_space()) {
		return;
	}

	if (is_dynamic()) {
		b2Body_UpdateMassFromShapes(body_id);

		mass_data = b2Body_GetMassData(body_id);
		// Preserve the mass distribution computed from attachment densities
		// when replacing that computed mass with the engine's requested mass.
		if (mass_data.mass > 0.0f) {
			mass_data.rotationalInertia *= mass / mass_data.mass;
		}
		mass_data.mass = mass;

		if (override_inertia) {
			mass_data.rotationalInertia = to_box2d_squared(inertia);
		}
		if (override_center_of_mass) {
			mass_data.center = to_box2d(center_of_mass);
		}

		b2Body_SetMassData(body_id, mass_data);
	}

	// Spring tuning reads get_mass(), so publish the new mass before recalculating it.
	BodyJointRange range(body_id);
	for (b2JointId id : range) {
		Box2DJoint2D *joint = static_cast<Box2DJoint2D *>(b2Joint_GetUserData(id));
		if (joint->get_type() == PhysicsServer2D::JOINT_TYPE_DAMPED_SPRING) {
			Box2DDampedSpringJoint2D *spring = static_cast<Box2DDampedSpringJoint2D *>(joint);
			spring->update_stiffness();
		}
	}
}

Box2DDirectBodyState2D *Box2DBody2D::get_direct_state() {
	if (!direct_state) {
		direct_state = memnew(Box2DDirectBodyState2D(this));
	}
	return direct_state;
}

void Box2DBody2D::set_state_sync_callback(const Callable &p_callable) {
	body_state_callback = p_callable;
	Object *object = p_callable.get_object();

	// Questionable optimization: skip is_valid check when the state sync callback is bound to a RigidBody2D node
	RigidBody2D *rigidbody = Object::cast_to<RigidBody2D>(object);
	body_state_callback_is_valid = rigidbody && rigidbody->get_rid() == get_rid() && p_callable.is_custom();

	// HACK: always use kinematic movement when the state sync callback is bound to an AnimatableBody2D
	AnimatableBody2D *animatable_body = Object::cast_to<AnimatableBody2D>(object);
	is_animatable_body = animatable_body && animatable_body->get_rid() == get_rid();
}

void Box2DBody2D::set_force_integration_callback(const Callable &p_callable, const Variant &p_user_data) {
	force_integration_callback = p_callable;
	force_integration_user_data = p_user_data;
	update_force_integration_list();
}

void Box2DBody2D::set_linear_damp_mode(PhysicsServer2D::BodyDampMode p_mode) {
	linear_damp_mode = p_mode;
}

void Box2DBody2D::set_angular_damp_mode(PhysicsServer2D::BodyDampMode p_mode) {
	angular_damp_mode = p_mode;
}

void Box2DBody2D::add_constant_force(const Vector2 &p_force, const Vector2 &p_position) {
	constant_force += p_force;

	// The torque applied from a constant force does not change if the center of mass is updated later.
	// This seems wrong, but it's consistent with Godot Physics
	constant_torque += (p_position - get_center_of_mass()).cross(p_force);

	update_constant_forces_list();
}

void Box2DBody2D::add_constant_central_force(const Vector2 &p_force) {
	constant_force += p_force;
	update_constant_forces_list();
}

void Box2DBody2D::add_constant_torque(float p_torque) {
	constant_torque += p_torque;
	update_constant_forces_list();
}

void Box2DBody2D::set_constant_force(const Vector2 &p_force) {
	constant_force = p_force;
	update_constant_forces_list();
}

void Box2DBody2D::set_constant_torque(float p_torque) {
	constant_torque = p_torque;
	update_constant_forces_list();
}

void Box2DBody2D::update_constant_forces_list() {
	if (!in_space()) {
		return;
	}

	ERR_FAIL_NULL(space);

	if (has_constant_forces() || has_static_velocity()) {
		if (!in_constant_forces_list) {
			space->add_constant_force_body(this);
			in_constant_forces_list = true;
		}
	} else {
		if (in_constant_forces_list) {
			space->remove_constant_force_body(this);
			in_constant_forces_list = false;
		}
	}
}

void Box2DBody2D::apply_constant_forces() {
	ERR_FAIL_COND(!in_space());

	if (!Math::is_zero_approx(constant_torque)) {
		apply_torque(constant_torque);
	}

	if (!constant_force.is_zero_approx()) {
		apply_central_force(constant_force);
	}

	if (has_static_velocity()) {
		// Internal conveyor contacts do not use the reporting cap or speculative filter.
		queried_contacts = false;
		get_contacts();

		for (Contact &contact : contacts) {
			Box2DBody2D *other = contact.body;
			if (!other->is_dynamic()) {
				continue;
			}

			Vector2 normal = contact.local_normal;
			Vector2 tangent = Vector2(-normal.y, normal.x);

			Vector2 r_a = contact.local_position - get_transform().get_origin();
			Vector2 r_b = contact.local_position - other->get_center_of_mass_global();

			Vector2 vel_other = other->get_velocity_at_point(contact.local_position);
			Vector2 vel_this = static_linear_velocity + Vector2(-r_a.y, r_a.x) * static_angular_velocity;
			Vector2 relative_velocity = vel_other - vel_this;

			float vrel_n = relative_velocity.dot(normal);
			float vrel_t = relative_velocity.dot(tangent);

			float desired_vrel_n = 0.0f;
			float desired_vrel_t = 0.0f;

			float delta_vn = desired_vrel_n - vrel_n;
			float delta_vt = desired_vrel_t - vrel_t;

			float inv_mass = other->get_inverse_mass();
			float inv_inertia = other->get_inverse_inertia();

			// Normal impulse
			float rn = r_b.cross(normal);
			float k_n = inv_mass + rn * rn * inv_inertia;
			float normal_impulse = (k_n > 0.0f) ? delta_vn / k_n : 0.0f;

			// Tangent impulse
			float rt = r_b.cross(tangent);
			float k_t = inv_mass + rt * rt * inv_inertia;
			float tangent_impulse = (k_t > 0.0f) ? delta_vt / k_t : 0.0f;

			// Apply total impulse
			Vector2 total_impulse = normal * normal_impulse + tangent * tangent_impulse;
			other->apply_impulse_global_point(total_impulse, contact.local_position);
		}
	}
}

void Box2DBody2D::update_force_integration_list() {
	if (!in_space()) {
		return;
	}

	ERR_FAIL_NULL(space);

	if (force_integration_callback.is_valid()) {
		if (!in_force_integration_list) {
			space->add_force_integration_body(this);
			in_force_integration_list = true;
		}
	} else {
		if (in_force_integration_list) {
			space->remove_force_integration_body(this);
			in_force_integration_list = false;
		}
	}
}

void Box2DBody2D::call_force_integration_callback() {
	if (!in_space()) {
		return;
	}

	if (force_integration_callback.is_valid()) {
		if (force_integration_user_data.get_type() != Variant::NIL) {
			static thread_local Array arguments = []() {
				Array array;
				array.resize(2);
				return array;
			}();

			arguments[0] = get_direct_state();
			arguments[1] = force_integration_user_data;

			force_integration_callback.callv(arguments);
		} else {
			static thread_local Array arguments = []() {
				Array array;
				array.resize(1);
				return array;
			}();

			arguments[0] = get_direct_state();

			force_integration_callback.callv(arguments);
		}
	} else {
		ERR_FAIL_MSG("Invalid force integration callback");
	}
}

void Box2DBody2D::shapes_changed() {
	// Fixture removal defers mass updates. Kinematic bodies need fresh motion
	// extents for sleeping even though their mass stays zero.
	if (in_space() && b2Body_GetType(body_id) == b2_kinematicBody) {
		b2Body_UpdateMassFromShapes(body_id);
	}
	update_mass();
}

void Box2DBody2D::on_added_to_space() {
	ERR_FAIL_COND(!b2Body_SetUseWorldSleepThresholds(body_id, use_world_sleep_thresholds));
	space->add_body(this);
	ERR_FAIL_COND(!b2Body_SetRayCastCcd(body_id, ccd_mode == PhysicsServer2D::CCD_MODE_CAST_RAY));
	// Bodies start asleep if their state is set with body_set_state before adding them to a space.
	// After creation, reset the sleep state to the default.
	body_def.isAwake = true;

	if (!initial_linear_velocity.is_zero_approx()) {
		b2Body_SetLinearVelocity(body_id, to_box2d(initial_linear_velocity));
		initial_linear_velocity = Vector2();
	}

	if (!Math::is_zero_approx(initial_angular_velocity)) {
		b2Body_SetAngularVelocity(body_id, initial_angular_velocity);
		initial_angular_velocity = 0.0f;
	}

	update_constant_forces_list();
	update_force_integration_list();

	update_linear_damping();
	update_angular_damping();
	apply_area_overrides();
}

void Box2DBody2D::on_remove_from_space() {
	invalidate_contacts();
	contacts.clear();
	space->remove_body(this);
	if (in_constant_forces_list) {
		space->remove_constant_force_body(this);
		in_constant_forces_list = false;
	}

	if (in_force_integration_list) {
		space->remove_force_integration_body(this);
		in_force_integration_list = false;
	}
}



void Box2DBody2D::apply_area_overrides(bool p_apply_gravity) {
	if (!in_space()) {
		return;
	}

	const bool use_world_gravity = !area_overrides.ignore_remaining_gravity;
	total_gravity = (area_overrides.total_gravity + (use_world_gravity ? space->get_default_gravity() : Vector2())) * body_def.gravityScale;
	total_linear_damping = linear_damping;
	total_angular_damping = angular_damping;
	if (linear_damp_mode == PhysicsServer2D::BODY_DAMP_MODE_COMBINE) {
		total_linear_damping += area_overrides.total_linear_damp;
		if (!area_overrides.ignore_remaining_linear_damp) {
			total_linear_damping += space->get_default_area()->get_linear_damp();
		}
	}
	if (angular_damp_mode == PhysicsServer2D::BODY_DAMP_MODE_COMBINE) {
		total_angular_damping += area_overrides.total_angular_damp;
		if (!area_overrides.ignore_remaining_angular_damp) {
			total_angular_damping += space->get_default_area()->get_angular_damp();
		}
	}
	b2Body_SetGravityScale(body_id, (!omit_force_integration && use_world_gravity) ? body_def.gravityScale : 0.0f);
	b2Body_SetLinearDamping(body_id, omit_force_integration ? 0.0f : total_linear_damping);
	b2Body_SetAngularDamping(body_id, omit_force_integration ? 0.0f : total_angular_damping);
	if (p_apply_gravity && !omit_force_integration && !area_overrides.total_gravity.is_zero_approx()) {
		// Gravity is acceleration, not force: mass and gravity scale both apply.
		b2Body_ApplyForceToCenter(body_id, to_box2d(area_overrides.total_gravity * body_def.gravityScale * get_mass()), true);
	}
}

void Box2DBody2D::set_hit_events_enabled(bool p_enabled) {
	shape_def.enableHitEvents = p_enabled;
	if (!in_space()) { return; }
	for (auto &shape : shapes) {
		if (!shape.get_events().overridden) {
			for (b2ShapeId id : shape.get_shape_ids()) { b2Shape_EnableHitEvents(id, p_enabled); }
		}
	}
}
