// PolygonMeshBrush: vertex paint and displacement brushes for PolygonMesh.
//
// Brush falloff, limits, paint channels, procedural fills (flood, noise, occlusion,
// curvature), invert and reset, and the displacement modes (raise, lower, smooth, flatten,
// pinch, move) with their normal and flatten modes are ported from s&box,
// Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/VertexPaintTool.cs and
// DisplacementTool.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// s&box measures in inches; the defaults here are the same sizes in meters. The brush works
// on a mesh placed by a transform, so editor tools and scripts share one implementation.

#pragma once

#include "core/object/ref_counted.h"
#include "core/templates/hash_set.h"
#include "scene/resources/3d/polygon_mesh.h"

class PolygonMeshBrush : public RefCounted {
	GDCLASS(PolygonMeshBrush, RefCounted);

public:
	enum PaintMode {
		PAINT_COLOR,
		PAINT_BLEND,
	};

	// Which part of the mesh the brush may change. Limits name mesh elements; LIMIT_NONE
	// allows the whole mesh (s&box Everything and Objects, which the editor applies per node).
	enum LimitMode {
		LIMIT_NONE,
		LIMIT_FACES,
		LIMIT_EDGES,
		LIMIT_VERTICES,
	};

	enum FillMode {
		FILL_FLOOD,
		FILL_NOISE,
		FILL_OCCLUSION,
		FILL_CURVATURE,
	};

	enum DisplaceMode {
		DISPLACE_RAISE,
		DISPLACE_LOWER,
		DISPLACE_SMOOTH,
		DISPLACE_FLATTEN,
		DISPLACE_PINCH,
		DISPLACE_MOVE,
		DISPLACE_NOISE,
	};

	enum NormalMode {
		NORMAL_AVERAGE, // Average of the vertex normals inside the brush.
		NORMAL_STROKE, // Face normal under the brush when the stroke started.
		NORMAL_X,
		NORMAL_Y,
		NORMAL_Z,
		NORMAL_VIEW, // Toward the camera.
	};

	enum FlattenMode {
		FLATTEN_CENTER,
		FLATTEN_RAISE_ONLY,
		FLATTEN_LOWER_ONLY,
	};

	enum BlendChannel {
		BLEND_CHANNEL_R = 1,
		BLEND_CHANNEL_G = 2,
		BLEND_CHANNEL_B = 4,
		BLEND_CHANNEL_A = 8,
	};

	static constexpr real_t OCCLUSION_LIFT = 0.05; // s&box OcclusionLift, 2 inches.
	static constexpr int OCCLUSION_RAY_COUNT = 32;

private:
	real_t radius = 1.0;
	real_t strength = 1.0;
	real_t hardness = 0.5;
	real_t spacing = 0.2; // s&box DropSpacing, 8 inches.
	bool paint_backfacing = false;

	PaintMode paint_mode = PAINT_COLOR;
	Color color = Color(1, 0, 0);
	Color blend = Color(0, 1, 0, 0);
	int blend_channels = BLEND_CHANNEL_R | BLEND_CHANNEL_G | BLEND_CHANNEL_B | BLEND_CHANNEL_A;

	LimitMode limit_mode = LIMIT_NONE;
	PackedInt32Array limit_faces;
	TypedArray<Vector2i> limit_edges;
	PackedInt32Array limit_vertices;
	bool limit_to_material = false;
	Ref<Material> material;

	FillMode fill_mode = FILL_FLOOD;
	real_t noise_scale = 1.0;
	int noise_seed = 0;
	real_t noise_contrast = 0.25;
	real_t occlusion_radius = 1.6; // s&box 64 inches.
	real_t curvature_angle = 45.0;

	DisplaceMode displace_mode = DISPLACE_RAISE;
	NormalMode normal_mode = NORMAL_AVERAGE;
	FlattenMode flatten_mode = FLATTEN_CENTER;
	real_t displace_amplitude = 0.4; // s&box DisplaceAmplitude, 16 inches.

	// Stroke state.
	bool stroke_active = false;
	bool stroke_first = false;
	Vector3 stroke_last_position;
	real_t stroke_distance = 0.0;
	Vector3 stroke_normal; // Mesh-local.
	Vector3 flatten_point; // Mesh-local.
	Vector3 flatten_normal; // Mesh-local.
	Vector3 move_last_position; // World.

