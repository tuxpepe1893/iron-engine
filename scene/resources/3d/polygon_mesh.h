// PolygonMesh: editable polygon mesh for Hammer-style level mapping.
//
// Portions of the data model and of the geometry and texturing operations are ported
// from s&box, Facepunch/sbox-public engine/Sandbox.Engine/Scene/Components/Mesh/
// (PolygonMesh*.cs, HalfEdgeMesh/*.cs) and game/addons/tools/Code/MeshEditor/Primitives/.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// s&box keeps a half-edge topology. Iron stores the same per-element streams in a
// face-vertex form (polygons as corner loops), which serializes as packed arrays and
// derives half-edge adjacency on demand. A half-edge is a face corner: corner i of a
// face runs from corners[i].vertex to corners[i + 1].vertex. Per-corner data (texture
// coordinates, vertex colors, blend weights, edge smoothing) matches s&box's
// HalfEdgeData streams; per-face data (material) matches its FaceData streams.

#pragma once

#include "core/io/resource.h"
#include "core/math/aabb.h"
#include "core/math/plane.h"
#include "core/math/transform_3d.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"
#include "core/variant/typed_array.h"
#include "scene/resources/material.h"
#include "scene/resources/mesh.h"

#ifndef PHYSICS_3D_DISABLED
class BoxShape3D;
class ConcavePolygonShape3D;
class ConvexPolygonShape3D;
class Shape3D;
#endif // PHYSICS_3D_DISABLED

class PolygonMesh : public Resource {
	GDCLASS(PolygonMesh, Resource);

public:
	static constexpr int DATA_VERSION = 1;
	// Meters per texel, so a 512 pixel texture covers 2 m. s&box uses 0.25 inch per texel.
	static constexpr real_t DEFAULT_TEXTURE_SCALE = 1.0 / 256.0;
	static constexpr int DEFAULT_TEXTURE_SIZE = 512;

	enum EdgeSmoothing {
		EDGE_SMOOTHING_DEFAULT, // Smooth when the dihedral angle is below smoothing_angle.
		EDGE_SMOOTHING_HARD,
		EDGE_SMOOTHING_SOFT,
	};

	enum TextureJustify {
		TEXTURE_JUSTIFY_FIT,
		TEXTURE_JUSTIFY_LEFT,
		TEXTURE_JUSTIFY_RIGHT,
		TEXTURE_JUSTIFY_TOP,
		TEXTURE_JUSTIFY_BOTTOM,
		TEXTURE_JUSTIFY_CENTER,
	};

	enum ClipKeep {
		CLIP_KEEP_FRONT, // Keep geometry on the side the plane normal points to.
		CLIP_KEEP_BACK,
		CLIP_KEEP_BOTH, // Split along the plane, keep both halves.
	};

	enum BooleanOperation {
		BOOLEAN_UNION,
		BOOLEAN_SUBTRACT,
		BOOLEAN_INTERSECT,
	};

	enum MergeTarget {
		MERGE_TARGET_CENTER,
		MERGE_TARGET_FIRST,
		MERGE_TARGET_LAST,
	};

	// Result of checking whether vertices can be joined by a path of new edges across faces
	// (s&box PolygonMesh.ConnectVerticesResult).
	enum ConnectVerticesResult {
		CONNECT_SUCCESS, // The path would create at least one new edge.
		CONNECT_ALREADY_CONNECTED, // Every step of the path already exists.
		CONNECT_INVALID_VERTICES, // Fewer than two vertices, an invalid index or a repeated vertex.
		CONNECT_NO_SHARED_FACE, // No continuous face path runs between two consecutive vertices.
	};

	enum BevelShape {
		BEVEL_SHAPE_LINEAR,
		BEVEL_SHAPE_ROUND,
	};

	// How texture_map_to_rect lays the faces out before fitting them into the rectangle
	// (s&box RectEditor MappingMode, the Fast Texture Tool).
	enum FastTextureMapping {
		FAST_TEXTURE_UNWRAP_SQUARE, // Unfold across shared edges; quads stay rectangular.
		FAST_TEXTURE_UNWRAP_CONFORMING, // Unfold across shared edges keeping shapes and angles.
		FAST_TEXTURE_PLANAR, // Project onto the given axes (the view).
		FAST_TEXTURE_USE_EXISTING, // Keep the current UV layout.
	};

	enum FastTextureFlags {
		FAST_TEXTURE_ALIGN_V = 1, // Turn the layout a quarter turn so the alignment edge runs along V.
		FAST_TEXTURE_FLIP_HORIZONTAL = 2,
		FAST_TEXTURE_FLIP_VERTICAL = 4,
	};

	// Material metadata holding authored hotspot rectangles (Array of Rect2 in 0-1 UV space).
	static constexpr const char *HOTSPOT_RECTS_META = "hotspot_rects";

	struct Corner {
		int vertex = -1;
		Vector2 uv; // Normalized texture coordinates (s&box TextureCoord).
		Color color = Color(1, 1, 1, 1); // Vertex paint (s&box Colors).
		Color blend = Color(1, 0, 0, 0); // Material blend weights (s&box Blends).
		uint8_t edge_smoothing = EDGE_SMOOTHING_DEFAULT; // For the edge from this corner to the next.
		Vector2 uv2; // Lightmap coordinates, valid when has_lightmap_uv2() (generate_lightmap_uv2()).
	};

	struct Face {
		LocalVector<Corner> corners;
		int material = -1; // Index into materials, or -1 for the default material.
	};

	// A half-edge: corner `corner` of face `face`.
	struct HalfEdge {
		int face = -1;
		int corner = -1;
	};

