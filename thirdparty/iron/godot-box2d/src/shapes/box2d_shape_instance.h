#pragma once

#include "box2d_shape_2d.h"
#include <godot_cpp/classes/physics_server2d.hpp>
#include <godot_cpp/templates/hash_map.hpp>
#include <godot_cpp/templates/local_vector.hpp>
#include <memory>

class Box2DShape2D;
class Box2DCollisionObject2D;

class Box2DShapeInstance {
public:
	explicit Box2DShapeInstance(Box2DCollisionObject2D *p_object,
			Box2DShape2D *p_shape,
			const Transform2D &p_transform,
			bool p_disabled);

	Box2DShapeInstance() = default;
	Box2DShapeInstance(const Box2DShapeInstance &) = delete;
	Box2DShapeInstance &operator=(const Box2DShapeInstance &) = delete;
	Box2DShapeInstance(Box2DShapeInstance &&p_other) noexcept;
	Box2DShapeInstance &operator=(Box2DShapeInstance &&p_other) noexcept;

	~Box2DShapeInstance();

	void set_shape(Box2DShape2D *p_shape);
	Box2DShape2D *get_shape() const { return shape; }

	void set_generation(uint64_t p_generation) { generation = p_generation; }
	uint64_t get_generation() const { return generation; }

	void set_index(int p_index);
	int get_index() const { return index; }

	void set_transform(const Transform2D &p_transform) { transform = p_transform; }
	Transform2D get_transform() const { return transform; }

	void set_disabled(bool p_disabled) { disabled = p_disabled; }
	bool get_disabled() const { return disabled; }

	void set_one_way_collision(bool p_one_way) { one_way_collision = p_one_way; }
	_FORCE_INLINE_ bool has_one_way_collision() const { return one_way_collision; }

	void set_one_way_collision_margin(float p_margin) { one_way_collision_margin = p_margin; }
	float get_one_way_collision_margin() const { return one_way_collision_margin; }

	void set_one_way_collision_direction(const Vector2 &p_direction) { one_way_collision_direction = p_direction.normalized(); }

	bool should_filter_one_way_collision(const Vector2 &p_motion, const Vector2 &p_normal, float p_depth) const;

	Transform2D get_global_transform() const;
	Transform2D get_global_transform_with_parent_transform(const Transform2D &p_parent_transform) const;
	struct EventFlags {
		bool contacts = true;
		bool hits = false;
		bool sensors = true;
		bool overridden = false;
	};
	EventFlags get_events() const;
	void set_events(EventFlags p_events);
	b2ShapeDef get_shape_def();
	bool has_filter_override() const { return filter_overridden; }
	b2Filter get_collision_filter() const;
	void set_collision_filter(const b2Filter &p_filter, bool p_override);
	bool supports_density() const;
	float get_density() const { return density; }
	void set_density(float p_density);
	bool has_material_override() const { return material_overridden; }
	b2SurfaceMaterial get_material() const;
	void set_material(const b2SurfaceMaterial &p_material, bool p_override);

	void attach_terrain(b2ChainId p_chain, const b2ShapeDef &p_fixture);
	bool destroy_terrain();
	int terrain_index(b2ShapeId p_id) const;
	bool has_segment_material(int p_index) const { return terrain && terrain->materials.has(p_index); }
	b2SurfaceMaterial get_segment_material(int p_index) const;
	void set_segment_material(int p_index, const b2SurfaceMaterial *p_material);
	void build();

	const LocalVector<b2Vec2> &get_convex_hull() const { return convex_hull; }
	void set_convex_hull(LocalVector<b2Vec2> &&p_hull) { convex_hull = std::move(p_hull); }

	void add_shape_id(b2ShapeId p_id) { shape_ids.push_back(p_id); }
	const LocalVector<b2ShapeId> &get_shape_ids() { return shape_ids; }
	void clear_shape_ids() {
		shape_ids.clear();
		convex_hull.clear();
		if (terrain) {
			terrain->chain = b2_nullChainId;
			terrain->indices.clear();
		}
	}

	bool is_separation_ray() const { return shape_type == PhysicsServer2D::SHAPE_SEPARATION_RAY; }

	Box2DCollisionObject2D *get_collision_object() const { return object; }

private:
	struct Terrain {
		b2ChainId chain = b2_nullChainId;
		HashMap<uint64_t, int> indices;
		HashMap<int, b2SurfaceMaterial> materials;
	};
	std::unique_ptr<Terrain> terrain;
	Box2DCollisionObject2D *object = nullptr;
	Box2DShape2D *shape = nullptr;
	PhysicsServer2D::ShapeType shape_type = PhysicsServer2D::SHAPE_CUSTOM;

	LocalVector<b2ShapeId> shape_ids;
	LocalVector<b2Vec2> convex_hull;

	uint64_t generation = 0;
	int index = -1;
	Transform2D transform;
	bool disabled = false;
	EventFlags events;
	bool filter_overridden = false;
	b2Filter filter_override{};
	float density = 1.0f;
	bool material_overridden = false;
	b2SurfaceMaterial material_override{};
	bool one_way_collision = false;
	Vector2 one_way_collision_direction = Vector2(0, 1);
	float one_way_collision_margin = 0.0;
};