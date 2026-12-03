/**************************************************************************/
/*  test_renderer_canvas_cull.cpp                                         */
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

#include "tests/test_macros.h"

TEST_FORCE_LINK(test_renderer_canvas_cull)

#include "servers/rendering/renderer_canvas_cull.h"

struct RendererCanvasCullTestAccess {
	static Vector<RendererCanvasRender::Item *> cull(RendererCanvasCull &p_canvas, RendererCanvasCull::Item &p_root) {
		memset(p_canvas.z_list, 0, p_canvas.z_range * sizeof(RendererCanvasRender::Item *));
		memset(p_canvas.z_last_list, 0, p_canvas.z_range * sizeof(RendererCanvasRender::Item *));
		p_canvas._cull_canvas_item(&p_root, Transform2D(), Rect2(0, 0, 1024, 1024), Color(1, 1, 1, 1), 0,
				p_canvas.z_list, p_canvas.z_last_list, nullptr, nullptr, false, 1, Point2(), 1, nullptr);
		Vector<RendererCanvasRender::Item *> result;
		for (int z = 0; z < p_canvas.z_range; z++) {
			for (auto *item = p_canvas.z_list[z]; item; item = item->next) {
				result.push_back(item);
			}
		}
		CHECK(p_canvas.ysort_scratch_depth == 0);
		return result;
	}
	static const void *scratch(RendererCanvasCull &p_canvas, uint32_t p_depth) {
		return p_canvas.ysort_scratch[p_depth].ptr();
	}
};

namespace TestRendererCanvasCull {

using Item = RendererCanvasCull::Item;
using Access = RendererCanvasCullTestAccess;

static void rectangle(Item &p_item) {
	auto *rect = p_item.alloc_command<Item::CommandRect>();
	rect->rect = Rect2(0, 0, 4, 4);
	rect->modulate = Color(1, 1, 1, 1);
}

TEST_CASE("[CanvasCull] Nested Y-sort preserves ancestor scratch and equal-Y insertion order") {
	RendererCanvasCull canvas;
	Item root;
	root.sort_y = true;
	Item branch;
	Item nested;
	nested.sort_y = true;
	Item first;
	Item last;
	rectangle(first);
	rectangle(last);
	first.index = 0;
	branch.index = 1;
	last.index = 2;
	root.child_items = { &first, &branch, &last };
	branch.child_items = { &nested };
	constexpr int count = 16384;
	Item *items = memnew_arr(Item, count);
	for (int i = 0; i < count; i++) {
		rectangle(items[i]);
		items[i].index = i;
		nested.child_items.push_back(&items[i]);
	}
	Vector<RendererCanvasRender::Item *> result = Access::cull(canvas, root);
	REQUIRE(result.size() == count + 2);
	CHECK(result[0] == &first);
	CHECK(result[count + 1] == &last);
	for (int i = 0; i < count; i++) {
		CHECK(result[i + 1] == &items[i]);
	}
	const void *outer = Access::scratch(canvas, 0);
	const void *inner = Access::scratch(canvas, 1);
	CHECK(Access::cull(canvas, root) == result);
	CHECK(Access::scratch(canvas, 0) == outer);
	CHECK(Access::scratch(canvas, 1) == inner);
	// A smaller traversal must reuse capacity without visiting stale entries.
	nested.child_items.resize(7);
	nested.ysort_children_count = -1;
	CHECK(Access::cull(canvas, root).size() == 9);
	CHECK(Access::scratch(canvas, 1) == inner);
	nested.child_items.clear();
	memdelete_arr(items);
}

TEST_CASE("[CanvasCull] Y-sort excludes hidden and masked items while preserving Z ordering") {
	RendererCanvasCull canvas;
	Item root;
	root.sort_y = true;
	Item items[4];
	for (int i = 0; i < 4; i++) {
		rectangle(items[i]);
		items[i].index = i;
		root.child_items.push_back(&items[i]);
	}
	items[0].z_index = 1;
	items[1].visible = false;
	items[2].visibility_layer = 2;
	const auto result = Access::cull(canvas, root);
	REQUIRE(result.size() == 2);
	CHECK(result[0] == &items[3]);
	CHECK(result[1] == &items[0]);
}

} // namespace TestRendererCanvasCull
