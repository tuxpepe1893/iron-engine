#!/usr/bin/env python3
"""Tests of the reference lobby directory (misc/iron/lobby_directory.py): registration, refresh, removal, the filters, the
token checks, input validation, the per-address cap and expiry, over real HTTP against a server process.

    misc/iron/test_lobby_directory.py
"""

import json
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

SERVER = Path(__file__).with_name("lobby_directory.py")
TTL = 2.0
MAX_BODY = 8192


def call(base, method, path, body=None, token=None, raw=None):
    data = raw if raw is not None else (None if body is None else json.dumps(body).encode())
    request = urllib.request.Request(base + path, data=data, method=method)
    if token:
        request.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(request, timeout=5) as response:
            return response.status, json.loads(response.read())
    except urllib.error.HTTPError as e:
        return e.code, json.loads(e.read() or b"{}")


def lobby(**changes):
    entry = {"name": "Arena", "port": 27015, "members": 2, "max_members": 8, "map": "res://arena.tscn", "game": "demo", "password": False, "transport": 0, "encrypted": False, "data": {"mode": "ctf"}}
    entry.update(changes)
    return entry


def names(base, query=""):
    status, reply = call(base, "GET", "/lobbies" + query)
    assert status == 200, (status, reply)
    return [e["name"] for e in reply["lobbies"]]


def run(base):
    status, first = call(base, "POST", "/lobbies", lobby(name="Arena", members=5))
    assert status == 201 and first["ttl"] == TTL and len(first["token"]) == 32, (status, first)
    call(base, "POST", "/lobbies", lobby(name="Castle", map="res://castle.tscn", members=8, data={"mode": "dm"}))
    call(base, "POST", "/lobbies", lobby(name="Other game", game="other", members=1, password=True))
    print("PASS registered three lobbies")

    status, reply = call(base, "GET", "/lobbies")
    assert [e["name"] for e in reply["lobbies"]] == ["Castle", "Arena", "Other game"], "fullest lobby first"
    entry = reply["lobbies"][1]
    assert entry["address"] == "127.0.0.1" and entry["port"] == 27015 and "token" not in entry and entry["id"] == first["id"], entry
    print("PASS listing, fullest first, with the caller's address and without tokens")

    assert names(base, "?game=demo") == ["Castle", "Arena"]
    assert names(base, "?game=demo&map=RES://ARENA.TSCN") == ["Arena"], "maps compare without case"
    assert names(base, "?data.mode=dm") == ["Castle"]
    assert names(base, "?data.mode=dm&data.team=red") == []
    assert names(base, "?hide_full=1") == ["Arena", "Other game"]
    assert names(base, "?hide_password=1") == ["Castle", "Arena"]
    assert names(base, "?limit=1") == ["Castle"]
    assert names(base, "?game=nothing") == []
    print("PASS filters: game, map, data, full, password, limit")

    status, _ = call(base, "PUT", "/lobbies/" + first["id"], lobby(name="Arena", members=9, max_members=16), token=first["token"])
    assert status == 200
    assert names(base, "?game=demo&map=res://arena.tscn") == ["Arena"]
    assert call(base, "GET", "/lobbies?game=demo")[1]["lobbies"][0]["name"] == "Arena", "the refreshed numbers count"
    assert call(base, "PUT", "/lobbies/" + first["id"], lobby(), token="wrong")[0] == 401
    assert call(base, "PUT", "/lobbies/" + first["id"], lobby())[0] == 401
    assert call(base, "DELETE", "/lobbies/" + first["id"], token="wrong")[0] == 401
    assert call(base, "PUT", "/lobbies/nothing", lobby(), token="x")[0] == 404
    print("PASS refresh needs the token")

    status, _ = call(base, "DELETE", "/lobbies/" + first["id"], token=first["token"])
    assert status == 200 and "Arena" not in names(base)
    assert call(base, "DELETE", "/lobbies/" + first["id"], token=first["token"])[0] == 404
    print("PASS remove")

    for bad in (lobby(port=0), lobby(port=70000), lobby(port="1"), lobby(members=-1), lobby(max_members=0), lobby(transport=9), lobby(name=""), lobby(data=[1]), []):
        assert call(base, "POST", "/lobbies", bad)[0] == 400, bad
    assert call(base, "POST", "/lobbies", raw=b"not json")[0] == 400
    assert call(base, "POST", "/lobbies", raw=b"x" * 9000)[0] == 400, "oversized bodies are refused"
    assert call(base, "GET", "/lobbies?limit=x")[0] == 400
    assert call(base, "GET", "/nothing")[0] == 404
    print("PASS invalid input is refused")

    status, reply = call(base, "POST", "/lobbies", lobby(name="Evil‮\x07\n" + "x" * 200, data={"a" * 100: "v", "k": "\x1b[31m" + "y" * 300}))
    assert status == 201
    evil = next(e for e in call(base, "GET", "/lobbies?game=demo")[1]["lobbies"] if e["id"] == reply["id"])
    assert evil["name"] == "Evil" + "x" * 60 and len(evil["data"]["a" * 32]) == 1 and len(evil["data"]["k"]) <= 128 and "\x1b" not in evil["data"]["k"], evil
    call(base, "DELETE", "/lobbies/" + reply["id"], token=reply["token"])
    print("PASS text is cut and stripped of control characters")

    for i in range(8):
        status, _ = call(base, "POST", "/lobbies", lobby(name=f"Fill {i}"))
        if status != 201:
            break
    assert status == 400, "an address can only list a few lobbies"
    print("PASS per-address cap")

    host, port = base[len("http://"):].split(":")
    for length, body in (("-1", b""), (str(MAX_BODY + 1), b"GET /lobbies HTTP/1.1\r\n\r\n")):
        with socket.create_connection((host, int(port)), timeout=3) as s:
            s.sendall(f"POST /lobbies HTTP/1.1\r\nHost: x\r\nContent-Length: {length}\r\n\r\n".encode() + body)
            reply = b""
            while chunk := s.recv(4096):
                reply += chunk
        assert reply.startswith(b"HTTP/1.1 400") and reply.count(b"HTTP/1.1") == 1, (length, reply)
    print("PASS a bad Content-Length is refused and the connection closed")

    time.sleep(TTL + 0.5)
    assert names(base) == [], "entries that are not refreshed expire"
    print("PASS expiry")


def main():
    server = subprocess.Popen([sys.executable, str(SERVER), "--host", "127.0.0.1", "--port", "0", "--ttl", str(TTL), "--max-per-ip", "6"], stdout=subprocess.PIPE, text=True)
    try:
        line = server.stdout.readline()
        assert line.startswith("LOBBY_DIRECTORY_LISTENING "), line
        run(f"http://127.0.0.1:{line.split()[1]}")
    finally:
        server.terminate()
        server.wait(timeout=5)
    print("LOBBY_DIRECTORY_PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
