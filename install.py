#!/usr/bin/env python3
"""Install only this mod, with a backup and byte-for-byte verification."""
import argparse
import datetime
import hashlib
import json
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parent

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def install(ksp_root):
    source = ROOT / "dist/GameData/LVDStageBuilder"
    if not (source / "Plugins/LVDStageBuilder.dll").exists():
        raise SystemExit("Build the plugin before installing it.")
    target = ksp_root / "GameData/LVDStageBuilder"
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    if target.exists():
        backup = ROOT / "install-backups" / stamp
        shutil.copytree(target, backup)
        print("Previous installation backup:", backup)
    shutil.copytree(source, target, dirs_exist_ok=True)
    manifest = {}
    for file in source.rglob("*"):
        if file.is_file():
            relative = file.relative_to(source)
            expected = digest(file)
            if expected != digest(target / relative):
                raise SystemExit("Installed file verification failed: " + str(relative))
            manifest[str(relative)] = expected
    (ROOT / "dist/install-manifest.json").write_text(
        json.dumps({"installedAtUtc": stamp, "target": str(target), "files": manifest}, indent=2),
        encoding="utf-8")
    print("Installed and verified:", target)
    print("Restart KSP to load the plugin and apply the ModuleManager patch.")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    install(parser.parse_args().ksp_root.resolve())
