"""Local HTTP server: serves the screen and a small JSON API bound to 127.0.0.1."""
from __future__ import annotations

import csv
import io
import json
import os
import secrets
import socket
import threading
import time
import webbrowser
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Optional
from urllib.parse import parse_qs, urlparse

from . import __version__
from . import rules as R
from .actions import ActionError, assert_deletable, delete_permanently, empty_directory, empty_trash, move_to_trash, reveal, run_command
from .scanner import Scanner
from .util import human

STATIC = Path(__file__).parent / "static"
MIME = {".html": "text/html; charset=utf-8", ".js": "application/javascript; charset=utf-8", ".css": "text/css; charset=utf-8",
        ".svg": "image/svg+xml", ".png": "image/png", ".ico": "image/x-icon"}


class App:
    def __init__(self, scanner: Scanner):
        self.scanner = scanner
        self.token = secrets.token_urlsafe(24)
        self.action_lock = threading.Lock()

    # ------------------------------------------------------------- actions
    def delete(self, ids, mode: str) -> dict:
        if self.scanner.status == "running":
            raise ActionError("a scan is running; wait for it to finish")
        if mode not in ("trash", "permanent"):
            raise ActionError("mode must be 'trash' or 'permanent'")
        home = self.scanner.cfg.home
        results = []
        freed = 0
        with self.action_lock:
            for iid in ids:
                it = self.scanner.get(str(iid))
                if not it:
                    results.append({"id": iid, "ok": False, "error": "unknown item"})
                    continue
                if it.keep:
                    results.append({"id": iid, "ok": False, "error": "marked as keep"})
                    continue
                if it.status in ("deleted", "trashed"):
                    results.append({"id": iid, "ok": False, "error": "already removed"})
                    continue
                try:
                    assert_deletable(it.path, home)
                    if it.kind == "trash":
                        removed, errors = empty_directory(it.path)
                        if errors and not removed:
                            raise ActionError("; ".join(errors[:3]))
                        action = "emptied"
                    elif mode == "trash":
                        move_to_trash(it.path, home)
                        action = "trashed"
                    else:
                        delete_permanently(it.path)
                        action = "deleted"
                    it.status = action
                    freed += it.size
                    results.append({"id": iid, "ok": True, "action": action, "size": it.size})
                except (OSError, ActionError) as exc:
                    msg = str(exc)
                    if "Cross-device" in msg or "EXDEV" in msg or getattr(exc, "errno", None) == 18:
                        msg = "on another volume: use 'Delete permanently'"
                    it.status = "error: " + msg
                    results.append({"id": iid, "ok": False, "error": msg})
        return {"results": results, "freed": freed, "freed_human": human(freed), "disk": self.scanner.disk()}

    def export_csv(self) -> str:
        buf = io.StringIO()
        w = csv.writer(buf)
        w.writerow(["tier", "category", "size_bytes", "size", "age_days", "path", "reason", "fix", "status"])
        for it in self.scanner.sorted_items():
            w.writerow([it.tier, it.category, it.size, human(it.size), it.age_days, it.path, it.reason, it.fix, it.status])
        return buf.getvalue()


