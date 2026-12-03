/**************************************************************************/
/*  floating_origin.h                                                     */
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

#pragma once

#include "core/templates/hash_set.h"
#include "scene/main/node.h"

class Node3D;
class Viewport;
class World3D;

// Opt-in origin rebasing for large worlds. Single precision floats lose millimeters 65 km from the
// origin and centimeters at 650 km, which shows up as jittering meshes, shadows and physics. While
// the tracked node (by default the active camera) is further than `threshold` from the origin, this
// node moves the whole 3D world back by an offset snapped to `snap`, then tells game code how far.
//
// A shift moves every root Node3D in the same World3D (so their children follow), re-places physics
// bodies through the PhysicsServer3D, keeps CPUParticles3D and WorldScape3D content in place, and
// resets temporal rendering history (TAA, SSR, volumetric fog) so the jump produces no motion
// vector spike. The offset is a multiple of `snap` (and of any alignment a handler asks for), so a target
// is only shifted once it is beyond both `threshold` and half that multiple from the origin.
//
// Nodes that keep their own large-world data can take part by providing two methods:
//   Vector3 get_origin_shift_alignment()  - world units the shift must be a multiple of, per axis (0 = any).
//   void apply_origin_shift(Vector3 shift) - called once per shift with the offset the world moved back by.
// Such nodes are not translated and their subtrees are skipped (WorldScape3D does this).
class FloatingOrigin : public Node {
	GDCLASS(FloatingOrigin, Node);

public:
	static constexpr const char *HANDLER_ALIGNMENT_METHOD = "get_origin_shift_alignment";
	static constexpr const char *HANDLER_SHIFT_METHOD = "apply_origin_shift";

private:
	bool enabled = true;
	NodePath target_path;
	real_t threshold = 4096.0;
	real_t snap = 1024.0;
	bool shift_vertical = false;
	bool reset_temporal_history_on_shift = true;
	bool restart_world_space_particles = true;

	Vector3 total_offset;
	int shift_count = 0;
	HashSet<RID> physics_bodies;

	struct ShiftContext;
	void _collect(Node *p_node, bool p_parent_moved, ShiftContext &r_context) const;
	Node3D *_get_target() const;
	Vector3 _get_shift_unit(const ShiftContext &p_context) const;
	Vector3 _compute_shift(const Vector3 &p_position, const Vector3 &p_unit) const;
	bool _apply_shift(const Vector3 &p_shift, ShiftContext &r_context);
	void _update_processing();

protected:
	void _notification(int p_what);
	static void _bind_methods();

public:
	void set_enabled(bool p_enabled);
	bool is_enabled() const { return enabled; }
	void set_target(const NodePath &p_path);
	NodePath get_target() const { return target_path; }
	void set_threshold(real_t p_threshold);
	real_t get_threshold() const { return threshold; }
	void set_snap(real_t p_snap);
	real_t get_snap() const { return snap; }
	void set_shift_vertical(bool p_enabled) { shift_vertical = p_enabled; }
	bool get_shift_vertical() const { return shift_vertical; }
	void set_reset_temporal_history(bool p_enabled) { reset_temporal_history_on_shift = p_enabled; }
	bool get_reset_temporal_history() const { return reset_temporal_history_on_shift; }
	void set_restart_world_space_particles(bool p_enabled) { restart_world_space_particles = p_enabled; }
	bool get_restart_world_space_particles() const { return restart_world_space_particles; }

	Vector3 get_total_offset() const { return total_offset; }
	int get_shift_count() const { return shift_count; }
	Vector3 to_absolute(const Vector3 &p_position) const { return p_position + total_offset; }
	Vector3 to_local(const Vector3 &p_absolute) const { return p_absolute - total_offset; }

	void add_physics_body(const RID &p_body);
	void remove_physics_body(const RID &p_body);

	// Moves the world back by `p_shift` regardless of the tracked node. Returns false if nothing was shifted.
	bool shift_origin(const Vector3 &p_shift);

	FloatingOrigin();
};
