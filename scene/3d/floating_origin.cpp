/**************************************************************************/
/*  floating_origin.cpp                                                   */
/**************************************************************************/
/*                         This file is part of:                          */
/*                              IRON ENGINE                               */
/*               https://github.com/tuxpepe1893/iron-engine               */
/**************************************************************************/
/* Copyright (c) 2026-present David Tatikashvili and                      */
/*                           Iron Engine contributors (see AUTHORS.md).   */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/

#include "floating_origin.h"

#include "core/config/engine.h"
#include "core/object/class_db.h"
#include "core/templates/local_vector.h"
#include "scene/3d/camera_3d.h"
#include "scene/3d/cpu_particles_3d.h"
#include "scene/3d/gpu_particles_3d.h"
#include "scene/main/scene_tree.h"
#include "scene/main/viewport.h"
#include "scene/main/window.h"
#include "scene/resources/3d/world_3d.h"

#ifndef PHYSICS_3D_DISABLED
#include "scene/3d/physics/area_3d.h"
#include "scene/3d/physics/collision_object_3d.h"
#include "servers/physics_3d/physics_server_3d.h"
#endif

struct FloatingOrigin::ShiftContext {
	Ref<World3D> world;
	Vector<Node3D *> roots; // Nodes whose global transform is moved; their children follow.
	Vector<Node3D *> handlers; // Nodes that shift their own large-world data.
	Vector<CPUParticles3D *> cpu_particles;
	Vector<GPUParticles3D *> gpu_particles;
	Vector<Viewport *> viewports;
#ifndef PHYSICS_3D_DISABLED
	Vector<CollisionObject3D *> bodies;
#endif
};

static int64_t _greatest_common_divisor(int64_t p_a, int64_t p_b) {
	while (p_b != 0) {
		int64_t remainder = p_a % p_b;
		p_a = p_b;
		p_b = remainder;
	}
	return p_a;
}

// Least common multiple of two lengths, to a millimeter. A length of zero places no constraint.
static real_t _least_common_multiple(real_t p_a, real_t p_b) {
	if (p_a <= 0) {
		return p_b;
	}
	if (p_b <= 0) {
		return p_a;
	}
	int64_t a = int64_t(Math::round(p_a * 1000.0));
	int64_t b = int64_t(Math::round(p_b * 1000.0));
	if (a <= 0 || b <= 0) {
		return MAX(p_a, p_b);
	}
	return real_t(a / _greatest_common_divisor(a, b) * b) / 1000.0;
}

void FloatingOrigin::_collect(Node *p_node, bool p_parent_moved, ShiftContext &r_context) const {
	Viewport *viewport = Object::cast_to<Viewport>(p_node);
	if (viewport) {
		if (viewport->find_world_3d() != r_context.world) {
			return; // A SubViewport with its own World3D is a separate world.
		}
		r_context.viewports.push_back(viewport);
	}

	bool moved = false;
	Node3D *node_3d = Object::cast_to<Node3D>(p_node);
	if (node_3d) {
		if (node_3d->has_method(HANDLER_SHIFT_METHOD) && node_3d->has_method(HANDLER_ALIGNMENT_METHOD)) {
			r_context.handlers.push_back(node_3d);
			return;
		}
		// A Node3D follows its parent only when the parent is itself a Node3D that moved.
		if (node_3d->is_set_as_top_level() || !p_parent_moved) {
			r_context.roots.push_back(node_3d);
		}
		moved = true;
		if (CPUParticles3D *cpu = Object::cast_to<CPUParticles3D>(node_3d)) {
			r_context.cpu_particles.push_back(cpu);
		} else if (GPUParticles3D *gpu = Object::cast_to<GPUParticles3D>(node_3d)) {
			r_context.gpu_particles.push_back(gpu);
		}
#ifndef PHYSICS_3D_DISABLED
		if (CollisionObject3D *body = Object::cast_to<CollisionObject3D>(node_3d)) {
			r_context.bodies.push_back(body);
		}
#endif
	}

	for (int i = 0; i < p_node->get_child_count(); i++) {
		_collect(p_node->get_child(i), moved, r_context);
	}
}

