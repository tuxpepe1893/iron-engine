// Mapping editor operations: selection, vertex, edge, face, texture and object commands.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Scene/Mesh/Tools/
// (SelectionTool.cs, VertexTool.UI.cs, EdgeTool.UI.cs, FaceTool.UI.cs,
// FaceTool.UI.Texture.cs, ObjectSelection.UI.cs, MirrorTool.cs, BooleanTool.cs, MeshExportDialog.cs),
// game/addons/tools/Code/Scene/SceneView/ViewportTools.WorkPlane.cs.
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.
// Synced with s&box 342a97b8 (misc/iron/dependencies.json, sbox-public-mesh).

#include "core/io/file_access.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "editor/docks/scene_tree_dock.h"
#include "editor/editor_interface.h"
#include "editor/editor_node.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/gui/editor_file_dialog.h"
#include "editor/inspector/editor_resource_picker.h"
#include "editor/scene/3d/mapping/mapping_decal.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/scene/3d/mapping/mapping_exchange.h"
#include "editor/scene/3d/mapping/mapping_selection.h"
#include "editor/scene/3d/mapping/mapping_texture_tools.h"
#include "editor/scene/3d/node_3d_editor_plugin.h"
#include "editor/scene/3d/node_3d_editor_viewport.h"
#include "scene/3d/camera_3d.h"
#include "scene/3d/decal.h"
#include "scene/3d/mesh_instance_3d.h"
#include "scene/gui/check_box.h"
#include "scene/gui/color_picker.h"
#include "scene/gui/label.h"
#include "scene/gui/option_button.h"
#include "scene/gui/spin_box.h"

static Vector<int> _range(int p_count) {
	Vector<int> r;
	r.resize(p_count);
	for (int i = 0; i < p_count; i++) {
		r.write[i] = i;
	}
	return r;
}

template <typename T>
static Vector<T> _unique_sorted(const Vector<T> &p_values) {
	Vector<T> r = p_values;
	r.sort();
	Vector<T> out;
	for (int i = 0; i < r.size(); i++) {
		if (i == 0 || r[i] != r[i - 1]) {
			out.push_back(r[i]);
		}
	}
	return out;
}

void MappingEditorPlugin::run_operation(int p_op) {
	Operation op = Operation(p_op);
	// The modal tools (s&box BevelTool, BridgeTool, EdgeCutTool, PathExtrudeTool) adjust their
	// result before it is applied.
	MappingModalTool::Mode modal_mode = MappingModalTool::MODE_NONE;
	switch (op) {
		case OP_EDGE_BEVEL:
			modal_mode = MappingModalTool::MODE_BEVEL;
			break;
		case OP_EDGE_BRIDGE:
		case OP_FACE_BRIDGE:
			modal_mode = MappingModalTool::MODE_BRIDGE;
			break;
		case OP_EDGE_CUT:
			modal_mode = MappingModalTool::MODE_EDGE_CUT;
			break;
		case OP_EDGE_PATH_EXTRUDE:
			modal_mode = MappingModalTool::MODE_PATH_EXTRUDE;
			break;
		case OP_OBJECT_MIRROR_COPY:
			modal_mode = MappingModalTool::MODE_MIRROR;
			break;
		default:
			break;
	}
	if (modal.is_active()) {
		cancel_modal();
	}
	if (modal_mode != MappingModalTool::MODE_NONE) {
		start_modal(modal_mode);
		return;
	}
	if (op == OP_TEXTURE_FAST) {
		open_fast_texture();
		return;
	}
	if (op == OP_TEXTURE_EDIT_HOTSPOTS) {
		Ref<Material> material = get_active_material();
		if (material.is_null()) {
			status->set_text(TTR("Set an active material to edit its hotspot rectangles."));
			return;
		}
		hotspot_editor->edit(material);
		return;
	}
	if (op == OP_SELECT_SIMILAR && tool == TOOL_OBJECT) {
		select_similar_meshes();
	} else if (op == OP_TOGGLE_SELECTION_BOUNDS) {
		show_selection_bounds->set_pressed(!show_selection_bounds->is_pressed());
	} else if (op == OP_EDGE_QUICK_BEVEL) {
		quick_bevel();
	} else if (op == OP_FACE_COPY) {
		copy_faces();
	} else if (op == OP_FACE_PASTE || op == OP_FACE_PASTE_SPECIAL) {
		paste_faces(op == OP_FACE_PASTE_SPECIAL);
	} else if (op <= OP_ISOLATE) {
		run_selection_operation(op);
	} else if (op >= OP_TEXTURE_APPLY && op <= OP_REPLACE_MATERIAL) {
		run_texture_operation(op);
	} else if ((op >= OP_OBJECT_MERGE && op <= OP_OBJECT_BAKE_STATIC) || op == OP_FACE_EXTRACT) {
		run_object_operation(op);
	} else if (op >= OP_PIVOT_PREVIOUS && op <= OP_PIVOT_WORLD_ORIGIN) {
		run_pivot_operation(op);
	} else if (op == OP_CLIP_APPLY) {
		apply_clip();
	} else if (op == OP_CLIP_CYCLE_KEEP) {
		clip_keep->select((clip_keep->get_selected() + 1) % 3);
		update_overlays();
	} else if (op == OP_OBJECT_EXPORT) {
		export_selected_meshes();
	} else if (op == OP_OBJECT_IMPORT) {
		import_meshes();
	} else if (op == OP_ANALYZE_MAP) {
		analyze_map();
	} else if (op == OP_ANALYZE_HIDDEN_FACES || op == OP_ANALYZE_NODRAW_HIDDEN) {
		find_hidden_faces(op == OP_ANALYZE_NODRAW_HIDDEN);
	} else if (op == OP_WORKPLANE_FROM_FACE) {
		set_work_plane_from_face();
	} else if (op == OP_WORKPLANE_RESET) {
		reset_work_plane();
	} else if (op == OP_OBJECT_LIGHTMAP_UV2 || op == OP_OBJECT_CLEAR_LIGHTMAP_UV2) {
		run_object_operation(op);
	} else if (op == OP_PAINT_FILL || op == OP_PAINT_INVERT || op == OP_PAINT_RESET) {
		brush_fill(op);
	} else {
		run_mesh_operation(op);
	}
}

// ---------------------------------------------------------------------------
// Selection

