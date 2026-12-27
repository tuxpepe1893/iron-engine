// State and results of the mapping editor's modal tools, kept apart from the viewport input so
// they can be tested without an editor.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (BevelTool.cs, BridgeTool.cs, EdgeCutTool*.cs, PolygonEditor.cs, WallEditor.cs, CableEditor.cs,
// PathExtrudeTool.cs, BlockEditor.cs, ObjectSelection.UI.cs MergeMeshesByEdge) and
// game/addons/tools/Code/Scene/SceneEditorMenus.cs (AlignToClosestNormal).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// A modal tool either edits an existing mesh (bevel, bridge, edge cut: the result is the original
// mesh with the operation applied, rebuilt from the original on every change so parameters can be
// tweaked before applying) or draws a new one (polygon, wall, cable, extrude along path: the
// result is a new mesh placed by get_result_transform()).

#pragma once

#include "scene/resources/3d/polygon_mesh.h"

class MappingModalTool {
public:
	enum Mode {
		MODE_NONE,
		MODE_BEVEL,
		MODE_BRIDGE,
		MODE_EDGE_CUT,
		MODE_POLYGON,
		MODE_WALL,
		MODE_CABLE,
		MODE_PATH_EXTRUDE,
		MODE_MIRROR, // Two points on a plane draw the line the mirror plane stands on.
	};

	// s&box WallEditor.WallAlignment: where the wall sits relative to the drawn line.
	enum WallAlignment {
		WALL_ALIGN_CENTER,
		WALL_ALIGN_INSIDE, // The line is the wall's inside face; the wall grows outward.
		WALL_ALIGN_OUTSIDE, // The line is the wall's outside face; the wall grows inward.
	};

	struct Settings {
		// Bevel (s&box BevelParameters). One segment is a chamfer.
		real_t bevel_width = 0.125;
		int bevel_segments = 1;
		bool bevel_measure_width = false;
		bool bevel_round = false;
		bool bevel_soft = false;
		// Bridge (s&box BridgeTool).
		int bridge_steps = 4;
		int bridge_twist = 0;
		real_t bridge_from_bend = 0;
		real_t bridge_to_bend = 0;
		// Polygon (s&box PolygonEditor).
		real_t polygon_height = 2;
		// Wall (s&box WallEditor).
		real_t wall_height = 3;
		real_t wall_thickness = 0.25;
		WallAlignment wall_alignment = WALL_ALIGN_CENTER;
		// Cable (s&box CableEditor).
		real_t cable_radius = 0.05;
		int cable_sides = 8;
		int cable_detail = 6;
		real_t cable_slack = 0;
		bool cable_caps = true;
		bool cable_offset_from_surface = true;
		// Material for new geometry.
		Ref<Material> material;
	};

	Settings settings;

private:
	Mode mode = MODE_NONE;
	Ref<PolygonMesh> original;
	Vector<Vector2i> edges;
	Vector<int> faces;
	Vector<Vector2i> bridge_a;
	Vector<Vector2i> bridge_b;
	bool loop_mode = false;
	Vector2i loop_edge = Vector2i(-1, -1);
	real_t loop_t = 0.5;
	// Points: mesh-local for the edge cut, world space for the drawing tools.
	Vector<Vector3> points;
	bool closed = false;
	Transform3D plane; // Drawing plane of the polygon and wall tools: origin on it, Y along its normal.
	Vector<Vector3> profile; // Extrude along path: world space profile.
	bool profile_closed = false;

	void reset();
	Vector<Vector2> plane_points() const;

public:
	Mode get_mode() const { return mode; }
	bool is_active() const { return mode != MODE_NONE; }
	// Bevel, bridge and edge cut change an existing mesh; the other tools create one.
	bool is_editing_mesh() const { return mode == MODE_BEVEL || mode == MODE_BRIDGE || mode == MODE_EDGE_CUT; }
	String get_title() const;
	String get_help() const;

