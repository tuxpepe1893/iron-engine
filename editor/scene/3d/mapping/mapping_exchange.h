// Exchange of mapping meshes with other tools: glTF export and import of any mesh file the editor can
// load (OBJ, glTF, FBX) as editable PolygonMeshes.
//
// Ported in spirit from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/MeshExportDialog.cs
// and engine/Sandbox.Tools/Utility/Utility.ImportPolygonMesh.cs (CreatePolygonMeshFromMeshFile). s&box
// exports FBX, OBJ and DMX and imports OBJ, FBX and DMX; DMX is Source-specific and is not ported.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "scene/resources/3d/polygon_mesh.h"

class MappingExchange {
public:
	struct ImportedMesh {
		String name;
		Transform3D transform; // Relative to the file's scene root.
		Ref<PolygonMesh> mesh;
	};

	// Extensions import_file() accepts: the scene formats the editor imports that hold meshes.
	static Vector<String> get_import_extensions();
	// Every mesh in the file, welded and with coplanar triangles merged into polygons
	// (PolygonMesh::create_from_mesh). Meshes without triangles are left out.
	static Error import_file(const String &p_path, Vector<ImportedMesh> &r_meshes);
	// Writes the meshes as a glTF scene, .glb binary or .gltf text by extension. The transforms place the
	// meshes in the scene. Returns ERR_UNAVAILABLE when the build has no glTF module.
	static Error export_gltf(const Vector<Ref<PolygonMesh>> &p_meshes, const Vector<String> &p_names, const Vector<Transform3D> &p_transforms, const String &p_path);
};
