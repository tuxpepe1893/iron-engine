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

TEST_FORCE_LINK(test_audio_mix_kernels)

#include "core/math/simd.h"
#include "servers/audio/audio_mix_kernels.h"
#include "servers/audio/audio_server.h"
#include "servers/audio/effects/audio_effect_stereo_enhance.h"

namespace TestAudioMixKernels {

struct Rng {
	uint64_t s;
	explicit Rng(uint64_t p_seed) :
			s(p_seed * 0x9E3779B97F4A7C15ull + 0x2545F4914F6CDD1Dull) {}
	uint32_t next() {
		s ^= s << 13;
		s ^= s >> 7;
		s ^= s << 17;
		return uint32_t(s >> 11);
	}
	uint32_t range(uint32_t p_n) { return next() % p_n; }
	float unit() { return float(range(2000001)) / 1000000.0f - 1.0f; }
	AudioFrame frame() {
		// Mostly in range, sometimes beyond the clipping limits.
		const float scale = range(8) == 0 ? 4.0f : 1.0f;
		return AudioFrame(unit() * scale, unit() * scale);
	}
};

static bool same_bits(const AudioFrame *p_a, const AudioFrame *p_b, int p_count) {
	return memcmp(p_a, p_b, sizeof(AudioFrame) * p_count) == 0;
}

template <typename T>
static LocalVector<T> copy_of(const LocalVector<T> &p_src) {
	LocalVector<T> r;
	r.resize(p_src.size());
	for (uint32_t i = 0; i < p_src.size(); i++) {
		r[i] = p_src[i];
	}
	return r;
}

// Runs the body once with the AVX paths forced off and once with the detected features.
template <typename F>
static void for_each_dispatch(F p_func) {
	p_func();
	CPUFeatures::set_override(0);
	p_func();
	CPUFeatures::reset_override();
}

TEST_CASE("[Audio][SIMD] Mixing kernels match the scalar reference") {
	for_each_dispatch([]() {
		Rng rng(21);
		for (int iteration = 0; iteration < 300; iteration++) {
			const int frames = 1 + rng.range(1100);
			LocalVector<AudioFrame> a, b, out;
			a.resize(frames);
			b.resize(frames);
			out.resize(frames);
			for (int k = 0; k < frames; k++) {
				a[k] = rng.frame();
				b[k] = rng.frame();
				out[k] = rng.frame();
			}

			// Conversion to the int32 output format.
			LocalVector<int32_t> pcm, ref_pcm;
			pcm.resize(frames * 2);
			ref_pcm.resize(frames * 2);
			AudioMixKernels::convert_stereo_to_int32(a.ptr(), pcm.ptr(), frames);
			for (int k = 0; k < frames; k++) {
				float l = CLAMP(a[k].left, -1.0, 1.0);
				int32_t vl = l * ((1 << 20) - 1);
				ref_pcm[k * 2] = (vl < 0 ? -1 : 1) * (Math::abs(vl) << 11);
				float r = CLAMP(a[k].right, -1.0, 1.0);
				int32_t vr = r * ((1 << 20) - 1);
				ref_pcm[k * 2 + 1] = (vr < 0 ? -1 : 1) * (Math::abs(vr) << 11);
			}
			CHECK(memcmp(pcm.ptr(), ref_pcm.ptr(), frames * 8) == 0);

			// Volume and peak.
			LocalVector<AudioFrame> vol_a = copy_of(a);
			LocalVector<AudioFrame> ref_vol_a = copy_of(a);
			const float volume = rng.range(8) == 0 ? 0.0f : (rng.unit() + 1.0f);
			AudioFrame peak;
			AudioMixKernels::apply_volume_and_peak(vol_a.ptr(), frames, volume, peak);
			float pl = 0, pr = 0;
			for (int k = 0; k < frames; k++) {
				ref_vol_a[k] *= volume;
				pl = MAX(pl, Math::abs(ref_vol_a[k].left));
				pr = MAX(pr, Math::abs(ref_vol_a[k].right));
			}
			CHECK(same_bits(vol_a.ptr(), ref_vol_a.ptr(), frames));
			CHECK(peak.left == pl);
			CHECK(peak.right == pr);

			// Accumulate.
			LocalVector<AudioFrame> sum = copy_of(out);
			LocalVector<AudioFrame> ref_sum = copy_of(out);
			AudioMixKernels::add_frames(sum.ptr(), b.ptr(), frames);
			for (int k = 0; k < frames; k++) {
				ref_sum[k] += b[k];
			}
			CHECK(same_bits(sum.ptr(), ref_sum.ptr(), frames));

			// Ramped mix.
			const AudioFrame vol_start = rng.frame();
			const AudioFrame vol_final = rng.frame();
			AudioMixKernels::mix_ramped(sum.ptr(), a.ptr(), vol_start, vol_final, frames);
			for (int k = 0; k < frames; k++) {
				float lerp_param = (float)k / frames;
				ref_sum[k] += (vol_final * lerp_param + (1 - lerp_param) * vol_start) * a[k];
			}
			CHECK(same_bits(sum.ptr(), ref_sum.ptr(), frames));
		}
	});
}

TEST_CASE("[Audio][SIMD] EQ kernel matches the scalar band loop and carries filter history") {
	for_each_dispatch([]() {
		Rng rng(22);
		for (int iteration = 0; iteration < 60; iteration++) {
			EQ eq;
			eq.set_mix_rate(rng.range(2) ? 44100 : 48000);
			static const EQ::Preset presets[] = { EQ::PRESET_6_BANDS, EQ::PRESET_8_BANDS, EQ::PRESET_10_BANDS, EQ::PRESET_21_BANDS, EQ::PRESET_31_BANDS };
			eq.set_preset_band_mode(presets[rng.range(5)]);
			const int band_count = eq.get_band_count();
			LocalVector<EQ::BandProcess> procs_l, procs_r;
			LocalVector<float> gains;
			for (int k = 0; k < band_count; k++) {
				procs_l.push_back(eq.get_band_processor(k));
				procs_r.push_back(eq.get_band_processor(k));
				gains.push_back(Math::db_to_linear(rng.unit() * 12.0f));
			}
			LocalVector<EQ::BandProcess> ref_l = copy_of(procs_l);
			LocalVector<EQ::BandProcess> ref_r = copy_of(procs_r);

			const int max_frames = 1 + rng.range(900);
			LocalVector<AudioFrame> in;
			in.resize(max_frames);
			for (int k = 0; k < max_frames; k++) {
				in[k] = rng.frame();
			}
			for (int block = 0; block < 3; block++) {
				const int frames = 1 + rng.range(max_frames);
				LocalVector<AudioFrame> out, ref_out;
				out.resize(frames);
				ref_out.resize(frames);
				AudioMixKernels::EQProcess::process(in.ptr(), out.ptr(), frames, procs_l.ptr(), procs_r.ptr(), gains.ptr(), band_count);
				for (int i = 0; i < frames; i++) {
					AudioFrame dst(0, 0);
					for (int j = 0; j < band_count; j++) {
						float l = in[i].left;
						float r = in[i].right;
						ref_l[j].process_one(l);
						ref_r[j].process_one(r);
						dst.left += l * gains[j];
						dst.right += r * gains[j];
					}
					ref_out[i] = dst;
				}
				CHECK(same_bits(out.ptr(), ref_out.ptr(), frames));
			}
		}
	});
}

// The original scalar StereoEnhance loop with its own ring buffer.
struct ReferenceStereoEnhance {
	float intensity;
	bool surround_mode;
	float surround_amount;
	unsigned int delay_frames;
	LocalVector<float> ring;
	unsigned int pos = 0;
	unsigned int mask = 0;

