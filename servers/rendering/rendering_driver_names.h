/**************************************************************************/
/*  rendering_driver_names.h                                              */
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

#include "core/os/os.h"
#include "core/string/ustring.h"

// Names and helpers for the rendering drivers of the GLES3 (Compatibility) renderer.
//
// Iron has a single renderer. Some drivers are plain GL or GL ES contexts ("opengl3", "opengl3_es"),
// others create the GL ES 3 context on top of another graphics API through a translation layer:
//   - "vulkan": Mesa Zink on Linux/BSD, ANGLE on Windows and macOS.
//   - "metal": ANGLE on macOS.
//   - "opengl3_angle": ANGLE with its platform default (Direct3D 11 on Windows, Metal on macOS).
// "dummy" is the headless driver.

namespace RenderingDriverNames {

inline String get_fallback_driver() {
	return "opengl3";
}

// Lower-cases and trims a user supplied driver name.
inline String canonical(const String &p_driver) {
	return p_driver.strip_edges().to_lower();
}

// Drivers that produce a GL or GL ES context for the GLES3 renderer.
inline bool is_gl_family(const String &p_driver) {
	const String d = canonical(p_driver);
	return d == "opengl3" || d == "opengl3_es" || d == "opengl3_angle" || d == "vulkan" || d == "metal";
}

// Drivers where the GL ES context is translated to another graphics API.
inline bool is_translated(const String &p_driver) {
	const String d = canonical(p_driver);
	return d == "vulkan" || d == "metal" || d == "opengl3_angle";
}

// Drivers that need an environment prepared before the context is created (Mesa Zink on Linux/BSD).
inline bool is_vulkan(const String &p_driver) {
	return canonical(p_driver) == "vulkan";
}

// Decides whether a Mesa EGL display is really running on Zink. `p_egl_driver_name` comes from
// eglGetDisplayDriverName (EGL_MESA_query_driver) and is empty when that extension is missing. In
// that case the GL_RENDERER string is used. Mesa silently falls back to a software rasterizer
// (swrast, llvmpipe) when Zink cannot find a Vulkan device, so a successful eglInitialize proves nothing.
inline bool is_zink_identity(const String &p_egl_driver_name, const String &p_gl_renderer) {
	if (!p_egl_driver_name.is_empty()) {
		return p_egl_driver_name.to_lower() == "zink";
	}
	return p_gl_renderer.to_lower().contains("zink");
}

// Human readable backend name computed from the GL_RENDERER string, for banners and reports.
inline String backend_from_gl_renderer(const String &p_gl_renderer) {
	const String r = p_gl_renderer.to_lower();
	if (r.contains("angle")) {
		if (r.contains("vulkan")) {
			return "Vulkan (ANGLE)";
		}
		if (r.contains("metal")) {
			return "Metal (ANGLE)";
		}
		if (r.contains("direct3d") || r.contains("d3d11")) {
			return "Direct3D 11 (ANGLE)";
		}
		return "ANGLE";
	}
	if (r.contains("zink")) {
		return "Vulkan (Zink)";
	}
	return String();
}

// Environment handling for the Vulkan-backed GL ES context on Linux/BSD (Mesa Zink).
//
// apply() selects Zink through MESA_LOADER_DRIVER_OVERRIDE (unless the user already set it) and
// exports the "rendering/gl_compatibility/vulkan_icd" project setting as VK_DRIVER_FILES (unless
// VK_DRIVER_FILES or VK_ICD_FILENAMES is set). restore() puts every variable it changed back.
// restore() is mandatory when Zink could not be used: otherwise the opengl3 fallback would
// select Zink again and fail the same way.
class VulkanBackendEnvironment {
public:
	static constexpr const char *VAR_DRIVER_OVERRIDE = "MESA_LOADER_DRIVER_OVERRIDE";
	static constexpr const char *VAR_DRIVER_FILES = "VK_DRIVER_FILES";
	static constexpr const char *VAR_ICD_FILENAMES = "VK_ICD_FILENAMES";

private:
	struct Saved {
		bool changed = false;
		bool had_value = false;
		String value;
	};

	Saved driver_override;
	Saved driver_files;

	static void _set(const char *p_var, const String &p_value, Saved &r_saved) {
		OS *os = OS::get_singleton();
		r_saved.changed = true;
		r_saved.had_value = os->has_environment(p_var);
		r_saved.value = r_saved.had_value ? os->get_environment(p_var) : String();
		os->set_environment(p_var, p_value);
	}

	static void _restore(const char *p_var, Saved &r_saved) {
		if (!r_saved.changed) {
			return;
		}
		OS *os = OS::get_singleton();
		if (r_saved.had_value) {
			os->set_environment(p_var, r_saved.value);
		} else {
			os->unset_environment(p_var);
		}
		r_saved = Saved();
	}

public:
	// Exports only the Vulkan ICD (ANGLE on Windows and macOS loads the Vulkan loader itself, no Zink).
	// p_vulkan_icd: path of a Vulkan ICD manifest, may be empty.
	void apply_icd(const String &p_vulkan_icd) {
		OS *os = OS::get_singleton();
		if (!p_vulkan_icd.is_empty() && !os->has_environment(VAR_DRIVER_FILES) && !os->has_environment(VAR_ICD_FILENAMES)) {
			_set(VAR_DRIVER_FILES, p_vulkan_icd, driver_files);
		}
	}

	// Linux/BSD: selects Zink and exports the ICD.
	void apply(const String &p_vulkan_icd) {
		OS *os = OS::get_singleton();
		if (!os->has_environment(VAR_DRIVER_OVERRIDE)) {
			_set(VAR_DRIVER_OVERRIDE, "zink", driver_override);
		}
		apply_icd(p_vulkan_icd);
	}

	void restore() {
		_restore(VAR_DRIVER_OVERRIDE, driver_override);
		_restore(VAR_DRIVER_FILES, driver_files);
	}

	bool is_applied() const {
		return driver_override.changed || driver_files.changed;
	}
};

} // namespace RenderingDriverNames