class Handler(BaseHTTPRequestHandler):
    server_version = "ARK Cleanup/" + __version__
    app: App = None  # set by make_server

    def log_message(self, fmt, *args):  # quiet
        pass

    # ------------------------------------------------------------- helpers
    def _json(self, data, status=HTTPStatus.OK):
        body = json.dumps(data).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _text(self, body: str, ctype: str, status=HTTPStatus.OK, filename: Optional[str] = None):
        self._bytes(body.encode("utf-8"), ctype, status, filename)

    def _bytes(self, data: bytes, ctype: str, status=HTTPStatus.OK, filename: Optional[str] = None):
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        if filename:
            self.send_header("Content-Disposition", 'attachment; filename="%s"' % filename)
        self.end_headers()
        self.wfile.write(data)

    def _host_ok(self) -> bool:
        host = (self.headers.get("Host") or "").split(":")[0]
        return host in ("127.0.0.1", "localhost", "[::1]", "::1")

    def _authed(self, query) -> bool:
        tok = self.headers.get("X-Ark-Cleanup-Token") or (query.get("t") or [""])[0]
        return secrets.compare_digest(tok, self.app.token)

    def _body(self) -> dict:
        n = int(self.headers.get("Content-Length") or 0)
        if n > 2_000_000:
            raise ValueError("body too large")
        raw = self.rfile.read(n) if n else b"{}"
        return json.loads(raw.decode("utf-8") or "{}")

    # ------------------------------------------------------------- GET
    def do_GET(self):
        if not self._host_ok():
            return self._json({"error": "bad host"}, HTTPStatus.FORBIDDEN)
        url = urlparse(self.path)
        query = parse_qs(url.query)
        if url.path in ("/", "/index.html"):
            html = (STATIC / "index.html").read_text(encoding="utf-8")
            html = html.replace("__TOKEN__", self.app.token).replace("__VERSION__", __version__)
            return self._text(html, MIME[".html"])
        if url.path.startswith("/static/"):
            name = os.path.basename(url.path)
            f = STATIC / name
            if not f.is_file():
                return self._json({"error": "not found"}, HTTPStatus.NOT_FOUND)
            return self._bytes(f.read_bytes(), MIME.get(f.suffix, "application/octet-stream"))   # bytes: logos are PNG
        if not self._authed(query):
            return self._json({"error": "unauthorised"}, HTTPStatus.UNAUTHORIZED)
        if url.path == "/api/state":
            return self._json(self.app.scanner.snapshot())
        if url.path == "/api/export":
            fmt = (query.get("format") or ["json"])[0]
            if fmt == "csv":
                return self._text(self.app.export_csv(), "text/csv; charset=utf-8", filename="ark-cleanup-report.csv")
            snap = self.app.scanner.snapshot()
            snap.pop("categories", None)
            return self._text(json.dumps(snap, indent=2), "application/json; charset=utf-8", filename="ark-cleanup-report.json")
        return self._json({"error": "not found"}, HTTPStatus.NOT_FOUND)

    # ------------------------------------------------------------- POST
    def do_POST(self):
        if not self._host_ok():
            return self._json({"error": "bad host"}, HTTPStatus.FORBIDDEN)
        url = urlparse(self.path)
        if not self._authed({}):
            return self._json({"error": "unauthorised"}, HTTPStatus.UNAUTHORIZED)
        try:
            body = self._body()
        except (ValueError, UnicodeDecodeError) as exc:
            return self._json({"error": "bad request: %s" % exc}, HTTPStatus.BAD_REQUEST)
        app = self.app
        sc = app.scanner
        try:
            if url.path == "/api/scan":
                started = sc.start()
                return self._json({"started": started, "status": sc.status}, HTTPStatus.OK if started else HTTPStatus.CONFLICT)
            if url.path == "/api/delete":
                ids = body.get("ids") or []
                if not isinstance(ids, list) or len(ids) > 20000:
                    raise ActionError("ids must be a list")
                return self._json(app.delete(ids, body.get("mode", "trash")))
            if url.path == "/api/keep":
                it = sc.set_keep(str(body.get("id", "")), bool(body.get("keep", True)))
                if not it:
                    return self._json({"error": "unknown item"}, HTTPStatus.NOT_FOUND)
                return self._json({"id": it.id, "keep": it.keep})
            if url.path == "/api/reveal":
                it = sc.get(str(body.get("id", "")))
                if not it:
                    return self._json({"error": "unknown item"}, HTTPStatus.NOT_FOUND)
                reveal(it.path)
                return self._json({"ok": True})
            if url.path == "/api/hint":
                hid = str(body.get("id", ""))
                hint = next((h for h in R.HINTS if h.id == hid), None)
                if not hint or not hint.cmd or not hint.runnable:
                    return self._json({"error": "unknown or non-runnable hint"}, HTTPStatus.NOT_FOUND)
                before = sc.disk()
                code, out = run_command(hint.cmd)
                after = sc.disk()
                return self._json({"code": code, "output": out, "freed": max(0, after["free"] - before["free"]), "disk": after})
            if url.path == "/api/empty-trash":
                if sc.status == "running":
                    raise ActionError("a scan is running")
                before = sc.disk()
                removed, errors = empty_trash(sc.cfg.home)
                after = sc.disk()
                for it in sc.sorted_items():
                    if it.kind == "trash" and not it.status:
                        it.status = "emptied"
                return self._json({"removed": removed, "errors": errors, "freed": max(0, after["free"] - before["free"]), "disk": after})
        except ActionError as exc:
            return self._json({"error": str(exc)}, HTTPStatus.CONFLICT)
        return self._json({"error": "not found"}, HTTPStatus.NOT_FOUND)


def free_port(preferred: int = 0) -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        try:
            s.bind(("127.0.0.1", preferred))
        except OSError:
            s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def make_server(scanner: Scanner, port: int = 0):
    app = App(scanner)
    handler = type("BoundHandler", (Handler,), {"app": app})
    port = free_port(port)
    httpd = ThreadingHTTPServer(("127.0.0.1", port), handler)
    httpd.daemon_threads = True
    return httpd, app


def serve(scanner: Scanner, port: int = 0, open_browser: bool = True) -> None:
    httpd, app = make_server(scanner, port)
    url = "http://127.0.0.1:%d/?t=%s" % (httpd.server_address[1], app.token)
    print("ARK Cleanup %s is running at %s" % (__version__, url), flush=True)
    print("Press Ctrl+C to stop.", flush=True)
    scanner.start()
    if open_browser:
        threading.Timer(0.6, lambda: webbrowser.open(url)).start()
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        scanner.cancel()
        httpd.server_close()
