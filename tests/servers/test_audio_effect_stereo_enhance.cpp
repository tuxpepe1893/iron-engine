/**************************************************************************/
/*  test_audio_effect_stereo_enhance.cpp                                  */
/**************************************************************************/
/*                         This file is part of:                          */
/*                             GODOT ENGINE                               */
/*                        https://godotengine.org                         */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_audio_effect_stereo_enhance)

#include "servers/audio/audio_server.h"
#include "servers/audio/effects/audio_effect_stereo_enhance.h"

namespace TestAudioEffectStereoEnhance {

TEST_CASE("[Audio][AudioEffectStereoEnhance] A fresh instance does not output uninitialized delay memory") {
	// Leave dirty memory of the size class of the ring buffer on the heap, so that an unzeroed buffer is very likely to read garbage.
	for (int attempt = 0; attempt < 4; attempt++) {
		// The ring buffer holds 2^12 floats at 44.1 kHz; dirty a few neighbouring sizes to cover allocator rounding.
		for (size_t dirty_size = 16384 - 64; dirty_size <= 16384 + 64; dirty_size += 16) {
			void *dirty = memalloc(dirty_size);
			memset(dirty, 0xFF, dirty_size);
			memfree(dirty);
		}

		Ref<AudioEffectStereoEnhance> effect;
		effect.instantiate();
		effect->set_time_pullout(40.0f); // The right channel is delayed by 40 ms, all of which comes from the ring buffer.
		Ref<AudioEffectInstance> instance = effect->instantiate();
		REQUIRE(instance.is_valid());

		const int frame_count = 4096;
		Vector<AudioFrame> silence;
		silence.resize(frame_count);
		Vector<AudioFrame> out;
		out.resize(frame_count);
		for (int i = 0; i < frame_count; i++) {
			silence.write[i] = AudioFrame(0, 0);
			out.write[i] = AudioFrame(1, 1);
		}

		instance->process(silence.ptr(), out.ptrw(), frame_count);

		bool all_zero = true;
		for (int i = 0; i < frame_count; i++) {
			if (out[i].left != 0.0f || out[i].right != 0.0f) {
				all_zero = false;
				break;
			}
		}
		CHECK_MESSAGE(all_zero, "Silence in must be silence out.");
	}
}

TEST_CASE("[Audio][AudioEffectStereoEnhance] Surround mode of a fresh instance is silent for silence") {
	Ref<AudioEffectStereoEnhance> effect;
	effect.instantiate();
	effect->set_surround(1.0f);
	effect->set_time_pullout(30.0f);
	Ref<AudioEffectInstance> instance = effect->instantiate();

	const int frame_count = 4096;
	Vector<AudioFrame> silence;
	silence.resize(frame_count);
	Vector<AudioFrame> out;
	out.resize(frame_count);
	for (int i = 0; i < frame_count; i++) {
		silence.write[i] = AudioFrame(0, 0);
		out.write[i] = AudioFrame(1, 1);
	}
	instance->process(silence.ptr(), out.ptrw(), frame_count);
	for (int i = 0; i < frame_count; i++) {
		REQUIRE(out[i].left == 0.0f);
		REQUIRE(out[i].right == 0.0f);
	}
}

} // namespace TestAudioEffectStereoEnhance
