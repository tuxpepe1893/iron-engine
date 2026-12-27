/**************************************************************************/
/*  gd_mono.cpp                                                           */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
/**************************************************************************/
/* Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md). */
/* Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.                  */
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

#include "gd_mono.h"

#include "../glue/runtime_interop.h"
#include "../godotsharp_dirs.h"
#include "../thirdparty/coreclr_delegates.h"
#include "../thirdparty/hostfxr.h"
#include "../utils/path_utils.h"
#include "gd_mono_cache.h"

#ifdef DEBUG_ENABLED
#include "core/object/class_db.h"
#endif

#ifdef TOOLS_ENABLED
#include "../editor/hostfxr_resolver.h"
#include "../editor/semver.h"
#endif

#include "core/config/engine.h"
#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/io/json.h"
#include "core/os/os.h"
#include "core/os/thread.h"
#include "servers/display/display_server.h"

#ifdef GLES3_ENABLED
#include "drivers/borealis/borealis_backend.h"
#endif
#ifdef TOOLS_ENABLED
#include "editor/file_system/editor_paths.h"
#endif

#ifdef UNIX_ENABLED
#include <dlfcn.h>
#endif

#include <cstdio>

GDMono *GDMono::singleton = nullptr;

namespace {
hostfxr_initialize_for_dotnet_command_line_fn hostfxr_initialize_for_dotnet_command_line = nullptr;
hostfxr_initialize_for_runtime_config_fn hostfxr_initialize_for_runtime_config = nullptr;
hostfxr_get_runtime_delegate_fn hostfxr_get_runtime_delegate = nullptr;
hostfxr_close_fn hostfxr_close = nullptr;

#ifndef TOOLS_ENABLED
typedef int(CORECLR_DELEGATE_CALLTYPE *coreclr_create_delegate_fn)(void *hostHandle, unsigned int domainId, const char *entryPointAssemblyName, const char *entryPointTypeName, const char *entryPointMethodName, void **delegate);
typedef int(CORECLR_DELEGATE_CALLTYPE *coreclr_initialize_fn)(const char *exePath, const char *appDomainFriendlyName, int propertyCount, const char **propertyKeys, const char **propertyValues, void **hostHandle, unsigned int *domainId);

coreclr_create_delegate_fn coreclr_create_delegate = nullptr;
coreclr_initialize_fn coreclr_initialize = nullptr;

// Full path of the loaded CoreCLR library (empty if it could not be determined).
String coreclr_library_path;
#endif

#ifdef _WIN32
static_assert(sizeof(char_t) == sizeof(char16_t));
using HostFxrCharString = Char16String;
#define HOSTFXR_STR(m_str) L##m_str
#else
static_assert(sizeof(char_t) == sizeof(char));
using HostFxrCharString = CharString;
#define HOSTFXR_STR(m_str) m_str
#endif

// Reports a .NET startup problem. The message always goes to stderr, never to stdout (which can
// carry JSON for the CLI and the MCP server). A modal dialog is only shown to a person using the
// editor or the game: headless, CLI, MCP, import, export and script runs must not block on it.
[[maybe_unused]] bool is_non_interactive_run() {
	DisplayServer *ds = DisplayServer::get_singleton();
	if ((ds != nullptr && ds->get_name() == "headless") || !Engine::get_singleton()->get_write_movie_path().is_empty()) {
		return true;
	}
	static const char *non_interactive_args[] = {
		"--headless", "--cli", "--mcp-server", "--import", "--export-release", "--export-debug", "--export-pack", "--doctool", "--script"
	};
	for (const String &arg : OS::get_singleton()->get_cmdline_args()) {
		for (const char *flag : non_interactive_args) {
			if (arg == flag) {
				return true;
			}
		}
	}
	return false;
}

[[maybe_unused]] void report_dotnet_problem(const String &p_title, const String &p_message) {
	if (is_non_interactive_run()) {
		std::fprintf(stderr, "%s: %s\n", p_title.utf8().get_data(), p_message.utf8().get_data());
		return;
	}
	OS::get_singleton()->alert(p_message, p_title);
}

HostFxrCharString str_to_hostfxr(const String &p_str) {
#ifdef _WIN32
	return p_str.utf16();
#else
	return p_str.utf8();
#endif
}

const char_t *get_data(const HostFxrCharString &p_char_str) {
	return (const char_t *)p_char_str.get_data();
}

#ifdef TOOLS_ENABLED
bool try_get_dotnet_root_from_command_line(String &r_dotnet_root) {
	String pipe;
	List<String> args;
	args.push_back("--list-sdks");

	int exitcode;
	Error err = OS::get_singleton()->execute("dotnet", args, &pipe, &exitcode, true);

	ERR_FAIL_COND_V_MSG(err != OK, false, String(".NET failed to get list of installed SDKs. Error: ") + error_names[err]);
	ERR_FAIL_COND_V_MSG(exitcode != 0, false, pipe);

	Vector<String> sdks = pipe.strip_edges().replace("\r\n", "\n").split("\n", false);

	godotsharp::SemVerParser sem_ver_parser;

	godotsharp::SemVer latest_sdk_version;
	String latest_sdk_path;

	for (const String &sdk : sdks) {
		// The format of the SDK lines is:
		// 11.0.100 [/usr/share/dotnet/sdk]
		String version_string = sdk.get_slice(" ", 0);
		String path = sdk.get_slice(" ", 1);
		path = path.substr(1, path.length() - 2);

		godotsharp::SemVer version;
		if (!sem_ver_parser.parse(version_string, version)) {
			WARN_PRINT("Unable to parse .NET SDK version '" + version_string + "'.");
			continue;
		}

		if (version.major < 11) {
			// Projects target net11.0 (see Godot.NET.Sdk), which the older SDKs cannot build.
			continue;
		}

		if (!DirAccess::exists(path)) {
			WARN_PRINT("Found .NET SDK version '" + version_string + "' with invalid path '" + path + "'.");
			continue;
		}

		if (version > latest_sdk_version) {
			latest_sdk_version = version;
			latest_sdk_path = path;
		}
	}

	if (!latest_sdk_path.is_empty()) {
		print_verbose("Found .NET SDK at " + latest_sdk_path);
		// The `dotnet_root` is the parent directory.
		r_dotnet_root = latest_sdk_path.path_join("..").simplify_path();
		return true;
	}

	return false;
}
#endif

String find_hostfxr() {
#ifdef TOOLS_ENABLED
	String dotnet_root;
	String fxr_path;
	if (godotsharp::hostfxr_resolver::try_get_path(dotnet_root, fxr_path)) {
		return fxr_path;
	}

	// hostfxr_resolver doesn't look for dotnet in `PATH`. If it fails, we try to use the dotnet
	// executable in `PATH` to find the `dotnet_root` and get the `hostfxr_path` from there.
	if (try_get_dotnet_root_from_command_line(dotnet_root)) {
		if (godotsharp::hostfxr_resolver::try_get_path_from_dotnet_root(dotnet_root, fxr_path)) {
			return fxr_path;
		}
	}

	ERR_PRINT(String() + ".NET: One of the dependent libraries is missing. " +
			"Typically when the `hostfxr`, `hostpolicy` or `coreclr` dynamic " +
			"libraries are not present in the expected locations.");

	return String();
#else

#if defined(WINDOWS_ENABLED)
	String probe_path = GodotSharpDirs::get_api_assemblies_dir()
								.path_join("hostfxr.dll");
#elif defined(MACOS_ENABLED)
	String probe_path = GodotSharpDirs::get_api_assemblies_dir()
								.path_join("libhostfxr.dylib");
#elif defined(UNIX_ENABLED)
	String probe_path = GodotSharpDirs::get_api_assemblies_dir()
								.path_join("libhostfxr.so");
#else
#error "Platform not supported (yet?)"
#endif

	if (FileAccess::exists(probe_path)) {
		return probe_path;
	}

	return String();

#endif
}

#ifndef TOOLS_ENABLED
String find_coreclr() {
#if defined(ANDROID_ENABLED)
	// The export adds libcoreclr.so (and the other native runtime libraries) as arch-tagged
	// shared objects, so it sits in the native library directory of the APK. We assume it
	// exists and use only the name to dlopen it. If it is missing, the project was not
	// exported with the CoreCLR runtime (e.g. a NativeAOT export) and the caller falls back.
	return "libcoreclr.so";
#else
#if defined(WINDOWS_ENABLED)
	String probe_path = GodotSharpDirs::get_api_assemblies_dir()
								.path_join("coreclr.dll");
#elif defined(MACOS_ENABLED)
	String probe_path = GodotSharpDirs::get_api_assemblies_dir()
								.path_join("libcoreclr.dylib");
#elif defined(UNIX_ENABLED)
	String probe_path = GodotSharpDirs::get_api_assemblies_dir()
								.path_join("libcoreclr.so");
#else
#error "Platform not supported (yet?)"
#endif

	if (FileAccess::exists(probe_path)) {
		return probe_path;
	}

	return String();
#endif
}
#endif

bool load_hostfxr(void *&r_hostfxr_dll_handle) {
	String hostfxr_path = find_hostfxr();

	if (hostfxr_path.is_empty()) {
		return false;
	}

	print_verbose("Found hostfxr: " + hostfxr_path);

	Error err = OS::get_singleton()->open_dynamic_library(hostfxr_path, r_hostfxr_dll_handle);

	if (err != OK) {
		return false;
	}

	void *lib = r_hostfxr_dll_handle;

	void *symbol = nullptr;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "hostfxr_initialize_for_dotnet_command_line", symbol);
	ERR_FAIL_COND_V(err != OK, false);
	hostfxr_initialize_for_dotnet_command_line = (hostfxr_initialize_for_dotnet_command_line_fn)symbol;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "hostfxr_initialize_for_runtime_config", symbol);
	ERR_FAIL_COND_V(err != OK, false);
	hostfxr_initialize_for_runtime_config = (hostfxr_initialize_for_runtime_config_fn)symbol;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "hostfxr_get_runtime_delegate", symbol);
	ERR_FAIL_COND_V(err != OK, false);
	hostfxr_get_runtime_delegate = (hostfxr_get_runtime_delegate_fn)symbol;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "hostfxr_close", symbol);
	ERR_FAIL_COND_V(err != OK, false);
	hostfxr_close = (hostfxr_close_fn)symbol;

	return (hostfxr_initialize_for_runtime_config &&
			hostfxr_get_runtime_delegate &&
			hostfxr_close);
}

