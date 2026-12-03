/**************************************************************************/
/*  test_rendering_driver_names.cpp                                       */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_rendering_driver_names)

#include "core/os/os.h"
#include "servers/rendering/rendering_driver_names.h"

namespace TestRenderingDriverNames {

// Saves the environment variables the Vulkan backend touches and restores them when the test ends.
struct EnvGuard {
	struct Entry {
		const char *name;
		bool had_value;
		String value;
	};
	Vector<Entry> entries;

	EnvGuard() {
		for (const char *name : { "MESA_LOADER_DRIVER_OVERRIDE", "VK_DRIVER_FILES", "VK_ICD_FILENAMES" }) {
			Entry e;
			e.name = name;
			e.had_value = OS::get_singleton()->has_environment(name);
			e.value = e.had_value ? OS::get_singleton()->get_environment(name) : String();
			entries.push_back(e);
			OS::get_singleton()->unset_environment(name);
		}
	}
	~EnvGuard() {
		for (const Entry &e : entries) {
			if (e.had_value) {
				OS::get_singleton()->set_environment(e.name, e.value);
			} else {
				OS::get_singleton()->unset_environment(e.name);
			}
		}
	}
};

TEST_CASE("[RenderingDriverNames] Driver families") {
	using namespace RenderingDriverNames;
	for (const String d : { "opengl3", "opengl3_es", "opengl3_angle", "vulkan", "metal" }) {
		CHECK_MESSAGE(is_gl_family(d), d);
	}
	CHECK_FALSE(is_gl_family("dummy"));
	CHECK_FALSE(is_gl_family("d3d12"));
	CHECK_FALSE(is_gl_family(""));

	for (const String d : { "vulkan", "metal", "opengl3_angle" }) {
		CHECK_MESSAGE(is_translated(d), d);
	}
	CHECK_FALSE(is_translated("opengl3"));
	CHECK_FALSE(is_translated("opengl3_es"));
	CHECK_FALSE(is_translated("dummy"));

	CHECK(is_vulkan("vulkan"));
	CHECK(is_vulkan("Vulkan"));
	CHECK_FALSE(is_vulkan("metal"));
	CHECK_FALSE(is_vulkan("opengl3"));
}

TEST_CASE("[RenderingDriverNames] Canonical names") {
	using namespace RenderingDriverNames;
	CHECK(canonical("Vulkan") == "vulkan");
	CHECK(canonical("  METAL ") == "metal");
	CHECK(canonical("opengl3_ES") == "opengl3_es");
	CHECK(is_gl_family("VULKAN"));
	CHECK(get_fallback_driver() == "opengl3");
	CHECK(is_gl_family(get_fallback_driver()));
	CHECK_FALSE(is_translated(get_fallback_driver()));
}

TEST_CASE("[RenderingDriverNames] Zink identification") {
	using namespace RenderingDriverNames;
	// EGL_MESA_query_driver is authoritative when present.
	CHECK(is_zink_identity("zink", String()));
	CHECK(is_zink_identity("Zink", "llvmpipe"));
	CHECK_FALSE(is_zink_identity("swrast", "zink Vulkan 1.4(llvmpipe)"));
	CHECK_FALSE(is_zink_identity("radeonsi", "AMD Radeon"));
	// Without it, GL_RENDERER decides. Mesa silently falls back to llvmpipe when Zink finds no device.
	CHECK(is_zink_identity(String(), "zink Vulkan 1.4(llvmpipe (LLVM 20.1.2, 256 bits) (MESA_LLVMPIPE))"));
	CHECK_FALSE(is_zink_identity(String(), "llvmpipe (LLVM 20.1.2, 256 bits)"));
	CHECK_FALSE(is_zink_identity(String(), String()));
}

TEST_CASE("[RenderingDriverNames] Backend name from GL_RENDERER") {
	using namespace RenderingDriverNames;
	CHECK(backend_from_gl_renderer("zink Vulkan 1.4(llvmpipe (LLVM 20.1.2, 256 bits) (MESA_LLVMPIPE))") == "Vulkan (Zink)");
	CHECK(backend_from_gl_renderer("ANGLE (Apple, ANGLE Metal Renderer: Apple M2, Unspecified Version)") == "Metal (ANGLE)");
	CHECK(backend_from_gl_renderer("ANGLE (Google, Vulkan 1.3.0 (SwiftShader Device (Subzero) (0x0000C0DE)), SwiftShader driver)") == "Vulkan (ANGLE)");
	CHECK(backend_from_gl_renderer("ANGLE (NVIDIA, NVIDIA GeForce RTX 3060 Direct3D11 vs_5_0 ps_5_0, D3D11)") == "Direct3D 11 (ANGLE)");
	CHECK(backend_from_gl_renderer("ANGLE (Intel, Mesa Intel(R) UHD, OpenGL 4.6)") == "ANGLE");
	// Native drivers return an empty string; the caller decides between OpenGL and OpenGL ES.
	CHECK(backend_from_gl_renderer("llvmpipe (LLVM 20.1.2, 256 bits)").is_empty());
	CHECK(backend_from_gl_renderer("NVIDIA GeForce RTX 3060/PCIe/SSE2").is_empty());
	CHECK(backend_from_gl_renderer(String()).is_empty());
}

TEST_CASE("[RenderingDriverNames] Vulkan backend environment is set and restored") {
	EnvGuard guard;
	OS *os = OS::get_singleton();

	RenderingDriverNames::VulkanBackendEnvironment env;
	CHECK_FALSE(env.is_applied());
	env.apply("/opt/icd/test_icd.json");
	CHECK(env.is_applied());
	CHECK(os->get_environment("MESA_LOADER_DRIVER_OVERRIDE") == "zink");
	CHECK(os->get_environment("VK_DRIVER_FILES") == "/opt/icd/test_icd.json");
	CHECK_FALSE(os->has_environment("VK_ICD_FILENAMES"));

	env.restore();
	CHECK_FALSE(env.is_applied());
	CHECK_FALSE(os->has_environment("MESA_LOADER_DRIVER_OVERRIDE"));
	CHECK_FALSE(os->has_environment("VK_DRIVER_FILES"));

	// A second restore is a no-op.
	env.restore();
	CHECK_FALSE(os->has_environment("MESA_LOADER_DRIVER_OVERRIDE"));
}

TEST_CASE("[RenderingDriverNames] Vulkan backend environment without an ICD setting") {
	EnvGuard guard;
	OS *os = OS::get_singleton();

	RenderingDriverNames::VulkanBackendEnvironment env;
	env.apply(String());
	CHECK(os->get_environment("MESA_LOADER_DRIVER_OVERRIDE") == "zink");
	CHECK_FALSE(os->has_environment("VK_DRIVER_FILES"));
	env.restore();
	CHECK_FALSE(os->has_environment("MESA_LOADER_DRIVER_OVERRIDE"));
}

TEST_CASE("[RenderingDriverNames] Vulkan backend environment keeps user values") {
	EnvGuard guard;
	OS *os = OS::get_singleton();

	SUBCASE("User selected a Mesa driver") {
		os->set_environment("MESA_LOADER_DRIVER_OVERRIDE", "radeonsi");
		RenderingDriverNames::VulkanBackendEnvironment env;
		env.apply("/opt/icd/test_icd.json");
		CHECK(os->get_environment("MESA_LOADER_DRIVER_OVERRIDE") == "radeonsi");
		CHECK(os->get_environment("VK_DRIVER_FILES") == "/opt/icd/test_icd.json");
		env.restore();
		CHECK(os->get_environment("MESA_LOADER_DRIVER_OVERRIDE") == "radeonsi");
		CHECK_FALSE(os->has_environment("VK_DRIVER_FILES"));
	}

	SUBCASE("User selected an ICD with VK_DRIVER_FILES") {
		os->set_environment("VK_DRIVER_FILES", "/user/icd.json");
		RenderingDriverNames::VulkanBackendEnvironment env;
		env.apply("/opt/icd/test_icd.json");
		CHECK(os->get_environment("VK_DRIVER_FILES") == "/user/icd.json");
		CHECK(os->get_environment("MESA_LOADER_DRIVER_OVERRIDE") == "zink");
		env.restore();
		CHECK(os->get_environment("VK_DRIVER_FILES") == "/user/icd.json");
		CHECK_FALSE(os->has_environment("MESA_LOADER_DRIVER_OVERRIDE"));
	}

	SUBCASE("User selected an ICD with VK_ICD_FILENAMES") {
		os->set_environment("VK_ICD_FILENAMES", "/user/old_icd.json");
		RenderingDriverNames::VulkanBackendEnvironment env;
		env.apply("/opt/icd/test_icd.json");
		CHECK_FALSE(os->has_environment("VK_DRIVER_FILES"));
		CHECK(os->get_environment("VK_ICD_FILENAMES") == "/user/old_icd.json");
		env.restore();
		CHECK(os->get_environment("VK_ICD_FILENAMES") == "/user/old_icd.json");
	}
}

TEST_CASE("[RenderingDriverNames] Vulkan ICD alone does not select Zink") {
	EnvGuard guard;
	OS *os = OS::get_singleton();

	RenderingDriverNames::VulkanBackendEnvironment env;
	env.apply_icd("/opt/icd/test_icd.json");
	CHECK(env.is_applied());
	CHECK(os->get_environment("VK_DRIVER_FILES") == "/opt/icd/test_icd.json");
	CHECK_FALSE(os->has_environment("MESA_LOADER_DRIVER_OVERRIDE"));
	env.restore();
	CHECK_FALSE(os->has_environment("VK_DRIVER_FILES"));

	// An empty setting changes nothing.
	env.apply_icd(String());
	CHECK_FALSE(env.is_applied());
}

} // namespace TestRenderingDriverNames