	// Shape of a bridge (s&box BridgeTool / BridgeInterpolationParameters).
	struct BridgeParameters {
		int steps = 1; // Rows of quads between the two sides.
		int twist = 0; // Closed loops only: shifts which vertex of the second loop each vertex of the first meets.
		// Bend of the bridge out of each side, along that side's extend direction, as a fraction of the
		// gap. Zero on both sides gives a straight bridge.
		real_t from_bend = 0;
		real_t to_bend = 0;
	};

	struct TextureParameters {
		Vector3 u_axis = Vector3(1, 0, 0);
		Vector3 v_axis = Vector3(0, -1, 0);
		Vector2 scale = Vector2(DEFAULT_TEXTURE_SCALE, DEFAULT_TEXTURE_SCALE); // Meters per texel.
		Vector2 offset; // Texels.
	};

	// Raw storage. Operations keep these valid; call changed() after editing them directly.
	LocalVector<Vector3> vertices;
	LocalVector<Face> faces;

private:
	Vector<Ref<Material>> materials;
	real_t smoothing_angle = 40.0; // Degrees, s&box MeshComponent.SmoothingAngle default.

	// Lightmap UV2, unwrapped in the editor and stored per corner so runtime bakes keep it.
	bool lightmap_uv2 = false;
	Size2i lightmap_size_hint;
	uint32_t lightmap_geometry_hash = 0; // Geometry the UV2 was unwrapped for.

	// Derived half-edge adjacency, rebuilt lazily after changes.
	mutable HashMap<uint64_t, LocalVector<HalfEdge>> edge_map;
	mutable LocalVector<LocalVector<int>> vertex_faces;
	mutable uint64_t topology_version = 1;
	mutable uint64_t cache_version = 0;
	void _ensure_topology() const;
	// weld_vertices() without the changed() call. r_face_remap receives old -> new face indices
	// (-1 for faces the weld removed) when anything merged.
	int _weld_vertices(const Vector<int> &p_vertices, real_t p_distance, LocalVector<int> *r_face_remap);

	// Bind wrappers (polygon_mesh_bind.cpp). Edges cross the API as TypedArray<Vector2i>,
	// pointer out-parameters become return values.
	static TypedArray<Vector2i> _edges_to_array(const Vector<Vector2i> &p_edges);
	static Vector<Vector2i> _array_to_edges(const TypedArray<Vector2i> &p_edges);
	TypedArray<Material> _b_get_materials() const;
	void _b_set_materials(const TypedArray<Material> &p_materials);
	TypedArray<Vector2i> _b_get_edges() const;
	PackedInt32Array _b_get_edge_faces(const Vector2i &p_edge) const;
	TypedArray<Vector2i> _b_get_vertex_edges(int p_vertex) const;
	TypedArray<Vector2i> _b_get_face_edges(int p_face) const;
	void _b_set_edge_smoothing(const TypedArray<Vector2i> &p_edges, EdgeSmoothing p_mode);
	TypedArray<Vector2i> _b_find_edge_loop(const Vector2i &p_edge) const;
	TypedArray<Vector2i> _b_find_edge_ring(const Vector2i &p_edge) const;
	TypedArray<Vector2i> _b_grow_edges(const TypedArray<Vector2i> &p_edges) const;
	TypedArray<Vector2i> _b_shrink_edges(const TypedArray<Vector2i> &p_edges) const;
	TypedArray<Vector2i> _b_find_boundary_edges(const PackedInt32Array &p_faces) const;
	TypedArray<Vector2i> _b_find_open_edges() const;
	TypedArray<Vector2i> _b_faces_to_edges(const PackedInt32Array &p_faces) const;
	PackedInt32Array _b_edges_to_vertices(const TypedArray<Vector2i> &p_edges) const;
	TypedArray<Vector2i> _b_vertices_to_edges(const PackedInt32Array &p_vertices, bool p_both) const;
	PackedInt32Array _b_edges_to_faces(const TypedArray<Vector2i> &p_edges, bool p_all) const;
	PackedInt32Array _b_bevel_vertices(const PackedInt32Array &p_vertices, real_t p_distance);
	PackedInt32Array _b_extrude_vertices(const PackedInt32Array &p_vertices, real_t p_offset, real_t p_base_width);
	PackedInt32Array _b_split_edges(const TypedArray<Vector2i> &p_edges, int p_cuts);
	TypedArray<Vector2i> _b_connect_edges(const TypedArray<Vector2i> &p_edges);
	void _b_collapse_edges(const TypedArray<Vector2i> &p_edges);
	void _b_dissolve_edges(const TypedArray<Vector2i> &p_edges);
	PackedInt32Array _b_bevel_edges(const TypedArray<Vector2i> &p_edges, real_t p_distance, int p_segments, BevelShape p_shape);
	PackedInt32Array _b_bridge_edges(const TypedArray<Vector2i> &p_a, const TypedArray<Vector2i> &p_b, int p_steps);
	PackedInt32Array _b_bridge_edges_interpolated(const TypedArray<Vector2i> &p_a, const TypedArray<Vector2i> &p_b, int p_steps, int p_twist, real_t p_from_bend, real_t p_to_bend);
	PackedInt32Array _b_bridge_faces(const PackedInt32Array &p_faces, int p_steps, int p_twist, real_t p_from_bend, real_t p_to_bend);
	TypedArray<Vector2i> _b_cut_path(const PackedVector3Array &p_points);
	PackedVector3Array _b_get_loop_cut_points(const Vector2i &p_edge, real_t p_t) const;
	TypedArray<Vector2i> _b_loop_cut(const Vector2i &p_edge, real_t p_t);
	TypedArray<Vector2i> _b_extend_edges(const TypedArray<Vector2i> &p_edges, real_t p_amount);
	TypedArray<Vector2i> _b_extrude_edges(const TypedArray<Vector2i> &p_edges, const Vector3 &p_offset);
	bool _b_arch_edges(const TypedArray<Vector2i> &p_edges, real_t p_height, int p_segments);
	TypedArray<Vector2i> _b_cut_face(int p_face, const PackedVector3Array &p_points);
	PackedInt32Array _b_extrude_faces(const PackedInt32Array &p_faces, real_t p_distance);
	PackedInt32Array _b_extrude_faces_by_offset(const PackedInt32Array &p_faces, const Vector3 &p_offset);
	PackedInt32Array _b_inset_faces(const PackedInt32Array &p_faces, real_t p_distance, bool p_individual);
	PackedInt32Array _b_detach_faces(const PackedInt32Array &p_faces);
	PackedInt32Array _b_quad_slice_faces(const PackedInt32Array &p_faces, int p_cuts_x, int p_cuts_y);
	PackedInt32Array _b_thicken_faces(const PackedInt32Array &p_faces, real_t p_amount);
	PackedInt32Array _b_duplicate_faces(const PackedInt32Array &p_faces, const Vector3 &p_offset);
	Dictionary _b_get_face_texture_parameters(int p_face) const;
	void _b_set_face_texture_parameters(int p_face, const Dictionary &p_params);
	void _b_texture_apply_hotspot(const PackedInt32Array &p_faces, const TypedArray<Rect2> &p_rects, bool p_allow_rotation, real_t p_texel_scale);
	TypedArray<Vector2i> _b_find_edge_ribs(const TypedArray<Vector2i> &p_edges) const;
	TypedArray<Vector2i> _b_find_shortest_edge_path(const Vector2i &p_from, const Vector2i &p_to) const;
	PackedInt32Array _b_find_faces_by_normal(int p_face, real_t p_max_angle, bool p_same_material) const;
	PackedInt32Array _b_find_shortest_face_path(int p_from, int p_to) const;
	PackedInt32Array _b_find_shortest_vertex_path(int p_from, int p_to) const;
	PackedInt32Array _b_find_connected_faces(const Vector<int> &p_faces) const;
	PackedInt32Array _b_find_connected_vertices(const Vector<int> &p_vertices) const;
	static TypedArray<Rect2> _b_get_material_hotspot_rects(const Ref<Material> &p_material);
	static void _b_set_material_hotspot_rects(const Ref<Material> &p_material, const TypedArray<Rect2> &p_rects);
	static TypedArray<Rect2> _b_make_hotspot_grid(int p_columns, int p_rows);
	bool _b_texture_map_to_rect(const PackedInt32Array &p_faces, const Rect2 &p_rect, FastTextureMapping p_mode, BitField<FastTextureFlags> p_flags, const Vector2 &p_repeat, const Vector3 &p_planar_u, const Vector3 &p_planar_v);

protected:
	static void _bind_methods();

public:
	static _FORCE_INLINE_ uint64_t edge_key(int p_a, int p_b) {
		return (uint64_t(uint32_t(MIN(p_a, p_b))) << 32) | uint32_t(MAX(p_a, p_b));
	}
	static _FORCE_INLINE_ Vector2i key_edge(uint64_t p_key) {
		return Vector2i(int(p_key >> 32), int(p_key & 0xffffffff));
	}
	static _FORCE_INLINE_ Vector2i make_edge(int p_a, int p_b) { return Vector2i(MIN(p_a, p_b), MAX(p_a, p_b)); }