#ifndef TOOLS_ENABLED
bool load_coreclr(void *&r_coreclr_dll_handle) {
	String coreclr_path = find_coreclr();

	if (coreclr_path.is_empty()) {
		return false;
	}

	print_verbose("Found coreclr: " + coreclr_path);

	Error err = OS::get_singleton()->open_dynamic_library(coreclr_path, r_coreclr_dll_handle);

	if (err != OK) {
		return false;
	}

	void *lib = r_coreclr_dll_handle;

	void *symbol = nullptr;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "coreclr_initialize", symbol);
	ERR_FAIL_COND_V(err != OK, false);
	coreclr_initialize = (coreclr_initialize_fn)symbol;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "coreclr_create_delegate", symbol);
	ERR_FAIL_COND_V(err != OK, false);
	coreclr_create_delegate = (coreclr_create_delegate_fn)symbol;

	// coreclr_initialize wants the path of the host executable and CoreCLR's own location is
	// the most useful non-empty value. Ask the dynamic loader where the library really is,
	// this also resolves the bare library name used on Android.
	coreclr_library_path = coreclr_path;
#ifdef UNIX_ENABLED
	Dl_info info;
	if (dladdr(symbol, &info) != 0 && info.dli_fname != nullptr && info.dli_fname[0] == '/') {
		coreclr_library_path = String::utf8(info.dli_fname);
	}
