/**************************************************************************/
/*  polygon_mesh_bind.cpp                                                 */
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

// PolygonMesh ClassDB bindings, so C#, scripts, the CLI and agents can build and edit maps.
//
// Binds the PolygonMesh API, whose operations and data model are ported from s&box,
// Facepunch/sbox-public engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh*.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "core/object/class_db.h"
#include "scene/resources/3d/polygon_mesh.h"

#ifndef PHYSICS_3D_DISABLED
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#endif // PHYSICS_3D_DISABLED

TypedArray<Vector2i> PolygonMesh::_edges_to_array(const Vector<Vector2i> &p_edges) {
	TypedArray<Vector2i> r;
	r.resize(p_edges.size());
	for (int i = 0; i < p_edges.size(); i++) {
		r[i] = p_edges[i];
	}
	return r;
}

Vector<Vector2i> PolygonMesh::_array_to_edges(const TypedArray<Vector2i> &p_edges) {
	Vector<Vector2i> r;
	for (int i = 0; i < p_edges.size(); i++) {
		Vector2i e = p_edges[i];
		r.push_back(make_edge(e.x, e.y));
	}
	return r;
}

TypedArray<Material> PolygonMesh::_b_get_materials() const {
	TypedArray<Material> r;
	for (const Ref<Material> &m : materials) {
		r.push_back(m);
	}
	return r;
}

void PolygonMesh::_b_set_materials(const TypedArray<Material> &p_materials) {
	Vector<Ref<Material>> ms;
	for (int i = 0; i < p_materials.size(); i++) {
		ms.push_back(p_materials[i]);
	}
	set_materials(ms);
}

TypedArray<Vector2i> PolygonMesh::_b_get_edges() const {
	return _edges_to_array(get_edges());
}

PackedInt32Array PolygonMesh::_b_get_edge_faces(const Vector2i &p_edge) const {
	return get_edge_faces(make_edge(p_edge.x, p_edge.y));
}

TypedArray<Vector2i> PolygonMesh::_b_get_vertex_edges(int p_vertex) const {
	return _edges_to_array(get_vertex_edges(p_vertex));
}

TypedArray<Vector2i> PolygonMesh::_b_get_face_edges(int p_face) const {
	return _edges_to_array(get_face_edges(p_face));
}

void PolygonMesh::_b_set_edge_smoothing(const TypedArray<Vector2i> &p_edges, EdgeSmoothing p_mode) {
	set_edge_smoothing(_array_to_edges(p_edges), p_mode);
}

TypedArray<Vector2i> PolygonMesh::_b_find_edge_loop(const Vector2i &p_edge) const {
	return _edges_to_array(find_edge_loop(make_edge(p_edge.x, p_edge.y)));
}

TypedArray<Vector2i> PolygonMesh::_b_find_edge_ring(const Vector2i &p_edge) const {
	return _edges_to_array(find_edge_ring(make_edge(p_edge.x, p_edge.y)));
}

TypedArray<Vector2i> PolygonMesh::_b_grow_edges(const TypedArray<Vector2i> &p_edges) const {
	return _edges_to_array(grow_edges(_array_to_edges(p_edges)));
}

TypedArray<Vector2i> PolygonMesh::_b_shrink_edges(const TypedArray<Vector2i> &p_edges) const {
	return _edges_to_array(shrink_edges(_array_to_edges(p_edges)));
}

TypedArray<Vector2i> PolygonMesh::_b_find_boundary_edges(const PackedInt32Array &p_faces) const {
	return _edges_to_array(find_boundary_edges(p_faces));
}

TypedArray<Vector2i> PolygonMesh::_b_find_open_edges() const {
	return _edges_to_array(find_open_edges());
}

TypedArray<Vector2i> PolygonMesh::_b_faces_to_edges(const PackedInt32Array &p_faces) const {
	return _edges_to_array(faces_to_edges(p_faces));
}

PackedInt32Array PolygonMesh::_b_edges_to_vertices(const TypedArray<Vector2i> &p_edges) const {
	return edges_to_vertices(_array_to_edges(p_edges));
}

TypedArray<Vector2i> PolygonMesh::_b_vertices_to_edges(const PackedInt32Array &p_vertices, bool p_both) const {
	return _edges_to_array(vertices_to_edges(p_vertices, p_both));
}

PackedInt32Array PolygonMesh::_b_edges_to_faces(const TypedArray<Vector2i> &p_edges, bool p_all) const {
	return edges_to_faces(_array_to_edges(p_edges), p_all);
}