	// Call after editing vertices/faces directly: invalidates adjacency and emits changed.
	void changed();
	uint64_t get_topology_version() const { return topology_version; }

	// Serialization. The whole mesh as one Dictionary, used by the "data" property and undo.
	Dictionary get_data() const;
	void set_data(const Dictionary &p_data);
	void clear();
	void copy_mesh_from(const Ref<PolygonMesh> &p_other);
	Ref<PolygonMesh> duplicate_mesh() const;
	bool is_valid() const;

	// Materials.
	void set_materials(const Vector<Ref<Material>> &p_materials);
	const Vector<Ref<Material>> &get_material_list() const { return materials; }
	int get_material_count() const { return materials.size(); }
	Ref<Material> get_material(int p_index) const;
	int find_or_add_material(const Ref<Material> &p_material); // -1 for null.
	void cleanup_unused_materials();
	Vector2 get_material_texture_size(int p_material) const;

	void set_smoothing_angle(real_t p_degrees);
	real_t get_smoothing_angle() const { return smoothing_angle; }

	// Building.
	int add_vertex(const Vector3 &p_position);
	int add_face(const Vector<int> &p_vertices, int p_material = -1); // Computes default UVs.
	int add_face_with_uvs(const Vector<int> &p_vertices, const Vector<Vector2> &p_uvs, int p_material = -1);

	// Queries.
	int get_vertex_count() const { return vertices.size(); }
	int get_face_count() const { return faces.size(); }
	Vector3 get_vertex_position(int p_vertex) const;
	void set_vertex_position(int p_vertex, const Vector3 &p_position);
	Vector<int> get_face_vertices(int p_face) const;
	Vector3 get_face_normal(int p_face) const;
	Vector3 get_face_center(int p_face) const;
	Plane get_face_plane(int p_face) const;
	real_t get_face_area(int p_face) const;
	bool is_face_planar(int p_face, real_t p_tolerance = 0.001) const;
	// Fan-free triangulation of a face, as triples of corner indices (ear clipping on the face plane).
	Vector<int> triangulate_face(int p_face) const;
	AABB get_aabb() const;
	// Whether p_point lies on the face's plane, inside it or on its boundary (within 1 mm).
	bool is_point_on_face(int p_face, const Vector3 &p_point, bool *r_on_boundary = nullptr) const;
	// Nearest face hit by a mesh-local ray, or -1. p_skip_faces are ignored (hidden faces). With
	// p_cull_backfaces, faces whose normal points along the ray are not hit.
	int intersect_ray(const Vector3 &p_from, const Vector3 &p_dir, Vector3 *r_point = nullptr, const HashSet<int> *p_skip_faces = nullptr, bool p_cull_backfaces = false) const;

