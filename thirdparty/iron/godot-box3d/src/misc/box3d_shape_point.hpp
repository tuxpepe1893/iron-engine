#pragma once

#include <box3d/box3d.h>
#include <box3d/collision.h>
#include <box3d/constants.h>

// A point inside a rounded volume is its own nearest point. Box3D's distance witness
// stays on the perimeter of a sphere or capsule even when the shapes overlap.
inline bool box3d_shape_point(b3ShapeId p_shape, b3Vec3 p_target, b3Vec3 &r_closest, bool &r_inside) {
	const auto transform = b3ToRelativeTransform(b3Body_GetTransform(b3Shape_GetBody(p_shape)), b3Pos_zero);
	const b3ShapeProxy point{ &p_target, 1, 0 };
	r_inside = false;
	switch (b3Shape_GetType(p_shape)) {
		case b3_sphereShape: {
			const auto sphere = b3Shape_GetSphere(p_shape);
			r_inside = b3OverlapSphere(&sphere, transform, &point);
		} break;
		case b3_capsuleShape: {
			const auto capsule = b3Shape_GetCapsule(p_shape);
			r_inside = b3OverlapCapsule(&capsule, transform, &point);
		} break;
		case b3_hullShape:
		case b3_halfSpaceShape:
			break;
		case b3_meshShape: {
			// Mesh and height-map instances use baked meshes. They have no solid interior
			// and cannot be passed to the native convex closest-point routine.
			const b3Mesh mesh = b3Shape_GetMesh(p_shape);
			if (!mesh.data || mesh.data->triangleCount == 0) {
				return false;
			}
			struct Context {
				b3Vec3 target;
				b3Vec3 closest;
				float distance;
			};
			const auto target = b3InvTransformPoint(transform, p_target);
			const auto first = b3Mul(mesh.scale, b3GetMeshVertices(mesh.data)[b3GetMeshTriangles(mesh.data)[0].index1]);
			Context ctx{ target, first, b3Distance(target, first) };
			if (!b3IsValidFloat(ctx.distance)) {
				return false;
			}
			auto visit = [](b3Vec3 a, b3Vec3 b, b3Vec3 c, int, void *p_context) {
				auto &query = *static_cast<Context *>(p_context);
				const b3Vec3 vertices[]{ a, b, c };
				b3DistanceInput input{};
				input.proxyA = { vertices, 3, 0 };
				input.proxyB = { &query.target, 1, 0 };
				input.transform = b3Transform_identity;
				b3SimplexCache cache{};
				const auto result = b3ShapeDistance(&input, &cache, nullptr, 0);
				if (result.distance < query.distance) {
					query.closest = result.pointA;
					query.distance = result.distance;
				}
				return query.distance > 0;
			};
			// Once the nearest candidate lies within the search radius no unseen
			// triangle can improve it. The first vertex supplies a finite upper bound.
			float radius = b3MaxFloat(B3_LINEAR_SLOP, b3Distance(p_target, b3ClosestPointToAABB(p_target, b3Shape_GetAABB(p_shape))));
			for (;;) {
				b3QueryMesh(&mesh, b3MakeAABB(&target, 1, radius), visit, &ctx);
				if (ctx.distance <= radius) {
					break;
				}
				radius = b3MinFloat(2 * radius, ctx.distance);
			}
			r_closest = b3TransformPoint(transform, ctx.closest);
			return b3IsValidVec3(r_closest);
		}
		default:
			return false;
	}
	r_closest = r_inside ? p_target : b3Shape_GetClosestPoint(p_shape, p_target);
	if (b3Distance(r_closest, p_target) < B3_OVERLAP_SLOP) {
		r_inside = true;
		r_closest = p_target;
	}
	return b3IsValidVec3(r_closest);
}
