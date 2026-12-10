/**************************************************************************/
/*  test_scene_cull_free.cpp                                              */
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

TEST_FORCE_LINK(test_scene_cull_free)

#include "servers/rendering/rendering_server.h"
#include "tests/test_tools.h"

namespace TestSceneCullFree {

// The test run's rendering server uses the dummy storages, which report a freed material like the GLES3 storage does.
TEST_CASE("[SceneCull] Freeing instances after their materials were freed does not touch the materials") {
	RenderingServer *rs = RenderingServer::get_singleton();
	REQUIRE(rs != nullptr);

	RID scenario = rs->scenario_create();
	RID mesh = rs->mesh_create();
	rs->mesh_add_surface(mesh, RenderingServerTypes::SurfaceData());

	RID surface_material = rs->material_create();
	rs->mesh_surface_set_material(mesh, 0, surface_material);
	RID override_material = rs->material_create();
	RID overlay_material = rs->material_create();

	RID by_surface = rs->instance_create2(mesh, scenario);
	RID by_override = rs->instance_create2(mesh, scenario);
	rs->instance_geometry_set_material_override(by_override, override_material);
	RID by_overlay = rs->instance_create2(mesh, scenario);
	rs->instance_geometry_set_material_overlay(by_overlay, overlay_material);

	// The materials go away while the instances still reference them, and no frame runs before the instances are freed.
	rs->free_rid(surface_material);
	rs->free_rid(override_material);
	rs->free_rid(overlay_material);
	rs->instance_set_transform(by_surface, Transform3D(Basis(), Vector3(1, 0, 0)));
	rs->instance_set_transform(by_override, Transform3D(Basis(), Vector3(2, 0, 0)));
	rs->instance_set_transform(by_overlay, Transform3D(Basis(), Vector3(3, 0, 0)));

	ErrorDetector detector;
	rs->free_rid(by_surface);
	rs->free_rid(by_override);
	rs->free_rid(by_overlay);
	CHECK_FALSE(detector.has_error);

	rs->free_rid(mesh);
	rs->free_rid(scenario);
}

} // namespace TestSceneCullFree
