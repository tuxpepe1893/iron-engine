#pragma once

#include "box3d_joint_impl_3d.hpp"

#include <box3d/types.h>
#include <godot_cpp/variant/dictionary.hpp>

// Pin and cone-twist have distinct anchor/limit settings, but share the same
// native angular drive. Cache its settings so they survive space changes.
class Box3DSphericalJointImpl3D : public Box3DJointImpl3D {
public:
	void set_motor(bool p_enabled, const Vector3 &p_velocity, real_t p_max_torque);
	void set_spring(bool p_enabled, const Quaternion &p_target, real_t p_hertz, real_t p_damping_ratio);
	Dictionary get_drive() const;

protected:
	using Box3DJointImpl3D::Box3DJointImpl3D;
	void configure_drive(b3SphericalJointDef &p_def) const;

private:
	b3Quat _frame_offset() const;

	bool motor_enabled = false;
	b3Vec3 motor_velocity = b3Vec3_zero;
	float max_motor_torque = 0;
	bool spring_enabled = false;
	b3Quat target_rotation = b3Quat_identity;
	float spring_hertz = 0;
	float spring_damping_ratio = 0;
};
