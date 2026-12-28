# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""Serves the payload's trace viewer and one trace folder, and logs every request.

serve.py <viewer folder> <trace folder> <request log>

The two routes of upstream's own `show-trace` server and nothing else: the viewer's
files under /trace/, and /trace/file?path=<name> from the one folder. A name that ends
in .json and does not exist is answered with a list of the files it stands for, as
upstream's traceDescriptor does. `path` is a name relative to the folder here, where
upstream sends whole paths. It prints its port and ends when its standard input closes.
"""

import http.server
import json
import os
import sys
import threading
import urllib.parse

VIEWER, TRACES, LOG = (os.path.abspath(path) for path in sys.argv[1:4])
TYPES = {
    ".html": "text/html; charset=utf-8",
    ".js": "text/javascript; charset=utf-8",
    ".css": "text/css; charset=utf-8",
    ".svg": "image/svg+xml",
    ".ttf": "font/ttf",
    ".webmanifest": "application/manifest+json",
}
FOLDERS = ("resources", "screencast", "screenshots", "aria", "attachments", "src")


def inside(root, name):
    path = os.path.realpath(os.path.join(root, name))
    return path if path.startswith(os.path.realpath(root) + os.sep) else None


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *_):
        pass

    def answer(self, status, body=b"", kind="application/octet-stream"):
        with open(LOG, "a", encoding="utf-8", newline="\n") as log:
            log.write(json.dumps({
                "status": status,
                "path": self.path,
                "bytes": len(body),
                "range": self.headers.get("Range"),
                "site": self.headers.get("Sec-Fetch-Site"),
                "mode": self.headers.get("Sec-Fetch-Mode"),
                "dest": self.headers.get("Sec-Fetch-Dest"),
                "origin": self.headers.get("Origin"),
            }) + "\n")
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        target = urllib.parse.urlsplit(self.path)

        if target.path == "/trace/file":
            name = urllib.parse.parse_qs(target.query).get("path", [""])[0]
            path = inside(TRACES, name)

            if path and os.path.isfile(path):
                with open(path, "rb") as file:
                    return self.answer(200, file.read())

            if path and name.endswith(".json"):
                return self.answer(200, json.dumps(self.descriptor(name[:-5])).encode(), "application/json")

            return self.answer(404)

        path = inside(VIEWER, target.path.removeprefix("/trace/")) if target.path.startswith("/trace/") else None

        if path and os.path.isfile(path):
            with open(path, "rb") as file:
                return self.answer(200, file.read(), TYPES.get(os.path.splitext(path)[1], "application/octet-stream"))

        return self.answer(404)

    @staticmethod
    def descriptor(prefix):
        names = [name for name in sorted(os.listdir(TRACES)) if name.startswith(prefix)]

        for folder in FOLDERS:
            if os.path.isdir(os.path.join(TRACES, folder)):
                names += [f"{folder}/{name}" for name in sorted(os.listdir(os.path.join(TRACES, folder)))]

        return {"entries": [{"name": name, "path": "file?path=" + urllib.parse.quote(name, safe="")} for name in names]}


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
print(server.server_address[1], flush=True)
threading.Thread(target=server.serve_forever, daemon=True).start()
sys.stdin.read()
