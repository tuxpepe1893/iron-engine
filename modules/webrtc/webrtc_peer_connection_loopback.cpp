/**************************************************************************/
/*  webrtc_peer_connection_loopback.cpp                                   */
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

#include "webrtc_peer_connection_loopback.h"

#include "core/object/object.h"
#include "core/templates/local_vector.h"

// The two directions of one data channel pair. Shared (ref-counted) by both channel objects so either side can go
// away first.
class WebRTCLoopbackLink : public RefCounted {
public:
	struct Packet {
		Vector<uint8_t> data;
		bool is_string = false;
	};

	Mutex mutex;
	List<Packet> queues[2]; // queues[i] holds the packets side i reads.
	bool closed = false;
};

// ---------------------------------------------------------------- data channel

WebRTCDataChannel::ChannelState WebRTCDataChannelLoopback::get_ready_state() const {
	if (closed) {
		return STATE_CLOSED;
	}
	if (link.is_null()) {
		return STATE_CONNECTING;
	}
	MutexLock lock(link->mutex);
	return link->closed ? STATE_CLOSED : STATE_OPEN;
}

void WebRTCDataChannelLoopback::close() {
	closed = true;
	if (link.is_valid()) {
		MutexLock lock(link->mutex);
		link->closed = true;
	}
}

int WebRTCDataChannelLoopback::get_available_packet_count() const {
	if (link.is_null()) {
		return 0;
	}
	MutexLock lock(link->mutex);
	return link->queues[side].size();
}

Error WebRTCDataChannelLoopback::get_packet(const uint8_t **r_buffer, int &r_buffer_size) {
	ERR_FAIL_COND_V(link.is_null(), ERR_UNAVAILABLE);
	{
		MutexLock lock(link->mutex);
		ERR_FAIL_COND_V(link->queues[side].is_empty(), ERR_UNAVAILABLE);
		WebRTCLoopbackLink::Packet &packet = link->queues[side].front()->get();
		current_packet = packet.data;
		current_was_string = packet.is_string;
		link->queues[side].pop_front();
	}
	*r_buffer = current_packet.ptr();
	r_buffer_size = current_packet.size();
	return OK;
}

Error WebRTCDataChannelLoopback::put_packet(const uint8_t *p_buffer, int p_buffer_size) {
	ERR_FAIL_COND_V(get_ready_state() != STATE_OPEN, ERR_UNCONFIGURED);
	ERR_FAIL_COND_V(p_buffer_size < 0 || p_buffer_size > get_max_packet_size(), ERR_INVALID_PARAMETER);
	WebRTCLoopbackLink::Packet packet;
	packet.data.resize(p_buffer_size);
	if (p_buffer_size > 0) {
		memcpy(packet.data.ptrw(), p_buffer, p_buffer_size);
	}
	packet.is_string = write_mode == WRITE_MODE_TEXT;
	MutexLock lock(link->mutex);
	link->queues[1 - side].push_back(packet);
	return OK;
}

WebRTCDataChannelLoopback::~WebRTCDataChannelLoopback() {
	close();
}

// ---------------------------------------------------------------- peer connection

const char *WebRTCPeerConnectionLoopback::SDP_PREFIX = "iron-loopback:";

Mutex WebRTCPeerConnectionLoopback::registry_mutex;
HashMap<uint64_t, ObjectID> WebRTCPeerConnectionLoopback::registry;
uint64_t WebRTCPeerConnectionLoopback::next_token = 1;

WebRTCPeerConnectionLoopback::WebRTCPeerConnectionLoopback() {
	MutexLock lock(registry_mutex);
	token = next_token++;
	registry.insert(token, get_instance_id());
}

WebRTCPeerConnectionLoopback::~WebRTCPeerConnectionLoopback() {
	_close_channels();
	MutexLock lock(registry_mutex);
	registry.erase(token);
}

String WebRTCPeerConnectionLoopback::_sdp() const {
	// Shaped like a session description so code that logs or forwards it as text keeps working.
	return vformat("v=0\r\no=- %d 1 IN IP4 127.0.0.1\r\ns=-\r\na=%s%d\r\n", (int64_t)token, SDP_PREFIX, (int64_t)token);
}

uint64_t WebRTCPeerConnectionLoopback::_parse_sdp(const String &p_sdp) {
	int at = p_sdp.find(SDP_PREFIX);
	if (at < 0) {
		return 0;
	}
	String rest = p_sdp.substr(at + String(SDP_PREFIX).length());
	int end = 0;
	while (end < rest.length() && is_digit(rest[end])) {
		end++;
	}
	if (end == 0) {
		return 0;
	}
	return (uint64_t)rest.substr(0, end).to_int();
}

