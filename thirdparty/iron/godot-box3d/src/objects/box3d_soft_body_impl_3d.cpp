#include "box3d_soft_body_impl_3d.hpp"

#include "../misc/type_conversions.hpp"
#include "../servers/box3d_physics_server_3d.hpp"
#include "../spaces/box3d_space_3d.hpp"

#include <box3d/box3d.h>
#include <godot_cpp/classes/rendering_server.hpp>

#include <cmath>

Box3DSoftBodyImpl3D::~Box3DSoftBodyImpl3D() {
	clear();
}

void Box3DSoftBodyImpl3D::set_instance_id(uint64_t p_id) {
	instance_id = p_id;
	for (auto *particle : particles) {
		particle->set_instance_id(p_id);
	}
}

void Box3DSoftBodyImpl3D::clear() {
	for (auto id : joints) {
		if (b3Joint_IsValid(id)) {
			b3DestroyJoint(id, false);
		}
	}
	for (auto id : filter_joints) {
		if (b3Joint_IsValid(id)) {
			b3DestroyJoint(id, false);
		}
	}
	joints.clear();
	filter_joints.clear();
	for (auto *particle : particles) {
		if (space) {
			space->unregister_body(particle);
		}
		memdelete(particle);
	}
	particles.clear();
	edges.clear();
	vertices.clear();
	indices.clear();
	visual_to_particle.clear();
}

void Box3DSoftBodyImpl3D::set_ray_pickable(bool p_enable) {
	ray_pickable = p_enable;
	for (auto *particle : particles) {
		particle->set_ray_pickable(p_enable);
	}
}

void Box3DSoftBodyImpl3D::set_mesh(RID p_mesh) {
	if (!p_mesh.is_valid()) {
		clear();
		return;
	}
	Array arrays = RenderingServer::get_singleton()->mesh_surface_get_arrays(p_mesh, 0);
	ERR_FAIL_COND(arrays.size() <= RenderingServer::ARRAY_INDEX);
	PackedVector3Array positions = arrays[RenderingServer::ARRAY_VERTEX];
	PackedInt32Array triangles = arrays[RenderingServer::ARRAY_INDEX];
	ERR_FAIL_COND(positions.is_empty() || triangles.is_empty() || triangles.size() % 3 != 0);
	for (int i = 0; i < positions.size(); i++) {
		ERR_FAIL_COND(!positions[i].is_finite());
	}
	for (int i = 0; i < triangles.size(); i++) {
		ERR_FAIL_INDEX(triangles[i], positions.size());
	}
	clear();
	particle_shape.set_data(0.01);
	HashMap<Vector3, int> welded;
	visual_to_particle.resize(positions.size());
	for (int i = 0; i < positions.size(); i++) {
		const Vector3 position = positions[i];
		if (!welded.has(position)) {
			int index = particles.size();
			welded[position] = index;
			vertices.push_back(position);
			auto *particle = memnew(Box3DBodyImpl3D);
			particle->set_rid(rid);
			particle->set_instance_id(instance_id);
			particle->set_ray_pickable(ray_pickable);
			particle->set_mode(PhysicsServer3D::BODY_MODE_RIGID);
			particle->add_shape(&particle_shape, Transform3D(), false);
			particle->set_transform(Transform3D(Basis(), transform.xform(position)));
			particle->set_space(space);
			if (space) {
				space->register_body(particle);
			}
			particles.push_back(particle);
		}
		visual_to_particle.set(i, welded[position]);
	}
	indices.resize(triangles.size());
	HashSet<uint64_t> pairs;
	for (int i = 0; i < triangles.size(); i++) {
		indices.set(i, visual_to_particle[triangles[i]]);
	}
	for (int t = 0; t < indices.size(); t += 3) {
		for (int edge = 0; edge < 3; edge++) {
			int a = indices[t + edge], b = indices[t + (edge + 1) % 3];
			if (a == b) {
				continue;
			}
			uint64_t key = (uint64_t(MIN(a, b)) << 32) | uint32_t(MAX(a, b));
			if (pairs.has(key)) {
				continue;
			}
			pairs.insert(key);
			edges.push_back({ a, b, transform.basis.xform(vertices[a] - vertices[b]).length() });
		}
	}
	configure();
	rebuild_joints();
}

