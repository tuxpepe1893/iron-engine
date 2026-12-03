/**************************************************************************/
/*  mcp_resources.h                                                       */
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

/**
 * @file mcp_resources.h
 *
 * MCP resources (read-only project and engine data under iron:// URIs) and prompts (task playbooks for agents).
 */

#include "core/error/error_list.h"
#include "core/string/ustring.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"

class MCPTools;

class MCPResources {
public:
	/// Resources that exist right now (docs only when the project has AGENTS.md / LLMS.md).
	static Array list_resources();
	static Array list_resource_templates();
	/// Fills r_content with {uri, mimeType, text}. ERR_DOES_NOT_EXIST for an unknown or unavailable URI.
	static Error read_resource(MCPTools *p_tools, const String &p_uri, Dictionary &r_content, String &r_error);

	static Array list_prompts();
	/// Fills r_result with {description, messages}. ERR_INVALID_PARAMETER for an unknown prompt or a missing argument.
	static Error get_prompt(const String &p_name, const Dictionary &p_arguments, Dictionary &r_result, String &r_error);

	/// A name that is safe in a path, a branch name and a shell command: lower case [a-z0-9-], every other run of
	/// characters one '-', no leading or trailing '-', at most 48 characters, "feature" when nothing is left.
	static String make_slug(const String &p_name);
};
