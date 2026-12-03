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

#include "register_types.h"

#include "box2d_body_sleep_settings.h"
#include "box2d_world_settings.h"
#include "box3d_body_sleep_settings.h"
#include "box3d_world_settings.h"
#include "box_physics_collision_filter.h"

// The Box2D and Box3D physics servers are a GDExtension linked into the desktop builds (see SCsub). Without them
// (Android, iOS, or physics disabled) only the settings classes below are registered, so that the C# API and its hash
// are the same on every platform.
#ifdef IRON_PHYSICS_ADAPTER_ENABLED
#include "core/extension/gdextension_function_loader.h"
#include "core/extension/gdextension_manager.h"
#include "core/object/class_db.h"
#include "core/os/os.h"

extern "C" GDExtensionBool iron_physics_init(GDExtensionInterfaceGetProcAddress,
		GDExtensionClassLibraryPtr, GDExtensionInitialization *);
#endif

void initialize_iron_physics_module(ModuleInitializationLevel p_level) {
	if (p_level == MODULE_INITIALIZATION_LEVEL_SCENE) {
		GDREGISTER_CLASS(Box2DWorldSettings);
		GDREGISTER_CLASS(Box3DWorldSettings);
		GDREGISTER_CLASS(Box2DBodySleepSettings);
		GDREGISTER_CLASS(Box3DBodySleepSettings);
		GDREGISTER_CLASS(BoxPhysicsCollisionFilter);
		return;
	}
#ifdef IRON_PHYSICS_ADAPTER_ENABLED
	if (p_level != MODULE_INITIALIZATION_LEVEL_SERVERS) {
		return;
	}
#ifdef TOOLS_ENABLED
	// API generation reflects every engine type, including bodies that these
	// backends do not implement. API reflection uses inert servers, without simulation.
	if (OS::get_singleton()->get_cmdline_args().find("--generate-mono-glue")) {
		return;
	}
#endif
	Ref<GDExtensionFunctionLoader> loader;
	loader.instantiate();
	loader->set_initialization_function(iron_physics_init);
	const auto status = GDExtensionManager::get_singleton()->load_extension_with_loader("libgodot://iron_physics", loader);
	ERR_FAIL_COND_MSG(status != GDExtensionManager::LOAD_STATUS_OK, "Failed to initialize built-in Iron physics.");
#endif
}
void uninitialize_iron_physics_module(ModuleInitializationLevel p_level) {}