WebRTCPeerConnectionLoopback *WebRTCPeerConnectionLoopback::_get_remote() const {
	if (remote_token == 0) {
		return nullptr;
	}
	ObjectID id;
	{
		MutexLock lock(registry_mutex);
		const ObjectID *found = registry.getptr(remote_token);
		if (!found) {
			return nullptr;
		}
		id = *found;
	}
	return ObjectDB::get_instance<WebRTCPeerConnectionLoopback>(id);
}

Error WebRTCPeerConnectionLoopback::initialize(const Dictionary &p_config) {
	ERR_FAIL_COND_V_MSG(connection_state != STATE_NEW, ERR_ALREADY_IN_USE, "The loopback connection was already used.");
	initialized = true;
	return OK;
}

Ref<WebRTCDataChannel> WebRTCPeerConnectionLoopback::create_data_channel(const String &p_label, const Dictionary &p_options) {
	ERR_FAIL_COND_V(connection_state == STATE_CLOSED || connection_state == STATE_FAILED, Ref<WebRTCDataChannel>());
	Ref<WebRTCDataChannelLoopback> channel;
	channel.instantiate();
	channel->label = p_label;
	channel->negotiated = p_options.get("negotiated", false);
	channel->ordered = p_options.get("ordered", true);
	channel->protocol = p_options.get("protocol", "");
	channel->max_packet_life_time = p_options.get("maxPacketLifeTime", -1);
	channel->max_retransmits = p_options.get("maxRetransmits", -1);
	if (channel->negotiated) {
		ERR_FAIL_COND_V_MSG(!p_options.has("id"), Ref<WebRTCDataChannel>(), "A negotiated data channel needs an \"id\".");
		channel->id = p_options["id"];
		for (const Ref<WebRTCDataChannelLoopback> &existing : channels) {
			ERR_FAIL_COND_V_MSG(existing->negotiated && existing->id == channel->id && !existing->closed, Ref<WebRTCDataChannel>(), vformat("A data channel with id %d already exists.", channel->id));
		}
	} else {
		// Non-negotiated channels pair by object, not by id; the id only has to be unique on this side.
		channel->id = 0x4000 + next_channel_id++;
	}
	channels.push_back(channel);
	if (connection_state == STATE_CONNECTED) {
		if (WebRTCPeerConnectionLoopback *remote = _get_remote()) {
			_link_channels(remote);
		}
	}
	return channel;
}

Error WebRTCPeerConnectionLoopback::create_offer() {
	ERR_FAIL_COND_V(connection_state != STATE_NEW && connection_state != STATE_CONNECTING, ERR_UNAVAILABLE);
	offer_pending = true;
	return OK;
}

Error WebRTCPeerConnectionLoopback::set_local_description(const String &p_type, const String &p_sdp) {
	ERR_FAIL_COND_V_MSG(_parse_sdp(p_sdp) != token, ERR_INVALID_PARAMETER, "The local description must be one this loopback connection created.");
	ERR_FAIL_COND_V(p_type != "offer" && p_type != "answer", ERR_INVALID_PARAMETER);
	local_set = true;
	signaling_state = p_type == "offer" ? SIGNALING_STATE_HAVE_LOCAL_OFFER : SIGNALING_STATE_STABLE;
	if (gathering_state == GATHERING_STATE_NEW) {
		gathering_state = GATHERING_STATE_GATHERING;
	}
	if (connection_state == STATE_NEW) {
		connection_state = STATE_CONNECTING;
	}
	return OK;
}

Error WebRTCPeerConnectionLoopback::set_remote_description(const String &p_type, const String &p_sdp) {
	uint64_t remote = _parse_sdp(p_sdp);
	ERR_FAIL_COND_V_MSG(remote == 0 || remote == token, ERR_INVALID_PARAMETER, "Not a description from another WebRTCPeerConnectionLoopback.");
	ERR_FAIL_COND_V(p_type != "offer" && p_type != "answer", ERR_INVALID_PARAMETER);
	ERR_FAIL_COND_V_MSG(remote_set && remote_token != remote, ERR_ALREADY_IN_USE, "The loopback connection is already paired with another one.");
	remote_token = remote;
	remote_set = true;
	if (p_type == "offer") {
		signaling_state = SIGNALING_STATE_HAVE_REMOTE_OFFER;
		answer_pending = true;
	} else {
		signaling_state = SIGNALING_STATE_STABLE;
	}
	if (connection_state == STATE_NEW) {
		connection_state = STATE_CONNECTING;
	}
	return OK;
}

