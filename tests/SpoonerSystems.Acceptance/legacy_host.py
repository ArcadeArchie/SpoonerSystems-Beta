"""Start the shipped HTTP handler without game, updater or reporting workers."""

import importlib.util
import json
import os
import runpy
from pathlib import Path
import shutil
import sys
import threading
import time


def start(source):
    ready = sys.stdout
    sys.stdout = sys.stderr
    root = Path.cwd()
    game = root / "game"
    if not game.is_dir() or not (root / "data").is_dir():
        raise RuntimeError("Run via the acceptance test fixture in a fresh workspace.")
    os.environ.update(SC_GAME_ROOT=str(game), SC_KEYBIND_DATA=str(root / "keybinds"),
                      SPOONER_BIND="127.0.0.1", SPOONER_PORT="0", SPOONER_PAGE_PORT="0")
    # The server resolves its data directory relative to __file__.
    module = root / "server" / "dash_server.pyc"
    module.parent.mkdir(exist_ok=True)
    shutil.copyfile(source, module)
    for name in ("pressable", "game_actions_extra"):
        shutil.copyfile(source.with_name(name + ".json"), module.parent / (name + ".json"))
    if os.environ.get("SPOONER_TEST_LOG") == "1":
        for name in ("contract_rewards", "game_words", "kit_map", "ship_names", "weapon_names"):
            shutil.copyfile(source.with_name(name + ".json"), module.parent / (name + ".json"))
    spec = importlib.util.spec_from_file_location("legacy_dash", module)
    dash = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(dash)
    if Path(dash.DATA) != root / "data":
        raise RuntimeError("Unexpected server data directory")

    # Leave parsing, HTTP handling and persistence intact. Hide the real PC.
    dash.SC_CRASHES = str(root / "Star Citizen" / "Crashes")
    dash.EAC_LOGS = str(root / "EasyAntiCheat")
    os.environ["USERPROFILE"] = str(root)
    if os.environ.get("SPOONER_UPDATE_API", "").startswith("http://127.0.0.1:"):
        dash.UPDATE_API = dash.RELAY_URL = os.environ["SPOONER_UPDATE_API"]
        dash.BETA_FROM = dash.UPDATE_API + "/"
        dash.UPDATE_WAITS = ()
        dash.update_peek = lambda: None
        dash.memory_report = lambda: "fixture"
    replay_log = os.environ.get("SPOONER_TEST_LOG") == "1"
    dash.game_running = lambda: replay_log
    if replay_log and (root / "clipboard.txt").is_file():
        raw = (root / "clipboard.txt").read_bytes()
        coords = dash.coords_in(raw.decode("utf-16-le", "replace").split("\0")[0]) if 0 < len(raw) <= 400 else None
        if coords:
            dash.fix["last"] = dict(zip(("x", "y", "z", "t"), (*coords, time.time())))
    runpy.run_path(str(Path(__file__).with_name("performance_fixture.py")))["install"](dash, root)
    original_roots = dash.game_roots
    dash.game_roots = lambda: [r for r in original_roots() if Path(r).resolve().is_relative_to(game.resolve())]
    dash.find_roots = lambda: [r for r in [dash.check_root(str(game))] if r["ok"]]
    # Keep both price feeds offline, including the stale-cache failure path.
    dash.uex = lambda name: json.loads((root / "uex" / (name + ".json")).read_text(encoding="utf-8"))["data"]
    dash.running_build = lambda: str(game / "LIVE") if replay_log else None
    if (root / "data" / "keybinds-pending").is_file():
        threading.Thread(target=dash.assign_loop, daemon=True).start()
    if replay_log:
        threading.Thread(target=dash.log_loop, daemon=True).start()
        threading.Thread(target=dash.helper_loop, daemon=True).start()
    if port := os.environ.get("SPOONER_TEST_TELEMETRY_PORT"):
        shutil.copyfile(source.with_name("telemetry_schema.bin"), dash.SCHEMA)
        dash.telemetry_targets = lambda: [f"127.0.0.1:{int(port)}"]
        threading.Thread(target=dash.telemetry_loop, daemon=True).start()
    dash.my_addresses = lambda: ["127.0.0.1"]
    dash.remote_start = lambda: None
    dash.remote_stop = lambda: dash.remote.update(srv=None, code=None)
    if social_port := int(os.environ.get("SPOONER_TEST_SOCIAL_PORT", "0")):
        dash.REMOTE_PORT = social_port
        dash.RemoteHandler.COOKIE = "spooner_device_%d" % social_port
        dash.remote["on"] = dash.remote_load()
        remote = dash.RemoteServer(("127.0.0.1", social_port), dash.RemoteHandler)
        dash.remote["srv"] = remote
        dash.remote_start = lambda: dash.remote.update(srv=remote)
        remote.daemon_threads = True
        threading.Thread(target=remote.serve_forever, daemon=True).start()
    with dash.DashServer(("127.0.0.1", 0), dash.Handler) as server:
        dash.PORT = dash.PAGE_PORT = server.server_port
        server.daemon_threads = True
        threading.Thread(target=server.serve_forever, args=(0.05,), daemon=True).start()
        print(f"READY {server.server_port}", file=ready, flush=True)
        sys.stdin.buffer.read(1)
        server.shutdown()


if __name__ == "__main__":
    start(Path(sys.argv[1]))
