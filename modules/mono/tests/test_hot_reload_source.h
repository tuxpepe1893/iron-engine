/**************************************************************************/
/*  test_hot_reload_source.h                                              */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             IRON ENGINE                                */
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

#include "../csharp_script.h"

#include "core/config/project_settings.h"
#include "core/io/dir_access.h"
#include "core/io/file_access.h"
#include "core/os/os.h"
#include "tests/test_macros.h"
#include "tests/test_utils.h"

namespace TestCSharpHotReloadSource {

TEST_CASE("[CSharpHotReload] Hot reload owns the assembly only when its source .csproj exists") {
	String old_resource_path = TestProjectSettingsInternalsAccessor::resource_path();
	String project_folder = TestUtils::get_temp_path("csharp_hot_reload_source");
	TestProjectSettingsInternalsAccessor::resource_path() = project_folder;
	DirAccess::make_dir_recursive_absolute(project_folder);
	const String assembly = project_folder.path_join(".godot/mono/temp/bin/Game.dll");
	const String csproj = project_folder.path_join("Game.csproj");
	const bool had_env = OS::get_singleton()->has_environment("IRON_CSHARP_HOT_RELOAD");
	const String old_env = OS::get_singleton()->get_environment("IRON_CSHARP_HOT_RELOAD");
	const String old_project = OS::get_singleton()->get_environment("IRON_CSHARP_PROJECT");
	OS::get_singleton()->unset_environment("IRON_CSHARP_PROJECT");

	OS::get_singleton()->set_environment("IRON_CSHARP_HOT_RELOAD", "1");
	CHECK_MESSAGE(!CSharpLanguage::hot_reload_owns_assembly(assembly), "No .csproj: the plain assembly loads, so the editor must reload it itself.");
	CHECK_FALSE(CSharpLanguage::hot_reload_owns_assembly(String()));
	{
		Ref<FileAccess> f = FileAccess::open(csproj, FileAccess::WRITE);
		f->store_string("<Project />");
	}
	CHECK(CSharpLanguage::hot_reload_owns_assembly(assembly));
	OS::get_singleton()->set_environment("IRON_CSHARP_HOT_RELOAD", "0");
	CHECK_FALSE(CSharpLanguage::hot_reload_owns_assembly(assembly));

	OS::get_singleton()->set_environment("IRON_CSHARP_HOT_RELOAD", "1");
	OS::get_singleton()->set_environment("IRON_CSHARP_HOT_RELOAD_DECLINED", "1");
	CHECK_MESSAGE(!CSharpLanguage::hot_reload_owns_assembly(assembly), "The managed side could not stage the assembly (a module initializer) and loaded it the plain way.");
	OS::get_singleton()->unset_environment("IRON_CSHARP_HOT_RELOAD_DECLINED");
	CHECK(CSharpLanguage::hot_reload_owns_assembly(assembly));
	OS::get_singleton()->set_environment("IRON_CSHARP_PROJECT", project_folder.path_join("Elsewhere.csproj"));
	CHECK_MESSAGE(!CSharpLanguage::hot_reload_owns_assembly(assembly), "IRON_CSHARP_PROJECT names a file that is missing.");

	OS::get_singleton()->unset_environment("IRON_CSHARP_PROJECT");
	if (!old_project.is_empty()) {
		OS::get_singleton()->set_environment("IRON_CSHARP_PROJECT", old_project);
	}
	if (had_env) {
		OS::get_singleton()->set_environment("IRON_CSHARP_HOT_RELOAD", old_env);
	} else {
		OS::get_singleton()->unset_environment("IRON_CSHARP_HOT_RELOAD");
	}
	DirAccess::remove_file_or_error(csproj);
	DirAccess::remove_absolute(project_folder);
	TestProjectSettingsInternalsAccessor::resource_path() = old_resource_path;
}

} // namespace TestCSharpHotReloadSource
