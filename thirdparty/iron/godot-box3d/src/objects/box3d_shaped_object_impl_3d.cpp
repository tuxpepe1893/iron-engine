#include "box3d_shaped_object_impl_3d.hpp"

#include "../misc/box3d_shape_proxy.hpp"
#include "../misc/type_conversions.hpp"
#include "../shapes/box3d_box_shape_impl_3d.hpp"
#include "../shapes/box3d_capsule_shape_impl_3d.hpp"
#include "../shapes/box3d_concave_polygon_shape_impl_3d.hpp"
#include "../shapes/box3d_convex_polygon_shape_impl_3d.hpp"
#include "../shapes/box3d_cylinder_shape_impl_3d.hpp"
#include "../shapes/box3d_heightmap_shape_impl_3d.hpp"
#include "../shapes/box3d_shape_impl_3d.hpp"
#include "../shapes/box3d_sphere_shape_impl_3d.hpp"
#include "../shapes/box3d_world_boundary_shape_impl_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include "../../../box3d/src/half_space.h"

#include <box3d/box3d.h>
#include <box3d/collision.h>

namespace {

b3SurfaceMaterial inherited_surface(float p_friction, float p_restitution) {
	b3SurfaceMaterial surface = b3DefaultSurfaceMaterial();
	// Godot encodes rough and absorbent flags as signs. Box3D accepts nonnegative coefficients.
	surface.friction = Math::abs(p_friction);
	surface.restitution = Math::abs(p_restitution);
	return surface;
}

void update_surface(const Box3DShapeInstance3D &p_instance, const b3SurfaceMaterial &p_material, int p_slot = 0) {
	const b3ShapeId p_id = p_instance.get_shape_id();
	if (p_slot == 0) {
		b3Shape_SetSurfaceMaterial(p_id, p_material);
		for (int i = 1; i < p_instance.slot_count(); ++i) {
			if (!p_instance.slot_override(i)) { b3Shape_SetMeshMaterial(p_id, p_material, i); }
		}
	} else {
		b3Shape_SetMeshMaterial(p_id, p_material, p_slot);
	}
	// A static belt has no awake island. Wake its resting contacts when it starts or changes direction.
	b3Body_SetAwake(b3Shape_GetBody(p_id), true);
	LocalVector<b3ContactData> contacts;
	contacts.resize(b3Shape_GetContactCapacity(p_id));
	const int count = b3Shape_GetContactData(p_id, contacts.ptr(), contacts.size());
	for (int i = 0; i < count; ++i) {
		const auto &pair = contacts[i];
		const b3ShapeId other = B3_ID_EQUALS(pair.shapeIdA, p_id) ? pair.shapeIdB : pair.shapeIdA;
		b3Body_SetAwake(b3Shape_GetBody(other), true);
	}
}

int64_t material_face_count(const Box3DShapeImpl3D *p_shape) {
	if (p_shape->get_type() == PhysicsServer3D::SHAPE_CONCAVE_POLYGON) {
		return static_cast<const Box3DConcavePolygonShapeImpl3D *>(p_shape)->get_faces().size() / 3;
	}
	if (p_shape->get_type() == PhysicsServer3D::SHAPE_HEIGHTMAP) {
		return static_cast<const Box3DHeightMapShapeImpl3D *>(p_shape)->material_face_count();
	}
	return 0;
}

// Builds and attaches a live b3ShapeId for the given shape instance, dispatching by
// concrete Box3DShapeImpl3D subtype. p_is_sensor marks every shape on an area body as a
// sensor (per the plan's area-bridging design). Returns b3_nullShapeId if the shape has no
// buildable geometry yet (e.g. a convex hull with fewer than 4 points).
b3ShapeId create_box3d_shape(
		b3BodyId p_body_id,
		Box3DShapeInstance3D& p_instance,
		uint64_t p_layer,
		uint64_t p_mask,
		bool p_is_sensor,
		void* p_user_data,
		float p_friction,
		float p_restitution) {
	Box3DShapeImpl3D* shape = p_instance.get_shape();
	if (shape == nullptr || p_instance.is_disabled()) {
		return b3_nullShapeId;
	}

	// p_user_data is the owning Box3DShapedObjectImpl3D (see _create_shape_instance).
	// It supplies the collision group and the stretch compensation for nonuniform
	// object scale, which the layer/mask parameters cannot carry.
	const auto* self = static_cast<const Box3DShapedObjectImpl3D*>(p_user_data);

	const PhysicsServer3D::ShapeType type = shape->get_type();
	const bool is_concave = (type == PhysicsServer3D::SHAPE_CONCAVE_POLYGON || type == PhysicsServer3D::SHAPE_HEIGHTMAP);

	b3ShapeDef def = b3DefaultShapeDef();
	def.userData = p_user_data;
	const auto *filter = p_instance.get_filter_override();
	def.filter = filter ? *filter : godot_to_b3_filter(p_layer, p_mask, self != nullptr ? self->get_collision_group() : 0);
	def.customSolverBias = (float)shape->get_custom_solver_bias();
	def.isSensor = p_is_sensor;
	def.enableCustomFiltering = p_is_sensor;
	// A concave shape may be a sensor, but never a sensor visitor (Box3D can't proxy it).
	const auto events = p_instance.get_events(self && self->get_hit_events_enabled());
	def.enableSensorEvents = p_is_sensor || (!is_concave && events.sensors);
	def.enableContactEvents = !p_is_sensor && events.contacts;
	def.enableHitEvents = !p_is_sensor && events.hits;
	def.density = p_instance.get_density();
	const auto* surface = p_instance.get_surface_override();
	def.baseMaterial = surface ? *surface : inherited_surface(p_friction, p_restitution);

	// Native slot zero is also the shape's base material. Box3D copies the palette.
	LocalVector<b3SurfaceMaterial> materials;
	const auto &slots = p_instance.get_slots();
	if (!slots.is_empty()) {
		materials.resize(p_instance.slot_count());
		for (int i = 0; i < p_instance.slot_count(); ++i) {
			const auto *value = p_instance.slot_override(i);
			materials[i] = value ? *value : def.baseMaterial;
		}
		def.materials = materials.ptr();
		def.materialCount = materials.size();
	}

	const Transform3D local = self != nullptr ? Transform3D(self->get_shape_basis(), Vector3()) * p_instance.get_transform()
												 : p_instance.get_transform();
	const Vector3 scale = local.basis.get_scale().abs();

	switch (type) {
		case PhysicsServer3D::SHAPE_SEPARATION_RAY:
			// Separation rays only participate in motion queries. Giving a zero-width
			// segment a live fixture would make it affect mass and regular contacts.
			return b3_nullShapeId;

		case PhysicsServer3D::SHAPE_SPHERE: {
			auto* sphere_shape = static_cast<Box3DSphereShapeImpl3D*>(shape);
			b3Sphere sphere;
			sphere.center = godot_to_b3(local.origin);
			sphere.radius = (float)(sphere_shape->get_radius() * MAX(scale.x, MAX(scale.y, scale.z)));
			return b3CreateSphereShape(p_body_id, &def, &sphere);
		}

		case PhysicsServer3D::SHAPE_CAPSULE: {
			auto* capsule_shape = static_cast<Box3DCapsuleShapeImpl3D*>(shape);
			const float radius = (float)capsule_shape->get_radius();
			const float height = (float)capsule_shape->get_height();
			const float half_seg = MAX(0.0f, height * 0.5f - radius);
			const Vector3 local_c1 = local.xform(Vector3(0, half_seg, 0));
			const Vector3 local_c2 = local.xform(Vector3(0, -half_seg, 0));
			b3Capsule capsule;
			capsule.center1 = godot_to_b3(local_c1);
			capsule.center2 = godot_to_b3(local_c2);
			capsule.radius = radius * (float)MAX(scale.x, MAX(scale.y, scale.z));
			return b3CreateCapsuleShape(p_body_id, &def, &capsule);
		}

		case PhysicsServer3D::SHAPE_BOX:
		case PhysicsServer3D::SHAPE_CYLINDER:
		case PhysicsServer3D::SHAPE_CONVEX_POLYGON: {
			// Bake the full affine transform into vertices. Quaternion-only conversion
			// silently drops nonuniform scale, reflections and shear.
			Box3DShapeProxy3D proxy(shape, local);
			if (!proxy.is_supported()) {
				return b3_nullShapeId;
			}
			const auto &points = proxy.get_proxy();
			b3HullData *hull = b3CreateHull(points.points, points.count, MIN(points.count, 255));
			ERR_FAIL_NULL_V(hull, b3_nullShapeId);
			b3ShapeId result = b3CreateHullShape(p_body_id, &def, hull);
			b3DestroyHull(hull);
			return result;
		}

		case PhysicsServer3D::SHAPE_CONCAVE_POLYGON: {
			auto* mesh_shape = static_cast<Box3DConcavePolygonShapeImpl3D*>(shape);
			def.invokeContactCreation = true;

			// b3CreateMeshShape takes no transform, so an offset or rotated instance needs
			// its own mesh with the local transform baked into the vertices.
			if (slots.is_empty() && local.origin == Vector3() && local.basis.is_equal_approx(Basis())) {
				const b3MeshData* mesh = mesh_shape->get_mesh();
				if (mesh == nullptr) {
					return b3_nullShapeId;
				}
				return b3CreateMeshShape(p_body_id, &def, mesh, b3Vec3{1.0f, 1.0f, 1.0f});
			}

			b3MeshData* baked = Box3DConcavePolygonShapeImpl3D::build_mesh(mesh_shape->get_faces(), local, mesh_shape->has_backfaces(), slots.is_empty() ? nullptr : slots.ptr());
			if (baked == nullptr) {
				return b3_nullShapeId;
			}
			p_instance.set_owned_mesh(baked);
			return b3CreateMeshShape(p_body_id, &def, baked, b3Vec3{1.0f, 1.0f, 1.0f});
		}

		case PhysicsServer3D::SHAPE_HEIGHTMAP: {
			auto* height_shape = static_cast<Box3DHeightMapShapeImpl3D*>(shape);
			// Mesh baking preserves Godot's centered grid, holes, triangulation and
			// arbitrary instance transforms. Native height fields have no local pose.
			if (slots.is_empty() && local.origin == Vector3() && local.basis.is_equal_approx(Basis())) {
				const auto *shared = height_shape->get_mesh();
				if (!shared) { return b3_nullShapeId; }
				def.invokeContactCreation = true;
				return b3CreateMeshShape(p_body_id, &def, shared, b3Vec3{ 1, 1, 1 });
			}
			b3MeshData *mesh = height_shape->build_mesh(local, slots.is_empty() ? nullptr : slots.ptr());
			if (mesh == nullptr) {
				return b3_nullShapeId;
			}
			p_instance.set_owned_mesh(mesh);
			def.invokeContactCreation = true;
			return b3CreateMeshShape(p_body_id, &def, mesh, b3Vec3{ 1.0f, 1.0f, 1.0f });
		}

		case PhysicsServer3D::SHAPE_WORLD_BOUNDARY: {
			auto *boundary_shape = static_cast<Box3DWorldBoundaryShapeImpl3D *>(shape);
			Plane plane;
			if (!boundary_shape->get_transformed_plane(local, plane)) {
				return b3_nullShapeId;
			}
			// Half-space creation has no native replay opcode. Finish before
			// this shape (and any later operations on its ID) enters the world.
			if (self && self->get_space()) { self->get_space()->stop_recording(); }
			return b3CreateHalfSpaceShape(p_body_id, &def, { godot_to_b3(plane.normal), float(plane.d) });
		}

		default: {
			ERR_FAIL_V_MSG(b3_nullShapeId, "Box3D: unsupported shape type used on a body.");
		}
	}
}

} // namespace

