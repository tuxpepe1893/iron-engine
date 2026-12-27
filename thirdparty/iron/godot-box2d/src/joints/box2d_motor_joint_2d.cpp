#include "box2d_motor_joint_2d.h"
#include "../spaces/box2d_space_2d.h"

Box2DMotorJoint2D::Box2DMotorJoint2D(b2Vec2 p_anchor, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_MAX, p_body_a, p_body_b) {
	space = body_b->get_space();
	b2MotorJointDef def = b2DefaultMotorJointDef();
	def.base.bodyIdA = body_a ? body_a->get_body_id() : space->get_world_anchor();
	def.base.bodyIdB = body_b->get_body_id();

	// Frame B tracks the driven body's orientation. Frame A is its spring target.
	def.base.localFrameA.p = b2Body_GetLocalPoint(def.base.bodyIdA, b2ToPos(p_anchor));
	def.base.localFrameB.p = b2Body_GetLocalPoint(def.base.bodyIdB, b2ToPos(p_anchor));
	def.base.localFrameA.q = b2InvMulRot(b2Body_GetRotation(def.base.bodyIdA), b2Body_GetRotation(def.base.bodyIdB));
	def.base.localFrameB.q = b2Rot_identity;
	if (!b2IsValidTransform(def.base.localFrameA) || !b2IsValidTransform(def.base.localFrameB)) { return; }
	def.base.collideConnected = !disabled_collisions_between_bodies;
	def.base.userData = this;
	joint_id = b2CreateMotorJoint(space->get_world_id(), &def);
}
