#include "box3d_generic_6dof_joint_impl_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"

#include <box3d/box3d.h>

#include <cfloat>

Box3DGeneric6DOFJointImpl3D::Box3DGeneric6DOFJointImpl3D(Box3DBodyImpl3D *p_a, Box3DBodyImpl3D *p_b, const Transform3D &p_frame_a, const Transform3D &p_frame_b) :
		Box3DJointImpl3D(p_a, p_b, p_frame_a, p_frame_b) {
	for (int axis = 0; axis < 3; axis++) {
		params[axis][2] = 0.7;
		params[axis][3] = 0.5;
		params[axis][4] = 1;
		params[axis][7] = params[axis][8] = 0.01;
		params[axis][12] = 0.5;
		params[axis][13] = 1;
		params[axis][16] = 0.5;
		params[axis][18] = 300;
		params[axis][22] = params[axis][23] = FLT_MAX;
		flags[axis][0] = flags[axis][1] = true;
	}
}

b3JointId Box3DGeneric6DOFJointImpl3D::_create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) {
	b3FilterJointDef def = b3DefaultFilterJointDef();
	def.base.bodyIdA = p_a;
	def.base.bodyIdB = p_b;
	def.base.localFrameA = p_frame_a;
	def.base.localFrameB = p_frame_b;
	return b3CreateFilterJoint(p_world, &def);
}

void Box3DGeneric6DOFJointImpl3D::set_param(Vector3::Axis p_axis, Param p_param, real_t p_value) {
	ERR_FAIL_INDEX(int(p_axis), 3);
	ERR_FAIL_INDEX(int(p_param), PARAM_COUNT);
	ERR_FAIL_COND(!Math::is_finite(p_value));
	params[p_axis][p_param] = p_value;
	if (p_param == PhysicsServer3D::G6DOF_JOINT_ANGULAR_SPRING_EQUILIBRIUM_POINT) {
		has_angular_target = false;
	}
	if (int(p_param) == 6) {
		params[p_axis][22] = p_value;
	}
	if (int(p_param) == 18) {
		params[p_axis][23] = p_value;
	}
}
real_t Box3DGeneric6DOFJointImpl3D::get_param(Vector3::Axis p_axis, Param p_param) const {
	ERR_FAIL_INDEX_V(int(p_axis), 3, 0);
	ERR_FAIL_INDEX_V(int(p_param), PARAM_COUNT, 0);
	return params[p_axis][p_param];
}
void Box3DGeneric6DOFJointImpl3D::set_flag(Vector3::Axis p_axis, Flag p_flag, bool p_enabled) {
	ERR_FAIL_INDEX(int(p_axis), 3);
	ERR_FAIL_INDEX(int(p_flag), PhysicsServer3D::G6DOF_JOINT_FLAG_MAX);
	flags[p_axis][p_flag] = p_enabled;
}
bool Box3DGeneric6DOFJointImpl3D::get_flag(Vector3::Axis p_axis, Flag p_flag) const {
	ERR_FAIL_INDEX_V(int(p_axis), 3, false);
	ERR_FAIL_INDEX_V(int(p_flag), PhysicsServer3D::G6DOF_JOINT_FLAG_MAX, false);
	return flags[p_axis][p_flag];
}

Quaternion Box3DGeneric6DOFJointImpl3D::get_angular_target() const {
	if (has_angular_target) {
		return angular_target;
	}
	return (local_frame_a.basis * Basis::from_euler(Vector3(params[0][21], params[1][21], params[2][21]), EULER_ORDER_XYZ) * local_frame_b.basis.inverse()).get_rotation_quaternion();
}