Box3DShapedObjectImpl3D::~Box3DShapedObjectImpl3D() {
	for (auto& instance : shapes) {
		_destroy_shape_instance(instance);
		if (Box3DShapeImpl3D* shape = instance.get_shape()) {
			shape->remove_owner(this);
		}
	}
	_destroy_body_id();
}

Transform3D Box3DShapedObjectImpl3D::get_transform() const {
	if (has_body_id()) {
		Transform3D transform = b3_to_godot(b3Body_GetTransform(body_id));
		transform.basis = transform.basis * shape_basis;
		return transform;
	}
	return cached_transform;
}

void Box3DShapedObjectImpl3D::set_transform(const Transform3D& p_transform) {
	const Basis rotation(p_transform.basis.get_rotation_quaternion());
	const Basis stretch = rotation.transposed() * p_transform.basis;
	const bool shapes_changed = !shape_basis.is_equal_approx(stretch);
	shape_basis = stretch;
	cached_transform = p_transform;
	if (has_body_id()) {
		const b3Transform t = godot_to_b3_transform(p_transform);
		b3Body_SetTransform(body_id, t.p, t.q);
		if (shapes_changed) {
			for (auto &instance : shapes) {
				_destroy_shape_instance(instance);
			}
			rebuild_shapes();
		}
	}
}

