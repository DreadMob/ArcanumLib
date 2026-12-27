"""Boot an isolated loopback server with the actual zip and an independently built mod."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from zipfile import ZipFile

root = Path(__file__).resolve().parents[1]
game = Path(os.environ["VINTAGE_STORY"]).resolve()
example = root / "tests/Consumer/bin/Release/net10.0"
fixture = root / "tests/ArcanumLib.AtlasTests/fixtures/world.vcdbs"
info = json.loads((root / "resources/modinfo.json").read_text())
package = root / f"artifacts/ArcanumLib-{info['version']}.zip"

with tempfile.TemporaryDirectory(prefix="arcanum-") as work:
    data = Path(work)
    mods = data / "Mods"
    mods.mkdir()
    shutil.copy(package, mods)
    with ZipFile(mods / "example.zip", "w") as archive:
        for name in ("Consumer.dll", "modinfo.json"):
            archive.write(example / name, name)
    save = data / "Saves/example.vcdbs"
    save.parent.mkdir()
    shutil.copy(fixture, save)
    config = {"Upnp": False, "AdvertiseServer": False, "WorldConfig": {
        "Seed": "424242", "WorldName": "Example", "SaveFileLocation": str(save),
        "WorldType": "superflat", "PlayStyle": "creativebuilding"}}
    cmd = ["dotnet", "VintagestoryServer.dll", "--dataPath", str(data),
           "--ip", "127.0.0.1", "--withconfig", json.dumps(config)]
    if port := os.getenv("ARCANUM_SMOKE_PORT"):
        if not (port.isdecimal() and 1 <= int(port) <= 65535):
            raise ValueError("ARCANUM_SMOKE_PORT must be an integer between 1 and 65535")
        cmd.extend(["--port", port])
    log = data / "console.log"
    with log.open("wb") as out, subprocess.Popen(cmd, cwd=game, stdin=subprocess.PIPE,
                                                stdout=out, stderr=subprocess.STDOUT) as server:
        try:
            deadline = time.monotonic() + 180
            while time.monotonic() < deadline and server.poll() is None:
                text = log.read_text(errors="replace")
                if "Server started" in text or "Server now running" in text:
                    break
                time.sleep(1)
            else:
                raise RuntimeError("Server did not start")
            server.communicate(b"/stop\n", timeout=90)
            text = log.read_text(errors="replace")
            marker = "[ArcanumExample] Ready with limit 12"
            if server.returncode or text.count(marker) != 1 or "[Server Error]" in text:
                raise RuntimeError("Server or example failed")
            print(marker, "— server exited cleanly")
        except BaseException:
            if server.poll() is None:
                server.kill()
                server.wait()
            print(log.read_text(errors="replace"))
            raise