#endif

	return (coreclr_initialize &&
			coreclr_create_delegate);
}
#endif

#ifdef TOOLS_ENABLED
load_assembly_and_get_function_pointer_fn initialize_hostfxr_for_config(const char_t *p_config_path) {
	hostfxr_handle cxt = nullptr;
	int rc = hostfxr_initialize_for_runtime_config(p_config_path, nullptr, &cxt);
	if (rc != 0 || cxt == nullptr) {
		hostfxr_close(cxt);
		ERR_FAIL_V_MSG(nullptr, "hostfxr_initialize_for_runtime_config failed with code: " + itos(rc));
	}

	void *load_assembly_and_get_function_pointer = nullptr;

	rc = hostfxr_get_runtime_delegate(cxt,
			hdt_load_assembly_and_get_function_pointer, &load_assembly_and_get_function_pointer);
	if (rc != 0 || load_assembly_and_get_function_pointer == nullptr) {
		ERR_FAIL_V_MSG(nullptr, "hostfxr_get_runtime_delegate failed with code: " + itos(rc));
	}

	hostfxr_close(cxt);

	return (load_assembly_and_get_function_pointer_fn)load_assembly_and_get_function_pointer;
}
#else
load_assembly_and_get_function_pointer_fn initialize_hostfxr_self_contained(
		const char_t *p_main_assembly_path) {
	hostfxr_handle cxt = nullptr;

	List<String> cmdline_args = OS::get_singleton()->get_cmdline_args();

	List<HostFxrCharString> argv_store;
	Vector<const char_t *> argv;
	argv.resize(cmdline_args.size() + 1);

	argv.write[0] = p_main_assembly_path;

	int i = 1;
	for (const String &E : cmdline_args) {
		HostFxrCharString &stored = argv_store.push_back(str_to_hostfxr(E))->get();
		argv.write[i] = get_data(stored);
		i++;
	}

	int rc = hostfxr_initialize_for_dotnet_command_line(argv.size(), argv.ptrw(), nullptr, &cxt);
	if (rc != 0 || cxt == nullptr) {
		hostfxr_close(cxt);
		ERR_FAIL_V_MSG(nullptr, "hostfxr_initialize_for_dotnet_command_line failed with code: " + itos(rc));
	}

	void *load_assembly_and_get_function_pointer = nullptr;

	rc = hostfxr_get_runtime_delegate(cxt,
			hdt_load_assembly_and_get_function_pointer, &load_assembly_and_get_function_pointer);
	if (rc != 0 || load_assembly_and_get_function_pointer == nullptr) {
		ERR_FAIL_V_MSG(nullptr, "hostfxr_get_runtime_delegate failed with code: " + itos(rc));
	}

	hostfxr_close(cxt);

	return (load_assembly_and_get_function_pointer_fn)load_assembly_and_get_function_pointer;
}
#endif

#ifdef TOOLS_ENABLED
using godot_plugins_initialize_fn = bool (*)(void *, bool, gdmono::PluginCallbacks *, GDMonoCache::ManagedCallbacks *, const void **, int32_t);
#else
using godot_plugins_initialize_fn = bool (*)(void *, GDMonoCache::ManagedCallbacks *, const void **, int32_t);
#endif

