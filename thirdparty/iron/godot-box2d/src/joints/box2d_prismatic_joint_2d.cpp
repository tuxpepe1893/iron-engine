#include "box2d_prismatic_joint_2d.h"
#include "../spaces/box2d_space_2d.h"

Box2DPrismaticJoint2D::Box2DPrismaticJoint2D(b2Vec2 p_anchor, b2Vec2 p_axis, Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_MAX, p_body_a, p_body_b) {
	space = body_b->get_space();
	b2PrismaticJointDef def = b2DefaultPrismaticJointDef();
	def.base.bodyIdA = body_a ? body_a->get_body_id() : space->get_world_anchor();
	def.base.bodyIdB = body_b->get_body_id();

	// Coincident world frames give zero initial travel and preserve the relative angle.
	auto local_frame = [&](b2BodyId body) {
		return b2Transform{ b2Body_GetLocalPoint(body, b2ToPos(p_anchor)),
			b2MakeRotFromUnitVector(b2Normalize(b2Body_GetLocalVector(body, p_axis))) };
	};
	def.base.localFrameA = local_frame(def.base.bodyIdA);
	def.base.localFrameB = local_frame(def.base.bodyIdB);
	if (!b2IsValidTransform(def.base.localFrameA) || !b2IsValidTransform(def.base.localFrameB)) { return; }
	def.base.collideConnected = !disabled_collisions_between_bodies;
	def.base.userData = this;
	joint_id = b2CreatePrismaticJoint(space->get_world_id(), &def);
}