	// Adjacency (half-edge queries). Edges are undirected vertex pairs with x < y.
	Vector<Vector2i> get_edges() const;
	const LocalVector<HalfEdge> *get_edge_half_edges(const Vector2i &p_edge) const;
	bool has_edge(const Vector2i &p_edge) const;
	bool is_edge_open(const Vector2i &p_edge) const; // Used by exactly one face.
	Vector<int> get_edge_faces(const Vector2i &p_edge) const;
	Vector<int> get_vertex_faces(int p_vertex) const;
	Vector<Vector2i> get_vertex_edges(int p_vertex) const;
	Vector<Vector2i> get_face_edges(int p_face) const;
	Vector<int> get_face_neighbors(int p_face) const; // Faces sharing an edge.
	int find_corner(int p_face, int p_vertex) const; // -1 if the face does not use the vertex.
	Vector2i get_half_edge_vertices(const HalfEdge &p_half_edge) const;
	bool is_edge_smooth(const Vector2i &p_edge) const;
	EdgeSmoothing get_edge_smoothing(const Vector2i &p_edge) const;
	void set_edge_smoothing(const Vector<Vector2i> &p_edges, EdgeSmoothing p_mode);

	// Selection helpers (s&box SelectionTool / MeshTool). All results are sorted and unique.
	// Flood fill across shared edges. Faces in p_skip_faces (hidden in the editor) are neither
	// selected nor crossed (s&box SelectionTool.IsSelectableElement).
	Vector<int> find_connected_faces(const Vector<int> &p_faces, const HashSet<int> *p_skip_faces = nullptr) const;
	Vector<int> find_connected_vertices(const Vector<int> &p_vertices, const HashSet<int> *p_skip_faces = nullptr) const;
	Vector<Vector2i> find_edge_loop(const Vector2i &p_edge) const; // Through valence-4 vertices.
	Vector<Vector2i> find_edge_ring(const Vector2i &p_edge) const; // Across opposite edges of quads.
	Vector<int> find_face_loop(const Vector2i &p_edge) const; // Quads crossed by the ring.
	Vector<int> grow_faces(const Vector<int> &p_faces) const;
	Vector<int> shrink_faces(const Vector<int> &p_faces) const;
	Vector<int> grow_vertices(const Vector<int> &p_vertices) const;
	Vector<int> shrink_vertices(const Vector<int> &p_vertices) const;
	Vector<Vector2i> grow_edges(const Vector<Vector2i> &p_edges) const;
	Vector<Vector2i> shrink_edges(const Vector<Vector2i> &p_edges) const;
	Vector<Vector2i> find_boundary_edges(const Vector<int> &p_faces) const;
	Vector<Vector2i> find_open_edges() const;
	Vector<int> find_faces_by_material(int p_material) const;
	// Faces reached from p_face across shared edges whose normal is within p_max_angle degrees of
	// p_face's normal, optionally also sharing its material (s&box FaceTool.SelectFacesByNormal).
	Vector<int> find_faces_by_normal(int p_face, real_t p_max_angle = 12.0, bool p_same_material = false, const HashSet<int> *p_skip_faces = nullptr) const;
	// Edges running away from both sides of an edge chain or loop, across quads (s&box FindEdgeRibs).
	Vector<Vector2i> find_edge_ribs(const Vector<Vector2i> &p_edges) const;
	// Shortest paths (breadth first, fewest elements), both ends included; empty when unreachable
	// (s&box EdgeTool.FindShortestEdgePath, FaceTool.FindShortestFacePath).
	// Elements whose faces are all in p_skip_faces (hidden) are neither start, end nor step.
	Vector<int> find_shortest_vertex_path(int p_from, int p_to, const HashSet<int> *p_skip_faces = nullptr) const;
	Vector<Vector2i> find_shortest_edge_path(const Vector2i &p_from, const Vector2i &p_to, const HashSet<int> *p_skip_faces = nullptr) const;
	Vector<int> find_shortest_face_path(int p_from, int p_to, const HashSet<int> *p_skip_faces = nullptr) const;
	Vector<int> faces_to_vertices(const Vector<int> &p_faces) const;
	Vector<Vector2i> faces_to_edges(const Vector<int> &p_faces) const;
	Vector<int> edges_to_vertices(const Vector<Vector2i> &p_edges) const;
	Vector<int> vertices_to_faces(const Vector<int> &p_vertices, bool p_all_vertices_selected = true) const;
	Vector<Vector2i> vertices_to_edges(const Vector<int> &p_vertices, bool p_both_vertices_selected = true) const;
	Vector<int> edges_to_faces(const Vector<Vector2i> &p_edges, bool p_all_edges_selected = true) const;

	// Cleanup.
	void remove_faces(const Vector<int> &p_faces); // Leaves vertices; call remove_unused_vertices().
	int remove_unused_vertices(); // Returns the number removed. Vertex indices are compacted.
	int remove_degenerate_faces(); // Faces with fewer than 3 distinct vertices or zero area.
	// Faces the editor flags in red: degenerate ones, and ones whose corners do not lie on a plane.
	Vector<int> find_bad_faces(real_t p_planar_tolerance = 0.001) const;
	void remove_bad_geometry(); // s&box RemoveBadGeometry.

