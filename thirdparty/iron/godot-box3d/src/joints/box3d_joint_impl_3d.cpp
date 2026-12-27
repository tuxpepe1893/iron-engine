#include "box3d_joint_impl_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "../objects/box3d_body_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>

Box3DJointImpl3D::Box3DJointImpl3D(
		Box3DBodyImpl3D* p_body_a,
		Box3DBodyImpl3D* p_body_b,
		const Transform3D& p_local_frame_a,
		const Transform3D& p_local_frame_b) :
		local_frame_a(p_local_frame_a),
		local_frame_b(p_local_frame_b),
		body_a(p_body_a),
		body_b(p_body_b) {
}

Box3DJointImpl3D::~Box3DJointImpl3D() {
	_destroy_joint_id();
}

bool Box3DJointImpl3D::has_joint_id() const {
	return B3_IS_NON_NULL(joint_id) && b3Joint_IsValid(joint_id);
}

void Box3DJointImpl3D::remove_body(Box3DBodyImpl3D* p_body) {
	if (body_a == p_body || body_b == p_body) {
		_destroy_joint_id();
		// A freed endpoint invalidates this binding; it must not become a world anchor.
		body_a = nullptr;
		body_b = nullptr;
	}
}

void Box3DJointImpl3D::set_event_thresholds(float p_force, float p_torque) {
	force_threshold = p_force;
	torque_threshold = p_torque;
	if (has_joint_id()) {
		b3Joint_SetForceThreshold(joint_id, force_threshold);
		b3Joint_SetTorqueThreshold(joint_id, torque_threshold);
	}
}

void Box3DJointImpl3D::set_collision_disabled(bool p_disabled) {
	collision_disabled = p_disabled;
	if (has_joint_id()) {
		b3Joint_SetCollideConnected(joint_id, !p_disabled);
	}
}

void Box3DJointImpl3D::set_local_frame_a(const Transform3D& p_frame) {
	// PinJoint3D rewrites its anchors on every transform notification, so skip no-op writes.
	if (local_frame_a == p_frame) {
		return;
	}
	local_frame_a = p_frame;
	if (has_joint_id()) {
		b3Joint_SetLocalFrameA(get_joint_id(), godot_to_b3_transform(p_frame));
	}
}

void Box3DJointImpl3D::set_local_frame_b(const Transform3D& p_frame) {
	if (local_frame_b == p_frame) {
		return;
	}
	local_frame_b = p_frame;
	if (has_joint_id()) {
		b3Joint_SetLocalFrameB(get_joint_id(), godot_to_b3_transform(p_frame));
	}
}

void Box3DJointImpl3D::rebuild() {
	_destroy_joint_id();

	if (body_a == nullptr || !body_a->has_body_id()) {
		return;
	}
	if (body_b != nullptr && (!body_b->has_body_id() || body_b->get_space() != body_a->get_space())) {
		return;
	}
	if (body_a->get_space() == nullptr) {
		return;
	}

	const b3Transform frame_a = godot_to_b3_transform(local_frame_a);
	const b3Transform frame_b = godot_to_b3_transform(local_frame_b);
	const b3WorldId world_id = body_a->get_space()->get_world_id();

	if (body_b == nullptr) {
		b3BodyDef def = b3DefaultBodyDef();
		world_body = b3CreateBody(world_id, &def);
	}
	joint_id = _create_joint_id(world_id, body_a->get_body_id(), body_b != nullptr ? body_b->get_body_id() : world_body, frame_a, frame_b);

	if (has_joint_id()) {
		b3Joint_SetCollideConnected(joint_id, !collision_disabled);
		if (force_threshold < FLT_MAX || torque_threshold < FLT_MAX) {
			set_event_thresholds(force_threshold, torque_threshold);
		}
		b3Joint_SetUserData(joint_id, this);
	}
}

void Box3DJointImpl3D::_destroy_joint_id() {
	if (has_joint_id()) {
		b3DestroyJoint(joint_id, true);
	}
	joint_id = b3_nullJointId;
	if (B3_IS_NON_NULL(world_body) && b3Body_IsValid(world_body)) {
		b3DestroyBody(world_body);
	}
	world_body = b3_nullBodyId;
}
