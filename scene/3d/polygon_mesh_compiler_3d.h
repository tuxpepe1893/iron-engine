/**************************************************************************/
/*  polygon_mesh_compiler_3d.h                                            */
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

// PolygonMeshCompiler3D: compiles the PolygonMeshInstance3D nodes below it into chunked
// static geometry, the way a Hammer map compile merges brushes into world geometry.
//
// Sources stay editable nodes. When the compiler is active (in the game, or in the editor
// with compile_in_editor) each source stops rendering and colliding on its own; the compiler
// merges them into one render instance per chunk (one surface per material) and one static
// body per chunk and collision layer set. Hide-in-game sources keep their collision but are
// left out of the render chunks. Chunks carry lightmap UV2 when every source in them has it
// (PolygonMesh.generate_lightmap_uv2()); each source gets a tile of the chunk's lightmap. This build
// renders no lightmaps, the UV2 is only kept as data for external tooling (get_bake_meshes()).

#include "core/templates/local_vector.h"
#include "scene/3d/node_3d.h"
#include "scene/resources/mesh.h"

class PolygonMeshInstance3D;
#ifndef PHYSICS_3D_DISABLED
class Shape3D;
#endif // PHYSICS_3D_DISABLED

class PolygonMeshCompiler3D : public Node3D {
	GDCLASS(PolygonMeshCompiler3D, Node3D);

	struct Chunk {
		Vector3i cell;
		Ref<ArrayMesh> mesh;
		RID instance;
		int source_count = 0;
	};

#ifndef PHYSICS_3D_DISABLED
	struct Body {
		RID rid;
		Vector<Ref<Shape3D>> shapes;
	};
#endif // PHYSICS_3D_DISABLED

	real_t chunk_size = 32.0;
	bool compile_in_editor = false;
	bool lightmap_uv2 = true;

	bool compiled = false;
	bool compile_queued = false;
	LocalVector<Chunk> chunks;
	LocalVector<ObjectID> sources;
#ifndef PHYSICS_3D_DISABLED
	LocalVector<Body> bodies;
#endif // PHYSICS_3D_DISABLED

	void _gather_sources(Node *p_node, LocalVector<PolygonMeshInstance3D *> &r_sources) const;
	void _free_output();
	void _update_transforms();
	void _update_visibility();
	void _deferred_compile();

protected:
	void _notification(int p_what);
	static void _bind_methods();

public:
	// True when the compiler replaces its sources in this context (always in the game).
	bool is_active() const;

	void set_chunk_size(real_t p_size);
	real_t get_chunk_size() const { return chunk_size; }
	void set_compile_in_editor(bool p_enable);
	bool is_compile_in_editor() const { return compile_in_editor; }
	void set_lightmap_uv2(bool p_enable);
	bool get_lightmap_uv2() const { return lightmap_uv2; }

	// Rebuild the chunks from the current sources now. Works whether or not the compiler is
	// active (scripts and LightmapGI may compile in the editor).
	void compile();
	// Release the sources back to rendering and colliding on their own.
	void clear();
	bool is_compiled() const { return compiled; }
	// Recompile at the end of the frame when compiled (sources call this when they change).
	void queue_compile();

	int get_chunk_count() const { return chunks.size(); }
	Ref<ArrayMesh> get_chunk_mesh(int p_index) const;
	Vector3i get_chunk_cell(int p_index) const;
	RID get_chunk_instance(int p_index) const;
	int get_body_count() const;
	RID get_body(int p_index) const;
	TypedArray<Node> get_sources() const;

	// Chunk meshes for external lightmappers (same contract as GridMap).
	Array get_bake_meshes();
	RID get_bake_mesh_instance(int p_index);

	PackedStringArray get_configuration_warnings() const override;

	PolygonMeshCompiler3D();
	~PolygonMeshCompiler3D();
};
