// Decal placement on a mesh face: where a Decal goes so that it lies on the face, facing out of it.
//
// Ported in spirit from s&box, Facepunch/sbox-public engine/Sandbox.Tools/MapEditor/Mcp/HammerTools.Optimize.cs
// (PlanDecal, which turns an overlay into a Decal centered on the covered surface, facing its normal and
// sized to it). Here the designer clicks the face. Kept apart from the viewport so it can be tested.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "scene/resources/3d/polygon_mesh.h"

class MappingDecal {
public:
	struct Plan {
		Transform3D transform; // World. The Decal projects along its local -Y, so +Y is the face normal.
		Vector3 size; // The Decal's size: width and length along the face, depth across it.
	};

	// p_hit is the clicked point on the face in world space. The decal is centered there and is
	// p_size wide, or when p_fit_face is set, as wide as the face along its first edge and across it,
	// centered on the face's bounds. p_depth is how far the decal reaches into and above the surface.
	static Plan plan(const Ref<PolygonMesh> &p_mesh, int p_face, const Transform3D &p_mesh_transform, const Vector3 &p_hit, real_t p_size, real_t p_depth, bool p_fit_face);
};
