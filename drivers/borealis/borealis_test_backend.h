/**************************************************************************/
/*  borealis_test_backend.h                                             */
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

#include "borealis_backend.h"

// A backend that renders no scene: it returns a known image so the native path (frame pump, compositor, tone mapping)
// can be tested without .NET or Vulkan. Used by the doctests and by misc/iron/run_borealis_native_test.py, which selects
// it with the environment variable IRON_BOREALIS_TEST_BACKEND, overriding any real backend:
//   none                  Exercise the missing-backend fallback even on machines with a system-wide .NET installation.
//   gradient              R = 2 * x / (w - 1) (up to 2.0, to exercise tone mapping), G = y / (h - 1) with y = 0 the top
//                         row, B = 0.25, A = 1.
//   gradient_bottom_up    The same image stored bottom-up (flag BOREALIS_OUTPUT_FLAG_BOTTOM_UP).
//   constant:R,G,B        Every pixel is (R, G, B, 1) in linear scene referred values.
// Every frame prints one line "BOREALIS_TEST frame ..." (size, region, counts of the resource arrays and visible instances of the frame) so a
// test can check what the pump sent.
struct BorealisTestBackend {
	enum Mode {
		MODE_GRADIENT,
		MODE_GRADIENT_BOTTOM_UP,
		MODE_CONSTANT,
	};

	// The value of the pixel (x, y) (y = 0 is the top row of the image) of the gradient, in linear values.
	static void gradient_pixel(int p_x, int p_y, int p_width, int p_height, float r_rgba[4]);

	// Fills the function table. p_mode and p_constant are read by the functions through the returned table's static state.
	static BorealisBackendFunctions make_functions(Mode p_mode, const float p_constant[3] = nullptr);

	// Parses IRON_BOREALIS_TEST_BACKEND; returns false if the value is not a mode.
	static bool parse_mode(const String &p_value, Mode &r_mode, float r_constant[3]);
};

