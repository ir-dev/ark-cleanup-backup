#!/usr/bin/env python3
"""Serve ARK Cleanup for Android from this computer, to try it before hosting it.

    python3 serve.py              # http://localhost:8377  (this computer only)
    python3 serve.py --lan        # also reachable from other devices on the network
    python3 serve.py --port 9000

Standard library only, Python 3.9+. Nothing is logged about what the app finds: the app never
sends that to its server in the first place.

A phone needs a "secure" address before Chrome will install the app, open folders or ask for the
camera. `http://localhost` counts as secure, a plain `http://192.168...` address does not. So to
try it on a real phone over USB, forward the port:

    adb reverse tcp:8377 tcp:8377      # then open http://localhost:8377 in Chrome on the phone

For everyday use, put the `app/` folder on any HTTPS host. It is plain static files.
"""
import argparse
import http.server
import os
import socket
import sys

APP = os.path.join(os.path.dirname(os.path.abspath(__file__)), "app")


class Handler(http.server.SimpleHTTPRequestHandler):
    extensions_map = dict(http.server.SimpleHTTPRequestHandler.extensions_map, **{
        ".js": "text/javascript",
        ".mjs": "text/javascript",
        ".webmanifest": "application/manifest+json",
        ".svg": "image/svg+xml",
    })

    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=APP, **kwargs)

    def end_headers(self):
        # Always revalidate: while trying things out, an edit should show on the next reload.
        self.send_header("Cache-Control", "no-cache")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        super().end_headers()

    def log_message(self, fmt, *args):
        if os.environ.get("ARK_CLEANUP_QUIET"):
            return
        sys.stderr.write("%s  %s\n" % (self.log_date_time_string(), fmt % args))


def lan_address():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        s.connect(("10.255.255.255", 1))
        return s.getsockname()[0]
    except OSError:
        return ""
    finally:
        s.close()


def main():
    ap = argparse.ArgumentParser(description="Serve ARK Cleanup for Android.")
    ap.add_argument("--port", type=int, default=8377)
    ap.add_argument("--lan", action="store_true", help="listen on every network interface, not only this computer")
    args = ap.parse_args()

    host = "0.0.0.0" if args.lan else "127.0.0.1"
    server = http.server.ThreadingHTTPServer((host, args.port), Handler)
    print("ARK Cleanup for Android is at http://localhost:%d" % args.port)
    print("")
    print("On a phone, over USB:")
    print("  adb reverse tcp:%d tcp:%d" % (args.port, args.port))
    print("  then open http://localhost:%d in Chrome on the phone" % args.port)
    if args.lan:
        ip = lan_address()
        if ip:
            print("")
            print("On the network: http://%s:%d" % (ip, args.port))
            print("  (a plain http address is not 'secure', so on a phone the folder picker, install and")
            print("   camera will be missing there; use the USB route above or an HTTPS host)")
    print("")
    print("Ctrl+C stops it.")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nStopped.")
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
