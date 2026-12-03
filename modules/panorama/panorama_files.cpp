/**************************************************************************/
/*  panorama_files.cpp                                                    */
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

// Panorama UI: reading layout, style and script files, including the embedded menu kit.
#include "panorama_view.h"

#include "core/io/file_access.h"

const char *PANORAMA_KIT_PREFIX = "panorama://menu_kit/";

// A project may override any kit file by putting a file of the same name here.
static const char *KIT_OVERRIDE_DIR = "res://ui/menus/";

#include "menu_kit/menu_kit.gen.h"

const PanoramaKitFile *panorama_get_kit_files(int &r_count) {
	r_count = sizeof(panorama_kit_table) / sizeof(panorama_kit_table[0]);
	return panorama_kit_table;
}

String panorama_get_kit_text(const String &p_name, bool *r_found) {
	for (const PanoramaKitFile &f : panorama_kit_table) {
		if (p_name == f.name) {
			if (r_found) {
				*r_found = true;
			}
			return String::utf8(reinterpret_cast<const char *>(f.data), f.size);
		}
	}
	if (r_found) {
		*r_found = false;
	}
	return String();
}

String panorama_get_dom_prelude() {
	return panorama_get_kit_text("@dom.js");
}

// The project's copy of a kit file (res://ui/menus/<file>), or an empty string.
static String _kit_override(const String &p_path) {
	String override_path = String(KIT_OVERRIDE_DIR) + p_path.substr(String(PANORAMA_KIT_PREFIX).length());
	return FileAccess::exists(override_path) ? override_path : String();
}

String panorama_read_text(const String &p_path, Error *r_error) {
	if (p_path.begins_with(PANORAMA_KIT_PREFIX)) {
		String override_path = _kit_override(p_path);
		if (!override_path.is_empty()) {
			return FileAccess::get_file_as_string(override_path, r_error);
		}
		bool found = false;
		String text = panorama_get_kit_text(p_path.substr(String(PANORAMA_KIT_PREFIX).length()), &found);
		if (r_error) {
			*r_error = found ? OK : ERR_FILE_NOT_FOUND;
		}
		return text;
	}
	return FileAccess::get_file_as_string(p_path, r_error);
}

bool panorama_file_exists(const String &p_path) {
	if (p_path.begins_with(PANORAMA_KIT_PREFIX)) {
		bool found = false;
		(void)panorama_get_kit_text(p_path.substr(String(PANORAMA_KIT_PREFIX).length()), &found);
		return found || !_kit_override(p_path).is_empty();
	}
	return FileAccess::exists(p_path);
}

uint64_t panorama_file_modified_time(const String &p_path) {
	if (p_path.begins_with(PANORAMA_KIT_PREFIX)) {
		String override_path = _kit_override(p_path);
		return override_path.is_empty() ? 0 : FileAccess::get_modified_time(override_path);
	}
	return FileAccess::get_modified_time(p_path);
}
