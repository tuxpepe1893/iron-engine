/**************************************************************************/
/*  test_scene_tree.cpp                                                   */
/**************************************************************************/
/*                         This file is part of:                          */
/*                               IRON ENGINE                              */
/*              https://github.com/tuxpepe1893/iron-engine                 */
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

TEST_FORCE_LINK(test_scene_tree)

#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"

namespace TestSceneTree {

TEST_CASE("[SceneTree][QueueFree] Double queue_free enqueues deletion only once") {
	Node *node = memnew(Node);
	SceneTree::get_singleton()->get_root()->add_child(node);
	const ObjectID node_id = node->get_instance_id();

	node->queue_free();
	CHECK(node->is_queued_for_deletion());

	// A second queue_free() must not enqueue the object again.
	node->queue_free();
	CHECK(node->is_queued_for_deletion());

	// Flushing the delete queue (via frame processing) must delete the
	// node exactly once and leave the tree in a clean state.
	SceneTree::get_singleton()->process(0);
	CHECK_FALSE(ObjectDB::get_instance(node_id));
	SceneTree::get_singleton()->process(0);
}

} // namespace TestSceneTree
