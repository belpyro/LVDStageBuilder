#!/usr/bin/env python3
"""Build an independent KSP editor plugin against the installed KSP assemblies."""
import argparse
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
ASSEMBLIES = (
    "Assembly-CSharp", "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.IMGUIModule",
    "UnityEngine.InputLegacyModule", "UnityEngine.TextRenderingModule", "UnityEngine.UI",
    "UnityEngine.AnimationModule",
)

def build(ksp_root, craft=None, managed_override=None, unit_test=False, test_output=None):
    managed = managed_override
    if managed is None and ksp_root is not None:
        managed = next((p for p in (ksp_root / "KSP_x64_Data/Managed", ksp_root / "KSP_Data/Managed",
            ksp_root / "KSP.app/Contents/Resources/Data/Managed") if (p / "Assembly-CSharp.dll").exists()), None)
    if managed is None:
        raise SystemExit("KSP managed assemblies were not found.")
    compiler = shutil.which("mcs")
    if not compiler:
        raise SystemExit("Mono mcs is required.")
    output = ROOT / "dist/GameData/LVDStageBuilder"
    shutil.copytree(ROOT / "GameData/LVDStageBuilder", output, dirs_exist_ok=True)
    plugins = output / "Plugins"
    plugins.mkdir(parents=True, exist_ok=True)
    subprocess.run([compiler, "-sdk:4.8", "-langversion:7.2", "-warnaserror", "-optimize+",
        "-target:library", "-out:" + str(plugins / "LVDStageBuilder.dll"),
        *("-r:" + str(managed / (name + ".dll")) for name in ASSEMBLIES),
        *map(str, sorted((ROOT / "src").glob("*.cs")))], check=True)
    validate_localization()
    if craft or unit_test:
        runtime = ROOT / "dist/check-runtime"
        runtime.mkdir(parents=True, exist_ok=True)
        for name in ASSEMBLIES:
            link = runtime / (name + ".dll")
            if link.is_symlink() or link.exists():
                link.unlink()
            link.symlink_to(managed / (name + ".dll"))
        plugin_link = runtime / "LVDStageBuilder.dll"
        if plugin_link.is_symlink() or plugin_link.exists():
            plugin_link.unlink()
        plugin_link.symlink_to(plugins / "LVDStageBuilder.dll")
        executable = runtime / "Checks.exe"
        subprocess.run([compiler, "-sdk:4.8", "-langversion:7.2", "-warnaserror", "-debug",
            "-r:System.Web.Extensions", "-r:" + str(plugin_link),
            *("-r:" + str(managed / (name + ".dll")) for name in ASSEMBLIES),
            "-out:" + str(executable), str(ROOT / "tests/Checks.cs")], check=True)
        arguments = [str(craft), str(ksp_root / "GameData/ModuleManager.ConfigCache"),
            str(test_output or ROOT / "dist/test-results"), str(plugins / "LVDStageBuilder.dll")] if craft else [
                "--unit-only", str(plugins / "LVDStageBuilder.dll")]
        subprocess.run(["mono", "--debug", str(executable), *arguments], check=True,
            env=dict(os.environ, MONO_PATH=str(runtime)))
    print(output)
    subprocess.run([sys.executable, ROOT / "scripts/package.py"], check=True)

def validate_localization():
    languages = []
    for path in sorted((ROOT / "GameData/LVDStageBuilder/Localization").glob("*.cfg")):
        languages.append(set(re.findall(r"#LVDStageBuilder_(\w+)\s*=", path.read_text(encoding="utf-8"))))
    if not languages or any(keys != languages[0] for keys in languages):
        raise SystemExit("Localization key sets must match.")
    required = set()
    for path in (ROOT / "src").glob("*.cs"):
        source = path.read_text(encoding="utf-8")
        if re.search(r"[\u0400-\u04ff]", source):
            raise SystemExit("Localized source text must be moved to localization resources: " + path.name)
        required.update(re.findall(r'Text.Get\("([A-Za-z]+)"', source))
    required -= {"Rule", "Warning"}
    required.update("Rule" + key for key in ("Automatic", "Propellant", "Retained"))
    if required - languages[0]:
        raise SystemExit("Missing localization keys: " + str(sorted(required - languages[0])))
    print("Localization verified:", len(languages[0]), "matching English/Russian keys")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path)
    parser.add_argument("--managed", type=Path, help="Optional local KSP managed assemblies.")
    parser.add_argument("--unit-test", action="store_true")
    parser.add_argument("--craft", type=Path, help="Run checks against this craft and the installed ModuleManager cache.")
    parser.add_argument("--test-output", type=Path, help="Optional separate test artifact directory.")
    options = parser.parse_args()
    if not options.ksp_root and not options.managed:
        parser.error("--ksp-root or --managed is required")
    if options.craft and not options.ksp_root:
        parser.error("--craft also requires --ksp-root and its installed definitions")
    build(options.ksp_root.resolve() if options.ksp_root else None,
        options.craft.resolve() if options.craft else None,
        options.managed.resolve() if options.managed else None, options.unit_test,
        options.test_output.resolve() if options.test_output else None)