	void process(const AudioFrame *p_src, AudioFrame *p_dst, int p_count) {
		for (int i = 0; i < p_count; i++) {
			float left = p_src[i].left;
			float right = p_src[i].right;
			float center = (left + right) / 2.0f;
			left = (center + (left - center) * intensity);
			right = (center + (right - center) * intensity);
			if (surround_mode) {
				float val = (left + right) / 2.0;
				ring[pos & mask] = val;
				float out = ring[(pos - delay_frames) & mask] * surround_amount;
				left += out;
				right += -out;
			} else {
				ring[pos & mask] = right;
				right = ring[(pos - delay_frames) & mask];
			}
			p_dst[i].left = left;
			p_dst[i].right = right;
			pos++;
		}
	}
};

TEST_CASE("[Audio][SIMD] Stereo enhance matches the scalar loop") {
	for_each_dispatch([]() {
		Rng rng(23);
		const float mix_rate = AudioServer::get_singleton()->get_mix_rate();
		int ring_size = 1;
		while (ring_size <= int((50 + 2) / 1000.0f * mix_rate)) {
			ring_size *= 2;
		}
		for (int iteration = 0; iteration < 40; iteration++) {
			Ref<AudioEffectStereoEnhance> enhance;
			enhance.instantiate();
			const float pan_pullout = rng.unit() * 2.0f + 4.0f;
			const float time_pullout = float(rng.range(51));
			const float surround = (iteration % 2) ? rng.unit() * 0.5f + 0.5f : 0.0f;
			enhance->set_pan_pullout(pan_pullout);
			enhance->set_time_pullout(time_pullout);
			enhance->set_surround(surround);
			Ref<AudioEffectInstance> instance = enhance->instantiate();

			ReferenceStereoEnhance ref;
			ref.intensity = pan_pullout;
			ref.surround_mode = surround > 0.0f;
			ref.surround_amount = surround;
			ref.delay_frames = (time_pullout / 1000.0) * mix_rate;
			ref.ring.resize(ring_size);
			memset(ref.ring.ptr(), 0, sizeof(float) * ring_size);
			ref.mask = ring_size - 1;

			for (int block = 0; block < 5; block++) {
				const int frames = 1 + rng.range(1024);
				LocalVector<AudioFrame> src, out, ref_out;
				src.resize(frames);
				out.resize(frames);
				ref_out.resize(frames);
				for (int k = 0; k < frames; k++) {
					src[k] = rng.frame();
				}
				instance->process(src.ptr(), out.ptr(), frames);
				ref.process(src.ptr(), ref_out.ptr(), frames);
				CHECK(same_bits(out.ptr(), ref_out.ptr(), frames));
			}
		}
	});
}

} // namespace TestAudioMixKernels