Error WebRTCPeerConnectionLoopback::add_ice_candidate(const String &p_sdp_mid_name, int p_sdp_mline_index_name, const String &p_sdp_name) {
	ERR_FAIL_COND_V(connection_state == STATE_CLOSED, ERR_UNAVAILABLE);
	// Every loopback candidate is reachable.
	return OK;
}

void WebRTCPeerConnectionLoopback::_link_one_way(List<Ref<WebRTCDataChannelLoopback>> &r_from, List<Ref<WebRTCDataChannelLoopback>> &r_to, List<Ref<WebRTCDataChannelLoopback>> &r_to_received) {
	for (const Ref<WebRTCDataChannelLoopback> &channel : r_from) {
		if (channel->link.is_valid() || channel->closed) {
			continue;
		}
		Ref<WebRTCDataChannelLoopback> other;
		if (channel->negotiated) {
			for (const Ref<WebRTCDataChannelLoopback> &candidate : r_to) {
				if (candidate->negotiated && candidate->id == channel->id && candidate->link.is_null() && !candidate->closed) {
					other = candidate;
					break;
				}
			}
			if (other.is_null()) {
				continue; // The other side has not created its half yet.
			}
		} else {
			other.instantiate();
			other->label = channel->label;
			other->protocol = channel->protocol;
			other->id = channel->id;
			other->ordered = channel->ordered;
			other->max_packet_life_time = channel->max_packet_life_time;
			other->max_retransmits = channel->max_retransmits;
			r_to.push_back(other);
			r_to_received.push_back(other);
		}
		Ref<WebRTCLoopbackLink> link;
		link.instantiate();
		channel->link = link;
		channel->side = 0;
		other->link = link;
		other->side = 1;
	}
}

void WebRTCPeerConnectionLoopback::_link_channels(WebRTCPeerConnectionLoopback *p_remote) {
	_link_one_way(channels, p_remote->channels, p_remote->received_channels);
	_link_one_way(p_remote->channels, channels, received_channels);
}

void WebRTCPeerConnectionLoopback::_close_channels() {
	for (const Ref<WebRTCDataChannelLoopback> &channel : channels) {
		channel->close();
	}
	received_channels.clear();
}

Error WebRTCPeerConnectionLoopback::poll() {
	if (connection_state == STATE_CLOSED) {
		return OK;
	}
	// Descriptions and candidates are delivered from poll(), like an asynchronous native implementation does.
	if (offer_pending) {
		offer_pending = false;
		emit_signal(SNAME("session_description_created"), "offer", _sdp());
	}
	if (answer_pending) {
		answer_pending = false;
		emit_signal(SNAME("session_description_created"), "answer", _sdp());
	}
	if (local_set && !candidate_sent) {
		candidate_sent = true;
		gathering_state = GATHERING_STATE_COMPLETE;
		emit_signal(SNAME("ice_candidate_created"), "0", 0, vformat("candidate:1 1 UDP 2122260223 127.0.0.1 9 typ host generation 0 %s%d", SDP_PREFIX, (int64_t)token));
	}

	WebRTCPeerConnectionLoopback *remote = _get_remote();
	if (connection_state == STATE_CONNECTING) {
		if (remote && local_set && remote_set && remote->remote_token == token && remote->local_set && remote->remote_set && remote->connection_state != STATE_CLOSED) {
			connection_state = STATE_CONNECTED;
			signaling_state = SIGNALING_STATE_STABLE;
		}
	} else if (connection_state == STATE_CONNECTED) {
		if (!remote || remote->connection_state == STATE_CLOSED || remote->connection_state == STATE_FAILED || remote->connection_state == STATE_DISCONNECTED) {
			connection_state = STATE_DISCONNECTED;
			_close_channels();
			return OK;
		}
	}
	if (connection_state == STATE_CONNECTED && remote && (remote->connection_state == STATE_CONNECTED || remote->connection_state == STATE_CONNECTING)) {
		_link_channels(remote);
	}

	if (!received_channels.is_empty()) {
		LocalVector<Ref<WebRTCDataChannelLoopback>> received;
		for (const Ref<WebRTCDataChannelLoopback> &channel : received_channels) {
			received.push_back(channel);
		}
		received_channels.clear();
		for (const Ref<WebRTCDataChannelLoopback> &channel : received) {
			emit_signal(SNAME("data_channel_received"), channel);
		}
	}
	return OK;
}

void WebRTCPeerConnectionLoopback::close() {
	if (connection_state == STATE_CLOSED) {
		return;
	}
	connection_state = STATE_CLOSED;
	signaling_state = SIGNALING_STATE_CLOSED;
	offer_pending = false;
	answer_pending = false;
	_close_channels();
}