PackedInt32Array PolygonMesh::_b_bevel_vertices(const PackedInt32Array &p_vertices, real_t p_distance) {
	Vector<int> r;
	bevel_vertices(p_vertices, p_distance, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_extrude_vertices(const PackedInt32Array &p_vertices, real_t p_offset, real_t p_base_width) {
	Vector<int> r;
	extrude_vertices(p_vertices, p_offset, p_base_width, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_split_edges(const TypedArray<Vector2i> &p_edges, int p_cuts) {
	return split_edges(_array_to_edges(p_edges), p_cuts);
}

TypedArray<Vector2i> PolygonMesh::_b_connect_edges(const TypedArray<Vector2i> &p_edges) {
	Vector<Vector2i> r;
	connect_edges(_array_to_edges(p_edges), &r);
	return _edges_to_array(r);
}

void PolygonMesh::_b_collapse_edges(const TypedArray<Vector2i> &p_edges) {
	collapse_edges(_array_to_edges(p_edges));
}

void PolygonMesh::_b_dissolve_edges(const TypedArray<Vector2i> &p_edges) {
	dissolve_edges(_array_to_edges(p_edges));
}

PackedInt32Array PolygonMesh::_b_bevel_edges(const TypedArray<Vector2i> &p_edges, real_t p_distance, int p_segments, BevelShape p_shape) {
	Vector<int> r;
	bevel_edges(_array_to_edges(p_edges), p_distance, p_segments, p_shape, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_bridge_edges(const TypedArray<Vector2i> &p_a, const TypedArray<Vector2i> &p_b, int p_steps) {
	Vector<int> r;
	bridge_edges(_array_to_edges(p_a), _array_to_edges(p_b), p_steps, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_bridge_edges_interpolated(const TypedArray<Vector2i> &p_a, const TypedArray<Vector2i> &p_b, int p_steps, int p_twist, real_t p_from_bend, real_t p_to_bend) {
	BridgeParameters parameters;
	parameters.steps = p_steps;
	parameters.twist = p_twist;
	parameters.from_bend = p_from_bend;
	parameters.to_bend = p_to_bend;
	Vector<int> r;
	bridge_edges_interpolated(_array_to_edges(p_a), _array_to_edges(p_b), parameters, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_bridge_faces(const PackedInt32Array &p_faces, int p_steps, int p_twist, real_t p_from_bend, real_t p_to_bend) {
	BridgeParameters parameters;
	parameters.steps = p_steps;
	parameters.twist = p_twist;
	parameters.from_bend = p_from_bend;
	parameters.to_bend = p_to_bend;
	Vector<int> r;
	bridge_faces(p_faces, parameters, &r);
	return r;
}

TypedArray<Vector2i> PolygonMesh::_b_extend_edges(const TypedArray<Vector2i> &p_edges, real_t p_amount) {
	Vector<Vector2i> r;
	extend_edges(_array_to_edges(p_edges), p_amount, &r);
	return _edges_to_array(r);
}

TypedArray<Vector2i> PolygonMesh::_b_extrude_edges(const TypedArray<Vector2i> &p_edges, const Vector3 &p_offset) {
	Vector<Vector2i> r;
	extrude_edges(_array_to_edges(p_edges), p_offset, &r);
	return _edges_to_array(r);
}

bool PolygonMesh::_b_arch_edges(const TypedArray<Vector2i> &p_edges, real_t p_height, int p_segments) {
	return arch_edges(_array_to_edges(p_edges), p_height, p_segments);
}

TypedArray<Vector2i> PolygonMesh::_b_cut_face(int p_face, const PackedVector3Array &p_points) {
	Vector<Vector2i> r;
	cut_face(p_face, p_points, &r);
	return _edges_to_array(r);
}

TypedArray<Vector2i> PolygonMesh::_b_cut_path(const PackedVector3Array &p_points) {
	Vector<Vector2i> r;
	cut_path(p_points, &r);
	return _edges_to_array(r);
}

PackedVector3Array PolygonMesh::_b_get_loop_cut_points(const Vector2i &p_edge, real_t p_t) const {
	return get_loop_cut_points(p_edge, p_t);
}

TypedArray<Vector2i> PolygonMesh::_b_loop_cut(const Vector2i &p_edge, real_t p_t) {
	Vector<Vector2i> r;
	loop_cut(p_edge, p_t, &r);
	return _edges_to_array(r);
}

PackedInt32Array PolygonMesh::_b_extrude_faces(const PackedInt32Array &p_faces, real_t p_distance) {
	// The caps keep the indices of p_faces; return the new side faces.
	Vector<int> caps, sides;
	if (!extrude_faces(p_faces, p_distance, &caps, &sides)) {
		return PackedInt32Array();
	}
	return sides;
}

PackedInt32Array PolygonMesh::_b_extrude_faces_by_offset(const PackedInt32Array &p_faces, const Vector3 &p_offset) {
	Vector<int> caps, sides;
	if (!extrude_faces_by_offset(p_faces, p_offset, &caps, &sides)) {
		return PackedInt32Array();
	}
	return sides;
}

PackedInt32Array PolygonMesh::_b_inset_faces(const PackedInt32Array &p_faces, real_t p_distance, bool p_individual) {
	Vector<int> r;
	if (!inset_faces(p_faces, p_distance, p_individual, &r)) {
		return PackedInt32Array();
	}
	return r;
}

PackedInt32Array PolygonMesh::_b_detach_faces(const PackedInt32Array &p_faces) {
	Vector<int> r;
	detach_faces(p_faces, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_quad_slice_faces(const PackedInt32Array &p_faces, int p_cuts_x, int p_cuts_y) {
	Vector<int> r;
	quad_slice_faces(p_faces, p_cuts_x, p_cuts_y, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_thicken_faces(const PackedInt32Array &p_faces, real_t p_amount) {
	Vector<int> r;
	thicken_faces(p_faces, p_amount, &r);
	return r;
}

PackedInt32Array PolygonMesh::_b_duplicate_faces(const PackedInt32Array &p_faces, const Vector3 &p_offset) {
	Vector<int> r;
	duplicate_faces(p_faces, p_offset, &r);
	return r;
}

Dictionary PolygonMesh::_b_get_face_texture_parameters(int p_face) const {
	TextureParameters t = get_face_texture_parameters(p_face);
	Dictionary d;
	d["u_axis"] = t.u_axis;
	d["v_axis"] = t.v_axis;
	d["scale"] = t.scale;
	d["offset"] = t.offset;
	return d;
}

void PolygonMesh::_b_set_face_texture_parameters(int p_face, const Dictionary &p_params) {
	TextureParameters t = get_face_texture_parameters(p_face);
	t.u_axis = p_params.get("u_axis", t.u_axis);
	t.v_axis = p_params.get("v_axis", t.v_axis);
	t.scale = p_params.get("scale", t.scale);
	t.offset = p_params.get("offset", t.offset);
	set_face_texture_parameters(p_face, t);
}

void PolygonMesh::_b_texture_apply_hotspot(const PackedInt32Array &p_faces, const TypedArray<Rect2> &p_rects, bool p_allow_rotation, real_t p_texel_scale) {
	Vector<Rect2> rects;
	for (int i = 0; i < p_rects.size(); i++) {
		rects.push_back(p_rects[i]);
	}
	texture_apply_hotspot(p_faces, rects, p_allow_rotation, p_texel_scale);
}

TypedArray<Vector2i> PolygonMesh::_b_find_edge_ribs(const TypedArray<Vector2i> &p_edges) const {
	return _edges_to_array(find_edge_ribs(_array_to_edges(p_edges)));
}

TypedArray<Vector2i> PolygonMesh::_b_find_shortest_edge_path(const Vector2i &p_from, const Vector2i &p_to) const {
	return _edges_to_array(find_shortest_edge_path(p_from, p_to));
}

PackedInt32Array PolygonMesh::_b_find_faces_by_normal(int p_face, real_t p_max_angle, bool p_same_material) const {
	return find_faces_by_normal(p_face, p_max_angle, p_same_material);
}

PackedInt32Array PolygonMesh::_b_find_shortest_vertex_path(int p_from, int p_to) const {
	return find_shortest_vertex_path(p_from, p_to);
}

PackedInt32Array PolygonMesh::_b_find_connected_faces(const Vector<int> &p_faces) const {
	return find_connected_faces(p_faces);
}

PackedInt32Array PolygonMesh::_b_find_connected_vertices(const Vector<int> &p_vertices) const {
	return find_connected_vertices(p_vertices);
}

PackedInt32Array PolygonMesh::_b_find_shortest_face_path(int p_from, int p_to) const {
	return find_shortest_face_path(p_from, p_to);
}

TypedArray<Rect2> PolygonMesh::_b_get_material_hotspot_rects(const Ref<Material> &p_material) {
	TypedArray<Rect2> r;
	for (const Rect2 &rect : get_material_hotspot_rects(p_material)) {
		r.push_back(rect);
	}
	return r;
}

void PolygonMesh::_b_set_material_hotspot_rects(const Ref<Material> &p_material, const TypedArray<Rect2> &p_rects) {
	Vector<Rect2> rects;
	for (int i = 0; i < p_rects.size(); i++) {
		rects.push_back(p_rects[i]);
	}
	set_material_hotspot_rects(p_material, rects);
}

TypedArray<Rect2> PolygonMesh::_b_make_hotspot_grid(int p_columns, int p_rows) {
	TypedArray<Rect2> r;
	for (const Rect2 &rect : make_hotspot_grid(p_columns, p_rows)) {
		r.push_back(rect);
	}
	return r;
}

bool PolygonMesh::_b_texture_map_to_rect(const PackedInt32Array &p_faces, const Rect2 &p_rect, FastTextureMapping p_mode, BitField<FastTextureFlags> p_flags, const Vector2 &p_repeat, const Vector3 &p_planar_u, const Vector3 &p_planar_v) {
	return texture_map_to_rect(p_faces, p_rect, p_mode, int(p_flags), p_repeat, p_planar_u, p_planar_v);
}

void PolygonMesh::_bind_methods() {
	// Storage and properties.
	ClassDB::bind_method(D_METHOD("get_data"), &PolygonMesh::get_data);
	ClassDB::bind_method(D_METHOD("set_data", "data"), &PolygonMesh::set_data);
	ClassDB::bind_method(D_METHOD("clear"), &PolygonMesh::clear);
	ClassDB::bind_method(D_METHOD("copy_mesh_from", "other"), &PolygonMesh::copy_mesh_from);
	ClassDB::bind_method(D_METHOD("duplicate_mesh"), &PolygonMesh::duplicate_mesh);
	ClassDB::bind_method(D_METHOD("is_valid"), &PolygonMesh::is_valid);
	ClassDB::bind_method(D_METHOD("set_materials", "materials"), &PolygonMesh::_b_set_materials);
	ClassDB::bind_method(D_METHOD("get_materials"), &PolygonMesh::_b_get_materials);
	ClassDB::bind_method(D_METHOD("get_material", "index"), &PolygonMesh::get_material);
	ClassDB::bind_method(D_METHOD("get_material_count"), &PolygonMesh::get_material_count);
	ClassDB::bind_method(D_METHOD("find_or_add_material", "material"), &PolygonMesh::find_or_add_material);
	ClassDB::bind_method(D_METHOD("cleanup_unused_materials"), &PolygonMesh::cleanup_unused_materials);
	ClassDB::bind_method(D_METHOD("get_material_texture_size", "material"), &PolygonMesh::get_material_texture_size);
	ClassDB::bind_method(D_METHOD("set_smoothing_angle", "degrees"), &PolygonMesh::set_smoothing_angle);
	ClassDB::bind_method(D_METHOD("get_smoothing_angle"), &PolygonMesh::get_smoothing_angle);

	ADD_PROPERTY(PropertyInfo(Variant::DICTIONARY, "data", PROPERTY_HINT_NONE, "", PROPERTY_USAGE_STORAGE), "set_data", "get_data");
	ADD_PROPERTY(PropertyInfo(Variant::ARRAY, "materials", PROPERTY_HINT_ARRAY_TYPE, MAKE_RESOURCE_TYPE_HINT("Material")), "set_materials", "get_materials");
	ADD_PROPERTY(PropertyInfo(Variant::FLOAT, "smoothing_angle", PROPERTY_HINT_RANGE, "0,180,0.1,degrees"), "set_smoothing_angle", "get_smoothing_angle");

	// Building and queries.
	ClassDB::bind_method(D_METHOD("add_vertex", "position"), &PolygonMesh::add_vertex);
	ClassDB::bind_method(D_METHOD("add_face", "vertices", "material"), &PolygonMesh::add_face, DEFVAL(-1));
	ClassDB::bind_method(D_METHOD("add_face_with_uvs", "vertices", "uvs", "material"), &PolygonMesh::add_face_with_uvs, DEFVAL(-1));
	ClassDB::bind_method(D_METHOD("get_vertex_count"), &PolygonMesh::get_vertex_count);
	ClassDB::bind_method(D_METHOD("get_face_count"), &PolygonMesh::get_face_count);
	ClassDB::bind_method(D_METHOD("get_vertex_position", "vertex"), &PolygonMesh::get_vertex_position);
	ClassDB::bind_method(D_METHOD("set_vertex_position", "vertex", "position"), &PolygonMesh::set_vertex_position);
	ClassDB::bind_method(D_METHOD("get_face_vertices", "face"), &PolygonMesh::get_face_vertices);
	ClassDB::bind_method(D_METHOD("get_face_normal", "face"), &PolygonMesh::get_face_normal);
	ClassDB::bind_method(D_METHOD("get_face_center", "face"), &PolygonMesh::get_face_center);
	ClassDB::bind_method(D_METHOD("get_face_plane", "face"), &PolygonMesh::get_face_plane);
	ClassDB::bind_method(D_METHOD("get_face_area", "face"), &PolygonMesh::get_face_area);
	ClassDB::bind_method(D_METHOD("is_face_planar", "face", "tolerance"), &PolygonMesh::is_face_planar, DEFVAL(0.001));
	ClassDB::bind_method(D_METHOD("triangulate_face", "face"), &PolygonMesh::triangulate_face);
	ClassDB::bind_method(D_METHOD("get_aabb"), &PolygonMesh::get_aabb);

	// Adjacency.
	ClassDB::bind_method(D_METHOD("get_edges"), &PolygonMesh::_b_get_edges);
	ClassDB::bind_method(D_METHOD("has_edge", "edge"), &PolygonMesh::has_edge);
	ClassDB::bind_method(D_METHOD("is_edge_open", "edge"), &PolygonMesh::is_edge_open);
	ClassDB::bind_method(D_METHOD("get_edge_faces", "edge"), &PolygonMesh::_b_get_edge_faces);
	ClassDB::bind_method(D_METHOD("get_vertex_faces", "vertex"), &PolygonMesh::get_vertex_faces);
	ClassDB::bind_method(D_METHOD("get_vertex_edges", "vertex"), &PolygonMesh::_b_get_vertex_edges);
	ClassDB::bind_method(D_METHOD("get_face_edges", "face"), &PolygonMesh::_b_get_face_edges);
	ClassDB::bind_method(D_METHOD("get_face_neighbors", "face"), &PolygonMesh::get_face_neighbors);
	ClassDB::bind_method(D_METHOD("is_edge_smooth", "edge"), &PolygonMesh::is_edge_smooth);
	ClassDB::bind_method(D_METHOD("get_edge_smoothing", "edge"), &PolygonMesh::get_edge_smoothing);
	ClassDB::bind_method(D_METHOD("set_edge_smoothing", "edges", "mode"), &PolygonMesh::_b_set_edge_smoothing);

	// Selection helpers.
	ClassDB::bind_method(D_METHOD("find_connected_faces", "faces"), &PolygonMesh::_b_find_connected_faces);
	ClassDB::bind_method(D_METHOD("find_connected_vertices", "vertices"), &PolygonMesh::_b_find_connected_vertices);
	ClassDB::bind_method(D_METHOD("find_edge_loop", "edge"), &PolygonMesh::_b_find_edge_loop);
	ClassDB::bind_method(D_METHOD("find_edge_ring", "edge"), &PolygonMesh::_b_find_edge_ring);
	ClassDB::bind_method(D_METHOD("find_face_loop", "edge"), &PolygonMesh::find_face_loop);
	ClassDB::bind_method(D_METHOD("grow_faces", "faces"), &PolygonMesh::grow_faces);
	ClassDB::bind_method(D_METHOD("shrink_faces", "faces"), &PolygonMesh::shrink_faces);
	ClassDB::bind_method(D_METHOD("grow_vertices", "vertices"), &PolygonMesh::grow_vertices);
	ClassDB::bind_method(D_METHOD("shrink_vertices", "vertices"), &PolygonMesh::shrink_vertices);
	ClassDB::bind_method(D_METHOD("grow_edges", "edges"), &PolygonMesh::_b_grow_edges);
	ClassDB::bind_method(D_METHOD("shrink_edges", "edges"), &PolygonMesh::_b_shrink_edges);
	ClassDB::bind_method(D_METHOD("find_boundary_edges", "faces"), &PolygonMesh::_b_find_boundary_edges);
	ClassDB::bind_method(D_METHOD("find_open_edges"), &PolygonMesh::_b_find_open_edges);
	ClassDB::bind_method(D_METHOD("find_faces_by_material", "material"), &PolygonMesh::find_faces_by_material);
	ClassDB::bind_method(D_METHOD("find_faces_by_normal", "face", "max_angle", "same_material"), &PolygonMesh::_b_find_faces_by_normal, DEFVAL(12.0), DEFVAL(false));
	ClassDB::bind_method(D_METHOD("find_edge_ribs", "edges"), &PolygonMesh::_b_find_edge_ribs);
	ClassDB::bind_method(D_METHOD("find_shortest_vertex_path", "from", "to"), &PolygonMesh::_b_find_shortest_vertex_path);
	ClassDB::bind_method(D_METHOD("find_shortest_edge_path", "from", "to"), &PolygonMesh::_b_find_shortest_edge_path);
	ClassDB::bind_method(D_METHOD("find_shortest_face_path", "from", "to"), &PolygonMesh::_b_find_shortest_face_path);
	ClassDB::bind_method(D_METHOD("faces_to_vertices", "faces"), &PolygonMesh::faces_to_vertices);
	ClassDB::bind_method(D_METHOD("faces_to_edges", "faces"), &PolygonMesh::_b_faces_to_edges);
	ClassDB::bind_method(D_METHOD("edges_to_vertices", "edges"), &PolygonMesh::_b_edges_to_vertices);
	ClassDB::bind_method(D_METHOD("vertices_to_faces", "vertices", "all_vertices_selected"), &PolygonMesh::vertices_to_faces, DEFVAL(true));
	ClassDB::bind_method(D_METHOD("vertices_to_edges", "vertices", "both_vertices_selected"), &PolygonMesh::_b_vertices_to_edges, DEFVAL(true));
	ClassDB::bind_method(D_METHOD("edges_to_faces", "edges", "all_edges_selected"), &PolygonMesh::_b_edges_to_faces, DEFVAL(true));

	// Cleanup.
	ClassDB::bind_method(D_METHOD("remove_faces", "faces"), &PolygonMesh::remove_faces);
	ClassDB::bind_method(D_METHOD("remove_unused_vertices"), &PolygonMesh::remove_unused_vertices);
	ClassDB::bind_method(D_METHOD("remove_degenerate_faces"), &PolygonMesh::remove_degenerate_faces);
	ClassDB::bind_method(D_METHOD("remove_bad_geometry"), &PolygonMesh::remove_bad_geometry);

	// Vertex operations.
	ClassDB::bind_method(D_METHOD("merge_vertices", "vertices", "target"), &PolygonMesh::merge_vertices, DEFVAL(MERGE_TARGET_CENTER));
	ClassDB::bind_method(D_METHOD("weld_vertices", "vertices", "distance"), &PolygonMesh::weld_vertices);
	ClassDB::bind_method(D_METHOD("connect_vertices", "a", "b"), &PolygonMesh::connect_vertices);
	ClassDB::bind_method(D_METHOD("connect_vertex_list", "vertices"), &PolygonMesh::connect_vertex_list);
	ClassDB::bind_method(D_METHOD("to_obj", "name", "transform"), &PolygonMesh::to_obj, DEFVAL(String()), DEFVAL(Transform3D()));
	ClassDB::bind_method(D_METHOD("can_connect_vertex_path", "vertices"), &PolygonMesh::can_connect_vertex_path);
	ClassDB::bind_method(D_METHOD("connect_vertex_path", "vertices"), &PolygonMesh::connect_vertex_path);
	ClassDB::bind_method(D_METHOD("dissolve_vertices", "vertices"), &PolygonMesh::dissolve_vertices);
	ClassDB::bind_method(D_METHOD("bevel_vertices", "vertices", "distance"), &PolygonMesh::_b_bevel_vertices);
	ClassDB::bind_method(D_METHOD("extrude_vertices", "vertices", "offset", "base_width"), &PolygonMesh::_b_extrude_vertices);
	ClassDB::bind_method(D_METHOD("snap_vertices", "vertices", "grid"), &PolygonMesh::snap_vertices);

	// Edge operations.
	ClassDB::bind_method(D_METHOD("split_edge", "edge", "t"), &PolygonMesh::split_edge, DEFVAL(0.5));
	ClassDB::bind_method(D_METHOD("split_edges", "edges", "cuts"), &PolygonMesh::_b_split_edges, DEFVAL(1));
	ClassDB::bind_method(D_METHOD("connect_edges", "edges"), &PolygonMesh::_b_connect_edges);
	ClassDB::bind_method(D_METHOD("collapse_edges", "edges"), &PolygonMesh::_b_collapse_edges);
	ClassDB::bind_method(D_METHOD("dissolve_edges", "edges"), &PolygonMesh::_b_dissolve_edges);
	ClassDB::bind_method(D_METHOD("bevel_edges", "edges", "distance", "segments", "shape"), &PolygonMesh::_b_bevel_edges, DEFVAL(1), DEFVAL(BEVEL_SHAPE_LINEAR));
	ClassDB::bind_method(D_METHOD("bridge_edges", "edges_a", "edges_b", "steps"), &PolygonMesh::_b_bridge_edges, DEFVAL(1));
	ClassDB::bind_method(D_METHOD("extend_edges", "edges", "amount"), &PolygonMesh::_b_extend_edges);
	ClassDB::bind_method(D_METHOD("extrude_edges", "edges", "offset"), &PolygonMesh::_b_extrude_edges);
	ClassDB::bind_method(D_METHOD("merge_edges", "a", "b"), &PolygonMesh::merge_edges);
	ClassDB::bind_method(D_METHOD("fill_hole", "open_edge"), &PolygonMesh::fill_hole);
	ClassDB::bind_method(D_METHOD("arch_edges", "edges", "height", "segments"), &PolygonMesh::_b_arch_edges);
	ClassDB::bind_method(D_METHOD("cut_face", "face", "points"), &PolygonMesh::_b_cut_face);
	ClassDB::bind_method(D_METHOD("cut_path", "points"), &PolygonMesh::_b_cut_path);
	ClassDB::bind_method(D_METHOD("get_loop_cut_points", "edge", "t"), &PolygonMesh::_b_get_loop_cut_points);
	ClassDB::bind_method(D_METHOD("loop_cut", "edge", "t"), &PolygonMesh::_b_loop_cut);
	ClassDB::bind_method(D_METHOD("bridge_edges_interpolated", "edges_a", "edges_b", "steps", "twist", "from_bend", "to_bend"), &PolygonMesh::_b_bridge_edges_interpolated, DEFVAL(1), DEFVAL(0), DEFVAL(0.0), DEFVAL(0.0));
	ClassDB::bind_method(D_METHOD("bridge_faces", "faces", "steps", "twist", "from_bend", "to_bend"), &PolygonMesh::_b_bridge_faces, DEFVAL(1), DEFVAL(0), DEFVAL(0.0), DEFVAL(0.0));
	ClassDB::bind_method(D_METHOD("snap_edge_to_edge", "edge", "target"), &PolygonMesh::snap_edge_to_edge);

	// Face operations.
	ClassDB::bind_method(D_METHOD("extrude_faces", "faces", "distance"), &PolygonMesh::_b_extrude_faces);
	ClassDB::bind_method(D_METHOD("extrude_faces_by_offset", "faces", "offset"), &PolygonMesh::_b_extrude_faces_by_offset);
	ClassDB::bind_method(D_METHOD("inset_faces", "faces", "distance", "individual"), &PolygonMesh::_b_inset_faces, DEFVAL(false));
	ClassDB::bind_method(D_METHOD("flip_faces", "faces"), &PolygonMesh::flip_faces);
	ClassDB::bind_method(D_METHOD("flip_all_faces"), &PolygonMesh::flip_all_faces);
	ClassDB::bind_method(D_METHOD("detach_faces", "faces"), &PolygonMesh::_b_detach_faces);
	ClassDB::bind_method(D_METHOD("combine_faces", "faces"), &PolygonMesh::combine_faces);
	ClassDB::bind_method(D_METHOD("collapse_faces", "faces"), &PolygonMesh::collapse_faces);
	ClassDB::bind_method(D_METHOD("triangulate_faces", "faces"), &PolygonMesh::triangulate_faces);
	ClassDB::bind_method(D_METHOD("quad_slice_faces", "faces", "cuts_x", "cuts_y"), &PolygonMesh::_b_quad_slice_faces);
	ClassDB::bind_method(D_METHOD("subdivide_faces", "faces", "smooth"), &PolygonMesh::subdivide_faces, DEFVAL(false));
	ClassDB::bind_method(D_METHOD("thicken_faces", "faces", "amount"), &PolygonMesh::_b_thicken_faces);
	ClassDB::bind_method(D_METHOD("duplicate_faces", "faces", "offset"), &PolygonMesh::_b_duplicate_faces);

	// Mesh-wide operations.
	ClassDB::bind_method(D_METHOD("clip", "plane", "keep", "cap", "faces", "transform"), &PolygonMesh::clip, DEFVAL(CLIP_KEEP_FRONT), DEFVAL(true), DEFVAL(PackedInt32Array()), DEFVAL(Transform3D()));
	ClassDB::bind_method(D_METHOD("split", "plane", "cap", "transform"), &PolygonMesh::split, DEFVAL(true), DEFVAL(Transform3D()));
	ClassDB::bind_method(D_METHOD("mirror", "plane", "keep_original", "weld_distance"), &PolygonMesh::mirror, DEFVAL(true), DEFVAL(0.001));
	ClassDB::bind_method(D_METHOD("boolean", "other", "other_transform", "operation"), &PolygonMesh::boolean);
	ClassDB::bind_method(D_METHOD("merge_mesh", "other", "transform"), &PolygonMesh::merge_mesh, DEFVAL(Transform3D()));
	ClassDB::bind_method(D_METHOD("apply_transform", "transform", "texture_lock"), &PolygonMesh::apply_transform, DEFVAL(true));
	ClassDB::bind_method(D_METHOD("separate_islands"), &PolygonMesh::separate_islands);

	// Texturing.
	ClassDB::bind_method(D_METHOD("get_face_texture_parameters", "face"), &PolygonMesh::_b_get_face_texture_parameters);
	ClassDB::bind_method(D_METHOD("set_face_texture_parameters", "face", "parameters"), &PolygonMesh::_b_set_face_texture_parameters);
	ClassDB::bind_method(D_METHOD("set_face_material", "faces", "material"), &PolygonMesh::set_face_material);
	ClassDB::bind_method(D_METHOD("get_face_material", "face"), &PolygonMesh::get_face_material);
	ClassDB::bind_method(D_METHOD("set_face_uvs", "face", "uvs"), &PolygonMesh::set_face_uvs);
	ClassDB::bind_method(D_METHOD("get_face_uvs", "face"), &PolygonMesh::get_face_uvs);
	ClassDB::bind_method(D_METHOD("texture_align_to_grid", "faces", "transform"), &PolygonMesh::texture_align_to_grid, DEFVAL(Transform3D()));
	ClassDB::bind_method(D_METHOD("texture_align_to_face", "faces", "transform"), &PolygonMesh::texture_align_to_face, DEFVAL(Transform3D()));
	ClassDB::bind_method(D_METHOD("texture_justify", "faces", "justify", "as_group"), &PolygonMesh::texture_justify, DEFVAL(false));
	ClassDB::bind_method(D_METHOD("texture_fit", "faces", "repeat", "as_group"), &PolygonMesh::texture_fit, DEFVAL(Vector2(1, 1)), DEFVAL(false));
	ClassDB::bind_method(D_METHOD("texture_shift", "faces", "texels"), &PolygonMesh::texture_shift);
	ClassDB::bind_method(D_METHOD("texture_scale", "faces", "scale"), &PolygonMesh::texture_scale);
	ClassDB::bind_method(D_METHOD("texture_scale_by", "faces", "factor"), &PolygonMesh::texture_scale_by);
	ClassDB::bind_method(D_METHOD("texture_rotate", "faces", "degrees"), &PolygonMesh::texture_rotate);
	ClassDB::bind_method(D_METHOD("texture_set_offset", "faces", "texels"), &PolygonMesh::texture_set_offset);
	ClassDB::bind_method(D_METHOD("texture_wrap_from_face", "source", "target"), &PolygonMesh::texture_wrap_from_face);
	ClassDB::bind_method(D_METHOD("texture_wrap_from_neighbor", "face", "exclude"), &PolygonMesh::texture_wrap_from_neighbor, DEFVAL(PackedInt32Array()));
	ClassDB::bind_method(D_METHOD("texture_generate_uvs", "faces"), &PolygonMesh::texture_generate_uvs);
	ClassDB::bind_method(D_METHOD("texture_average_vertex_uvs", "vertices"), &PolygonMesh::texture_average_vertex_uvs);
	ClassDB::bind_method(D_METHOD("texture_apply_hotspot", "faces", "rects", "allow_rotation", "texel_scale"), &PolygonMesh::_b_texture_apply_hotspot, DEFVAL(true), DEFVAL(DEFAULT_TEXTURE_SCALE));
	ClassDB::bind_method(D_METHOD("texture_map_to_rect", "faces", "rect", "mode", "flags", "repeat", "planar_u", "planar_v"), &PolygonMesh::_b_texture_map_to_rect, DEFVAL(FAST_TEXTURE_UNWRAP_SQUARE), DEFVAL(0), DEFVAL(Vector2(1, 1)), DEFVAL(Vector3(1, 0, 0)), DEFVAL(Vector3(0, -1, 0)));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("get_material_hotspot_rects", "material"), &PolygonMesh::_b_get_material_hotspot_rects);
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("set_material_hotspot_rects", "material", "rects"), &PolygonMesh::_b_set_material_hotspot_rects);
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("make_hotspot_grid", "columns", "rows"), &PolygonMesh::_b_make_hotspot_grid);

	// Paint.
	ClassDB::bind_method(D_METHOD("set_vertex_color", "vertex", "color"), &PolygonMesh::set_vertex_color);
	ClassDB::bind_method(D_METHOD("get_vertex_color", "vertex"), &PolygonMesh::get_vertex_color);
	ClassDB::bind_method(D_METHOD("set_vertex_blend", "vertex", "blend"), &PolygonMesh::set_vertex_blend);
	ClassDB::bind_method(D_METHOD("get_vertex_blend", "vertex"), &PolygonMesh::get_vertex_blend);
	ClassDB::bind_method(D_METHOD("set_face_color", "faces", "color"), &PolygonMesh::set_face_color);

	// Primitives.
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_box", "bounds", "material"), &PolygonMesh::create_box, DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_hollow_box", "bounds", "wall", "material"), &PolygonMesh::create_hollow_box, DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_wedge", "bounds", "material"), &PolygonMesh::create_wedge, DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_cylinder", "bounds", "sides", "caps", "material"), &PolygonMesh::create_cylinder, DEFVAL(true), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_cone", "bounds", "sides", "material"), &PolygonMesh::create_cone, DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_sphere", "bounds", "segments", "rings", "material"), &PolygonMesh::create_sphere, DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_stairs", "bounds", "steps", "solid", "material"), &PolygonMesh::create_stairs, DEFVAL(true), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_arch", "bounds", "segments", "thickness", "arc_degrees", "material"), &PolygonMesh::create_arch, DEFVAL(180), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_doorway", "bounds", "door_size", "arched", "arch_segments", "material"), &PolygonMesh::create_doorway, DEFVAL(false), DEFVAL(8), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_plane", "bounds", "cuts_x", "cuts_z", "material"), &PolygonMesh::create_plane, DEFVAL(0), DEFVAL(0), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_torus", "bounds", "segments", "sides", "tube_ratio", "material"), &PolygonMesh::create_torus, DEFVAL(0.25), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_from_outline", "outline", "height", "material"), &PolygonMesh::create_from_outline, DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_walls", "points", "height", "thickness", "closed", "material", "offset"), &PolygonMesh::create_walls, DEFVAL(Ref<Material>()), DEFVAL(0.0));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_cable", "points", "radius", "sides", "detail", "slack", "cap_ends", "material"), &PolygonMesh::create_cable, DEFVAL(8), DEFVAL(6), DEFVAL(0.0), DEFVAL(true), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("get_cable_path", "points", "detail", "slack"), &PolygonMesh::get_cable_path);
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_sweep", "profile", "path", "profile_closed", "material"), &PolygonMesh::create_sweep, DEFVAL(false), DEFVAL(Ref<Material>()));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_from_mesh", "mesh", "merge_coplanar"), &PolygonMesh::create_from_mesh, DEFVAL(true));
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_from_legacy_mapping_mesh", "mesh"), &PolygonMesh::create_from_legacy_mapping_mesh);

	// Baking.
	ClassDB::bind_method(D_METHOD("bake_mesh", "default_material"), &PolygonMesh::bake_mesh, DEFVAL(Ref<Material>()));
	ClassDB::bind_method(D_METHOD("get_collision_faces"), &PolygonMesh::get_collision_faces);
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("create_nodraw_material"), &PolygonMesh::create_nodraw_material);
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("is_nodraw_material", "material"), &PolygonMesh::is_nodraw_material);
	ClassDB::bind_method(D_METHOD("find_nodraw_faces"), &PolygonMesh::find_nodraw_faces);
