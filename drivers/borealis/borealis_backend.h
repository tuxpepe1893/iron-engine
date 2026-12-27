/**************************************************************************/
/*  borealis_backend.h                                                    */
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

#pragma once

// The contract between the engine (drivers/borealis/scene, a data pump) and the managed Borealis renderer
// (drivers/borealis/managed/Iron.Borealis). drivers/ cannot depend on modules/mono: modules/mono fills a
// BorealisBackendFunctions through GodotPlugins once .NET runs and registers it here. The protocol of the frame
// dictionary is documented in drivers/borealis/README.md.

#include "core/variant/variant.h"

#include <stdint.h>

#define BOREALIS_BACKEND_ABI_VERSION 1

// The image a render produced. The memory belongs to the backend and stays valid until the next render() or shutdown().
struct BorealisRenderOutput {
	int32_t width = 0;
	int32_t height = 0;
	int32_t format = 0; // 0: RGBA16F, linear (scene referred, not tone mapped), premultiplied alpha is not used.
	int32_t flags = 0; // bit 0: the rows are bottom-up (row 0 is the bottom of the image, like OpenGL).
	const void *pixels = nullptr;
	int64_t row_pitch = 0; // Bytes between the starts of two rows.
};

#define BOREALIS_OUTPUT_FLAG_BOTTOM_UP 1
// An optional tightly packed D32F reverse-Z plane immediately follows the color rows.
#define BOREALIS_OUTPUT_FLAG_DEPTH 2

// Copied by the engine to RenderingServer.viewport_get_render_info.
struct BorealisRenderStats {
	int64_t calls = 0;
	int64_t primitives = 0;
	int64_t shadow_objects = 0;
	int64_t shadow_calls = 0;
	int64_t shadow_primitives = 0;
};

// All functions are called on the rendering thread, never concurrently. The Variant pointers are only valid during the
// call. Strings are UTF-8, NUL terminated.
struct BorealisBackendFunctions {
	uint32_t abi_version = BOREALIS_BACKEND_ABI_VERSION;

	// content_root: Borealis' "game" folder (core/shaders, bin/<native>/libslang). native_dir: the folder with the Slang
	// libraries. cache_dir: a writable folder for shader and pipeline caches. settings: Dictionary of the
	// rendering/borealis/* project settings (key without the prefix). Returns false if the renderer cannot start (no
	// Vulkan device, missing Slang): 3D then draws nothing.
	bool (*initialize)(const char *p_content_root_utf8, const char *p_native_dir_utf8, const char *p_cache_dir_utf8, const Variant *p_settings_dictionary);

	// Renders one viewport. p_frame is the frame Dictionary. Returns false on failure (nothing is drawn).
	bool (*render)(const Variant *p_frame_dictionary, BorealisRenderOutput *r_output, BorealisRenderStats *r_stats);

	// Optional (may be null): frees resources outside of a render (same layout as the "freed" entry of a frame).
	void (*free_resources)(const Variant *p_freed_dictionary);

	void (*shutdown)();
};

// Where the backend finds its content. Set by modules/mono before borealis_backend_register(); passed to initialize().
// (Additive extension of the contract: the folders are not known to drivers/.)
struct BorealisBackendPaths {
	String content_root; // Borealis' "game" folder.
	String native_dir; // The folder with the Slang libraries.
	String cache_dir; // Writable folder for shader and pipeline caches.
};

void borealis_backend_set_paths(const BorealisBackendPaths &p_paths);
const BorealisBackendPaths &borealis_backend_get_paths();

// Registers the backend (modules/mono, after the managed side is loaded). The struct is copied.
void borealis_backend_register(const BorealisBackendFunctions *p_functions);

// The registered backend, or nullptr (also if the ABI version does not match).
const BorealisBackendFunctions *borealis_backend_get();
