/**************************************************************************/
/*  test_enet_multiplayer_peer.h                                          */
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

#pragma once

#include "core/object/class_db.h"
#include "scene/main/multiplayer_peer.h"
#include "tests/test_macros.h"

namespace TestENetMultiplayerPeer {

// Uses ClassDB so the test doesn't need the ENet headers, which are only on the module's include path.
TEST_CASE("[ENetMultiplayerPeer] create_server sets the host channel limit") {
	Ref<MultiplayerPeer> peer = Object::cast_to<MultiplayerPeer>(ClassDB::instantiate("ENetMultiplayerPeer"));
	REQUIRE(peer.is_valid());

	SUBCASE("Default channels") {
		REQUIRE_EQ(int(peer->call("create_server", 0, 4)), OK);
		// 0 means the ENet maximum of 255.
		Object *host = peer->call("get_host");
		CHECK_EQ(int(host->call("get_max_channels")), 255);
	}

	SUBCASE("Custom channels") {
		REQUIRE_EQ(int(peer->call("create_server", 0, 4, 3)), OK);
		// 3 user channels plus the 2 reserved system channels.
		Object *host = peer->call("get_host");
		CHECK_EQ(int(host->call("get_max_channels")), 5);
	}

	peer->close();
}

// ENetConnection.check_events must hand out the events that service() left in the dispatch queue.
TEST_CASE("[ENetConnection] check_events drains queued events on loopback") {
	Ref<RefCounted> server = Object::cast_to<RefCounted>(ClassDB::instantiate("ENetConnection"));
	Ref<RefCounted> client = Object::cast_to<RefCounted>(ClassDB::instantiate("ENetConnection"));
	REQUIRE(server.is_valid());
	REQUIRE(client.is_valid());
	CHECK(ClassDB::has_method("ENetConnection", "check_events"));

	constexpr int EVENT_ERROR = -1;
	constexpr int EVENT_NONE = 0;
	constexpr int EVENT_CONNECT = 1;
	constexpr int EVENT_RECEIVE = 3;

	// Not active yet: reports an error event (the native call prints an error as well).
	{
		ERR_PRINT_OFF;
		Array result = client->call("check_events");
		ERR_PRINT_ON;
		REQUIRE(result.size() == 4);
		CHECK(int(result[0]) == EVENT_ERROR);
	}

	REQUIRE_EQ(int(server->call("create_host_bound", "127.0.0.1", 0, 4, 2)), OK);
	REQUIRE_EQ(int(client->call("create_host", 1, 2)), OK);
	const int port = server->call("get_local_port");
	REQUIRE(port > 0);

	// Nothing queued: EVENT_NONE.
	{
		Array result = server->call("check_events");
		REQUIRE(result.size() == 4);
		CHECK(int(result[0]) == EVENT_NONE);
	}

	Object *client_peer = client->call("connect_to_host", "127.0.0.1", port, 2);
	REQUIRE(client_peer != nullptr);

	bool connected = false;
	for (int i = 0; i < 200 && !connected; i++) {
		Array s = server->call("service", 5);
		Array c = client->call("service", 5);
		connected = int(c[0]) == EVENT_CONNECT;
	}
	REQUIRE(connected);

	// Send a few reliable packets in one go, then receive them through service() and check_events().
	constexpr int PACKETS = 4;
	for (int i = 0; i < PACKETS; i++) {
		PackedByteArray data;
		data.push_back(uint8_t(i));
		CHECK_EQ(int(client_peer->call("send", 0, data, 1)), OK); // FLAG_RELIABLE
	}
	client->call("flush");

	int received = 0;
	int received_through_check = 0;
	int errors = 0;
	for (int i = 0; i < 200 && received < PACKETS; i++) {
		Array s = server->call("service", 5);
		if (int(s[0]) == EVENT_RECEIVE) {
			received++;
		}
		while (true) {
			Array e = server->call("check_events");
			const int type = e[0];
			if (type == EVENT_ERROR) {
				errors++;
				break;
			}
			if (type != EVENT_RECEIVE) {
				break;
			}
			received++;
			received_through_check++;
			Object *peer = e[1];
			REQUIRE(peer != nullptr);
			// The packet of the event is queued on the peer, like for service().
			CHECK(int(peer->call("get_available_packet_count")) >= 1);
		}
	}
	CHECK_EQ(errors, 0);
	CHECK_EQ(received, PACKETS);
	MESSAGE("packets received through check_events: ", received_through_check, " of ", PACKETS);

	client->call("destroy");
	server->call("destroy");
}

} // namespace TestENetMultiplayerPeer
