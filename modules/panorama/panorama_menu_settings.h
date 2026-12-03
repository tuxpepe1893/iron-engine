/**************************************************************************/
/*  panorama_menu_settings.h                                              */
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

// Panorama UI: game settings (video, audio, controls, gameplay) read from and applied to the engine, and
// persisted in a ConfigFile. Shared by PanoramaGameMenu and PanoramaServer (applying saved settings at startup).

#include "core/error/error_list.h"
#include "core/string/ustring.h"
#include "core/variant/dictionary.h"

namespace PanoramaMenuSettings {

// The default settings file.
extern const char *DEFAULT_PATH;

// The settings as the menus show them: the current engine state (and the saved values the engine does not
// report) plus metadata: which audio buses exist, loaded locales, bindable actions.
Dictionary get_settings(const String &p_path);
// Applies the keys present in p_settings (same layout as get_settings) and saves them to p_path when it is
// not empty.
Error apply_settings(const Dictionary &p_settings, const String &p_path);
// Applies the file at p_path if it exists.
Error apply_saved(const String &p_path);
// Restores the project's default input bindings and removes the saved [controls] section.
Error reset_controls(const String &p_path);
// Frees the brightness overlay (module shutdown).
void shutdown();

} // namespace PanoramaMenuSettings
