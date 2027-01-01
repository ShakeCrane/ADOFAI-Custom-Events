#!/usr/bin/env python3
"""Boundary debt meter for PEV.Core: migration may decrease these counts, never increase them."""
import json
import re
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
BASELINE = REPO / "tools" / "abi" / "core-boundary-baseline.json"
ROOT = REPO / "src" / "PEV.Core"


def metrics() -> dict:
    files = [p for p in ROOT.rglob("*.cs")
             if not any(part in ("Diagnostics", "bin", "obj") for part in p.parts)]

    def has(p: Path, pattern: str) -> bool:
        return bool(re.search(pattern, p.read_text(encoding="utf-8-sig"), re.MULTILINE))

    return {
        "files": len(files),
        "adofai_files": sum(has(p, r"^using ADOFAI;") for p in files),
        "unity_files": sum(has(p, r"^using UnityEngine") for p in files),
        "harmony_files": sum(has(p, r"^using HarmonyLib;") for p in files),
        "umm_files": sum(has(p, r"^using UnityModManagerNet;") for p in files),
        "harmony_patch_markers": sum(
            len(re.findall(r"\[HarmonyPatch", p.read_text(encoding="utf-8-sig"))) for p in files),
    }


def main() -> int:
    baseline = json.loads(BASELINE.read_text(encoding="utf-8"))
    current = metrics()
    regressions = {key: (baseline[key], value) for key, value in current.items()
                   if key in baseline and value > baseline[key]}
    print("PEV.Core boundary debt: " + ", ".join(f"{k}={v}" for k, v in current.items()))
    if regressions:
        for key, (was, now) in regressions.items():
            print(f"BOUNDARY REGRESSION: {key} {was} -> {now}", file=sys.stderr)
        return 1
    print("Boundary debt did not increase (zero is the eventual target).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
