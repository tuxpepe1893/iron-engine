/**************************************************************************/
/*  test_plist.cpp                                                        */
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

#include "core/io/plist.h"
#include "tests/test_macros.h"

TEST_FORCE_LINK(test_plist)

namespace TestPList {
String hex(const PackedByteArray &p_bytes) {
	return String::hex_encode_buffer(p_bytes.ptr(), p_bytes.size());
}
PackedByteArray encode(const Ref<PListNode> &p_node) {
	PackedByteArray bytes;
	REQUIRE(p_node->store_asn1(bytes));
	return bytes;
}

TEST_CASE("[PList] DER primitive encodings are canonical") {
	CHECK(hex(encode(PListNode::new_bool(true))) == "0101ff");
	CHECK(hex(encode(PListNode::new_bool(false))) == "010100");
	CHECK(hex(encode(PListNode::new_string("abc"))) == "0c03616263");
	CHECK(hex(encode(PListNode::new_int(0))) == "020100");
	CHECK(hex(encode(PListNode::new_int(127))) == "02017f");
	CHECK(hex(encode(PListNode::new_int(128))) == "02020080");
	CHECK(hex(encode(PListNode::new_int(-128))) == "020180");
	CHECK(hex(encode(PListNode::new_int(-129))) == "0202ff7f");
	CHECK(hex(encode(PListNode::new_int(INT64_MAX))) == "02087fffffffffffffff");
	CHECK(hex(encode(PListNode::new_int(INT64_MIN))) == "02088000000000000000");
}

TEST_CASE("[PList] DER lengths and dictionary order are independent of insertion") {
	auto array = PListNode::new_array();
	array->push_subnode(PListNode::new_string(String("x").repeat(128)));
	array->push_subnode(PListNode::new_bool(true));
	auto bytes = encode(array);
	CHECK(bytes.size() == 137);
	CHECK(hex(bytes.slice(0, 6)) == "3081860c8180");
	CHECK(hex(bytes.slice(134)) == "0101ff");
	auto dict = PListNode::new_dict();
	dict->push_subnode(PListNode::new_bool(true), "z");
	dict->push_subnode(PListNode::new_int(1), "a");
	CHECK(hex(encode(dict)) == "311030060c016102010130060c017a0101ff");
}
} // namespace TestPList
