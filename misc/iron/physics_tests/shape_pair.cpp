/**************************************************************************/
/*  shape_pair.cpp                                                        */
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

#include "box2d_shape_pair.h"

#include <cstdio>
#include <cstdlib>
#include <random>

// b2CollidePolygons takes the pose of B in A's frame and returns the manifold in frame A. The solver witnesses
// below are in world space with the first polygon's frame at the origin, so move the native result there.
static b2LocalManifold native_polygon_manifold(const b2Polygon &p_a, b2Transform p_a_world, const b2Polygon &p_b, b2Transform p_b_world) {
	b2LocalManifold manifold = b2CollidePolygons(&p_a, &p_b, b2InvMulTransforms(p_a_world, p_b_world));
	manifold.normal = b2RotateVector(p_a_world.q, manifold.normal);
	for (int i = 0; i < manifold.pointCount; ++i) {
		manifold.points[i].point = b2TransformPoint(p_a_world, manifold.points[i].point);
	}
	return manifold;
}

static void require(bool condition, const char *message) {
	if (!condition) {
		std::fprintf(stderr, "%s\n", message);
		std::exit(1);
	}
}

int main() {
	box2d_shape_pair::Contacts contacts;
	b2Vec2 origin = { 0, 0 }, nearby = { 1.5f, 0 }, distant = { 5, 0 };
	b2ShapeProxy a = b2MakeProxy(&origin, 1, 1), b = b2MakeProxy(&nearby, 1, 1);
	require(box2d_shape_pair::collide(a, {}, b, {}, contacts), "Overlapping circles missed");
	require(contacts.count == 1 && std::abs(contacts.points[0].x - 1) < 1e-5f && std::abs(contacts.points[1].x - 0.5f) < 1e-5f, "Circle contact witnesses are incorrect");
	b = b2MakeProxy(&distant, 1, 1);
	require(!box2d_shape_pair::collide(a, {}, b, {}, contacts), "Separated circles collide");
	require(box2d_shape_pair::collide(a, { 5, 0 }, b, {}, contacts), "Swept circle missed");
	// Equal velocity keeps the circles apart at every instant, but their swept
	// volumes overlap. This distinguishes Shape2D semantics from time of impact.
	require(box2d_shape_pair::collide(a, { 10, 0 }, b, { 10, 0 }, contacts), "Both swept volumes must be compared independently");
	b2Vec2 box_a[] = { { -1, -1 }, { 1, -1 }, { 1, 1 }, { -1, 1 } };
	b2Vec2 box_b[] = { { 0.5f, -1 }, { 2.5f, -1 }, { 2.5f, 1 }, { 0.5f, 1 } };
	require(box2d_shape_pair::collide(b2MakeProxy(box_a, 4, 0), {}, b2MakeProxy(box_b, 4, 0), {}, contacts), "Overlapping boxes missed");
	require(contacts.count == 2, "Box face contact should have two witnesses");
	for (int i = 0; i < 2; ++i) {
		require(std::abs(contacts.points[2 * i].x - 1) < 1e-5f && std::abs(contacts.points[2 * i + 1].x - 0.5f) < 1e-5f, "Box witnesses are not on their faces");
	}

	// A slightly tilted face still needs two solver anchors. Compare against
	// native polygon clipping, including reversed shape order and rounded skin.
	for (float angle : { -0.01f, 0.0f, 0.01f }) {
		for (float radius : { 0.0f, 0.05f }) {
			b2Polygon floor = b2MakeBox(5, 1), moving = b2MakeBox(1, 1);
			floor.radius = moving.radius = radius;
			b2Transform xf = { { 0, 1.9f }, b2MakeRot(angle) };
			const b2ShapeProxy floor_proxy = b2MakeProxy(floor.vertices, floor.count, radius);
			const b2ShapeProxy moving_proxy = b2MakeOffsetProxy(moving.vertices, moving.count, radius, xf.p, xf.q);
			for (bool reverse : { false, true }) {
				const b2LocalManifold expected = reverse ? native_polygon_manifold(moving, xf, floor, b2Transform_identity) : native_polygon_manifold(floor, b2Transform_identity, moving, xf);
				require(box2d_shape_pair::solver_contacts(reverse ? moving_proxy : floor_proxy, reverse ? floor_proxy : moving_proxy, 0.02f, contacts), "Solver missed a tilted resting face");
				require(contacts.count == 2 && expected.pointCount == 2, "Solver collapsed a tilted resting face to a single anchor");
				require(b2Distance(contacts.normal, expected.normal) < 1e-4f, "Solver face normal disagrees with native clipping");
				for (int i = 0; i < contacts.count; ++i) {
					b2Vec2 midpoint = b2MulSV(0.5f, b2Add(contacts.points[2 * i], contacts.points[2 * i + 1]));
					int nearest = b2Distance(midpoint, expected.points[0].point) < b2Distance(midpoint, expected.points[1].point) ? 0 : 1;
					require(b2Distance(midpoint, expected.points[nearest].point) < 1e-4f, "Solver anchor disagrees with native face clipping");
					float separation = b2Dot(b2Sub(contacts.points[2 * i + 1], contacts.points[2 * i]), contacts.normal);
					require(std::abs(separation - expected.points[nearest].separation) < 1e-4f, "Solver face separation disagrees with native clipping");
				}
			}
		}
	}

	for (int count : { 9, 12, 33, 128 }) {
		std::vector<b2Vec2> hull;
		for (int i = 0; i < count; ++i) {
			float angle = 2 * B2_PI * i / count;
			hull.push_back({ 10 * std::cos(angle), 10 * std::sin(angle) });
		}
		b2RayCastInput ray = { { 20, 0 }, { -30, 0 }, 1 };
		const b2CastOutput entry = box2d_shape_pair::ray_cast_hull(ray, hull.data(), count);
		require(entry.hit && std::abs(entry.fraction - 1.0f / 3) < 1e-5f && b2Distance(entry.point, { 10, 0 }) < 1e-4f, "Ray lost large hull entry boundary");
		ray.origin = { 2, 1 };
		ray.translation = { 0, 30 };
		require(!box2d_shape_pair::ray_cast_hull(ray, hull.data(), count).hit, "Ray starting inside large hull hit a partition edge");
		ray.origin = { 20, 11 };
		ray.translation = { -40, 0 };
		require(!box2d_shape_pair::ray_cast_hull(ray, hull.data(), count).hit, "Ray outside large hull reported a hit");
		const box2d_shape_pair::ProxyView polygon(hull.data(), count);
		const b2ShapeProxy circle = b2MakeProxy(&origin, 1, 1);
		const float depth = 10 * std::cos(B2_PI / count) + 1;
		for (bool reverse : { false, true }) {
			require(reverse ? box2d_shape_pair::collide(circle, {}, polygon, {}, contacts) : box2d_shape_pair::collide(polygon, {}, circle, {}, contacts), "Contained circle missed in large hull");
			require(contacts.count == 1, "Contained circle should have one witness pair");
			require(std::abs(b2Distance(contacts.points[0], contacts.points[1]) - depth) < 1e-4f, "Large hull containment used an internal edge");
			require(b2Length(contacts.points[reverse ? 1 : 0]) > 9, "Large hull witness is not on outer boundary");
		}
		b2Vec2 outside = { 20, 0 };
		const b2ShapeProxy separated = b2MakeProxy(&outside, 1, 1);
		require(!box2d_shape_pair::collide(polygon, {}, separated, {}, contacts), "Separated circle collides with large hull");
		require(box2d_shape_pair::collide(polygon, {}, separated, { -15, 0 }, contacts), "Circle sweep into large hull missed");
		require(box2d_shape_pair::collide(polygon, { 15, 0 }, separated, {}, contacts), "Large hull sweep into circle missed");
	}

	std::mt19937 random(0x5eed);
	std::uniform_real_distribution<float> position(-3, 3), size(0.05f, 1), angle(-3.14f, 3.14f);
	auto shape = [&]() {
		b2Vec2 center = { position(random), position(random) };
		b2Rot rotation = b2MakeRot(angle(random));
		float x = size(random), y = size(random);
		b2Vec2 points[] = { { -x, -y }, { x, -y }, { x, y }, { -x, y } };
		int count = 1 << (random() % 3);
		for (int i = 0; i < count; ++i) {
			points[i] = b2Add(center, b2RotateVector(rotation, points[i]));
		}
		return b2MakeProxy(points, count, size(random));
	};
	for (int i = 0; i < 2000; ++i) {
		const b2Polygon polygon = b2MakeOffsetBox(size(random), size(random), { position(random), position(random) }, b2MakeRot(angle(random)));
		const b2RayCastInput ray = { { position(random), position(random) }, { position(random), position(random) }, 1 };
		b2CastOutput expected = b2CastRayPolygon(&polygon, &ray);
		// The native cast reports a ray that starts inside as a hit at fraction 0 with a zero normal. Shape2D
		// queries have no entry face for it, and ray_cast_hull deliberately reports no hit.
		if (expected.hit && expected.normal.x == 0 && expected.normal.y == 0) {
			expected.hit = false;
		}
		const b2CastOutput actual = box2d_shape_pair::ray_cast_hull(ray, polygon.vertices, polygon.count);
		require(expected.hit == actual.hit, "Hull ray hit disagrees with native polygon oracle");
		if (expected.hit) {
			require(std::abs(expected.fraction - actual.fraction) < 1e-5f && b2Distance(expected.point, actual.point) < 1e-4f && b2Distance(expected.normal, actual.normal) < 1e-4f, "Hull ray witness disagrees with native polygon oracle");
		}
	}
	random.seed(0x5eed);
	for (int i = 0; i < 10000; ++i) {
		a = shape();
		b = shape();
		b2Vec2 motion_a = {}, motion_b = {};
		b2DistanceInput input = {};
		input.proxyA = a;
		input.proxyB = b;
		if (i % 2) {
			a.count = b.count = 1;
			motion_a = { position(random), position(random) };
			motion_b = { position(random), position(random) };
			b2Vec2 swept_a[] = { a.points[0], b2Add(a.points[0], motion_a) };
			b2Vec2 swept_b[] = { b.points[0], b2Add(b.points[0], motion_b) };
			input.proxyA = b2MakeProxy(swept_a, 2, a.radius);
			input.proxyB = b2MakeProxy(swept_b, 2, b.radius);
		}
		input.transform = b2Transform_identity;
		// The pinned native implementation deliberately skips radius subtraction
		// below 0.1 * linear slop. Query core distance and subtract explicitly so
		// that a tiny core gap inside large radii is not mistaken for separation.
		input.useRadii = false;
		b2SimplexCache cache = {};
		b2DistanceOutput reference = b2ComputeShapeDistance(&input, &cache, nullptr, 0);
		const float separation = reference.distance - a.radius - b.radius;
		bool result = box2d_shape_pair::collide(a, motion_a, b, motion_b, contacts);
		if (separation < -1e-5f) {
			require(result, "Native distance oracle reports an overlap missed by SAT");
		}
		if (separation > 1e-5f && result) {
			std::fprintf(stderr, "sample=%d distance=%.9g radii=%.9g,%.9g\n", i, reference.distance, a.radius, b.radius);
			for (int j = 0; j < a.count; ++j) {
				std::fprintf(stderr, "a %.9g %.9g\n", a.points[j].x, a.points[j].y);
			}
			for (int j = 0; j < b.count; ++j) {
				std::fprintf(stderr, "b %.9g %.9g\n", b.points[j].x, b.points[j].y);
			}
			require(false, "Native distance oracle reports separation missed by SAT");
		}
		require(result == box2d_shape_pair::collide(b, motion_b, a, motion_a, contacts), "Shape order changes collision result");
	}
	std::puts("IRON_SHAPE_PAIR_PASS: analytic sweeps, contacts, and large-hull rays; 2000 native-ray and 10000 native-distance comparisons");
}
