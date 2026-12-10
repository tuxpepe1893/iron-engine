#!/usr/bin/env python3
"""Reference lobby directory for Iron Engine games: a small HTTP service that lists lobbies from the internet.

Hosts register their lobby, refresh it while it is open and remove it when it closes; players ask for the list, filtered
by game, map, lobby data, free slots and password. There is no hosted service: run this script (or anything that speaks
the same protocol) wherever the game's players can reach it, and set Networking.LobbyDirectory (dedicated server:
--server-directory=<url>) to its URL. Needs only the Python standard library; entries live in memory.

    misc/iron/lobby_directory.py [--host 0.0.0.0] [--port 8787] [--ttl 60] [--max-lobbies 2000] [--max-per-ip 8]

Protocol (JSON, UTF-8, bodies up to 8 KB):

  POST   /lobbies        register: {"name","port","members","max_members","map","game","password","transport",
                         "encrypted","data"} -> 201 {"id","token","ttl"}. The address listed is the one the request
                         came from, so a host can only list itself.
  PUT    /lobbies/<id>   refresh with the current numbers (same body), "Authorization: Bearer <token>" -> 200.
  DELETE /lobbies/<id>   remove, same header -> 200.
  GET    /lobbies        list: query game=, map=, hide_full=1, hide_password=1, data.<key>=<value>, limit= ->
                         200 {"lobbies":[{"id","address","port",...}]}, fullest first.

An entry that is not refreshed for ttl seconds disappears. Text is cut to length and stripped of control characters.
Run behind a TLS reverse proxy for https:// (then the listed address is the proxy's: start with --trust-forwarded to
use the X-Forwarded-For header instead, and only then).
"""

import argparse
import json
import secrets
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

MAX_BODY = 8192
MAX_DATA_ENTRIES = 16
TRANSPORTS = (0, 1, 2)  # ENet, WebSocket, WebRTC


def clean(value, limit):
    """A string cut to limit characters, without control or bidirectional-override characters."""
    if not isinstance(value, str):
        return ""
    kept = [
        c
        for c in value
        if c.isprintable() and c not in "​‎‏" and not ("‪" <= c <= "‮") and not ("⁦" <= c <= "⁩")
    ]
    return "".join(kept[:limit])


class Invalid(Exception):
    pass


def parse_entry(body):
    """Validate a registration or refresh body and return the entry fields."""
    if not isinstance(body, dict):
        raise Invalid("the body must be a JSON object")

    def number(key, low, high):
        value = body.get(key)
        if isinstance(value, bool) or not isinstance(value, int) or not low <= value <= high:
            raise Invalid(f"{key} must be an integer from {low} to {high}")
        return value

    data = body.get("data", {})
    if not isinstance(data, dict):
        raise Invalid("data must be an object")
    entry = {
        "name": clean(body.get("name"), 64),
        "port": number("port", 1, 65535),
        "members": number("members", 0, 4096),
        "max_members": number("max_members", 1, 4096),
        "map": clean(body.get("map", ""), 128),
        "game": clean(body.get("game", ""), 128),
        "password": bool(body.get("password", False)),
        "transport": number("transport", min(TRANSPORTS), max(TRANSPORTS)),
        "encrypted": bool(body.get("encrypted", False)),
        "data": {clean(k, 32): clean(v, 128) for k, v in list(data.items())[:MAX_DATA_ENTRIES] if clean(k, 32)},
    }
    if not entry["name"]:
        raise Invalid("name must not be empty")
    return entry


class Directory:
    def __init__(self, ttl, max_lobbies, max_per_ip):
        self.ttl = ttl
        self.max_lobbies = max_lobbies
        self.max_per_ip = max_per_ip
        self.lobbies = {}
        self.lock = threading.Lock()

    def _expire(self, now):
        for lobby_id in [i for i, e in self.lobbies.items() if e["expires"] <= now]:
            del self.lobbies[lobby_id]

    def register(self, address, entry):
        with self.lock:
            now = time.monotonic()
            self._expire(now)
            if len(self.lobbies) >= self.max_lobbies:
                raise Invalid("the directory is full")
            if sum(1 for e in self.lobbies.values() if e["address"] == address) >= self.max_per_ip:
                raise Invalid("too many lobbies from this address")
            lobby_id = secrets.token_hex(8)
            token = secrets.token_hex(16)
            self.lobbies[lobby_id] = {**entry, "address": address, "token": token, "expires": now + self.ttl}
            return lobby_id, token

    def refresh(self, lobby_id, token, entry):
        with self.lock:
            now = time.monotonic()
            self._expire(now)
            current = self.lobbies.get(lobby_id)
            if current is None:
                return 404
            if not secrets.compare_digest(current["token"], token):
                return 401
            self.lobbies[lobby_id] = {**current, **entry, "expires": now + self.ttl}
            return 200

    def remove(self, lobby_id, token):
        with self.lock:
            current = self.lobbies.get(lobby_id)
            if current is None:
                return 404
            if not secrets.compare_digest(current["token"], token):
                return 401
            del self.lobbies[lobby_id]
            return 200

    def query(self, params):
        with self.lock:
            self._expire(time.monotonic())
            found = []
            for lobby_id, entry in self.lobbies.items():
                if params.get("game") is not None and entry["game"] != params["game"]:
                    continue
                if params.get("map") is not None and entry["map"].lower() != params["map"].lower():
                    continue
                if params.get("hide_full") and entry["members"] >= entry["max_members"]:
                    continue
                if params.get("hide_password") and entry["password"]:
                    continue
                if any(entry["data"].get(k) != v for k, v in params["data"].items()):
                    continue
                found.append({"id": lobby_id, **{k: v for k, v in entry.items() if k not in ("token", "expires")}})
            found.sort(key=lambda e: -e["members"])
            return found[: params["limit"]]