void MappingEditorPlugin::run_selection_operation(Operation p_op) {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || !is_element_mode() || node->get_polygon_mesh().is_null()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector<int> ids = get_selection_ids();
	bool faces_mode = tool == TOOL_FACE || tool == TOOL_TEXTURE;
	int count = tool == TOOL_VERTEX ? mesh->get_vertex_count() : tool == TOOL_EDGE ? mesh->get_edges().size()
																				   : mesh->get_face_count();
	switch (p_op) {
		case OP_SELECT_ALL:
			// Hidden elements stay out of select all (s&box SelectionTool.SelectAll).
			faces_mode ? select_faces(_range(count)) : set_selection_ids(node, drop_hidden_ids(node, _range(count)));
			break;
		case OP_SELECT_NONE:
			set_selection_ids(node, Vector<int>());
			break;
		case OP_SELECT_INVERT: {
			HashSet<int> sel;
			for (int id : ids) {
				sel.insert(id);
			}
			Vector<int> r;
			for (int i = 0; i < count; i++) {
				if (!sel.has(i)) {
					r.push_back(i);
				}
			}
			faces_mode ? select_faces(r) : set_selection_ids(node, drop_hidden_ids(node, r));
		} break;
		case OP_SELECT_GROW:
		case OP_SELECT_SHRINK: {
			bool grow = p_op == OP_SELECT_GROW;
			if (tool == TOOL_VERTEX) {
				select_vertices(grow ? mesh->grow_vertices(ids) : mesh->shrink_vertices(ids));
			} else if (tool == TOOL_EDGE) {
				Vector<Vector2i> edges = get_selected_edges();
				select_edges(grow ? mesh->grow_edges(edges) : mesh->shrink_edges(edges));
			} else {
				select_faces(grow ? mesh->grow_faces(ids) : mesh->shrink_faces(ids));
			}
		} break;
		case OP_SELECT_LOOP: {
			if (tool == TOOL_VERTEX) {
				// Vertex loop: the edge loops through edges between selected vertices.
				Vector<Vector2i> r;
				for (const Vector2i &e : mesh->vertices_to_edges(ids, true)) {
					r.append_array(mesh->find_edge_loop(e));
				}
				select_vertices(mesh->edges_to_vertices(r));
			} else if (tool == TOOL_EDGE) {
				Vector<Vector2i> r;
				for (const Vector2i &e : get_selected_edges()) {
					r.append_array(mesh->find_edge_loop(e));
				}
				select_edges(_unique_sorted(r));
			} else if (faces_mode && !ids.is_empty()) {
				// The loop runs across the edge shared by two selected faces, or across the
				// first edge of a single selected face.
				Vector2i edge = mesh->get_face_edges(ids[0])[0];
				if (ids.size() > 1) {
					for (const Vector2i &e : mesh->get_face_edges(ids[0])) {
						if (mesh->get_edge_faces(e).has(ids[1])) {
							edge = e;
							break;
						}
					}
				}
				Vector<int> r = mesh->find_face_loop(edge);
				r.append_array(ids);
				select_faces(_unique_sorted(r));
			}
		} break;
		case OP_SELECT_RING: {
			if (tool == TOOL_EDGE) {
				Vector<Vector2i> r;
				for (const Vector2i &e : get_selected_edges()) {
					r.append_array(mesh->find_edge_ring(e));
				}
				select_edges(_unique_sorted(r));
			}
		} break;
		case OP_SELECT_CONNECTED: {
			if (tool == TOOL_VERTEX) {
				select_vertices(mesh->find_connected_vertices(ids, get_hidden_faces(node)));
			} else if (tool == TOOL_EDGE) {
				select_edges(mesh->vertices_to_edges(mesh->find_connected_vertices(get_selected_vertices(), get_hidden_faces(node)), true));
			} else {
				select_faces(mesh->find_connected_faces(ids, get_hidden_faces(node)));
			}
		} break;
		case OP_SELECT_BY_MATERIAL: {
			Vector<int> r;
			HashSet<int> mats;
			for (int f : get_selected_faces()) {
				int m = mesh->faces[f].material;
				if (!mats.has(m)) {
					mats.insert(m);
					r.append_array(mesh->find_faces_by_material(m));
				}
			}
			r = _unique_sorted(r);
			if (tool == TOOL_VERTEX) {
				select_vertices(mesh->faces_to_vertices(r));
			} else if (tool == TOOL_EDGE) {
				select_edges(mesh->faces_to_edges(r));
			} else {
				select_faces(r);
			}
		} break;
		case OP_SELECT_BY_NORMAL:
			select_faces_by_normal(get_selected_faces(), false);
			break;
		case OP_SELECT_SIMILAR:
		case OP_SELECT_BAD_FACES: {
			Vector<int> r = p_op == OP_SELECT_BAD_FACES ? mesh->find_bad_faces() : MappingSelection::find_similar_faces(mesh, get_selected_faces(), 0.01, get_hidden_faces(node), similar_normal->is_pressed(), similar_material->is_pressed());
			if (tool == TOOL_VERTEX) {
				select_vertices(mesh->faces_to_vertices(r));
			} else if (tool == TOOL_EDGE) {
				select_edges(mesh->faces_to_edges(r));
			} else {
				select_faces(r);
			}
			if (p_op == OP_SELECT_BAD_FACES && r.is_empty()) {
				status->set_text(TTR("No bad faces: every face is planar and has area."));
			}
		} break;
		case OP_SELECT_RIBS: {
			// s&box EdgeTool.SelectRibs replaces the selection with the ribs.
			Vector<Vector2i> ribs = mesh->find_edge_ribs(get_selected_edges());
			if (tool == TOOL_EDGE) {
				select_edges(ribs);
			} else if (tool == TOOL_VERTEX) {
				select_vertices(mesh->edges_to_vertices(ribs));
			}
		} break;
		case OP_SELECT_PATH:
			if (!select_path()) {
				status->set_text(TTR("Select two elements to select the shortest path between them."));
			}
			break;
		case OP_HIDE:
		case OP_ISOLATE: {
			HashSet<int> &hidden = hidden_faces[node->get_instance_id()];
			Vector<int> faces = get_selected_faces();
			if (p_op == OP_HIDE) {
				for (int f : faces) {
					hidden.insert(f);
				}
			} else {
				HashSet<int> keep;
				for (int f : faces) {
					keep.insert(f);
				}
				for (int f = 0; f < mesh->get_face_count(); f++) {
					if (!keep.has(f)) {
						hidden.insert(f);
					}
				}
			}
			update_hidden_faces(node);
			if (p_op == OP_HIDE) {
				set_selection_ids(node, Vector<int>());
			}
		} break;
		case OP_UNHIDE_ALL:
			hidden_faces.erase(node->get_instance_id());
			update_hidden_faces(node);
			update_overlays();
			break;
		default:
			break;
	}
}

// The reason a vertex path cannot be connected (s&box VertexTool.DescribeConnectFailure).
String MappingEditorPlugin::describe_connect_failure(PolygonMesh::ConnectVerticesResult p_result) {
	switch (p_result) {
		case PolygonMesh::CONNECT_ALREADY_CONNECTED:
			return TTR("The selected vertices are already connected by a path.");
		case PolygonMesh::CONNECT_INVALID_VERTICES:
			return TTR("Select at least two vertices.");
		case PolygonMesh::CONNECT_NO_SHARED_FACE:
			return TTR("There isn't a continuous face path between the selected vertices.");
		default:
			return TTR("The selected vertices can't be connected.");
	}
}

// Ported from s&box EdgeTool.SelectPath and FaceTool.TrySelectFacePath: the shortest path between
// the two selected elements, or from the one other selected element to p_target, is added to the
// selection.
bool MappingEditorPlugin::select_path(int p_target) {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || !is_element_mode() || node->get_polygon_mesh().is_null()) {
		return false;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Ref<EditorNode3DGizmo> g = get_gizmo(node);
	Vector<int> ordered = g.is_valid() ? g->get_subgizmo_selection() : Vector<int>();
	int from = -1;
	int to = -1;
	if (p_target < 0) {
		if (ordered.size() != 2) {
			return false;
		}
		from = ordered[0];
		to = ordered[1];
	} else {
		// The path starts at the last selected element other than the target (s&box FindShortestEdgePath
		// callers pick the last one, however many are selected).
		Vector<int> others = ordered;
		others.erase(p_target);
		if (others.is_empty()) {
			return false;
		}
		from = others[others.size() - 1];
		to = p_target;
	}
	Vector<int> path;
	switch (element_kind(tool)) {
		case MappingSelection::ELEMENT_VERTICES:
			path = mesh->find_shortest_vertex_path(from, to, get_hidden_faces(node));
			break;
		case MappingSelection::ELEMENT_EDGES: {
			Vector<Vector2i> edges = mesh->get_edges();
			if (from >= edges.size() || to >= edges.size()) {
				return false;
			}
			for (const Vector2i &e : mesh->find_shortest_edge_path(edges[from], edges[to], get_hidden_faces(node))) {
				path.push_back(edges.bsearch(e, true));
			}
		} break;
		case MappingSelection::ELEMENT_FACES:
			path = mesh->find_shortest_face_path(from, to, get_hidden_faces(node));
			break;
		default:
			break;
	}
	if (path.is_empty()) {
		return false;
	}
	Vector<int> ids = ordered;
	for (int id : path) {
		if (!ids.has(id)) {
			ids.push_back(id);
		}
	}
	set_selection_ids(node, ids);
	return true;
}

// Ported from s&box FaceTool.SelectFacesByNormal: from each seed face, the connected faces whose
// normal is within the Normal Angle.
void MappingEditorPlugin::select_faces_by_normal(const Vector<int> &p_seeds, bool p_add) {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null() || p_seeds.is_empty()) {
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	const HashSet<int> *hidden = get_hidden_faces(node);
	Vector<int> faces = p_add ? get_selected_faces() : Vector<int>();
	for (int seed : p_seeds) {
		for (int f : mesh->find_faces_by_normal(seed, normal_angle->get_value(), false, hidden)) {
			if (!faces.has(f)) {
				faces.push_back(f);
			}
		}
	}
	if (tool == TOOL_VERTEX) {
		select_vertices(mesh->faces_to_vertices(faces));
	} else if (tool == TOOL_EDGE) {
		select_edges(mesh->faces_to_edges(faces));
	} else {
		select_faces(faces);
	}
}

// ---------------------------------------------------------------------------
// Vertex, edge and face operations

