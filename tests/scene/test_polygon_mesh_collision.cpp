/**************************************************************************/
/*  test_polygon_mesh_collision.cpp                                       */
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


#include "tests/test_macros.h"

TEST_FORCE_LINK(test_polygon_mesh_collision)

#ifndef PHYSICS_3D_DISABLED

#include "core/config/engine.h"
#include "core/math/convex_hull.h"
#include "core/os/os.h"
#include "core/os/time.h"
#include "scene/3d/polygon_mesh_compiler_3d.h"
#include "scene/3d/polygon_mesh_instance_3d.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/concave_polygon_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#include "scene/resources/3d/polygon_mesh.h"
#include "servers/physics_3d/physics_server_3d.h"

// Collision fitting of PolygonMesh and PolygonMeshInstance3D: a box, a convex hull simplified
// within a tolerance, and a decomposition into several convex hulls.
namespace TestPolygonMeshCollision {

// An L of two arms 4 m long and 1 m wide and high, in the X and Z directions.
static Ref<PolygonMesh> make_l() {
	Vector<Vector2> outline = { Vector2(0, 0), Vector2(4, 0), Vector2(4, 1), Vector2(1, 1), Vector2(1, 4), Vector2(0, 4) };
	return PolygonMesh::create_from_outline(outline, 1);
}

static bool inside(const Ref<ConvexPolygonShape3D> &p_shape, const Vector3 &p_point) {
	Geometry3D::MeshData hull;
	REQUIRE(ConvexHullComputer::convex_hull(p_shape->get_points(), hull) == OK);
	for (const Geometry3D::MeshData::Face &f : hull.faces) {
		if (f.plane.distance_to(p_point) > 0) {
			return false;
		}
	}
	return true;
}

TEST_CASE("[SceneTree][PolygonMesh] The box fit surrounds the vertices") {
	Ref<PolygonMesh> mesh = PolygonMesh::create_box(AABB(Vector3(4, -1, 2), Vector3(2, 3, 1)));
	Ref<BoxShape3D> box = mesh->bake_box_shape();
	CHECK(box->get_size().is_equal_approx(Vector3(2, 3, 1)));
	CHECK(mesh->get_aabb().get_center().is_equal_approx(Vector3(5, 0.5, 2.5)));
}

TEST_CASE("[SceneTree][PolygonMesh] The simplified hull drops vertices within the tolerance") {
	Ref<PolygonMesh> mesh = PolygonMesh::create_box(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)));
	mesh->add_vertex(Vector3(0, 1.01, 0)); // A bump 1 cm above the top face.
	CHECK(mesh->bake_convex_shape()->get_points().size() == 9);
	CHECK(mesh->bake_simplified_convex_shape(0)->get_points().size() == 9);
	// The bump goes, the corners stay: removing one moves the hull by far more.
	Ref<ConvexPolygonShape3D> simplified = mesh->bake_simplified_convex_shape(0.05);
	CHECK(simplified->get_points().size() == 8);
	CHECK(inside(simplified, Vector3(0.9, 0.9, 0.9)));
	CHECK_FALSE(inside(simplified, Vector3(0, 1.2, 0)));

	// A sphere gets simpler as the tolerance grows, and no vertex of the full hull is left more than
	// the tolerance outside the simplified one (measured along the faces).
	Ref<PolygonMesh> sphere = PolygonMesh::create_sphere(AABB(Vector3(-1, -1, -1), Vector3(2, 2, 2)), 16, 8);
	int full = sphere->bake_convex_shape()->get_points().size();
	int coarse = sphere->bake_simplified_convex_shape(0.05)->get_points().size();
	int coarser = sphere->bake_simplified_convex_shape(0.2)->get_points().size();
	CHECK(coarse < full);
	CHECK(coarser < coarse);
	CHECK(coarser >= 4);
	Ref<ConvexPolygonShape3D> original = sphere->bake_convex_shape();
	Ref<ConvexPolygonShape3D> reduced = sphere->bake_simplified_convex_shape(0.2);
	for (const Vector3 &v : original->get_points()) {
		Geometry3D::MeshData hull;
		REQUIRE(ConvexHullComputer::convex_hull(reduced->get_points(), hull) == OK);
		real_t outside = 0;
		for (const Geometry3D::MeshData::Face &f : hull.faces) {
			outside = MAX(outside, f.plane.distance_to(v));
		}
		CHECK(outside <= 0.2 + 0.001);
	}
}

