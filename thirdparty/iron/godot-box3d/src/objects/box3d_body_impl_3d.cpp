#include "box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "box3d_physics_direct_body_state_3d.hpp"

#include <box3d/box3d.h>

Box3DBodyImpl3D::~Box3DBodyImpl3D() {
	if (direct_state != nullptr) {
		memdelete(direct_state);
		direct_state = nullptr;
	}
}

Box3DPhysicsDirectBodyState3D* Box3DBodyImpl3D::get_direct_state_or_null() {
	if (direct_state == nullptr) {
		direct_state = memnew(Box3DPhysicsDirectBodyState3D);
		direct_state->set_body(this);
	}
	return direct_state;
}

namespace {
b3BodyType to_box3d_body_type(PhysicsServer3D::BodyMode p_mode) {
	switch (p_mode) {
		case PhysicsServer3D::BODY_MODE_STATIC:
			return b3_staticBody;
		case PhysicsServer3D::BODY_MODE_KINEMATIC:
			return b3_kinematicBody;
		case PhysicsServer3D::BODY_MODE_RIGID:
		case PhysicsServer3D::BODY_MODE_RIGID_LINEAR:
		default:
			return b3_dynamicBody;
	}
}
} // namespace

b3BodyId Box3DBodyImpl3D::_create_body_id(b3WorldId p_world_id) {
	b3BodyDef def = b3DefaultBodyDef();
	const b3Transform t = godot_to_b3_transform(get_transform());
	def.type = to_box3d_body_type(mode);
	def.position = t.p;
	def.rotation = t.q;
	def.linearVelocity = godot_to_b3(initial_linear_velocity);
	def.angularVelocity = godot_to_b3(initial_angular_velocity);
	def.linearDamping = omit_force_integration ? 0.0f : (float)linear_damping;
	def.angularDamping = omit_force_integration ? 0.0f : (float)angular_damping;
	def.gravityScale = omit_force_integration ? 0.0f : (float)gravity_scale;
	def.sleepThreshold = (float)sleep_threshold;
	def.userData = this;
	def.enableSleep = sleep_enabled;
	def.isAwake = true;
	def.isBullet = ccd_enabled;
	def.safetyFactor = safety_factor;
	def.allowFastRotation = allow_fast_rotation;
	def.enableContactRecycling = enable_contact_recycling;
	def.isEnabled = simulation_enabled;
	// Axis locks are applied after the body exists, see _update_motion_locks().
	def.fixedRotation = mode == PhysicsServer3D::BODY_MODE_RIGID_LINEAR ||
			(axis_lock_angular_x && axis_lock_angular_y && axis_lock_angular_z);
	linear_lock_joint = b3_nullJointId;
	angular_lock_joint = b3_nullJointId;
	motion_lock_signature = 0;

	// Mass data is not applied here: shape creation right after (rebuild_shapes) makes
	// Box3D recompute it from shape density, so _shapes_changed() re-applies it then.
	const b3BodyId created = b3CreateBody(p_world_id, &def);
	b3Body_SetUseWorldSleepThresholds(created, use_world_sleep_thresholds);
	return created;
}

void Box3DBodyImpl3D::set_simulation_enabled(bool p_enabled) {
	if (simulation_enabled == p_enabled) {
		return;
	}
	simulation_enabled = p_enabled;
	if (!p_enabled) {
		// Box3D discards velocity when leaving the awake solver set. Clear our
		// detached-state copies and deferred inputs so they cannot replay later.
		if (mode != PhysicsServer3D::BODY_MODE_STATIC) {
			initial_linear_velocity = Vector3();
			initial_angular_velocity = Vector3();
		}
		clear_applied_forces();
		kinematic_target_pending = false;
		target_driven = false;
		contacts.clear();
		if (has_body_id()) {
			b3Body_Disable(body_id);
		}
	} else if (has_body_id()) {
		b3Body_Enable(body_id);
		set_needs_state_sync(true);
	}
}

void Box3DBodyImpl3D::set_mode(BodyMode p_mode) {
	if (mode == p_mode) {
		return;
	}
	mode = p_mode;
	kinematic_target_pending = false;
	target_driven = false;
	kinematic_transform_initialized = false;
	if (has_body_id()) {
		b3Body_SetType(body_id, to_box3d_body_type(mode));
		_update_motion_locks();
		_refresh_mass_data();
	}
}

