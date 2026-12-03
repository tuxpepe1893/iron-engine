// PolygonMesh texturing and vertex paint: texture parameters derived from corner UVs,
// grid/face alignment, justify/fit, shift/scale/rotate, wrapping, automatic unwrap,
// hotspot texturing, vertex colors and blend weights.
//
// Portions ported from s&box, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh.cs, PolygonMesh.UV.cs and
// game/addons/tools/Code/Scene/Mesh/Tools/FaceTool.Texture.cs, FaceTool.UI.Texture.cs and
// game/addons/tools/Code/Editor/RectEditor/ (EdgeAwareFaceUnwrapper.cs, MeshRectangle.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
//
// s&box stores per-face texture parameters next to the corner UVs. Iron stores only the
// corner UVs and derives the parameters from them on demand (the same reconstruction
// s&box performs in ComputeFaceTextureParametersFromCoordinates), so every operation
// here reads parameters, edits them and writes the UVs back.
//
// Mapping (s&box ComputeFaceTextureCoordinatesFromParameters):
//   u = (dot(u_axis, p) / scale.x + offset.x) / texture_size.x
//   v = (dot(v_axis, p) / scale.y + offset.y) / texture_size.y
// scale is meters per texel, offset is in texels and texture_size comes from the face
// material (PolygonMesh::get_material_texture_size).
//
// Grid ("World") alignment, translated from Hammer/Source to Godot's Y-up axes. The
// dominant axis of the face normal picks the projection; on ties the later entry wins,
// matching s&box GetOrientationForPlane:
//   normal  u axis  v axis
//   +Y      +X      +Z   Floors read upright from above in Godot's top view (-Z up on screen).
//   -Y      +X      +Z   Ceilings share the floor axes, as in Hammer.
//   +X      -Z      -Y
//   -X      +Z      -Y
//   +Z      +X      -Y
//   -Z      -X      -Y
// Walls keep v along -Y so the texture's top edge is up, and u runs to the viewer's right.

#include "scene/resources/3d/polygon_mesh.h"

#include "core/math/basis.h"
#include "core/math/math_funcs.h"
#include "core/math/rect2.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"