#ifdef TOOLS_ENABLED
godot_plugins_initialize_fn initialize_hostfxr_and_godot_plugins(bool &r_runtime_initialized) {
	godot_plugins_initialize_fn godot_plugins_initialize = nullptr;

	HostFxrCharString godot_plugins_path = str_to_hostfxr(
			GodotSharpDirs::get_api_assemblies_dir().path_join("GodotPlugins.dll"));

	HostFxrCharString config_path = str_to_hostfxr(
			GodotSharpDirs::get_api_assemblies_dir().path_join("GodotPlugins.runtimeconfig.json"));

	load_assembly_and_get_function_pointer_fn load_assembly_and_get_function_pointer =
			initialize_hostfxr_for_config(get_data(config_path));

	if (load_assembly_and_get_function_pointer == nullptr) {
		// Show a message box to the user to make the problem explicit (and explain a potential crash).
		report_dotnet_problem(TTR("Failed to load .NET runtime"), TTR("Unable to load .NET runtime, no compatible version was found.\nC# features are disabled until .NET is installed.\n\nPlease install the .NET SDK 11.0 or later from https://get.dot.net and restart Iron Engine."));
		ERR_FAIL_V_MSG(nullptr, ".NET: Failed to load compatible .NET runtime");
	}

	r_runtime_initialized = true;

	print_verbose(".NET: hostfxr initialized");

	int rc = load_assembly_and_get_function_pointer(get_data(godot_plugins_path),
			HOSTFXR_STR("GodotPlugins.Main, GodotPlugins"),
			HOSTFXR_STR("InitializeFromEngine"),
			UNMANAGEDCALLERSONLY_METHOD,
			nullptr,
			(void **)&godot_plugins_initialize);
	ERR_FAIL_COND_V_MSG(rc != 0, nullptr, ".NET: Failed to get GodotPlugins initialization function pointer");

	return godot_plugins_initialize;
}
#else
godot_plugins_initialize_fn initialize_hostfxr_and_godot_plugins(bool &r_runtime_initialized) {
	godot_plugins_initialize_fn godot_plugins_initialize = nullptr;

	String assembly_name = Path::get_csharp_project_name();

	HostFxrCharString assembly_path = str_to_hostfxr(GodotSharpDirs::get_api_assemblies_dir()
					.path_join(assembly_name + ".dll"));

	load_assembly_and_get_function_pointer_fn load_assembly_and_get_function_pointer =
			initialize_hostfxr_self_contained(get_data(assembly_path));
	ERR_FAIL_NULL_V(load_assembly_and_get_function_pointer, nullptr);

	r_runtime_initialized = true;

	print_verbose(".NET: hostfxr initialized");

	int rc = load_assembly_and_get_function_pointer(get_data(assembly_path),
			get_data(str_to_hostfxr("GodotPlugins.Game.Main, " + assembly_name)),
			HOSTFXR_STR("InitializeFromGameProject"),
			UNMANAGEDCALLERSONLY_METHOD,
			nullptr,
			(void **)&godot_plugins_initialize);
	ERR_FAIL_COND_V_MSG(rc != 0, nullptr, ".NET: Failed to get GodotPlugins initialization function pointer");

	return godot_plugins_initialize;
}

godot_plugins_initialize_fn try_load_native_aot_library(void *&r_aot_dll_handle) {
	String assembly_name = Path::get_csharp_project_name();

#if defined(WINDOWS_ENABLED)
	String native_aot_so_path = GodotSharpDirs::get_api_assemblies_dir().path_join(assembly_name + ".dll");
#elif defined(MACOS_ENABLED) || defined(APPLE_EMBEDDED_ENABLED)
	String native_aot_so_path = GodotSharpDirs::get_api_assemblies_dir().path_join(assembly_name + ".dylib");
#elif defined(ANDROID_ENABLED)
	String native_aot_so_path = "lib" + assembly_name + ".so";
#elif defined(UNIX_ENABLED)
	String native_aot_so_path = GodotSharpDirs::get_api_assemblies_dir().path_join(assembly_name + ".so");
#else
#error "Platform not supported (yet?)"
#endif

	Error err = OS::get_singleton()->open_dynamic_library(native_aot_so_path, r_aot_dll_handle);

	if (err != OK) {
		return nullptr;
	}

	void *lib = r_aot_dll_handle;

	void *symbol = nullptr;

	err = OS::get_singleton()->get_dynamic_library_symbol_handle(lib, "godotsharp_game_main_init", symbol);
	ERR_FAIL_COND_V(err != OK, nullptr);
	return (godot_plugins_initialize_fn)symbol;
}
#endif

#ifndef TOOLS_ENABLED
#ifdef WINDOWS_ENABLED
#define GDMONO_PATH_LIST_SEPARATOR ";"
#else
#define GDMONO_PATH_LIST_SEPARATOR ":"
#endif

// Builds the TRUSTED_PLATFORM_ASSEMBLIES list: the absolute path of every managed assembly in
// the publish directory (framework, GodotSharp, the Iron assemblies and the game assembly).
// Without hostpolicy and a deps.json nothing else tells CoreCLR where the assemblies are, so
// the directory is listed at startup.
String build_trusted_platform_assemblies(const String &p_dir) {
	Ref<DirAccess> da = DirAccess::open(p_dir);
	ERR_FAIL_COND_V_MSG(da.is_null(), String(), ".NET: Unable to open the assemblies directory '" + p_dir + "'.");

	String tpa;
	int count = 0;
	for (const String &file : da->get_files()) {
		const String lower = file.to_lower();
		if (!lower.ends_with(".dll")) {
			continue;
		}
#ifdef WINDOWS_ENABLED
		// Native runtime libraries share the extension on Windows, they are not assemblies.
		if (lower.begins_with("api-ms-") || lower.begins_with("ucrtbase") || lower.begins_with("vcruntime") ||
				lower.begins_with("msvcp") || lower.begins_with("concrt") || lower.begins_with("mscor") ||
				lower.begins_with("clr") || lower == "coreclr.dll" || lower == "hostfxr.dll" || lower == "hostpolicy.dll" ||
				lower == "createdump.dll") {
			continue;
		}
#endif
		if (!tpa.is_empty()) {
			tpa += GDMONO_PATH_LIST_SEPARATOR;
		}
		tpa += p_dir.path_join(file);
		count++;
	}

	print_verbose(vformat(".NET: %d assemblies in the trusted platform assemblies list.", count));
	return tpa;
}

