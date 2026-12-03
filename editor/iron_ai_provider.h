/**************************************************************************/
/* iron_ai_provider.h                                                     */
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

#ifndef IRON_AI_PROVIDER_H
#define IRON_AI_PROVIDER_H

#include "core/templates/list.h"
#include "core/variant/dictionary.h"

String iron_ai_settings_path();
Dictionary iron_ai_load_settings();
Error iron_ai_save_settings(const Dictionary &p_settings);
String iron_ai_provider_executable(const String &p_provider, const Dictionary &p_settings = Dictionary());
String iron_ai_provider_name(const String &p_provider);
void iron_ai_build_account_arguments(const String &p_provider, const String &p_operation, List<String> &r_args);
void iron_ai_build_task_arguments(const String &p_provider, const String &p_project_path, const String &p_response_path, const String &p_instruction, const String &p_model, const String &p_effort, List<String> &r_args);
Dictionary iron_ai_execute_with_pipe(const String &p_executable, const List<String> &p_args);

#endif