	struct LocalHit {
		Transform3D inverse;
		Vector3 position;
		Vector3 normal;
	};
	static LocalHit _to_local(const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal);
	bool _stroke_step(const Vector3 &p_position, bool p_always);
	bool _corner_material_allowed(const Ref<PolygonMesh> &p_mesh, int p_face) const;
	Color _brush_target(bool p_invert) const;
	Color _brush_mask() const;
	Color _corner_value(const PolygonMesh::Corner &p_corner) const;
	void _set_corner_value(PolygonMesh::Corner &p_corner, const Color &p_value) const;
	static Vector3 _vertex_normal(const Ref<PolygonMesh> &p_mesh, int p_vertex);
	HashSet<int> _boundary_vertices(const Ref<PolygonMesh> &p_mesh) const;
	real_t _fill_falloff(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, int p_vertex, const Array &p_occluders) const;

protected:
	static void _bind_methods();

public:
	// s&box ApplyColorPaint: move p_current toward p_target by p_amount, only in the channels
	// p_mask enables (each mask channel blends between unchanged and fully applied).
	static Color apply_paint(const Color &p_current, const Color &p_target, const Color &p_mask, real_t p_amount);
	// Gradient noise in [0, 1].
	static real_t perlin_noise(const Vector3 &p_position);

	void set_radius(real_t p_radius);
	real_t get_radius() const { return radius; }
	void set_strength(real_t p_strength);
	real_t get_strength() const { return strength; }
	void set_hardness(real_t p_hardness);
	real_t get_hardness() const { return hardness; }
	void set_spacing(real_t p_spacing);
	real_t get_spacing() const { return spacing; }
	void set_paint_backfacing(bool p_enable) { paint_backfacing = p_enable; }
	bool get_paint_backfacing() const { return paint_backfacing; }

	void set_paint_mode(PaintMode p_mode) { paint_mode = p_mode; }
	PaintMode get_paint_mode() const { return paint_mode; }
	void set_color(const Color &p_color) { color = p_color; }
	Color get_color() const { return color; }
	void set_blend(const Color &p_blend) { blend = p_blend; }
	Color get_blend() const { return blend; }
	void set_blend_channels(int p_channels) { blend_channels = p_channels & 15; }
	int get_blend_channels() const { return blend_channels; }

	void set_limit_mode(LimitMode p_mode) { limit_mode = p_mode; }
	LimitMode get_limit_mode() const { return limit_mode; }
	void set_limit_faces(const PackedInt32Array &p_faces) { limit_faces = p_faces; }
	PackedInt32Array get_limit_faces() const { return limit_faces; }
	void set_limit_edges(const TypedArray<Vector2i> &p_edges) { limit_edges = p_edges; }
	TypedArray<Vector2i> get_limit_edges() const { return limit_edges; }
	void set_limit_vertices(const PackedInt32Array &p_vertices) { limit_vertices = p_vertices; }
	PackedInt32Array get_limit_vertices() const { return limit_vertices; }
	void set_limit_to_material(bool p_enable) { limit_to_material = p_enable; }
	bool get_limit_to_material() const { return limit_to_material; }
	void set_material(const Ref<Material> &p_material) { material = p_material; }
	Ref<Material> get_material() const { return material; }

	void set_fill_mode(FillMode p_mode) { fill_mode = p_mode; }
	FillMode get_fill_mode() const { return fill_mode; }
	void set_noise_scale(real_t p_scale) { noise_scale = MAX(p_scale, real_t(0.01)); }
	real_t get_noise_scale() const { return noise_scale; }
	void set_noise_seed(int p_seed) { noise_seed = p_seed; }
	int get_noise_seed() const { return noise_seed; }
	void set_noise_contrast(real_t p_contrast) { noise_contrast = CLAMP(p_contrast, real_t(0.0), real_t(1.0)); }
	real_t get_noise_contrast() const { return noise_contrast; }
	void set_occlusion_radius(real_t p_radius) { occlusion_radius = MAX(p_radius, real_t(0.001)); }
	real_t get_occlusion_radius() const { return occlusion_radius; }
	void set_curvature_angle(real_t p_degrees) { curvature_angle = CLAMP(p_degrees, real_t(1.0), real_t(180.0)); }
	real_t get_curvature_angle() const { return curvature_angle; }

