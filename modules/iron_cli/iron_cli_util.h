/**************************************************************************/
/* iron_cli_util.h                                                        */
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

#pragma once

// Iron CLI: helpers shared by the command groups.

#include "core/object/object.h"
#include "core/string/ustring.h"
#include "core/templates/list.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"
#include "core/variant/variant.h"

namespace IronCLIUtil {

// Panorama is reached only through ClassDB/Engine reflection. Tests point these at mock classes.
extern String panorama_server_name; // "PanoramaServer"
extern String panorama_view_class; // "PanoramaView"
bool panorama_available();
Object *panorama_server();

// GodotSharp next to the engine binary, its NuGet feed and the package version this engine builds against.
String godot_sharp_dir();
String nuget_feed_dir();
String godot_sharp_package_version();
// NuGet.Config text for a C# project: only the engine feed (left out when p_feed is empty) and nuget.org. `iron project create`
// and `iron build` write it.
String nuget_config_text(const String &p_feed);
// The NuGet global packages folder ($NUGET_PACKAGES, else ~/.nuget/packages).
String nuget_packages_dir();
// The existing local directories listed as package sources in a NuGet.Config (relative ones resolved against the file).
Vector<String> nuget_config_local_sources(const String &p_config_path);
// Engine builds share one package version, and NuGet keeps the first copy of a version it saw. For every package in
// the given feeds (an earlier feed wins) removes from the global packages folder the cached copy when its .nupkg
// differs from the feed's (only that id and version, nothing else) so the next restore extracts the current one. Pass
// the feeds restore will really use: the project's NuGet.Config sources, else the engine feed. Returns the removed
// "<id> <version>" entries.
Array evict_stale_nuget_packages(const Vector<String> &p_feeds);
// True when git ignores NuGet.Config in the project folder (a project made by Iron: the file holds a machine specific
// path). Asks `git check-ignore`, so a .gitignore higher up in the repository counts; without git, or outside a
// repository, only the project folder's own .gitignore is read.
bool gitignore_ignores_nuget_config(const String &p_project_dir);
// The target framework of new C# projects and the SDK major version it needs. Keep in sync with
// MINIMUM_TARGET_FRAMEWORK in modules/mono/build_scripts/build_assemblies.py (the C# side reads it from there).
String dotnet_target_framework();
int dotnet_minimum_sdk_major();

// The last line of a child's stdout that parses as a JSON object (a CLI envelope), or null.
Variant last_envelope(const String &p_output);

Array list_to_array(const List<String> &p_list);

// Whether a window can be opened (--background rendering): always on Windows and macOS, on Linux/BSD when DISPLAY or
// WAYLAND_DISPLAY is set.
bool display_available();

// Runs in a process that owns a renderer. Returns {requested_driver, driver, fell_back, backend, adapter, vendor,
// api_version}. requested_driver is p_requested_driver (the --rendering-driver the parent started this process with;
// the engine forgets it once it falls back), else the project setting; fell_back is
// true when the engine switched to another driver (the engine prints a warning for it, see
// add_rendering_fallback_warnings). backend is RenderingServer.get_video_adapter_backend, for example "Vulkan (Zink)".
Dictionary rendering_info(const String &p_requested_driver);
// Parent side of a render child. When r_result reports a fallback (fell_back), adds a summary and the engine's own
// warnings about the rendering driver found in p_child_output (stdout and stderr of the child) to
// r_result["warnings"] (created when missing, entries are strings) and stores the reason as r_result["fallback_reason"].
void add_rendering_fallback_warnings(Dictionary &r_result, const String &p_child_output);
// The engine warnings in p_output (a child's stdout and stderr, or a log file) that are about the rendering driver
// (fallbacks, missing Vulkan or ANGLE), as strings.
Array rendering_driver_warnings(const String &p_output);
// Engine command-line arguments for a --rendering-driver flag (empty when the flag is not set).
List<String> rendering_driver_args(const String &p_driver);

Dictionary project_info();
Dictionary csharp_info();
String sanitize_identifier(const String &p_name);
Error write_text_file(const String &p_path, const String &p_text);

} // namespace IronCLIUtil