void Box3DShapedObjectImpl3D::set_collision_filter(uint64_t p_layer, uint64_t p_mask, int32_t p_group) {
	collision_layer = p_layer;
	collision_mask = p_mask;
	collision_group = p_group;
	for (const auto &instance : shapes) {
		if (instance.has_shape_id() && !instance.get_filter_override()) {
			b3Shape_SetFilter(instance.get_shape_id(), godot_to_b3_filter(collision_layer, collision_mask, collision_group), true);
		}
	}
}

b3Filter Box3DShapedObjectImpl3D::get_shape_filter(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, int32_t(shapes.size()), b3DefaultFilter());
	const auto *filter = shapes[p_index].get_filter_override();
	return filter ? *filter : godot_to_b3_filter(collision_layer, collision_mask, collision_group);
}

void Box3DShapedObjectImpl3D::set_shape_filter(int32_t p_index, const b3Filter *p_filter) {
	ERR_FAIL_INDEX(p_index, int32_t(shapes.size()));
	auto &instance = shapes[p_index];
	instance.set_filter_override(p_filter);
	if (instance.has_shape_id()) {
		b3Shape_SetFilter(instance.get_shape_id(), get_shape_filter(p_index), true);
	}
}

void Box3DShapedObjectImpl3D::set_collision_layer(uint64_t p_layer) {
	set_collision_filter(p_layer, collision_mask, collision_group);
}

