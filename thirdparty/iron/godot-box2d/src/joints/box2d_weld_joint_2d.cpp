#include "box2d_weld_joint_2d.h"
#include "../spaces/box2d_space_2d.h"

Box2DWeldJoint2D::Box2DWeldJoint2D(b2Vec2 p_anchor, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_MAX, p_body_a, p_body_b) {
	space = body_b->get_space();
	b2WeldJointDef def = b2DefaultWeldJointDef();
	def.base.bodyIdA = body_a ? body_a->get_body_id() : space->get_world_anchor();
	def.base.bodyIdB = body_b->get_body_id();

	// Express a common world frame in both bodies to preserve their initial relative pose.
	auto local_frame = [&](b2BodyId body) {
		return b2Transform{ b2Body_GetLocalPoint(body, b2ToPos(p_anchor)),
			b2InvMulRot(b2Body_GetRotation(body), b2Rot_identity) };
	};
	def.base.localFrameA = local_frame(def.base.bodyIdA);
	def.base.localFrameB = local_frame(def.base.bodyIdB);
	if (!b2IsValidTransform(def.base.localFrameA) || !b2IsValidTransform(def.base.localFrameB)) { return; }
	def.base.collideConnected = !disabled_collisions_between_bodies;
	def.base.userData = this;
	joint_id = b2CreateWeldJoint(space->get_world_id(), &def);
}