	// Vertex operations (polygon_mesh_edit.cpp).
	// Merge the vertices into one, positioned by p_target. Returns the surviving vertex or -1.
	int merge_vertices(const Vector<int> &p_vertices, MergeTarget p_target = MERGE_TARGET_CENTER);
	// Weld vertices closer than p_distance (s&box MergeVerticesWithinDistance). Returns the number merged.
	int weld_vertices(const Vector<int> &p_vertices, real_t p_distance);
	// Split the face that contains both vertices with a new edge (s&box ConnectVertices).
	bool connect_vertices(int p_a, int p_b);
	// Connect every pair of selected vertices that shares a face, in order.
	int connect_vertex_list(const Vector<int> &p_vertices);
	// Joins the vertices in order, and the last to the first when the path would otherwise only
	// repeat existing edges, with straight cuts that may cross several faces: each cut runs through
	// the faces between two vertices, splitting the edges it crosses (s&box ConnectVertexPath).
	ConnectVerticesResult can_connect_vertex_path(const Vector<int> &p_vertices) const;
	bool connect_vertex_path(const Vector<int> &p_vertices);
	// Remove the vertices, merging the faces around each one (s&box RemoveVertex).
	void dissolve_vertices(const Vector<int> &p_vertices);
	// Replace each vertex with a small polygon whose corners lie p_distance along its edges.
	bool bevel_vertices(const Vector<int> &p_vertices, real_t p_distance, Vector<int> *r_new_vertices = nullptr);
	// Pull open vertices out into new edges (s&box ExtendOrExtrudeVertices, extrude case).
	bool extrude_vertices(const Vector<int> &p_vertices, real_t p_offset, real_t p_base_width, Vector<int> *r_new_vertices = nullptr);
	void snap_vertices(const Vector<int> &p_vertices, real_t p_grid);

	// Edge operations (polygon_mesh_edit.cpp).
	// Insert a vertex at parameter t along the edge, in every face using it. Returns the vertex.
	int split_edge(const Vector2i &p_edge, real_t p_t = 0.5);
	Vector<int> split_edges(const Vector<Vector2i> &p_edges, int p_cuts = 1);
	// Cut the faces between the midpoints of the selected edges (s&box ConnectEdges).
	bool connect_edges(const Vector<Vector2i> &p_edges, Vector<Vector2i> *r_new_edges = nullptr);
	// Collapse each edge to its midpoint (s&box CollapseEdge).
	void collapse_edges(const Vector<Vector2i> &p_edges);
	// Remove the edges, merging the two faces on either side (s&box DissolveEdges).
	void dissolve_edges(const Vector<Vector2i> &p_edges);
	// Chamfer or round the edges (s&box BevelEdges). Segments >= 1.
	bool bevel_edges(const Vector<Vector2i> &p_edges, real_t p_distance, int p_segments = 1, BevelShape p_shape = BEVEL_SHAPE_LINEAR, Vector<int> *r_new_faces = nullptr);
	// True measures across the bevel strip instead of along the adjoining faces.
	bool bevel_edges(const Vector<Vector2i> &p_edges, real_t p_distance, int p_segments, BevelShape p_shape, Vector<int> *r_new_faces, bool p_measure_width);
	// Connect two open edge chains with quads (s&box BridgeEdges). Steps >= 1 inserts intermediate rows.
	bool bridge_edges(const Vector<Vector2i> &p_edges_a, const Vector<Vector2i> &p_edges_b, int p_steps = 1, Vector<int> *r_new_faces = nullptr);
	// Extrude open (border) edges outward in the face plane (s&box ExtendEdges).
	bool extend_edges(const Vector<Vector2i> &p_edges, real_t p_amount, Vector<Vector2i> *r_new_edges = nullptr);
	// Extrude open edges by an arbitrary offset (s&box edge extrude, shift-drag).
	bool extrude_edges(const Vector<Vector2i> &p_edges, const Vector3 &p_offset, Vector<Vector2i> *r_new_edges = nullptr);
	// Merge two open edges into one, welding their vertices (s&box MergeEdges).
	bool merge_edges(const Vector2i &p_a, const Vector2i &p_b);
	// Create a face filling the open loop that contains the edge (s&box CreateFaceInEdgeLoop).
	int fill_hole(const Vector2i &p_open_edge);
	// Bend edges into an arch (s&box EdgeArchTool).
	bool arch_edges(const Vector<Vector2i> &p_edges, real_t p_height, int p_segments);
	// Cut a face with a polyline of points that lie on its edges or inside it (s&box EdgeCutTool).
	bool cut_face(int p_face, const Vector<Vector3> &p_points, Vector<Vector2i> *r_new_edges = nullptr);
	// Cut across faces along a polyline (s&box EdgeCutTool.ApplyCut). Consecutive points must share a
	// face; points on edges or corners anchor the cut, points inside a face become new vertices.
	bool cut_path(const Vector<Vector3> &p_points, Vector<Vector2i> *r_new_edges = nullptr);
	// The points a loop cut through p_edge at parameter p_t (from p_edge.x to p_edge.y) would place,
	// walking across quads in both directions (s&box EdgeCutTool loop mode).
	Vector<Vector3> get_loop_cut_points(const Vector2i &p_edge, real_t p_t, bool *r_closed = nullptr) const;
	bool loop_cut(const Vector2i &p_edge, real_t p_t, Vector<Vector2i> *r_new_edges = nullptr);
	// Bridge with a curve, twist and intermediate rows (s&box BridgeEdgesInterpolated). r_new_edges
	// receives the edges between the rows.
	bool bridge_edges_interpolated(const Vector<Vector2i> &p_edges_a, const Vector<Vector2i> &p_edges_b, const BridgeParameters &p_parameters, Vector<int> *r_new_faces = nullptr, Vector<Vector2i> *r_new_edges = nullptr);
	// Delete the faces and bridge the two holes they leave (s&box BridgeTool on faces). The faces must
	// form two separate regions with the same number of boundary edges.
	bool bridge_faces(const Vector<int> &p_faces, const BridgeParameters &p_parameters, Vector<int> *r_new_faces = nullptr);
	// Move the vertices of p_edge onto those of p_target, keeping its direction (s&box SnapEdgeToEdge).
	bool snap_edge_to_edge(const Vector2i &p_edge, const Vector2i &p_target);