void Box3DShapedObjectImpl3D::set_collision_mask(uint64_t p_mask) {
	set_collision_filter(collision_layer, p_mask, collision_group);
}

void Box3DShapedObjectImpl3D::add_shape(Box3DShapeImpl3D* p_shape, const Transform3D& p_transform, bool p_disabled) {
	ERR_FAIL_COND(next_shape_generation == 0); // Refuse exhaustion instead of reusing an identity.
	p_shape->add_owner(this);
	Box3DShapeInstance3D instance(p_shape, p_transform);
	instance.set_generation(next_shape_generation++);
	instance.set_disabled(p_disabled);
	instance.set_index((uint32_t)shapes.size());
	shapes.push_back(instance);

	if (has_body_id()) {
		_create_shape_instance(shapes[shapes.size() - 1]);
		_shapes_changed();
	}
}

void Box3DShapedObjectImpl3D::remove_shape(const Box3DShapeImpl3D* p_shape) {
	for (int32_t i = (int32_t)shapes.size() - 1; i >= 0; i--) {
		if (shapes[i].get_shape() == p_shape) {
			remove_shape(i);
		}
	}
}

void Box3DShapedObjectImpl3D::remove_shape(int32_t p_index) {
	ERR_FAIL_INDEX(p_index, (int32_t)shapes.size());
	Box3DShapeInstance3D& instance = shapes[p_index];
	_destroy_shape_instance(instance);
	if (Box3DShapeImpl3D* shape = instance.get_shape()) {
		shape->remove_owner(this);
	}
	shapes.remove_at(p_index);
	for (uint32_t i = p_index; i < shapes.size(); i++) {
		shapes[i].set_index(i);
	}
	_shapes_changed();
}