void Box3DGeneric6DOFJointImpl3D::solve(real_t p_step) {
	if (!has_joint_id() || p_step <= 0) {
		return;
	}
	const b3BodyId a = b3Joint_GetBodyA(get_joint_id());
	const b3BodyId b = b3Joint_GetBodyB(get_joint_id());
	// The adapter solves these rows separately from Box3D's native joints.
	if (!b3Body_IsEnabled(a) || !b3Body_IsEnabled(b)) {
		return;
	}
	const Transform3D frame_a = b3_to_godot(b3Body_GetTransform(a)) * local_frame_a;
	const Transform3D frame_b = b3_to_godot(b3Body_GetTransform(b)) * local_frame_b;
	const Vector3 relative = frame_b.origin - frame_a.origin;
	const Vector3 angular_error = (frame_a.basis.inverse() * frame_b.basis).get_euler(EULER_ORDER_XYZ);
	// The public quaternion is body-space; convert it to the joint frames.
	const Basis target = local_frame_a.basis.inverse() * Basis(get_angular_target()) * local_frame_b.basis;
	const Vector3 angular_drive_error = (target.inverse() * frame_a.basis.inverse() * frame_b.basis).get_euler(EULER_ORDER_XYZ);
	const Vector3 radius_a = frame_a.origin - b3_to_godot(b3Body_GetWorldCenter(a));
	const Vector3 radius_b = frame_b.origin - b3_to_godot(b3Body_GetWorldCenter(b));
	const real_t inverse_mass = b3Body_GetInverseMass(a) + b3Body_GetInverseMass(b);
	const b3Matrix3 inertia_a = b3Body_GetWorldInverseRotationalInertia(a);
	const b3Matrix3 inertia_b = b3Body_GetWorldInverseRotationalInertia(b);
	real_t accumulated[6] = {};
	real_t drive_accumulated[6] = {};
	for (int iteration = 0; iteration < 8; iteration++) {
		for (int row = 0; row < 6; row++) {
			const bool angular = row >= 3;
			const int axis_index = row % 3;
			const real_t *p = params[axis_index];
			const bool *f = flags[axis_index];
			Vector3 axis = frame_a.basis.get_column(axis_index).normalized();
			if (angular) {
				// Euler XYZ derivatives, avoiding unrelated-axis torques for rotated frames.
				Vector3 x = frame_a.basis.get_column(0);
				Vector3 z = frame_b.basis.get_column(2);
				Vector3 y = z.cross(x);
				axis = (axis_index == 0 ? y.cross(z) : axis_index == 1 ? y
																	   : x.cross(y))
							   .normalized();
			}
			const Vector3 torque_a = angular ? axis : radius_a.cross(axis);
			const Vector3 torque_b = angular ? axis : radius_b.cross(axis);
			const real_t denominator = (angular ? 0 : inverse_mass) +
					torque_a.dot(b3_to_godot(b3MulMV(inertia_a, godot_to_b3(torque_a)))) +
					torque_b.dot(b3_to_godot(b3MulMV(inertia_b, godot_to_b3(torque_b))));
			if (denominator <= CMP_EPSILON) {
				continue;
			}
			auto velocity = [&]() {
				return axis.dot(b3_to_godot(angular ? b3Body_GetAngularVelocity(b) : b3Body_GetWorldPointVelocity(b, godot_to_b3(frame_b.origin))) -
						b3_to_godot(angular ? b3Body_GetAngularVelocity(a) : b3Body_GetWorldPointVelocity(a, godot_to_b3(frame_a.origin))));
			};
			auto apply = [&](real_t p_impulse) {
				const b3Vec3 impulse = godot_to_b3(axis * p_impulse);
				if (angular) {
					b3Body_ApplyAngularImpulse(a, b3Neg(impulse), true);
					b3Body_ApplyAngularImpulse(b, impulse, true);
				} else {
					b3Body_ApplyLinearImpulse(a, b3Neg(impulse), godot_to_b3(frame_a.origin), true);
					b3Body_ApplyLinearImpulse(b, impulse, godot_to_b3(frame_b.origin), true);
				}
			};
			const real_t position = angular ? angular_error[axis_index] : relative.dot(axis);
			const int lower = angular ? 10 : 0;
			const int motor = angular ? 17 : 5;
			const int spring = angular ? 19 : 7;
			const bool spring_enabled = f[angular ? 2 : 3];
			const bool motor_enabled = f[angular ? 4 : 5];
			if (spring_enabled || motor_enabled) {
				const real_t stiffness = spring_enabled ? MAX(p[spring], real_t(0)) : 0;
				const real_t damping = spring_enabled ? MAX(p[spring + 1], real_t(0)) : 0;
				const real_t softness = stiffness * p_step * p_step + damping * p_step;
				real_t impulse = 0;
				if (spring_enabled) {
					// Implicit spring: stable for large stiffness and independent of iterations.
					impulse = (-stiffness * (angular ? angular_drive_error[axis_index] : position - p[spring + 2]) * p_step - softness * velocity() - drive_accumulated[row]) / (1 + softness * denominator);
				}
				if (motor_enabled) {
					impulse += (p[motor] - velocity()) / denominator;
				}
				real_t force = MAX(p[angular ? 23 : 22], real_t(0));
				const real_t old = drive_accumulated[row];
				drive_accumulated[row] = CLAMP(old + impulse, -force * p_step, force * p_step);
				apply(drive_accumulated[row] - old);
			}
			if (!f[angular ? 1 : 0] || p[lower] > p[lower + 1]) {
				continue;
			}
			real_t error = 0;
			real_t lo = -FLT_MAX;
			real_t hi = FLT_MAX;
			if (p[lower] == p[lower + 1]) {
				error = position - p[lower];
			} else if (position < p[lower]) {
				error = position - p[lower];
				lo = 0;
			} else if (position > p[lower + 1]) {
				error = position - p[lower + 1];
				hi = 0;
			} else {
				continue;
			}
			const real_t bias = CLAMP(p[angular ? 16 : 3], real_t(0), real_t(1));
			const real_t softness = CLAMP(p[angular ? 12 : 2], real_t(0), real_t(1));
			const real_t damp = MAX(p[angular ? 13 : 4], real_t(0));
			const real_t impulse = -softness * (bias * error / p_step + damp * velocity()) / denominator;
			if (angular && p[15] > 0) {
				lo = MAX(lo, -p[15] * p_step);
				hi = MIN(hi, p[15] * p_step);
			}
			const real_t old = accumulated[row];
			accumulated[row] = CLAMP(old + impulse, lo, hi);
			apply(accumulated[row] - old);
		}
	}
}