	// Face operations (polygon_mesh_edit.cpp).
	// Extrude face regions. Shared edges between selected faces get no side walls (s&box ExtrudeFaces).
	bool extrude_faces(const Vector<int> &p_faces, real_t p_distance, Vector<int> *r_new_faces = nullptr, Vector<int> *r_side_faces = nullptr);
	bool extrude_faces_by_offset(const Vector<int> &p_faces, const Vector3 &p_offset, Vector<int> *r_new_faces = nullptr, Vector<int> *r_side_faces = nullptr);
	// Inset faces by a distance. p_individual insets each face on its own (s&box InsetFaces).
	bool inset_faces(const Vector<int> &p_faces, real_t p_distance, bool p_individual = false, Vector<int> *r_new_faces = nullptr);
	void flip_faces(const Vector<int> &p_faces);
	void flip_all_faces();
	// Split the faces into new vertices so they no longer share any with the rest (s&box DetachFaces).
	void detach_faces(const Vector<int> &p_faces, Vector<int> *r_new_faces = nullptr);
	// Merge adjacent faces into a single polygon (s&box CombineFaces).
	int combine_faces(const Vector<int> &p_faces);
	// Collapse each face to a vertex at its center (s&box CollapseFace).
	void collapse_faces(const Vector<int> &p_faces);
	void triangulate_faces(const Vector<int> &p_faces);
	// Grid-slice quads (s&box QuadSliceFaces). Non-quads use their four best corners.
	void quad_slice_faces(const Vector<int> &p_faces, int p_cuts_x, int p_cuts_y, Vector<int> *r_new_faces = nullptr);
	// Split each face into quads around its center (Catmull-Clark topology without smoothing when p_smooth is false).
	void subdivide_faces(const Vector<int> &p_faces, bool p_smooth = false);
	// Give faces thickness, producing a closed shell (s&box ThickenFaces).
	bool thicken_faces(const Vector<int> &p_faces, real_t p_amount, Vector<int> *r_new_faces = nullptr);
	// Duplicate faces as a detached copy offset by p_offset.
	void duplicate_faces(const Vector<int> &p_faces, const Vector3 &p_offset, Vector<int> *r_new_faces = nullptr);

	// Mesh-wide operations (polygon_mesh_clip.cpp).
	// Clip faces (all when p_faces is empty) by a plane (s&box ClipFacesByPlaneAndCap). Caps are
	// grid-aligned in the space p_transform maps the mesh to (pass the node's global transform).
	bool clip(const Plane &p_plane, ClipKeep p_keep = CLIP_KEEP_FRONT, bool p_cap = true, const Vector<int> &p_faces = Vector<int>(), const Transform3D &p_transform = Transform3D());
	// Split into two meshes along a plane, returning the back part (front stays here).
	Ref<PolygonMesh> split(const Plane &p_plane, bool p_cap = true, const Transform3D &p_transform = Transform3D());
	// Mirror across a plane. p_keep_original keeps the source and welds along the plane (s&box MirrorTool).
	void mirror(const Plane &p_plane, bool p_keep_original = true, real_t p_weld_distance = 0.001);
	// Constructive solid geometry with another closed mesh placed by p_other_transform (s&box PerformBoolean).
	bool boolean(const Ref<PolygonMesh> &p_other, const Transform3D &p_other_transform, BooleanOperation p_operation);
	void merge_mesh(const Ref<PolygonMesh> &p_other, const Transform3D &p_transform = Transform3D());
	void apply_transform(const Transform3D &p_transform, bool p_texture_lock = true);
	// Split into one mesh per connected island (for "separate" style workflows).
	TypedArray<PolygonMesh> separate_islands() const;

