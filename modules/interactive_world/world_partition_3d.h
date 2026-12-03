/**************************************************************************/
/*  world_partition_3d.h                                                  */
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
#include "core/templates/hash_map.h"
#include "scene/3d/node_3d.h"

// Cells contain local geometry centered on their integer grid coordinate. Assets remain
// paths until requested, so a world manifest does not retain every mesh and texture.
class WorldPartition3D : public Node3D {
	GDCLASS(WorldPartition3D, Node3D);
	struct Pending {
		Vector3i coordinate;
		String path;
		uint64_t generation;
	};
	Dictionary cells;
	HashMap<Vector3i, ObjectID> resident;
	Vector<Pending> pending;
	HashMap<Vector3i, uint64_t> retry_after;
	NodePath focus_path;
	Vector3i origin_cell;
	real_t cell_size = 128, activation_budget_ms = 2;
	int load_radius = 2, unload_radius = 3, max_resident = 128, max_requests = 4;
	bool enabled = true, editor_preview = false, rebase_origin = false;
	uint64_t generation = 0, last_scan = 0, candidate_checks = 0;
	double last_activation_ms = 0;
	Vector3i last_focus_cell = Vector3i(INT32_MAX, INT32_MAX, INT32_MAX);
	void update_streaming();
	void clear_resident();
	Vector3i coordinate_for(const Vector3 &p_local) const;
	Vector3 local_for(const Vector3i &p_coordinate) const;

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	void set_cells(const Dictionary &p_cells);
	Dictionary get_cells() const { return cells.duplicate(); }
	void set_focus_path(const NodePath &p_path) { focus_path = p_path; }
	NodePath get_focus_path() const { return focus_path; }
	void set_cell_size(real_t p_value);
	real_t get_cell_size() const { return cell_size; }
	void set_load_radius(int p_value) {
		load_radius = CLAMP(p_value, 0, 8);
		last_scan = 0;
	}
	int get_load_radius() const { return load_radius; }
	void set_unload_radius(int p_value) { unload_radius = CLAMP(p_value, 1, 12); }
	int get_unload_radius() const { return unload_radius; }
	void set_max_resident(int p_value) { max_resident = CLAMP(p_value, 1, 4096); }
	int get_max_resident() const { return max_resident; }
	void set_max_requests(int p_value) { max_requests = CLAMP(p_value, 1, 16); }
	int get_max_requests() const { return max_requests; }
	void set_activation_budget_ms(real_t p_value) { activation_budget_ms = CLAMP(p_value, 0.1, 16.0); }
	real_t get_activation_budget_ms() const { return activation_budget_ms; }
	void set_enabled(bool p_value) { enabled = p_value; }
	bool get_enabled() const { return enabled; }
	void set_editor_preview(bool p_value) { editor_preview = p_value; }
	bool get_editor_preview() const { return editor_preview; }
	void set_rebase_origin(bool p_value) { rebase_origin = p_value; }
	bool get_rebase_origin() const { return rebase_origin; }
	Dictionary get_streaming_stats() const;
	PackedFloat64Array get_world_position(const Vector3 &p_local) const;
	WorldPartition3D();
	~WorldPartition3D();
};
