#!/usr/bin/env python3
"""Localhost CLI client for lucia.dll's opt-in control hook (127.0.0.1:47379)."""
import argparse
import base64
import json
import socket
import sys

DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 47379


def send(line: str, host: str = DEFAULT_HOST, port: int = DEFAULT_PORT, timeout: float = 8.0) -> str:
    with socket.create_connection((host, port), timeout=timeout) as sock:
        sock.settimeout(timeout)
        sock.sendall((line + "\n").encode("utf-8"))
        chunks = []
        while True:
            data = sock.recv(65536)
            if not data:
                break
            chunks.append(data)
            if b"\n" in data:
                break
    return b"".join(chunks).decode("utf-8", errors="replace").strip()


def print_reply(reply: str, raw: bool = False) -> int:
    if reply.startswith("OK "):
        payload = reply[3:]
        if raw:
            print(payload)
        else:
            try:
                print(json.dumps(json.loads(payload), indent=2, ensure_ascii=False))
            except json.JSONDecodeError:
                print(payload)
        return 0
    print(reply, file=sys.stderr)
    return 1


def main() -> int:
    parser = argparse.ArgumentParser(description="Control a running PGR-AscNet client via lucia.dll")
    parser.add_argument("--host", default=DEFAULT_HOST)
    parser.add_argument("--port", type=int, default=DEFAULT_PORT)
    parser.add_argument("--raw", action="store_true")
    sub = parser.add_subparsers(dest="cmd", required=True)

    sub.add_parser("ping")
    sub.add_parser("status")
    sub.add_parser("perf")
    sub.add_parser("reset-perf")
    sub.add_parser("save")

    p_cat = sub.add_parser("catalogue")
    p_cat.add_argument("filter", nargs="?", default="")

    p_xp = sub.add_parser("xuiprof")
    p_xp.add_argument("action", nargs="?", default="show", choices=["show", "on", "off", "reset"])

    p_set = sub.add_parser("set")
    p_set.add_argument("key")
    p_set.add_argument("value")

    p_unset = sub.add_parser("unset")
    p_unset.add_argument("key")

    p_lua = sub.add_parser("lua")
    p_lua.add_argument("code", nargs="?")
    p_lua.add_argument("-f", "--file")

    args = parser.parse_args()
    if args.cmd == "ping":
        line = "PING"
    elif args.cmd == "status":
        line = "STATUS"
    elif args.cmd == "perf":
        line = "PERF"
    elif args.cmd == "reset-perf":
        line = "RESET_PERF"
    elif args.cmd == "save":
        line = "SAVE"
    elif args.cmd == "catalogue":
        line = f"CATALOGUE {args.filter}".strip()
    elif args.cmd == "xuiprof":
        line = "XUIPROF" if args.action == "show" else f"XUIPROF {args.action}"
    elif args.cmd == "set":
        line = f"SET {args.key} {args.value}"
    elif args.cmd == "unset":
        line = f"UNSET {args.key}"
    elif args.cmd == "lua":
        if args.file:
            with open(args.file, "r", encoding="utf-8") as fh:
                source = fh.read()
        elif args.code is not None:
            source = args.code
        else:
            source = sys.stdin.read()
        encoded = base64.b64encode(source.encode("utf-8")).decode("ascii")
        line = f"LUA_B64 {encoded}"
    else:
        return 2

    try:
        reply = send(line, host=args.host, port=args.port)
    except OSError as exc:
        print(f"ERR connect {args.host}:{args.port}: {exc}", file=sys.stderr)
        return 1
    return print_reply(reply, raw=args.raw)


if __name__ == "__main__":
    raise SystemExit(main())
