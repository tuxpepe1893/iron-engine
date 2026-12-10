// Screen-space element selection for the mapping editor: lasso and box selection with an
// optional occlusion test and partial selection.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/SelectionTool.cs
// (LassoSelection, IsVertexOccluded) and game/addons/tools/Code/Scene/Tools/EditorTool.cs
// (IsPointInLasso, ApplyDragSelection).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "core/math/projection.h"
#include "core/math/transform_3d.h"
#include "core/templates/hash_set.h"
#include "scene/resources/3d/polygon_mesh.h"

class Camera3D;

// What Camera3D::unproject_position computes, without needing the camera in a tree.
struct MappingScreenProjection {
	Transform3D camera; // Camera3D::get_camera_transform().
	Projection projection; // Camera3D::get_camera_projection().
	Size2 viewport_size;
	bool orthogonal = false;

	static MappingScreenProjection from_camera(const Camera3D *p_camera);
	Vector3 get_forward() const { return -camera.basis.get_column(2).normalized(); }
	// False when the point is not in front of the camera.
	bool project(const Vector3 &p_world, Vector2 &r_screen) const;
	// Where the view ray to a world point starts (the eye, or the near plane for orthogonal views).
	Vector3 get_ray_origin(const Vector3 &p_world) const;
};

class MappingSelection {
public:
	enum ElementKind {
		ELEMENT_VERTICES,
		ELEMENT_EDGES,
		ELEMENT_FACES,
	};

	// Even-odd test against a closed polygon (s&box EditorTool.IsPointInLasso).
	static bool is_point_in_polygon(const Vector2 &p_point, const Vector<Vector2> &p_polygon);
	// True when other faces of the mesh hide the world point from the camera (s&box IsVertexOccluded).
	static bool is_occluded(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_mesh_transform, const MappingScreenProjection &p_view, const Vector3 &p_world, const HashSet<int> *p_hidden_faces = nullptr);

	// Element ids (vertex, edge index into get_edges(), or face) inside the screen polygon. With
	// p_partial, an edge or face is selected when any of its vertices is inside, else when all are.
	// Without p_through, occluded vertices count as outside (s&box SelectionTool.LassoSelection).
	static Vector<int> select_in_polygon(const Ref<PolygonMesh> &p_mesh, ElementKind p_kind, const Transform3D &p_mesh_transform, const MappingScreenProjection &p_view, const Vector<Vector2> &p_polygon, bool p_partial, bool p_through, const HashSet<int> *p_hidden_faces = nullptr);
	// The same rules for a box selection given as frustum planes (world space).
	static Vector<int> select_in_frustum(const Ref<PolygonMesh> &p_mesh, ElementKind p_kind, const Transform3D &p_mesh_transform, const MappingScreenProjection &p_view, const Vector<Plane> &p_frustum, bool p_partial, bool p_through, const HashSet<int> *p_hidden_faces = nullptr);

	// Drops the ids whose faces are all hidden (s&box SelectionTool.IsSelectableElement): a face is
	// hidden itself, an edge or vertex when every face using it is.
	static Vector<int> remove_hidden(const Ref<PolygonMesh> &p_mesh, ElementKind p_kind, const Vector<int> &p_ids, const HashSet<int> *p_hidden_faces);

	// s&box EditorTool.ApplyDragSelection: p_remove takes the inside elements out of the selection,
	// p_add keeps the rest of it, otherwise the inside elements replace it.
	static Vector<int> apply_drag_selection(const Vector<int> &p_current, const Vector<int> &p_inside, bool p_add, bool p_remove);

	// Select similar. Faces: every face with as many corners as one of p_faces and an area within
	// p_tolerance (a fraction) of it, that also has the same normal when p_same_normal and the same
	// material when p_same_material is set. Meshes: the topology key of s&box ObjectSelection.GetTopology,
	// the counts of vertices, edges and faces; meshes with equal keys are similar.
	static Vector<int> find_similar_faces(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces, real_t p_tolerance = 0.01, const HashSet<int> *p_hidden_faces = nullptr, bool p_same_normal = false, bool p_same_material = false);
	static Vector3i get_topology_key(const Ref<PolygonMesh> &p_mesh);
};