void Box3DSoftBodyImpl3D::set_space(Box3DSpace3D *p_space) {
	if (space == p_space) {
		return;
	}
	for (auto id : joints) {
		if (b3Joint_IsValid(id)) {
			b3DestroyJoint(id, false);
		}
	}
	for (auto id : filter_joints) {
		if (b3Joint_IsValid(id)) {
			b3DestroyJoint(id, false);
		}
	}
	joints.clear();
	filter_joints.clear();
	for (auto *particle : particles) {
		if (space) {
			space->unregister_body(particle);
		}
		particle->set_space(p_space);
		if (p_space) {
			p_space->register_body(particle);
		}
	}
	space = p_space;
	rebuild_joints();
}

void Box3DSoftBodyImpl3D::configure() {
	for (int i = 0; i < int(particles.size()); i++) {
		auto *particle = particles[i];
		bool pinned = false;
		for (int visual : pins) {
			if (particle_index(visual) == i) {
				pinned = true;
			}
		}
		particle->set_mode(pinned ? PhysicsServer3D::BODY_MODE_STATIC : PhysicsServer3D::BODY_MODE_RIGID);
		particle->set_mass(mass / particles.size());
		particle->set_linear_damping(MAX(damping, real_t(0)));
		particle->set_collision_layer(layer);
		particle->set_collision_mask(mask);
	}
	for (auto id : joints) {
		if (!b3Joint_IsValid(id)) {
			continue;
		}
		b3DistanceJoint_SetSpringHertz(id, (float)(60 * stiffness));
		b3DistanceJoint_SetSpringDampingRatio(id, (float)MAX(damping, real_t(0.1)));
	}
	rebuild_exceptions();
}

void Box3DSoftBodyImpl3D::rebuild_joints() {
	if (!space) {
		return;
	}
	for (auto id : joints) {
		if (b3Joint_IsValid(id)) {
			b3DestroyJoint(id, false);
		}
	}
	joints.clear();
	for (const auto &edge : edges) {
		b3DistanceJointDef def = b3DefaultDistanceJointDef();
		def.base.bodyIdA = particles[edge.a]->get_body_id();
		def.base.bodyIdB = particles[edge.b]->get_body_id();
		// Native constraints require at least one non-static endpoint.
		if (particles[edge.a]->get_mode() == PhysicsServer3D::BODY_MODE_STATIC && particles[edge.b]->get_mode() == PhysicsServer3D::BODY_MODE_STATIC) {
			continue;
		}
		def.length = MAX((float)(edge.length * (1 - shrinking)), 0.001f);
		def.enableSpring = true;
		def.hertz = (float)(60 * stiffness);
		def.dampingRatio = (float)MAX(damping, real_t(0.1));
		joints.push_back(b3CreateDistanceJoint(space->get_world_id(), &def));
	}
	rebuild_exceptions();
}

void Box3DSoftBodyImpl3D::rebuild_exceptions() {
	for (auto id : filter_joints) {
		if (b3Joint_IsValid(id)) {
			b3DestroyJoint(id, false);
		}
	}
	filter_joints.clear();
	if (!space) {
		return;
	}
	for (const RID &rid : exceptions) {
		auto *body = Box3DPhysicsServer3D::get_singleton()->get_body(rid);
		if (!body || body->get_space() != space || !body->has_body_id()) {
			continue;
		}
		for (auto *particle : particles) {
			b3FilterJointDef def = b3DefaultFilterJointDef();
			def.base.bodyIdA = particle->get_body_id();
			def.base.bodyIdB = body->get_body_id();
			filter_joints.push_back(b3CreateFilterJoint(space->get_world_id(), &def));
		}
	}
}