namespace {

using TextureParameters = PolygonMesh::TextureParameters;

const Vector3 GRID_NORMALS[6] = {
	Vector3(0, 1, 0),
	Vector3(0, -1, 0),
	Vector3(1, 0, 0),
	Vector3(-1, 0, 0),
	Vector3(0, 0, 1),
	Vector3(0, 0, -1),
};

const Vector3 GRID_RIGHT[6] = {
	Vector3(1, 0, 0),
	Vector3(1, 0, 0),
	Vector3(0, 0, -1),
	Vector3(0, 0, 1),
	Vector3(1, 0, 0),
	Vector3(-1, 0, 0),
};

const Vector3 GRID_DOWN[6] = {
	Vector3(0, 0, 1),
	Vector3(0, 0, 1),
	Vector3(0, -1, 0),
	Vector3(0, -1, 0),
	Vector3(0, -1, 0),
	Vector3(0, -1, 0),
};

// Ported from s&box PolygonMesh.cs GetOrientationForPlane
int get_orientation_for_plane(const Vector3 &p_normal) {
	Vector3 n = p_normal.normalized();
	real_t max_dot = 0;
	int orientation = 0;
	for (int i = 0; i < 6; i++) {
		real_t d = n.dot(GRID_NORMALS[i]);
		if (d >= max_dot) {
			max_dot = d;
			orientation = i;
		}
	}
	return orientation;
}

Vector2 face_texture_size(const PolygonMesh *p_mesh, int p_face) {
	Vector2 size = p_mesh->get_material_texture_size(p_mesh->faces[p_face].material);
	return Vector2(MAX(size.x, real_t(1)), MAX(size.y, real_t(1)));
}

bool is_usable_scale(real_t p_scale) {
	return Math::is_finite(p_scale) && p_scale > real_t(1e-9) && p_scale < real_t(1e9);
}

// Newell normal of the face after transforming it, in Godot's clockwise front-face winding.
Vector3 face_normal(const PolygonMesh *p_mesh, int p_face, const Transform3D &p_transform) {
	Vector3 n = p_mesh->get_face_normal(p_face);
	// Normals transform by the inverse transpose, which is the cofactor matrix divided by the
	// determinant. The cofactor matrix needs no inverse, so small but valid scales (a node under a
	// parent scaled to 0.01) keep their rotation. The determinant's sign keeps mirrored transforms
	// pointing the way the inverse transpose does.
	const Basis &b = p_transform.basis;
	const Vector3 c0 = b.get_column(0);
	const Vector3 c1 = b.get_column(1);
	const Vector3 c2 = b.get_column(2);
	Basis cofactor;
	cofactor.set_columns(c1.cross(c2), c2.cross(c0), c0.cross(c1));
	Vector3 t = cofactor.xform(n);
	if (b.determinant() < 0) {
		t = -t;
	}
	real_t t_len = t.length();
	if (t_len > 0 && Math::is_finite(t_len)) {
		return t / t_len;
	}
	real_t len = n.length();
	return len > CMP_EPSILON ? n / len : Vector3();
}

// Ported from s&box PolygonMesh.cs CalcTextureBasisFromUVs
// Returns the UV gradients (UV units per meter) of the affine map through three corners.
bool calc_texture_basis_from_uvs(const Vector3 p_pos[3], const Vector2 p_uv[3], Vector3 &r_u, Vector3 &r_v) {
	const real_t epsilon = 0.000001;
	r_u = Vector3(1, 0, 0);
	r_v = Vector3(0, 1, 0);

	Vector3 e0 = p_pos[1] - p_pos[0];
	Vector3 e1 = p_pos[2] - p_pos[0];
	Vector2 t0 = p_uv[1] - p_uv[0];
	Vector2 t1 = p_uv[2] - p_uv[0];
	if (t0.length_squared() < epsilon * epsilon && t1.length_squared() < epsilon * epsilon) {
		return false;
	}
	real_t det = t0.x * t1.y - t1.x * t0.y;
	// s&box clamps a tiny determinant to epsilon; collinear UVs carry no usable mapping, so reject them.
	if (Math::abs(det) < real_t(1e-12)) {
		return false;
	}
	Vector3 texture_u = (t1.y * e0 - t0.y * e1) / det;
	Vector3 texture_v = (-t1.x * e0 + t0.x * e1) / det;
	Vector3 texture_n = texture_u.cross(texture_v);
	if (texture_n.length_squared() < real_t(1e-20)) {
		return false;
	}
	Basis texture_to_world;
	texture_to_world.set_columns(texture_u, texture_v, texture_n);
	Basis world_to_texture = texture_to_world.inverse();
	r_u = world_to_texture.rows[0];
	r_v = world_to_texture.rows[1];
	return r_u.is_finite() && r_v.is_finite();
}

// Ported from s&box PolygonMesh.cs GetBestThreeTextureBasisVerticies
// Picks the corner with the longest, most perpendicular pair of edges, and its neighbors.
void get_best_three_basis_corners(const LocalVector<Vector3> &p_positions, int r_corners[3]) {
	int n = p_positions.size();
	int best = 0;
	real_t best_heuristic = -1;
	for (int i = 0; i < n; i++) {
		int prev = (i + n - 1) % n;
		int next = (i + 1) % n;
		Vector3 e0 = p_positions[prev] - p_positions[i];
		Vector3 e1 = p_positions[next] - p_positions[i];
		real_t one_minus_dot = 1 - Math::abs(e0.normalized().dot(e1.normalized()));
		real_t heuristic = e0.length_squared() * e1.length_squared() * one_minus_dot;
		if (heuristic > best_heuristic) {
			best = i;
			best_heuristic = heuristic;
		}
	}
	r_corners[0] = best;
	r_corners[1] = (best + n - 1) % n;
	r_corners[2] = (best + 1) % n;
}

// Ported from s&box PolygonMesh.cs ComputeFaceTextureParametersFromCoordinates / ComputeFaceTextureParametersFromUVs
// Reconstructs the texture parameters of a face from its corner UVs, with positions taken through
// p_transform. Returns false when the UVs carry no mapping (all equal or collinear).
// s&box wraps the offset into one texture repeat; the exact offset is kept here so that
// parameters -> UVs -> parameters round trips without shifting UVs by whole repeats.
bool derive_parameters(const PolygonMesh *p_mesh, int p_face, const Transform3D &p_transform, TextureParameters &r_params) {
	const LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[p_face].corners;
	if (cs.size() < 3) {
		return false;
	}
	LocalVector<Vector3> positions;
	positions.resize(cs.size());
	for (uint32_t i = 0; i < cs.size(); i++) {
		positions[i] = p_transform.xform(p_mesh->vertices[cs[i].vertex]);
	}
	int best[3];
	get_best_three_basis_corners(positions, best);
	Vector3 pos[3] = { positions[best[0]], positions[best[1]], positions[best[2]] };
	Vector2 uv[3] = { cs[best[0]].uv, cs[best[1]].uv, cs[best[2]].uv };
	Vector3 grad_u, grad_v;
	if (!calc_texture_basis_from_uvs(pos, uv, grad_u, grad_v)) {
		return false;
	}
	real_t world_u_scale = grad_u.length();
	real_t world_v_scale = grad_v.length();
	if (world_u_scale < CMP_EPSILON2 || world_v_scale < CMP_EPSILON2) {
		return false;
	}
	Vector2 size = face_texture_size(p_mesh, p_face);
	r_params.u_axis = grad_u / world_u_scale;
	r_params.v_axis = grad_v / world_v_scale;
	r_params.scale = Vector2(1.0 / (size.x * world_u_scale), 1.0 / (size.y * world_v_scale));
	r_params.offset = Vector2(
			uv[0].x * size.x - r_params.u_axis.dot(pos[0]) / r_params.scale.x,
			uv[0].y * size.y - r_params.v_axis.dot(pos[0]) / r_params.scale.y);
	return r_params.scale.is_finite() && r_params.offset.is_finite();
}

TextureParameters grid_parameters(const Vector3 &p_normal) {
	TextureParameters params;
	int o = get_orientation_for_plane(p_normal);
	params.u_axis = GRID_RIGHT[o];
	params.v_axis = GRID_DOWN[o];
	return params;
}

// Ported from s&box PolygonMesh.cs ComputeFaceTextureCoordinatesFromParameters
void apply_parameters(PolygonMesh *p_mesh, int p_face, const TextureParameters &p_params, const Transform3D &p_transform) {
	Vector2 size = face_texture_size(p_mesh, p_face);
	Vector2 scale = p_params.scale;
	scale.x = is_usable_scale(Math::abs(scale.x)) ? scale.x : PolygonMesh::DEFAULT_TEXTURE_SCALE;
	scale.y = is_usable_scale(Math::abs(scale.y)) ? scale.y : PolygonMesh::DEFAULT_TEXTURE_SCALE;
	for (PolygonMesh::Corner &k : p_mesh->faces[p_face].corners) {
		Vector3 p = p_transform.xform(p_mesh->vertices[k.vertex]);
		real_t u = p_params.u_axis.dot(p) / scale.x + p_params.offset.x;
		real_t v = p_params.v_axis.dot(p) / scale.y + p_params.offset.y;
		k.uv = Vector2(u / size.x, v / size.y);
	}
}

// Parameters for an edit: derived from the UVs, or grid-aligned defaults for faces without a mapping.
TextureParameters current_parameters(const PolygonMesh *p_mesh, int p_face) {
	TextureParameters params;
	if (!derive_parameters(p_mesh, p_face, Transform3D(), params)) {
		params = grid_parameters(p_mesh->get_face_normal(p_face));
	}
	return params;
}

bool is_face_index(const PolygonMesh *p_mesh, int p_face) {
	return p_face >= 0 && p_face < int(p_mesh->faces.size());
}

// Points whose projections bound the texture extents of the faces (s&box UnionExtentsForFaces).
// s&box keeps only the six axis-extreme points; every corner is kept here so that rotated
// texture axes justify exactly.
void union_extents_for_faces(const PolygonMesh *p_mesh, const Vector<int> &p_faces, LocalVector<Vector3> &r_points) {
	for (int f : p_faces) {
		if (!is_face_index(p_mesh, f)) {
			continue;
		}
		for (const PolygonMesh::Corner &k : p_mesh->faces[f].corners) {
			r_points.push_back(p_mesh->vertices[k.vertex]);
		}
	}
}

// Ported from s&box PolygonMesh.cs GetTextureExtents
// Extents in texels (before the offset): x/y of r_min are left/top, of r_max right/bottom.
void get_texture_extents(const TextureParameters &p_params, const LocalVector<Vector3> &p_points, Vector2 &r_min, Vector2 &r_max) {
	bool first = true;
	r_min = Vector2();
	r_max = Vector2();
	for (const Vector3 &p : p_points) {
		Vector2 t(p_params.u_axis.dot(p) / p_params.scale.x, p_params.v_axis.dot(p) / p_params.scale.y);
		if (first || t.x < r_min.x) {
			r_min.x = t.x;
		}
		if (first || t.y < r_min.y) {
			r_min.y = t.y;
		}
		if (first || t.x > r_max.x) {
			r_max.x = t.x;
		}
		if (first || t.y > r_max.y) {
			r_max.y = t.y;
		}
		first = false;
	}
}

// Ported from s&box PolygonMesh.cs JustifyTextureUsingExtents
void justify_using_extents(PolygonMesh::TextureJustify p_justify, const LocalVector<Vector3> &p_points, const Vector2 &p_texture_size, TextureParameters &r_params) {
	if (!is_usable_scale(Math::abs(r_params.scale.x))) {
		r_params.scale.x = PolygonMesh::DEFAULT_TEXTURE_SCALE;
	}
	if (!is_usable_scale(Math::abs(r_params.scale.y))) {
		r_params.scale.y = PolygonMesh::DEFAULT_TEXTURE_SCALE;
	}
	if (p_justify == PolygonMesh::TEXTURE_JUSTIFY_FIT) {
		r_params.scale = Vector2(1, 1);
	}
	Vector2 top_left, bottom_right;
	get_texture_extents(r_params, p_points, top_left, bottom_right);
	Vector2 center = (top_left + bottom_right) * 0.5;
	switch (p_justify) {
		case PolygonMesh::TEXTURE_JUSTIFY_TOP: {
			r_params.offset.y = -top_left.y;
		} break;
		case PolygonMesh::TEXTURE_JUSTIFY_BOTTOM: {
			r_params.offset.y = -bottom_right.y + p_texture_size.y;
		} break;
		case PolygonMesh::TEXTURE_JUSTIFY_LEFT: {
			r_params.offset.x = -top_left.x;
		} break;
		case PolygonMesh::TEXTURE_JUSTIFY_RIGHT: {
			r_params.offset.x = -bottom_right.x + p_texture_size.x;
		} break;
		case PolygonMesh::TEXTURE_JUSTIFY_CENTER: {
			r_params.offset.x = -center.x + p_texture_size.x * 0.5;
			r_params.offset.y = -center.y + p_texture_size.y * 0.5;
		} break;
		case PolygonMesh::TEXTURE_JUSTIFY_FIT: {
			Vector2 extent = bottom_right - top_left;
			if (extent.x > CMP_EPSILON) {
				r_params.scale.x *= extent.x / p_texture_size.x;
			} else {
				r_params.scale.x = PolygonMesh::DEFAULT_TEXTURE_SCALE;
			}
			if (extent.y > CMP_EPSILON) {
				r_params.scale.y *= extent.y / p_texture_size.y;
			} else {
				r_params.scale.y = PolygonMesh::DEFAULT_TEXTURE_SCALE;
			}
			justify_using_extents(PolygonMesh::TEXTURE_JUSTIFY_TOP, p_points, p_texture_size, r_params);
			justify_using_extents(PolygonMesh::TEXTURE_JUSTIFY_LEFT, p_points, p_texture_size, r_params);
		} break;
	}
}

// Two face corners on the shared edge of two faces, as vertex indices. Returns false when the
// faces share no edge.
bool find_shared_edge(const PolygonMesh *p_mesh, int p_a, int p_b, int &r_v0, int &r_v1) {
	const LocalVector<PolygonMesh::Corner> &cs = p_mesh->faces[p_b].corners;
	Vector<Vector2i> edges_a = p_mesh->get_face_edges(p_a);
	for (uint32_t i = 0; i < cs.size(); i++) {
		int v0 = cs[i].vertex;
		int v1 = cs[(i + 1) % cs.size()].vertex;
		if (edges_a.has(PolygonMesh::make_edge(v0, v1))) {
			r_v0 = v0;
			r_v1 = v1;
			return true;
		}
	}
	return false;
}

// Ported from s&box PolygonMesh.UV.cs FaceGrouping.CalcCardinalDirectionForFace
int cardinal_direction(const Vector3 &p_normal) {
	real_t ax = Math::abs(p_normal.x);
	real_t ay = Math::abs(p_normal.y);
	real_t az = Math::abs(p_normal.z);
	int axis = ax > ay ? (ax > az ? 0 : 2) : (ay > az ? 1 : 2);
	return p_normal[axis] >= 0 ? axis : axis + 3;
}

struct FaceGroup {
	int direction = -1;
	Vector3 average_normal;
	LocalVector<int> faces;
};

} // namespace

