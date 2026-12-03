#include "box3d_shape_contacts.hpp"

#include "../../../box3d/src/half_space.h"
#include "../shapes/box3d_world_boundary_shape_impl_3d.hpp"

#include "../shapes/box3d_concave_polygon_shape_impl_3d.hpp"
#include "../shapes/box3d_heightmap_shape_impl_3d.hpp"
#include "box3d_shape_proxy.hpp"
#include "type_conversions.hpp"

#include <box3d/collision.h>

namespace {
struct Geometry {
	b3Sphere sphere{};
	b3Capsule capsule{};
	b3HullData *hull = nullptr;
	int type;
	explicit Geometry(const b3ShapeProxy &p_proxy) : type(p_proxy.count) {
		if (type == 1) {
			sphere = { p_proxy.points[0], p_proxy.radius };
		} else if (type == 2) {
			capsule = { p_proxy.points[0], p_proxy.points[1], p_proxy.radius };
		} else if (type >= 4) {
			hull = b3CreateHull(p_proxy.points, type, MIN(type, 255));
		}
	}
	~Geometry() {
		if (hull) {
			b3DestroyHull(hull);
		}
	}
	bool valid() const { return type == 1 || type == 2 || hull != nullptr; }
};

void append(const b3LocalManifold &p_manifold, bool p_swapped, LocalVector<Box3DShapeContact> &r_contacts, int p_capacity) {
	const Vector3 normal = b3_to_godot(p_manifold.normal) * (p_swapped ? 1 : -1);
	for (int i = 0; i < p_manifold.pointCount && int(r_contacts.size()) < p_capacity; i++) {
		const auto &point = p_manifold.points[i];
		if (point.separation > 0) {
			continue;
		}
		const Vector3 middle = b3_to_godot(point.point);
		r_contacts.push_back({ middle + normal * point.separation * 0.5,
				middle - normal * point.separation * 0.5, normal, -point.separation });
	}
}
} //namespace