void Box3DBodyImpl3D::set_transform(const Transform3D& p_transform) {
	if (mode == PhysicsServer3D::BODY_MODE_KINEMATIC && simulation_enabled && has_body_id() && kinematic_transform_initialized && state_sync_callback.is_valid()) {
		// Transform-driven kinematic bodies need a velocity during the next
		// simulation step. Teleporting them loses platform carry and can race
		// their state-sync callback. Multiple writes keep the last target.
		kinematic_target = p_transform;
		kinematic_target_pending = true;
		target_driven = true;
		return;
	}
	// Characters publish collision-tested transforms directly. Deferring those
	// writes would hide even explicitly synchronized movement from other queries.
	kinematic_target_pending = false;
	target_driven = false;
	Box3DShapedObjectImpl3D::set_transform(p_transform);
	kinematic_transform_initialized = mode == PhysicsServer3D::BODY_MODE_KINEMATIC;
	_refresh_motion_lock_frames();
}

void Box3DBodyImpl3D::set_mass(real_t p_mass) {
	mass = p_mass;
	_refresh_mass_data();
}

Vector3 Box3DBodyImpl3D::get_inertia() const {
	if (has_body_id()) {
		const b3Matrix3 tensor = b3Body_GetLocalRotationalInertia(body_id);
		return Vector3(tensor.cx.x, tensor.cy.y, tensor.cz.z);
	}
	return inertia;
}

void Box3DBodyImpl3D::set_inertia(const Vector3& p_inertia) {
	inertia = p_inertia;
	use_custom_inertia = p_inertia != Vector3();
	_refresh_mass_data();
}

Vector3 Box3DBodyImpl3D::get_center_of_mass() const {
	if (has_body_id()) {
		return b3_to_godot(b3Body_GetLocalCenter(body_id));
	}
	return center_of_mass_custom;
}

void Box3DBodyImpl3D::set_center_of_mass(const Vector3& p_center) {
	center_of_mass_custom = p_center;
	use_custom_center_of_mass = true;
	_refresh_mass_data();
}

void Box3DBodyImpl3D::apply_mass_from_shapes() {
	// Godot's body_reset_mass_properties: inertia and center of mass return to automatic
	// calculation, mass stays explicit.
	use_custom_inertia = false;
	use_custom_center_of_mass = false;
	_refresh_mass_data();
}

void Box3DBodyImpl3D::_refresh_mass_data() {
	if (!has_body_id() ||
			(mode != PhysicsServer3D::BODY_MODE_RIGID && mode != PhysicsServer3D::BODY_MODE_RIGID_LINEAR)) {
		return;
	}
	// Godot bodies have an explicit mass (default 1.0) regardless of shape volume, so
	// restore the pristine shape-derived data, scale its inertia to the explicit mass,
	// then layer any custom inertia/center on top.
	b3Body_ApplyMassFromShapes(body_id);
	b3MassData mass_data = b3Body_GetMassData(body_id);
	if (mass_data.mass > 0.0f) {
		const float scale = (float)mass / mass_data.mass;
		mass_data.inertia.cx = b3MulSV(scale, mass_data.inertia.cx);
		mass_data.inertia.cy = b3MulSV(scale, mass_data.inertia.cy);
		mass_data.inertia.cz = b3MulSV(scale, mass_data.inertia.cz);
	}
	mass_data.mass = (float)mass;
	if (use_custom_inertia) {
		mass_data.inertia = b3Mat3_zero;
		mass_data.inertia.cx.x = (float)inertia.x;
		mass_data.inertia.cy.y = (float)inertia.y;
		mass_data.inertia.cz.z = (float)inertia.z;
	}
	if (use_custom_center_of_mass) {
		mass_data.center = godot_to_b3(center_of_mass_custom);
	}
	b3Body_SetMassData(body_id, mass_data);
	_refresh_motion_lock_frames();
}

void Box3DBodyImpl3D::set_linear_damping(real_t p_damping) {
	linear_damping = p_damping;
	if (has_body_id()) {
		b3Body_SetLinearDamping(body_id, omit_force_integration ? 0.0f : (float)p_damping);
	}
}