	// Texturing (polygon_mesh_uv.cpp). Parameters are in mesh-local space.
	TextureParameters get_face_texture_parameters(int p_face) const; // From the corner UVs.
	void set_face_texture_parameters(int p_face, const TextureParameters &p_params); // Rewrites the UVs.
	void set_face_material(const Vector<int> &p_faces, const Ref<Material> &p_material);
	Ref<Material> get_face_material(int p_face) const;
	// Wavefront OBJ text for the meshes, one object per mesh: polygons as written, positions through
	// the transform, texture coordinates (V flipped for OBJ) and a flat normal per face, and the face
	// materials as usemtl names (s&box MeshExportDialog exports selected meshes to OBJ).
	static String export_obj(const Vector<Ref<PolygonMesh>> &p_meshes, const Vector<String> &p_names, const Vector<Transform3D> &p_transforms);
	String to_obj(const String &p_name = String(), const Transform3D &p_transform = Transform3D()) const;
	void set_face_uvs(int p_face, const Vector<Vector2> &p_uvs);
	Vector<Vector2> get_face_uvs(int p_face) const;
	// World/grid alignment: project along the dominant axis of each face normal (Hammer "World").
	void texture_align_to_grid(const Vector<int> &p_faces, const Transform3D &p_transform = Transform3D());
	// Face alignment: axes lie in the face plane (Hammer "Face").
	void texture_align_to_face(const Vector<int> &p_faces, const Transform3D &p_transform = Transform3D());
	// Hammer justify buttons. p_as_group treats the faces as one rectangle.
	void texture_justify(const Vector<int> &p_faces, TextureJustify p_justify, bool p_as_group = false);
	// Fit the texture p_repeat times across each face (or the group).
	void texture_fit(const Vector<int> &p_faces, const Vector2 &p_repeat = Vector2(1, 1), bool p_as_group = false);
	void texture_shift(const Vector<int> &p_faces, const Vector2 &p_texels);
	void texture_scale(const Vector<int> &p_faces, const Vector2 &p_scale); // Sets scale (meters per texel).
	// Multiplies the scale, e.g. (2, 1) doubles the texture's size along U (s&box scale step buttons).
	void texture_scale_by(const Vector<int> &p_faces, const Vector2 &p_factor);
	void texture_rotate(const Vector<int> &p_faces, real_t p_degrees); // Rotates the axes in the face plane.
	void texture_set_offset(const Vector<int> &p_faces, const Vector2 &p_texels);
	// Continue the texture of p_source across the shared edge onto p_target (s&box TextureWrapFromFace).
	bool texture_wrap_from_face(int p_source, int p_target);
	// Continue the texture from any already-textured neighbor (s&box TextureWrapFromNeighbour).
	bool texture_wrap_from_neighbor(int p_face, const Vector<int> &p_exclude = Vector<int>());
	// Planar/box/cylindrical style automatic unwrap by normal groups (s&box GenerateUVsForFaces).
	void texture_generate_uvs(const Vector<int> &p_faces);
	// Average the UVs where the given vertices are shared by faces (s&box AverageVertexUVs).
	void texture_average_vertex_uvs(const Vector<int> &p_vertices);
	// Pick the hotspot rectangle (in UV 0-1 space) that best fits each face's aspect and size.
	void texture_apply_hotspot(const Vector<int> &p_faces, const Vector<Rect2> &p_rects, bool p_allow_rotation = true, real_t p_texel_scale = DEFAULT_TEXTURE_SCALE);
	// Hotspot rectangles authored on a material (HOTSPOT_RECTS_META), and a uniform grid of them.
	static Vector<Rect2> get_material_hotspot_rects(const Ref<Material> &p_material);
	static void set_material_hotspot_rects(const Ref<Material> &p_material, const Vector<Rect2> &p_rects);
	static Vector<Rect2> make_hotspot_grid(int p_columns, int p_rows);
	// Lay the faces out as one island and fit it into p_rect (UV space), s&box Fast Texture Tool.
	// p_flags is a FastTextureFlags mask. p_repeat tiles the island inside the rectangle; a zero
	// component is chosen so texels stay square. p_planar_u/v are mesh-local axes for
	// FAST_TEXTURE_PLANAR. Returns false when no face could be mapped.
	bool texture_map_to_rect(const Vector<int> &p_faces, const Rect2 &p_rect, FastTextureMapping p_mode = FAST_TEXTURE_UNWRAP_SQUARE, int p_flags = 0, const Vector2 &p_repeat = Vector2(1, 1), const Vector3 &p_planar_u = Vector3(1, 0, 0), const Vector3 &p_planar_v = Vector3(0, -1, 0));

	// Paint (polygon_mesh_uv.cpp).
	void set_vertex_color(int p_vertex, const Color &p_color); // All corners on the vertex.
	Color get_vertex_color(int p_vertex) const;
	void set_vertex_blend(int p_vertex, const Color &p_blend);
	Color get_vertex_blend(int p_vertex) const;
	void set_face_color(const Vector<int> &p_faces, const Color &p_color);

