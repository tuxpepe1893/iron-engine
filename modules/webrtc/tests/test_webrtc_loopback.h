/**************************************************************************/
/*  test_webrtc_loopback.h                                                */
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

#include "../webrtc_multiplayer_peer.h"
#include "../webrtc_peer_connection_loopback.h"

#include "core/object/callable_mp.h"
#include "tests/test_macros.h"

namespace TestWebRTCLoopback {

// Signals are recorded here and forwarded by pump(), the way a signaling server would.
struct Signal {
	int from = 0;
	bool description = false;
	String type_or_mid;
	int index = 0;
	String payload;
};

inline List<Signal> &signals() {
	static List<Signal> list;
	return list;
}

inline List<Ref<WebRTCDataChannel>> &received_channels() {
	static List<Ref<WebRTCDataChannel>> list;
	return list;
}

inline void on_description(const String &p_type, const String &p_sdp, int p_from) {
	signals().push_back({ p_from, true, p_type, 0, p_sdp });
}

inline void on_candidate(const String &p_mid, int p_index, const String &p_name, int p_from) {
	signals().push_back({ p_from, false, p_mid, p_index, p_name });
}

inline void on_channel(const Ref<WebRTCDataChannel> &p_channel) {
	received_channels().push_back(p_channel);
}

inline void connect_signals(const Ref<WebRTCPeerConnection> &p_connection, int p_index) {
	p_connection->connect("session_description_created", callable_mp_static(&on_description).bind(p_index));
	p_connection->connect("ice_candidate_created", callable_mp_static(&on_candidate).bind(p_index));
	p_connection->connect("data_channel_received", callable_mp_static(&on_channel));
}

// Poll both connections and forward signaling until nothing is left to forward.
inline void pump(const Ref<WebRTCPeerConnection> &p_a, const Ref<WebRTCPeerConnection> &p_b, int p_rounds = 8) {
	Ref<WebRTCPeerConnection> peers[2] = { p_a, p_b };
	for (int round = 0; round < p_rounds; round++) {
		p_a->poll();
		p_b->poll();
		while (!signals().is_empty()) {
			Signal s = signals().front()->get();
			signals().pop_front();
			Ref<WebRTCPeerConnection> self = peers[s.from];
			Ref<WebRTCPeerConnection> other = peers[1 - s.from];
			if (s.description) {
				CHECK(self->set_local_description(s.type_or_mid, s.payload) == OK);
				CHECK(other->set_remote_description(s.type_or_mid, s.payload) == OK);
			} else {
				CHECK(other->add_ice_candidate(s.type_or_mid, s.index, s.payload) == OK);
			}
		}
	}
}

inline Dictionary negotiated(int p_id) {
	Dictionary options;
	options["negotiated"] = true;
	options["id"] = p_id;
	return options;
}

inline String read_string(const Ref<WebRTCDataChannel> &p_channel) {
	const uint8_t *buffer = nullptr;
	int size = 0;
	if (p_channel->get_packet(&buffer, size) != OK) {
		return String();
	}
	return String::utf8((const char *)buffer, size);
}

inline Error write_string(const Ref<WebRTCDataChannel> &p_channel, const String &p_text) {
	CharString utf8 = p_text.utf8();
	return p_channel->put_packet((const uint8_t *)utf8.get_data(), utf8.length());
}

TEST_CASE("[WebRTC][Loopback] Two connections pair through offer and answer and exchange packets") {
	signals().clear();
	received_channels().clear();
	Ref<WebRTCPeerConnectionLoopback> a;
	a.instantiate();
	Ref<WebRTCPeerConnectionLoopback> b;
	b.instantiate();
	connect_signals(a, 0);
	connect_signals(b, 1);
	CHECK(a->initialize() == OK);
	CHECK(b->initialize() == OK);

	Ref<WebRTCDataChannel> channel_a = a->create_data_channel("chat", negotiated(5));
	Ref<WebRTCDataChannel> channel_b = b->create_data_channel("chat", negotiated(5));
	REQUIRE(channel_a.is_valid());
	REQUIRE(channel_b.is_valid());
	CHECK(channel_a->get_ready_state() == WebRTCDataChannel::STATE_CONNECTING);
	CHECK(a->get_connection_state() == WebRTCPeerConnection::STATE_NEW);

	CHECK(a->create_offer() == OK);
	pump(a, b);

	CHECK(a->get_connection_state() == WebRTCPeerConnection::STATE_CONNECTED);
	CHECK(b->get_connection_state() == WebRTCPeerConnection::STATE_CONNECTED);
	CHECK(a->get_gathering_state() == WebRTCPeerConnection::GATHERING_STATE_COMPLETE);
	CHECK(a->get_signaling_state() == WebRTCPeerConnection::SIGNALING_STATE_STABLE);
	CHECK(channel_a->get_ready_state() == WebRTCDataChannel::STATE_OPEN);
	CHECK(channel_b->get_ready_state() == WebRTCDataChannel::STATE_OPEN);
	CHECK(channel_a->get_id() == 5);
	CHECK(channel_b->is_negotiated());

	CHECK(write_string(channel_a, "hello") == OK);
	CHECK(write_string(channel_a, "world") == OK);
	CHECK(write_string(channel_b, "back") == OK);
	CHECK(channel_b->get_available_packet_count() == 2);
	CHECK(read_string(channel_b) == "hello");
	CHECK(read_string(channel_b) == "world");
	CHECK(channel_b->get_available_packet_count() == 0);
	CHECK(read_string(channel_a) == "back");

	// A channel created after connecting without negotiation shows up on the other side.
	Ref<WebRTCDataChannel> late = a->create_data_channel("late");
	REQUIRE(late.is_valid());
	pump(a, b, 1);
	REQUIRE(received_channels().size() == 1);
	Ref<WebRTCDataChannel> late_remote = received_channels().front()->get();
	CHECK(late_remote->get_label() == "late");
	CHECK(late->get_ready_state() == WebRTCDataChannel::STATE_OPEN);
	CHECK(write_string(late_remote, "via late") == OK);
	CHECK(read_string(late) == "via late");

	// Text write mode is reported to the reader.
	channel_a->set_write_mode(WebRTCDataChannel::WRITE_MODE_TEXT);
	CHECK(write_string(channel_a, "text") == OK);
	CHECK(read_string(channel_b) == "text");
	CHECK(channel_b->was_string_packet());

	// Closing one side disconnects the other on its next poll.
	a->close();
	CHECK(a->get_connection_state() == WebRTCPeerConnection::STATE_CLOSED);
	CHECK(channel_b->get_ready_state() == WebRTCDataChannel::STATE_CLOSED);
	b->poll();
	CHECK(b->get_connection_state() == WebRTCPeerConnection::STATE_DISCONNECTED);
	ERR_PRINT_OFF;
	CHECK(write_string(channel_b, "lost") != OK);
	ERR_PRINT_ON;

	signals().clear();
	received_channels().clear();
}

TEST_CASE("[WebRTC][Loopback] Foreign descriptions are rejected") {
	Ref<WebRTCPeerConnectionLoopback> a;
	a.instantiate();
	ERR_PRINT_OFF;
	CHECK(a->set_remote_description("offer", "v=0\r\na=fingerprint:sha-256 00") == ERR_INVALID_PARAMETER);
	CHECK(a->set_local_description("offer", "v=0\r\na=iron-loopback:999999") == ERR_INVALID_PARAMETER);
	CHECK(a->create_data_channel("x", Dictionary()).is_valid());
	Dictionary missing_id;
	missing_id["negotiated"] = true;
	CHECK(a->create_data_channel("y", missing_id).is_null());
	ERR_PRINT_ON;
}

TEST_CASE("[WebRTC][Loopback] WebRTCMultiplayerPeer connects a server and a client in one process") {
	signals().clear();
	received_channels().clear();
	Ref<WebRTCMultiplayerPeer> server;
	server.instantiate();
	Ref<WebRTCMultiplayerPeer> client;
	client.instantiate();
	REQUIRE(server->create_server() == OK);
	REQUIRE(client->create_client(7) == OK);

	Ref<WebRTCPeerConnectionLoopback> server_side;
	server_side.instantiate();
	Ref<WebRTCPeerConnectionLoopback> client_side;
	client_side.instantiate();
	connect_signals(server_side, 0);
	connect_signals(client_side, 1);
	REQUIRE(server->add_peer(server_side, 7) == OK);
	REQUIRE(client->add_peer(client_side, 1) == OK);
	CHECK(client->get_connection_status() == MultiplayerPeer::CONNECTION_CONNECTING);

	CHECK(server_side->create_offer() == OK);
	for (int i = 0; i < 8 && client->get_connection_status() != MultiplayerPeer::CONNECTION_CONNECTED; i++) {
		pump(server_side, client_side, 1);
		server->poll();
		client->poll();
	}
	REQUIRE(client->get_connection_status() == MultiplayerPeer::CONNECTION_CONNECTED);
	CHECK(server->has_peer(7));
	CHECK(client->get_unique_id() == 7);

	const uint8_t hello[3] = { 1, 2, 3 };
	server->set_target_peer(7);
	server->set_transfer_mode(MultiplayerPeer::TRANSFER_MODE_RELIABLE);
	CHECK(server->put_packet(hello, 3) == OK);
	server->set_transfer_mode(MultiplayerPeer::TRANSFER_MODE_UNRELIABLE);
	CHECK(server->put_packet(hello, 2) == OK);
	client->poll();
	REQUIRE(client->get_available_packet_count() == 2);
	const uint8_t *buffer = nullptr;
	int size = 0;
	int total = 0;
	while (client->get_available_packet_count() > 0) {
		CHECK(client->get_packet_peer() == 1);
		REQUIRE(client->get_packet(&buffer, size) == OK);
		CHECK(buffer[0] == 1);
		total += size;
	}
	CHECK(total == 5);

	const uint8_t reply[1] = { 9 };
	client->set_target_peer(1);
	CHECK(client->put_packet(reply, 1) == OK);
	server->poll();
	REQUIRE(server->get_available_packet_count() == 1);
	CHECK(server->get_packet_peer() == 7);
	REQUIRE(server->get_packet(&buffer, size) == OK);
	CHECK(size == 1);
	CHECK(buffer[0] == 9);

	// The client going away removes it on the server. WebRTCMultiplayerPeer::close() only drops its references, so
	// close the connection like freeing it would.
	client->close();
	client_side->close();
	for (int i = 0; i < 2; i++) {
		server->poll();
	}
	CHECK_FALSE(server->has_peer(7));
	server->close();
	signals().clear();
}

} // namespace TestWebRTCLoopback
