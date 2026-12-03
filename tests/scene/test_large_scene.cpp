/**************************************************************************/
/*  test_large_scene.cpp                                                  */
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

TEST_FORCE_LINK(test_large_scene)

#include "core/os/os.h"
#include "scene/main/node.h"
#include "scene/main/scene_tree.h"
#include "scene/main/window.h"
#include "scene/resources/packed_scene.h"
#include "tests/test_utils.h"

namespace TestLargeScene {

class ProcessNode : public Node {
	GDCLASS(ProcessNode, Node);

protected:
	void _notification(int p_what) {
		if (p_what == NOTIFICATION_PROCESS || p_what == NOTIFICATION_PHYSICS_PROCESS) {
			if (order) {
				order->push_back(tag);
			}
			if (disable_on_callback) {
				set_process(false);
				set_physics_process(false);
			}
			if (remove_on_callback) {
				Node *removed = remove_on_callback;
				remove_on_callback = nullptr;
				removed->get_parent()->remove_child(removed);
			}
		}
	}

public:
	Vector<int> *order = nullptr;
	Node *remove_on_callback = nullptr;
	bool disable_on_callback = false;
	int tag = 0;
};

TEST_CASE("[SceneTree][LargeScene] Process removal preserves priorities and group membership") {
	SceneTree *tree = SceneTree::get_singleton();
	Node *root = memnew(Node);
	tree->get_root()->add_child(root);
	Vector<int> order;
	ProcessNode *nodes[4];
	const int priorities[] = { 20, 10, 40, 30 };
	for (int i = 0; i < 4; i++) {
		nodes[i] = memnew(ProcessNode);
		nodes[i]->tag = i;
		nodes[i]->order = &order;
		nodes[i]->set_process_priority(priorities[i]);
		nodes[i]->set_physics_process_priority(-priorities[i]);
		nodes[i]->set_process(true);
		nodes[i]->set_physics_process(true);
		root->add_child(nodes[i]);
	}

	SUBCASE("Remove before the first sort") {
		nodes[1]->set_process(false);
		nodes[3]->set_physics_process(false);
	}
	SUBCASE("Remove after independent idle and physics sorts") {
		tree->process(0);
		tree->physics_process(0);
		nodes[1]->set_process(false);
		nodes[3]->set_physics_process(false);
	}
	SUBCASE("Move populated groups and toggle internal processing") {
		tree->process(0);
		tree->physics_process(0);
		root->set_process_thread_group(Node::PROCESS_THREAD_GROUP_MAIN_THREAD);
		nodes[1]->set_process_internal(true);
		nodes[1]->set_process(false);
		nodes[1]->set_process_internal(false);
		nodes[3]->set_physics_process_internal(true);
		nodes[3]->set_physics_process(false);
		nodes[3]->set_physics_process_internal(false);
		root->set_process_thread_group(Node::PROCESS_THREAD_GROUP_INHERIT);
	}
	order.clear();
	tree->process(0);
	CHECK(order == Vector<int>({ 0, 3, 2 }));
	order.clear();
	tree->physics_process(0);
	CHECK(order == Vector<int>({ 2, 0, 1 }));

	nodes[1]->set_process(true);
	nodes[3]->set_physics_process(true);
	order.clear();
	tree->process(0);
	CHECK(order == Vector<int>({ 1, 0, 3, 2 }));
	order.clear();
	tree->physics_process(0);
	CHECK(order == Vector<int>({ 2, 3, 0, 1 }));
	memdelete(root);
}

TEST_CASE("[SceneTree][LargeScene] Removal during callbacks preserves the processing snapshot") {
	SceneTree *tree = SceneTree::get_singleton();
	Node *root = memnew(Node);
	tree->get_root()->add_child(root);
	Vector<int> order;
	ProcessNode *nodes[4];
	for (int i = 0; i < 4; i++) {
		nodes[i] = memnew(ProcessNode);
		nodes[i]->tag = i;
		nodes[i]->order = &order;
		nodes[i]->set_process(true);
		nodes[i]->set_physics_process(true);
		root->add_child(nodes[i]);
	}
	nodes[0]->remove_on_callback = nodes[1];
	SUBCASE("Idle callback") {
		tree->process(0);
	}
	SUBCASE("Physics callback") {
		tree->physics_process(0);
	}
	CHECK(order == Vector<int>({ 0, 2, 3 }));
	root->add_child(nodes[1]);
	order.clear();
	tree->process(0);
	CHECK(order == Vector<int>({ 0, 2, 3, 1 }));
	order.clear();
	tree->physics_process(0);
	CHECK(order == Vector<int>({ 0, 2, 3, 1 }));
	memdelete(root);
}

TEST_CASE("[SceneTree][LargeScene] Sub-thread callbacks can stop processing") {
	SceneTree *tree = SceneTree::get_singleton();
	Node *root = memnew(Node);
	root->set_process_thread_group(Node::PROCESS_THREAD_GROUP_SUB_THREAD);
	tree->get_root()->add_child(root);
	Vector<int> order;
	for (int i = 0; i < 128; i++) {
		ProcessNode *node = memnew(ProcessNode);
		node->tag = i;
		node->order = &order;
		node->disable_on_callback = true;
		node->set_process(true);
		node->set_physics_process(true);
		root->add_child(node);
	}
	SUBCASE("Idle callback") {
		tree->process(0);
	}
	SUBCASE("Physics callback") {
		tree->physics_process(0);
	}
	CHECK(order.size() == 128);
	for (int i = 0; i < order.size(); i++) {
		CHECK(order[i] == i);
	}
	order.clear();
	tree->process(0);
	tree->physics_process(0);
	CHECK(order.is_empty());
	memdelete(root);
}

TEST_CASE("[SceneTree][LargeScene] Removed process groups release deferred resources") {
	SceneTree *tree = SceneTree::get_singleton();
	Ref<RefCounted> payload;
	payload.instantiate();
	for (int i = 0; i < 8; i++) {
		Node *group = memnew(Node);
		group->set_process_thread_group(Node::PROCESS_THREAD_GROUP_MAIN_THREAD);
		tree->get_root()->add_child(group);
		group->call_deferred_thread_group("set_meta", "payload", payload);
		CHECK(payload->get_reference_count() == 2);
		memdelete(group);
		tree->process(0);
		CHECK(payload->get_reference_count() == 1);
	}
}

TEST_CASE("[SceneTree][LargeScene] Bulk process removal benchmark") {
	for (int count : { 10000, 30000 }) {
		Node *root = memnew(Node);
		SceneTree::get_singleton()->get_root()->add_child(root);
		Vector<Node *> nodes;
		for (int i = 0; i < count; i++) {
			Node *node = memnew(Node);
			node->set_process(true);
			node->set_physics_process(true);
			root->add_child(node);
			nodes.push_back(node);
		}
		SceneTree::get_singleton()->process(0); // Warm the sorted processing list.
		const uint64_t process_start = OS::get_singleton()->get_ticks_usec();
		for (int frame = 0; frame < 30; frame++) {
			SceneTree::get_singleton()->process(0);
		}
		print_line(vformat("IRON_LARGE_SCENE: nodes=%d process_30_frames_usec=%d", count, OS::get_singleton()->get_ticks_usec() - process_start));
		const uint64_t start = OS::get_singleton()->get_ticks_usec();
		for (Node *node : nodes) {
			node->set_process(false);
			node->set_physics_process(false);
		}
		const uint64_t elapsed = OS::get_singleton()->get_ticks_usec() - start;
		print_line(vformat("IRON_LARGE_SCENE: nodes=%d disable_process_usec=%d", count, elapsed));
		CHECK(root->get_child_count() == count);
		// Re-enable and unload a populated process group as a second workload.
		for (Node *node : nodes) {
			node->set_process(true);
			node->set_physics_process(true);
		}
		const uint64_t unload_start = OS::get_singleton()->get_ticks_usec();
		memdelete(root);
		print_line(vformat("IRON_LARGE_SCENE: nodes=%d unload_usec=%d", count, OS::get_singleton()->get_ticks_usec() - unload_start));
	}
}

TEST_CASE("[SceneTree][LargeScene] Nested scene duplication preserves ownership and overrides") {
	Node *branch = memnew(Node);
	branch->set_name("Branch");
	Node *leaf = memnew(Node);
	leaf->set_name("Leaf");
	branch->add_child(leaf);
	leaf->set_owner(branch);
	Ref<PackedScene> branch_scene;
	branch_scene.instantiate();
	REQUIRE(branch_scene->pack(branch) == OK);
	branch_scene->set_path(TestUtils::get_temp_path("large_scene_branch.tscn"));
	memdelete(branch);

	for (int count : { 1000, 5000 }) {
		Node *root = memnew(Node);
		root->set_name("LargeScene");
		for (int i = 0; i < count; i++) {
			Node *instance = branch_scene->instantiate(PackedScene::GEN_EDIT_STATE_INSTANCE);
			REQUIRE(instance != nullptr);
			instance->set_name(vformat("Branch%d", i));
			root->add_child(instance);
			instance->set_owner(root);
		}
		Ref<PackedScene> scene;
		scene.instantiate();
		REQUIRE(scene->pack(root) == OK);
		scene->set_path(TestUtils::get_temp_path(vformat("large_scene_%d.tscn", count)));
		memdelete(root);
		Node *source = scene->instantiate(PackedScene::GEN_EDIT_STATE_INSTANCE);
		REQUIRE(source != nullptr);
		REQUIRE(source->is_instance());
		Node *edited_scene = memnew(Node);
		edited_scene->add_child(source);
		source->set_owner(edited_scene);
		Node *first = source->get_node(NodePath("Branch0"));
		source->set_editable_instance(first, true);
		first->get_node(NodePath("Leaf"))->set_process_priority(42);
		Node *added = memnew(Node);
		added->set_name("Added");
		first->get_node(NodePath("Leaf"))->add_child(added);
		added->set_owner(edited_scene);
		const uint64_t start = OS::get_singleton()->get_ticks_usec();
		Node *copy = source->duplicate(Node::DUPLICATE_SIGNALS | Node::DUPLICATE_GROUPS | Node::DUPLICATE_SCRIPTS | Node::DUPLICATE_USE_INSTANTIATION);
		print_line(vformat("IRON_LARGE_SCENE: instances=%d duplicate_usec=%d", count, OS::get_singleton()->get_ticks_usec() - start));
		REQUIRE(copy != nullptr);
		CHECK(copy->get_child_count() == count);
		CHECK(copy->is_editable_instance(copy->get_node(NodePath("Branch0"))));
		CHECK(copy->get_node(NodePath("Branch0/Leaf"))->get_process_priority() == 42);
		CHECK(copy->get_node(NodePath("Branch0/Leaf"))->get_child_count() == 1);
		// Runtime duplication leaves newly added nodes unowned.
		Node *copied_added = copy->get_node_or_null(NodePath("Branch0/Leaf/Added"));
		REQUIRE(copied_added != nullptr);
		CHECK(copied_added->get_owner() == nullptr);
		for (int i = 0; i < count; i++) {
			Node *instance = copy->get_child(i);
			CHECK(instance->get_owner() == copy);
			CHECK(instance->get_node(NodePath("Leaf"))->get_owner() == instance);
		}
		memdelete(copy);
		memdelete(edited_scene);
	}
}

} // namespace TestLargeScene