// ---------------------------------------------------------------------------
// Parameters and per-face data

// Ported from s&box PolygonMesh.cs GetFaceTextureParameters (parameters reconstructed from the UVs).
PolygonMesh::TextureParameters PolygonMesh::get_face_texture_parameters(int p_face) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), TextureParameters());
	return current_parameters(this, p_face);
}

// Ported from s&box PolygonMesh.cs SetFaceTextureParameters
void PolygonMesh::set_face_texture_parameters(int p_face, const TextureParameters &p_params) {
	ERR_FAIL_INDEX(p_face, int(faces.size()));
	apply_parameters(this, p_face, p_params, Transform3D());
	changed();
}

// Ported from s&box PolygonMesh.cs AssignMaterialToFaces
// The texture parameters are kept, so the UVs are recomputed for the new texture size.
void PolygonMesh::set_face_material(const Vector<int> &p_faces, const Ref<Material> &p_material) {
	int index = find_or_add_material(p_material);
	for (int f : p_faces) {
		if (!is_face_index(this, f) || faces[f].material == index) {
			continue;
		}
		TextureParameters params;
		bool has_params = derive_parameters(this, f, Transform3D(), params);
		faces[f].material = index;
		if (has_params) {
			apply_parameters(this, f, params, Transform3D());
		}
	}
	changed();
}

Ref<Material> PolygonMesh::get_face_material(int p_face) const {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), Ref<Material>());
	return get_material(faces[p_face].material);
}

// Ported from s&box PolygonMesh.cs SetFaceTextureCoords
void PolygonMesh::set_face_uvs(int p_face, const Vector<Vector2> &p_uvs) {
	ERR_FAIL_INDEX(p_face, int(faces.size()));
	LocalVector<Corner> &cs = faces[p_face].corners;
	int count = MIN(int(cs.size()), p_uvs.size());
	for (int i = 0; i < count; i++) {
		cs[i].uv = p_uvs[i];
	}
	changed();
}

// Ported from s&box PolygonMesh.cs GetFaceTextureCoords
Vector<Vector2> PolygonMesh::get_face_uvs(int p_face) const {
	Vector<Vector2> r;
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), r);
	for (const Corner &k : faces[p_face].corners) {
		r.push_back(k.uv);
	}
	return r;
}

// ---------------------------------------------------------------------------
// Alignment

// The scale an alignment keeps from a face's current mapping, or DEFAULT_TEXTURE_SCALE when it has
// none. s&box resets the scale; Hammer keeps the face's scale value. Iron only has the UVs, and the
// same UVs read as "in-plane axes with scale s" or as "grid projection with scale s * |axis in
// plane|" (they differ on sloped faces). The reading whose two scales are closer to each other
// (the more uniform texture) wins, ties going to the in-plane reading. That makes both alignments
// idempotent and lets align-to-face undo the stretch of a grid projection on a slope.
static Vector2 alignment_scale(const PolygonMesh *p_mesh, int p_face, const Transform3D &p_transform, const Vector3 &p_normal) {
	const Vector2 fallback(PolygonMesh::DEFAULT_TEXTURE_SCALE, PolygonMesh::DEFAULT_TEXTURE_SCALE);
	TextureParameters prior;
	if (!derive_parameters(p_mesh, p_face, p_transform, prior) || !is_usable_scale(prior.scale.x) || !is_usable_scale(prior.scale.y)) {
		return fallback;
	}
	Vector2 in_plane = prior.scale;
	if (p_normal == Vector3()) {
		return in_plane;
	}
	TextureParameters grid = grid_parameters(p_normal);
	Vector2 projected(
			in_plane.x * (grid.u_axis - p_normal * p_normal.dot(grid.u_axis)).length(),
			in_plane.y * (grid.v_axis - p_normal * p_normal.dot(grid.v_axis)).length());
	if (!is_usable_scale(projected.x) || !is_usable_scale(projected.y)) {
		return in_plane;
	}
	real_t in_plane_spread = Math::abs(Math::log(in_plane.x / in_plane.y));
	real_t projected_spread = Math::abs(Math::log(projected.x / projected.y));
	return projected_spread < in_plane_spread - real_t(1e-4) ? projected : in_plane;
}

// Ported from s&box PolygonMesh.cs TextureAlignToGrid
// The offset is reset so the texture locks to the world grid; the scale comes from
// alignment_scale (DEFAULT_TEXTURE_SCALE for faces without a mapping, such as new faces).
void PolygonMesh::texture_align_to_grid(const Vector<int> &p_faces, const Transform3D &p_transform) {
	for (int f : p_faces) {
		if (!is_face_index(this, f) || faces[f].corners.size() < 3) {
			continue;
		}
		Vector3 normal = face_normal(this, f, p_transform);
		TextureParameters params = grid_parameters(normal);
		params.scale = alignment_scale(this, f, p_transform, normal);
		apply_parameters(this, f, params, p_transform);
	}
	changed();
}