void box3d_shape_contacts(const b3ShapeProxy &p_query, const Box3DShapeImpl3D *p_other,
		const Transform3D &p_transform, LocalVector<Box3DShapeContact> &r_contacts, int p_capacity) {
	if (!p_other || int(r_contacts.size()) >= p_capacity) {
		return;
	}
	if (p_other->get_type() == PhysicsServer3D::SHAPE_WORLD_BOUNDARY) {
		Plane plane;
		if (!static_cast<const Box3DWorldBoundaryShapeImpl3D *>(p_other)->get_transformed_plane(p_transform, plane)) {
			return;
		}
		b3LocalManifoldPoint points[4]{};
		b3LocalManifold manifold{};
		manifold.points = points;
		b3HalfSpace_Manifold(&manifold, 4, { godot_to_b3(plane.normal), float(plane.d) }, b3Transform_identity, p_query, 0.0f);
		append(manifold, true, r_contacts, p_capacity);
		return;
	}
	Geometry query(p_query);
	if (!query.valid()) {
		return;
	}
	b3LocalManifoldPoint points[32]{};
	b3LocalManifold manifold{};
	manifold.points = points;
	b3SimplexCache simplex{};
	b3SATCache sat{};
	if (p_other->get_type() == PhysicsServer3D::SHAPE_CONCAVE_POLYGON ||
			p_other->get_type() == PhysicsServer3D::SHAPE_HEIGHTMAP) {
		// Transform the complete world query AABB, including its spherical margin,
		// into mesh space. This remains conservative under rotation/nonuniform scale.
		AABB bounds(b3_to_godot(p_query.points[0]), Vector3());
		for (int i = 1; i < p_query.count; i++) {
			bounds.expand_to(b3_to_godot(p_query.points[i]));
		}
		bounds = p_transform.affine_inverse().xform(bounds.grow(p_query.radius + CMP_EPSILON));
		struct Context {
			Geometry &query;
			const Transform3D &transform;
			Vector3 offset;
			LocalVector<Box3DShapeContact> &contacts;
			int capacity;
		} context{ query, p_transform, Vector3(), r_contacts, p_capacity };
		auto visit = [](b3Vec3 a, b3Vec3 b, b3Vec3 c, int, void *data) -> bool {
			auto &ctx = *static_cast<Context *>(data);
			b3Vec3 triangle[3] = {
				godot_to_b3(ctx.transform.xform(b3_to_godot(a) + ctx.offset)),
				godot_to_b3(ctx.transform.xform(b3_to_godot(b) + ctx.offset)),
				godot_to_b3(ctx.transform.xform(b3_to_godot(c) + ctx.offset))
			};
			b3LocalManifoldPoint points[32]{};
			b3LocalManifold manifold{};
			manifold.points = points;
			b3SimplexCache simplex{};
			b3SATCache sat{};
			if (ctx.query.type == 1) {
				b3CollideTriangleAndSphere(&manifold, 32, triangle, &ctx.query.sphere);
			} else if (ctx.query.type == 2) {
				b3CollideTriangleAndCapsule(&manifold, 32, triangle, &ctx.query.capsule, &simplex);
			} else {
				b3CollideTriangleAndHull(&manifold, 32, triangle[0], triangle[1], triangle[2], 0, ctx.query.hull, &sat, false);
			}
			append(manifold, true, ctx.contacts, ctx.capacity);
			return int(ctx.contacts.size()) < ctx.capacity;
		};
		if (p_other->get_type() == PhysicsServer3D::SHAPE_CONCAVE_POLYGON) {
			const auto *data = static_cast<const Box3DConcavePolygonShapeImpl3D *>(p_other)->get_mesh();
			if (data) {
				const b3Mesh mesh{ data, { 1, 1, 1 } };
				b3QueryMesh(&mesh, godot_to_b3(bounds), visit, &context);
			}
		} else {
			const auto *heightmap = static_cast<const Box3DHeightMapShapeImpl3D *>(p_other);
			context.offset = Vector3(-(heightmap->get_width() - 1) * 0.5, 0, -(heightmap->get_depth() - 1) * 0.5);
			bounds.position -= context.offset;
			if (heightmap->get_height_field()) {
				b3QueryHeightField(heightmap->get_height_field(), godot_to_b3(bounds), visit, &context);
			}
		}
		return;
	}
	Box3DShapeProxy3D proxy(p_other, p_transform);
	if (!proxy.is_supported()) {
		return;
	}
	Geometry other(proxy.get_proxy());
	if (!other.valid()) {
		return;
	}
	bool swapped = false;
	if (query.type == 1 && other.type == 1) {
		b3CollideSpheres(&manifold, 32, &query.sphere, &other.sphere, b3Transform_identity);
	} else if (query.type == 2 && other.type == 1) {
		b3CollideCapsuleAndSphere(&manifold, 32, &query.capsule, &other.sphere, b3Transform_identity);
	} else if (query.type == 1 && other.type == 2) {
		swapped = true;
		b3CollideCapsuleAndSphere(&manifold, 32, &other.capsule, &query.sphere, b3Transform_identity);
	} else if (query.type == 2 && other.type == 2) {
		b3CollideCapsules(&manifold, 32, &query.capsule, &other.capsule, b3Transform_identity);
	} else if (query.hull && other.type == 1) {
		b3CollideHullAndSphere(&manifold, 32, query.hull, &other.sphere, b3Transform_identity, &simplex);
	} else if (other.hull && query.type == 1) {
		swapped = true;
		b3CollideHullAndSphere(&manifold, 32, other.hull, &query.sphere, b3Transform_identity, &simplex);
	} else if (query.hull && other.type == 2) {
		b3CollideHullAndCapsule(&manifold, 32, query.hull, &other.capsule, b3Transform_identity, &simplex);
	} else if (other.hull && query.type == 2) {
		swapped = true;
		b3CollideHullAndCapsule(&manifold, 32, other.hull, &query.capsule, b3Transform_identity, &simplex);
	} else if (query.hull && other.hull) {
		b3CollideHulls(&manifold, 32, query.hull, other.hull, b3Transform_identity, &sat);
	}
	append(manifold, swapped, r_contacts, p_capacity);
}

void box3d_world_boundary_contacts(const Box3DShapeImpl3D *p_boundary, const Transform3D &p_boundary_transform,
		const Box3DShapeImpl3D *p_other, const Transform3D &p_other_transform,
		LocalVector<Box3DShapeContact> &r_contacts, int p_capacity) {
	if (!p_other || p_other->get_type() == PhysicsServer3D::SHAPE_SEPARATION_RAY) {
		return;
	}
	Box3DShapeProxy3D finite(p_other, p_other_transform);
	if (!finite.is_supported()) {
		return;
	}
	const int start = r_contacts.size();
	box3d_shape_contacts(finite.get_proxy(), p_boundary, p_boundary_transform, r_contacts, p_capacity);
	for (int i = start; i < int(r_contacts.size()); ++i) {
		auto &contact = r_contacts[i];
		SWAP(contact.point_query, contact.point_collider);
		contact.normal = -contact.normal;
	}
}
