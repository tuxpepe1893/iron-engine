// PolygonMesh collision fitting: a box, a tolerance-simplified convex hull and a convex decomposition.
//
// Ported in spirit from s&box, Facepunch/sbox-public
// engine/Sandbox.Engine/Scene/Components/Mesh/MeshCollisionFitting.cs and PolygonMesh.Collision.cs, which
// fit simplified collision to a brush within a tolerance. s&box collapses edges of the triangle mesh by
// quadric error; here the convex hull loses vertices instead, since the result is a convex shape.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "polygon_mesh.h"

#ifndef PHYSICS_3D_DISABLED

#include "core/math/convex_hull.h"
#include "core/math/triangle_mesh.h"
#include "core/templates/hash_map.h"
#include "core/templates/pair.h"
#include "scene/resources/mesh.h"
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"

namespace {

// The distance a point lies outside the hull, 0 when it is inside.
real_t distance_outside(const Geometry3D::MeshData &p_hull, const Vector3 &p_point) {
	real_t d = 0;
	for (const Geometry3D::MeshData::Face &f : p_hull.faces) {
		d = MAX(d, f.plane.distance_to(p_point));
	}
	return d;
}

} // namespace

Ref<BoxShape3D> PolygonMesh::bake_box_shape() const {
	Ref<BoxShape3D> shape;
	shape.instantiate();
	shape->set_size(get_aabb().size);
	return shape;
}

Ref<ConvexPolygonShape3D> PolygonMesh::bake_simplified_convex_shape(real_t p_tolerance) const {
	Ref<ConvexPolygonShape3D> shape;
	shape.instantiate();
	Vector<Vector3> points;
	for (const Vector3 &v : vertices) {
		points.push_back(v);
	}
	Geometry3D::MeshData hull;
	if (ConvexHullComputer::convex_hull(points, hull) != OK) {
		shape->set_points(points); // Flat or too few points: the physics server makes what hull it can.
		return shape;
	}
	// Drop the vertex whose removal moves the surface least. The error is how far the vertex lies outside
	// the hull of its neighbors, which is never less than its distance outside the hull of all the others.
	// A removal also has to keep every vertex dropped before it within the tolerance of the new hull.
	Vector<Vector3> dropped;
	// A vertex's error only changes when one of its neighbors is removed, so it is kept by position.
	HashMap<Vector3, real_t> errors;
	while (hull.vertices.size() > 4) {
		LocalVector<Vector<Vector3>> ring;
		ring.resize(hull.vertices.size());
		for (const Geometry3D::MeshData::Edge &e : hull.edges) {
			ring[e.vertex_a].push_back(hull.vertices[e.vertex_b]);
			ring[e.vertex_b].push_back(hull.vertices[e.vertex_a]);
		}
		Vector<Pair<real_t, int>> candidates;
		for (uint32_t i = 0; i < ring.size(); i++) {
			HashMap<Vector3, real_t>::Iterator cached = errors.find(hull.vertices[i]);
			if (!cached) {
				Geometry3D::MeshData local;
				real_t error = ConvexHullComputer::convex_hull(ring[i], local) == OK ? distance_outside(local, hull.vertices[i]) : Math::INF;
				cached = errors.insert(hull.vertices[i], error);
			}
			if (cached->value <= p_tolerance) {
				candidates.push_back({ cached->value, int(i) });
			}
		}
		candidates.sort();
		bool removed = false;
		for (const Pair<real_t, int> &candidate : candidates) {
			Vector<Vector3> rest;
			for (uint32_t i = 0; i < hull.vertices.size(); i++) {
				if (int(i) != candidate.second) {
					rest.push_back(hull.vertices[i]);
				}
			}
			Geometry3D::MeshData smaller;
			if (ConvexHullComputer::convex_hull(rest, smaller) != OK) {
				continue;
			}
			bool within = distance_outside(smaller, hull.vertices[candidate.second]) <= p_tolerance;
			for (int i = 0; within && i < dropped.size(); i++) {
				within = distance_outside(smaller, dropped[i]) <= p_tolerance;
			}
			if (within) {
				dropped.push_back(hull.vertices[candidate.second]);
				for (const Vector3 &neighbor : ring[candidate.second]) {
					errors.erase(neighbor);
				}
				hull = smaller;
				removed = true;
				break;
			}
		}
		if (!removed) {
			break;
		}
	}
	shape->set_points(Vector<Vector3>(hull.vertices));
	return shape;
}

Vector<Vector<Vector3>> PolygonMesh::decompose_faces(const PackedVector3Array &p_faces, int p_max_hulls) {
	Vector<Vector<Vector3>> hulls;
	if (!Mesh::convex_decomposition_function || p_max_hulls <= 1 || p_faces.is_empty()) {
		return hulls;
	}
	Ref<MeshConvexDecompositionSettings> settings;
	settings.instantiate();
	settings->set_max_convex_hulls(p_max_hulls);
	settings->set_max_concavity(0.0025);
	// V-HACD splits a part only when its concavity exceeds the volume of the voxels on its surface, which shrinks with the
	// voxel size. At the default resolution a small, thick concave piece (an L of 1 m arms) never does and stays one hull. 300000 splits it (150000 does not) and
	// bakes in well under a second; 1000000 takes about 3 s per bake, which the editor runs off the main thread.
	settings->set_resolution(300'000);
	Ref<TriangleMesh> tm;
	tm.instantiate();
	tm->create(p_faces);
	const Vector<TriangleMesh::Triangle> &triangles = tm->get_triangles();
	Vector<uint32_t> indices;
	indices.resize(triangles.size() * 3);
	uint32_t *w = indices.ptrw();
	for (int i = 0; i < triangles.size(); i++) {
		for (int j = 0; j < 3; j++) {
			w[i * 3 + j] = triangles[i].indices[j];
		}
	}
	const Vector<Vector3> &vertices = tm->get_vertices();
	return Mesh::convex_decomposition_function((real_t *)vertices.ptr(), vertices.size(), indices.ptr(), triangles.size(), settings, nullptr);
}

Vector<Ref<Shape3D>> PolygonMesh::make_decomposed_shapes(const Vector<Vector<Vector3>> &p_hulls) const {
	Vector<Ref<Shape3D>> shapes;
	for (const Vector<Vector3> &points : p_hulls) {
		Ref<ConvexPolygonShape3D> shape;
		shape.instantiate();
		shape->set_points(points);
		shapes.push_back(shape);
	}
	if (shapes.is_empty()) {
		shapes.push_back(bake_convex_shape());
	}
	return shapes;
}

Vector<Ref<Shape3D>> PolygonMesh::bake_decomposed_shapes(int p_max_hulls) const {
	// The collision faces, not the render bake: nodraw faces collide.
	return make_decomposed_shapes(decompose_faces(get_collision_faces(), p_max_hulls));
}

#endif // PHYSICS_3D_DISABLED
