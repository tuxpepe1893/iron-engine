// Face clipboard of the mapping editor. See mapping_face_clipboard.h.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/FaceTool.UI.cs
// and engine/Sandbox.Tools/Scene/ScenePasteSpecialDialog.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "mapping_face_clipboard.h"

#include "core/io/json.h"
#include "core/io/resource_loader.h"
#include "scene/resources/material.h"

static const char *CLIPBOARD_TYPE = "mesh_faces";

MappingFaceClipboard MappingFaceClipboard::from_faces(const Ref<PolygonMesh> &p_mesh, const Vector<int> &p_faces) {
	MappingFaceClipboard clipboard;
	HashMap<Vector3, int> index;
	for (int f : p_faces) {
		if (f < 0 || f >= p_mesh->get_face_count()) {
			continue;
		}
		Face face;
		for (int v : p_mesh->get_face_vertices(f)) {
			Vector3 position = p_mesh->get_vertex_position(v);
			HashMap<Vector3, int>::Iterator found = index.find(position);
			if (!found) {
				found = index.insert(position, clipboard.vertices.size());
				clipboard.vertices.push_back(position);
			}
			face.vertices.push_back(found->value);
		}
		Ref<Material> material = p_mesh->get_face_material(f);
		if (material.is_valid() && material->get_path().begins_with("res://") && !material->get_path().contains("::")) {
			face.material = material->get_path();
		}
		face.texture = p_mesh->get_face_texture_parameters(f);
		clipboard.faces.push_back(face);
	}
	return clipboard;
}

static Array _vector_array(const Vector3 &p_vector) {
	return Array({ p_vector.x, p_vector.y, p_vector.z });
}

static Vector3 _array_vector(const Variant &p_value) {
	Array a = p_value;
	ERR_FAIL_COND_V(a.size() != 3, Vector3());
	return Vector3(a[0], a[1], a[2]);
}

String MappingFaceClipboard::to_text() const {
	Array vertex_list;
	for (const Vector3 &v : vertices) {
		vertex_list.push_back(_vector_array(v));
	}
	Array face_list;
	for (const Face &f : faces) {
		Dictionary face;
		face["vertices"] = f.vertices;
		face["material"] = f.material;
		face["u_axis"] = _vector_array(f.texture.u_axis);
		face["v_axis"] = _vector_array(f.texture.v_axis);
		face["scale"] = Array({ f.texture.scale.x, f.texture.scale.y });
		face["offset"] = Array({ f.texture.offset.x, f.texture.offset.y });
		face_list.push_back(face);
	}
	Dictionary data;
	data["vertices"] = vertex_list;
	data["faces"] = face_list;
	Dictionary root;
	root["_type"] = CLIPBOARD_TYPE;
	root["_data"] = data;
	return JSON::stringify(root);
}

bool MappingFaceClipboard::from_text(const String &p_text, MappingFaceClipboard &r_clipboard) {
	if (!p_text.begins_with("{")) {
		return false;
	}
	Variant parsed = JSON::parse_string(p_text);
	if (parsed.get_type() != Variant::DICTIONARY) {
		return false;
	}
	Dictionary root = parsed;
	if (String(root.get("_type", String())) != CLIPBOARD_TYPE || root.get("_data", Variant()).get_type() != Variant::DICTIONARY) {
		return false;
	}
	Dictionary data = root["_data"];
	if (data.get("vertices", Variant()).get_type() != Variant::ARRAY || data.get("faces", Variant()).get_type() != Variant::ARRAY) {
		return false;
	}
	MappingFaceClipboard clipboard;
	Array vertex_list = data["vertices"];
	for (const Variant &v : vertex_list) {
		if (v.get_type() != Variant::ARRAY || Array(v).size() != 3) {
			return false;
		}
		clipboard.vertices.push_back(_array_vector(v));
	}
	Array face_list = data["faces"];
	for (const Variant &entry : face_list) {
		if (entry.get_type() != Variant::DICTIONARY) {
			return false;
		}
		Dictionary d = entry;
		Face face;
		Array indices = d.get("vertices", Array());
		// As in s&box, a face with fewer than three vertices or a bad index is skipped.
		bool valid = indices.size() >= 3;
		for (const Variant &i : indices) {
			int index = i;
			valid = valid && index >= 0 && index < clipboard.vertices.size();
			face.vertices.push_back(index);
		}
		if (!valid) {
			continue;
		}
		face.material = d.get("material", String());
		face.texture.u_axis = _array_vector(d.get("u_axis", _vector_array(face.texture.u_axis)));
		face.texture.v_axis = _array_vector(d.get("v_axis", _vector_array(face.texture.v_axis)));
		Array scale = d.get("scale", Array({ face.texture.scale.x, face.texture.scale.y }));
		Array offset = d.get("offset", Array({ 0, 0 }));
		ERR_FAIL_COND_V(scale.size() != 2 || offset.size() != 2, false);
		face.texture.scale = Vector2(scale[0], scale[1]);
		face.texture.offset = Vector2(offset[0], offset[1]);
		clipboard.faces.push_back(face);
	}
	r_clipboard = clipboard;
	return !r_clipboard.is_empty();
}

Vector3 MappingFaceClipboard::get_center() const {
	Vector3 sum;
	for (const Vector3 &v : vertices) {
		sum += v;
	}
	return vertices.is_empty() ? Vector3() : sum / vertices.size();
}

Vector<int> MappingFaceClipboard::paste_into(const Ref<PolygonMesh> &p_mesh, const Vector3 &p_offset) const {
	Vector<int> added;
	int first = p_mesh->get_vertex_count();
	for (const Vector3 &v : vertices) {
		p_mesh->add_vertex(v + p_offset);
	}
	for (const Face &face : faces) {
		Vector<int> corners;
		for (int v : face.vertices) {
			corners.push_back(first + v);
		}
		Ref<Material> material;
		if (!face.material.is_empty() && ResourceLoader::exists(face.material)) {
			material = ResourceLoader::load(face.material);
		}
		int id = p_mesh->add_face(corners, p_mesh->find_or_add_material(material));
		if (id < 0) {
			continue;
		}
		p_mesh->set_face_texture_parameters(id, face.texture);
		added.push_back(id);
	}
	return added;
}

Vector<Transform3D> MappingFaceClipboard::copy_transforms(const PasteSpecial &p_options, const Transform3D &p_source, const Vector3 &p_local_center) {
	Vector<Transform3D> result;
	Basis turn = p_source.basis.orthonormalized();
	Basis scale = Basis::from_scale(p_source.basis.get_scale());
	Vector3 center = p_source.xform(p_local_center);
	auto angles = [&](real_t p_factor) {
		return Basis::from_euler(p_options.rotation * p_factor * Math::PI / 180.0);
	};
	for (int i = 0; i < p_options.copies; i++) {
		Transform3D t;
		if (p_options.relative_to_last && i > 0) {
			const Transform3D &previous = result[i - 1];
			t.origin = previous.origin + previous.basis.orthonormalized().xform(p_options.offset);
			t.basis = previous.basis.orthonormalized() * angles(1) * scale;
		} else if (!p_options.center_original) {
			t.origin = p_options.offset * (i + 1);
			t.basis = angles(i + 1) * scale;
		} else {
			t.origin = center + p_options.offset * i;
			t.basis = turn * angles(i) * scale;
		}
		result.push_back(t);
	}
	return result;
}
