/**************************************************************************/
/*  textures.js                                                           */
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

// Engine textures (GL texture names owned by the GLES3 texture storage) as three.js textures.
//
// The C++ side wraps the GL texture with ThreeRuntime::wrap_external_texture() and sends an integer handle
// ({ h: handle, w, ht, srgb }). There is no CPU copy and no upload: three.js just binds the existing GL texture.
// Sampling state (filter, repeat) is set by the C++ side on the GL texture itself.

import * as THREE from "three";
import { texture as glTexture } from "iron/gl";

// Engine textures hold the raw, non decoded bytes. three.js only decodes sRGB in the shader for "video"
// textures (the DECODE_VIDEO_TEXTURE path of map and emissiveMap), so color textures claim to be videos.
class IronTexture extends THREE.ExternalTexture {
	constructor(handle, srgb) {
		super(glTexture(handle));
		this.ironHandle = handle;
		this.generateMipmaps = false;
		if (srgb) {
			this.colorSpace = THREE.SRGBColorSpace;
			this.isVideoTexture = true;
		}
	}

	update() {}
}

// Creates a three.js texture for a texture description of a material.
// `slot` options: srgb (default: the description's hint), channel (uv set).
export function makeTexture(desc, srgb) {
	if (!desc || !desc.h) {
		return null;
	}
	const tex = new IronTexture(desc.h, !!srgb);
	tex.wrapS = THREE.RepeatWrapping;
	tex.wrapT = THREE.RepeatWrapping;
	return tex;
}
