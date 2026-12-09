/**************************************************************************/
/*  borealis_texture_data.cpp                                           */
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

#include "borealis_texture_data.h"

static bool is_float_format(Image::Format p_format) {
	switch (p_format) {
		case Image::FORMAT_RF:
		case Image::FORMAT_RGF:
		case Image::FORMAT_RGBF:
		case Image::FORMAT_RGBAF:
		case Image::FORMAT_RH:
		case Image::FORMAT_RGH:
		case Image::FORMAT_RGBH:
		case Image::FORMAT_RGBAH:
		case Image::FORMAT_RGBE9995:
			return true;
		default:
			return false;
	}
}

bool borealis_pack_images(const Vector<Ref<Image>> &p_layers, BorealisTexturePack &r_pack) {
	if (p_layers.is_empty()) {
		return false;
	}
	for (const Ref<Image> &layer : p_layers) {
		if (layer.is_null() || layer->is_empty()) {
			return false;
		}
	}

	const Ref<Image> &first = p_layers[0];
	const bool half = is_float_format(first->get_format());
	const Image::Format target = half ? Image::FORMAT_RGBAH : Image::FORMAT_RGBA8;
	const int width = first->get_width();
	const int height = first->get_height();

	// Mip levels: those all layers have.
	int mipmaps = first->get_mipmap_count() + 1;
	for (const Ref<Image> &layer : p_layers) {
		if (layer->get_width() != width || layer->get_height() != height) {
			return false;
		}
		mipmaps = MIN(mipmaps, layer->get_mipmap_count() + 1);
	}

	PackedByteArray out;
	for (const Ref<Image> &layer : p_layers) {
		Ref<Image> image = layer;
		if (image->is_compressed() || image->get_format() != target || image->get_mipmap_count() + 1 != mipmaps) {
			image = layer->duplicate();
			if (image->is_compressed() && image->decompress() != OK) {
				return false;
			}
			if (image->get_format() != target) {
				image->convert(target);
			}
			if (image->get_mipmap_count() + 1 != mipmaps) {
				// Keep the first `mipmaps` levels.
				int64_t size = 0;
				for (int level = 0, w = width, h = height; level < mipmaps; level++, w = MAX(w / 2, 1), h = MAX(h / 2, 1)) {
					size += Image::get_image_data_size(w, h, target, false);
				}
				Vector<uint8_t> cut;
				cut.resize(size);
				memcpy(cut.ptrw(), image->ptr(), size);
				image = Image::create_from_data(width, height, mipmaps > 1, target, cut);
			}
		}
		if (image.is_null() || image->is_empty() || image->get_format() != target) {
			return false;
		}
		const int64_t old_size = out.size();
		out.resize(old_size + image->get_data_size());
		memcpy(out.ptrw() + old_size, image->ptr(), image->get_data_size());
	}

	r_pack.format = half ? "rgba16f" : "rgba8";
	r_pack.width = width;
	r_pack.height = height;
	r_pack.layers = p_layers.size();
	r_pack.mipmaps = mipmaps;
	r_pack.data = out;
	return true;
}
