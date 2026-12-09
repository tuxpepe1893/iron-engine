/**************************************************************************/
/*  test_geometry_instance_3d.cpp                                         */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

TEST_FORCE_LINK(test_geometry_instance_3d)

#include "scene/3d/mesh_instance_3d.h"
#include "scene/resources/material.h"
#include "scene/resources/shader.h"

namespace TestGeometryInstance3D {

static Ref<ShaderMaterial> make_material(const String &p_instance_uniforms) {
	Ref<Shader> shader;
	shader.instantiate();
	shader->set_code("shader_type spatial;\n" + p_instance_uniforms + "\nvoid fragment() {}\n");
	Ref<ShaderMaterial> material;
	material.instantiate();
	material->set_shader(shader);
	return material;
}

static bool has_instance_warning(const MeshInstance3D *p_node) {
	for (const String &warning : p_node->get_configuration_warnings()) {
		if (warning.contains("Per-instance shader parameters conflict")) {
			return true;
		}
	}
	return false;
}

TEST_CASE("[SceneTree][GeometryInstance3D] Instance uniform slot conflicts warn") {
	MeshInstance3D *node = memnew(MeshInstance3D);

	Ref<ShaderMaterial> color_a = make_material("instance uniform vec4 tint : instance_index(1);");
	Ref<ShaderMaterial> color_b = make_material("instance uniform vec4 tint : instance_index(1);");
	Ref<ShaderMaterial> other = make_material("instance uniform float amount : instance_index(1);");
	Ref<ShaderMaterial> elsewhere = make_material("instance uniform float amount : instance_index(2);");

	CHECK_FALSE(has_instance_warning(node));

	SUBCASE("Same uniform in the same slot is not a conflict") {
		node->set_material_override(color_a);
		node->set_material_overlay(color_b);
		CHECK_FALSE(has_instance_warning(node));
	}

	SUBCASE("A different uniform in the same slot conflicts") {
		node->set_material_override(color_a);
		node->set_material_overlay(other);
		CHECK(has_instance_warning(node));
	}

	SUBCASE("Different slots do not conflict") {
		node->set_material_override(color_a);
		node->set_material_overlay(elsewhere);
		CHECK_FALSE(has_instance_warning(node));
	}

	SUBCASE("Conflicts through next_pass are found") {
		color_a->set_next_pass(other);
		node->set_material_override(color_a);
		CHECK(has_instance_warning(node));
	}

	SUBCASE("A material reachable twice does not conflict with itself") {
		other->set_next_pass(color_a);
		color_a->set_next_pass(Ref<Material>());
		node->set_material_override(color_a);
		node->set_material_overlay(color_a);
		CHECK_FALSE(has_instance_warning(node));
	}

	memdelete(node);
}

} // namespace TestGeometryInstance3D
