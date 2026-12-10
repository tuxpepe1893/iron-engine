/**************************************************************************/
/*  test_mapping_copies.cpp                                               */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_mapping_copies)

#ifdef TOOLS_ENABLED

#include "editor/scene/3d/mapping/mapping_face_clipboard.h"
#include "editor/scene/3d/mapping/mapping_modal_tool.h"
#include "editor/scene/3d/mapping/mapping_selection.h"

// The face clipboard and Paste Special placement, the mirror tool's geometry, select similar and
// the checks behind bad face highlighting and backface selection.

namespace TestMappingCopies {

static Ref<PolygonMesh> make_box() {
	return PolygonMesh::create_box(AABB(Vector3(0, 0, 0), Vector3(2, 1, 3)));
}

TEST_CASE("[MappingCopies] Faces survive the clipboard text") {
	Ref<PolygonMesh> mesh = make_box();
	PolygonMesh::TextureParameters texture = mesh->get_face_texture_parameters(2);
	texture.scale = Vector2(0.5, 0.25);
	texture.offset = Vector2(3, 4);
	mesh->set_face_texture_parameters(2, texture);
	MappingFaceClipboard copied = MappingFaceClipboard::from_faces(mesh, { 2, 3 });
	CHECK(copied.faces.size() == 2);
	CHECK(copied.vertices.size() <= 8);

	MappingFaceClipboard pasted;
	REQUIRE(MappingFaceClipboard::from_text(copied.to_text(), pasted));
	CHECK(pasted.faces.size() == 2);
	CHECK(pasted.vertices == copied.vertices);

	Ref<PolygonMesh> target = make_box();
	int faces_before = target->get_face_count();
	Vector<int> added = pasted.paste_into(target);
	REQUIRE(added.size() == 2);
	CHECK(target->get_face_count() == faces_before + 2);
	CHECK(target->get_face_area(added[0]) == doctest::Approx(mesh->get_face_area(2)));
	PolygonMesh::TextureParameters got = target->get_face_texture_parameters(added[0]);
	CHECK(got.scale.is_equal_approx(Vector2(0.5, 0.25)));
	CHECK(got.offset.is_equal_approx(Vector2(3, 4)));
	// Offset shifts the pasted vertices.
	Vector<int> shifted = pasted.paste_into(target, Vector3(10, 0, 0));
	CHECK(target->get_face_center(shifted[0]).x == doctest::Approx(target->get_face_center(added[0]).x + 10));
}

TEST_CASE("[MappingCopies] Text that is not copied faces is refused") {
	MappingFaceClipboard clipboard;
	CHECK_FALSE(MappingFaceClipboard::from_text("", clipboard));
	CHECK_FALSE(MappingFaceClipboard::from_text("hello", clipboard));
	CHECK_FALSE(MappingFaceClipboard::from_text("{\"_type\":\"other\",\"_data\":{}}", clipboard));
	CHECK_FALSE(MappingFaceClipboard::from_text("{\"_type\":\"mesh_faces\",\"_data\":{\"vertices\":[[0,0,0]],\"faces\":[]}}", clipboard));
	// A face with a bad vertex index is skipped, the good one stays.
	CHECK(MappingFaceClipboard::from_text("{\"_type\":\"mesh_faces\",\"_data\":{\"vertices\":[[0,0,0],[1,0,0],[0,1,0]],\"faces\":[{\"vertices\":[0,1,9]},{\"vertices\":[0,1,2]}]}}", clipboard));
	CHECK(clipboard.faces.size() == 1);
}

TEST_CASE("[MappingCopies] Paste Special places the copies") {
	Transform3D source(Basis::from_euler(Vector3(0, Math::PI / 2, 0)), Vector3(10, 0, 0));
	Vector3 center(1, 0, 0);
	MappingFaceClipboard::PasteSpecial options;
	options.copies = 3;
	options.offset = Vector3(0, 2, 0);
	options.rotation = Vector3(0, 90, 0);

	// Start at the original: the first copy is on it, the next add the offset and rotation.
	Vector<Transform3D> t = MappingFaceClipboard::copy_transforms(options, source, center);
	REQUIRE(t.size() == 3);
	CHECK(t[0].origin.is_equal_approx(source.xform(center)));
	CHECK(t[2].origin.is_equal_approx(source.xform(center) + Vector3(0, 4, 0)));
	CHECK(t[2].basis.is_equal_approx(source.basis * Basis::from_euler(Vector3(0, Math::PI, 0))));

	// From the world origin the first copy is already offset.
	options.center_original = false;
	t = MappingFaceClipboard::copy_transforms(options, source, center);
	CHECK(t[0].origin.is_equal_approx(Vector3(0, 2, 0)));
	CHECK(t[1].origin.is_equal_approx(Vector3(0, 4, 0)));
	CHECK(t[1].basis.is_equal_approx(Basis::from_euler(Vector3(0, Math::PI, 0))));

	// Relative: the offset turns with the previous copy.
	options.center_original = true;
	options.relative_to_last = true;
	options.offset = Vector3(1, 0, 0);
	options.rotation = Vector3(0, 90, 0);
	t = MappingFaceClipboard::copy_transforms(options, Transform3D(), Vector3());
	CHECK(t[0].origin.is_equal_approx(Vector3()));
	CHECK(t[1].origin.is_equal_approx(Vector3(1, 0, 0)));
	// The second copy is turned 90 degrees, so its +X offset runs along the first copy's... world -Z.
	CHECK(t[2].origin.is_equal_approx(Vector3(1, 0, 0) + t[1].basis.xform(Vector3(1, 0, 0))));
	CHECK(t[2].origin.z == doctest::Approx(-1));
}

TEST_CASE("[MappingCopies] The mirror line makes a plane") {
	Plane plane;
	// A line along X on the ground: the plane stands on it and faces along Z.
	REQUIRE(MappingModalTool::get_mirror_plane(Vector3(0, 1, 0), Vector3(0, 0, 2), Vector3(4, 0, 2), plane));
	CHECK(plane.normal.is_equal_approx(Vector3(0, 0, -1)));
	CHECK(plane.distance_to(Vector3(7, 3, 2)) == doctest::Approx(0));
	CHECK_FALSE(MappingModalTool::get_mirror_plane(Vector3(0, 1, 0), Vector3(1, 0, 1), Vector3(1, 0, 1), plane));
	// A line along the plane's own normal cannot stand a plane.
	CHECK_FALSE(MappingModalTool::get_mirror_plane(Vector3(0, 1, 0), Vector3(0, 0, 0), Vector3(0, 5, 0), plane));
}

TEST_CASE("[MappingCopies] A mirrored node lands where the reflection puts it") {
	Plane plane(Vector3(1, 0, 1).normalized(), 2.0);
	Transform3D world(Basis::from_euler(Vector3(0.3, 0.7, -0.2)).scaled(Vector3(1, 2, 3)), Vector3(3, 1, -2));
	Transform3D mirrored = MappingModalTool::mirror_transform(world, plane);
	// A proper rotation, so the node does not need a negative scale.
	CHECK(mirrored.basis.determinant() > 0);
	Transform3D flip(Basis::from_scale(Vector3(-1, 1, 1)), Vector3());
	for (const Vector3 &local : { Vector3(1, 0, 0), Vector3(0.5, 2, -1), Vector3(-3, 1, 4) }) {
		Vector3 p = world.xform(local);
		Vector3 reflected = p - plane.normal * (2 * plane.distance_to(p));
		// The copy's mesh is flipped along X, then the mirrored transform places it.
		CHECK(mirrored.xform(flip.xform(local)).is_equal_approx(reflected));
	}
}

TEST_CASE("[MappingCopies] Select similar") {
	Ref<PolygonMesh> mesh = PolygonMesh::create_box(AABB(Vector3(0, 0, 0), Vector3(2, 2, 2)));
	// The six faces of a cube share one area; stretching one pair apart tells them apart.
	CHECK(MappingSelection::find_similar_faces(mesh, { 0 }).size() == 6);
	Ref<PolygonMesh> stretched = make_box(); // 2 x 1 x 3: three pairs of different areas.
	Vector<int> similar = MappingSelection::find_similar_faces(stretched, { 0 });
	CHECK(similar.size() == 2);
	CHECK(similar.has(0));
	// Hidden faces are left out.
	HashSet<int> hidden;
	hidden.insert(similar[1]);
	CHECK(MappingSelection::find_similar_faces(stretched, { 0 }, 0.01, &hidden).size() == 1);

	CHECK(MappingSelection::get_topology_key(make_box()) == MappingSelection::get_topology_key(mesh));
	CHECK(MappingSelection::get_topology_key(PolygonMesh::create_wedge(AABB(Vector3(), Vector3(1, 1, 1)))) != MappingSelection::get_topology_key(mesh));
}

TEST_CASE("[MappingCopies] Bad faces are degenerate or not flat") {
	Ref<PolygonMesh> mesh = make_box();
	CHECK(mesh->find_bad_faces().is_empty());
	// Lift one corner of a face off its plane.
	Vector<int> corners = mesh->get_face_vertices(0);
	mesh->vertices[corners[0]] += mesh->get_face_normal(0) * 0.5;
	mesh->changed();
	CHECK(mesh->find_bad_faces().has(0));
	// A sliver with no area.
	int a = mesh->add_vertex(Vector3(5, 0, 0));
	int b = mesh->add_vertex(Vector3(6, 0, 0));
	int c = mesh->add_vertex(Vector3(7, 0, 0));
	int sliver = mesh->add_face({ a, b, c });
	CHECK(mesh->find_bad_faces().has(sliver));
}

TEST_CASE("[MappingCopies] Rays can skip the back of faces") {
	Ref<PolygonMesh> mesh = make_box();
	Vector3 from(1, 0.5, 10);
	Vector3 down(0, 0, -1);
	// From outside, the +Z face is hit first either way.
	int front = mesh->intersect_ray(from, down);
	CHECK(front >= 0);
	CHECK(mesh->intersect_ray(from, down, nullptr, nullptr, true) == front);
	// From inside, looking out through a wall: its back is seen, which backface culling ignores.
	Vector3 inside(1, 0.5, 1.5);
	CHECK(mesh->intersect_ray(inside, down) >= 0);
	CHECK(mesh->intersect_ray(inside, down, nullptr, nullptr, true) == -1);
}

} // namespace TestMappingCopies

#endif // TOOLS_ENABLED
