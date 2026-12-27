#pragma once

#include "box3d_spherical_joint_impl_3d.hpp"

class Box3DConeTwistJointImpl3D final : public Box3DSphericalJointImpl3D {
public:
	using Param = PhysicsServer3D::ConeTwistJointParam;
	Box3DConeTwistJointImpl3D(Box3DBodyImpl3D* p_body_a, Box3DBodyImpl3D* p_body_b, const Transform3D& p_frame_a, const Transform3D& p_frame_b);
	PhysicsServer3D::JointType get_type() const override { return PhysicsServer3D::JOINT_TYPE_CONE_TWIST; }
	void set_param(Param p_param, real_t p_value);
	real_t get_param(Param p_param) const;

protected:
	b3JointId _create_joint_id(b3WorldId p_world_id, b3BodyId p_body_a, b3BodyId p_body_b, b3Transform p_frame_a, b3Transform p_frame_b) override;

private:
	// Legacy bias and softness control positional frequency; relaxation controls damping.
	real_t params[5] = { Math::PI * 0.25, Math::PI, 0.3, 0.8, 1.0 };
};
