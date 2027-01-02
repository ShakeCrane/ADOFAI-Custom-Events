#!/usr/bin/env python3
"""Copy the pev-event-creator skill folder into an agent skills directory."""
import argparse
import shutil
from pathlib import Path


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", required=True, help="skills directory, e.g. ~/.claude/skills")
    parser.add_argument("--force", action="store_true", help="replace an existing installed copy")
    args = parser.parse_args()
    source = Path(__file__).resolve().parent.parent
    target_root = Path(args.target).expanduser()
    target_root.mkdir(parents=True, exist_ok=True)
    target = target_root / "pev-event-creator"
    if target.exists():
        if not args.force:
            print(f"exists: {target} (pass --force to replace)")
            return 1
        if target.resolve() == source.resolve():
            print(f"refusing to replace the running skill source: {source}")
            return 1
        shutil.rmtree(target)
    shutil.copytree(source, target, ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    root_license = source.parent.parent / "LICENSE"
    if root_license.is_file():
        shutil.copyfile(root_license, target / "LICENSE")
    print(f"installed: {target}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
