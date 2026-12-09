/**************************************************************************/
/*  test_borealis_native.cpp                                              */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_borealis_native)

#include "drivers/borealis/borealis_backend.h"
#include "drivers/borealis/borealis_test_backend.h"
#include "drivers/borealis/scene/borealis_texture_data.h"

#ifdef GLES3_ENABLED
#include "drivers/borealis/scene/borealis_composite.h"
#endif

namespace TestBorealisNative {

static bool dummy_initialize(const char *, const char *, const char *, const Variant *) {
	return true;
}

static bool dummy_render(const Variant *, BorealisRenderOutput *, BorealisRenderStats *) {
	return true;
}

// Restores the registration when the test ends.
struct RegistrationGuard {
	~RegistrationGuard() { borealis_backend_register(nullptr); }
};

TEST_CASE("[Borealis] Backend registration") {
	RegistrationGuard guard;
	borealis_backend_register(nullptr);
	CHECK(borealis_backend_get() == nullptr);

	BorealisBackendFunctions f;
	f.initialize = dummy_initialize;
	f.render = dummy_render;
	borealis_backend_register(&f);
	const BorealisBackendFunctions *got = borealis_backend_get();
	REQUIRE(got != nullptr);
	CHECK(got != &f); // The struct is copied.
	CHECK(got->initialize == dummy_initialize);
	CHECK(got->render == dummy_render);
	CHECK(got->abi_version == BOREALIS_BACKEND_ABI_VERSION);

	// A backend with another ABI version is not handed out.
	BorealisBackendFunctions wrong = f;
	wrong.abi_version = BOREALIS_BACKEND_ABI_VERSION + 1;
	borealis_backend_register(&wrong);
	CHECK(borealis_backend_get() == nullptr);

	borealis_backend_register(&f);
	CHECK(borealis_backend_get() != nullptr);
	borealis_backend_register(nullptr);
	CHECK(borealis_backend_get() == nullptr);
}

TEST_CASE("[Borealis] Backend paths") {
	BorealisBackendPaths paths;
	paths.content_root = "/a/game";
	paths.native_dir = "/a/game/bin/x";
	paths.cache_dir = "/c";
	borealis_backend_set_paths(paths);
	CHECK(borealis_backend_get_paths().content_root == "/a/game");
	CHECK(borealis_backend_get_paths().native_dir == "/a/game/bin/x");
	CHECK(borealis_backend_get_paths().cache_dir == "/c");
	borealis_backend_set_paths(BorealisBackendPaths());
}

TEST_CASE("[Borealis] Test backend") {
	float rgba[4];
	BorealisTestBackend::gradient_pixel(0, 0, 5, 3, rgba);
	CHECK(rgba[0] == 0.0f);
	CHECK(rgba[1] == 0.0f);
	BorealisTestBackend::gradient_pixel(4, 2, 5, 3, rgba);
	CHECK(rgba[0] == doctest::Approx(2.0f));
	CHECK(rgba[1] == doctest::Approx(1.0f));
	CHECK(rgba[3] == 1.0f);

	BorealisTestBackend::Mode mode;
	float constant[3];
	CHECK(BorealisTestBackend::parse_mode("gradient", mode, constant));
	CHECK(mode == BorealisTestBackend::MODE_GRADIENT);
	CHECK(BorealisTestBackend::parse_mode("constant:2,0.5,0.25", mode, constant));
	CHECK(mode == BorealisTestBackend::MODE_CONSTANT);
	CHECK(constant[0] == 2.0f);
	CHECK(constant[2] == 0.25f);
	CHECK_FALSE(BorealisTestBackend::parse_mode("constant:1,2", mode, constant));
	CHECK_FALSE(BorealisTestBackend::parse_mode("nonsense", mode, constant));

	// Render through the function table: the bottom-up variant stores the same image upside down.
	Dictionary frame;
	frame["size"] = PackedInt32Array({ 4, 3 });
	Variant frame_variant = frame;
	BorealisRenderOutput out;
	BorealisRenderStats stats;
	BorealisBackendFunctions top = BorealisTestBackend::make_functions(BorealisTestBackend::MODE_GRADIENT);
	REQUIRE(top.render(&frame_variant, &out, &stats));
	CHECK(out.width == 4);
	CHECK(out.height == 3);
	CHECK(out.flags == 0);
	CHECK(out.row_pitch == 4 * 8);
	const uint16_t *p = (const uint16_t *)out.pixels;
	// Row 0 is the top: G = 0. Last pixel of the last row: R = 2, G = 1.
	CHECK(Math::half_to_float(p[1]) == 0.0f);
	CHECK(Math::half_to_float(p[((2 * 4) + 3) * 4 + 0]) == doctest::Approx(2.0f));
	CHECK(Math::half_to_float(p[((2 * 4) + 3) * 4 + 1]) == doctest::Approx(1.0f));
	Vector<uint16_t> top_copy;
	for (int i = 0; i < 4 * 3 * 4; i++) {
		top_copy.push_back(p[i]);
	}

	BorealisBackendFunctions bottom = BorealisTestBackend::make_functions(BorealisTestBackend::MODE_GRADIENT_BOTTOM_UP);
	REQUIRE(bottom.render(&frame_variant, &out, &stats));
	CHECK(out.flags == BOREALIS_OUTPUT_FLAG_BOTTOM_UP);
	p = (const uint16_t *)out.pixels;
	for (int row = 0; row < 3; row++) {
		for (int i = 0; i < 4 * 4; i++) {
			CHECK(p[row * 16 + i] == top_copy[(2 - row) * 16 + i]);
		}
	}
}

TEST_CASE("[Borealis] Texture packing") {
	// RGBA8 without mips: kept as is.
	Ref<Image> rgba8 = Image::create_empty(2, 2, false, Image::FORMAT_RGBA8);
	rgba8->set_pixel(0, 0, Color(1, 0, 0, 1));
	rgba8->set_pixel(1, 0, Color(0, 1, 0, 1));
	rgba8->set_pixel(0, 1, Color(0, 0, 1, 1));
	rgba8->set_pixel(1, 1, Color(1, 1, 1, 0.5));
	Vector<Ref<Image>> layers;
	layers.push_back(rgba8);
	BorealisTexturePack pack;
	REQUIRE(borealis_pack_images(layers, pack));
	CHECK(pack.format == "rgba8");
	CHECK(pack.width == 2);
	CHECK(pack.height == 2);
	CHECK(pack.layers == 1);
	CHECK(pack.mipmaps == 1);
	REQUIRE(pack.data.size() == 16);
	CHECK(pack.data[0] == 255);
	CHECK(pack.data[1] == 0);
	CHECK(pack.data[4 + 1] == 255); // Pixel (1, 0): row 0 comes first, rows are top to bottom.
	CHECK(pack.data[8 + 2] == 255); // Pixel (0, 1).
	CHECK(pack.data[12 + 3] == 128);

	// RGB8 with mips becomes RGBA8, all mips follow the base level.
	Ref<Image> rgb8 = Image::create_empty(4, 4, false, Image::FORMAT_RGB8);
	rgb8->fill(Color(0.2, 0.4, 0.6));
	rgb8->generate_mipmaps();
	layers.clear();
	layers.push_back(rgb8);
	REQUIRE(borealis_pack_images(layers, pack));
	CHECK(pack.format == "rgba8");
	CHECK(pack.mipmaps == 3);
	CHECK(pack.data.size() == (4 * 4 + 2 * 2 + 1) * 4);
	CHECK(pack.data[3] == 255);

	// Float images become RGBA16F.
	Ref<Image> rgbaf = Image::create_empty(2, 1, false, Image::FORMAT_RGBAF);
	rgbaf->set_pixel(0, 0, Color(2, 0.5, 0, 1));
	rgbaf->set_pixel(1, 0, Color(0, 0, 0, 1));
	layers.clear();
	layers.push_back(rgbaf);
	REQUIRE(borealis_pack_images(layers, pack));
	CHECK(pack.format == "rgba16f");
	REQUIRE(pack.data.size() == 2 * 8);
	const uint16_t *h = (const uint16_t *)pack.data.ptr();
	CHECK(Math::half_to_float(h[0]) == doctest::Approx(2.0f));
	CHECK(Math::half_to_float(h[1]) == doctest::Approx(0.5f));

	// Layers (cube faces) are concatenated; different sizes are refused.
	layers.clear();
	for (int i = 0; i < 6; i++) {
		Ref<Image> face = Image::create_empty(2, 2, false, Image::FORMAT_RGBA8);
		face->fill(Color(i / 5.0f, 0, 0, 1));
		layers.push_back(face);
	}
	REQUIRE(borealis_pack_images(layers, pack));
	CHECK(pack.layers == 6);
	CHECK(pack.data.size() == 6 * 16);
	CHECK(pack.data[5 * 16] == 255);
	CHECK(pack.data[16] == 51);
	layers.write[3] = Image::create_empty(4, 4, false, Image::FORMAT_RGBA8);
	CHECK_FALSE(borealis_pack_images(layers, pack));

	// Nothing to pack.
	CHECK_FALSE(borealis_pack_images(Vector<Ref<Image>>(), pack));
}

#ifdef GLES3_ENABLED
TEST_CASE("[Borealis] Composite mapping") {
	const Size2i target(200, 100);

	// Whole target, engine renders upside down (flip_y): the rows are copied 1:1.
	BorealisComposite::Mapping m = BorealisComposite::compute_mapping(target, Rect2i(), target, true, false);
	CHECK(m.dest == Rect2i(0, 0, 200, 100));
	CHECK(m.src_rect == Vector4(0, 0, 1, 1));
	CHECK(m.one_to_one);

	// A target that is not upside down (XR texture): the image flips.
	m = BorealisComposite::compute_mapping(target, Rect2i(), target, false, false);
	CHECK(m.src_rect == Vector4(0, 1, 1, -1));

	// An image stored bottom-up flips once more, and twice cancels.
	m = BorealisComposite::compute_mapping(target, Rect2i(), target, true, true);
	CHECK(m.src_rect == Vector4(0, 1, 1, -1));
	m = BorealisComposite::compute_mapping(target, Rect2i(), target, false, true);
	CHECK(m.src_rect == Vector4(0, 0, 1, 1));

	// Region and an image of the size of the region.
	const Rect2i region(20, 10, 100, 50);
	m = BorealisComposite::compute_mapping(target, region, region.size, true, false);
	CHECK(m.dest == region);
	CHECK(m.src_rect == Vector4(0, 0, 1, 1));
	CHECK(m.one_to_one);

	// Region and an image of the whole target: only the region is used.
	m = BorealisComposite::compute_mapping(target, region, target, true, false);
	CHECK(m.dest == region);
	CHECK(m.src_rect.x == doctest::Approx(0.1f));
	CHECK(m.src_rect.y == doctest::Approx(0.1f));
	CHECK(m.src_rect.z == doctest::Approx(0.5f));
	CHECK(m.src_rect.w == doctest::Approx(0.5f));
	CHECK_FALSE(m.one_to_one);
	m = BorealisComposite::compute_mapping(target, region, target, false, false);
	CHECK(m.src_rect.y == doctest::Approx(0.9f));
	CHECK(m.src_rect.w == doctest::Approx(-0.5f));

	// An image of another size is scaled.
	m = BorealisComposite::compute_mapping(target, Rect2i(), Size2i(100, 50), true, false);
	CHECK_FALSE(m.one_to_one);
	CHECK(m.dest == Rect2i(0, 0, 200, 100));
}
#endif // GLES3_ENABLED

} // namespace TestBorealisNative
