"""A minimal stand-in for the editor's side of Godot's remote debugger protocol, for tests.

The game connects to a TCP port the editor listens on. Each message is a 4-byte little-endian size and then a Variant
(binary encoding) holding [message name, thread id, data array]. This decodes the Variant types the game's messages use
and encodes what a test sends back, such as `profiler:<name>` to switch a profiler on.
"""

import socket
import struct
import threading

NIL, BOOL, INT, FLOAT, STRING, ARRAY, DICTIONARY = 0, 1, 2, 3, 4, 28, 27
FLAG_64 = 1 << 16


class Unsupported(Exception):
    pass


def _pad(length):
    return (4 - length % 4) % 4


def decode(data, pos=0):
    """Return (value, new position) of the Variant at data[pos]."""
    (header,) = struct.unpack_from("<I", data, pos)
    pos += 4
    kind, wide = header & 0xFFFF, bool(header & FLAG_64)
    if kind == NIL:
        return None, pos
    if kind == BOOL:
        return bool(struct.unpack_from("<I", data, pos)[0]), pos + 4
    if kind == INT:
        return (struct.unpack_from("<q", data, pos)[0], pos + 8) if wide else (struct.unpack_from("<i", data, pos)[0], pos + 4)
    if kind == FLOAT:
        return (struct.unpack_from("<d", data, pos)[0], pos + 8) if wide else (struct.unpack_from("<f", data, pos)[0], pos + 4)
    if kind == STRING:
        (length,) = struct.unpack_from("<I", data, pos)
        pos += 4
        return data[pos : pos + length].decode("utf-8"), pos + length + _pad(length)
    if kind == ARRAY:
        (count,) = struct.unpack_from("<I", data, pos)
        pos += 4
        items = []
        for _ in range(count & 0x7FFFFFFF):
            item, pos = decode(data, pos)
            items.append(item)
        return items, pos
    if kind == DICTIONARY:
        (count,) = struct.unpack_from("<I", data, pos)
        pos += 4
        result = {}
        for _ in range(count & 0x7FFFFFFF):
            key, pos = decode(data, pos)
            result[key], pos = decode(data, pos)
        return result, pos
    raise Unsupported(kind)


def encode(value):
    if value is None:
        return struct.pack("<I", NIL)
    if isinstance(value, bool):
        return struct.pack("<II", BOOL, int(value))
    if isinstance(value, int):
        return struct.pack("<Iq", INT | FLAG_64, value)
    if isinstance(value, str):
        raw = value.encode("utf-8")
        return struct.pack("<II", STRING, len(raw)) + raw + b"\0" * _pad(len(raw))
    if isinstance(value, list):
        return struct.pack("<II", ARRAY, len(value)) + b"".join(encode(item) for item in value)
    raise TypeError(type(value))


class FakeEditor:
    """Listens for one game, collects its messages as (name, thread, data) and sends commands back."""

    def __init__(self, port):
        self.listener = socket.socket()
        self.listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.listener.bind(("127.0.0.1", port))
        self.listener.listen(1)
        self.messages = []
        self.connection = None
        self._lock = threading.Lock()
        threading.Thread(target=self._serve, daemon=True).start()

    def _serve(self):
        self.connection, _ = self.listener.accept()
        buffer = b""
        while True:
            try:
                chunk = self.connection.recv(65536)
            except OSError:
                return
            if not chunk:
                return
            buffer += chunk
            while len(buffer) >= 4:
                (size,) = struct.unpack_from("<I", buffer)
                if len(buffer) < 4 + size:
                    break
                payload, buffer = buffer[4 : 4 + size], buffer[4 + size :]
                try:
                    message, _ = decode(payload)
                except (Unsupported, struct.error):
                    continue
                with self._lock:
                    self.messages.append(tuple(message))

    def snapshot(self):
        with self._lock:
            return list(self.messages)

    def send(self, name, data, thread):
        payload = encode([name, thread, data])
        self.connection.sendall(struct.pack("<I", len(payload)) + payload)

    def close(self):
        for sock in (self.connection, self.listener):
            if sock:
                sock.close()