// Reads the `configProperties` of the project's runtimeconfig.json. Normally hostpolicy
// forwards them to the runtime, when it is not used we have to do it. They carry settings
// such as System.GC.Server, TieredPGO or System.Globalization.Invariant.
HashMap<String, String> read_runtime_config_properties(const String &p_dir, const String &p_assembly_name) {
	HashMap<String, String> properties;

	const String config_path = p_dir.path_join(p_assembly_name + ".runtimeconfig.json");
	if (!FileAccess::exists(config_path)) {
		return properties;
	}

	Ref<JSON> json;
	json.instantiate();
	if (json->parse(FileAccess::get_file_as_string(config_path)) != OK || json->get_data().get_type() != Variant::DICTIONARY) {
		WARN_PRINT(".NET: Unable to parse '" + config_path + "', ignoring its configProperties.");
		return properties;
	}

	Dictionary root = json->get_data();
	Dictionary runtime_options = root.get("runtimeOptions", Dictionary());
	Dictionary config_properties = runtime_options.get("configProperties", Dictionary());
	for (const Variant &key : config_properties.get_key_list()) {
		const Variant &value = config_properties[key];
		String value_string;
		switch (value.get_type()) {
			case Variant::BOOL: {
				value_string = bool(value) ? "true" : "false";
			} break;
			case Variant::STRING:
			case Variant::INT:
			case Variant::FLOAT: {
				value_string = String(value);
			} break;
			default: {
				continue;
			}
		}
		properties[String(key)] = value_string;
	}

	return properties;
}

#ifdef ANDROID_ENABLED
// .NET's System.Globalization.Native loads ICU with dlopen on Android. When it is not
// reachable the runtime aborts during startup, unless globalization invariant mode is on.
bool is_icu_available() {
	static const char *icu_libs[] = { "libicuuc.so", "libicui18n.so" };
	for (const char *icu_lib : icu_libs) {
		void *handle = dlopen(icu_lib, RTLD_LAZY);
		if (handle == nullptr) {
			print_verbose(String(".NET: ICU library '") + icu_lib + "' is not available: " + String::utf8(dlerror()));
			return false;
		}
		dlclose(handle);
	}
	return true;
}

// Directory of the engine's own shared object, which is the APK native library directory.
String get_engine_library_dir() {
	Dl_info info;
	if (dladdr((void *)&build_trusted_platform_assemblies, &info) != 0 && info.dli_fname != nullptr && info.dli_fname[0] == '/') {
		return String::utf8(info.dli_fname).get_base_dir();
	}
	return String();
}
#endif

godot_plugins_initialize_fn initialize_coreclr_and_godot_plugins(bool &r_runtime_initialized) {
	godot_plugins_initialize_fn godot_plugins_initialize = nullptr;

	String assembly_name = Path::get_csharp_project_name();
	const String assemblies_dir = GodotSharpDirs::get_api_assemblies_dir();

	// Without hostfxr/hostpolicy there is no host to tell CoreCLR where things are, so describe
	// the app through runtime properties. coreclr_initialize requires a non-empty exe path
	// (CoreCLR asserts otherwise), the runtime library path is a valid choice.
	ERR_FAIL_COND_V_MSG(coreclr_library_path.is_empty(), nullptr, ".NET: The CoreCLR library path is unknown.");

	HashMap<String, String> properties = read_runtime_config_properties(assemblies_dir, assembly_name);

	String native_dirs = assemblies_dir;
#ifdef ANDROID_ENABLED
	{
		// Native libraries (libSystem.Native.so, ...) are in the native library directory of the APK
		// and are not extracted to the assemblies directory.
		String coreclr_dir = coreclr_library_path.get_base_dir();
		String engine_dir = get_engine_library_dir();
		String dirs;
		if (!coreclr_dir.is_empty() && coreclr_dir != ".") {
			dirs = coreclr_dir;
		}
		if (!engine_dir.is_empty() && engine_dir != coreclr_dir) {
			dirs += String(dirs.is_empty() ? "" : GDMONO_PATH_LIST_SEPARATOR) + engine_dir;
		}
		if (dirs.is_empty()) {
			WARN_PRINT(".NET: Unable to determine the native library directory, native .NET libraries may fail to load.");
		} else {
			native_dirs = dirs + GDMONO_PATH_LIST_SEPARATOR + assemblies_dir;
		}
		print_verbose(".NET: Native library search directories: " + native_dirs);

		// Android does not ship ICU to apps on every device, use invariant globalization when it
		// cannot be loaded (unless the project or the environment already decided).
		if (!properties.has("System.Globalization.Invariant") && !OS::get_singleton()->has_environment("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT")) {
			if (is_icu_available()) {
				print_verbose(".NET: ICU is available, using culture-aware globalization.");
			} else {
				WARN_PRINT(".NET: ICU is not available on this device, enabling System.Globalization.Invariant.");
				properties["System.Globalization.Invariant"] = "true";
			}
		}

		// The runtime double maps executable memory (W^X) by default, which relies on memfd/shm
		// that Android app sandboxes may not allow to be mapped executable. Keep the simple
		// single mapping JIT unless the user chose otherwise.
		if (!OS::get_singleton()->has_environment("DOTNET_EnableWriteXorExecute")) {
			OS::get_singleton()->set_environment("DOTNET_EnableWriteXorExecute", "0");
			print_verbose(".NET: Disabled W^X (DOTNET_EnableWriteXorExecute=0) for Android.");
		}
	}
#endif

	properties["TRUSTED_PLATFORM_ASSEMBLIES"] = build_trusted_platform_assemblies(assemblies_dir);
	properties["APP_CONTEXT_BASE_DIRECTORY"] = assemblies_dir;
	properties["NATIVE_DLL_SEARCH_DIRECTORIES"] = native_dirs;
	properties["PLATFORM_RESOURCE_ROOTS"] = assemblies_dir;

	Vector<CharString> key_storage;
	Vector<CharString> value_storage;
	for (const KeyValue<String, String> &kv : properties) {
		key_storage.push_back(kv.key.utf8());
		value_storage.push_back(kv.value.utf8());
	}
	Vector<const char *> keys;
	Vector<const char *> values;
	for (int i = 0; i < key_storage.size(); i++) {
		keys.push_back(key_storage[i].get_data());
		values.push_back(value_storage[i].get_data());
	}

	void *coreclr_handle = nullptr;
	unsigned int domain_id = 0;
	int rc = coreclr_initialize(coreclr_library_path.utf8().get_data(), "godot", keys.size(),
			keys.ptrw(), values.ptrw(), &coreclr_handle, &domain_id);
	ERR_FAIL_COND_V_MSG(rc != 0, nullptr, ".NET: Failed to initialize CoreCLR, HRESULT 0x" + String::num_int64((uint32_t)rc, 16) + ".");

	r_runtime_initialized = true;

	print_verbose(".NET: CoreCLR initialized");

	rc = coreclr_create_delegate(coreclr_handle, domain_id,
			assembly_name.utf8().get_data(),
			"GodotPlugins.Game.Main",
			"InitializeFromGameProject",
			(void **)&godot_plugins_initialize);
	ERR_FAIL_COND_V_MSG(rc != 0 || godot_plugins_initialize == nullptr, nullptr,
			".NET: Failed to get GodotPlugins initialization function pointer, HRESULT 0x" + String::num_int64((uint32_t)rc, 16) + ".");

	return godot_plugins_initialize;
}
#endif

} // namespace

