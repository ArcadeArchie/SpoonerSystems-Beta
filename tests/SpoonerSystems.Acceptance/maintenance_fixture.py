"""Loopback-only release and crash relay for both server implementations."""
import io
import json
import sys
import threading
import time
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


class Handler(BaseHTTPRequestHandler):
    def reply(self, body, status=200):
        if not isinstance(body, bytes):
            body = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path.endswith("/releases/latest"):
            self.reply(dict(tag_name="v0.2.12", body="New map\n<!-- size: 345678 -->\n<!-- map -->",
                            zipball_url=f"http://127.0.0.1:{self.server.server_port}/release.zip"))
        elif self.path.endswith(".zip"):
            if self.path == "/beta.zip":
                for _ in range(100):
                    if Path("resume").exists():
                        break
                    time.sleep(.05)
            data = io.BytesIO()
            with zipfile.ZipFile(data, "w") as archive:
                archive.writestr("build/VERSION", "0.2.12.1" if self.path == "/beta.zip" else "0.2.12")
                archive.writestr("build/bin/SpoonerSystems.exe", "fake")
                archive.writestr("build/app/index.html", "fake")
                archive.writestr("build/MANIFEST.txt", "spooner-systems-manifest 1\nversion 0.2.12\n")
                archive.writestr("build/MANIFEST.sig", "00" * 64)
            self.reply(data.getvalue())
        else:
            self.reply({}, 404)

    def do_POST(self):
        body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
        if self.path == "/crash":
            Path("uploaded.json").write_bytes(body)
            if Path("reject").exists():
                self.reply({"error": "rejected"}, 400)
            else:
                self.reply({"issue": 42})
        elif self.path in ("/beta/me", "/beta/get"):
            self.reply({"on": True, "path": self.path})
        else:
            self.reply({}, 404)


with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    print("READY", server.server_port, flush=True)
    sys.stdin.buffer.read(1)
    server.shutdown()
