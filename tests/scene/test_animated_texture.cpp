/**************************************************************************/
/*  test_animated_texture.cpp                                             */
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

TEST_FORCE_LINK(test_animated_texture)

#include "core/io/image.h"
#include "core/object/callable_mp.h"
#include "scene/resources/animated_texture.h"
#include "scene/resources/atlas_texture.h"
#include "scene/resources/image_texture.h"

namespace TestAnimatedTexture {

class ChangeCounter : public Object {
public:
	int count = 0;
	void on_changed() { count++; }
};

static Ref<ImageTexture> make_texture(int p_w, int p_h) {
	Ref<Image> image = memnew(Image(p_w, p_h, false, Image::FORMAT_RGBA8));
	return ImageTexture::create_from_image(image);
}

TEST_CASE("[AtlasTexture] Changes of a non-AtlasTexture atlas are forwarded") {
	Ref<ImageTexture> image_texture = make_texture(16, 16);
	Ref<AtlasTexture> atlas_texture;
	atlas_texture.instantiate();
	atlas_texture->set_atlas(image_texture);

	ChangeCounter counter;
	atlas_texture->connect_changed(callable_mp(&counter, &ChangeCounter::on_changed));

	// The atlas is a plain texture, so the AtlasTexture has to listen to it as well.
	image_texture->emit_changed();
	CHECK(counter.count == 1);

	// Replacing the atlas disconnects from the old one.
	Ref<ImageTexture> other = make_texture(8, 8);
	atlas_texture->set_atlas(other);
	counter.count = 0;
	image_texture->emit_changed();
	CHECK(counter.count == 0);
	other->emit_changed();
	CHECK(counter.count == 1);
}

TEST_CASE("[AnimatedTexture] AtlasTexture frames") {
	Ref<ImageTexture> sheet = make_texture(32, 16);
	Ref<AtlasTexture> frame0;
	frame0.instantiate();
	frame0->set_atlas(sheet);
	frame0->set_region(Rect2(0, 0, 16, 16));
	Ref<AtlasTexture> frame1;
	frame1.instantiate();
	frame1->set_atlas(sheet);
	frame1->set_region(Rect2(16, 0, 16, 16));

	Ref<AnimatedTexture> animated;
	animated.instantiate();
	animated->set_frames(2);
	animated->set_pause(true);
	animated->set_frame_texture(0, frame0);
	animated->set_frame_texture(1, frame1);

	CHECK(animated->get_frame_texture(0) == frame0);
	CHECK(animated->get_width() == 16);
	CHECK(animated->get_height() == 16);
	CHECK(frame0->get_rid().is_valid());

	ChangeCounter counter;
	animated->connect_changed(callable_mp(&counter, &ChangeCounter::on_changed));

	// Changing the AtlasTexture of the current frame emits changed on the AnimatedTexture.
	frame0->set_region(Rect2(0, 0, 8, 8));
	CHECK(counter.count == 1);
	CHECK(animated->get_width() == 8);

	// The other frame is not displayed, so it must not trigger a redraw.
	frame1->set_region(Rect2(16, 0, 8, 8));
	CHECK(counter.count == 1);

	// Switching frames emits changed, setting the same frame does not.
	animated->set_current_frame(1);
	CHECK(counter.count == 2);
	animated->set_current_frame(1);
	CHECK(counter.count == 2);

	// Frame 1 is now current.
	frame1->set_region(Rect2(16, 0, 4, 4));
	CHECK(counter.count == 3);
	frame0->set_region(Rect2(0, 0, 4, 4));
	CHECK(counter.count == 3);

	// Replacing the frame texture disconnects the old one.
	Ref<AtlasTexture> frame2;
	frame2.instantiate();
	frame2->set_atlas(sheet);
	frame2->set_region(Rect2(0, 0, 16, 16));
	animated->set_frame_texture(1, frame2);
	CHECK(counter.count == 4);
	frame1->set_region(Rect2(16, 0, 2, 2));
	CHECK(counter.count == 4);
	// Assigning the same texture again is a no-op.
	animated->set_frame_texture(1, frame2);
	CHECK(counter.count == 4);
	frame2->set_region(Rect2(0, 0, 3, 3));
	CHECK(counter.count == 5);
	// Note: Callable equality ignores bound arguments, so the same texture used on two frames
	// is a single (reference counted) connection that reports the first frame it was assigned to.
}

} // namespace TestAnimatedTexture