// Ported from s&box PolygonMesh.cs TextureAlignToFace
// The axes lie in the face plane: v starts from the grid "down" vector and u = normal x v.
// Like texture_align_to_grid, the offset is reset and the scale comes from alignment_scale.
void PolygonMesh::texture_align_to_face(const Vector<int> &p_faces, const Transform3D &p_transform) {
	for (int f : p_faces) {
		if (!is_face_index(this, f) || faces[f].corners.size() < 3) {
			continue;
		}
		Vector3 normal = face_normal(this, f, p_transform);
		TextureParameters params = grid_parameters(normal);
		if (normal != Vector3()) {
			Vector3 v_axis = GRID_DOWN[get_orientation_for_plane(normal)];
			Vector3 u_axis = normal.cross(v_axis).normalized();
			v_axis = u_axis.cross(normal).normalized();
			params.u_axis = u_axis;
			params.v_axis = v_axis;
		}
		params.scale = alignment_scale(this, f, p_transform, normal);
		apply_parameters(this, f, params, p_transform);
	}
	changed();
}

// Ported from s&box PolygonMesh.cs JustifyFaceTextureParameters and FaceTool.UI.Texture.cs DoJustify
// TEXTURE_JUSTIFY_FIT fits one repeat (same as texture_fit with (1, 1)).
void PolygonMesh::texture_justify(const Vector<int> &p_faces, TextureJustify p_justify, bool p_as_group) {
	LocalVector<Vector3> group_points;
	if (p_as_group) {
		union_extents_for_faces(this, p_faces, group_points);
	}
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		LocalVector<Vector3> face_points;
		if (!p_as_group) {
			union_extents_for_faces(this, Vector<int>({ f }), face_points);
		}
		TextureParameters params = current_parameters(this, f);
		justify_using_extents(p_justify, p_as_group ? group_points : face_points, face_texture_size(this, f), params);
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// Ported from s&box FaceTool.UI.Texture.cs DoFit
// A repeat component <= 0 leaves that axis alone (s&box Fit X / Fit Y).
void PolygonMesh::texture_fit(const Vector<int> &p_faces, const Vector2 &p_repeat, bool p_as_group) {
	LocalVector<Vector3> group_points;
	if (p_as_group) {
		union_extents_for_faces(this, p_faces, group_points);
	}
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		LocalVector<Vector3> face_points;
		if (!p_as_group) {
			union_extents_for_faces(this, Vector<int>({ f }), face_points);
		}
		const LocalVector<Vector3> &points = p_as_group ? group_points : face_points;
		Vector2 size = face_texture_size(this, f);
		TextureParameters params = current_parameters(this, f);
		TextureParameters fitted = params;
		justify_using_extents(TEXTURE_JUSTIFY_FIT, points, size, fitted);
		if (p_repeat.x > 0) {
			params.scale.x = fitted.scale.x / p_repeat.x;
		}
		if (p_repeat.y > 0) {
			params.scale.y = fitted.scale.y / p_repeat.y;
		}
		if (p_repeat.x > 0) {
			justify_using_extents(TEXTURE_JUSTIFY_LEFT, points, size, params);
		}
		if (p_repeat.y > 0) {
			justify_using_extents(TEXTURE_JUSTIFY_TOP, points, size, params);
		}
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// Ported from s&box FaceTool.UI.Texture.cs DoShiftX / DoShiftY
void PolygonMesh::texture_shift(const Vector<int> &p_faces, const Vector2 &p_texels) {
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		TextureParameters params = current_parameters(this, f);
		params.offset += p_texels;
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// Ported from s&box PolygonMesh.cs SetTextureScale (FaceTool.UI.Texture.cs DoScaleX / DoScaleY).
// A zero component keeps the current scale on that axis.
void PolygonMesh::texture_scale(const Vector<int> &p_faces, const Vector2 &p_scale) {
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		TextureParameters params = current_parameters(this, f);
		if (p_scale.x != 0 && Math::is_finite(p_scale.x)) {
			params.scale.x = p_scale.x;
		}
		if (p_scale.y != 0 && Math::is_finite(p_scale.y)) {
			params.scale.y = p_scale.y;
		}
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// Ported from s&box FaceTool.UI.Texture.cs DoRotate
// Rotates both axes by p_degrees about u x v (right-handed), keeping scale and offset.
void PolygonMesh::texture_rotate(const Vector<int> &p_faces, real_t p_degrees) {
	real_t angle = Math::deg_to_rad(p_degrees);
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		TextureParameters params = current_parameters(this, f);
		Vector3 axis = params.u_axis.cross(params.v_axis);
		if (axis.length_squared() < CMP_EPSILON2) {
			continue;
		}
		axis.normalize();
		params.u_axis = params.u_axis.rotated(axis, angle).normalized();
		params.v_axis = params.v_axis.rotated(axis, angle).normalized();
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// Ported from s&box PolygonMesh.cs SetTextureOffset
void PolygonMesh::texture_set_offset(const Vector<int> &p_faces, const Vector2 &p_texels) {
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		TextureParameters params = current_parameters(this, f);
		params.offset = p_texels;
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// ---------------------------------------------------------------------------
// Wrapping

// Ported from s&box PolygonMesh.cs TextureWrapFromFace
bool PolygonMesh::texture_wrap_from_face(int p_source, int p_target) {
	if (!is_face_index(this, p_source) || !is_face_index(this, p_target) || p_source == p_target) {
		return false;
	}
	int va = -1, vb = -1;
	if (!find_shared_edge(this, p_source, p_target, va, vb)) {
		return false;
	}
	TextureParameters params;
	if (!derive_parameters(this, p_source, Transform3D(), params)) {
		return false;
	}
	Vector3 edge_a = vertices[va];
	Vector3 edge_b = vertices[vb];
	Vector3 edge_dir = edge_b - edge_a;
	if (edge_dir.length_squared() < CMP_EPSILON2) {
		return false;
	}
	edge_dir.normalize();

	Vector3 source_normal = get_face_normal(p_source);
	Vector3 target_normal = get_face_normal(p_target);
	real_t sin_angle = source_normal.cross(target_normal).dot(edge_dir);
	real_t cos_angle = source_normal.dot(target_normal);
	real_t angle = Math::atan2(sin_angle, cos_angle);

	if (!Math::is_zero_approx(angle)) {
		// Rotate the axes about the shared edge onto the target plane, then solve the offsets so
		// the UVs are unchanged at a point of the edge. Together that keeps the edge continuous.
		Vector3 wrapped_u = params.u_axis.rotated(edge_dir, angle);
		Vector3 wrapped_v = params.v_axis.rotated(edge_dir, angle);
		params.offset.x += (edge_a.dot(params.u_axis) - edge_a.dot(wrapped_u)) / params.scale.x;
		params.offset.y += (edge_a.dot(params.v_axis) - edge_a.dot(wrapped_v)) / params.scale.y;
		params.u_axis = wrapped_u;
		params.v_axis = wrapped_v;
	}

	// The source parameters are in texels of the source texture. Keep the texel mapping and
	// let apply_parameters divide by the target's texture size.
	apply_parameters(this, p_target, params, Transform3D());
	changed();
	return true;
}

// Ported from s&box PolygonMesh.cs TextureWrapFromNeighbour
bool PolygonMesh::texture_wrap_from_neighbor(int p_face, const Vector<int> &p_exclude) {
	ERR_FAIL_INDEX_V(p_face, int(faces.size()), false);
	for (const Vector2i &e : get_face_edges(p_face)) {
		for (int neighbor : get_edge_faces(e)) {
			if (neighbor == p_face || p_exclude.has(neighbor)) {
				continue;
			}
			if (texture_wrap_from_face(neighbor, p_face)) {
				return true;
			}
		}
	}
	return false;
}

// ---------------------------------------------------------------------------
// Automatic unwrap

// Ported from s&box PolygonMesh.UV.cs GroupFacesIntoBoundedIslandsByAxis / FaceGrouping / MergeCompatibleGroups
// The native s&box unwrapper (MeshUtils.GenerateUVsForTriangles) is not available, so each
// group of faces facing the same cardinal direction across smooth edges is projected onto the
// plane of its average normal (face alignment axes), and the islands are shelf-packed into the
// 0-1 square at a uniform scale, keeping their relative world sizes.
void PolygonMesh::texture_generate_uvs(const Vector<int> &p_faces) {
	HashMap<int, int> face_group;
	LocalVector<int> face_list;
	for (int f : p_faces) {
		if (is_face_index(this, f) && !face_group.has(f)) {
			face_group[f] = -1;
			face_list.push_back(f);
		}
	}
	if (face_list.is_empty()) {
		return;
	}

	LocalVector<FaceGroup> groups;
	auto assign = [&](int p_face, int p_group) {
		face_group[p_face] = p_group;
		FaceGroup &g = groups[p_group];
		real_t n = g.faces.size();
		g.faces.push_back(p_face);
		g.average_normal = (g.average_normal * n + get_face_normal(p_face)).normalized();
	};

	for (int start : face_list) {
		if (face_group[start] != -1) {
			continue;
		}
		FaceGroup g;
		g.direction = cardinal_direction(get_face_normal(start));
		groups.push_back(g);
		int group = groups.size() - 1;
		assign(start, group);
		LocalVector<int> queue;
		queue.push_back(start);
		for (uint32_t q = 0; q < queue.size(); q++) {
			int face = queue[q];
			for (const Vector2i &e : get_face_edges(face)) {
				for (int other : get_edge_faces(e)) {
					int *assigned = face_group.getptr(other);
					if (!assigned || *assigned != -1) {
						continue;
					}
					if (cardinal_direction(get_face_normal(other)) != groups[group].direction || !is_edge_smooth(e)) {
						continue;
					}
					assign(other, group);
					queue.push_back(other);
				}
			}
		}
	}

	// Merge the smallest compatible pairs: average normals within 60 degrees, joined only by smooth edges.
	auto can_merge = [&](int p_a, int p_b) {
		const real_t angle_threshold = 0.5;
		if (1 - groups[p_a].average_normal.dot(groups[p_b].average_normal) > angle_threshold) {
			return false;
		}
		int shared = 0;
		for (int face : groups[p_a].faces) {
			for (const Vector2i &e : get_face_edges(face)) {
				for (int other : get_edge_faces(e)) {
					const int *g = face_group.getptr(other);
					if (g && *g == p_b) {
						if (!is_edge_smooth(e)) {
							return false;
						}
						shared++;
					}
				}
			}
		}
		return shared > 0;
	};
	while (true) {
		int best_min = INT_MAX, best_max = INT_MAX, best_a = -1, best_b = -1;
		for (uint32_t i = 0; i < groups.size(); i++) {
			int ni = groups[i].faces.size();
			if (ni == 0 || ni > best_max) {
				continue;
			}
			for (uint32_t j = i + 1; j < groups.size(); j++) {
				int nj = groups[j].faces.size();
				if (nj == 0) {
					continue;
				}
				int pair_min = MIN(ni, nj);
				int pair_max = MAX(ni, nj);
				if (pair_min > best_min || (pair_min == best_min && pair_max >= best_max)) {
					continue;
				}
				if (!can_merge(i, j)) {
					continue;
				}
				best_min = pair_min;
				best_max = pair_max;
				best_a = i;
				best_b = j;
			}
		}
		if (best_a < 0) {
			break;
		}
		LocalVector<int> moved(groups[best_b].faces);
		groups[best_b].faces.clear();
		for (int face : moved) {
			assign(face, best_a);
		}
	}

	// Project each island and pack.
	struct Island {
		LocalVector<int> faces;
		Vector3 u_axis;
		Vector3 v_axis;
		Vector2 min;
		Vector2 size;
		Vector2 position;
	};
	LocalVector<Island> islands;
	for (const FaceGroup &g : groups) {
		if (g.faces.is_empty()) {
			continue;
		}
		Island island;
		island.faces = g.faces;
		Vector3 normal = g.average_normal.length_squared() > CMP_EPSILON2 ? g.average_normal : get_face_normal(g.faces[0]);
		Vector3 v_axis = GRID_DOWN[get_orientation_for_plane(normal)];
		Vector3 u_axis = normal.cross(v_axis).normalized();
		if (u_axis == Vector3()) {
			u_axis = normal.get_any_perpendicular();
		}
		island.u_axis = u_axis;
		island.v_axis = u_axis.cross(normal).normalized();
		bool first = true;
		Vector2 mn, mx;
		for (int face : g.faces) {
			for (const Corner &k : faces[face].corners) {
				Vector2 p(island.u_axis.dot(vertices[k.vertex]), island.v_axis.dot(vertices[k.vertex]));
				mn = first ? p : mn.min(p);
				mx = first ? p : mx.max(p);
				first = false;
			}
		}
		island.min = mn;
		island.size = mx - mn;
		islands.push_back(island);
	}

	real_t area = 0;
	real_t max_width = 0;
	for (const Island &island : islands) {
		area += island.size.x * island.size.y;
		max_width = MAX(max_width, island.size.x);
	}
	real_t row_width = MAX(max_width, Math::sqrt(area) * real_t(1.2));
	real_t padding = MAX(row_width, real_t(CMP_EPSILON)) * real_t(0.02);
	row_width += padding;

	LocalVector<int> order;
	for (uint32_t i = 0; i < islands.size(); i++) {
		order.push_back(i);
	}
	// Tallest first (stable selection by index for determinism).
	for (uint32_t i = 0; i < order.size(); i++) {
		for (uint32_t j = i + 1; j < order.size(); j++) {
			if (islands[order[j]].size.y > islands[order[i]].size.y) {
				SWAP(order[i], order[j]);
			}
		}
	}
	real_t x = padding, y = padding, shelf = 0, total_w = 0;
	for (int index : order) {
		Island &island = islands[index];
		if (x > padding && x + island.size.x + padding > row_width) {
			x = padding;
			y += shelf + padding;
			shelf = 0;
		}
		island.position = Vector2(x, y);
		x += island.size.x + padding;
		shelf = MAX(shelf, island.size.y);
		total_w = MAX(total_w, x);
	}
	real_t total_h = y + shelf + padding;
	real_t extent = MAX(total_w, total_h);
	real_t scale = extent > CMP_EPSILON ? 1 / extent : 1;

	for (const Island &island : islands) {
		for (int face : island.faces) {
			for (Corner &k : faces[face].corners) {
				Vector2 p(island.u_axis.dot(vertices[k.vertex]), island.v_axis.dot(vertices[k.vertex]));
				k.uv = (p - island.min + island.position) * scale;
			}
		}
	}
	changed();
}

// Ported from s&box PolygonMesh.cs AverageVertexUVs
void PolygonMesh::texture_average_vertex_uvs(const Vector<int> &p_vertices) {
	for (int v : p_vertices) {
		if (v < 0 || v >= int(vertices.size())) {
			continue;
		}
		Vector<int> connected = get_vertex_faces(v);
		if (connected.is_empty()) {
			continue;
		}
		LocalVector<int> corners;
		for (int f : connected) {
			corners.push_back(find_corner(f, v));
		}
		// Offset whole faces by whole repeats so the corners on the vertex are as close as possible.
		Vector2 uv0 = faces[connected[0]].corners[corners[0]].uv;
		for (int i = 1; i < connected.size(); i++) {
			Vector2 delta = uv0 - faces[connected[i]].corners[corners[i]].uv;
			Vector2 shift(int(delta.x + (delta.x < 0 ? -0.5 : 0.5)), int(delta.y + (delta.y < 0 ? -0.5 : 0.5)));
			if (shift != Vector2()) {
				for (Corner &k : faces[connected[i]].corners) {
					k.uv += shift;
				}
			}
		}
		// Then average the remaining difference.
		Vector2 sum;
		for (int i = 0; i < connected.size(); i++) {
			sum += faces[connected[i]].corners[corners[i]].uv;
		}
		Vector2 average = sum / real_t(connected.size());
		for (int i = 0; i < connected.size(); i++) {
			faces[connected[i]].corners[corners[i]].uv = average;
		}
	}
	changed();
}

// Hotspot texturing. Ported in spirit from s&box FaceTool.Texture.cs ComputeHotspotUVsForFaces
// (AlignUVsToEdge, RescaleUVsToRectangle); the rectangle choice (RectAssetData.FindBestSubrectForUVIsland)
// is not part of s&box's public source, so it is implemented here: each face is laid out with
// face alignment axes, the rectangle whose texel aspect best matches the face (optionally
// rotated 90 degrees) wins, with the size in texels (face size / p_texel_scale) as a weaker
// tie breaker, and the face is stretched onto that rectangle.
void PolygonMesh::texture_apply_hotspot(const Vector<int> &p_faces, const Vector<Rect2> &p_rects, bool p_allow_rotation, real_t p_texel_scale) {
	if (p_rects.is_empty()) {
		return;
	}
	const real_t size_weight = 0.25;
	for (int f : p_faces) {
		if (!is_face_index(this, f) || faces[f].corners.size() < 3) {
			continue;
		}
		Vector3 normal = get_face_normal(f);
		if (normal == Vector3()) {
			continue;
		}
		Vector3 v_axis = GRID_DOWN[get_orientation_for_plane(normal)];
		Vector3 u_axis = normal.cross(v_axis).normalized();
		v_axis = u_axis.cross(normal).normalized();

		LocalVector<Corner> &cs = faces[f].corners;
		LocalVector<Vector2> local;
		Vector2 mn, mx;
		for (uint32_t i = 0; i < cs.size(); i++) {
			Vector2 p(u_axis.dot(vertices[cs[i].vertex]), v_axis.dot(vertices[cs[i].vertex]));
			local.push_back(p);
			mn = i == 0 ? p : mn.min(p);
			mx = i == 0 ? p : mx.max(p);
		}
		Vector2 extent = mx - mn;
		if (extent.x < CMP_EPSILON || extent.y < CMP_EPSILON) {
			continue;
		}

		Vector2 texture_size = face_texture_size(this, f);
		int best_rect = -1;
		bool best_rotated = false;
		real_t best_score = Math::INF;
		for (int r = 0; r < p_rects.size(); r++) {
			Vector2 rect_texels = p_rects[r].size.abs() * texture_size;
			if (rect_texels.x < CMP_EPSILON || rect_texels.y < CMP_EPSILON) {
				continue;
			}
			for (int rotation = 0; rotation < (p_allow_rotation ? 2 : 1); rotation++) {
				Vector2 face_size = rotation ? Vector2(extent.y, extent.x) : extent;
				real_t score = Math::abs(Math::log((face_size.x / face_size.y) / (rect_texels.x / rect_texels.y)));
				if (p_texel_scale > 0) {
					Vector2 face_texels = face_size / p_texel_scale;
					score += size_weight * Math::abs(Math::log(Math::sqrt((face_texels.x * face_texels.y) / (rect_texels.x * rect_texels.y))));
				}
				if (score < best_score - CMP_EPSILON) {
					best_score = score;
					best_rect = r;
					best_rotated = rotation == 1;
				}
			}
		}
		if (best_rect < 0) {
			continue;
		}
		const Rect2 &rect = p_rects[best_rect];
		for (uint32_t i = 0; i < cs.size(); i++) {
			// Normalized face coordinates: a to the right, b down.
			real_t a = (local[i].x - mn.x) / extent.x;
			real_t b = (local[i].y - mn.y) / extent.y;
			if (best_rotated) {
				// Quarter turn (a, b) -> (1 - b, a), orientation preserving.
				cs[i].uv = rect.position + Vector2((1 - b) * rect.size.x, a * rect.size.y);
			} else {
				cs[i].uv = rect.position + Vector2(a * rect.size.x, b * rect.size.y);
			}
		}
	}
	changed();
}

// s&box keeps hotspot rectangles in a .rect asset that the material points to (RectAssetData,
// "SubrectDefinition"). Iron keeps them on the material itself, as metadata.
Vector<Rect2> PolygonMesh::get_material_hotspot_rects(const Ref<Material> &p_material) {
	Vector<Rect2> r;
	if (p_material.is_null() || !p_material->has_meta(HOTSPOT_RECTS_META)) {
		return r;
	}
	Array rects = p_material->get_meta(HOTSPOT_RECTS_META);
	for (int i = 0; i < rects.size(); i++) {
		if (rects[i].get_type() == Variant::RECT2) {
			Rect2 rect = Rect2(rects[i]).abs();
			if (rect.size.x > CMP_EPSILON && rect.size.y > CMP_EPSILON) {
				r.push_back(rect);
			}
		}
	}
	return r;
}

void PolygonMesh::set_material_hotspot_rects(const Ref<Material> &p_material, const Vector<Rect2> &p_rects) {
	ERR_FAIL_COND(p_material.is_null());
	if (p_rects.is_empty()) {
		p_material->remove_meta(HOTSPOT_RECTS_META);
		return;
	}
	Array rects;
	for (const Rect2 &rect : p_rects) {
		rects.push_back(rect.abs());
	}
	p_material->set_meta(HOTSPOT_RECTS_META, rects);
}

Vector<Rect2> PolygonMesh::make_hotspot_grid(int p_columns, int p_rows) {
	Vector<Rect2> r;
	int columns = MAX(1, p_columns);
	int rows = MAX(1, p_rows);
	for (int y = 0; y < rows; y++) {
		for (int x = 0; x < columns; x++) {
			r.push_back(Rect2(real_t(x) / columns, real_t(y) / rows, real_t(1) / columns, real_t(1) / rows));
		}
	}
	return r;
}

// Ported from s&box FaceTool.UI.Texture.cs DoScaleX / DoScaleY (the scale step buttons double or
// halve the scale).
void PolygonMesh::texture_scale_by(const Vector<int> &p_faces, const Vector2 &p_factor) {
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		TextureParameters params = current_parameters(this, f);
		for (int axis = 0; axis < 2; axis++) {
			real_t scaled = params.scale[axis] * p_factor[axis];
			if (p_factor[axis] > 0 && is_usable_scale(scaled)) {
				params.scale[axis] = scaled;
			}
		}
		apply_parameters(this, f, params, Transform3D());
	}
	changed();
}

// ---------------------------------------------------------------------------
// Fast Texture Tool. Ported from s&box game/addons/tools/Code/Editor/RectEditor/
// (EdgeAwareFaceUnwrapper.cs and MeshRectangle.cs ApplyMapping, ApplyFastTextureTransforms and
// GetRectangleRelativePositions).

namespace {

// The faces as one 2D island: one position per face corner, faces[i] starting at base[i].
struct UnwrapIsland {
	LocalVector<int> faces;
	LocalVector<int> base;
	LocalVector<Vector3> positions; // 3D corner positions.
	LocalVector<Vector2> uvs; // Unwrapped corner positions.
};

int island_corners(const UnwrapIsland &p_island, uint32_t p_face) {
	uint32_t end = p_face + 1 < p_island.base.size() ? uint32_t(p_island.base[p_face + 1]) : p_island.positions.size();
	return int(end) - p_island.base[p_face];
}

// EdgeAwareFaceUnwrapper.UnwrapFirstFace, offset by p_origin for islands after the first.
void unwrap_seed_face(UnwrapIsland &r_island, uint32_t p_face, bool p_straighten, const Vector2 &p_origin) {
	const int b = r_island.base[p_face];
	const int n = island_corners(r_island, p_face);
	const LocalVector<Vector3> &p = r_island.positions;
	if (p_straighten && n == 4) {
		real_t width = p[b].distance_to(p[b + 1]);
		real_t height = p[b].distance_to(p[b + 3]);
		r_island.uvs[b] = p_origin;
		r_island.uvs[b + 1] = p_origin + Vector2(width, 0);
		r_island.uvs[b + 2] = p_origin + Vector2(width, height);
		r_island.uvs[b + 3] = p_origin + Vector2(0, height);
		return;
	}
	Vector3 u_dir = (p[b + 1] - p[b]).normalized();
	Vector3 normal = u_dir.cross((p[b + 2] - p[b]).normalized()).normalized();
	Vector3 v_dir = normal.cross(u_dir);
	for (int i = 0; i < n; i++) {
		Vector3 relative = p[b + i] - p[b];
		r_island.uvs[b + i] = p_origin + Vector2(relative.dot(u_dir), relative.dot(v_dir));
	}
}

// EdgeAwareFaceUnwrapper.FindSharedVertices: an edge of p_face matching an edge of p_other by position.
bool unwrap_shared_edge(const UnwrapIsland &p_island, uint32_t p_face, uint32_t p_other, int &r_a, int &r_b, Vector2 &r_uv_a, Vector2 &r_uv_b) {
	const real_t tolerance = 0.001;
	const int b1 = p_island.base[p_face];
	const int n1 = island_corners(p_island, p_face);
	const int b2 = p_island.base[p_other];
	const int n2 = island_corners(p_island, p_other);
	const LocalVector<Vector3> &p = p_island.positions;
	for (int i = 0; i < n1; i++) {
		int a1 = b1 + i;
		int a2 = b1 + (i + 1) % n1;
		for (int j = 0; j < n2; j++) {
			int o1 = b2 + j;
			int o2 = b2 + (j + 1) % n2;
			if (p[a1].distance_to(p[o1]) < tolerance && p[a2].distance_to(p[o2]) < tolerance) {
				r_a = a1;
				r_b = a2;
				r_uv_a = p_island.uvs[o1];
				r_uv_b = p_island.uvs[o2];
				return true;
			}
			if (p[a1].distance_to(p[o2]) < tolerance && p[a2].distance_to(p[o1]) < tolerance) {
				r_a = a1;
				r_b = a2;
				r_uv_a = p_island.uvs[o2];
				r_uv_b = p_island.uvs[o1];
				return true;
			}
		}
	}
	return false;
}

// EdgeAwareFaceUnwrapper.UnfoldQuadStraight and UnfoldGeometric.
void unwrap_unfold_face(UnwrapIsland &r_island, uint32_t p_face, int p_a, int p_b, const Vector2 &p_uv_a, const Vector2 &p_uv_b, bool p_straighten) {
	const int b = r_island.base[p_face];
	const int n = island_corners(r_island, p_face);
	const LocalVector<Vector3> &p = r_island.positions;
	r_island.uvs[p_a] = p_uv_a;
	r_island.uvs[p_b] = p_uv_b;
	if (p_straighten && n == 4) {
		// Extrude the shared edge perpendicularly by the average length of the connecting sides,
		// so strips of quads stay straight even where the mesh curves.
		Vector2 uv_vec = p_uv_b - p_uv_a;
		real_t uv_len = uv_vec.length();
		Vector2 uv_dir = uv_len > real_t(1e-6) ? uv_vec / uv_len : Vector2(1, 0);
		Vector2 uv_perp(-uv_dir.y, uv_dir.x);
		int ptr_a = p_a - b;
		int ptr_b = p_b - b;
		int to_a;
		int to_b;
		if ((ptr_a + 1) % 4 == ptr_b) {
			to_b = b + (ptr_b + 1) % 4;
			to_a = b + (ptr_a + 3) % 4;
		} else {
			to_a = b + (ptr_a + 1) % 4;
			to_b = b + (ptr_b + 3) % 4;
		}
		real_t len = (p[p_a].distance_to(p[to_a]) + p[p_b].distance_to(p[to_b])) * real_t(0.5);
		r_island.uvs[to_a] = p_uv_a + uv_perp * len;
		r_island.uvs[to_b] = p_uv_b + uv_perp * len;
		return;
	}
	// Project the face onto the plane of the shared edge, keeping its angles.
	Vector3 edge_3d = p[p_b] - p[p_a];
	Vector2 edge_2d = p_uv_b - p_uv_a;
	Vector3 third;
	for (int i = 0; i < n; i++) {
		if (b + i != p_a && b + i != p_b) {
			third = p[b + i];
			break;
		}
	}
	Vector3 face_normal = edge_3d.cross(third - p[p_a]).normalized();
	Vector3 local_u = edge_3d.normalized();
	Vector3 local_v = face_normal.cross(local_u);
	Vector2 dir_2d = edge_2d.normalized();
	Vector2 perp_2d(-dir_2d.y, dir_2d.x);
	real_t edge_len = edge_3d.length();
	real_t scale = edge_len > 0 ? edge_2d.length() / edge_len : real_t(1);
	for (int i = 0; i < n; i++) {
		if (b + i == p_a || b + i == p_b) {
			continue;
		}
		Vector3 relative = p[b + i] - p[p_a];
		r_island.uvs[b + i] = p_uv_a + dir_2d * relative.dot(local_u) * scale + perp_2d * relative.dot(local_v) * scale;
	}
}

// EdgeAwareFaceUnwrapper.Unwrap. Faces that share no edge with the rest start islands of their own,
// placed beside the earlier ones (s&box leaves them at the origin).
void unwrap_faces(UnwrapIsland &r_island, bool p_straighten) {
	const uint32_t count = r_island.faces.size();
	LocalVector<bool> done;
	done.resize(count);
	for (uint32_t i = 0; i < count; i++) {
		done[i] = false;
	}
	LocalVector<uint32_t> processed;
	while (processed.size() < count) {
		uint32_t seed = 0;
		while (done[seed]) {
			seed++;
		}
		Vector2 origin;
		if (!processed.is_empty()) {
			real_t max_x = -Math::INF;
			real_t min_y = Math::INF;
			for (uint32_t f : processed) {
				for (int c = 0; c < island_corners(r_island, f); c++) {
					max_x = MAX(max_x, r_island.uvs[r_island.base[f] + c].x);
					min_y = MIN(min_y, r_island.uvs[r_island.base[f] + c].y);
				}
			}
			origin = Vector2(max_x + real_t(0.1), min_y);
		}
		unwrap_seed_face(r_island, seed, p_straighten, origin);
		done[seed] = true;
		processed.push_back(seed);
		bool progress = true;
		while (progress) {
			progress = false;
			for (uint32_t f = 0; f < count; f++) {
				if (done[f]) {
					continue;
				}
				for (uint32_t other : processed) {
					int a, b;
					Vector2 uv_a, uv_b;
					if (unwrap_shared_edge(r_island, f, other, a, b, uv_a, uv_b)) {
						unwrap_unfold_face(r_island, f, a, b, uv_a, uv_b, p_straighten);
						done[f] = true;
						processed.push_back(f);
						progress = true;
						break;
					}
				}
			}
		}
	}
}

} // namespace

bool PolygonMesh::texture_map_to_rect(const Vector<int> &p_faces, const Rect2 &p_rect, FastTextureMapping p_mode, int p_flags, const Vector2 &p_repeat, const Vector3 &p_planar_u, const Vector3 &p_planar_v) {
	UnwrapIsland island;
	HashSet<int> seen;
	for (int f : p_faces) {
		if (!is_face_index(this, f) || faces[f].corners.size() < 3 || seen.has(f)) {
			continue;
		}
		seen.insert(f);
		island.faces.push_back(f);
		island.base.push_back(island.positions.size());
		for (const Corner &k : faces[f].corners) {
			island.positions.push_back(vertices[k.vertex]);
			island.uvs.push_back(k.uv);
		}
	}
	if (island.faces.is_empty()) {
		return false;
	}

	switch (p_mode) {
		case FAST_TEXTURE_UNWRAP_SQUARE:
		case FAST_TEXTURE_UNWRAP_CONFORMING: {
			const bool straighten = p_mode == FAST_TEXTURE_UNWRAP_SQUARE;
			unwrap_faces(island, straighten);
			// The unwrap lays the first face out counterclockwise with Y up. Map Y to V so the texture
			// is not mirrored on the front of the face: U x V points into the face, as with grid
			// alignment.
			const int b = island.base[0];
			const LocalVector<Vector3> &p = island.positions;
			Vector3 y_dir = (straighten && island_corners(island, 0) == 4) ? p[b + 3] - p[b] : p[b + 2] - p[b];
			Vector3 layout_normal = (p[b + 1] - p[b]).cross(y_dir);
			if (layout_normal.dot(get_face_normal(island.faces[0])) > 0) {
				for (Vector2 &uv : island.uvs) {
					uv.y = -uv.y;
				}
			}
		} break;
		case FAST_TEXTURE_PLANAR: {
			Vector3 u = p_planar_u.normalized();
			Vector3 v = p_planar_v.normalized();
			ERR_FAIL_COND_V_MSG(u.is_zero_approx() || v.is_zero_approx(), false, "Planar mapping needs two axes.");
			for (uint32_t i = 0; i < island.positions.size(); i++) {
				island.uvs[i] = Vector2(u.dot(island.positions[i]), v.dot(island.positions[i]));
			}
		} break;
		case FAST_TEXTURE_USE_EXISTING:
			break; // The UVs are already in island.uvs.
	}

	auto bounds = [&](Vector2 &r_min, Vector2 &r_max) {
		r_min = island.uvs[0];
		r_max = island.uvs[0];
		for (const Vector2 &uv : island.uvs) {
			r_min = r_min.min(uv);
			r_max = r_max.max(uv);
		}
	};
	Vector2 mn, mx;
	if (p_mode != FAST_TEXTURE_USE_EXISTING) {
		// MeshRectangle.ApplyFastTextureTransforms.
		if (p_flags & FAST_TEXTURE_ALIGN_V) {
			bounds(mn, mx);
			Vector2 center = (mn + mx) * real_t(0.5);
			for (Vector2 &uv : island.uvs) {
				Vector2 relative = uv - center;
				uv = center + Vector2(-relative.y, relative.x);
			}
		}
		bounds(mn, mx);
		for (Vector2 &uv : island.uvs) {
			if (p_flags & FAST_TEXTURE_FLIP_HORIZONTAL) {
				uv.x = mn.x + mx.x - uv.x;
			}
			if (p_flags & FAST_TEXTURE_FLIP_VERTICAL) {
				uv.y = mn.y + mx.y - uv.y;
			}
		}
	}

	// MeshRectangle.GetRectangleRelativePositions: normalize the island, tile it, fit it into the rectangle.
	bounds(mn, mx);
	Vector2 size = mx - mn;
	if (size.x < CMP_EPSILON && size.y < CMP_EPSILON) {
		return false;
	}
	Rect2 rect = p_rect.abs();
	Vector2 repeat(MAX(real_t(0), p_repeat.x), MAX(real_t(0), p_repeat.y));
	if (repeat.x == 0 || repeat.y == 0) {
		// Keep texels square: the repeat on the free axis follows the island and rectangle aspects.
		Vector2 rect_texels = rect.size * face_texture_size(this, island.faces[0]);
		real_t island_aspect = size.x / MAX(size.y, real_t(1e-6));
		real_t rect_aspect = rect_texels.x / MAX(rect_texels.y, real_t(1e-6));
		if (repeat.x == 0 && repeat.y == 0) {
			repeat.y = 1;
		}
		if (repeat.x == 0) {
			repeat.x = repeat.y * island_aspect / MAX(rect_aspect, real_t(1e-6));
		} else {
			repeat.y = repeat.x * rect_aspect / MAX(island_aspect, real_t(1e-6));
		}
	}
	for (uint32_t i = 0; i < island.faces.size(); i++) {
		LocalVector<Corner> &cs = faces[island.faces[i]].corners;
		for (uint32_t c = 0; c < cs.size(); c++) {
			Vector2 uv = island.uvs[island.base[i] + c];
			Vector2 normalized(size.x > CMP_EPSILON ? (uv.x - mn.x) / size.x : 0, size.y > CMP_EPSILON ? (uv.y - mn.y) / size.y : 0);
			cs[c].uv = rect.position + normalized * repeat * rect.size;
		}
	}
	changed();
	return true;
}

// ---------------------------------------------------------------------------
// Paint (s&box VertexPaintTool writes the Colors / Blends half-edge streams).

void PolygonMesh::set_vertex_color(int p_vertex, const Color &p_color) {
	ERR_FAIL_INDEX(p_vertex, int(vertices.size()));
	for (int f : get_vertex_faces(p_vertex)) {
		for (Corner &k : faces[f].corners) {
			if (k.vertex == p_vertex) {
				k.color = p_color;
			}
		}
	}
	changed();
}

// The average over the corners on the vertex (white when no face uses it).
Color PolygonMesh::get_vertex_color(int p_vertex) const {
	ERR_FAIL_INDEX_V(p_vertex, int(vertices.size()), Color(1, 1, 1, 1));
	Color sum(0, 0, 0, 0);
	int count = 0;
	for (int f : get_vertex_faces(p_vertex)) {
		for (const Corner &k : faces[f].corners) {
			if (k.vertex == p_vertex) {
				sum += k.color;
				count++;
			}
		}
	}
	return count ? sum / real_t(count) : Color(1, 1, 1, 1);
}

void PolygonMesh::set_vertex_blend(int p_vertex, const Color &p_blend) {
	ERR_FAIL_INDEX(p_vertex, int(vertices.size()));
	for (int f : get_vertex_faces(p_vertex)) {
		for (Corner &k : faces[f].corners) {
			if (k.vertex == p_vertex) {
				k.blend = p_blend;
			}
		}
	}
	changed();
}

// The average over the corners on the vertex (Color(1, 0, 0, 0) when no face uses it).
Color PolygonMesh::get_vertex_blend(int p_vertex) const {
	ERR_FAIL_INDEX_V(p_vertex, int(vertices.size()), Color(1, 0, 0, 0));
	Color sum(0, 0, 0, 0);
	int count = 0;
	for (int f : get_vertex_faces(p_vertex)) {
		for (const Corner &k : faces[f].corners) {
			if (k.vertex == p_vertex) {
				sum += k.blend;
				count++;
			}
		}
	}
	return count ? sum / real_t(count) : Color(1, 0, 0, 0);
}

void PolygonMesh::set_face_color(const Vector<int> &p_faces, const Color &p_color) {
	for (int f : p_faces) {
		if (!is_face_index(this, f)) {
			continue;
		}
		for (Corner &k : faces[f].corners) {
			k.color = p_color;
		}
	}
	changed();
}
