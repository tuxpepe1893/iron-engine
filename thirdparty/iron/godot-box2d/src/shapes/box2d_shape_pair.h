#pragma once

#include "../../../box2d/src/half_space.h"

#include <box2d/box2d.h>

#include <algorithm>
#include <cmath>
#include <limits>
#include <vector>

// Shape2D's motion queries compare the two swept volumes, not simultaneous
// trajectories. Keep both sweeps in the support set, including the rounded skin.
namespace box2d_shape_pair {
struct ProxyView {
	const b2Vec2 *points = nullptr;
	int count = 0;
	float radius = 0;
	ProxyView() = default;
	ProxyView(const b2ShapeProxy &p_proxy) : points(p_proxy.points), count(p_proxy.count), radius(p_proxy.radius) {}
	ProxyView(const b2Vec2 *p_points, int p_count, float p_radius = 0) : points(p_points), count(p_count), radius(p_radius) {}
};

// Clip against every outer half-space, without the native polygon vertex cap.
// Initial containment has no entry face and therefore produces no ray hit.
inline b2CastOutput ray_cast_hull(const b2RayCastInput &p_input, const b2Vec2 *p_points, int p_count) {
	b2CastOutput result = {};
	if (p_count < 3) {
		return result;
	}
	float lower = 0, upper = p_input.maxFraction;
	b2Vec2 entry_normal = {};
	bool entered = false;
	for (int i = 0; i < p_count; ++i) {
		const b2Vec2 normal = b2Normalize(b2RightPerp(b2Sub(p_points[(i + 1) % p_count], p_points[i])));
		const float numerator = b2Dot(normal, b2Sub(p_points[i], p_input.origin));
		const float denominator = b2Dot(normal, p_input.translation);
		if (denominator == 0) {
			if (numerator < 0) {
				return result;
			}
		} else if (denominator < 0 && numerator < lower * denominator) {
			lower = numerator / denominator;
			entry_normal = normal;
			entered = true;
		} else if (denominator > 0 && numerator < upper * denominator) {
			upper = numerator / denominator;
		}
		if (upper < lower) {
			return result;
		}
	}
	if (entered) {
		result.hit = true;
		result.fraction = lower;
		result.point = b2MulAdd(p_input.origin, lower, p_input.translation);
		result.normal = entry_normal;
	}
	return result;
}

struct SweptShape {
	std::vector<b2Vec2> points;
	int count = 0;
	float radius = 0;

	SweptShape(ProxyView p_proxy, b2Vec2 p_motion) : radius(p_proxy.radius) {
		points.reserve(2 * p_proxy.count);
		for (int i = 0; i < p_proxy.count; ++i) {
			points.push_back(p_proxy.points[i]);
		}
		if (b2LengthSquared(p_motion) > 0) {
			for (int i = 0; i < p_proxy.count; ++i) {
				points.push_back(b2Add(p_proxy.points[i], p_motion));
			}
		}
		std::sort(points.begin(), points.end(), [](b2Vec2 a, b2Vec2 b) { return a.x < b.x || (a.x == b.x && a.y < b.y); });
		points.erase(std::unique(points.begin(), points.end(), [](b2Vec2 a, b2Vec2 b) { return a.x == b.x && a.y == b.y; }), points.end());
		if (points.size() > 2) {
			std::vector<b2Vec2> hull;
			auto append = [&](b2Vec2 p, size_t minimum) {
				while (hull.size() >= minimum && b2Cross(b2Sub(hull.back(), hull[hull.size() - 2]), b2Sub(p, hull.back())) <= 0) {
					hull.pop_back();
				}
				hull.push_back(p);
			};
			for (b2Vec2 p : points) {
				append(p, 2);
			}
			const size_t minimum = hull.size() + 1;
			for (int i = int(points.size()) - 2; i >= 0; --i) {
				append(points[i], minimum);
			}
			hull.pop_back();
			points = std::move(hull);
		}
		count = int(points.size());
	}

	void project(b2Vec2 p_axis, float &r_min, float &r_max) const {
		r_min = r_max = b2Dot(points[0], p_axis);
		for (int i = 1; i < count; ++i) {
			float value = b2Dot(points[i], p_axis);
			r_min = std::min(r_min, value);
			r_max = std::max(r_max, value);
		}
		r_min -= radius;
		r_max += radius;
	}