void Box3DBodyImpl3D::set_angular_damping(real_t p_damping) {
	angular_damping = p_damping;
	if (has_body_id()) {
		b3Body_SetAngularDamping(body_id, omit_force_integration ? 0.0f : (float)p_damping);
	}
}

void Box3DBodyImpl3D::set_gravity_scale(real_t p_scale) {
	gravity_scale = p_scale;
	if (has_body_id()) {
		b3Body_SetGravityScale(body_id, omit_force_integration ? 0.0f : (float)p_scale);
	}
}

void Box3DBodyImpl3D::set_omit_force_integration(bool p_enabled) {
	if (omit_force_integration == p_enabled) {
		return;
	}
	omit_force_integration = p_enabled;
	_sync_force_integration_settings();
}

void Box3DBodyImpl3D::_sync_force_integration_settings() {
	if (!has_body_id()) {
		return;
	}
	b3Body_SetGravityScale(body_id, omit_force_integration ? 0.0f : (float)gravity_scale);
	b3Body_SetLinearDamping(body_id, omit_force_integration ? 0.0f : (float)linear_damping);
	b3Body_SetAngularDamping(body_id, omit_force_integration ? 0.0f : (float)angular_damping);
}

Vector3 Box3DBodyImpl3D::get_linear_velocity() const {
	if (has_body_id() && mode != PhysicsServer3D::BODY_MODE_STATIC) {
		return b3_to_godot(b3Body_GetLinearVelocity(body_id));
	}
	return initial_linear_velocity;
}

void Box3DBodyImpl3D::set_linear_velocity(const Vector3& p_velocity) {
	if (!simulation_enabled && mode != PhysicsServer3D::BODY_MODE_STATIC) { return; }
	target_driven = false;
	kinematic_target_pending = false;
	initial_linear_velocity = p_velocity;
	if (has_body_id()) {
		b3Body_SetLinearVelocity(body_id, godot_to_b3(p_velocity));
	}
}

Vector3 Box3DBodyImpl3D::get_angular_velocity() const {
	if (has_body_id() && mode != PhysicsServer3D::BODY_MODE_STATIC) {
		return b3_to_godot(b3Body_GetAngularVelocity(body_id));
	}
	return initial_angular_velocity;
}

void Box3DBodyImpl3D::set_angular_velocity(const Vector3& p_velocity) {
	if (!simulation_enabled && mode != PhysicsServer3D::BODY_MODE_STATIC) { return; }
	target_driven = false;
	kinematic_target_pending = false;
	initial_angular_velocity = p_velocity;
	if (has_body_id()) {
		b3Body_SetAngularVelocity(body_id, godot_to_b3(p_velocity));
	}
}

Vector3 Box3DBodyImpl3D::get_velocity_at_point(const Vector3 &p_point) const {
	return get_linear_velocity() + get_angular_velocity().cross(p_point - get_transform().xform(get_center_of_mass()));
}

bool Box3DBodyImpl3D::is_sleeping() const {
	if (has_body_id()) {
		return !b3Body_IsAwake(body_id);
	}
	return false;
}

void Box3DBodyImpl3D::set_sleeping(bool p_sleeping) {
	if (has_body_id()) {
		b3Body_SetAwake(body_id, !p_sleeping);
	}
}

void Box3DBodyImpl3D::set_sleep_enabled(bool p_enabled) {
	sleep_enabled = p_enabled;
	if (has_body_id()) {
		b3Body_EnableSleep(body_id, p_enabled);
	}
}

void Box3DBodyImpl3D::set_use_world_sleep_thresholds(bool p_enabled) {
	use_world_sleep_thresholds = p_enabled;
	if (has_body_id()) { b3Body_SetUseWorldSleepThresholds(body_id, p_enabled); }
}

void Box3DBodyImpl3D::set_sleep_threshold(real_t p_threshold) {
	sleep_threshold = p_threshold;
	if (has_body_id()) {
		b3Body_SetSleepThreshold(body_id, (float)p_threshold);
	}
}

void Box3DBodyImpl3D::set_collision_tuning(float p_safety_factor, bool p_allow_fast_rotation, bool p_enable_contact_recycling) {
	safety_factor = p_safety_factor;
	allow_fast_rotation = p_allow_fast_rotation;
	enable_contact_recycling = p_enable_contact_recycling;
	if (has_body_id()) {
		b3Body_SetSafetyFactor(body_id, safety_factor);
		b3Body_AllowFastRotation(body_id, allow_fast_rotation);
		// Box3D samples this flag when creating contacts. Preserve existing manifolds.
		b3Body_EnableContactRecycling(body_id, enable_contact_recycling);
	}
}