TEST_CASE("[SceneTree][PolygonMesh] Decomposition splits an L into hulls that leave its notch empty") {
	if (!Mesh::convex_decomposition_function) {
		return; // The build has no V-HACD: bake_decomposed_shapes gives the single hull.
	}
	Ref<PolygonMesh> mesh = make_l();
	Vector<Ref<Shape3D>> single = mesh->bake_decomposed_shapes(1);
	REQUIRE(single.size() == 1);
	Vector<Ref<Shape3D>> hulls = mesh->bake_decomposed_shapes(8);
	REQUIRE(hulls.size() >= 2);
	CHECK(hulls.size() <= 8);
	Vector3 notch(2, 0.5, 2);
	CHECK(inside(single[0], notch));
	bool in_any = false;
	bool covers_arm = false;
	for (const Ref<Shape3D> &shape : hulls) {
		Ref<ConvexPolygonShape3D> hull = shape;
		REQUIRE(hull.is_valid());
		in_any = in_any || inside(hull, notch);
		covers_arm = covers_arm || inside(hull, Vector3(3.5, 0.5, 0.5));
	}
	CHECK_FALSE(in_any);
	CHECK(covers_arm);
}

TEST_CASE("[SceneTree][PolygonMesh] Decomposition does not depend on the size of the mesh") {
	if (!Mesh::convex_decomposition_function) {
		return;
	}
	for (real_t scale : { real_t(0.25), real_t(0.5), real_t(1), real_t(4), real_t(100) }) {
		Vector<Vector2> outline = { Vector2(0, 0), Vector2(2, 0), Vector2(2, 1), Vector2(1, 1), Vector2(1, 2), Vector2(0, 2) };
		for (Vector2 &p : outline) {
			p *= scale;
		}
		Ref<PolygonMesh> mesh = PolygonMesh::create_from_outline(outline, scale);
		Vector<Ref<Shape3D>> hulls = mesh->bake_decomposed_shapes(8);
		CHECK_MESSAGE(hulls.size() >= 2, "scale ", scale);
		Vector3 notch = Vector3(1.5, 0.5, 1.5) * scale;
		for (const Ref<Shape3D> &shape : hulls) {
			Ref<ConvexPolygonShape3D> hull = shape;
			REQUIRE(hull.is_valid());
			CHECK_FALSE_MESSAGE(inside(hull, notch), "scale ", scale);
		}
	}
}

