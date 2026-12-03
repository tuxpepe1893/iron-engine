#pragma once

#include "box3d_joint_impl_3d.hpp"

// Six independent impulse rows, solved on the live Box3D bodies. The native
// filter joint owns the endpoint lifetime and collision-exclusion relationship.
class Box3DGeneric6DOFJointImpl3D final : public Box3DJointImpl3D {
public:
	using Param = PhysicsServer3D::G6DOFJointAxisParam;
	using Flag = PhysicsServer3D::G6DOFJointAxisFlag;
	Box3DGeneric6DOFJointImpl3D(Box3DBodyImpl3D *p_a, Box3DBodyImpl3D *p_b, const Transform3D &p_frame_a, const Transform3D &p_frame_b);
	PhysicsServer3D::JointType get_type() const override { return PhysicsServer3D::JOINT_TYPE_6DOF; }
	void set_param(Vector3::Axis p_axis, Param p_param, real_t p_value);
	real_t get_param(Vector3::Axis p_axis, Param p_param) const;
	void set_flag(Vector3::Axis p_axis, Flag p_flag, bool p_enabled);
	bool get_flag(Vector3::Axis p_axis, Flag p_flag) const;
	void solve(real_t p_step);
	Quaternion angular_target;
	bool has_angular_target = false;
	Quaternion get_angular_target() const;

protected:
	b3JointId _create_joint_id(b3WorldId p_world, b3BodyId p_a, b3BodyId p_b, b3Transform p_frame_a, b3Transform p_frame_b) override;

private:
	// Godot 4.8 appends drive-force/torque limits to the 4.7 extension enum.
	static constexpr int PARAM_COUNT = 24;
	real_t params[3][PARAM_COUNT] = {};
	bool flags[3][PhysicsServer3D::G6DOF_JOINT_FLAG_MAX] = {};
};
