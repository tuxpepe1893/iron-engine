#include "box2d_globals.h"

float BOX2D_PIXELS_PER_METER = 1;
float BOX2D_LINEAR_SLOP = 0.005f;

// TODO: revisit, consider implementing Godot-style cast function
float box2d_compute_safe_fraction(float p_unsafe_fraction, float p_total_distance, float p_amount) {
	if (p_amount <= 0.0f) {
		p_amount = 2.0f * to_godot(BOX2D_LINEAR_SLOP);
	}

	if (p_total_distance <= 0.0f) {
		return 0.0f;
	}

	if (p_unsafe_fraction >= 1.0f) {
		return 1.0f;
	}

	float distance = p_unsafe_fraction * p_total_distance;
	float adjusted_distance = Math::max(0.0f, distance - p_amount);

	return adjusted_distance / p_total_distance;
}

ShapeCollideResult box2d_collide_shapes(
		const Box2DShapePrimitive &p_shape_a,
		const b2Transform &xfa,
		const Box2DShapePrimitive &p_shape_b,
		const b2Transform &xfb,
		bool p_swapped) {
	b2ShapeType type_a = p_shape_a.type;
	b2ShapeType type_b = p_shape_b.type;

	b2Manifold manifold = { 0 };

	if (type_b == b2_halfSpaceShape && type_a != b2_halfSpaceShape) {
		return box2d_collide_shapes(p_shape_b, xfb, p_shape_a, xfa, !p_swapped);
	}
	if (type_a == b2_halfSpaceShape) {
		if (type_b == b2_halfSpaceShape) {
			return {};
		}
		const b2ShapeProxy proxy = p_shape_b.get_proxy();
		manifold = b2HalfSpace_Manifold(p_shape_a.half_space, xfa, { proxy.points, proxy.count, proxy.radius }, xfb, 4 * BOX2D_LINEAR_SLOP);
	} else {
		// Upstream collide functions take the B-in-A relative transform and
		// return frame-A local manifolds; marshal to world anchors below.
		const b2Transform xf = b2InvMulWorldTransforms(xfa, xfb);
		b2LocalManifold local = { 0 };
		switch (type_a) {
			case b2ShapeType::b2_capsuleShape: {
				b2Capsule a = p_shape_a.capsule;
				switch (type_b) {
					case b2ShapeType::b2_capsuleShape: {
						local = b2CollideCapsules(&a, &p_shape_b.capsule, xf);
						break;
					}
					case b2ShapeType::b2_circleShape: {
						local = b2CollideCapsuleAndCircle(&a, &p_shape_b.circle, xf);
						break;
					}
					case b2ShapeType::b2_polygonShape:
					case b2ShapeType::b2_segmentShape:
					case b2ShapeType::b2_chainSegmentShape: {
						return box2d_collide_shapes(p_shape_b, xfb, p_shape_a, xfa, true);
					}
					default: {
						ERR_FAIL_V({});
					}
				}
				break;
			}
			case b2ShapeType::b2_circleShape: {
				b2Circle a = p_shape_a.circle;
				switch (type_b) {
					case b2ShapeType::b2_capsuleShape:
					case b2ShapeType::b2_polygonShape:
					case b2ShapeType::b2_segmentShape:
					case b2ShapeType::b2_chainSegmentShape: {
						return box2d_collide_shapes(p_shape_b, xfb, p_shape_a, xfa, true);
					}
					case b2ShapeType::b2_circleShape: {
						local = b2CollideCircles(&a, &p_shape_b.circle, xf);
						break;
					}
					default: {
						ERR_FAIL_V({});
					}
				}
				break;
			}
			case b2ShapeType::b2_polygonShape: {
				b2Polygon a = p_shape_a.polygon;
				switch (type_b) {
					case b2ShapeType::b2_capsuleShape: {
						local = b2CollidePolygonAndCapsule(&a, &p_shape_b.capsule, xf);
						break;
					}
					case b2ShapeType::b2_circleShape: {
						local = b2CollidePolygonAndCircle(&a, &p_shape_b.circle, xf);
						break;
					}
					case b2ShapeType::b2_polygonShape: {
						local = b2CollidePolygons(&a, &p_shape_b.polygon, xf);
						break;
					}
					case b2ShapeType::b2_segmentShape:
					case b2ShapeType::b2_chainSegmentShape: {
						return box2d_collide_shapes(p_shape_b, xfb, p_shape_a, xfa, true);
					}
					default: {
						ERR_FAIL_V({});
					}
				}
				break;
			}
			case b2ShapeType::b2_segmentShape: {
				b2Segment a = p_shape_a.segment;
				switch (type_b) {
					case b2ShapeType::b2_capsuleShape: {
						local = b2CollideSegmentAndCapsule(&a, &p_shape_b.capsule, xf);
						break;
					}
					case b2ShapeType::b2_circleShape: {
						local = b2CollideSegmentAndCircle(&a, &p_shape_b.circle, xf);
						break;
					}
					case b2ShapeType::b2_polygonShape: {
						local = b2CollideSegmentAndPolygon(&a, &p_shape_b.polygon, xf);
						break;
					}
					case b2ShapeType::b2_segmentShape:
					case b2ShapeType::b2_chainSegmentShape: {
						return {};
					}
					default: {
						ERR_FAIL_V({});
					}
				}
				break;
			}
			case b2ShapeType::b2_chainSegmentShape: {
				b2ChainSegment a = p_shape_a.chain_segment;
				switch (type_b) {
					case b2ShapeType::b2_capsuleShape: {
						b2SimplexCache cache{ 0 };
						local = b2CollideChainSegmentAndCapsule(&a, &p_shape_b.capsule, xf, &cache);
						break;
					}
					case b2ShapeType::b2_circleShape: {
						local = b2CollideChainSegmentAndCircle(&a, &p_shape_b.circle, xf);
						break;
					}
					case b2ShapeType::b2_polygonShape: {
						b2SimplexCache cache{ 0 };
						local = b2CollideChainSegmentAndPolygon(&a, &p_shape_b.polygon, xf, &cache);
						break;
					}
					case b2ShapeType::b2_segmentShape:
					case b2ShapeType::b2_chainSegmentShape: {
						return {};
					}
					default: {
						ERR_FAIL_V({});
					}
				}
				break;
			}
			default: {
				ERR_FAIL_V({});
			}
		}

		manifold.normal = b2RotateVector(xfa.q, local.normal);
		manifold.pointCount = local.pointCount;
		for (int i = 0; i < local.pointCount; i++) {
			manifold.points[i].anchorA = b2RotateVector(xfa.q, local.points[i].point);
			manifold.points[i].anchorB = b2Vec2_zero;
			manifold.points[i].separation = local.points[i].separation;
			manifold.points[i].id = local.points[i].id;
		}
	}

	ShapeCollideResult result;

	result.point_count = manifold.pointCount;

	if (result.point_count == 0) {
		return result;
	}

	result.normal = -to_godot_normalized(manifold.normal);

	if (p_swapped) {
		result.normal *= -1.0f;
	}

	for (int i = 0; i < manifold.pointCount; i++) {
		result.points[i].depth = -to_godot(manifold.points[i].separation);
		result.points[i].point = to_godot(b2Add(xfa.p, manifold.points[i].anchorA)) + (0.5f * result.points[i].depth * result.normal);
	}

	return result;
}