	// Mesh tools. p_mesh is copied; the copy is what every rebuild starts from.
	bool begin_bevel(const Ref<PolygonMesh> &p_mesh, const Vector<Vector2i> &p_edges);
	// The edges must split into two groups (s&box FindOpenEdgeIslands).
	bool begin_bridge_edges(const Ref<PolygonMesh> &p_mesh, const Vector<Vector2i> &p_edges);
	bool begin_bridge_faces(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces);
	bool begin_edge_cut(const Ref<PolygonMesh> &p_mesh);
	// Drawing tools. p_plane: origin on the drawing plane, basis Y along its normal.
	void begin_polygon(const Transform3D &p_plane);
	void begin_wall(const Transform3D &p_plane);
	void begin_cable();
	void begin_mirror();
	// p_edges of p_mesh (placed by p_transform) form the profile: one chain or loop.
	bool begin_path_extrude(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector<Vector2i> &p_edges);
	void cancel() { reset(); }

	const Ref<PolygonMesh> &get_original() const { return original; }
	const Vector<Vector2i> &get_edges() const { return edges; }
	const Vector<Vector3> &get_profile() const { return profile; }
	const Transform3D &get_plane() const { return plane; }

	// Edge cut loop mode (s&box EdgeCutTool.LoopMode).
	void set_loop_mode(bool p_enabled);
	bool is_loop_mode() const { return loop_mode; }
	void set_loop_hover(const Vector2i &p_edge, real_t p_t);
	Vector<Vector3> get_loop_preview(bool *r_closed = nullptr) const;
	// Whether the edge cut can go from the last point to p_point (they must share a face).
	bool can_add_cut_point(const Vector3 &p_point) const;

	// Points. add_point() returns true when the point finished the shape: clicking the first point
	// of a polygon or of a wall with at least three points closes it.
	bool add_point(const Vector3 &p_point, real_t p_close_distance = 0.001);
	void remove_last_point();
	const Vector<Vector3> &get_points() const { return points; }
	bool is_closed() const { return closed; }

	bool can_apply() const;
	// Mesh tools: a copy of the original with the operation applied. Drawing tools: the new mesh in
	// the space of get_result_transform(). Null if there is nothing to build; r_error says why.
	Ref<PolygonMesh> build(String *r_error = nullptr, Vector<Vector2i> *r_new_edges = nullptr, Vector<int> *r_new_faces = nullptr) const;
	Transform3D get_result_transform() const;
	String get_result_name() const;

	// Mirror tool (s&box MirrorTool). p_up is the normal of the surface the line is drawn on; the
	// mirror plane contains the line and p_up.
	void set_mirror_normal(const Vector3 &p_up) { plane.basis.set_column(1, p_up.normalized()); }
	Vector3 get_mirror_normal() const { return plane.basis.get_column(1); }
	// False when the two points coincide.
	static bool get_mirror_plane(const Vector3 &p_up, const Vector3 &p_a, const Vector3 &p_b, Plane &r_plane);
	// Where a node at p_world ends up when mirrored across p_plane, as a proper rotation: the
	// reflected transform is p_world turned by a flip of its local X axis, so the node's mesh must
	// also be flipped along X (PolygonMesh::apply_transform with scale -1 on X).
	static Transform3D mirror_transform(const Transform3D &p_world, const Plane &p_plane);

	// Path of the cable through the points, in world space (for previews).
	Vector<Vector3> get_cable_path() const;

	// Block tool adjust stage (s&box BlockEditor resize handles): move face p_face (0 -X, 1 +X,
	// 2 -Y, 3 +Y, 4 -Z, 5 +Z) of p_box to p_coordinate along its axis, keeping at least p_min_size.
	static AABB resize_box(const AABB &p_box, int p_face, real_t p_coordinate, real_t p_min_size = 0.001);
	static Vector3 get_box_face_center(const AABB &p_box, int p_face);
	// Merge meshes by edge (s&box MergeMeshesByEdge): groups of meshes that touch, transitively,
	// where a vertex of one lies within p_threshold of a vertex of another. Only groups of two or
	// more are returned, each sorted, ordered by their first index.
	static Vector<Vector<int>> find_touching_groups(const Vector<Ref<PolygonMesh>> &p_meshes, const Vector<Transform3D> &p_transforms, real_t p_threshold = 0.01);
	// Align to closest normal (s&box AlignToClosestNormal): turn p_basis so its up axis follows
	// p_normal, keeping its forward direction as far as possible and its scale.
	static Basis align_to_normal(const Basis &p_basis, const Vector3 &p_normal);
	// Rotate p_transform about p_pivot by p_degrees around p_axis (rotate and rotate-duplicate).
	static Transform3D rotate_about(const Transform3D &p_transform, const Vector3 &p_pivot, const Vector3 &p_axis, real_t p_degrees);
};