def make_handler(directory, trust_forwarded):
    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        # A client that stalls mid-request does not hold its thread forever.
        timeout = 10
        server_version = "IronLobbyDirectory/1"

        def log_message(self, format, *args):
            pass

        def _reply(self, status, body=None):
            payload = json.dumps(body if body is not None else {}).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)

        def _error(self, status, message):
            self._reply(status, {"error": message})

        def _read_body(self):
            # A body that is refused is not read, so its bytes must not be taken for the next request.
            self.close_connection = True
            if "chunked" in self.headers.get("Transfer-Encoding", "").lower():
                raise Invalid("send the body with a Content-Length")
            try:
                length = int(self.headers.get("Content-Length", "0"))
            except ValueError:
                raise Invalid("bad Content-Length")
            if length < 0:
                raise Invalid("bad Content-Length")
            if length > MAX_BODY:
                raise Invalid("the body is too large")
            self.close_connection = False
            try:
                return json.loads(self.rfile.read(length).decode("utf-8"))
            except (UnicodeDecodeError, json.JSONDecodeError):
                raise Invalid("the body is not JSON")

        def _token(self):
            header = self.headers.get("Authorization", "")
            return header[7:] if header.startswith("Bearer ") else ""

        def _address(self):
            if trust_forwarded and self.headers.get("X-Forwarded-For"):
                return clean(self.headers["X-Forwarded-For"].split(",")[0].strip(), 64)
            return self.client_address[0]

        def _lobby_id(self):
            parts = urlparse(self.path).path.strip("/").split("/")
            return parts[1] if len(parts) == 2 and parts[0] == "lobbies" else None

        def do_POST(self):
            if urlparse(self.path).path.rstrip("/") != "/lobbies":
                return self._error(404, "unknown path")
            try:
                lobby_id, token = directory.register(self._address(), parse_entry(self._read_body()))
            except Invalid as e:
                return self._error(400, str(e))
            self._reply(201, {"id": lobby_id, "token": token, "ttl": directory.ttl})

        def do_PUT(self):
            lobby_id = self._lobby_id()
            if lobby_id is None:
                return self._error(404, "unknown path")
            try:
                status = directory.refresh(lobby_id, self._token(), parse_entry(self._read_body()))
            except Invalid as e:
                return self._error(400, str(e))
            self._reply(status) if status == 200 else self._error(status, "unknown lobby" if status == 404 else "wrong token")

        def do_DELETE(self):
            lobby_id = self._lobby_id()
            if lobby_id is None:
                return self._error(404, "unknown path")
            status = directory.remove(lobby_id, self._token())
            self._reply(status) if status == 200 else self._error(status, "unknown lobby" if status == 404 else "wrong token")

        def do_GET(self):
            url = urlparse(self.path)
            if url.path.rstrip("/") != "/lobbies":
                return self._error(404, "unknown path")
            query = {k: v[0] for k, v in parse_qs(url.query).items()}
            try:
                limit = max(1, min(500, int(query.get("limit", "100"))))
            except ValueError:
                return self._error(400, "limit must be a number")
            params = {
                "game": query.get("game"),
                "map": query.get("map"),
                "hide_full": query.get("hide_full") == "1",
                "hide_password": query.get("hide_password") == "1",
                "data": {k[5:]: v for k, v in query.items() if k.startswith("data.")},
                "limit": limit,
            }
            self._reply(200, {"lobbies": directory.query(params)})

    return Handler


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", default="0.0.0.0")
    parser.add_argument("--port", type=int, default=8787, help="0 picks a free port (printed on start)")
    parser.add_argument("--ttl", type=float, default=60.0, help="seconds an entry lives without a refresh")
    parser.add_argument("--max-lobbies", type=int, default=2000)
    parser.add_argument("--max-per-ip", type=int, default=8)
    parser.add_argument("--trust-forwarded", action="store_true", help="list the X-Forwarded-For address (behind a reverse proxy only)")
    args = parser.parse_args()
    directory = Directory(args.ttl, args.max_lobbies, args.max_per_ip)
    server = ThreadingHTTPServer((args.host, args.port), make_handler(directory, args.trust_forwarded))
    server.daemon_threads = True
    print(f"LOBBY_DIRECTORY_LISTENING {server.server_address[1]}", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    return 0


if __name__ == "__main__":
    sys.exit(main())