Node3D *FloatingOrigin::_get_target() const {
	if (!target_path.is_empty()) {
		return Object::cast_to<Node3D>(get_node_or_null(target_path));
	}
	Viewport *viewport = get_viewport();
	return viewport ? viewport->get_camera_3d() : nullptr;
}

Vector3 FloatingOrigin::_get_shift_unit(const ShiftContext &p_context) const {
	Vector3 unit(snap, snap, snap);
	for (Node3D *handler : p_context.handlers) {
		Vector3 alignment = handler->call(HANDLER_ALIGNMENT_METHOD);
		for (int axis = 0; axis < 3; axis++) {
			unit[axis] = _least_common_multiple(unit[axis], Math::abs(alignment[axis]));
		}
	}
	if (!shift_vertical) {
		unit.y = 0;
	}
	return unit;
}

Vector3 FloatingOrigin::_compute_shift(const Vector3 &p_position, const Vector3 &p_unit) const {
	Vector3 position = p_position;
	if (!shift_vertical) {
		position.y = 0;
	}
	Vector3 shift;
	for (int axis = 0; axis < 3; axis++) {
		if (p_unit[axis] <= 0) {
			shift[axis] = position[axis];
		} else if (Math::abs(position[axis]) > 0.5 * p_unit[axis]) {
			// Nearest multiple of the unit. The target ends up within half a unit of the origin, so it is
			// never shifted back again, however small the threshold is.
			shift[axis] = Math::round(position[axis] / p_unit[axis]) * p_unit[axis];
		}
	}
	return shift;
}

#ifndef PHYSICS_3D_DISABLED
// Moves a body to `p_transform` without turning the jump into motion.
static void _teleport_body(PhysicsServer3D *p_physics, const RID &p_body, const Transform3D &p_transform) {
	if (p_physics->body_get_mode(p_body) == PS3DE::BODY_MODE_KINEMATIC) {
		// Backends such as Box3D treat a transform written to a kinematic body as a target to reach within
		// the next step, which gives it (and anything it carries) an enormous velocity. Changing the mode
		// makes the write a plain placement.
		p_physics->body_set_mode(p_body, PS3DE::BODY_MODE_STATIC);
		p_physics->body_set_state(p_body, PS3DE::BODY_STATE_TRANSFORM, p_transform);
		p_physics->body_set_mode(p_body, PS3DE::BODY_MODE_KINEMATIC);
	} else {
		p_physics->body_set_state(p_body, PS3DE::BODY_STATE_TRANSFORM, p_transform);
	}
}
#endif

bool FloatingOrigin::_apply_shift(const Vector3 &p_shift, ShiftContext &r_context) {
#ifndef PHYSICS_3D_DISABLED
	// A body's node transform lags the simulation by up to a step (it is refreshed when the physics server
	// flushes), so moving the node and copying its transform to the server would throw that step away.
	// Read where the server has each body now, before the nodes move.
	struct BodyState {
		RID rid;
		bool is_area = false;
		Transform3D transform;
	};
	LocalVector<BodyState> body_states;
	PhysicsServer3D *physics = PhysicsServer3D::get_singleton();
	if (physics) {
		HashSet<RID> node_rids;
		for (CollisionObject3D *object : r_context.bodies) {
			RID rid = object->get_rid();
			if (!rid.is_valid()) {
				continue;
			}
			node_rids.insert(rid);
			BodyState state;
			state.rid = rid;
			state.is_area = Object::cast_to<Area3D>(object) != nullptr;
			if (state.is_area) {
				state.transform = object->get_global_transform();
			} else {
				state.transform = physics->body_get_state(rid, PS3DE::BODY_STATE_TRANSFORM);
			}
			body_states.push_back(state);
		}
		for (const RID &rid : physics_bodies) {
			if (node_rids.has(rid)) {
				continue; // A node's body registered by hand would otherwise be shifted twice.
			}
			BodyState state;
			state.rid = rid;
			state.transform = physics->body_get_state(rid, PS3DE::BODY_STATE_TRANSFORM);
			body_states.push_back(state);
		}
	}
#endif

	for (Node3D *root : r_context.roots) {
		Transform3D transform = root->get_global_transform();
		transform.origin -= p_shift;
		root->set_global_transform(transform);
	}

#ifndef PHYSICS_3D_DISABLED
	// Transform notifications are queued, and writing the moved nodes' stale transforms to the server is part
	// of them. Deliver them now so the shifted server state below is what remains.
	get_tree()->flush_transform_notifications();
	// Replace those stale transforms with the shifted server state.
	for (BodyState &state : body_states) {
		state.transform.origin -= p_shift;
		if (state.is_area) {
			physics->area_set_transform(state.rid, state.transform);
		} else {
			_teleport_body(physics, state.rid, state.transform);
		}
	}
#endif

	for (CPUParticles3D *particles : r_context.cpu_particles) {
		if (!particles->get_use_local_coordinates()) {
			particles->translate_world_particles(-p_shift);
		}
	}
	if (restart_world_space_particles) {
		for (GPUParticles3D *particles : r_context.gpu_particles) {
			if (!particles->get_use_local_coordinates()) {
				particles->restart(true);
			}
		}
	}

	for (Node3D *handler : r_context.handlers) {
		handler->call(HANDLER_SHIFT_METHOD, p_shift);
	}

	for (Node3D *root : r_context.roots) {
		root->reset_physics_interpolation();
	}
	if (reset_temporal_history_on_shift) {
		for (Viewport *viewport : r_context.viewports) {
			viewport->reset_temporal_history();
		}
	}

	total_offset += p_shift;
	shift_count++;
	emit_signal(SNAME("origin_shifted"), p_shift);
	return true;
}

