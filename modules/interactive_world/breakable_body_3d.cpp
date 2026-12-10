/**************************************************************************/
/*  breakable_body_3d.cpp                                                 */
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

#include "breakable_body_3d.h"

#include "core/object/class_db.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/3d/physics/collision_shape_3d.h"
#include "scene/resources/3d/box_shape_3d.h"
#include "scene/resources/3d/convex_polygon_shape_3d.h"
#include "scene/resources/3d/primitive_meshes.h"
#include "scene/resources/surface_tool.h"

void BreakableBody3D::create_fragment(const Ref<Mesh> &p_mesh, const Ref<Shape3D> &p_shape, const Vector3 &p_center, real_t p_mass, const Vector3 &p_impulse, const Vector3 &p_hit) {
	RigidBody3D *body = memnew(RigidBody3D);
	body->set_name("Fragment");
	body->set_mass(MAX(0.05, p_mass));
	body->set_use_continuous_collision_detection(true);
	body->set_collision_layer(fragment_layer);
	body->set_collision_mask(fragment_mask);
	body->set_physics_material_override(get_physics_material_override());
	MeshInstance3D *visual = memnew(MeshInstance3D);
	visual->set_mesh(p_mesh);
	visual->set_material_override(fragment_material);
	body->add_child(visual);
	CollisionShape3D *collision = memnew(CollisionShape3D);
	collision->set_shape(p_shape);
	body->add_child(collision);
	get_parent()->add_child(body);
	body->set_global_transform(get_global_transform() * Transform3D(Basis(), p_center + fracture_center));
	body->set_linear_velocity(get_linear_velocity() + get_angular_velocity().cross(body->get_global_position() - get_global_position()));
	body->set_angular_velocity(get_angular_velocity());
	Vector3 outward = body->get_global_position() - p_hit;
	body->apply_central_impulse(p_impulse * (p_mass / MAX(0.05, get_mass())) + outward.normalized() * p_mass * 1.5);
	body->apply_torque_impulse(Vector3(p_center.z + 0.2, p_center.x - 0.1, p_center.y + 0.3) * p_mass);
	fragments.push_back(body->get_instance_id());
	fragment_count++;
}
void BreakableBody3D::apply_damage(real_t damage, const Vector3 &impulse, const Vector3 &hit) {
	if (broken || !Math::is_finite(damage) || damage <= 0) {
		return;
	}
	health -= damage;
	if (health <= 0) {
		break_apart(impulse, hit);
	}
}
void BreakableBody3D::break_apart(const Vector3 &impulse, const Vector3 &hit) {
	if (broken || !is_inside_tree() || !get_parent()) {
		return;
	}
	fragment_layer = get_collision_layer();
	fragment_mask = get_collision_mask();
	broken = true;
	health = 0;
	set_visible(false);
	set_collision_layer(0);
	set_collision_mask(0);
	set_freeze_enabled(true);
	if (pattern == GLASS) {
		// Split each panel cell into irregular triangular prisms, with closed side faces.
		const int side = 4;
		const int count = side * side * 2;
		auto point = [&](int x, int y) {
			real_t jx = (x > 0 && x < side) ? Math::sin(real_t(x * 19 + y * 7)) * 0.22 : 0;
			real_t jy = (y > 0 && y < side) ? Math::cos(real_t(x * 11 + y * 17)) * 0.22 : 0;
			return Vector3(((x + jx) / side - 0.5) * fracture_size.x, ((y + jy) / side - 0.5) * fracture_size.y, 0);
		};
		for (int y = 0; y < side; y++) {
			for (int x = 0; x < side; x++) {
				for (int half = 0; half < 2; half++) {
					Vector3 a = point(x, y), b = point(x + 1, y + (half ? 1 : 0)), c = point(x + (half ? 0 : 1), y + 1), center = (a + b + c) / 3;
					Vector<Vector3> points;
					for (int z = -1; z <= 1; z += 2) {
						for (Vector3 p : { a, b, c }) {
							points.push_back(p - center + Vector3(0, 0, z * fracture_size.z * 0.5));
						}
					}
					Ref<SurfaceTool> st;
					st.instantiate();
					st->begin(Mesh::PRIMITIVE_TRIANGLES);
					int faces[] = { 0, 2, 1, 3, 4, 5, 0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4, 2, 0, 3, 2, 3, 5 };
					for (int i : faces) {
						st->set_uv(Vector2((points[i].x + center.x) / fracture_size.x + 0.5, (points[i].y + center.y) / fracture_size.y + 0.5));
						st->add_vertex(points[i]);
					}
					st->generate_normals();
					Ref<ConvexPolygonShape3D> shape;
					shape.instantiate();
					shape->set_points(points);
					create_fragment(st->commit(), shape, center, get_mass() / count, impulse, hit);
				}
			}
		}
	} else {
		const int count = 12;
		for (int i = 0; i < count; i++) {
			Vector3 size, center;
			if (pattern == PALLET) {
				if (i < 7) {
					size = Vector3(fracture_size.x, fracture_size.y * 0.15, fracture_size.z / 8);
					center = Vector3(0, fracture_size.y * 0.4, (i / 6.0 - 0.5) * fracture_size.z * 0.88);
				} else if (i < 10) {
					size = Vector3(fracture_size.x * 0.12, fracture_size.y * 0.65, fracture_size.z);
					center = Vector3((i - 8) * fracture_size.x * 0.4, 0, 0);
				} else {
					size = Vector3(fracture_size.x, fracture_size.y * 0.15, fracture_size.z * 0.15);
					center = Vector3(0, -fracture_size.y * 0.4, (i == 10 ? -0.35 : 0.35) * fracture_size.z);
				}
			} else {
				size = fracture_size / Vector3(3, 2, 2) * 0.97;
				center = Vector3((i % 3 - 1) * fracture_size.x / 3, ((i / 3) % 2 - 0.5) * fracture_size.y / 2, (i / 6 - 0.5) * fracture_size.z / 2);
			}
			Ref<BoxMesh> mesh;
			mesh.instantiate();
			mesh->set_size(size);
			Ref<BoxShape3D> shape;
			shape.instantiate();
			shape->set_size(size);
			create_fragment(mesh, shape, center, get_mass() / count, impulse, hit);
		}
	}
	set_collision_layer(0);
	set_collision_mask(0);
	set_process_internal(true);
	emit_signal("broken", fragment_count);
}
void BreakableBody3D::_notification(int what) {
	if (what == NOTIFICATION_EXIT_TREE) {
		for (ObjectID id : fragments) {
			if (Node *body = Object::cast_to<Node>(ObjectDB::get_instance(id))) {
				body->queue_free();
			}
		}
		fragments.clear();
	}
	if (what == NOTIFICATION_INTERNAL_PROCESS && broken) {
		fragment_age += get_process_delta_time();
		if (fragment_age >= fragment_lifetime) {
			for (ObjectID id : fragments) {
				if (Node *body = Object::cast_to<Node>(ObjectDB::get_instance(id))) {
					body->queue_free();
				}
			}
			fragments.clear();
			set_process_internal(false);
		}
	}
}
void BreakableBody3D::_bind_methods() {
	ClassDB::bind_method(D_METHOD("apply_damage", "damage", "impulse", "hit"), &BreakableBody3D::apply_damage, DEFVAL(Vector3()), DEFVAL(Vector3()));
	ClassDB::bind_method(D_METHOD("break_apart", "impulse", "hit"), &BreakableBody3D::break_apart, DEFVAL(Vector3()), DEFVAL(Vector3()));
	ClassDB::bind_method(D_METHOD("is_broken"), &BreakableBody3D::is_broken);
	ClassDB::bind_method(D_METHOD("get_fragment_count"), &BreakableBody3D::get_fragment_count);
#define BREAK_PROPERTY(type, name) \
	ClassDB::bind_method(D_METHOD("set_" #name, "value"), &BreakableBody3D::set_##name); \
	ClassDB::bind_method(D_METHOD("get_" #name), &BreakableBody3D::get_##name); \
	ADD_PROPERTY(PropertyInfo(type, #name), "set_" #name, "get_" #name)
	BREAK_PROPERTY(Variant::FLOAT, health);
	BREAK_PROPERTY(Variant::VECTOR3, fracture_size);
	BREAK_PROPERTY(Variant::VECTOR3, fracture_center);
	BREAK_PROPERTY(Variant::FLOAT, fragment_lifetime);
	ClassDB::bind_method(D_METHOD("set_fragment_material", "material"), &BreakableBody3D::set_fragment_material);
	ClassDB::bind_method(D_METHOD("get_fragment_material"), &BreakableBody3D::get_fragment_material);
	ADD_PROPERTY(PropertyInfo(Variant::OBJECT, "fragment_material", PROPERTY_HINT_RESOURCE_TYPE, "Material"), "set_fragment_material", "get_fragment_material");
	ClassDB::bind_method(D_METHOD("set_fracture_pattern", "pattern"), &BreakableBody3D::set_fracture_pattern);
	ClassDB::bind_method(D_METHOD("get_fracture_pattern"), &BreakableBody3D::get_fracture_pattern);
	ADD_PROPERTY(PropertyInfo(Variant::INT, "fracture_pattern", PROPERTY_HINT_ENUM, "Blocks,Pallet,Glass"), "set_fracture_pattern", "get_fracture_pattern");
#undef BREAK_PROPERTY
	BIND_ENUM_CONSTANT(BLOCKS);
	BIND_ENUM_CONSTANT(PALLET);
	BIND_ENUM_CONSTANT(GLASS);
	ADD_SIGNAL(MethodInfo("broken", PropertyInfo(Variant::INT, "fragment_count")));
}
