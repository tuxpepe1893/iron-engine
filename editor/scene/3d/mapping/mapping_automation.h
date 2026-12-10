// Scripted access to the mapping editor, used by the MCP mapping_action tool (modules/mcp).
//
// Ported from s&box, Facepunch/sbox-public engine/Sandbox.Tools/MapEditor/Mcp/HammerTools*.cs
// (hammer_create_primitive, hammer_create_mesh, hammer_find_nodes, hammer_select, hammer_mesh_stats,
// hammer_mesh_faces, hammer_set_face_material, hammer_find_hidden_faces, hammer_asset_usage). The tools drive the same
// operations as the panel's buttons, so every result is an undo step. Copyright (c) 2025 Facepunch Studios Ltd. MIT
// license, see COPYRIGHT.txt.

#pragma once

#include "core/variant/dictionary.h"

class MappingEditorPlugin;

class MappingAutomation {
public:
	// Runs one action (see modules/mcp README, mapping_action) and returns its answer, or {error, code} on failure.
	static Dictionary call(MappingEditorPlugin *p_plugin, const String &p_action, const Dictionary &p_args);
	// The names the "operation" argument of the run action takes.
	static Array get_operation_names();

private:
	struct Impl; // Needs the plugin's private members (it is a friend).
};