void Box3DShapedObjectImpl3D::set_shape(int32_t p_index, Box3DShapeImpl3D* p_shape) {
	ERR_FAIL_INDEX(p_index, (int32_t)shapes.size());
	Box3DShapeInstance3D& instance = shapes[p_index];
	Box3DShapeImpl3D* old_shape = instance.get_shape();
	if (old_shape == p_shape) {
		return;
	}
	_destroy_shape_instance(instance);
	if (old_shape != nullptr) {
		old_shape->remove_owner(this);
	}
	p_shape->add_owner(this);
	instance.set_slots({});
	instance.set_shape(p_shape);
	if (has_body_id()) {
		_create_shape_instance(instance);
	}
	_shapes_changed();
}

void Box3DShapedObjectImpl3D::clear_shapes() {
	for (int32_t i = (int32_t)shapes.size() - 1; i >= 0; i--) {
		Box3DShapeInstance3D& instance = shapes[i];
		_destroy_shape_instance(instance);
		if (Box3DShapeImpl3D* shape = instance.get_shape()) {
			shape->remove_owner(this);
		}
	}
	shapes.clear();
	_shapes_changed();
}

void Box3DShapedObjectImpl3D::shape_data_will_change(const Box3DShapeImpl3D* p_shape) {
	for (auto& instance : shapes) {
		if (instance.get_shape() == p_shape) {
			_destroy_shape_instance(instance);
		}
	}
}

void Box3DShapedObjectImpl3D::shape_data_changed(const Box3DShapeImpl3D* p_shape) {
	bool changed = false;
	for (auto& instance : shapes) {
		if (instance.get_shape() != p_shape) {
			continue;
		}
		if (!instance.get_slots().is_empty() && instance.get_slots().size() != material_face_count(p_shape)) {
			instance.set_slots({});
		}
		if (has_body_id() && !instance.is_disabled()) {
			_create_shape_instance(instance);
		}
		changed = true;
	}
	if (changed) {
		_shapes_changed();
	}
}

Box3DShapeImpl3D* Box3DShapedObjectImpl3D::get_shape(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), nullptr);
	return shapes[p_index].get_shape();
}

Transform3D Box3DShapedObjectImpl3D::get_shape_transform(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), Transform3D());
	return shapes[p_index].get_transform();
}

b3ShapeId Box3DShapedObjectImpl3D::get_shape_id(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), b3_nullShapeId);
	return shapes[p_index].get_shape_id();
}

float Box3DShapedObjectImpl3D::get_shape_density(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), 0.0f);
	const auto &instance = shapes[p_index];
	return instance.has_shape_id() ? b3Shape_GetDensity(instance.get_shape_id()) : instance.get_density();
}

void Box3DShapedObjectImpl3D::set_shape_density(int32_t p_index, float p_density) {
	ERR_FAIL_INDEX(p_index, (int32_t)shapes.size());
	auto &instance = shapes[p_index];
	if (instance.get_density() == p_density) { return; }
	instance.set_density(p_density);
	if (instance.has_shape_id()) {
		// Use one mass refresh through the adapter to preserve the explicit body
		// mass and custom center/inertia instead of adopting the raw shape sum.
		b3Shape_SetDensity(instance.get_shape_id(), p_density, false);
		_shapes_changed();
		if (b3Body_GetType(body_id) == b3_dynamicBody) { b3Body_SetAwake(body_id, true); }
	}
}