bool GDMono::should_initialize() {
#ifdef TOOLS_ENABLED
	// The editor always needs to initialize the .NET module for now.
	return true;
#else
	return OS::get_singleton()->has_feature("dotnet");
#endif
}

static bool _on_core_api_assembly_loaded() {
	if (!GDMonoCache::godot_api_cache_updated) {
		return false;
	}

	bool debug;
#ifdef DEBUG_ENABLED
	debug = true;
#else
	debug = false;
#endif // DEBUG_ENABLED

	GDMonoCache::managed_callbacks.GD_OnCoreApiAssemblyLoaded(debug);

	return true;
}

#ifdef GLES3_ENABLED
// Loads the managed Borealis 3D renderer and registers it with drivers/borealis. Nothing is registered (3D draws nothing,
// with one warning) when the renderer is not installed, the rendering is dummy or headless, or loading fails.
void GDMono::_register_borealis_backend() {
	if (!GDMonoCache::managed_callbacks.BorealisBridge_Initialize) {
		return;
	}
	DisplayServer *display = DisplayServer::get_singleton();
	if (!display || display->get_name() == "headless" || OS::get_singleton()->get_current_rendering_driver_name() == "dummy" || OS::get_singleton()->get_current_rendering_method() == "dummy") {
		return;
	}

	// <GodotSharp>/Borealis next to the editor, or <data folder of the game>/Borealis in an exported game.
	Vector<String> candidates;
	candidates.push_back(OS::get_singleton()->get_executable_path().get_base_dir().path_join("GodotSharp").path_join("Borealis"));
#ifdef MACOS_ENABLED
	candidates.push_back(OS::get_singleton()->get_bundle_resource_dir().path_join("GodotSharp").path_join("Borealis"));
#endif
	candidates.push_back(GodotSharpDirs::get_api_assemblies_dir().path_join("Borealis"));
	String borealis_dir;
	for (const String &candidate : candidates) {
		if (FileAccess::exists(candidate.path_join("Iron.Borealis.dll"))) {
			borealis_dir = candidate;
			break;
		}
	}
	if (borealis_dir.is_empty()) {
		print_verbose(".NET: Iron.Borealis.dll was not found, the 3D renderer is not available.");
		return;
	}

	// The cache of compiled shaders and pipelines must be writable: the editor cache folder, user:// for games.
	String cache_dir;
#ifdef TOOLS_ENABLED
	if (Engine::get_singleton()->is_editor_hint() && EditorPaths::get_singleton() && EditorPaths::get_singleton()->are_paths_valid()) {
		cache_dir = EditorPaths::get_singleton()->get_cache_dir().path_join("borealis");
	}
#endif
	if (cache_dir.is_empty()) {
		cache_dir = OS::get_singleton()->get_user_data_dir().path_join(".borealis");
	}
	DirAccess::make_dir_recursive_absolute(cache_dir);

#if defined(WINDOWS_ENABLED)
	const char *native_folder = "win64";
#elif defined(MACOS_ENABLED)
	const char *native_folder = "osxarm64";
#else
	const char *native_folder = "linuxsteamrt64";
#endif
	BorealisBackendPaths paths;
	paths.content_root = borealis_dir.path_join("game");
	paths.native_dir = paths.content_root.path_join("bin").path_join(native_folder);
	paths.cache_dir = cache_dir;

	static BorealisBackendFunctions functions;
	functions = BorealisBackendFunctions();
	String dir = borealis_dir;
	if (!GDMonoCache::managed_callbacks.BorealisBridge_Initialize(&functions, &dir) || !functions.initialize || !functions.render) {
		WARN_PRINT(".NET: Could not load the Borealis 3D renderer from " + borealis_dir + ", 3D is not drawn.");
		return;
	}
	borealis_backend_set_paths(paths);
	borealis_backend_register(&functions);
	print_verbose(".NET: Borealis 3D renderer registered from " + borealis_dir);
}
#endif

