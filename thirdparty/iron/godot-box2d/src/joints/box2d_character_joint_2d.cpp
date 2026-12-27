#include "box2d_character_joint_2d.h"
#include "../spaces/box2d_space_2d.h"

Box2DPogoJoint2D::Box2DPogoJoint2D(b2Vec2 p_anchor, b2Vec2 p_axis, const Box2DPogoSettings &p_settings, Box2DBody2D *p_ground, Box2DBody2D *p_body) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_MAX, p_ground, p_body),
		normal(p_settings.def.normal),
		max_tension_force(p_settings.def.maxTensionForce),
		max_compression_force(p_settings.def.maxCompressionForce) {
	space = body_b->get_space();
	b2PogoJointDef def = p_settings.def;
	def.base.bodyIdA = body_a ? body_a->get_body_id() : space->get_world_anchor();
	def.base.bodyIdB = body_b->get_body_id();
	def.base.localFrameA.p = b2Body_GetLocalPoint(def.base.bodyIdA, b2ToPos(p_settings.contact));
	def.base.localFrameB.p = b2Body_GetLocalPoint(def.base.bodyIdB, b2ToPos(p_anchor));
	// Box2D measures extension along frame B's Y axis, but applies force along the contact normal.
	b2Vec2 local_axis = b2Normalize(b2Body_GetLocalVector(def.base.bodyIdB, p_axis));
	def.base.localFrameB.q = b2MakeRotFromUnitVector(b2RightPerp(local_axis));
	if (!b2IsValidTransform(def.base.localFrameA) || !b2IsValidTransform(def.base.localFrameB)) { return; }
	def.base.collideConnected = !disabled_collisions_between_bodies;
	def.base.userData = this;
	joint_id = b2CreatePogoJoint(space->get_world_id(), &def);
}

Box2DMoverJoint2D::Box2DMoverJoint2D(Box2DBody2D *p_body_a, Box2DBody2D *p_body_b) :
		Box2DJoint2D(PhysicsServer2D::JOINT_TYPE_MAX, p_body_a, p_body_b) {
	space = body_b->get_space();
	b2MoverJointDef def = b2DefaultMoverJointDef();
	def.base.bodyIdA = body_a ? body_a->get_body_id() : space->get_world_anchor();
	def.base.bodyIdB = body_b->get_body_id();
	def.base.collideConnected = !disabled_collisions_between_bodies;
	def.base.userData = this;
	joint_id = b2CreateMoverJoint(space->get_world_id(), &def);
}
