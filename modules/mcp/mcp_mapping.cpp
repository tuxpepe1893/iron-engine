// MCP tool "mapping_action": build and edit polygon mesh brushes in the editor's mapping tools
// (editor/scene/3d/mapping), like s&box's HammerTools MCP toolset.
#include "mcp_tools.h"

#ifdef TOOLS_ENABLED

#include "mcp_types.h"

#include "core/io/json.h"
#include "editor/scene/3d/mapping/mapping_automation.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"

void MCPTools::add_mapping_action_tool_definition(Array &r_tools) {
	Vector<String> actions({ "status", "list_primitives", "create_primitive", "create_mesh", "list_meshes", "mesh_info", "select", "run", "set_material", "clip", "analyze", "undo", "redo" });
	Vector<String> operations;
	for (const Variant &name : MappingAutomation::get_operation_names()) {
		operations.push_back(name);
	}
	Dictionary props;
	props["action"] = MCPSchemaBuilder::make_enum_property("status: the mapping editor, the selection and the active material. list_primitives, create_primitive, create_mesh: new brushes. list_meshes, mesh_info: what the scene's meshes hold. select: choose nodes and elements. run: one operation on the selection. set_material: paint faces. clip: cut meshes with a plane. analyze: cost and hidden faces. undo, redo: the scene's history.", actions);
	props["node"] = MCPSchemaBuilder::make_string_property("A PolygonMeshInstance3D, as a path from the edited scene's root. Selects it (mesh_info, select, run, set_material, clip)");
	props["nodes"] = MCPSchemaBuilder::make_array_property("Several meshes by path, for operations on more than one (object_union, clip, ...)", MCPSchemaBuilder::make_string_property(""));
	props["type"] = MCPSchemaBuilder::make_string_property("create_primitive: shape from list_primitives (default Box)");
	props["mins"] = MCPSchemaBuilder::make_array_property("create_primitive: one corner of the bounds in world space, [x, y, z]", MCPSchemaBuilder::make_number_property(""));
	props["maxs"] = MCPSchemaBuilder::make_array_property("create_primitive: the opposite corner, [x, y, z]", MCPSchemaBuilder::make_number_property(""));
	props["sides"] = MCPSchemaBuilder::make_integer_property("create_primitive: sides, segments or steps of the shape (default 8)", 3, 128);
	props["wall"] = MCPSchemaBuilder::make_number_property("create_primitive: wall thickness of Room and Arch (default 0.1)");
	props["name"] = MCPSchemaBuilder::make_string_property("create_primitive, create_mesh: name of the new node");
	props["vertices"] = MCPSchemaBuilder::make_array_property("create_mesh: world-space positions [x, y, z]. select with mode vertex: vertex indices", MCPSchemaBuilder::make_any_property(""));
	props["faces"] = MCPSchemaBuilder::make_array_property("create_mesh: polygons, each a list of at least 3 vertex indices (counter-clockwise seen from the front) or {vertices, material}. select with mode face or texture, set_material: face indices from mesh_info", MCPSchemaBuilder::make_any_property(""));
	props["edges"] = MCPSchemaBuilder::make_array_property("select with mode edge: edges as [vertex, vertex] pairs", MCPSchemaBuilder::make_array_property("", Dictionary()));
	props["add"] = MCPSchemaBuilder::make_boolean_property("select: add to the element selection instead of replacing it");
	props["mode"] = MCPSchemaBuilder::make_enum_property("select, run: the tool: object (whole meshes), vertex, edge, face or texture. Default: the current one", Vector<String>({ "object", "vertex", "edge", "face", "texture" }));
	props["operation"] = MCPSchemaBuilder::make_enum_property("run: the operation. The names match the panel's buttons (extrude, inset, bevel, bridge, texture alignment, boolean, ...); select_* ones change the selection, the rest are undo steps", operations);
	props["params"] = MCPSchemaBuilder::make_object_property("run: the panel fields the operation reads: distance, segments, weld_distance, slice_x, slice_y, width (bevel), steps, twist, from_bend, to_bend, round, soft (bevel and bridge), scale_u, scale_v, offset_u, offset_v, rotation (texture_set_parameters), shift_step, rotate_step, repeat_u, repeat_v (texture_fit)");
	props["material"] = MCPSchemaBuilder::make_string_property("create_primitive, create_mesh: material resource path (default: the active material). set_material: the material to paint with");
	props["point"] = MCPSchemaBuilder::make_array_property("clip: a point on the clip plane in world space, [x, y, z]", MCPSchemaBuilder::make_number_property(""));
	props["normal"] = MCPSchemaBuilder::make_array_property("clip: the plane's normal, [x, y, z]; 'front' is the side it points to", MCPSchemaBuilder::make_number_property(""));
	props["keep"] = MCPSchemaBuilder::make_enum_property("clip: which side to keep (default front); both splits each mesh into two nodes", Vector<String>({ "front", "back", "both" }));
	props["cap"] = MCPSchemaBuilder::make_boolean_property("clip: close the cut with a face (default true)");
	props["kind"] = MCPSchemaBuilder::make_enum_property("analyze: cost (faces, triangles and area per mesh and material), hidden_faces (report faces buried in other geometry) or nodraw_hidden (also paint them nodraw, one undo step)", Vector<String>({ "cost", "hidden_faces", "nodraw_hidden" }));
	props["include_vertices"] = MCPSchemaBuilder::make_boolean_property("mesh_info: also list the vertex positions");
	props["limit"] = MCPSchemaBuilder::make_integer_property("mesh_info: how many faces to list (default 500)", 1, 5000);
	Array required;
	required.push_back("action");
	Dictionary tool;
	tool["name"] = "mapping_action";
	tool["description"] = "Build and edit brush geometry (PolygonMeshInstance3D) in the open scene with the editor's mapping tools, as the Mapping panel does: create primitives (box, room, stairs, cylinder, ...) or meshes from polygons, select meshes, vertices, edges and faces, run the operations (extrude, inset, bevel, bridge, subdivide, boolean, texture align and fit, ...), paint materials, clip with a plane, list mesh cost and hidden faces. Every edit is an undo step of the edited scene (action undo). A 3D scene must be open in the editor (engine_api EditorInterface open_scene_from_path) and is saved with engine_api EditorInterface save_scene.";
	tool["inputSchema"] = MCPSchemaBuilder::make_object_schema(props, required);
	tool["annotations"] = MCPSchemaBuilder::make_tool_annotations(false, true, false, false);
	r_tools.push_back(tool);
}

MCPTools::ToolResult MCPTools::tool_mapping_action(const Dictionary &p_args) {
	ToolResult result;
	Dictionary answer = MappingAutomation::call(MappingEditorPlugin::get_singleton(), p_args.get("action", ""), p_args);
	if (answer.has("error")) {
		result.set_error(answer["error"], answer["code"]);
		return result;
	}
	result.add_text(JSON::stringify(answer, "  ", false));
	return result;
}

#endif // TOOLS_ENABLED