void GDMono::initialize() {
	print_verbose(".NET: Initializing module...");

#if defined(TOOLS_ENABLED) || defined(DEBUG_ENABLED)
	// C# hot reload applies method body edits as Edit and Continue deltas
	// (MetadataUpdater.ApplyUpdate). CoreCLR only accepts them for modules that
	// are marked modifiable, and reads this variable once while it starts, so it
	// must be set before the runtime is created. Never override a value the user
	// chose, and never enable it for release templates.
	if (OS::get_singleton()->get_environment("IRON_CSHARP_HOT_RELOAD") == "1" && !OS::get_singleton()->has_environment("DOTNET_MODIFIABLE_ASSEMBLIES")) {
		OS::get_singleton()->set_environment("DOTNET_MODIFIABLE_ASSEMBLIES", "debug");
	}
#endif

	_init_godot_api_hashes();

	godot_plugins_initialize_fn godot_plugins_initialize = nullptr;

#if !defined(APPLE_EMBEDDED_ENABLED)
	// Check that the .NET assemblies directory exists before trying to use it.
	if (!DirAccess::exists(GodotSharpDirs::get_api_assemblies_dir())) {
		report_dotnet_problem(RTR(".NET assemblies not found"), vformat(RTR("Unable to find the .NET assemblies directory.\nMake sure the '%s' directory exists and contains the .NET assemblies."), GodotSharpDirs::get_api_assemblies_dir()));
		ERR_FAIL_MSG(".NET: Assemblies not found");
	}
#endif

	if (load_hostfxr(hostfxr_dll_handle)) {
		godot_plugins_initialize = initialize_hostfxr_and_godot_plugins(runtime_initialized);
		ERR_FAIL_NULL(godot_plugins_initialize);
	} else {
#if !defined(TOOLS_ENABLED)
		if (load_coreclr(coreclr_dll_handle)) {
			godot_plugins_initialize = initialize_coreclr_and_godot_plugins(runtime_initialized);
		} else {
			void *dll_handle = nullptr;
			godot_plugins_initialize = try_load_native_aot_library(dll_handle);
			if (godot_plugins_initialize != nullptr) {
				runtime_initialized = true;
			}
		}

		if (godot_plugins_initialize == nullptr) {
			ERR_FAIL_MSG(".NET: Failed to load hostfxr");
		}
#else

		// Show a message box to the user to make the problem explicit (and explain a potential crash).
		report_dotnet_problem(TTR("Failed to load .NET runtime"), TTR("Unable to load .NET runtime, specifically hostfxr.\nC# features are disabled until .NET is installed.\n\nPlease install the .NET SDK 11.0 or later from https://get.dot.net and restart Iron Engine."));
		ERR_FAIL_MSG(".NET: Failed to load hostfxr");
#endif
	}

	int32_t interop_funcs_size = 0;
	const void **interop_funcs = godotsharp::get_runtime_interop_funcs(interop_funcs_size);

	GDMonoCache::ManagedCallbacks managed_callbacks{};

	void *godot_dll_handle = nullptr;

#if defined(UNIX_ENABLED) && !defined(MACOS_ENABLED) && !defined(APPLE_EMBEDDED_ENABLED)
	// Managed code can access it on its own on other platforms
	godot_dll_handle = dlopen(nullptr, RTLD_NOW);
#endif

#ifdef TOOLS_ENABLED
	gdmono::PluginCallbacks plugin_callbacks_res;
	bool init_ok = godot_plugins_initialize(godot_dll_handle,
			Engine::get_singleton()->is_editor_hint(),
			&plugin_callbacks_res, &managed_callbacks,
			interop_funcs, interop_funcs_size);
	ERR_FAIL_COND_MSG(!init_ok, ".NET: GodotPlugins initialization failed");

	plugin_callbacks = plugin_callbacks_res;
#else
	bool init_ok = godot_plugins_initialize(godot_dll_handle, &managed_callbacks,
			interop_funcs, interop_funcs_size);
	ERR_FAIL_COND_MSG(!init_ok, ".NET: GodotPlugins initialization failed");
#endif

	GDMonoCache::update_godot_api_cache(managed_callbacks);

	print_verbose(".NET: GodotPlugins initialized");

	_on_core_api_assembly_loaded();

#ifdef GLES3_ENABLED
	_register_borealis_backend();
#endif

#ifdef TOOLS_ENABLED
	_try_load_project_assembly();
#endif

	initialized = true;
}