	void set_displace_mode(DisplaceMode p_mode) { displace_mode = p_mode; }
	DisplaceMode get_displace_mode() const { return displace_mode; }
	void set_normal_mode(NormalMode p_mode) { normal_mode = p_mode; }
	NormalMode get_normal_mode() const { return normal_mode; }
	void set_flatten_mode(FlattenMode p_mode) { flatten_mode = p_mode; }
	FlattenMode get_flatten_mode() const { return flatten_mode; }
	void set_displace_amplitude(real_t p_amplitude) { displace_amplitude = p_amplitude; }
	real_t get_displace_amplitude() const { return displace_amplitude; }

	// 1 inside radius * hardness, falling linearly to 0 at the radius (s&box brush falloff).
	real_t get_falloff(real_t p_distance) const;

	// Limits. Corners are face/corner pairs packed as face << 32 | corner.
	bool is_corner_allowed(const Ref<PolygonMesh> &p_mesh, int p_face, int p_corner) const;
	bool is_vertex_allowed(const Ref<PolygonMesh> &p_mesh, int p_vertex) const;
	bool is_face_allowed(const Ref<PolygonMesh> &p_mesh, int p_face) const;
	HashSet<uint64_t> get_allowed_corners(const Ref<PolygonMesh> &p_mesh) const; // Empty with LIMIT_NONE.
	HashSet<int> get_allowed_vertices(const Ref<PolygonMesh> &p_mesh) const; // Empty with LIMIT_NONE.

	// Strokes. Positions and normals are in world space; p_transform places the mesh.
	void begin_stroke(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal);
	void end_stroke();
	bool is_stroke_active() const { return stroke_active; }
	// One paint dab. Returns the number of corners changed (0 also while the cursor has moved
	// less than spacing since the last dab). p_invert erases (Ctrl in the editor).
	int paint(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, bool p_invert = false);
	// One displacement dab. p_ray_origin/p_ray_direction are the camera ray (move mode and the
	// view normal). p_invert swaps raise and lower and reverses pinch, p_smooth smooths instead.
	int displace(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, const Vector3 &p_ray_origin, const Vector3 &p_ray_direction, bool p_invert = false, bool p_smooth = false);
	// Mesh-local displacement direction for the current normal mode.
	Vector3 get_displace_normal(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, const Vector3 &p_ray_direction) const;
	// Vertices the brush would reach at this position, after limits and backface culling.
	PackedInt32Array get_brush_vertices(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_position, const Vector3 &p_normal, real_t p_radius_scale = 1.0) const;

	// Fills over the allowed corners (s&box FillSelection, InvertSelection, ResetPaintData).
	// p_occluders lists [PolygonMesh, Transform3D, ...] pairs that block occlusion rays; the
	// filled mesh always occludes itself. Each returns the number of corners changed.
	int fill(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform = Transform3D(), const Array &p_occluders = Array());
	int invert_fill(const Ref<PolygonMesh> &p_mesh);
	int reset_fill(const Ref<PolygonMesh> &p_mesh);

	// Procedural fill weights, 0 to 1.
	real_t get_noise_falloff(const Vector3 &p_world_position) const;
	real_t get_curvature_falloff(const Ref<PolygonMesh> &p_mesh, int p_vertex) const;
	real_t get_occlusion_falloff(const Ref<PolygonMesh> &p_mesh, const Transform3D &p_transform, const Vector3 &p_world_position, const Vector3 &p_world_normal, const Array &p_occluders = Array()) const;
};

VARIANT_ENUM_CAST(PolygonMeshBrush::PaintMode);
VARIANT_ENUM_CAST(PolygonMeshBrush::LimitMode);
VARIANT_ENUM_CAST(PolygonMeshBrush::FillMode);
VARIANT_ENUM_CAST(PolygonMeshBrush::DisplaceMode);
VARIANT_ENUM_CAST(PolygonMeshBrush::NormalMode);
VARIANT_ENUM_CAST(PolygonMeshBrush::FlattenMode);
VARIANT_ENUM_CAST(PolygonMeshBrush::BlendChannel);