float Box3DBodyImpl3D::get_safety_factor() const {
	return has_body_id() ? b3Body_GetSafetyFactor(body_id) : safety_factor;
}

bool Box3DBodyImpl3D::is_fast_rotation_allowed() const {
	return has_body_id() ? b3Body_IsFastRotationAllowed(body_id) : allow_fast_rotation;
}

bool Box3DBodyImpl3D::is_contact_recycling_enabled() const {
	return has_body_id() ? b3Body_IsContactRecyclingEnabled(body_id) : enable_contact_recycling;
}

void Box3DBodyImpl3D::set_ccd_enabled(bool p_enabled) {
	ccd_enabled = p_enabled;
	if (has_body_id()) {
		b3Body_SetBullet(body_id, p_enabled);
	}
}

void Box3DBodyImpl3D::set_axis_lock(PhysicsServer3D::BodyAxis p_axis, bool p_lock) {
	switch (p_axis) {
		case PhysicsServer3D::BODY_AXIS_LINEAR_X:
			axis_lock_linear_x = p_lock;
			break;
		case PhysicsServer3D::BODY_AXIS_LINEAR_Y:
			axis_lock_linear_y = p_lock;
			break;
		case PhysicsServer3D::BODY_AXIS_LINEAR_Z:
			axis_lock_linear_z = p_lock;
			break;
		case PhysicsServer3D::BODY_AXIS_ANGULAR_X:
			axis_lock_angular_x = p_lock;
			break;
		case PhysicsServer3D::BODY_AXIS_ANGULAR_Y:
			axis_lock_angular_y = p_lock;
			break;
		case PhysicsServer3D::BODY_AXIS_ANGULAR_Z:
			axis_lock_angular_z = p_lock;
			break;
		default:
			break;
	}
	apply_axis_locks();
}

bool Box3DBodyImpl3D::get_axis_lock(PhysicsServer3D::BodyAxis p_axis) const {
	switch (p_axis) {
		case PhysicsServer3D::BODY_AXIS_LINEAR_X:
			return axis_lock_linear_x;
		case PhysicsServer3D::BODY_AXIS_LINEAR_Y:
			return axis_lock_linear_y;
		case PhysicsServer3D::BODY_AXIS_LINEAR_Z:
			return axis_lock_linear_z;
		case PhysicsServer3D::BODY_AXIS_ANGULAR_X:
			return axis_lock_angular_x;
		case PhysicsServer3D::BODY_AXIS_ANGULAR_Y:
			return axis_lock_angular_y;
		case PhysicsServer3D::BODY_AXIS_ANGULAR_Z:
			return axis_lock_angular_z;
		default:
			return false;
	}
}

void Box3DBodyImpl3D::apply_axis_locks() {
	_update_motion_locks();
}

void Box3DBodyImpl3D::_destroy_motion_lock_joints() {
	if (B3_IS_NON_NULL(linear_lock_joint) && b3Joint_IsValid(linear_lock_joint)) {
		b3DestroyJoint(linear_lock_joint, true);
	}
	if (B3_IS_NON_NULL(angular_lock_joint) && b3Joint_IsValid(angular_lock_joint)) {
		b3DestroyJoint(angular_lock_joint, true);
	}
	linear_lock_joint = b3_nullJointId;
	angular_lock_joint = b3_nullJointId;
	motion_lock_signature = 0;
}