#ifdef TOOLS_ENABLED
void GDMono::_try_load_project_assembly() {
	if (Engine::get_singleton()->is_project_manager_hint()) {
		return;
	}

	// Load the project's main assembly. This doesn't necessarily need to succeed.
	// The game may not be using .NET at all, or if the project does use .NET and
	// we're running in the editor, it may just happen to be it wasn't built yet.
	if (!_load_project_assembly()) {
		if (OS::get_singleton()->is_stdout_verbose()) {
			print_error(".NET: Failed to load project assembly");
		}
	}
}
#endif

void GDMono::_init_godot_api_hashes() {
#ifdef DEBUG_ENABLED
	get_api_core_hash();

#ifdef TOOLS_ENABLED
	get_api_editor_hash();
#endif // TOOLS_ENABLED
#endif // DEBUG_ENABLED
}

#ifdef DEBUG_ENABLED
uint64_t GDMono::get_api_core_hash() {
	if (api_core_hash == 0) {
		api_core_hash = ClassDB::get_api_hash(ClassDB::API_CORE);
	}
	return api_core_hash;
}
#ifdef TOOLS_ENABLED
uint64_t GDMono::get_api_editor_hash() {
	if (api_editor_hash == 0) {
		api_editor_hash = ClassDB::get_api_hash(ClassDB::API_EDITOR);
	}
	return api_editor_hash;
}
#endif // TOOLS_ENABLED
#endif // DEBUG_ENABLED

#ifdef TOOLS_ENABLED
bool GDMono::_load_project_assembly() {
	String assembly_name = Path::get_csharp_project_name();

	String assembly_path = GodotSharpDirs::get_res_temp_assemblies_dir()
								   .path_join(assembly_name + ".dll");
	assembly_path = ProjectSettings::get_singleton()->globalize_path(assembly_path);

	if (!FileAccess::exists(assembly_path)) {
		return false;
	}

	String loaded_assembly_path;
	bool success = plugin_callbacks.LoadProjectAssemblyCallback(assembly_path.utf16().get_data(), &loaded_assembly_path);

	if (success) {
		project_assembly_path = loaded_assembly_path.simplify_path();
		project_assembly_modified_time = FileAccess::get_modified_time(loaded_assembly_path);
	}

	return success;
}
#endif

#ifdef GD_MONO_HOT_RELOAD
void GDMono::reload_failure() {
	if (++project_load_failure_count >= (int)GLOBAL_GET("dotnet/project/assembly_reload_attempts")) {
		// After reloading a project has failed n times in a row, update the path and modification time
		// to stop any further attempts at loading this assembly, which probably is never going to work anyways.
		project_load_failure_count = 0;

		ERR_PRINT_ED(".NET: Giving up on assembly reloading. Please restart the editor if unloading was failing.");

		String assembly_name = Path::get_csharp_project_name();
		String assembly_path = GodotSharpDirs::get_res_temp_assemblies_dir().path_join(assembly_name + ".dll");
		assembly_path = ProjectSettings::get_singleton()->globalize_path(assembly_path);
		project_assembly_path = assembly_path.simplify_path();
		project_assembly_modified_time = FileAccess::get_modified_time(assembly_path);
	}
}

Error GDMono::reload_project_assemblies() {
	ERR_FAIL_COND_V(!runtime_initialized, ERR_BUG);

	finalizing_scripts_domain = true;

	if (!get_plugin_callbacks().UnloadProjectPluginCallback()) {
		ERR_PRINT_ED(".NET: Failed to unload assemblies. Please check https://github.com/godotengine/godot/issues/78513 for more information.");
		reload_failure();
		return FAILED;
	}

	finalizing_scripts_domain = false;

	// Load the project's main assembly. Here, during hot-reloading, we do
	// consider failing to load the project's main assembly to be an error.
	if (!_load_project_assembly()) {
		ERR_PRINT_ED(".NET: Failed to load project assembly.");
		reload_failure();
		return ERR_CANT_OPEN;
	}

	if (project_load_failure_count > 0) {
		project_load_failure_count = 0;
		ERR_PRINT_ED(".NET: Assembly reloading succeeded after failures.");
	}

	return OK;
}
#endif

GDMono::GDMono() {
	singleton = this;
}

GDMono::~GDMono() {
	finalizing_scripts_domain = true;

	if (hostfxr_dll_handle) {
		OS::get_singleton()->close_dynamic_library(hostfxr_dll_handle);
	}
	if (coreclr_dll_handle) {
		OS::get_singleton()->close_dynamic_library(coreclr_dll_handle);
	}

	finalizing_scripts_domain = false;
	runtime_initialized = false;

	singleton = nullptr;
}

namespace MonoBind {

GodotSharp *GodotSharp::singleton = nullptr;

void GodotSharp::reload_assemblies() {
#ifdef GD_MONO_HOT_RELOAD
	CRASH_COND(CSharpLanguage::get_singleton() == nullptr);
	// This method may be called more than once with `call_deferred`, so we need to check
	// again if reloading is needed to avoid reloading multiple times unnecessarily.
	if (CSharpLanguage::get_singleton()->is_assembly_reloading_needed()) {
		CSharpLanguage::get_singleton()->reload_assemblies();
	}
#endif
}

GodotSharp::GodotSharp() {
	singleton = this;
}

GodotSharp::~GodotSharp() {
	singleton = nullptr;
}

} // namespace MonoBind
