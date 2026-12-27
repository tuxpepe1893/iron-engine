#pragma once

#include "box3d_joint_impl_3d.hpp"

#include <godot_cpp/variant/dictionary.hpp>

// The Iron prismatic joint slides and twists along local X. Both frames
// already match SliderJoint3D, so neither axis needs a remap.
class Box3DSliderJointImpl3D final : public Box3DJointImpl3D {
public:
	using Param = PhysicsServer3D::SliderJointParam;

	Box3DSliderJointImpl3D(Box3DBodyImpl3D* p_body_a, Box3DBodyImpl3D* p_body_b, const Transform3D& p_local_frame_a, const Transform3D& p_local_frame_b);

	PhysicsServer3D::JointType get_type() const override { return PhysicsServer3D::JOINT_TYPE_SLIDER; }

	real_t get_param(Param p_param) const;

	void set_param(Param p_param, real_t p_value);

	// Keep drive settings when an endpoint leaves the space and the native joint must be rebuilt.
	void set_motor(bool p_enabled, real_t p_speed, real_t p_max_force);
	void set_spring(bool p_enabled, real_t p_target, real_t p_hertz, real_t p_damping_ratio);
	void set_limits(bool p_enabled, real_t p_lower, real_t p_upper);
	Dictionary get_drive() const;

protected:
	b3JointId _create_joint_id(b3WorldId p_world_id, b3BodyId p_body_a, b3BodyId p_body_b, b3Transform p_local_frame_a, b3Transform p_local_frame_b) override;

private:
	void _apply_limit();

	real_t tuning[PhysicsServer3D::SLIDER_JOINT_MAX] = {};
	void _apply_axis(b3JointId p_id, bool p_angular) const;
	void _apply_stop(b3JointId p_id, bool p_angular) const;

	bool motor_enabled = false;
	real_t motor_speed = 0;
	real_t max_motor_force = 0;
	bool spring_enabled = false;
	real_t spring_target = 0;
	real_t spring_hertz = 0;
	real_t spring_damping_ratio = 0;
	bool limits_enabled = true;
	real_t twist_lower = 0;
	real_t twist_upper = 0;
	real_t limit_upper = 1.0;
	real_t limit_lower = -1.0;
};
