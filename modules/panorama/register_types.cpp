/**************************************************************************/
/*  register_types.cpp                                                    */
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

// Panorama UI module registration.
#include "register_types.h"

#include "panorama_game_menu.h"
#include "panorama_menu_settings.h"
#include "panorama_panel.h"
#include "panorama_server.h"
#include "panorama_style.h"
#include "panorama_view.h"

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/object/class_db.h"

#ifdef TOOLS_ENABLED
#include "editor/panorama_editor_plugin.h"
#include "editor/plugins/editor_plugin.h"
#endif

static PanoramaServer *panorama_server = nullptr;

void initialize_panorama_module(ModuleInitializationLevel p_level) {
	if (p_level == MODULE_INITIALIZATION_LEVEL_SCENE) {
		// Which UI framework the editor offers for new nodes. "panorama" hides Control-derived
		// classes from the Create Node dialog; existing Control scenes keep loading and running.
		GLOBAL_DEF_BASIC(PropertyInfo(Variant::STRING, "gui/common/ui_framework", PROPERTY_HINT_ENUM, "panorama,godot"), "panorama");

		// Engine singletons that layout scripts may reach through Iron.singleton() and Iron.connect().
		// Empty by default: OS, Engine, ClassDB, ProjectSettings, ResourceLoader/Saver and similar are always refused.
		GLOBAL_DEF(PropertyInfo(Variant::PACKED_STRING_ARRAY, "panorama/scripting/allowed_singletons"), PackedStringArray());

		// Menu kit: whether the settings saved by the menus (video, audio, controls, language) are applied when the
		// game starts, and where they are read from.
		GLOBAL_DEF("panorama/menus/apply_saved_settings", true);
		GLOBAL_DEF("panorama/menus/settings_path", "user://settings.cfg");

		GDREGISTER_CLASS(PanoramaPanel);
		GDREGISTER_CLASS(PanoramaView);
		GDREGISTER_CLASS(PanoramaGameMenu);
		GDREGISTER_ABSTRACT_CLASS(PanoramaServer);

		panorama_server = memnew(PanoramaServer);
		Engine::get_singleton()->add_singleton(Engine::Singleton("PanoramaServer", PanoramaServer::get_singleton()));
		panorama_server->apply_saved_settings_at_startup();
	}
#ifdef TOOLS_ENABLED
	if (p_level == MODULE_INITIALIZATION_LEVEL_EDITOR) {
		EditorPlugins::add_by_type<PanoramaEditorPlugin>();
	}
#endif
}

void uninitialize_panorama_module(ModuleInitializationLevel p_level) {
	if (p_level != MODULE_INITIALIZATION_LEVEL_SCENE) {
		return;
	}
	if (panorama_server) {
		Engine::get_singleton()->remove_singleton("PanoramaServer");
		memdelete(panorama_server);
		panorama_server = nullptr;
	}
	PanoramaMenuSettings::shutdown();
	PanoramaStyleSheet::free_default_stylesheet();
}
