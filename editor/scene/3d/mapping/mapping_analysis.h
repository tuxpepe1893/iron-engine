// Map analysis: mesh cost, material usage and the faces nobody can see.
//
// Ported from s&box, Facepunch/sbox-public engine/Sandbox.Tools/MapEditor/Mcp/HammerTools.Optimize.cs
// (hammer_mesh_stats, hammer_asset_usage, hammer_find_hidden_faces, IsFaceHidden) and MeshOccluders.cs.
// A face is hidden when every sample on it lies inside opaque geometry, tested with rays along its
// normal and a tilted direction. Kept apart from the viewport so it works without an editor.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "scene/resources/3d/polygon_mesh.h"

class MappingAnalysis {
public:
	struct Source {
		String name;
		Ref<PolygonMesh> mesh;
		Transform3D transform;
	};

	struct MeshCost {
		String name;
		int faces = 0;
		int vertices = 0;
		int triangles = 0;
		int materials = 0;
		Vector3 size; // World bounds.
	};

	struct MaterialUse {
		String name; // The resource path, "(default)" for faces without a material.
		int meshes = 0;
		int faces = 0;
		int triangles = 0;
		real_t area = 0; // Square meters, as placed.
	};

	struct Report {
		Vector<MeshCost> meshes; // Heaviest (most triangles) first.
		Vector<MaterialUse> materials; // Most triangles first.
		int faces = 0;
		int vertices = 0;
		int triangles = 0;

		String to_text(int p_limit = 10) const;
	};

	static Report analyze(const Vector<Source> &p_sources);
	// For each source, its faces that are enclosed by the opaque faces of the sources. Faces that already
	// use the nodraw material are left out.
	static Vector<Vector<int>> find_hidden_faces(const Vector<Source> &p_sources);
};
