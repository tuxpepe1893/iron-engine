/**************************************************************************/
/*  object_id_bindings.cpp                                                */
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

#include <godot_cpp/classes/physics_test_motion_parameters2d.hpp>
#include <godot_cpp/classes/physics_test_motion_parameters3d.hpp>

#include <type_traits>

using namespace godot;

// A narrowing wrapper may still compile its own implementation. Check the
// public signatures clients actually see against native uint64_t object IDs.
static_assert(std::is_same_v<decltype(&PhysicsTestMotionParameters2D::get_exclude_objects),
		TypedArray<uint64_t> (PhysicsTestMotionParameters2D::*)() const>);
static_assert(std::is_same_v<decltype(&PhysicsTestMotionParameters2D::set_exclude_objects),
		void (PhysicsTestMotionParameters2D::*)(const TypedArray<uint64_t> &)>);
static_assert(std::is_same_v<decltype(&PhysicsTestMotionParameters3D::get_exclude_objects),
		TypedArray<uint64_t> (PhysicsTestMotionParameters3D::*)() const>);
static_assert(std::is_same_v<decltype(&PhysicsTestMotionParameters3D::set_exclude_objects),
		void (PhysicsTestMotionParameters3D::*)(const TypedArray<uint64_t> &)>);
