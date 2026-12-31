"""Opt-in updater integration test. Requires a clean signed upstream Git revision, not a clean worktree."""
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
from urllib.request import urlopen
import zipfile


repo = Path(__file__).resolve().parents[1]
server = repo / "src/SpoonerSystems.Server/bin/Release/net10.0/SpoonerSystems.Server.exe"


class Release(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path.endswith("/releases/latest"):
            self.send_response(200)
            self.end_headers()
            self.wfile.write(json.dumps(dict(tag_name="v" + version, zipball_url=api + "/archive")).encode())
        elif self.path == "/archive":
            self.send_response(200)
            self.send_header("Content-Length", str(package.stat().st_size))
            self.end_headers()
            with package.open("rb") as source:
                shutil.copyfileobj(source, self.wfile, 1024 * 1024)
        else:
            self.send_error(404)


@contextmanager
def host():
    env = dict(os.environ, SPOONER_TEST_ROOT=str(root), SPOONER_UPDATE_API=api, SPOONER_UPDATE_PEEK=api + "/peek")
    with subprocess.Popen([str(server)], cwd=root, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as child:
        try:
            line = child.stdout.readline().decode().strip()
            assert line.startswith("READY "), line
            yield "http://127.0.0.1:" + line.split()[1] + "/api/update"
        finally:
            child.communicate()
            assert child.returncode == 0


def request(url, body=None):
    with urlopen(url, body, timeout=10) as response:
        return json.load(response)


def install(url):
    state = request(url + "/stable", b"")
    assert state["back"] and state["latest"] == version, state
    for _ in range(600):
        state = request(url)
        if state["status"] in ("ready", "idle"):
            return state
        time.sleep(.25)
    raise TimeoutError(state)


with tempfile.TemporaryDirectory(prefix="SpoonerRelease-") as temp, ThreadingHTTPServer(("127.0.0.1", 0), Release) as http:
    root = Path(temp)
    package = root / "release.zip"
    revision = sys.argv[1] if len(sys.argv) > 1 else "00d07e6"
    subprocess.run(["git", "archive", "--format=zip", "-0", "--prefix=release/", "-o", str(package), "--", revision],
                   cwd=repo, check=True)
    with zipfile.ZipFile(package) as archive:
        version = archive.read("release/VERSION").decode().strip()
        index = archive.getinfo("release/app/index.html")
        assert index.compress_type == zipfile.ZIP_STORED
    api = f"http://127.0.0.1:{http.server_port}"
    threading.Thread(target=http.serve_forever, daemon=True).start()
    (root / "VERSION").write_text("9.0.0.1")
    marker = root / "data/update/active"
    # Change one byte without altering the manifest or file length.
    with package.open("r+b") as output:
        output.seek(index.header_offset + 26)
        lengths = struct.unpack("<HH", output.read(4))
        start = output.tell() + sum(lengths)
        output.seek(start)
        old = output.read(1)
        output.seek(start)
        output.write(bytes([old[0] ^ 1]))
    with host() as url:
        failed = install(url)
        assert failed["refused"] and not marker.exists(), failed
        with package.open("r+b") as output:
            output.seek(start)
            output.write(old)
        success = install(url)
        assert success["status"] == "ready", success
        assert request(url)["current"] == "9.0.0.1"
        stage = marker.parent / marker.read_text()
        for name in ("app/index.html", "models/holo", "server/kit_map.json", "keybinds/LIVE.json"):
            assert (stage / name).exists(), name
        for name in ("bin", "runtime", "src", "server/dash_server.pyc", "data"):
            assert not (stage / name).exists(), name
    with host() as url:
        assert request(url)["current"] == version
    http.shutdown()
    print("Verified signed release", version, "and rejection of a modified file")