	// Primitives (polygon_mesh_primitives.cpp). Each fills p_bounds (mesh-local), Y up.
	static Ref<PolygonMesh> create_box(const AABB &p_bounds, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_hollow_box(const AABB &p_bounds, real_t p_wall, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_wedge(const AABB &p_bounds, const Ref<Material> &p_material = Ref<Material>());
	// Largest side, segment, ring, step or cut count the create_* primitives build; more is an error and is capped.
	static constexpr int MAX_PRIMITIVE_COUNT = 128;
	static Ref<PolygonMesh> create_cylinder(const AABB &p_bounds, int p_sides, bool p_caps = true, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_cone(const AABB &p_bounds, int p_sides, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_sphere(const AABB &p_bounds, int p_segments, int p_rings, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_stairs(const AABB &p_bounds, int p_steps, bool p_solid = true, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_arch(const AABB &p_bounds, int p_segments, real_t p_thickness, real_t p_arc_degrees = 180, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_doorway(const AABB &p_bounds, const Vector2 &p_door_size, bool p_arched = false, int p_arch_segments = 8, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_plane(const AABB &p_bounds, int p_cuts_x = 0, int p_cuts_z = 0, const Ref<Material> &p_material = Ref<Material>());
	static Ref<PolygonMesh> create_torus(const AABB &p_bounds, int p_segments, int p_sides, real_t p_tube_ratio = 0.25, const Ref<Material> &p_material = Ref<Material>());
	// Extrude a closed outline in the XZ plane (x, z) upward from y = 0 by p_height (s&box PolygonEditor).
	static Ref<PolygonMesh> create_from_outline(const Vector<Vector2> &p_outline, real_t p_height, const Ref<Material> &p_material = Ref<Material>());
	// Walls along a polyline in the XZ plane from y = 0 (s&box WallEditor).
	// p_offset moves the wall sideways from the line, to the right of the drawing direction seen from
	// above (s&box WallEditor alignment).
	static Ref<PolygonMesh> create_walls(const Vector<Vector2> &p_points, real_t p_height, real_t p_thickness, bool p_closed, const Ref<Material> &p_material = Ref<Material>(), real_t p_offset = 0);
	// A tube along a path through the points, smoothed with p_detail points per span and sagging by
	// p_slack (s&box CableEditor).
	static Ref<PolygonMesh> create_cable(const Vector<Vector3> &p_points, real_t p_radius, int p_sides = 8, int p_detail = 6, real_t p_slack = 0, bool p_cap_ends = true, const Ref<Material> &p_material = Ref<Material>());
	// The smoothed path create_cable() follows.
	static Vector<Vector3> get_cable_path(const Vector<Vector3> &p_points, int p_detail, real_t p_slack);
	// Sweep a profile polyline along a path (s&box PathExtrudeTool). The profile is turned onto the
	// path's first direction around the first path point and carried along without twisting. A path
	// that ends where it starts closes into a ring.
	static Ref<PolygonMesh> create_sweep(const Vector<Vector3> &p_profile, const Vector<Vector3> &p_path, bool p_profile_closed = false, const Ref<Material> &p_material = Ref<Material>());
	// Import an arbitrary triangle mesh, welding positions and merging coplanar triangles into polygons.
	static Ref<PolygonMesh> create_from_mesh(const Ref<Mesh> &p_mesh, bool p_merge_coplanar = true);
	// Load data written by the earlier mapping tools (ArrayMesh meta "_iron_mapping").
	static Ref<PolygonMesh> create_from_legacy_mapping_mesh(const Ref<Mesh> &p_mesh);
	// The data of the earlier mapping tools is kept in the "_iron_mapping" meta of an ArrayMesh.
	static bool has_legacy_mapping_meta(const Ref<Mesh> &p_mesh);
	static Dictionary get_legacy_mapping_meta(const Ref<Mesh> &p_mesh);

	// Baking (polygon_mesh.cpp).
	// One surface per material, normals from smoothing_angle and edge smoothing, tangents included.
	Ref<ArrayMesh> bake_mesh(const Ref<Material> &p_default_material = Ref<Material>()) const;
	// p_skip_faces leaves faces out (editor-only face hiding). p_tint multiplies the vertex
	// colors (s&box MeshComponent tint). p_lightmap_uv2 writes the stored UV2, when there is one.
	void bake_into(const Ref<ArrayMesh> &p_mesh, const Ref<Material> &p_default_material = Ref<Material>(), const HashSet<int> *p_skip_faces = nullptr, const Color &p_tint = Color(1, 1, 1, 1), bool p_lightmap_uv2 = true) const;
	PackedVector3Array get_collision_faces() const; // Triangle soup, for ConcavePolygonShape3D.

	// Nodraw (s&box toolsnodraw): faces with this material are not rendered in the game, and collide as
	// before. The editor shows them with the material's translucent tint, so they can still be picked and
	// seen. Faces nobody can see (see MappingAnalysis) are painted with it.
	static Ref<Material> create_nodraw_material();
	static bool is_nodraw_material(const Ref<Material> &p_material);
	Vector<int> find_nodraw_faces() const;

	// Lightmap UV2 (polygon_mesh_lightmap.cpp). Unwrapping needs the xatlas unwrapper, which only
	// editor builds have (ERR_UNAVAILABLE otherwise); the result is saved with the mesh. This build
	// has no lightmapper and renders no lightmaps: the UV2 is only kept as data for external tooling.
	Error generate_lightmap_uv2(real_t p_texel_size = 0.2);
	void clear_lightmap_uv2();
	bool has_lightmap_uv2() const { return lightmap_uv2; }
	// False once the geometry changed after the unwrap (the UV2 may then overlap or stretch).
	bool is_lightmap_uv2_current() const;
	Size2i get_lightmap_size_hint() const { return lightmap_size_hint; }
	uint32_t get_geometry_hash() const; // Positions and face corners.
	static bool is_lightmap_unwrap_available();
#ifndef PHYSICS_3D_DISABLED
	Ref<ConcavePolygonShape3D> bake_collision_shape() const;
	Ref<ConvexPolygonShape3D> bake_convex_shape() const;
	// Collision fitting (polygon_mesh_collision.cpp), in mesh space. s&box MeshCollisionFitting fits
	// simplified shapes to a brush's triangles; here the fits are a box around the vertices, the convex
	// hull with vertices dropped while no dropped vertex ends up more than p_tolerance (meters, along the
	// faces of the hull) outside it, and a
	// decomposition into at most p_max_hulls convex hulls (V-HACD, one hull when the build has none).
	Ref<BoxShape3D> bake_box_shape() const; // Centered on get_aabb().get_center().
	Ref<ConvexPolygonShape3D> bake_simplified_convex_shape(real_t p_tolerance) const;
	Vector<Ref<Shape3D>> bake_decomposed_shapes(int p_max_hulls) const;
	// The two halves of bake_decomposed_shapes: the V-HACD run, a pure function of the faces that is safe on a
	// worker thread (empty when the build has no V-HACD or p_max_hulls is 1), and the shapes made from its hulls.
	static Vector<Vector<Vector3>> decompose_faces(const PackedVector3Array &p_faces, int p_max_hulls);
	Vector<Ref<Shape3D>> make_decomposed_shapes(const Vector<Vector<Vector3>> &p_hulls) const;
#endif // PHYSICS_3D_DISABLED

	PolygonMesh() {}
};

VARIANT_ENUM_CAST(PolygonMesh::EdgeSmoothing);
VARIANT_ENUM_CAST(PolygonMesh::TextureJustify);
VARIANT_ENUM_CAST(PolygonMesh::ClipKeep);
VARIANT_ENUM_CAST(PolygonMesh::BooleanOperation);
VARIANT_ENUM_CAST(PolygonMesh::MergeTarget);
VARIANT_ENUM_CAST(PolygonMesh::BevelShape);
VARIANT_ENUM_CAST(PolygonMesh::ConnectVerticesResult);
VARIANT_ENUM_CAST(PolygonMesh::FastTextureMapping);
VARIANT_BITFIELD_CAST(PolygonMesh::FastTextureFlags);
