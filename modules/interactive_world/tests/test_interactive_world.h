/**************************************************************************/
/*  test_interactive_world.h                                              */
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

#pragma once

// Interactive world module tests: the water and smoke volumes draw without scene depth.

#include "../volumetric_smoke_3d.h"
#include "../water_volume_3d.h"

#include "scene/3d/multimesh_instance_3d.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/mesh.h"
#include "scene/resources/multimesh.h"
#include "tests/test_macros.h"

namespace TestInteractiveWorld {

static MeshInstance3D *_find_mesh_instance(Node *p_parent, const String &p_name) {
	return Object::cast_to<MeshInstance3D>(p_parent->find_child(p_name, false, false));
}

TEST_CASE("[SceneTree][WaterVolume3D] Drawn with standard materials and no scene depth") {
	WaterVolume3D *water = memnew(WaterVolume3D);
	SceneTree::get_singleton()->get_root()->add_child(water);

	MeshInstance3D *surface = _find_mesh_instance(water, "WaterSurface");
	MeshInstance3D *underwater = _find_mesh_instance(water, "UnderwaterFog");
	REQUIRE(surface != nullptr);
	REQUIRE(underwater != nullptr);

	Ref<StandardMaterial3D> surface_material = surface->get_material_override();
	Ref<StandardMaterial3D> underwater_material = underwater->get_material_override();
	CHECK(surface_material.is_valid());
	CHECK(underwater_material.is_valid());
	CHECK(surface_material->get_transparency() == BaseMaterial3D::TRANSPARENCY_ALPHA);
	CHECK(underwater_material->get_cull_mode() == BaseMaterial3D::CULL_FRONT);

	Ref<ArrayMesh> mesh = surface->get_mesh();
	REQUIRE(mesh.is_valid());
	CHECK(mesh->get_surface_count() == 1);
	Array arrays = mesh->surface_get_arrays(0);
	PackedVector3Array vertices = arrays[Mesh::ARRAY_VERTEX];
	CHECK(vertices.size() > 0);

	SUBCASE("The waves are displaced on the CPU with the same function as the buoyancy") {
		water->set_wave_height(.5);
		arrays = mesh->surface_get_arrays(0);
		vertices = arrays[Mesh::ARRAY_VERTEX];
		real_t highest = -1e20, lowest = 1e20;
		for (const Vector3 &vertex : vertices) {
			highest = MAX(highest, vertex.y);
			lowest = MIN(lowest, vertex.y);
		}
		CHECK(highest > .05);
		CHECK(lowest < -.05);
		CHECK(highest <= .5 + CMP_EPSILON);
	}

	SUBCASE("Without waves the surface is flat") {
		water->set_wave_height(0);
		arrays = mesh->surface_get_arrays(0);
		vertices = arrays[Mesh::ARRAY_VERTEX];
		for (const Vector3 &vertex : vertices) {
			CHECK(vertex.y == doctest::Approx(0));
		}
		CHECK(water->get_surface_height(Vector3(1, 0, 1)) == doctest::Approx(0));
		CHECK(water->get_water_depth(Vector3(0, -1, 0)) == doctest::Approx(1));
		CHECK(water->contains_point(Vector3(0, -1, 0)));
		CHECK_FALSE(water->contains_point(Vector3(0, 1, 0)));
	}

	SUBCASE("The absorption tints the volume") {
		water->set_absorption(.001);
		real_t light = underwater_material->get_albedo().a;
		water->set_absorption(2);
		real_t dark = underwater_material->get_albedo().a;
		CHECK(dark > light);
	}

	memdelete(water);
}

TEST_CASE("[SceneTree][VolumetricSmoke3D] Drawn as camera facing puffs and no scene depth") {
	VolumetricSmoke3D *smoke = memnew(VolumetricSmoke3D);
	SceneTree::get_singleton()->get_root()->add_child(smoke);

	MultiMeshInstance3D *puffs = Object::cast_to<MultiMeshInstance3D>(smoke->find_child("SmokePuffs", false, false));
	REQUIRE(puffs != nullptr);
	Ref<StandardMaterial3D> material = puffs->get_material_override();
	REQUIRE(material.is_valid());
	CHECK(material->get_billboard_mode() == BaseMaterial3D::BILLBOARD_ENABLED);
	CHECK(material->get_texture(BaseMaterial3D::TEXTURE_ALBEDO).is_valid());
	CHECK_FALSE(smoke->is_visible());
	CHECK_FALSE(smoke->is_active());

	smoke->emit_smoke();
	CHECK(smoke->is_active());
	CHECK(smoke->is_visible());
	Ref<MultiMesh> multimesh = puffs->get_multimesh();
	REQUIRE(multimesh.is_valid());
	CHECK(multimesh->get_instance_count() > 0);
	CHECK(multimesh->get_instance_count() <= 12 * 12 * 12);
	CHECK(smoke->get_total_density() > 0);

	SUBCASE("Clearing smoke removes density") {
		real_t before = smoke->get_total_density();
		smoke->clear_sphere(Vector3(), 100, 1);
		CHECK(smoke->get_total_density() < before);
		CHECK(multimesh->get_visible_instance_count() == 0);
	}

	SUBCASE("The resolution is bounded") {
		smoke->set_resolution(1000);
		CHECK(smoke->get_resolution() == 48);
		CHECK(multimesh->get_instance_count() <= 12 * 12 * 12);
	}

	memdelete(smoke);
}

} // namespace TestInteractiveWorld
