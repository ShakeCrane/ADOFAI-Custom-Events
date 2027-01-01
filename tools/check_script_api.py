#!/usr/bin/env python3
"""Check that the published JS pev.* baseline is still present (additions are allowed)."""
import json
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
BASELINE = REPO / "tools" / "abi" / "PEV.Script-3.0.0.json"
NODE = (
    "import { SCRIPT_SIGNATURES, SCRIPT_CALLBACKS } from './shared/spec.ts';"
    " console.log(JSON.stringify({signatures:SCRIPT_SIGNATURES,callbacks:SCRIPT_CALLBACKS.map(x => ({name:x.name,signature:x.signature}) )}));"
)


def main() -> int:
    base = json.loads(BASELINE.read_text(encoding="utf-8-sig"))
    result = subprocess.run(
        ["node", "--import", "tsx", "-e", NODE],
        cwd=REPO / "studio", capture_output=True, text=True, encoding="utf-8",
    )
    if result.returncode != 0:
        print("JS API check failed to run: " + result.stderr, file=sys.stderr)
        return 1
    lines = [line for line in result.stdout.splitlines() if line.strip().startswith("{")]
    if not lines:
        print("JS API check produced no JSON", file=sys.stderr)
        return 1
    current = json.loads(lines[-1])
    signatures = set(current["signatures"])
    callbacks = {item["name"]: item["signature"] for item in current["callbacks"]}
    problems = []
    for signature in base["signatures"]:
        if signature not in signatures:
            problems.append("missing/changed JS signature: " + signature)
    for callback in base["callbacks"]:
        got = callbacks.get(callback["name"])
        if got is None:
            problems.append("missing JS callback: " + callback["name"])
        elif got != callback["signature"]:
            problems.append("changed JS callback signature: " + callback["name"])
    if problems:
        print("JS pev.* ABI mismatch:\n" + "\n".join(problems), file=sys.stderr)
        return 1
    print(f"JS pev.* ABI OK ({len(base['signatures'])} signatures, {len(base['callbacks'])} callbacks)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