bool FloatingOrigin::shift_origin(const Vector3 &p_shift) {
	ERR_FAIL_COND_V(!is_inside_tree(), false);
	ERR_FAIL_COND_V_MSG(!p_shift.is_finite(), false, "The origin shift must be finite.");
	if (p_shift == Vector3()) {
		return false;
	}
	ShiftContext context;
	context.world = get_viewport()->find_world_3d();
	ERR_FAIL_COND_V(context.world.is_null(), false);
	_collect(get_tree()->get_root(), false, context);
	// A node that re-addresses its own data (WorldScape3D) can only follow whole multiples of its alignment.
	// Moving everything else by a different amount would silently misalign it, so refuse instead.
	for (Node3D *handler : context.handlers) {
		Vector3 alignment = handler->call(HANDLER_ALIGNMENT_METHOD);
		for (int axis = 0; axis < 3; axis++) {
			real_t unit = Math::abs(alignment[axis]);
			if (unit > 0 && Math::abs(p_shift[axis] - Math::round(p_shift[axis] / unit) * unit) > 0.001) {
				ERR_FAIL_V_MSG(false, vformat("The origin shift %s is not a multiple of %s, which %s needs.", p_shift, alignment, handler->get_path()));
			}
		}
	}
	return _apply_shift(p_shift, context);
}

void FloatingOrigin::add_physics_body(const RID &p_body) {
	ERR_FAIL_COND(!p_body.is_valid());
	physics_bodies.insert(p_body);
}

void FloatingOrigin::remove_physics_body(const RID &p_body) {
	physics_bodies.erase(p_body);
}

void FloatingOrigin::set_enabled(bool p_enabled) {
	enabled = p_enabled;
	_update_processing();
}

void FloatingOrigin::set_target(const NodePath &p_path) {
	target_path = p_path;
}

void FloatingOrigin::set_threshold(real_t p_threshold) {
	threshold = MAX(p_threshold, real_t(1));
}

void FloatingOrigin::set_snap(real_t p_snap) {
	snap = MAX(p_snap, real_t(0));
}

void FloatingOrigin::_update_processing() {
	set_process(enabled && is_inside_tree() && !Engine::get_singleton()->is_editor_hint());
}

void FloatingOrigin::_notification(int p_what) {
	switch (p_what) {
		case NOTIFICATION_ENTER_TREE: {
			_update_processing();
		} break;

		case NOTIFICATION_PROCESS: {
			Node3D *target = _get_target();
			if (!target || !target->is_inside_tree()) {
				return;
			}
			Vector3 position = target->get_global_position();
			if (!shift_vertical) {
				position.y = 0;
			}
			if (position.length_squared() <= threshold * threshold) {
				return;
			}
			ShiftContext context;
			context.world = get_viewport()->find_world_3d();
			if (context.world.is_null()) {
				return;
			}
			// A target in another world, or one that handles its own shift, would never move closer to the origin.
			if (target->get_world_3d() != context.world || (target->has_method(HANDLER_SHIFT_METHOD) && target->has_method(HANDLER_ALIGNMENT_METHOD))) {
				return;
			}
			_collect(get_tree()->get_root(), false, context);
			Vector3 shift = _compute_shift(target->get_global_position(), _get_shift_unit(context));
			if (shift != Vector3()) {
				_apply_shift(shift, context);
			}
		} break;
	}
}

