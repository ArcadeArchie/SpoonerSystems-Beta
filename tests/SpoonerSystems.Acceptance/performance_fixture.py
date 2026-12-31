"""Supply invented inputs to the shipped memory and FPS functions before HTTP starts."""

import json
import os
import subprocess
import time
from types import SimpleNamespace
from unittest.mock import patch
import winreg


def install(dash, root):
    dash.pc_use = lambda: {"cpu": 25.0, "gpu": 50.0, "ram": [4096, 16384]}
    memory = root / "data" / "memory.json"
    if memory.is_file():
        sample = json.loads(memory.read_text())
        dash.mem_counts = lambda: {k[0].lower() + k[1:]: sample[k] for k in
                                   ("PhysMb", "PhysFreeMb", "LimitMb", "FreeMb")}
        dash.process_memory = lambda: [(p["Id"], p["Parent"], p["Name"], p["Mb"], p["Path"])
                                       for p in sample["Processes"]]
        with patch.object(dash, "game_running", return_value=sample["Running"]), \
                patch.object(os, "getpid", return_value=1), \
                patch.object(winreg, "OpenKey"), \
                patch.object(winreg, "QueryValueEx", return_value=(sample["PagingFiles"], 7)), \
                patch.object(os.path, "exists", return_value=False):
            snapshot = dash.mem_state()
        dash.mem_state = lambda: snapshot
    else:
        dash.mem_state = lambda: {}

    frames = root / "data" / "frames.json"
    if frames.is_file():
        replay(dash, json.loads(frames.read_text()))


def replay(dash, rows):
    # Advance through the startup grace period. End inside the CSV iterator so
    # the normal process-exit cleanup doesn't erase the last publication.
    class EndReplay(Exception):
        pass

    start = time.time()
    now = start - 21

    def sleep(seconds):
        nonlocal now
        now += seconds
        if now > start:
            raise RuntimeError("FPS replay failed to start")

    def output():
        nonlocal now
        for row in rows:
            now = start + row["Offset"]
            yield row["Line"]
        raise EndReplay

    with patch.object(dash, "time", SimpleNamespace(time=lambda: now, sleep=sleep)), \
            patch.object(dash, "PRESENTMON", __file__), \
            patch.object(dash, "game_running", return_value=True), \
            patch.object(dash, "log"), \
            patch.object(subprocess, "Popen", return_value=SimpleNamespace(stdout=output())):
        try:
            dash.fps_loop()
        except EndReplay:
            pass