#ifndef PHYSICS_3D_DISABLED
	ClassDB::bind_method(D_METHOD("bake_collision_shape"), &PolygonMesh::bake_collision_shape);
	ClassDB::bind_method(D_METHOD("bake_convex_shape"), &PolygonMesh::bake_convex_shape);
	ClassDB::bind_method(D_METHOD("bake_box_shape"), &PolygonMesh::bake_box_shape);
	ClassDB::bind_method(D_METHOD("bake_simplified_convex_shape", "tolerance"), &PolygonMesh::bake_simplified_convex_shape);
#endif // PHYSICS_3D_DISABLED

	// Lightmap UV2.
	ClassDB::bind_method(D_METHOD("generate_lightmap_uv2", "texel_size"), &PolygonMesh::generate_lightmap_uv2, DEFVAL(0.2));
	ClassDB::bind_method(D_METHOD("clear_lightmap_uv2"), &PolygonMesh::clear_lightmap_uv2);
	ClassDB::bind_method(D_METHOD("has_lightmap_uv2"), &PolygonMesh::has_lightmap_uv2);
	ClassDB::bind_method(D_METHOD("is_lightmap_uv2_current"), &PolygonMesh::is_lightmap_uv2_current);
	ClassDB::bind_method(D_METHOD("get_lightmap_size_hint"), &PolygonMesh::get_lightmap_size_hint);
	ClassDB::bind_method(D_METHOD("get_geometry_hash"), &PolygonMesh::get_geometry_hash);
	ClassDB::bind_static_method("PolygonMesh", D_METHOD("is_lightmap_unwrap_available"), &PolygonMesh::is_lightmap_unwrap_available);

	BIND_ENUM_CONSTANT(EDGE_SMOOTHING_DEFAULT);
	BIND_ENUM_CONSTANT(EDGE_SMOOTHING_HARD);
	BIND_ENUM_CONSTANT(EDGE_SMOOTHING_SOFT);
	BIND_ENUM_CONSTANT(TEXTURE_JUSTIFY_FIT);
	BIND_ENUM_CONSTANT(TEXTURE_JUSTIFY_LEFT);
	BIND_ENUM_CONSTANT(TEXTURE_JUSTIFY_RIGHT);
	BIND_ENUM_CONSTANT(TEXTURE_JUSTIFY_TOP);
	BIND_ENUM_CONSTANT(TEXTURE_JUSTIFY_BOTTOM);
	BIND_ENUM_CONSTANT(TEXTURE_JUSTIFY_CENTER);
	BIND_ENUM_CONSTANT(CLIP_KEEP_FRONT);
	BIND_ENUM_CONSTANT(CLIP_KEEP_BACK);
	BIND_ENUM_CONSTANT(CLIP_KEEP_BOTH);
	BIND_ENUM_CONSTANT(BOOLEAN_UNION);
	BIND_ENUM_CONSTANT(BOOLEAN_SUBTRACT);
	BIND_ENUM_CONSTANT(BOOLEAN_INTERSECT);
	BIND_ENUM_CONSTANT(MERGE_TARGET_CENTER);
	BIND_ENUM_CONSTANT(MERGE_TARGET_FIRST);
	BIND_ENUM_CONSTANT(MERGE_TARGET_LAST);
	BIND_ENUM_CONSTANT(CONNECT_SUCCESS);
	BIND_ENUM_CONSTANT(CONNECT_ALREADY_CONNECTED);
	BIND_ENUM_CONSTANT(CONNECT_INVALID_VERTICES);
	BIND_ENUM_CONSTANT(CONNECT_NO_SHARED_FACE);
	BIND_ENUM_CONSTANT(BEVEL_SHAPE_LINEAR);
	BIND_ENUM_CONSTANT(BEVEL_SHAPE_ROUND);
	BIND_ENUM_CONSTANT(FAST_TEXTURE_UNWRAP_SQUARE);
	BIND_ENUM_CONSTANT(FAST_TEXTURE_UNWRAP_CONFORMING);
	BIND_ENUM_CONSTANT(FAST_TEXTURE_PLANAR);
	BIND_ENUM_CONSTANT(FAST_TEXTURE_USE_EXISTING);
	BIND_BITFIELD_FLAG(FAST_TEXTURE_ALIGN_V);
	BIND_BITFIELD_FLAG(FAST_TEXTURE_FLIP_HORIZONTAL);
	BIND_BITFIELD_FLAG(FAST_TEXTURE_FLIP_VERTICAL);
}
