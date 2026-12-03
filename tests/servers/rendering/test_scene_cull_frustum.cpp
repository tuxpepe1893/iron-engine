/**************************************************************************/
/*  test_scene_cull_frustum.cpp                                           */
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

TEST_FORCE_LINK(test_scene_cull_frustum)

#include "core/math/random_pcg.h"
#include "servers/rendering/renderer_scene_cull.h"

namespace TestSceneCullFrustum {

// The scalar test the instance bounds used before the vector path was added, written out as the reference.
static bool reference_in_frustum(const real_t *p_bounds, const Vector<Plane> &p_planes) {
	for (int i = 0; i < p_planes.size(); i++) {
		const Plane &plane = p_planes[i];
		const uint32_t sx = plane.normal.x > 0 ? 0 : 3;
		const uint32_t sy = plane.normal.y > 0 ? 1 : 4;
		const uint32_t sz = plane.normal.z > 0 ? 2 : 5;
		const Vector3 corner(p_bounds[sx], p_bounds[sy], p_bounds[sz]);
		if (plane.distance_to(corner) >= 0.0) {
			return false;
		}
	}
	return true;
}

static Vector<Plane> random_planes(RandomPCG &p_random, int p_count) {
	Vector<Plane> planes;
	for (int i = 0; i < p_count; i++) {
		Vector3 normal;
		switch (p_random.rand() % 4) {
			case 0: {
				// Axis aligned: some normal components are exactly zero or negative zero.
				normal[p_random.rand() % 3] = (p_random.rand() & 1) ? 1.0f : -1.0f;
				if (p_random.rand() % 3 == 0) {
					normal[(p_random.rand() + 1) % 3] = -0.0f;
				}
			} break;
			default: {
				normal = Vector3(p_random.random(-1.0f, 1.0f), p_random.random(-1.0f, 1.0f), p_random.random(-1.0f, 1.0f));
				if (normal.length_squared() < 0.01f) {
					normal = Vector3(0, 1, 0);
				}
				normal.normalize();
			} break;
		}
		planes.push_back(Plane(normal, p_random.random(-20.0f, 20.0f)));
	}
	return planes;
}

static void random_bounds(RandomPCG &p_random, real_t *r_bounds) {
	const Vector3 position(p_random.random(-30.0f, 30.0f), p_random.random(-30.0f, 30.0f), p_random.random(-30.0f, 30.0f));
	const Vector3 size(p_random.random(0.0f, 8.0f), p_random.random(0.0f, 8.0f), p_random.random(0.0f, 8.0f));
	const RendererSceneCull::InstanceBounds bounds(AABB(position, size));
	for (int i = 0; i < 6; i++) {
		r_bounds[i] = bounds.bounds[i];
	}
}

TEST_CASE("[SceneCull] Frustum bounds test agrees with the scalar reference") {
	RandomPCG random(20260511);
	uint32_t culled = 0;
	uint32_t kept = 0;
	// Plane counts around the group size of four, including none at all and the six of a camera frustum.
	for (int plane_count = 0; plane_count <= 10; plane_count++) {
		for (int set = 0; set < 60; set++) {
			const Vector<Plane> planes = random_planes(random, plane_count);
			const RendererSceneCull::Frustum frustum(planes);
			for (int test = 0; test < 400; test++) {
				RendererSceneCull::InstanceBounds bounds;
				real_t values[6];
				random_bounds(random, values);
				for (int i = 0; i < 6; i++) {
					bounds.bounds[i] = values[i];
				}
				const bool expected = reference_in_frustum(values, planes);
				CHECK(bounds.in_frustum(frustum) == expected);
				(expected ? kept : culled)++;
			}
		}
	}
	// A comparison where everything is culled or nothing is would prove little.
	CHECK(culled > 1000);
	CHECK(kept > 1000);
}

TEST_CASE("[SceneCull] Frustum bounds test agrees with the scalar reference for camera frustums") {
	RandomPCG random(7);
	uint32_t culled = 0;
	uint32_t kept = 0;
	for (int camera = 0; camera < 200; camera++) {
		Projection projection;
		projection.set_perspective(random.random(30.0f, 110.0f), random.random(0.5f, 2.5f), 0.05f, random.random(20.0f, 120.0f));
		Transform3D transform(Basis(Quaternion(Vector3(random.random(-1.0f, 1.0f), random.random(-1.0f, 1.0f), random.random(-1.0f, 1.0f)).normalized(), random.random(0.0f, 6.28f))),
				Vector3(random.random(-10.0f, 10.0f), random.random(-10.0f, 10.0f), random.random(-10.0f, 10.0f)));
		const Vector<Plane> planes = projection.get_projection_planes(transform);
		CHECK(planes.size() == 6);
		const RendererSceneCull::Frustum frustum(planes);
		for (int test = 0; test < 500; test++) {
			RendererSceneCull::InstanceBounds bounds;
			real_t values[6];
			random_bounds(random, values);
			for (int i = 0; i < 6; i++) {
				bounds.bounds[i] = values[i];
			}
			const bool expected = reference_in_frustum(values, planes);
			CHECK(bounds.in_frustum(frustum) == expected);
			(expected ? kept : culled)++;
		}
	}
	CHECK(culled > 1000);
	CHECK(kept > 1000);
}

TEST_CASE("[SceneCull] Frustum bounds test handles boundaries, empty bounds and non-finite values like the scalar reference") {
	Vector<Plane> planes;
	planes.push_back(Plane(Vector3(1, 0, 0), 5)); // x <= 5
	planes.push_back(Plane(Vector3(-1, 0, 0), 5)); // x >= -5
	planes.push_back(Plane(Vector3(0, 1, 0), 5));
	planes.push_back(Plane(Vector3(0, -1, 0), 5));
	planes.push_back(Plane(Vector3(0, 0, 1), 5));
	const RendererSceneCull::Frustum frustum(planes);

	const real_t inf = Math::INF;
	const real_t nan = Math::NaN;
	const real_t cases[][6] = {
		{ 5, 0, 0, 6, 1, 1 }, // Touches the plane exactly: culled, the test is inclusive.
		{ 4.999f, 0, 0, 6, 1, 1 }, // Just inside.
		{ -6, -1, -1, -5, 1, 1 }, // Touches the opposite plane.
		{ 0, 0, 0, 0, 0, 0 }, // A point.
		{ 5, 5, 5, 5, 5, 5 }, // A point on three planes.
		{ -inf, -inf, -inf, inf, inf, inf }, // Everything.
		{ nan, 0, 0, 1, 1, 1 }, // NaN never culls.
		{ 0, nan, 0, 1, 1, 1 },
		{ 0, 0, 0, nan, 1, 1 },
		{ 10, 0, 0, inf, 1, 1 },
		{ -0.0f, -0.0f, -0.0f, 0.0f, 0.0f, 0.0f },
	};
	for (const auto &values : cases) {
		RendererSceneCull::InstanceBounds bounds;
		for (int i = 0; i < 6; i++) {
			bounds.bounds[i] = values[i];
		}
		CHECK(bounds.in_frustum(frustum) == reference_in_frustum(values, planes));
	}

	// An empty frustum culls nothing.
	const RendererSceneCull::Frustum empty{ Vector<Plane>() };
	RendererSceneCull::InstanceBounds bounds(AABB(Vector3(1, 2, 3), Vector3(1, 1, 1)));
	CHECK(bounds.in_frustum(empty));
}

TEST_CASE("[SceneCull] Copied frustums cull the same as the original") {
	RandomPCG random(99);
	const Vector<Plane> planes = random_planes(random, 6);
	const RendererSceneCull::Frustum original(planes);
	RendererSceneCull::Frustum copy(original);
	RendererSceneCull::Frustum assigned;
	assigned = original;
	for (int test = 0; test < 2000; test++) {
		RendererSceneCull::InstanceBounds bounds;
		real_t values[6];
		random_bounds(random, values);
		for (int i = 0; i < 6; i++) {
			bounds.bounds[i] = values[i];
		}
		const bool expected = reference_in_frustum(values, planes);
		CHECK(bounds.in_frustum(original) == expected);
		CHECK(bounds.in_frustum(copy) == expected);
		CHECK(bounds.in_frustum(assigned) == expected);
	}
}

} // namespace TestSceneCullFrustum
