// PolygonMeshInstance3D: renders and collides an editable PolygonMesh (level geometry).
//
// Behaviour follows s&box MeshComponent (Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/MeshComponent.cs): the polygon mesh is the
// saved source, the render mesh and the static collision are rebuilt from it when it
// changes, in the editor, at runtime and in exported games.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "core/templates/hash_set.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/resources/3d/polygon_mesh.h"

#ifndef PHYSICS_3D_DISABLED
class Shape3D;
#endif // PHYSICS_3D_DISABLED

class PolygonMeshCompiler3D;

class PolygonMeshInstance3D : public MeshInstance3D {
	GDCLASS(PolygonMeshInstance3D, MeshInstance3D);

public:
	enum CollisionType {
		COLLISION_NONE,
		COLLISION_MESH, // Concave triangle mesh, s&box CollisionType.Mesh.
		COLLISION_HULL, // Convex hull of the vertices, s&box CollisionType.Hull.
	};

private:
	Ref<PolygonMesh> polygon_mesh;
	Ref<ArrayMesh> baked_mesh;
	Ref<Material> default_material;
	CollisionType collision_type = COLLISION_MESH;
	Color tint = Color(1, 1, 1, 1);
	bool hide_in_game = false;
	ObjectID compiler; // PolygonMeshCompiler3D that renders and collides this mesh, if any.
	bool rebuild_queued = false;
	bool dirty = true;
	// Faces hidden while editing (editor only, not saved, still collide).
	HashSet<int> editor_hidden_faces;

#ifndef PHYSICS_3D_DISABLED
	uint32_t collision_layer = 1;
	uint32_t collision_mask = 1;
	real_t collision_priority = 1.0;
	RID body;
	Ref<Shape3D> collision_shape;
	void _create_body();
	void _free_body();
	void _update_collision();
#endif // PHYSICS_3D_DISABLED

	static Ref<Material> fallback_material;

	void _polygon_mesh_changed();
	void _queue_rebuild();
	PolygonMeshCompiler3D *_find_compiler() const;
	void _notify_compiler();

protected:
	void _notification(int p_what);
	void _validate_property(PropertyInfo &p_property) const;
	static void _bind_methods();

public:
	static Ref<Material> get_fallback_material();
	static void cleanup_fallback_material();

	void set_polygon_mesh(const Ref<PolygonMesh> &p_mesh);
	Ref<PolygonMesh> get_polygon_mesh() const { return polygon_mesh; }

	// Used for faces without a material. Null uses a neutral grid material.
	void set_default_material(const Ref<Material> &p_material);
	Ref<Material> get_default_material() const { return default_material; }

	void set_collision_type(CollisionType p_type);
	CollisionType get_collision_type() const { return collision_type; }

	// Multiplies the vertex colors (s&box MeshComponent Color, shown as Tint).
	void set_tint(const Color &p_tint);
	Color get_tint() const { return tint; }

	// Editor-only geometry such as clip or trigger brushes (s&box MeshComponent HideInGame):
	// renders in the editor, not in the game, and keeps its collision. Hidden meshes are left
	// out of lightmap bakes.
	void set_hide_in_game(bool p_hide);
	bool is_hide_in_game() const { return hide_in_game; }

	// Set by PolygonMeshCompiler3D: while compiled, the compiler renders and collides the mesh.
	void _set_compiler(PolygonMeshCompiler3D *p_compiler);
	PolygonMeshCompiler3D *get_compiler() const;
	bool is_compiled() const { return compiler.is_valid(); }

#ifndef PHYSICS_3D_DISABLED
	void set_collision_layer(uint32_t p_layer);
	uint32_t get_collision_layer() const { return collision_layer; }
	void set_collision_mask(uint32_t p_mask);
	uint32_t get_collision_mask() const { return collision_mask; }
	void set_collision_layer_value(int p_layer_number, bool p_value);
	bool get_collision_layer_value(int p_layer_number) const;
	void set_collision_mask_value(int p_layer_number, bool p_value);
	bool get_collision_mask_value(int p_layer_number) const;
	void set_collision_priority(real_t p_priority);
	real_t get_collision_priority() const { return collision_priority; }
	RID get_collision_rid() const { return body; }
	Ref<Shape3D> get_collision_shape() const { return collision_shape; }
#endif // PHYSICS_3D_DISABLED

	// Faces left out of the render mesh while editing. Not saved; collision keeps them.
	void set_editor_hidden_faces(const PackedInt32Array &p_faces);
	PackedInt32Array get_editor_hidden_faces() const;

	// Rebuild the render mesh and collision now instead of at the end of the frame.
	void rebuild();
	Ref<ArrayMesh> get_baked_mesh() const { return baked_mesh; }

	// Creates ordinary nodes (MeshInstance3D and StaticBody3D) that no longer depend on the
	// polygon mesh, for export pipelines that want plain geometry. The caller owns the result.
	Node3D *create_baked_node() const;

	PolygonMeshInstance3D();
	~PolygonMeshInstance3D();
};

VARIANT_ENUM_CAST(PolygonMeshInstance3D::CollisionType);
