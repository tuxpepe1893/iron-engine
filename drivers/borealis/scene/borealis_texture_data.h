/**************************************************************************/
/*  borealis_texture_data.h                                             */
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

#include "core/io/image.h"
#include "core/string/ustring.h"
#include "core/templates/vector.h"
#include "core/variant/variant.h"

// Pixel data of a texture in the wire format of the Borealis frame protocol (drivers/borealis/README.md, "Textures").
struct BorealisTexturePack {
	// "rgba8" or "rgba16f".
	String format;
	int width = 0;
	int height = 0;
	// Number of layers (array layers, cube faces, 3D slices).
	int layers = 0;
	// Number of mip levels per layer (at least 1).
	int mipmaps = 1;
	// All layers, each with all mips (largest first), rows top to bottom, tightly packed.
	PackedByteArray data;
};

// Converts one image per layer (a single image for a 2D texture) to the wire format: compressed images are decompressed,
// float formats become "rgba16f", everything else "rgba8". The images are not modified. Returns false if the images
// are empty, differ in size, or cannot be converted.
bool borealis_pack_images(const Vector<Ref<Image>> &p_layers, BorealisTexturePack &r_pack);
