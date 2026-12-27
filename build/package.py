"""Build the installable mod from an explicit manifest, independent of bin/ leftovers."""
import hashlib
import json
from pathlib import Path
import re
import sys
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
RESOURCES = ROOT / "resources"
ASSETS = ("lang/en.json", "lang/ru.json", "patches/playeranimations-player.json")


def unique(items):
    result = dict(items)
    if len(items) != len(result):
        raise ValueError("Duplicate JSON key")
    return result


def package(dll, version, output):
    files = {name: ROOT / name for name in ("modicon.png", "LICENSE", "LICENSE.NLayer")}
    files.update({"ArcanumLib.dll": dll, "modinfo.json": RESOURCES / "modinfo.json"})
    for asset in ASSETS:
        key = "assets/arcanumlib/" + asset
        files[key] = RESOURCES / key
    data = {name: json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
            for name, path in files.items() if name.endswith(".json")}
    info = data["modinfo.json"]
    expected = dict(type="code", modid="arcanumlib", version=version, side="universal",
                    requiredOnClient=True, requiredOnServer=True, dependencies={"game": "1.22.1"})
    if any(info.get(k) != v for k, v in expected.items()):
        raise ValueError("modinfo.json does not match the project or game contract")

    def placeholders(lang):
        return {k: sorted(re.findall(r"\{\d+[^}]*\}", v))
                for k, v in data[f"assets/arcanumlib/lang/{lang}.json"].items()}

    if placeholders("en") != placeholders("ru"):
        raise ValueError("Language keys or format placeholders differ")

    output.mkdir(parents=True, exist_ok=True)
    target = output / f"ArcanumLib-{version}.zip"
    temp = target.with_suffix(".tmp")
    with ZipFile(temp, "w") as archive:
        for name, path in sorted(files.items()):
            entry = ZipInfo(name)  # fixed DOS epoch
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, path.read_bytes(), ZIP_DEFLATED, compresslevel=9)
    with ZipFile(temp) as archive:
        if archive.testzip() or archive.namelist() != sorted(files):
            raise ValueError("Package verification failed")
    temp.replace(target)
    checksum = hashlib.sha256(target.read_bytes()).hexdigest()
    target.with_suffix(".zip.sha256").write_text(f"{checksum}  {target.name}\n", encoding="ascii")
    print(f"{target}  SHA256 {checksum}")


if __name__ == "__main__":
    package(Path(sys.argv[1]), sys.argv[2], Path(sys.argv[3]))
