#include "mapping_exchange.h"

#include "modules/modules_enabled.gen.h" // MODULE_GLTF_ENABLED

#include "editor/import/3d/resource_importer_scene.h"
#include "scene/3d/importer_mesh_instance_3d.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/resources/3d/importer_mesh.h"

#ifdef MODULE_GLTF_ENABLED
#include "modules/gltf/gltf_document.h"
#include "modules/gltf/gltf_state.h"
#endif // MODULE_GLTF_ENABLED

// The scene importers read their options without checking for them: animations are not wanted, and
// embedded textures stay embedded so the materials keep them.
static HashMap<StringName, Variant> _import_options() {
	HashMap<StringName, Variant> options;
	options["animation/fps"] = 30;
	options["animation/trimming"] = false;
	options["animation/import"] = false;
	options["fbx/importer"] = 0; // ufbx
	options["fbx/embedded_image_handling"] = 3; // Embed as uncompressed.
	options["gltf/embedded_image_handling"] = 3;
	return options;
}

static Ref<EditorSceneFormatImporter> _find_importer(const String &p_extension) {
	Ref<ResourceImporterScene> scenes;
	scenes.instantiate();
	for (const Ref<EditorSceneFormatImporter> &importer : scenes->get_scene_importers()) {
		List<String> extensions;
		importer->get_extensions(&extensions);
		for (const String &e : extensions) {
			if (e.nocasecmp_to(p_extension) == 0) {
				return importer;
			}
		}
	}
	return Ref<EditorSceneFormatImporter>();
}

Vector<String> MappingExchange::get_import_extensions() {
	Vector<String> result;
	List<String> extensions;
	ResourceImporterScene::get_scene_importer_extensions(&extensions);
	for (const String &e : extensions) {
		if (e == "obj" || e == "gltf" || e == "glb" || e == "fbx") {
			result.push_back(e);
		}
	}
	return result;
}

static void _collect(Node *p_node, const Transform3D &p_parent, Vector<MappingExchange::ImportedMesh> &r_meshes) {
	Transform3D xform = p_parent;
	if (Node3D *n3 = Object::cast_to<Node3D>(p_node)) {
		xform = p_parent * n3->get_transform();
	}
	Ref<Mesh> mesh;
	if (ImporterMeshInstance3D *imi = Object::cast_to<ImporterMeshInstance3D>(p_node)) {
		if (imi->get_mesh().is_valid()) {
			mesh = imi->get_mesh()->get_mesh();
		}
	} else if (MeshInstance3D *mi = Object::cast_to<MeshInstance3D>(p_node)) {
		mesh = mi->get_mesh();
	}
	if (mesh.is_valid()) {
		Ref<PolygonMesh> polygons = PolygonMesh::create_from_mesh(mesh, true);
		if (polygons->get_face_count() > 0) {
			r_meshes.push_back({ p_node->get_name(), xform, polygons });
		}
	}
	for (int i = 0; i < p_node->get_child_count(); i++) {
		_collect(p_node->get_child(i), xform, r_meshes);
	}
}

Error MappingExchange::import_file(const String &p_path, Vector<ImportedMesh> &r_meshes) {
	Ref<EditorSceneFormatImporter> importer = _find_importer(p_path.get_extension());
	ERR_FAIL_COND_V_MSG(importer.is_null(), ERR_FILE_UNRECOGNIZED, vformat("No importer for %s.", p_path));
	Error err = OK;
	Node *root = importer->import_scene(p_path, 0, _import_options(), nullptr, &err);
	if (!root) {
		return err == OK ? FAILED : err;
	}
	_collect(root, Transform3D(), r_meshes);
	memdelete(root);
	return OK;
}

Error MappingExchange::export_gltf(const Vector<Ref<PolygonMesh>> &p_meshes, const Vector<String> &p_names, const Vector<Transform3D> &p_transforms, const String &p_path) {
#ifdef MODULE_GLTF_ENABLED
	Node3D *root = memnew(Node3D);
	for (int i = 0; i < p_meshes.size(); i++) {
		MeshInstance3D *mi = memnew(MeshInstance3D);
		mi->set_name(p_names[i]);
		mi->set_mesh(p_meshes[i]->bake_mesh());
		mi->set_transform(p_transforms[i]);
		root->add_child(mi, true);
		mi->set_owner(root);
	}
	Ref<GLTFDocument> document;
	document.instantiate();
	Ref<GLTFState> state;
	state.instantiate();
	Error err = document->append_from_scene(root, state);
	memdelete(root);
	if (err != OK) {
		return err;
	}
	return document->write_to_filesystem(state, p_path);
#else
	return ERR_UNAVAILABLE;
#endif // MODULE_GLTF_ENABLED
}
