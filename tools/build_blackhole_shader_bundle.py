#!/usr/bin/env python3
"""Build the Black Hole shader and compute bundle in an isolated Unity project.

Usage:
    python tools/build_blackhole_shader_bundle.py \
        --unity <Unity 6000.3.25f1 Editor.exe> \
        --project <new scratch project directory> \
        --output src/Events/BlackHole.event/assets
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess

ROOT = Path(__file__).resolve().parents[1]
SHADER = ROOT / "src/UnityShaders/BlackHole/BlackHole.shader"
COMPUTE = ROOT / "src/UnityShaders/BlackHole/BlackHole.compute"
BUNDLE = "blackhole.bundle"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity", required=True, type=Path, help="Unity 6000.3.25f1 Editor executable")
    parser.add_argument("--project", required=True, type=Path, help="new scratch project directory")
    parser.add_argument("--output", required=True, type=Path, help="bundle output directory")
    args = parser.parse_args()

    unity = args.unity.resolve()
    project = args.project.resolve()
    output = args.output.resolve()
    if project.exists():
        if project.is_dir() and not any(project.iterdir()):
            project.rmdir()
        else:
            raise SystemExit(f"Scratch project already exists and is not empty: {project}")
    for source in (SHADER, COMPUTE):
        if not source.is_file():
            raise SystemExit(f"Missing shader source: {source}")
    if not unity.is_file():
        raise SystemExit(f"Unity Editor not found: {unity}")

    project.parent.mkdir(parents=True, exist_ok=True)
    shutil.copytree(ROOT / "tools/unity-blackhole-bundle", project)
    (project / "Assets").mkdir(parents=True, exist_ok=True)
    shutil.copy2(SHADER, project / "Assets/BlackHole.shader")
    shutil.copy2(COMPUTE, project / "Assets/BlackHole.compute")

    output.mkdir(parents=True, exist_ok=True)
    env = os.environ.copy()
    env["PEV_BLACKHOLE_BUNDLE_OUTPUT"] = str(output)
    log = project / "build.log"

    try:
        result = subprocess.run(
            [str(unity), "-batchmode", "-quit", "-noUpm", "-projectPath", str(project),
             "-executeMethod", "BuildBlackHoleBundle.Build", "-logFile", str(log)],
            env=env,
            check=False
        )
        print(f"Unity exit code: {result.returncode}; log: {log}")
        if result.returncode:
            raise SystemExit(result.returncode)

        bundle = output / BUNDLE
        if not bundle.is_file() or not bundle.stat().st_size:
            raise SystemExit("Unity returned success without a blackhole bundle")

        # Unity emits manifest sidecars; the event package only needs the bundle itself.
        for item in output.iterdir():
            if item != bundle:
                if item.is_dir():
                    shutil.rmtree(item)
                else:
                    item.unlink()
        print(f"Shader bundle built: {bundle} ({bundle.stat().st_size} bytes)")
        shutil.rmtree(project)
        print(f"Temporary Unity project cleaned: {project}")
    except BaseException:
        print(f"Build workspace retained for diagnostics: {project}")
        raise


if __name__ == "__main__":
    main()
