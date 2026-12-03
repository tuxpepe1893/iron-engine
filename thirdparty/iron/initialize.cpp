#include <godot_cpp/classes/physics_server2d_manager.hpp>
#include <godot_cpp/classes/physics_server3d_manager.hpp>
#include <godot_cpp/godot.hpp>

using namespace godot;
void initialize_box3d_module(ModuleInitializationLevel);
void uninitialize_box3d_module(ModuleInitializationLevel);
void initialize_gdextension_types(ModuleInitializationLevel);
void uninitialize_gdextension_types(ModuleInitializationLevel);

static void initialize_iron_physics(ModuleInitializationLevel level) {
	initialize_box3d_module(level);
	initialize_gdextension_types(level);
	if (level == MODULE_INITIALIZATION_LEVEL_SERVERS) {
		PhysicsServer2DManager::get_singleton()->set_default_server("Box2D", 100);
		PhysicsServer3DManager::get_singleton()->set_default_server("Box3D Physics", 100);
	}
}
static void uninitialize_iron_physics(ModuleInitializationLevel level) {
	uninitialize_gdextension_types(level);
	uninitialize_box3d_module(level);
}
extern "C" GDExtensionBool iron_physics_init(GDExtensionInterfaceGetProcAddress proc,
		GDExtensionClassLibraryPtr library, GDExtensionInitialization *initialization) {
	GDExtensionBinding::InitObject init(proc, library, initialization);
	init.register_initializer(initialize_iron_physics);
	init.register_terminator(uninitialize_iron_physics);
	init.set_minimum_library_initialization_level(MODULE_INITIALIZATION_LEVEL_SERVERS);
	return init.init();
}