void Box3DBodyImpl3D::_update_motion_locks() {
	if (!has_body_id()) {
		return;
	}
	const bool is_dynamic = mode == PhysicsServer3D::BODY_MODE_RIGID || mode == PhysicsServer3D::BODY_MODE_RIGID_LINEAR;
	const bool linear[3] = { axis_lock_linear_x, axis_lock_linear_y, axis_lock_linear_z };
	const bool linear_mode = mode == PhysicsServer3D::BODY_MODE_RIGID_LINEAR;
	const bool angular[3] = { axis_lock_angular_x || linear_mode, axis_lock_angular_y || linear_mode, axis_lock_angular_z || linear_mode };
	const int angular_count = int(angular[0]) + int(angular[1]) + int(angular[2]);

	// Static and kinematic bodies do not respond to forces, so locks only matter while dynamic.
	b3Body_SetFixedRotation(body_id, is_dynamic && angular_count == 3);

	int signature = 0;
	single_angular_lock_axis = -1;
	if (is_dynamic) {
		for (int i = 0; i < 3; ++i) {
			signature |= linear[i] ? (1 << i) : 0;
		}
		if (angular_count == 2) {
			for (int i = 0; i < 3; ++i) {
				if (!angular[i]) {
					// One free axis: the joint keeps the other two fixed.
					signature |= 1 << (3 + i);
				}
			}
		} else if (angular_count == 1) {
			// No Box3D constraint locks a single rotation axis, see pre_step().
			single_angular_lock_axis = angular[0] ? 0 : (angular[1] ? 1 : 2);
		}
	}

	if (signature != motion_lock_signature) {
		_destroy_motion_lock_joints();
		if (signature != 0) {
			const b3BodyId anchor = get_space()->get_motion_lock_anchor();
			const bool any_linear = (signature & 7) != 0;
			const bool any_angular = (signature & (7 << 3)) != 0;
			if (any_linear) {
				b3MotionLockJointDef def = b3DefaultMotionLockJointDef();
				def.base.bodyIdA = anchor;
				def.base.bodyIdB = body_id;
				def.lockLinearX = linear[0];
				def.lockLinearY = linear[1];
				def.lockLinearZ = linear[2];
				def.lockAngularXY = false;
				linear_lock_joint = b3CreateMotionLockJoint(get_space()->get_world_id(), &def);
			}
			if (any_angular) {
				b3MotionLockJointDef def = b3DefaultMotionLockJointDef();
				def.base.bodyIdA = anchor;
				def.base.bodyIdB = body_id;
				def.lockAngularXY = true;
				angular_lock_joint = b3CreateMotionLockJoint(get_space()->get_world_id(), &def);
			}
		}
		motion_lock_signature = signature;
	}
	_refresh_motion_lock_frames();
}

void Box3DBodyImpl3D::_refresh_motion_lock_frames() {
	if (!has_body_id() || motion_lock_signature == 0) {
		return;
	}
	if (B3_IS_NON_NULL(linear_lock_joint) && b3Joint_IsValid(linear_lock_joint)) {
		// The lock holds the center of mass on the plane through its current position.
		b3Transform frame_a = { b3Body_GetWorldCenter(body_id), b3Quat_identity };
		b3Transform frame_b = { b3Body_GetLocalCenter(body_id), b3Quat_identity };
		b3Joint_SetLocalFrameA(linear_lock_joint, frame_a);
		b3Joint_SetLocalFrameB(linear_lock_joint, frame_b);
	}
	if (B3_IS_NON_NULL(angular_lock_joint) && b3Joint_IsValid(angular_lock_joint)) {
		// The joint only lets frame B rotate about the z axis of frame A. Turn frame A so that z is the free world axis
		// and fix frame B to the body so that both frames start aligned.
		int free_axis = 2;
		for (int i = 0; i < 3; ++i) {
			if (motion_lock_signature & (1 << (3 + i))) {
				free_axis = i;
			}
		}
		b3Quat frame_a_rotation = b3Quat_identity;
		if (free_axis == 0) {
			frame_a_rotation = b3MakeQuatFromAxisAngle({ 0.0f, 1.0f, 0.0f }, 0.5f * B3_PI);
		} else if (free_axis == 1) {
			frame_a_rotation = b3MakeQuatFromAxisAngle({ 1.0f, 0.0f, 0.0f }, -0.5f * B3_PI);
		}
		b3Transform frame_a = { b3Vec3_zero, frame_a_rotation };
		b3Transform frame_b = { b3Vec3_zero, b3InvMulQuat(b3Body_GetRotation(body_id), frame_a_rotation) };
		b3Joint_SetLocalFrameA(angular_lock_joint, frame_a);
		b3Joint_SetLocalFrameB(angular_lock_joint, frame_b);
	}
}