bool Box3DShapedObjectImpl3D::set_mesh_slots(int32_t p_index, const PackedByteArray &p_slots) {
	ERR_FAIL_INDEX_V(p_index, int32_t(shapes.size()), false);
	auto &instance = shapes[p_index];
	if (!p_slots.is_empty() && p_slots.size() != material_face_count(instance.get_shape())) { return false; }
	if (instance.get_slots() == p_slots) { return true; }
	_destroy_shape_instance(instance);
	instance.set_slots(p_slots);
	if (has_body_id() && !instance.is_disabled()) { _create_shape_instance(instance); }
	_shapes_changed();
	return true;
}

b3SurfaceMaterial Box3DShapedObjectImpl3D::get_shape_surface(int32_t p_index, bool &r_overridden, int p_slot) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), b3DefaultSurfaceMaterial());
	const auto &instance = shapes[p_index];
	const auto *surface = instance.slot_override(p_slot);
	r_overridden = surface != nullptr;
	if (instance.has_shape_id()) {
		return p_slot ? b3Shape_GetMeshSurfaceMaterial(instance.get_shape_id(), p_slot) : b3Shape_GetSurfaceMaterial(instance.get_shape_id());
	}
	if (!surface) { surface = instance.get_surface_override(); }
	return surface ? *surface : inherited_surface(_get_shape_friction(), _get_shape_restitution());
}

void Box3DShapedObjectImpl3D::set_shape_surface(int32_t p_index, const b3SurfaceMaterial* p_material, int p_slot) {
	ERR_FAIL_INDEX(p_index, (int32_t)shapes.size());
	auto &instance = shapes[p_index];
	instance.set_slot_override(p_slot, p_material);
	if (instance.has_shape_id()) {
		if (!p_material) { p_material = instance.get_surface_override(); }
		update_surface(instance, p_material ? *p_material : inherited_surface(_get_shape_friction(), _get_shape_restitution()), p_slot);
	}
}

void Box3DShapedObjectImpl3D::_refresh_inherited_surfaces() {
	const auto material = inherited_surface(_get_shape_friction(), _get_shape_restitution());
	for (const auto &instance : shapes) {
		if (instance.has_shape_id() && !instance.get_surface_override()) {
			update_surface(instance, material);
		}
	}
}

int32_t Box3DShapedObjectImpl3D::find_shape_index(b3ShapeId p_shape_id) const {
	// LocalVector can relocate its elements, so resolve the stable Box3D ID rather than
	// storing shape-instance pointers as user data.
	for (uint32_t i = 0; i < shapes.size(); i++) {
		if (shapes[i].has_shape_id() && B3_ID_EQUALS(shapes[i].get_shape_id(), p_shape_id)) {
			return (int32_t)i;
		}
	}
	return -1;
}

bool Box3DShapedObjectImpl3D::has_shape_id(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), false);
	return shapes[p_index].has_shape_id();
}

void Box3DShapedObjectImpl3D::set_shape_transform(int32_t p_index, const Transform3D& p_transform) {
	ERR_FAIL_INDEX(p_index, (int32_t)shapes.size());
	Box3DShapeInstance3D& instance = shapes[p_index];
	instance.set_transform(p_transform);
	// A previously singular transform may have prevented creation of a live shape.
	if (has_body_id() && !instance.is_disabled()) {
		_destroy_shape_instance(instance);
		_create_shape_instance(instance);
		_shapes_changed();
	}
}

bool Box3DShapedObjectImpl3D::is_shape_disabled(int32_t p_index) const {
	ERR_FAIL_INDEX_V(p_index, (int32_t)shapes.size(), false);
	return shapes[p_index].is_disabled();
}

