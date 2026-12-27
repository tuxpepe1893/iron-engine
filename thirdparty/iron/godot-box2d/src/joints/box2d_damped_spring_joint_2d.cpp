#include "box2d_damped_spring_joint_2d.h"
#include "../spaces/box2d_space_2d.h"
#include <cfloat>

Box2DDampedSpringJoint2D::Box2DDampedSpringJoint2D(const Vector2 &p_anchor_a, const Vector2 &p_anchor_b, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_DAMPED_SPRING, p_body_a, p_body_b) {
	space = (p_body_a ? p_body_a : p_body_b)->get_space();

	Vector2 anchor_a = p_body_a ? p_body_a->get_transform().affine_inverse().xform(p_anchor_a) : p_anchor_a;
	Vector2 anchor_b = p_body_b ? p_body_b->get_transform().affine_inverse().xform(p_anchor_b) : p_anchor_b;

	distance_def.base.bodyIdA = p_body_a ? p_body_a->get_body_id() : space->get_world_anchor();
	distance_def.base.bodyIdB = p_body_b ? p_body_b->get_body_id() : space->get_world_anchor();
	distance_def.base.localFrameA.p = to_box2d(anchor_a);
	distance_def.base.localFrameB.p = to_box2d(anchor_b);

	distance_def.enableSpring = true;
	distance_def.length = MAX(to_box2d(p_anchor_a.distance_to(p_anchor_b)), BOX2D_LINEAR_SLOP);
	distance_def.dampingRatio = 1.0;
	set_stiffness(20.0);

	distance_def.base.collideConnected = !disabled_collisions_between_bodies;
	distance_def.base.userData = this;

	joint_id = b2CreateDistanceJoint(space->get_world_id(), &distance_def);
}

void Box2DDampedSpringJoint2D::set_rest_length(float p_length) {
	ERR_FAIL_COND(!Math::is_finite(p_length) || p_length < 0);
	distance_def.length = MAX(to_box2d(p_length), BOX2D_LINEAR_SLOP);
	if (has_joint_id()) {
		b2Joint_WakeBodies(joint_id);
		b2DistanceJoint_SetRestLength(joint_id, distance_def.length);
		distance_def.length = b2DistanceJoint_GetRestLength(joint_id);
	}
}

void Box2DDampedSpringJoint2D::set_damping_ratio(float p_damping) {
	ERR_FAIL_COND(!Math::is_finite(p_damping) || p_damping < 0);
	distance_def.dampingRatio = p_damping;
	if (has_joint_id()) {
		b2Joint_WakeBodies(joint_id);
		b2DistanceJoint_SetSpringDampingRatio(joint_id, distance_def.dampingRatio);
	}
}

void Box2DDampedSpringJoint2D::set_frequency(float p_hertz) {
	ERR_FAIL_COND(!Math::is_finite(p_hertz) || p_hertz < 0);
	fixed_frequency = true;
	distance_def.hertz = p_hertz;
	update_stiffness();
}

void Box2DDampedSpringJoint2D::set_stiffness(float p_stiffness) {
	ERR_FAIL_COND(!Math::is_finite(p_stiffness) || p_stiffness < 0);
	fixed_frequency = false;
	stiffness = p_stiffness;
	update_stiffness();
}

// Keep the last explicitly configured quantity fixed across body mass changes.
// For two dynamic bodies k = reduced_mass * (2 pi f)^2.
void Box2DDampedSpringJoint2D::update_stiffness() {
	if (B2_IS_NON_NULL(joint_id) && !has_joint_id()) { return; }
	const double mass_a = body_a && body_a->is_dynamic() ? body_a->get_mass() : 0.0;
	const double mass_b = body_b && body_b->is_dynamic() ? body_b->get_mass() : 0.0;
	const double mass = mass_a > 0 && mass_b > 0 ? (mass_a * mass_b) / (mass_a + mass_b) : MAX(mass_a, mass_b);

	if (fixed_frequency) {
		const double omega = 2.0 * Math::PI * distance_def.hertz;
		stiffness = float(MIN(mass * omega * omega, double(FLT_MAX)));
	} else if (mass > 0) {
		distance_def.hertz = float(Math::sqrt(stiffness / mass) / (2.0 * Math::PI));
	} else {
		return;
	}

	if (has_joint_id()) {
		b2Joint_WakeBodies(joint_id);
		b2DistanceJoint_SetSpringHertz(joint_id, distance_def.hertz);
	}
}