void Box3DBodyImpl3D::apply_central_impulse(const Vector3& p_impulse) {
	if (has_body_id()) {
		b3Body_ApplyLinearImpulseToCenter(body_id, godot_to_b3(p_impulse), true);
	}
}

void Box3DBodyImpl3D::apply_impulse(const Vector3& p_impulse, const Vector3& p_position) {
	if (has_body_id()) {
		// p_position is an offset from the body origin in global coordinates, not a local point.
		const Vector3 world_point = get_transform().origin + p_position;
		b3Body_ApplyLinearImpulse(body_id, godot_to_b3(p_impulse), godot_to_b3(world_point), true);
	}
}

void Box3DBodyImpl3D::apply_torque_impulse(const Vector3& p_impulse) {
	if (has_body_id()) {
		b3Body_ApplyAngularImpulse(body_id, godot_to_b3(p_impulse), true);
	}
}

void Box3DBodyImpl3D::apply_central_force(const Vector3& p_force) {
	if (simulation_enabled && has_body_id()) {
		applied_force += p_force;
		b3Body_SetAwake(body_id, true);
	}
}

void Box3DBodyImpl3D::apply_force(const Vector3& p_force, const Vector3& p_position) {
	if (simulation_enabled && has_body_id()) {
		applied_force += p_force;
		applied_torque += (p_position - get_transform().basis.xform(get_center_of_mass())).cross(p_force);
		b3Body_SetAwake(body_id, true);
	}
}

void Box3DBodyImpl3D::apply_torque(const Vector3& p_torque) {
	if (simulation_enabled && has_body_id()) {
		applied_torque += p_torque;
		b3Body_SetAwake(body_id, true);
	}
}

void Box3DBodyImpl3D::add_constant_central_force(const Vector3& p_force) {
	constant_force += p_force;
}

void Box3DBodyImpl3D::add_constant_force(const Vector3& p_force, const Vector3& p_position) {
	// Godot's constant force API allows an off-center application point but stores a
	// single accumulated force+torque pair; approximate by converting to an equivalent
	// force+torque about the center of mass, reapplied every step in pre_step().
	constant_force += p_force;
	const Vector3 com_offset = p_position - get_transform().basis.xform(get_center_of_mass());
	constant_torque += com_offset.cross(p_force);
}

void Box3DBodyImpl3D::add_constant_torque(const Vector3& p_torque) {
	constant_torque += p_torque;
}

void Box3DBodyImpl3D::set_constant_force(const Vector3& p_force) {
	constant_force = p_force;
}

void Box3DBodyImpl3D::set_constant_torque(const Vector3& p_torque) {
	constant_torque = p_torque;
}