	void support_edge(b2Vec2 p_axis, b2Vec2 &r_a, b2Vec2 &r_b) const {
		float maximum = -std::numeric_limits<float>::infinity();
		for (int i = 0; i < count; ++i) {
			maximum = std::max(maximum, b2Dot(points[i], p_axis));
		}
		const b2Vec2 tangent = b2LeftPerp(p_axis);
		float minimum_tangent = std::numeric_limits<float>::infinity();
		float maximum_tangent = -minimum_tangent;
		for (int i = 0; i < count; ++i) {
			if (maximum - b2Dot(points[i], p_axis) > 1e-6f) {
				continue;
			}
			float value = b2Dot(points[i], tangent);
			if (value < minimum_tangent) {
				minimum_tangent = value;
				r_a = b2MulAdd(points[i], radius, p_axis);
			}
			if (value > maximum_tangent) {
				maximum_tangent = value;
				r_b = b2MulAdd(points[i], radius, p_axis);
			}
		}
	}
};

struct Contacts {
	b2Vec2 normal = {};
	b2Vec2 points[4] = {};
	uint16_t ids[2] = { 0, 1 };
	int count = 0;
};

inline bool half_space_contacts(b2Plane p_plane, ProxyView p_shape, b2Vec2 p_motion, Contacts &r_contacts, float p_speculative_distance = 0) {
	r_contacts = {};
	if (p_shape.count == 0) {
		return false;
	}
	const b2Manifold manifold = b2HalfSpace_Manifold(p_plane, b2Transform_identity,
			{ p_shape.points, p_shape.count, p_shape.radius }, { p_motion, b2Rot_identity }, p_speculative_distance);
	r_contacts.normal = p_plane.normal;
	for (int i = 0; i < manifold.pointCount; ++i) {
		const auto &point = manifold.points[i];
		// Godot world-boundary queries require penetration, not tangency.
		if (p_speculative_distance == 0 && point.separation >= 0) {
			continue;
		}
		int index = r_contacts.count++;
		r_contacts.ids[index] = point.id;
		// b2ManifoldPoint carries world-oriented anchors; the contact point is
		// the body-B position plus anchorB (transformB is { p_motion, identity }).
		const b2Vec2 contact_point = b2Add(p_motion, point.anchorB);
		r_contacts.points[2 * index] = b2MulAdd(contact_point, -0.5f * point.separation, manifold.normal);
		r_contacts.points[2 * index + 1] = b2MulAdd(contact_point, 0.5f * point.separation, manifold.normal);
	}
	return r_contacts.count > 0;
}

inline void reverse_contacts(Contacts &r_contacts) {
	r_contacts.normal = b2Neg(r_contacts.normal);
	for (int i = 0; i < r_contacts.count; ++i) {
		std::swap(r_contacts.points[2 * i], r_contacts.points[2 * i + 1]);
	}
}

inline bool collide(ProxyView p_a, b2Vec2 p_motion_a, ProxyView p_b, b2Vec2 p_motion_b, Contacts &r_contacts) {
	r_contacts = {};
	if (p_a.count <= 0 || p_b.count <= 0) {
		return false;
	}
	const SweptShape a(p_a, p_motion_a), b(p_b, p_motion_b);
	float depth = std::numeric_limits<float>::infinity();
	b2Vec2 normal = { 1, 0 };
	auto test_axis = [&](b2Vec2 axis) {
		if (b2LengthSquared(axis) < 1e-20f) {
			return true;
		}
		axis = b2Normalize(axis);
		float min_a, max_a, min_b, max_b;
		a.project(axis, min_a, max_a);
		b.project(axis, min_b, max_b);
		if (max_a < min_b || max_b < min_a) {
			return false;
		}
		float forward = max_a - min_b, backward = max_b - min_a;
		if (std::min(forward, backward) < depth) {
			depth = std::min(forward, backward);
			normal = forward <= backward ? axis : b2Neg(axis);
		}
		return true;
	};
	if (!test_axis({ 1, 0 }) || !test_axis({ 0, 1 })) {
		return false;
	}
	// Sweep hulls retain all original vertices without introducing partition edges.
	for (const SweptShape *shape : { &a, &b }) {
		for (int i = 0; i < shape->count; ++i) {
			if (!test_axis(b2LeftPerp(b2Sub(shape->points[(i + 1) % shape->count], shape->points[i])))) {
				return false;
			}
		}
	}
	if (a.radius + b.radius > 0) {
		for (int i = 0; i < a.count; ++i) {
			for (int j = 0; j < b.count; ++j) {
				if (!test_axis(b2Sub(b.points[j], a.points[i]))) {
					return false;
				}
			}
		}
	}
	r_contacts.normal = normal;
	b2Vec2 a0, a1, b0, b1;
	a.support_edge(normal, a0, a1);
	b.support_edge(b2Neg(normal), b0, b1);
	const b2Vec2 tangent = b2LeftPerp(normal);
	const float a_min = std::min(b2Dot(a0, tangent), b2Dot(a1, tangent));
	const float a_max = std::max(b2Dot(a0, tangent), b2Dot(a1, tangent));
	const float b_min = std::min(b2Dot(b0, tangent), b2Dot(b1, tangent));
	const float b_max = std::max(b2Dot(b0, tangent), b2Dot(b1, tangent));
	float low = std::max(a_min, b_min), high = std::min(a_max, b_max);
	if (low > high) {
		low = high = (low + high) * 0.5f;
	}
	auto at = [&](b2Vec2 p0, b2Vec2 p1, float value) {
		float t0 = b2Dot(p0, tangent), t1 = b2Dot(p1, tangent);
		float fraction = std::abs(t1 - t0) > 1e-8f ? std::clamp((value - t0) / (t1 - t0), 0.0f, 1.0f) : 0.0f;
		return b2Lerp(p0, p1, fraction);
	};
	r_contacts.points[0] = at(a0, a1, low);
	r_contacts.points[1] = at(b0, b1, low);
	r_contacts.count = 1;
	if (high - low > 1e-6f) {
		r_contacts.points[2] = at(a0, a1, high);
		r_contacts.points[3] = at(b0, b1, high);
		r_contacts.count = 2;
	}
	return true;
}
// Solver manifolds clip the incident edge against the reference face. Exact
// support witnesses alone collapse a slightly tilted resting face to one point.
inline bool solver_contacts(ProxyView p_a, ProxyView p_b, float p_distance, Contacts &r_contacts) {
	ProxyView inflated = p_a;
	inflated.radius += p_distance;
	if (!collide(inflated, b2Vec2_zero, p_b, b2Vec2_zero, r_contacts)) {
		return false;
	}
	const SweptShape a(p_a, b2Vec2_zero), b(p_b, b2Vec2_zero);
	const b2Vec2 normal = r_contacts.normal;
	struct Face { int index = -1; float alignment = -2; };
	auto face = [](const SweptShape &shape, b2Vec2 direction) {
		Face result;
		if (shape.count < 2) return result;
		for (int i = 0; i < shape.count; ++i) {
			b2Vec2 outward = b2Normalize(b2RightPerp(b2Sub(shape.points[(i + 1) % shape.count], shape.points[i])));
			float alignment = b2Dot(outward, direction);
			if (alignment > result.alignment) result = { i, alignment };
		}
		return result;
	};
	Face fa = face(a, normal), fb = face(b, b2Neg(normal));
	bool flip = fb.alignment > fa.alignment;
	const SweptShape &reference = flip ? b : a, &incident = flip ? a : b;
	Face fr = flip ? fb : fa, fi = flip ? fa : fb;
	if (fr.alignment < 0.9999f) {
		for (int i = 0; i < r_contacts.count; ++i) {
			r_contacts.points[2 * i] = b2MulAdd(r_contacts.points[2 * i], -p_distance, normal);
		}
		return true;
	}
	b2Vec2 n = flip ? b2Neg(normal) : normal;
	b2Vec2 r0 = reference.points[fr.index], r1 = reference.points[(fr.index + 1) % reference.count];
	b2Vec2 tangent = b2Normalize(b2Sub(r1, r0));
	b2Vec2 i0 = incident.points[fi.index < 0 ? 0 : fi.index];
	b2Vec2 i1 = incident.points[fi.index < 0 ? 0 : (fi.index + 1) % incident.count];
	float t0 = b2Dot(b2Sub(i0, r0), tangent), t1 = b2Dot(b2Sub(i1, r0), tangent);
	if (t1 < t0) { std::swap(t0, t1); std::swap(i0, i1); }
	float low = std::max(0.0f, t0), high = std::min(b2Distance(r0, r1), t1);
	if (low > high) {
		for (int i = 0; i < r_contacts.count; ++i) r_contacts.points[2 * i] = b2MulAdd(r_contacts.points[2 * i], -p_distance, normal);
		return true;
	}
	r_contacts.count = 0;
	for (float t : { low, high }) {
		b2Vec2 point = b2Lerp(i0, i1, t1 - t0 > 1e-8f ? (t - t0) / (t1 - t0) : 0);
		float separation = b2Dot(b2Sub(point, r0), n);
		if (separation - reference.radius - incident.radius > p_distance) continue;
		b2Vec2 pr = b2MulAdd(point, reference.radius - separation, n);
		b2Vec2 pi = b2MulAdd(point, -incident.radius, n);
		int index = r_contacts.count++;
		r_contacts.points[2 * index] = flip ? pi : pr;
		r_contacts.points[2 * index + 1] = flip ? pr : pi;
		if (high - low < 1e-6f) break;
	}
	return r_contacts.count > 0;
}
} // namespace box2d_shape_pair