void MappingEditorPlugin::run_mesh_operation(Operation p_op) {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null()) {
		status->set_text(TTR("Select a PolygonMeshInstance3D first."));
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Vector<int> verts = get_selected_vertices();
	Vector<Vector2i> edges = get_selected_edges();
	Vector<int> faces = get_selected_faces();
	if (is_element_mode() && get_selection_ids().is_empty() && p_op != OP_VERTEX_WELD) {
		status->set_text(TTR("Nothing is selected."));
		return;
	}
	real_t distance = op_distance->get_value();
	int segments = int(op_segments->get_value());
	int old_faces = mesh->get_face_count();
	Array before = mesh_state(mesh);
	bool ok = true;
	String name;
	String failure_reason; // Shown instead of the generic message when set.
	// Selection after the operation. Unset keeps the ids, empty clears them.
	enum { KEEP,
		CLEAR,
		VERTS,
		EDGES,
		FACES } after = KEEP;
	Vector<int> new_ids;
	Vector<Vector2i> new_edges;
	// The selection map keeps click order; its last id is the last clicked element.
	int last_selected = -1;
	if (Node3DEditorSelectedItem *se = EditorNode::get_singleton()->get_editor_selection()->get_node_editor_data<Node3DEditorSelectedItem>(node)) {
		for (const KeyValue<int, Transform3D> &E : se->subgizmos) {
			last_selected = E.key;
		}
	}
	Node3DEditor::get_singleton()->clear_subgizmo_selection(node);

	switch (p_op) {
		case OP_VERTEX_MERGE: {
			name = TTR("Merge Vertices");
			int v = mesh->merge_vertices(verts);
			ok = v >= 0;
			after = VERTS;
			if (ok) {
				new_ids.push_back(v);
			}
		} break;
		case OP_VERTEX_WELD:
			name = TTR("Weld Vertices");
			ok = mesh->weld_vertices(verts.is_empty() ? _range(mesh->get_vertex_count()) : verts, weld_distance->get_value()) > 0;
			after = CLEAR;
			break;
		case OP_VERTEX_CONNECT: {
			// One straight cut from vertex to vertex in click order, across the faces between them
			// (s&box VertexTool.Connect, "Connect Vertex Path").
			name = TTR("Connect Vertex Path");
			Vector<int> path = get_ordered_selection_ids();
			PolygonMesh::ConnectVerticesResult can = mesh->can_connect_vertex_path(path);
			ok = can == PolygonMesh::CONNECT_SUCCESS && mesh->connect_vertex_path(path);
			if (!ok) {
				failure_reason = describe_connect_failure(can);
			}
		} break;
		case OP_VERTEX_DISSOLVE:
			name = TTR("Dissolve Vertices");
			mesh->dissolve_vertices(verts);
			after = CLEAR;
			break;
		case OP_VERTEX_BEVEL:
			name = TTR("Bevel Vertices");
			ok = mesh->bevel_vertices(verts, distance, &new_ids);
			after = VERTS;
			break;
		case OP_VERTEX_SNAP_TO_GRID:
		case OP_FACE_SNAP_TO_GRID:
			name = TTR("Snap to Grid");
			mesh->snap_vertices(verts, get_grid_step());
			break;
		case OP_VERTEX_SNAP_TO_LAST: {
			name = TTR("Snap to Vertex");
			ok = verts.size() > 1 && last_selected >= 0 && last_selected < mesh->get_vertex_count();
			if (ok) {
				int target = last_selected;
				for (int v : verts) {
					mesh->vertices[v] = mesh->vertices[target];
				}
			}
		} break;
		case OP_VERTEX_WELD_UVS:
			name = TTR("Weld UVs");
			mesh->texture_average_vertex_uvs(verts);
			break;
		case OP_EDGE_SPLIT:
			name = TTR("Split Edges");
			new_ids = mesh->split_edges(edges, 1);
			ok = !new_ids.is_empty();
			after = CLEAR;
			break;
		case OP_EDGE_CONNECT:
			name = TTR("Connect Edges");
			ok = mesh->connect_edges(edges, &new_edges);
			after = EDGES;
			break;
		case OP_EDGE_COLLAPSE:
			name = TTR("Collapse Edges");
			mesh->collapse_edges(edges);
			after = CLEAR;
			break;
		case OP_EDGE_DISSOLVE:
			name = TTR("Dissolve Edges");
			mesh->dissolve_edges(edges);
			after = CLEAR;
			break;
		case OP_EDGE_SNAP_TO_EDGE:
			// s&box SnapEdgeToEdge: the first selected edge moves onto the second.
			name = TTR("Snap Edge to Edge");
			if (edges.size() != 2) {
				status->set_text(TTR("Select exactly two edges: the one to move, then the target."));
				return;
			}
			ok = mesh->snap_edge_to_edge(edges[0], edges[1]);
			break;
		case OP_EDGE_EXTEND:
			name = TTR("Extend Edges");
			ok = mesh->extend_edges(edges, distance, &new_edges);
			after = EDGES;
			break;
		case OP_EDGE_MERGE:
			name = TTR("Merge Edges");
			ok = edges.size() == 2 && mesh->merge_edges(edges[0], edges[1]);
			after = CLEAR;
			break;
		case OP_EDGE_FILL_HOLE: {
			name = TTR("Fill Hole");
			int filled = 0;
			for (const Vector2i &e : edges) {
				if (mesh->has_edge(e) && mesh->is_edge_open(e) && mesh->fill_hole(e) >= 0) {
					filled++;
				}
			}
			ok = filled > 0;
		} break;
		case OP_EDGE_ARCH:
			name = TTR("Arch Edges");
			ok = mesh->arch_edges(edges, distance, segments);
			after = CLEAR;
			break;
		case OP_EDGE_HARD:
		case OP_EDGE_SOFT:
		case OP_EDGE_DEFAULT:
			name = TTR("Set Edge Normals");
			mesh->set_edge_smoothing(edges, p_op == OP_EDGE_HARD ? PolygonMesh::EDGE_SMOOTHING_HARD : p_op == OP_EDGE_SOFT ? PolygonMesh::EDGE_SMOOTHING_SOFT
																														   : PolygonMesh::EDGE_SMOOTHING_DEFAULT);
			break;
		case OP_EDGE_DELETE:
		case OP_FACE_DELETE: {
			name = TTR("Delete Mapping Elements");
			Vector<int> remove = tool == TOOL_EDGE ? mesh->edges_to_faces(edges, false) : tool == TOOL_VERTEX ? mesh->vertices_to_faces(verts, false)
																											  : faces;
			ok = !remove.is_empty();
			mesh->remove_faces(remove);
			mesh->remove_unused_vertices();
			after = CLEAR;
		} break;
		case OP_FACE_EXTRUDE:
			name = TTR("Extrude Faces");
			ok = mesh->extrude_faces(faces, distance);
			after = FACES;
			new_ids = faces;
			break;
		case OP_FACE_INSET:
			name = TTR("Inset Faces");
			ok = mesh->inset_faces(faces, distance, false);
			after = FACES;
			new_ids = faces;
			break;
		case OP_FACE_DETACH:
			name = TTR("Detach Faces");
			mesh->detach_faces(faces, &new_ids);
			after = FACES;
			if (new_ids.is_empty()) {
				new_ids = faces;
			}
			break;
		case OP_FACE_COMBINE: {
			name = TTR("Combine Faces");
			int f = mesh->combine_faces(faces);
			ok = f >= 0;
			after = FACES;
			if (ok) {
				new_ids.push_back(f);
			}
		} break;
		case OP_FACE_COLLAPSE:
			name = TTR("Collapse Faces");
			mesh->collapse_faces(faces);
			after = CLEAR;
			break;
		case OP_FACE_FLIP:
			name = TTR("Flip Faces");
			mesh->flip_faces(faces);
			break;
		case OP_FACE_TRIANGULATE:
			name = TTR("Triangulate Faces");
			mesh->triangulate_faces(faces);
			after = CLEAR;
			break;
		case OP_FACE_QUAD_SLICE:
			name = TTR("Quad Slice");
			mesh->quad_slice_faces(faces, int(slice_x->get_value()), int(slice_y->get_value()), &new_ids);
			after = FACES;
			break;
		case OP_FACE_SUBDIVIDE:
		case OP_FACE_SMOOTH:
			name = TTR("Subdivide Faces");
			mesh->subdivide_faces(faces, p_op == OP_FACE_SMOOTH);
			after = CLEAR;
			break;
		case OP_FACE_THICKEN:
			name = TTR("Thicken Faces");
			ok = mesh->thicken_faces(faces, distance);
			after = CLEAR;
			break;
		case OP_FACE_DUPLICATE:
			name = TTR("Duplicate Faces");
			mesh->duplicate_faces(faces, Vector3(), &new_ids);
			after = FACES;
			break;
		default:
			return;
	}
	if (!ok) {
		restore_state(mesh, before);
		status->set_text(failure_reason.is_empty() ? vformat(TTR("%s: nothing to do for this selection."), name) : failure_reason);
		return;
	}
	if (mesh->get_face_count() != old_faces) {
		// Face ids moved; hidden faces no longer match.
		hidden_faces.erase(node->get_instance_id());
		update_hidden_faces(node);
	}
	mesh->changed();
	commit_mesh_change(node, before, name);
	// Restore or replace the element selection in the current mode.
	switch (after) {
		case KEEP:
			if (tool == TOOL_VERTEX) {
				select_vertices(verts);
			} else if (tool == TOOL_EDGE) {
				Vector<Vector2i> valid;
				for (const Vector2i &e : edges) {
					if (mesh->has_edge(e)) {
						valid.push_back(e);
					}
				}
				select_edges(valid);
			} else if (tool == TOOL_FACE || tool == TOOL_TEXTURE) {
				select_faces(faces);
			}
			break;
		case VERTS:
			if (tool == TOOL_VERTEX) {
				select_vertices(new_ids);
			}
			break;
		case EDGES:
			if (tool == TOOL_EDGE) {
				select_edges(new_edges);
			}
			break;
		case FACES:
			if (tool == TOOL_FACE || tool == TOOL_TEXTURE) {
				select_faces(new_ids);
			}
			break;
		case CLEAR:
			break;
	}
}