void Box3DBodyImpl3D::refresh_contacts() {
	contacts.clear();
	// Godot has no separate contact-monitor enable call; max_contacts_reported is the signal.
	if (max_contacts_reported <= 0 || !has_body_id()) {
		return;
	}

	// max_contacts_reported counts points, not pairs, so fetch every pair and truncate below.
	const int pair_capacity = b3Body_GetContactCapacity(body_id);
	if (pair_capacity <= 0) {
		return;
	}

	contact_pairs.resize(pair_capacity);
	const int pair_count = b3Body_GetContactData(body_id, contact_pairs.ptr(), pair_capacity);

	const b3Vec3 self_center = b3Body_GetWorldCenter(body_id);

	for (int i = 0; i < pair_count && (int32_t)contacts.size() < max_contacts_reported; i++) {
		const b3ContactData& pair = contact_pairs[i];
		if (!b3Shape_IsValid(pair.shapeIdA) || !b3Shape_IsValid(pair.shapeIdB)) {
			continue;
		}

		const b3BodyId body_a = b3Shape_GetBody(pair.shapeIdA);
		const b3BodyId body_b = b3Shape_GetBody(pair.shapeIdB);
		auto* object_a = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(body_a));
		const bool self_is_a = object_a == this;
		const b3BodyId other_id = self_is_a ? body_b : body_a;
		const b3ShapeId self_shape_id = self_is_a ? pair.shapeIdA : pair.shapeIdB;
		const b3ShapeId other_shape_id = self_is_a ? pair.shapeIdB : pair.shapeIdA;

		// Areas share the userData slot as a sibling class, so a static_cast would yield garbage.
		auto* other_object = static_cast<Box3DShapedObjectImpl3D*>(b3Body_GetUserData(other_id));
		auto* other = dynamic_cast<Box3DBodyImpl3D*>(other_object);

		const b3Vec3 other_center = b3Body_GetWorldCenter(other_id);

		for (int m = 0; m < pair.manifoldCount && (int32_t)contacts.size() < max_contacts_reported; m++) {
			const b3Manifold& manifold = pair.manifolds[m];
			// Godot points the normal from the collider back toward this body, opposite Box3D's A to B.
			const Vector3 normal = self_is_a
					? -b3_to_godot(manifold.normal)
					: b3_to_godot(manifold.normal);

			for (int p = 0; p < manifold.pointCount && (int32_t)contacts.size() < max_contacts_reported; p++) {
				const b3ManifoldPoint& point = manifold.points[p];
				// Filter before consuming a contact slot. At zero keep speculative contacts too.
				if (contact_depth_threshold > 0.0 && -point.separation < contact_depth_threshold) {
					continue;
				}

				// Anchors are relative to each body's center of mass.
				const b3Vec3 self_point = b3Add(self_center, self_is_a ? point.anchorA : point.anchorB);
				const b3Vec3 other_point = b3Add(other_center, self_is_a ? point.anchorB : point.anchorA);

				Box3DContactPoint3D contact;
				contact.local_shape = find_shape_index(self_is_a ? pair.shapeIdA : pair.shapeIdB);
				contact.collider_shape = other != nullptr ? other->find_shape_index(self_is_a ? pair.shapeIdB : pair.shapeIdA) : -1;
				contact.local_position = b3_to_godot(self_point);
				contact.local_normal = normal;
				// totalNormalImpulse covers every sub-step; normalImpulse is only the last.
				contact.impulse = normal * (real_t)point.totalNormalImpulse;
				contact.local_velocity = b3_to_godot(b3Body_GetWorldPointVelocity(body_id, self_point));
				contact.collider_position = b3_to_godot(other_point);
				contact.local_shape = find_shape_index(self_shape_id);
				contact.collider_shape = other_object != nullptr ? other_object->find_shape_index(other_shape_id) : -1;
				if (other != nullptr) {
					contact.collider_velocity = b3_to_godot(b3Body_GetWorldPointVelocity(other_id, other_point));
					contact.collider_rid = other->get_rid();
					contact.collider_instance_id = other->get_instance_id();
				}
				contacts.push_back(contact);
			}
		}
	}
}

void Box3DBodyImpl3D::pre_step() {
	if (!simulation_enabled || !has_body_id()) {
		applied_force = Vector3();
		applied_torque = Vector3();
		return;
	}
	if (mode == PhysicsServer3D::BODY_MODE_KINEMATIC && target_driven) {
		if (kinematic_target_pending && get_space()->get_last_step() > 0.0f) {
			// Animated targets must not inherit the mover API's sleep dead zone.
			b3Body_SetSleepThreshold(body_id, 0.0f);
			b3Body_SetTargetTransform(body_id, godot_to_b3_transform(kinematic_target), get_space()->get_last_step(), true);
			b3Body_SetSleepThreshold(body_id, (float)sleep_threshold);
		} else {
			b3Body_SetLinearVelocity(body_id, b3Vec3_zero);
			b3Body_SetAngularVelocity(body_id, b3Vec3_zero);
		}
		kinematic_target_pending = false;
	}
	if (single_angular_lock_axis >= 0) {
		// Remove the rotation about the locked world axis before the solver runs.
		b3Vec3 angular_velocity = b3Body_GetAngularVelocity(body_id);
		float* component = &angular_velocity.x + single_angular_lock_axis;
		if (*component != 0.0f) {
			*component = 0.0f;
			b3Body_SetAngularVelocity(body_id, angular_velocity);
		}
	}
	if (!omit_force_integration) {
		const Vector3 total_force = applied_force + constant_force;
		const Vector3 total_torque = applied_torque + constant_torque;
		if (total_force != Vector3()) {
			b3Body_ApplyForceToCenter(body_id, godot_to_b3(total_force), false);
		}
		if (total_torque != Vector3()) {
			b3Body_ApplyTorque(body_id, godot_to_b3(total_torque), false);
		}
	}
	applied_force = Vector3();
	applied_torque = Vector3();
}