void Box3DShapedObjectImpl3D::set_shape_disabled(int32_t p_index, bool p_disabled) {
	ERR_FAIL_INDEX(p_index, (int32_t)shapes.size());
	Box3DShapeInstance3D& instance = shapes[p_index];
	if (instance.is_disabled() == p_disabled) {
		return;
	}
	instance.set_disabled(p_disabled);
	if (p_disabled) {
		_destroy_shape_instance(instance);
	} else if (has_body_id()) {
		_create_shape_instance(instance);
	}
	_shapes_changed();
}

void Box3DShapedObjectImpl3D::set_space(Box3DSpace3D* p_space) {
	if (space == p_space) {
		return;
	}

	if (space != nullptr) {
		cached_transform = get_transform();
		for (auto& instance : shapes) {
			_destroy_shape_instance(instance);
		}
		_destroy_body_id();
	}

	Box3DObjectImpl3D::set_space(p_space);

	if (space != nullptr) {
		body_id = _create_body_id(space->get_world_id());
		rebuild_shapes();
	}
}


void Box3DShapedObjectImpl3D::invalidate_shape(const Box3DShapeImpl3D* p_shape) {
	for (auto& instance : shapes) {
		if (instance.get_shape() == p_shape) {
			_destroy_shape_instance(instance);
		}
	}
}

void Box3DShapedObjectImpl3D::rebuild_shapes() {
	if (!has_body_id()) {
		return;
	}
	for (auto& instance : shapes) {
		if (!instance.is_disabled()) {
			_create_shape_instance(instance);
		}
	}
	_shapes_changed();
}

void Box3DShapedObjectImpl3D::_destroy_body_id() {
	if (has_body_id()) {
		for (auto& instance : shapes) {
			instance.set_shape_id(b3_nullShapeId);
		}
		b3DestroyBody(body_id);
		body_id = b3_nullBodyId;
	}
}

void Box3DShapedObjectImpl3D::_create_shape_instance(Box3DShapeInstance3D& p_instance) {
	if (p_instance.has_shape_id() || !has_body_id()) {
		return;
	}
	const b3ShapeId shape_id = create_box3d_shape(body_id, p_instance, collision_layer, collision_mask, _is_sensor_body(), this, _get_shape_friction(), _get_shape_restitution());
	p_instance.set_shape_id(shape_id);
}

void Box3DShapedObjectImpl3D::_destroy_shape_instance(Box3DShapeInstance3D& p_instance) {
	if (p_instance.has_shape_id()) {
		b3DestroyShape(p_instance.get_shape_id(), true);
		p_instance.set_shape_id(b3_nullShapeId);
	}
	// Box3D keeps a pointer to mesh data, so free the baked copy only after the shape.
	if (p_instance.get_owned_mesh() != nullptr) {
		b3DestroyMesh(p_instance.get_owned_mesh());
		p_instance.set_owned_mesh(nullptr);
	}
}

void Box3DShapedObjectImpl3D::set_shape_events(int32_t p_index, Box3DShapeInstance3D::EventFlags p_events) {
	ERR_FAIL_INDEX(p_index, int32_t(shapes.size()));
	auto &instance = shapes[p_index];
	instance.set_events(p_events);
	if (!instance.has_shape_id()) { return; }
	const auto effective = get_shape_events(p_index);
	const auto id = instance.get_shape_id();
	b3Shape_EnableContactEvents(id, effective.contacts);
	b3Shape_EnableHitEvents(id, effective.hits);
	// Mesh and height-field visitors use the engine overlap supplement.
	const auto type = b3Shape_GetType(id);
	if (type != b3_meshShape && type != b3_heightShape) {
		b3Shape_EnableSensorEvents(id, effective.sensors);
	}
}

void Box3DShapedObjectImpl3D::set_hit_events_enabled(bool p_enabled) {
	hit_events_enabled = p_enabled;
	for (const auto &instance : shapes) {
		if (instance.has_shape_id() && !instance.get_events(p_enabled).overridden) {
			b3Shape_EnableHitEvents(instance.get_shape_id(), p_enabled);
		}
	}
}
