// Copying faces to the clipboard and pasting them, also as several copies placed by an offset and a
// rotation, kept apart from the viewport input so it can be tested without an editor.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/FaceTool.UI.cs
// (CopySelection, PasteSelection, ExecuteFacePasteSpecial) and
// engine/Sandbox.Tools/Scene/ScenePasteSpecialDialog.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "scene/resources/3d/polygon_mesh.h"

class MappingFaceClipboard {
public:
	struct Face {
		Vector<int> vertices; // Indices into MappingFaceClipboard::vertices.
		String material; // Resource path, empty for the default or a material that is not saved.
		PolygonMesh::TextureParameters texture;
	};

	// s&box PasteSpecialOptions.
	struct PasteSpecial {
		int copies = 1;
		bool center_original = true; // Start at the center of the copied faces, else at the world origin.
		bool relative_to_last = false; // Offset and rotation apply in the space of the previous copy.
		bool group = false; // Put the copies under one parent node.
		Vector3 offset; // Added for every copy.
		Vector3 rotation; // Euler angles in degrees (Godot order), added for every copy.
	};

	// Mesh-local positions of the copied faces' vertices, as in the mesh they came from.
	Vector<Vector3> vertices;
	Vector<Face> faces;

	// The faces of p_mesh. Vertices at the same position are shared.
	static MappingFaceClipboard from_faces(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces);
	// The clipboard text: JSON tagged "mesh_faces". from_text() is false for anything else.
	String to_text() const;
	static bool from_text(const String &p_text, MappingFaceClipboard &r_clipboard);

	bool is_empty() const { return faces.is_empty() || vertices.is_empty(); }
	// The average of the vertices, which pasted copies are centered on.
	Vector3 get_center() const;
	// Adds the faces to p_mesh, shifted by p_offset. Returns the new face ids.
	Vector<int> paste_into(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_offset = Vector3()) const;

	// World transforms of the copies of faces cut from a node at p_source whose center is
	// p_local_center. The copy's mesh is built around that center (paste_into with its negative).
	static Vector<Transform3D> copy_transforms(const PasteSpecial &p_options, const Transform3D &p_source, const Vector3 &p_local_center);
};
