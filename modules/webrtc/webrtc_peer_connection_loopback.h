/**************************************************************************/
/*  webrtc_peer_connection_loopback.h                                     */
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

// Iron: an in-process WebRTC implementation. Two loopback connections in the same process pair up through the
// normal offer/answer/ICE exchange (the SDP only carries a process-local token) and then move data channel packets
// through memory. It lets WebRTC multiplayer code (signaling, WebRTCMultiplayerPeer, Iron.Networking's WebRTC
// transport) run and be tested on platforms where no WebRTC library (webrtc-native extension) is installed.

#include "webrtc_data_channel.h"
#include "webrtc_peer_connection_extension.h"

#include "core/os/mutex.h"
#include "core/templates/list.h"

class WebRTCLoopbackLink;

class WebRTCDataChannelLoopback : public WebRTCDataChannel {
	GDCLASS(WebRTCDataChannelLoopback, WebRTCDataChannel);

	friend class WebRTCPeerConnectionLoopback;

	Ref<WebRTCLoopbackLink> link;
	int side = 0;
	bool closed = false;

	String label;
	String protocol;
	int id = -1;
	bool ordered = true;
	bool negotiated = false;
	int max_packet_life_time = -1;
	int max_retransmits = -1;
	WriteMode write_mode = WRITE_MODE_BINARY;

	Vector<uint8_t> current_packet;
	bool current_was_string = false;

protected:
	static void _bind_methods() {}

public:
	void set_write_mode(WriteMode p_mode) override { write_mode = p_mode; }
	WriteMode get_write_mode() const override { return write_mode; }
	bool was_string_packet() const override { return current_was_string; }

	ChannelState get_ready_state() const override;
	String get_label() const override { return label; }
	bool is_ordered() const override { return ordered; }
	int get_id() const override { return id; }
	int get_max_packet_life_time() const override { return max_packet_life_time; }
	int get_max_retransmits() const override { return max_retransmits; }
	String get_protocol() const override { return protocol; }
	bool is_negotiated() const override { return negotiated; }
	int get_buffered_amount() const override { return 0; }

	Error poll() override { return OK; }
	void close() override;

	int get_available_packet_count() const override;
	Error get_packet(const uint8_t **r_buffer, int &r_buffer_size) override;
	Error put_packet(const uint8_t *p_buffer, int p_buffer_size) override;
	int get_max_packet_size() const override { return 1 << 16; }

	~WebRTCDataChannelLoopback();
};

class WebRTCPeerConnectionLoopback : public WebRTCPeerConnectionExtension {
	GDCLASS(WebRTCPeerConnectionLoopback, WebRTCPeerConnectionExtension);

	struct PendingDescription {
		String type;
		String sdp;
	};

	static Mutex registry_mutex;
	static HashMap<uint64_t, ObjectID> registry;
	static uint64_t next_token;

	uint64_t token = 0;
	uint64_t remote_token = 0;
	bool initialized = false;
	bool local_set = false;
	bool remote_set = false;
	bool candidate_sent = false;
	bool answer_pending = false;
	bool offer_pending = false;

	ConnectionState connection_state = STATE_NEW;
	SignalingState signaling_state = SIGNALING_STATE_STABLE;
	GatheringState gathering_state = GATHERING_STATE_NEW;

	List<Ref<WebRTCDataChannelLoopback>> channels;
	List<Ref<WebRTCDataChannelLoopback>> received_channels;
	int next_channel_id = 0;

	WebRTCPeerConnectionLoopback *_get_remote() const;
	String _sdp() const;
	static uint64_t _parse_sdp(const String &p_sdp);
	static void _link_one_way(List<Ref<WebRTCDataChannelLoopback>> &r_from, List<Ref<WebRTCDataChannelLoopback>> &r_to, List<Ref<WebRTCDataChannelLoopback>> &r_to_received);
	void _link_channels(WebRTCPeerConnectionLoopback *p_remote);
	void _close_channels();

protected:
	static void _bind_methods() {}

public:
	static const char *SDP_PREFIX;

	ConnectionState get_connection_state() const override { return connection_state; }
	GatheringState get_gathering_state() const override { return gathering_state; }
	SignalingState get_signaling_state() const override { return signaling_state; }

	Error initialize(const Dictionary &p_config = Dictionary()) override;
	Ref<WebRTCDataChannel> create_data_channel(const String &p_label, const Dictionary &p_options = Dictionary()) override;
	Error create_offer() override;
	Error set_remote_description(const String &p_type, const String &p_sdp) override;
	Error set_local_description(const String &p_type, const String &p_sdp) override;
	Error add_ice_candidate(const String &p_sdp_mid_name, int p_sdp_mline_index_name, const String &p_sdp_name) override;
	Error poll() override;
	void close() override;

	WebRTCPeerConnectionLoopback();
	~WebRTCPeerConnectionLoopback();
};