int Box3DSoftBodyImpl3D::particle_index(int p_visual) const {
	if (p_visual < 0 || p_visual >= visual_to_particle.size()) {
		return -1;
	}
	return visual_to_particle[p_visual];
}
Vector3 Box3DSoftBodyImpl3D::point_position(int p_index) const {
	int index = particle_index(p_index);
	ERR_FAIL_COND_V(index < 0, Vector3());
	return particles[index]->get_transform().origin;
}
void Box3DSoftBodyImpl3D::move_point(int p_index, const Vector3 &p_position) {
	int index = particle_index(p_index);
	ERR_FAIL_COND(index < 0 || !p_position.is_finite());
	particles[index]->set_transform(Transform3D(Basis(), p_position));
	particles[index]->set_linear_velocity(Vector3());
}
void Box3DSoftBodyImpl3D::pin_point(int p_index, bool p_pin) {
	ERR_FAIL_COND(p_index < 0);
	if (p_pin) {
		pins.insert(p_index);
	} else {
		pins.erase(p_index);
	}
	configure();
	rebuild_joints();
}
bool Box3DSoftBodyImpl3D::is_pinned(int p_index) const {
	return pins.has(p_index);
}
void Box3DSoftBodyImpl3D::unpin_all() {
	pins.clear();
	configure();
	rebuild_joints();
}
void Box3DSoftBodyImpl3D::set_transform(const Transform3D &p_transform) {
	transform = p_transform;
	for (int i = 0; i < int(particles.size()); i++) {
		particles[i]->set_transform(Transform3D(Basis(), transform.xform(vertices[i])));
		particles[i]->set_linear_velocity(Vector3());
	}
	for (auto &edge : edges) {
		edge.length = transform.basis.xform(vertices[edge.a] - vertices[edge.b]).length();
	}
	rebuild_joints();
}
AABB Box3DSoftBodyImpl3D::bounds() const {
	if (particles.is_empty()) {
		return AABB();
	}
	AABB box(particles[0]->get_transform().origin, Vector3());
	for (auto *particle : particles) {
		box.expand_to(particle->get_transform().origin);
	}
	return box.grow(0.01);
}
void Box3DSoftBodyImpl3D::update_rendering(PhysicsServer3DRenderingServerHandler *p_handler) const {
	ERR_FAIL_NULL(p_handler);
	LocalVector<Vector3> normals;
	normals.resize(particles.size());
	for (auto &normal : normals) {
		normal = Vector3();
	}
	for (int i = 0; i < indices.size(); i += 3) {
		const Vector3 a = particles[indices[i]]->get_transform().origin;
		const Vector3 b = particles[indices[i + 1]]->get_transform().origin;
		const Vector3 c = particles[indices[i + 2]]->get_transform().origin;
		const Vector3 normal = (a - c).cross(a - b);
		for (int j = 0; j < 3; j++) {
			normals[indices[i + j]] += normal;
		}
	}
	for (int i = 0; i < visual_to_particle.size(); i++) {
		int index = visual_to_particle[i];
		p_handler->set_vertex(i, particles[index]->get_transform().origin);
		p_handler->set_normal(i, normals[index].normalized());
	}
	p_handler->set_aabb(bounds());
}
void Box3DSoftBodyImpl3D::pre_step() {
	if (!space) {
		return;
	}
	// Exceptions may acquire or lose their native body after a space change.
	if (!exceptions.is_empty()) {
		rebuild_exceptions();
	}
	for (int i = 0; i < indices.size(); i += 3) {
		auto *a = particles[indices[i]], *b = particles[indices[i + 1]], *c = particles[indices[i + 2]];
		Vector3 normal = (a->get_transform().origin - c->get_transform().origin).cross(a->get_transform().origin - b->get_transform().origin) * 0.5;
		const real_t area = normal.length();
		if (area <= CMP_EPSILON) {
			continue;
		}
		normal /= area;
		const Vector3 velocity = (a->get_linear_velocity() + b->get_linear_velocity() + c->get_linear_velocity()) / 3;
		const Vector3 force = normal * ((pressure - drag * velocity.dot(normal)) * area / 3);
		for (auto *particle : { a, b, c }) {
			if (particle->has_body_id()) {
				b3Body_ApplyForceToCenter(particle->get_body_id(), godot_to_b3(force), false);
			}
		}
	}
}