void FloatingOrigin::_bind_methods() {
	ClassDB::bind_method(D_METHOD("set_enabled", "enabled"), &FloatingOrigin::set_enabled);
	ClassDB::bind_method(D_METHOD("is_enabled"), &FloatingOrigin::is_enabled);
	ClassDB::bind_method(D_METHOD("set_target", "target"), &FloatingOrigin::set_target);
	ClassDB::bind_method(D_METHOD("get_target"), &FloatingOrigin::get_target);
	ClassDB::bind_method(D_METHOD("set_threshold", "threshold"), &FloatingOrigin::set_threshold);
	ClassDB::bind_method(D_METHOD("get_threshold"), &FloatingOrigin::get_threshold);
	ClassDB::bind_method(D_METHOD("set_snap", "snap"), &FloatingOrigin::set_snap);
	ClassDB::bind_method(D_METHOD("get_snap"), &FloatingOrigin::get_snap);
	ClassDB::bind_method(D_METHOD("set_shift_vertical", "enabled"), &FloatingOrigin::set_shift_vertical);
	ClassDB::bind_method(D_METHOD("get_shift_vertical"), &FloatingOrigin::get_shift_vertical);
	ClassDB::bind_method(D_METHOD("set_reset_temporal_history", "enabled"), &FloatingOrigin::set_reset_temporal_history);
	ClassDB::bind_method(D_METHOD("get_reset_temporal_history"), &FloatingOrigin::get_reset_temporal_history);
	ClassDB::bind_method(D_METHOD("set_restart_world_space_particles", "enabled"), &FloatingOrigin::set_restart_world_space_particles);
	ClassDB::bind_method(D_METHOD("get_restart_world_space_particles"), &FloatingOrigin::get_restart_world_space_particles);

	ClassDB::bind_method(D_METHOD("get_total_offset"), &FloatingOrigin::get_total_offset);
	ClassDB::bind_method(D_METHOD("get_shift_count"), &FloatingOrigin::get_shift_count);
	ClassDB::bind_method(D_METHOD("to_absolute", "position"), &FloatingOrigin::to_absolute);
	ClassDB::bind_method(D_METHOD("to_local", "absolute"), &FloatingOrigin::to_local);
	ClassDB::bind_method(D_METHOD("add_physics_body", "body"), &FloatingOrigin::add_physics_body);
	ClassDB::bind_method(D_METHOD("remove_physics_body", "body"), &FloatingOrigin::remove_physics_body);
	ClassDB::bind_method(D_METHOD("shift_origin", "shift"), &FloatingOrigin::shift_origin);

	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "enabled"), "set_enabled", "is_enabled");
	ADD_PROPERTY(PropertyInfo(Variant::NODE_PATH, "target", PROPERTY_HINT_NODE_PATH_VALID_TYPES, "Node3D"), "set_target", "get_target");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "threshold", PROPERTY_HINT_RANGE, "1,1000000,1,or_greater,suffix:m"), "set_threshold", "get_threshold");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "snap", PROPERTY_HINT_RANGE, "0,100000,1,or_greater,suffix:m"), "set_snap", "get_snap");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "shift_vertical"), "set_shift_vertical", "get_shift_vertical");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "reset_temporal_history"), "set_reset_temporal_history", "get_reset_temporal_history");
	ADD_PROPERTY(PropertyInfo(Variant::BOOL, "restart_world_space_particles"), "set_restart_world_space_particles", "get_restart_world_space_particles");

	ADD_SIGNAL(MethodInfo("origin_shifted", PropertyInfo(Variant::VECTOR3, "shift")));
}

FloatingOrigin::FloatingOrigin() {
	// Run after nodes that move the camera in the same frame.
	set_process_priority(1000);
}
