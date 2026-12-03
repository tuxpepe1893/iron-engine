/**************************************************************************/
/*  scene_mapping_geometry.h                                              */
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

#pragma once

// Native polygon mapping model. Faces retain corner UVs while sharing editable vertices.
// Scene output is an ordinary ArrayMesh, so games need no editor-only runtime component.

#include "scene/resources/mesh.h"

struct SceneMappingGeometry {
	struct Face {
		Vector<int> vertices;
		Vector<Vector2> uv;
		Ref<Material> material;
	};
	Vector<Vector3> vertices;
	Vector<Color> colors;
	Vector<Face> faces;

	static SceneMappingGeometry box();
	static SceneMappingGeometry primitive(int p_type);
	static SceneMappingGeometry from_mesh(const Ref<Mesh> &p_mesh);
	bool is_valid() const;
	Vector3 normal(int p_face) const;
	Vector<int> triangles(int p_face) const;
	void project_uv(int p_face);
	Ref<ArrayMesh> to_mesh() const;
	void extrude(const Vector<int> &p_faces, real_t p_distance);
	void inset(const Vector<int> &p_faces, real_t p_amount);
	void subdivide(const Vector<int> &p_faces);
	void erase_faces(const Vector<int> &p_faces);
};