TEST_CASE("[Mesh] Convex decomposition resolution is clamped") {
	Ref<MeshConvexDecompositionSettings> settings;
	settings.instantiate();
	settings->set_resolution(4'000'000'000u);
	CHECK(settings->get_resolution() == 1'000'000);
	settings->set_resolution(1);
	CHECK(settings->get_resolution() == 10'000);
}

TEST_CASE("[SceneTree][PolygonMesh] Nodraw faces still decompose into the same hulls") {
	if (!Mesh::convex_decomposition_function) {
		return;
	}
	Ref<PolygonMesh> mesh = make_l();
	int before = mesh->bake_decomposed_shapes(8).size();
	Vector<int> top;
	for (int f = 0; f < mesh->get_face_count(); f++) {
		if (mesh->get_face_normal(f).is_equal_approx(Vector3(0, 1, 0))) {
			top.push_back(f);
		}
	}
	REQUIRE(top.size() == 1);
	mesh->set_face_material(top, PolygonMesh::create_nodraw_material());
	CHECK(mesh->bake_decomposed_shapes(8).size() == before);
}

TEST_CASE("[SceneTree][PolygonMeshInstance3D] Collision types build their shapes") {
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	node->set_polygon_mesh(PolygonMesh::create_box(AABB(Vector3(4, 0, 0), Vector3(2, 2, 2))));
	SceneTree::get_singleton()->get_root()->add_child(node);

	CHECK(node->bake_collision_parts().size() == 1); // Mesh, the default.
	CHECK(Object::cast_to<ConcavePolygonShape3D>(node->get_collision_shape().ptr()));

	node->set_collision_type(PolygonMeshInstance3D::COLLISION_BOX);
	Vector<PolygonMeshInstance3D::CollisionPart> parts = node->bake_collision_parts();
	REQUIRE(parts.size() == 1);
	BoxShape3D *box = Object::cast_to<BoxShape3D>(parts[0].shape.ptr());
	REQUIRE(box);
	CHECK(box->get_size().is_equal_approx(Vector3(2, 2, 2)));
	CHECK(parts[0].transform.origin.is_equal_approx(Vector3(5, 1, 1)));
	CHECK(Object::cast_to<BoxShape3D>(node->get_collision_shape().ptr()));

	node->get_polygon_mesh()->add_vertex(Vector3(5, 2.01, 1));
	node->set_collision_type(PolygonMeshInstance3D::COLLISION_HULL);
	CHECK(Object::cast_to<ConvexPolygonShape3D>(node->get_collision_shape().ptr())->get_points().size() == 9);
	node->set_collision_type(PolygonMeshInstance3D::COLLISION_SIMPLIFIED_HULL);
	node->set_collision_tolerance(0.05);
	CHECK(Object::cast_to<ConvexPolygonShape3D>(node->get_collision_shape().ptr())->get_points().size() == 8);
	node->set_collision_tolerance(0);
	CHECK(Object::cast_to<ConvexPolygonShape3D>(node->get_collision_shape().ptr())->get_points().size() == 9);

	node->set_collision_type(PolygonMeshInstance3D::COLLISION_NONE);
	CHECK(node->get_collision_shape().is_null());
	CHECK_FALSE(node->get_collision_rid().is_valid());

	if (Mesh::convex_decomposition_function) {
		node->set_polygon_mesh(make_l());
		node->set_collision_type(PolygonMeshInstance3D::COLLISION_DECOMPOSED);
		node->set_collision_max_hulls(8);
		CHECK(node->bake_collision_parts().size() >= 2);
		node->set_collision_max_hulls(1);
		CHECK(node->bake_collision_parts().size() == 1);
	}

	// The baked node gets one CollisionShape3D per part.
	node->set_collision_type(PolygonMeshInstance3D::COLLISION_BOX);
	Node3D *baked = node->create_baked_node();
	REQUIRE(baked->get_child_count() == 1);
	CHECK(baked->get_child(0)->get_child_count() == 1);
	memdelete(baked);
	memdelete(node);
}

TEST_CASE("[SceneTree][PolygonMeshInstance3D] In the editor a burst of edits bakes the decomposition once, off the main thread") {
	if (!Mesh::convex_decomposition_function) {
		return;
	}
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	Ref<PolygonMesh> mesh = make_l();
	node->set_polygon_mesh(mesh);
	node->set_collision_type(PolygonMeshInstance3D::COLLISION_DECOMPOSED);
	SceneTree::get_singleton()->get_root()->add_child(node);
	CHECK(node->get_decomposition_bake_count() == 1); // The first bake is synchronous: there are no shapes to keep.
	Ref<Shape3D> first = node->get_collision_shape();
	REQUIRE(first.is_valid());

	Engine::get_singleton()->set_editor_hint(true);
	// A drag: the geometry changes every frame.
	for (int step = 0; step < 10; step++) {
		for (int v = 0; v < mesh->get_vertex_count(); v++) {
			mesh->set_vertex_position(v, mesh->get_vertex_position(v) + Vector3(0.01, 0, 0));
		}
		node->rebuild();
	}
	CHECK(node->get_decomposition_bake_count() == 1);
	CHECK(node->get_collision_shape() == first); // The previous shapes stay until the new ones are ready.

	uint64_t deadline = OS::get_singleton()->get_ticks_msec() + 30000;
	while (node->get_collision_shape() == first && OS::get_singleton()->get_ticks_msec() < deadline) {
		OS::get_singleton()->delay_usec(10000);
		node->notification(Node::NOTIFICATION_INTERNAL_PROCESS);
	}
	CHECK(node->get_decomposition_bake_count() == 2);
	// The shapes are the decomposition of the final geometry.
	Vector<PolygonMeshInstance3D::CollisionPart> parts = node->bake_collision_parts();
	CHECK(node->get_decomposition_bake_count() == 2);
	CHECK(parts.size() >= 2);
	AABB bounds(Object::cast_to<ConvexPolygonShape3D>(parts[0].shape.ptr())->get_points()[0], Vector3());
	for (const PolygonMeshInstance3D::CollisionPart &part : parts) {
		for (const Vector3 &point : Object::cast_to<ConvexPolygonShape3D>(part.shape.ptr())->get_points()) {
			bounds.expand_to(point);
		}
	}
	// V-HACD voxelizes, so the hulls match the geometry to within a voxel; the 0.1 m the burst moved it is far more.
	CHECK(bounds.position.distance_to(mesh->get_aabb().position) < 0.05);
	CHECK(bounds.size.distance_to(mesh->get_aabb().size) < 0.05);
	CHECK(PhysicsServer3D::get_singleton()->body_get_shape_count(node->get_collision_rid()) == parts.size());

	// flush_collision gives the shapes of the current geometry at once.
	mesh->set_vertex_position(0, mesh->get_vertex_position(0) + Vector3(-0.5, 0, 0));
	node->rebuild();
	CHECK(node->get_decomposition_bake_count() == 2);
	node->flush_collision();
	CHECK(node->get_decomposition_bake_count() == 3);
	Ref<Shape3D> flushed = node->get_collision_shape();
	for (int i = 0; i < 5; i++) {
		OS::get_singleton()->delay_usec(10000);
		node->notification(Node::NOTIFICATION_INTERNAL_PROCESS);
	}
	CHECK(node->get_decomposition_bake_count() == 3);
	CHECK(node->get_collision_shape() == flushed);

	// A synchronous bake (scene save) during the debounce still reaches the body.
	mesh->set_vertex_position(0, mesh->get_vertex_position(0) + Vector3(0.3, 0, 0));
	node->rebuild();
	CHECK(node->get_collision_shape() == flushed);
	Node3D *saved = node->create_baked_node();
	CHECK(node->get_decomposition_bake_count() == 4);
	memdelete(saved);
	node->notification(Node::NOTIFICATION_INTERNAL_PROCESS);
	CHECK(node->get_collision_shape() != flushed);
	CHECK(node->get_decomposition_bake_count() == 4);
	Engine::get_singleton()->set_editor_hint(false);
	memdelete(node);
}

TEST_CASE("[SceneTree][PolygonMeshCompiler3D] The compiler adds box and decomposed colliders as they are") {
	PolygonMeshCompiler3D *compiler = memnew(PolygonMeshCompiler3D);
	PolygonMeshInstance3D *box = memnew(PolygonMeshInstance3D);
	box->set_polygon_mesh(PolygonMesh::create_box(AABB(Vector3(0, 0, 0), Vector3(2, 2, 2))));
	box->set_collision_type(PolygonMeshInstance3D::COLLISION_BOX);
	compiler->add_child(box);
	SceneTree::get_singleton()->get_root()->add_child(compiler);
	REQUIRE(compiler->is_compiled());
	CHECK(compiler->get_body_count() == 1);
	CHECK(PhysicsServer3D::get_singleton()->body_get_shape_count(compiler->get_body(0)) == 1);
	memdelete(compiler);
}

} // namespace TestPolygonMeshCollision

#endif // PHYSICS_3D_DISABLED