// ---------------------------------------------------------------------------
// Texture

void MappingEditorPlugin::run_texture_operation(Operation p_op) {
	Ref<Material> material = active_material->get_edited_resource();
	if (p_op == OP_REPLACE_MATERIAL) {
		Ref<Material> with = replace_material->get_edited_resource();
		Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
		if (!root || material.is_null()) {
			status->set_text(TTR("Choose the material to find (active material) and its replacement."));
			return;
		}
		EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
		ur->create_action(TTR("Replace Mapping Material"), UndoRedo::MERGE_DISABLE, root);
		int replaced = 0;
		LocalVector<Node *> stack;
		stack.push_back(root);
		while (!stack.is_empty()) {
			Node *n = stack[stack.size() - 1];
			stack.remove_at(stack.size() - 1);
			for (int i = 0; i < n->get_child_count(); i++) {
				stack.push_back(n->get_child(i));
			}
			PolygonMeshInstance3D *m = Object::cast_to<PolygonMeshInstance3D>(n);
			if (!m || m->get_polygon_mesh().is_null()) {
				continue;
			}
			Ref<PolygonMesh> mesh = m->get_polygon_mesh();
			Vector<Ref<Material>> mats = mesh->get_material_list();
			bool changed = false;
			for (int i = 0; i < mats.size(); i++) {
				if (mats[i] == material) {
					mats.write[i] = with;
					changed = true;
				}
			}
			if (changed) {
				Array old_mats = mesh_state(mesh)[0];
				TypedArray<Material> new_mats;
				for (const Ref<Material> &mat : mats) {
					new_mats.push_back(mat);
				}
				ur->add_do_method(mesh.ptr(), "set_materials", new_mats);
				ur->add_undo_method(mesh.ptr(), "set_materials", old_mats);
				replaced++;
			}
		}
		ur->commit_action();
		status->set_text(vformat(TTR("Replaced the material on %d meshes."), replaced));
		return;
	}

	// Object mode applies to every face of every selected mesh.
	Vector<PolygonMeshInstance3D *> nodes;
	if (tool == TOOL_OBJECT) {
		nodes = get_selected_meshes();
	} else if (get_edited()) {
		nodes.push_back(get_edited());
	}
	if (nodes.is_empty()) {
		status->set_text(TTR("Select a PolygonMeshInstance3D first."));
		return;
	}
	// Gather the faces first, so that no empty undo action is ever committed.
	struct Work {
		PolygonMeshInstance3D *node = nullptr;
		Ref<PolygonMesh> mesh;
		Vector<int> faces;
	};
	Vector<Work> work;
	for (PolygonMeshInstance3D *node : nodes) {
		Work w;
		w.node = node;
		w.mesh = node->get_polygon_mesh();
		if (w.mesh.is_null()) {
			continue;
		}
		w.faces = tool == TOOL_OBJECT ? _range(w.mesh->get_face_count()) : get_selected_faces();
		if (!w.faces.is_empty()) {
			work.push_back(w);
		}
	}
	if (work.is_empty()) {
		status->set_text(TTR("Select faces first."));
		return;
	}
	if (p_op == OP_TEXTURE_PICK) {
		// Picking only changes the active material, which is not part of the scene: no undo action.
		active_material->set_edited_resource(work[0].mesh->get_face_material(work[0].faces[0]));
		update_texture_fields();
		return;
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	String name;
	switch (p_op) {
		case OP_TEXTURE_APPLY:
			name = TTR("Apply Material");
			break;
		case OP_TEXTURE_FIT:
			name = TTR("Fit Texture");
			break;
		default:
			name = TTR("Edit Texture Alignment");
			break;
	}
	ur->create_action(name, UndoRedo::MERGE_DISABLE, work[0].node);
	for (const Work &w : work) {
		PolygonMeshInstance3D *node = w.node;
		Ref<PolygonMesh> mesh = w.mesh;
		const Vector<int> &faces = w.faces;
		Array before = mesh_state(mesh);
		Transform3D xform = node->get_global_transform();
		bool as_group = treat_as_one->is_pressed();
		switch (p_op) {
			case OP_TEXTURE_APPLY:
				mesh->set_face_material(faces, material);
				break;
			case OP_TEXTURE_ALIGN_WORLD:
				mesh->texture_align_to_grid(faces, xform);
				break;
			case OP_TEXTURE_ALIGN_FACE:
				mesh->texture_align_to_face(faces, xform);
				break;
			case OP_TEXTURE_ALIGN_VIEW: {
				Camera3D *camera = Object::cast_to<Camera3D>(ObjectDB::get_instance(mouse_camera));
				if (!camera) {
					camera = Node3DEditor::get_singleton()->get_editor_viewport(0)->get_camera_3d();
				}
				Basis to_local = xform.basis.inverse();
				Basis cam = camera->get_global_transform().basis;
				for (int f : faces) {
					PolygonMesh::TextureParameters p = mesh->get_face_texture_parameters(f);
					p.u_axis = to_local.xform(cam.get_column(0)).normalized();
					p.v_axis = to_local.xform(-cam.get_column(1)).normalized();
					mesh->set_face_texture_parameters(f, p);
				}
			} break;
			case OP_TEXTURE_FIT:
				mesh->texture_fit(faces, Vector2(fit_repeat_u->get_value(), fit_repeat_v->get_value()), as_group);
				break;
			case OP_TEXTURE_JUSTIFY_LEFT:
				mesh->texture_justify(faces, PolygonMesh::TEXTURE_JUSTIFY_LEFT, as_group);
				break;
			case OP_TEXTURE_JUSTIFY_RIGHT:
				mesh->texture_justify(faces, PolygonMesh::TEXTURE_JUSTIFY_RIGHT, as_group);
				break;
			case OP_TEXTURE_JUSTIFY_TOP:
				mesh->texture_justify(faces, PolygonMesh::TEXTURE_JUSTIFY_TOP, as_group);
				break;
			case OP_TEXTURE_JUSTIFY_BOTTOM:
				mesh->texture_justify(faces, PolygonMesh::TEXTURE_JUSTIFY_BOTTOM, as_group);
				break;
			case OP_TEXTURE_JUSTIFY_CENTER:
				mesh->texture_justify(faces, PolygonMesh::TEXTURE_JUSTIFY_CENTER, as_group);
				break;
			case OP_TEXTURE_SET_PARAMETERS: {
				for (int f : faces) {
					PolygonMesh::TextureParameters p = mesh->get_face_texture_parameters(f);
					p.scale = Vector2(tex_scale_u->get_value(), tex_scale_v->get_value());
					p.offset = Vector2(tex_offset_u->get_value(), tex_offset_v->get_value());
					mesh->set_face_texture_parameters(f, p);
				}
				if (!Math::is_zero_approx(tex_rotation->get_value())) {
					mesh->texture_rotate(faces, tex_rotation->get_value());
				}
			} break;
			case OP_TEXTURE_SHIFT_LEFT:
				mesh->texture_shift(faces, Vector2(-tex_shift_step->get_value(), 0));
				break;
			case OP_TEXTURE_SHIFT_RIGHT:
				mesh->texture_shift(faces, Vector2(tex_shift_step->get_value(), 0));
				break;
			case OP_TEXTURE_SHIFT_UP:
				mesh->texture_shift(faces, Vector2(0, -tex_shift_step->get_value()));
				break;
			case OP_TEXTURE_SHIFT_DOWN:
				mesh->texture_shift(faces, Vector2(0, tex_shift_step->get_value()));
				break;
			case OP_TEXTURE_ROTATE_CW:
				mesh->texture_rotate(faces, tex_rotate_step->get_value());
				break;
			case OP_TEXTURE_ROTATE_CCW:
				mesh->texture_rotate(faces, -tex_rotate_step->get_value());
				break;
			case OP_TEXTURE_WRAP: {
				for (int i = 0; i < faces.size(); i++) {
					// Faces later in the selection wrap from faces already processed.
					mesh->texture_wrap_from_neighbor(faces[i], faces.slice(i + 1));
				}
			} break;
			case OP_TEXTURE_HOTSPOT: {
				// s&box ApplyMaterialByHotspot: with "use active material" the faces take the active
				// material and its rectangles, otherwise each face keeps its material and uses that
				// material's rectangles.
				bool allow_rotation = hotspot_rotation->is_pressed();
				if (hotspot_use_active->is_pressed() && material.is_valid()) {
					mesh->set_face_material(faces, material);
					mesh->texture_apply_hotspot(faces, get_hotspot_rects(material), allow_rotation);
				} else {
					HashMap<int, Vector<int>> by_material;
					for (int f : faces) {
						by_material[mesh->faces[f].material].push_back(f);
					}
					for (const KeyValue<int, Vector<int>> &kv : by_material) {
						mesh->texture_apply_hotspot(kv.value, get_hotspot_rects(mesh->get_material(kv.key)), allow_rotation);
					}
				}
			} break;
			case OP_TEXTURE_SCALE_U_UP:
				mesh->texture_scale_by(faces, Vector2(2, 1));
				break;
			case OP_TEXTURE_SCALE_U_DOWN:
				mesh->texture_scale_by(faces, Vector2(0.5, 1));
				break;
			case OP_TEXTURE_SCALE_V_UP:
				mesh->texture_scale_by(faces, Vector2(1, 2));
				break;
			case OP_TEXTURE_SCALE_V_DOWN:
				mesh->texture_scale_by(faces, Vector2(1, 0.5));
				break;
			case OP_TEXTURE_GENERATE:
				mesh->texture_generate_uvs(faces);
				break;
			default:
				break;
		}
		mesh->changed();
		Array after = mesh_state(mesh);
		ur->add_do_method(mesh.ptr(), "set_materials", after[0]);
		ur->add_do_method(mesh.ptr(), "set_data", after[1]);
		ur->add_undo_method(mesh.ptr(), "set_materials", before[0]);
		ur->add_undo_method(mesh.ptr(), "set_data", before[1]);
	}
	ur->commit_action(false);
	update_texture_fields();
	update_overlays();
}

// ---------------------------------------------------------------------------
// Object

static void _add_node_undoable(EditorUndoRedoManager *p_ur, Node *p_parent, Node *p_node, int p_index) {
	Node *owner = EditorInterface::get_singleton()->get_edited_scene_root();
	p_ur->add_do_method(p_parent, "add_child", p_node, true);
	if (p_index >= 0) {
		p_ur->add_do_method(p_parent, "move_child", p_node, p_index);
	}
	LocalVector<Node *> stack;
	stack.push_back(p_node);
	while (!stack.is_empty()) {
		Node *n = stack[stack.size() - 1];
		stack.remove_at(stack.size() - 1);
		p_ur->add_do_method(n, "set_owner", owner);
		for (int i = 0; i < n->get_child_count(); i++) {
			stack.push_back(n->get_child(i));
		}
	}
	p_ur->add_do_reference(p_node);
	p_ur->add_undo_method(p_parent, "remove_child", p_node);
}

static void _remove_node_undoable(EditorUndoRedoManager *p_ur, Node *p_node) {
	Node *parent = p_node->get_parent();
	p_ur->add_do_method(parent, "remove_child", p_node);
	p_ur->add_undo_method(parent, "add_child", p_node, true);
	p_ur->add_undo_method(parent, "move_child", p_node, p_node->get_index());
	p_ur->add_undo_method(p_node, "set_owner", p_node->get_owner());
	p_ur->add_undo_reference(p_node);
}

static PolygonMeshInstance3D *_make_sibling(PolygonMeshInstance3D *p_source, const Ref<PolygonMesh> &p_mesh, const String &p_name) {
	PolygonMeshInstance3D *n = memnew(PolygonMeshInstance3D);
	n->set_name(p_name);
	n->set_transform(p_source->get_transform());
	n->set_polygon_mesh(p_mesh);
	n->set_default_material(p_source->get_default_material());
	n->set_collision_type(p_source->get_collision_type());
	return n;
}

void MappingEditorPlugin::convert_selected() {
	MeshInstance3D *mi = get_convertible();
	if (!mi || !mi->is_inside_tree()) {
		return;
	}
	Ref<Mesh> source = mi->get_mesh();
	Ref<PolygonMesh> mesh = PolygonMesh::has_legacy_mapping_meta(source) ? PolygonMesh::create_from_legacy_mapping_mesh(source) : PolygonMesh::create_from_mesh(source, true);
	if (mesh.is_null() || mesh->get_face_count() == 0) {
		status->set_text(TTR("This mesh has no triangles to convert."));
		return;
	}
	// Surface override materials become face materials.
	for (int s = 0; s < mi->get_surface_override_material_count(); s++) {
		Ref<Material> m = mi->get_surface_override_material(s);
		if (m.is_valid() && s < mesh->get_material_count()) {
			Vector<Ref<Material>> mats = mesh->get_material_list();
			mats.write[s] = m;
			mesh->set_materials(mats);
		}
	}
	PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
	node->set_polygon_mesh(mesh);
	SceneTreeDock::get_singleton()->replace_node(mi, node);
	// Properties copied from the MeshInstance3D must not override the baked mesh.
	for (int s = 0; s < node->get_surface_override_material_count(); s++) {
		node->set_surface_override_material(s, Ref<Material>());
	}
	node->rebuild();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	selection->add_node(node);
}

// Ported from s&box ViewportTools.WorkPlane / WorkPlane.TryPickSurface: the plane through the
// selected face's center along its normal becomes the construction plane.
void MappingEditorPlugin::set_work_plane_from_face() {
	PolygonMeshInstance3D *node = get_edited();
	if (!node || node->get_polygon_mesh().is_null() || !is_element_mode()) {
		status->set_text(TTR("Select a face to set the work plane from."));
		return;
	}
	Vector<int> faces = get_selected_faces();
	if (faces.is_empty()) {
		status->set_text(TTR("Select a face to set the work plane from."));
		return;
	}
	Ref<PolygonMesh> mesh = node->get_polygon_mesh();
	Transform3D t = node->get_global_transform();
	int face = faces[faces.size() - 1];
	Vector3 center;
	const LocalVector<PolygonMesh::Corner> &cs = mesh->faces[face].corners;
	for (const PolygonMesh::Corner &c : cs) {
		center += mesh->vertices[c.vertex];
	}
	center /= MAX(1, int(cs.size()));
	Vector3 normal = t.basis.xform(mesh->get_face_normal(face)).normalized();
	if (normal == Vector3()) {
		return;
	}
	// The basis keeps X near the world X axis, like the polygon and wall tools do.
	Vector3 x = Math::abs(normal.x) < 0.9 ? Vector3(1, 0, 0) : Vector3(0, 0, 1);
	x = (x - normal * x.dot(normal)).normalized();
	Basis basis;
	basis.set_column(0, x);
	basis.set_column(1, normal);
	basis.set_column(2, x.cross(normal));
	work_plane = Transform3D(basis, t.xform(center));
	work_plane_active = !normal.is_equal_approx(Vector3(0, 1, 0)) || !Math::is_zero_approx(work_plane.origin.y);
	status->set_text(work_plane_active ? TTR("Work plane set from the selected face. Drawing tools place points on it.") : TTR("The face lies on the ground plane."));
	update_overlays();
}

void MappingEditorPlugin::reset_work_plane() {
	work_plane = Transform3D();
	work_plane_active = false;
	status->set_text(TTR("Work plane reset to the ground."));
	update_overlays();
}

void MappingEditorPlugin::export_selected_meshes() {
	if (get_selected_meshes().is_empty()) {
		status->set_text(TTR("Select a PolygonMeshInstance3D first."));
		return;
	}
	if (!export_dialog) {
		export_dialog = memnew(EditorFileDialog);
		export_dialog->set_file_mode(EditorFileDialog::FILE_MODE_SAVE_FILE);
		export_dialog->set_access(EditorFileDialog::ACCESS_FILESYSTEM);
		export_dialog->add_filter("*.glb", "glTF Binary");
		export_dialog->add_filter("*.gltf", "glTF Text");
		export_dialog->add_filter("*.obj", "Wavefront OBJ");
		export_dialog->set_title(TTR("Export Selected Meshes"));
		export_dialog->connect("file_selected", callable_mp(this, &MappingEditorPlugin::_export_file_selected));
		EditorNode::get_singleton()->get_gui_base()->add_child(export_dialog);
	}
	export_dialog->popup_file_dialog();
}

// Ported in spirit from s&box MeshExportDialog: the selected meshes, in world space, to one file.
void MappingEditorPlugin::_export_file_selected(const String &p_path) {
	Vector<Ref<PolygonMesh>> meshes;
	Vector<String> names;
	Vector<Transform3D> transforms;
	for (PolygonMeshInstance3D *n : get_selected_meshes()) {
		if (n->get_polygon_mesh().is_valid()) {
			meshes.push_back(n->get_polygon_mesh());
			names.push_back(n->get_name());
			transforms.push_back(n->is_inside_tree() ? n->get_global_transform() : n->get_transform());
		}
	}
	String extension = p_path.get_extension().to_lower();
	if (extension == "obj") {
		Ref<FileAccess> f = FileAccess::open(p_path, FileAccess::WRITE);
		if (f.is_null()) {
			status->set_text(vformat(TTR("Could not write %s."), p_path));
			return;
		}
		f->store_string(PolygonMesh::export_obj(meshes, names, transforms));
	} else if (extension == "glb" || extension == "gltf") {
		Error err = MappingExchange::export_gltf(meshes, names, transforms, p_path);
		if (err != OK) {
			status->set_text(vformat(TTR("Could not write %s."), p_path));
			return;
		}
	} else {
		status->set_text(TTR("Export to .glb, .gltf or .obj."));
		return;
	}
	status->set_text(vformat(TTR("Exported %d mesh(es) to %s."), meshes.size(), p_path));
}

void MappingEditorPlugin::import_meshes() {
	if (!EditorInterface::get_singleton()->get_edited_scene_root()) {
		status->set_text(TTR("Open a scene to import meshes into."));
		return;
	}
	if (!import_dialog) {
		import_dialog = memnew(EditorFileDialog);
		import_dialog->set_file_mode(EditorFileDialog::FILE_MODE_OPEN_FILE);
		import_dialog->set_access(EditorFileDialog::ACCESS_FILESYSTEM);
		for (const String &e : MappingExchange::get_import_extensions()) {
			import_dialog->add_filter("*." + e);
		}
		import_dialog->set_title(TTR("Import Mesh as Polygon Mesh"));
		import_dialog->connect("file_selected", callable_mp(this, &MappingEditorPlugin::_import_file_selected));
		EditorNode::get_singleton()->get_gui_base()->add_child(import_dialog);
	}
	import_dialog->popup_file_dialog();
}

// Every mesh in the file becomes a PolygonMeshInstance3D under the edited scene's root, in one undo step.
void MappingEditorPlugin::_import_file_selected(const String &p_path) {
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	Vector<MappingExchange::ImportedMesh> imported;
	if (!root || MappingExchange::import_file(p_path, imported) != OK || imported.is_empty()) {
		status->set_text(vformat(TTR("No meshes could be imported from %s."), p_path));
		return;
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Import Polygon Meshes"), UndoRedo::MERGE_DISABLE, root);
	Vector<PolygonMeshInstance3D *> nodes;
	for (const MappingExchange::ImportedMesh &m : imported) {
		PolygonMeshInstance3D *node = memnew(PolygonMeshInstance3D);
		node->set_name(m.name);
		node->set_transform(m.transform);
		node->set_polygon_mesh(m.mesh);
		_add_node_undoable(ur, root, node, -1);
		nodes.push_back(node);
	}
	ur->commit_action();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	for (PolygonMeshInstance3D *node : nodes) {
		selection->add_node(node);
	}
	status->set_text(vformat(TTR("Imported %d mesh(es) from %s."), imported.size(), p_path));
}

// ---------------------------------------------------------------------------
// Map analysis

static void _collect_scene_meshes(Node *p_node, Vector<PolygonMeshInstance3D *> &r_meshes) {
	PolygonMeshInstance3D *mesh = Object::cast_to<PolygonMeshInstance3D>(p_node);
	if (mesh && mesh->get_polygon_mesh().is_valid()) {
		r_meshes.push_back(mesh);
	}
	for (int i = 0; i < p_node->get_child_count(); i++) {
		_collect_scene_meshes(p_node->get_child(i), r_meshes);
	}
}

// The meshes of the edited scene as the analysis sees them. With p_visible_only, meshes that are not drawn in
// the game (hidden nodes, clip and trigger brushes) are left out: they neither hide a face nor get painted.
Vector<MappingAnalysis::Source> MappingEditorPlugin::get_analysis_sources(Vector<PolygonMeshInstance3D *> *r_nodes, bool p_visible_only) const {
	Vector<PolygonMeshInstance3D *> nodes;
	if (Node *root = EditorInterface::get_singleton()->get_edited_scene_root()) {
		_collect_scene_meshes(root, nodes);
	}
	Vector<MappingAnalysis::Source> sources;
	Vector<PolygonMeshInstance3D *> kept;
	for (PolygonMeshInstance3D *n : nodes) {
		if (p_visible_only && (n->is_hide_in_game() || !n->is_visible_in_tree())) {
			continue;
		}
		kept.push_back(n);
		sources.push_back({ n->get_name(), n->get_polygon_mesh(), n->is_inside_tree() ? n->get_global_transform() : n->get_transform() });
	}
	if (r_nodes) {
		*r_nodes = kept;
	}
	return sources;
}

void MappingEditorPlugin::analyze_map() {
	analysis_report->set_text(MappingAnalysis::analyze(get_analysis_sources()).to_text());
}

// Ported from s&box hammer_find_hidden_faces: reports the faces buried in or pressed against solid
// geometry, and with p_paint gives them the nodraw material in one undo step.
int MappingEditorPlugin::find_hidden_faces(bool p_paint) {
	Vector<PolygonMeshInstance3D *> nodes;
	Vector<MappingAnalysis::Source> sources = get_analysis_sources(&nodes, true);
	Vector<Vector<int>> hidden = MappingAnalysis::find_hidden_faces(sources);
	// Nodes sharing one mesh resource are painted together: a face counts only when every placement hides it.
	for (int i = 0; i < nodes.size(); i++) {
		for (int j = 0; j < nodes.size(); j++) {
			if (j != i && nodes[j]->get_polygon_mesh() == nodes[i]->get_polygon_mesh()) {
				Vector<int> both;
				for (int f : hidden[i]) {
					if (hidden[j].has(f)) {
						both.push_back(f);
					}
				}
				hidden.write[i] = both;
			}
		}
	}
	HashSet<Ref<PolygonMesh>> painted;
	int count = 0;
	String text;
	for (int i = 0; i < nodes.size(); i++) {
		count += hidden[i].size();
		if (!hidden[i].is_empty()) {
			text += vformat("  %s: %d faces\n", nodes[i]->get_name(), hidden[i].size());
		}
	}
	if (p_paint && count > 0) {
		EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
		ur->create_action(TTR("Nodraw Hidden Faces"), UndoRedo::MERGE_DISABLE, nodes[0]);
		Ref<Material> nodraw = PolygonMesh::create_nodraw_material();
		for (int i = 0; i < nodes.size(); i++) {
			Ref<PolygonMesh> mesh = nodes[i]->get_polygon_mesh();
			if (hidden[i].is_empty() || painted.has(mesh)) {
				continue;
			}
			painted.insert(mesh);
			Array before = mesh_state(mesh);
			mesh->set_face_material(hidden[i], nodraw);
			mesh->changed();
			Array after = mesh_state(mesh);
			ur->add_do_method(mesh.ptr(), "set_materials", after[0]);
			ur->add_do_method(mesh.ptr(), "set_data", after[1]);
			ur->add_undo_method(mesh.ptr(), "set_materials", before[0]);
			ur->add_undo_method(mesh.ptr(), "set_data", before[1]);
		}
		ur->commit_action(false);
	}
	analysis_report->set_text(vformat(p_paint ? TTR("%d hidden faces painted nodraw.\n%s") : TTR("%d hidden faces.\n%s"), count, text));
	return count;
}

// ---------------------------------------------------------------------------
// Decals

EditorPlugin::AfterGUIInput MappingEditorPlugin::decal_input(Camera3D *p_camera, const Ref<InputEvent> &p_event) {
	Ref<InputEventMouseButton> mb = p_event;
	if (mb.is_null() || !mb->is_pressed() || mb->get_button_index() != MouseButton::LEFT) {
		return AFTER_GUI_INPUT_PASS;
	}
	int face = -1;
	Vector3 hit;
	PolygonMeshInstance3D *node = pick_mesh(p_camera, mb->get_position(), &face, &hit);
	Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
	if (!node || face < 0 || !root) {
		status->set_text(TTR("Click a face to place the decal on."));
		return AFTER_GUI_INPUT_STOP;
	}
	MappingDecal::Plan plan = MappingDecal::plan(node->get_polygon_mesh(), face, node->get_global_transform(), hit, decal_size->get_value(), decal_depth->get_value(), decal_fit->is_pressed());
	Decal *decal = memnew(Decal);
	decal->set_name("Decal");
	decal->set_size(plan.size);
	// The albedo comes from the active material, when it has one.
	Ref<BaseMaterial3D> material = get_active_material();
	if (material.is_valid()) {
		decal->set_texture(Decal::TEXTURE_ALBEDO, material->get_texture(BaseMaterial3D::TEXTURE_ALBEDO));
	}
	Node3D *parent = Object::cast_to<Node3D>(root);
	decal->set_transform(parent ? parent->get_global_transform().affine_inverse() * plan.transform : plan.transform);
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Place Decal"), UndoRedo::MERGE_DISABLE, root);
	_add_node_undoable(ur, root, decal, -1);
	ur->commit_action();
	EditorSelection *selection = EditorNode::get_singleton()->get_editor_selection();
	selection->clear();
	selection->add_node(decal);
	return AFTER_GUI_INPUT_STOP;
}

void MappingEditorPlugin::run_object_operation(Operation p_op) {
	if (p_op == OP_OBJECT_CONVERT) {
		convert_selected();
		return;
	}
	Vector<PolygonMeshInstance3D *> nodes = get_selected_meshes();
	if (p_op == OP_FACE_EXTRACT && get_edited()) {
		nodes = { get_edited() };
	}
	if (nodes.is_empty()) {
		status->set_text(TTR("Select a PolygonMeshInstance3D first."));
		return;
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	auto record = [&](PolygonMeshInstance3D *p_node, const Array &p_before) {
		Ref<PolygonMesh> mesh = p_node->get_polygon_mesh();
		mesh->changed();
		Array after = mesh_state(mesh);
		ur->add_do_method(mesh.ptr(), "set_materials", after[0]);
		ur->add_do_method(mesh.ptr(), "set_data", after[1]);
		ur->add_undo_method(mesh.ptr(), "set_materials", p_before[0]);
		ur->add_undo_method(mesh.ptr(), "set_data", p_before[1]);
	};

	switch (p_op) {
		case OP_OBJECT_FLIP:
		case OP_OBJECT_MIRROR_X:
		case OP_OBJECT_MIRROR_Y:
		case OP_OBJECT_MIRROR_Z:
		case OP_OBJECT_CLEANUP: {
			ur->create_action(TTR("Edit Mapping Meshes"), UndoRedo::MERGE_DISABLE, nodes[0]);
			for (PolygonMeshInstance3D *n : nodes) {
				Ref<PolygonMesh> mesh = n->get_polygon_mesh();
				Array before = mesh_state(mesh);
				if (p_op == OP_OBJECT_FLIP) {
					mesh->flip_all_faces();
				} else if (p_op == OP_OBJECT_CLEANUP) {
					mesh->remove_bad_geometry();
					mesh->cleanup_unused_materials();
				} else {
					Vector3 normal;
					normal[p_op - OP_OBJECT_MIRROR_X] = 1;
					mesh->mirror(Plane(normal, 0), false);
				}
				record(n, before);
			}
			ur->commit_action(false);
		} break;
		case OP_OBJECT_CENTER_ORIGIN:
		case OP_OBJECT_SET_ORIGIN_TO_PIVOT:
		case OP_OBJECT_BAKE_SCALE: {
			Vector3 pivot_world = get_pivot_position();
			ur->create_action(p_op == OP_OBJECT_CENTER_ORIGIN ? TTR("Center Mapping Origin") : p_op == OP_OBJECT_SET_ORIGIN_TO_PIVOT ? TTR("Set Mapping Origin To Pivot")
																																	: TTR("Bake Mapping Scale"),
					UndoRedo::MERGE_DISABLE, nodes[0]);
			for (PolygonMeshInstance3D *n : nodes) {
				Ref<PolygonMesh> mesh = n->get_polygon_mesh();
				Array before = mesh_state(mesh);
				Transform3D old_xform = n->get_transform();
				Transform3D new_xform = old_xform;
				if (p_op != OP_OBJECT_BAKE_SCALE) {
					Vector3 c = p_op == OP_OBJECT_CENTER_ORIGIN ? mesh->get_aabb().get_center() : n->get_global_transform().affine_inverse().xform(pivot_world);
					mesh->apply_transform(Transform3D(Basis(), -c), true);
					new_xform.origin = old_xform.xform(c);
				} else {
					mesh->apply_transform(Transform3D(old_xform.basis, Vector3()), true);
					new_xform.basis = Basis();
				}
				record(n, before);
				ur->add_do_method(n, "set_transform", new_xform);
				ur->add_undo_method(n, "set_transform", old_xform);
			}
			ur->add_do_method(this, "_sync_pivot_nodes");
			ur->add_undo_method(this, "_sync_pivot_nodes");
			ur->commit_action();
		} break;
		case OP_OBJECT_MERGE: {
			if (nodes.size() < 2) {
				status->set_text(TTR("Select two or more mapping meshes to merge."));
				return;
			}
			PolygonMeshInstance3D *target = nodes[0];
			Ref<PolygonMesh> mesh = target->get_polygon_mesh();
			Array before = mesh_state(mesh);
			Transform3D inv = target->get_global_transform().affine_inverse();
			ur->create_action(TTR("Merge Mapping Meshes"), UndoRedo::MERGE_DISABLE, target);
			for (int i = 1; i < nodes.size(); i++) {
				mesh->merge_mesh(nodes[i]->get_polygon_mesh(), inv * nodes[i]->get_global_transform());
				_remove_node_undoable(ur, nodes[i]);
			}
			record(target, before);
			ur->commit_action();
		} break;
		case OP_OBJECT_UNION:
		case OP_OBJECT_SUBTRACT:
		case OP_OBJECT_INTERSECT: {
			if (nodes.size() != 2) {
				status->set_text(TTR("Select exactly two mapping meshes. The second one is the cutter."));
				return;
			}
			PolygonMeshInstance3D *target = nodes[0];
			Ref<PolygonMesh> mesh = target->get_polygon_mesh();
			Array before = mesh_state(mesh);
			PolygonMesh::BooleanOperation op = p_op == OP_OBJECT_UNION ? PolygonMesh::BOOLEAN_UNION : p_op == OP_OBJECT_SUBTRACT ? PolygonMesh::BOOLEAN_SUBTRACT
																																 : PolygonMesh::BOOLEAN_INTERSECT;
			if (!mesh->boolean(nodes[1]->get_polygon_mesh(), target->get_global_transform().affine_inverse() * nodes[1]->get_global_transform(), op)) {
				restore_state(mesh, before);
				status->set_text(TTR("The boolean failed. Both meshes must be closed."));
				return;
			}
			ur->create_action(TTR("Mapping Boolean"), UndoRedo::MERGE_DISABLE, target);
			record(target, before);
			_remove_node_undoable(ur, nodes[1]);
			ur->commit_action();
		} break;
		case OP_OBJECT_SEPARATE: {
			ur->create_action(TTR("Separate Mapping Islands"), UndoRedo::MERGE_DISABLE, nodes[0]);
			for (PolygonMeshInstance3D *n : nodes) {
				TypedArray<PolygonMesh> islands = n->get_polygon_mesh()->separate_islands();
				if (islands.size() < 2) {
					continue;
				}
				Ref<PolygonMesh> mesh = n->get_polygon_mesh();
				Array before = mesh_state(mesh);
				mesh->copy_mesh_from(islands[0]);
				record(n, before);
				for (int i = 1; i < islands.size(); i++) {
					_add_node_undoable(ur, n->get_parent(), _make_sibling(n, islands[i], String(n->get_name()) + itos(i + 1)), n->get_index() + i);
				}
			}
			ur->commit_action();
		} break;
		case OP_FACE_EXTRACT: {
			PolygonMeshInstance3D *n = nodes[0];
			Vector<int> faces = get_selected_faces();
			if (faces.is_empty()) {
				return;
			}
			Ref<PolygonMesh> mesh = n->get_polygon_mesh();
			Array before = mesh_state(mesh);
			Ref<PolygonMesh> piece = mesh->duplicate_mesh();
			HashSet<int> keep;
			for (int f : faces) {
				keep.insert(f);
			}
			Vector<int> others;
			for (int f = 0; f < piece->get_face_count(); f++) {
				if (!keep.has(f)) {
					others.push_back(f);
				}
			}
			piece->remove_faces(others);
			piece->remove_unused_vertices();
			piece->cleanup_unused_materials();
			mesh->remove_faces(faces);
			mesh->remove_unused_vertices();
			Node3DEditor::get_singleton()->clear_subgizmo_selection(n);
			hidden_faces.erase(n->get_instance_id());
			update_hidden_faces(n);
			ur->create_action(TTR("Extract Mapping Faces"), UndoRedo::MERGE_DISABLE, n);
			record(n, before);
			_add_node_undoable(ur, n->get_parent(), _make_sibling(n, piece, String(n->get_name()) + "Extract"), n->get_index() + 1);
			ur->commit_action();
		} break;
		case OP_OBJECT_MERGE_BY_EDGE: {
			// s&box MergeMeshesByEdge: merge each group of touching meshes into its first mesh and
			// weld the vertices where they meet.
			Vector<Ref<PolygonMesh>> meshes;
			Vector<Transform3D> xforms;
			for (PolygonMeshInstance3D *n : nodes) {
				meshes.push_back(n->get_polygon_mesh());
				xforms.push_back(n->get_global_transform());
			}
			const real_t merge_distance = 0.01;
			Vector<Vector<int>> groups = MappingModalTool::find_touching_groups(meshes, xforms, merge_distance);
			if (groups.is_empty()) {
				status->set_text(TTR("None of the selected meshes touch each other."));
				return;
			}
			ur->create_action(TTR("Merge Mapping Meshes by Edge"), UndoRedo::MERGE_DISABLE, nodes[0]);
			for (const Vector<int> &group : groups) {
				PolygonMeshInstance3D *target = nodes[group[0]];
				Ref<PolygonMesh> mesh = target->get_polygon_mesh();
				Array before = mesh_state(mesh);
				Transform3D inv = target->get_global_transform().affine_inverse();
				for (int i = 1; i < group.size(); i++) {
					mesh->merge_mesh(meshes[group[i]], inv * xforms[group[i]]);
					_remove_node_undoable(ur, nodes[group[i]]);
				}
				Vector<int> all;
				for (int v = 0; v < mesh->get_vertex_count(); v++) {
					all.push_back(v);
				}
				// The weld distance is in world units; the mesh may be scaled.
				real_t scale = MAX(target->get_global_transform().basis.get_scale().length() / Math::SQRT3, (real_t)CMP_EPSILON);
				mesh->weld_vertices(all, merge_distance / scale);
				record(target, before);
			}
			ur->commit_action();
		} break;
		case OP_OBJECT_ALIGN_TO_NORMAL: {
			// s&box AlignToClosestNormal: cast down each mesh's own -Y axis and turn the mesh so its
			// up axis follows the surface it hits.
			Node *root = EditorInterface::get_singleton()->get_edited_scene_root();
			if (!root) {
				return;
			}
			HashSet<Node *> selected;
			for (PolygonMeshInstance3D *n : nodes) {
				selected.insert(n);
			}
			Vector<PolygonMeshInstance3D *> others;
			LocalVector<Node *> stack;
			stack.push_back(root);
			while (!stack.is_empty()) {
				Node *n = stack[stack.size() - 1];
				stack.remove_at(stack.size() - 1);
				for (int i = 0; i < n->get_child_count(); i++) {
					stack.push_back(n->get_child(i));
				}
				PolygonMeshInstance3D *m = Object::cast_to<PolygonMeshInstance3D>(n);
				if (m && !selected.has(m) && m->is_visible_in_tree() && m->get_polygon_mesh().is_valid()) {
					others.push_back(m);
				}
			}
			int aligned = 0;
			ur->create_action(TTR("Align to Closest Normal"), UndoRedo::MERGE_DISABLE, nodes[0]);
			for (PolygonMeshInstance3D *n : nodes) {
				Transform3D xform = n->get_global_transform();
				Vector3 down = -xform.basis.get_column(1).normalized();
				if (down.is_zero_approx()) {
					down = Vector3(0, -1, 0);
				}
				real_t best = 1e30;
				Vector3 normal;
				for (PolygonMeshInstance3D *other : others) {
					Transform3D other_xform = other->get_global_transform();
					Transform3D inv = other_xform.affine_inverse();
					Vector3 hit;
					int face = other->get_polygon_mesh()->intersect_ray(inv.xform(xform.origin), inv.basis.xform(down), &hit);
					if (face < 0) {
						continue;
					}
					Vector3 world_hit = other_xform.xform(hit);
					real_t d = world_hit.distance_to(xform.origin);
					if (d < best) {
						best = d;
						normal = other_xform.basis.inverse().transposed().xform(other->get_polygon_mesh()->get_face_normal(face)).normalized();
					}
				}
				if (normal.is_zero_approx()) {
					continue;
				}
				Transform3D aligned_xform = xform;
				aligned_xform.basis = MappingModalTool::align_to_normal(xform.basis, normal);
				ur->add_do_method(n, "set_global_transform", aligned_xform);
				ur->add_undo_method(n, "set_global_transform", xform);
				aligned++;
			}
			if (aligned == 0) {
				status->set_text(TTR("No surface below the selected meshes."));
			}
			ur->commit_action();
		} break;
		case OP_OBJECT_LIGHTMAP_UV2:
		case OP_OBJECT_CLEAR_LIGHTMAP_UV2: {
			// Unwrap here, in the editor, and store UV2 per corner: the game rebuilds the render
			// mesh without the editor-only unwrapper and reuses it.
			if (p_op == OP_OBJECT_LIGHTMAP_UV2 && !PolygonMesh::is_lightmap_unwrap_available()) {
				status->set_text(TTR("This editor build has no lightmap unwrapper (xatlas)."));
				return;
			}
			Vector<PolygonMeshInstance3D *> changed;
			Vector<Array> befores;
			for (PolygonMeshInstance3D *n : nodes) {
				Ref<PolygonMesh> mesh = n->get_polygon_mesh();
				Array before = mesh_state(mesh);
				if (p_op == OP_OBJECT_CLEAR_LIGHTMAP_UV2) {
					if (!mesh->has_lightmap_uv2()) {
						continue;
					}
					mesh->clear_lightmap_uv2();
				} else if (mesh->generate_lightmap_uv2(lightmap_texel->get_value()) != OK) {
					continue;
				}
				changed.push_back(n);
				befores.push_back(before);
			}
			commit_mesh_changes(changed, befores, p_op == OP_OBJECT_CLEAR_LIGHTMAP_UV2 ? TTR("Clear Lightmap UV2") : TTR("Generate Lightmap UV2"));
		} break;
		case OP_OBJECT_BAKE_STATIC: {
			ur->create_action(TTR("Bake Mapping Meshes to Static Nodes"), UndoRedo::MERGE_DISABLE, nodes[0]);
			for (PolygonMeshInstance3D *n : nodes) {
				n->rebuild();
				Node3D *baked = n->create_baked_node();
				if (!baked) {
					continue;
				}
				baked->set_name(n->get_name());
				baked->set_transform(n->get_transform());
				int index = n->get_index();
				_remove_node_undoable(ur, n);
				_add_node_undoable(ur, n->get_parent(), baked, index);
			}
			ur->commit_action();
		} break;
		default:
			break;
	}
	update_status();
	update_overlays();
}
