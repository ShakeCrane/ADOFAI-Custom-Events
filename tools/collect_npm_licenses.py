#!/usr/bin/env python3
"""Copy license/notice files from installed Studio JS dependencies into a ZIP staging dir."""
from pathlib import Path
import os
import re
import shutil
import sys

LICENSE_NAME = re.compile(r"^(licen[cs]e|copying|notice|authors)([._-].*)?$", re.IGNORECASE)

def main() -> int:
    studio = Path(sys.argv[1]).resolve()
    target = Path(sys.argv[2]).resolve()
    node_modules = studio / "node_modules"
    count = 0
    for root, dirs, files in os.walk(node_modules):
        dirs[:] = [d for d in dirs if d not in {".bin", ".cache"}]
        root_path = Path(root)
        if "package.json" not in files:
            continue
        rel = root_path.relative_to(node_modules)
        for name in files:
            if not LICENSE_NAME.match(name):
                continue
            dst_dir = target / rel
            dst_dir.mkdir(parents=True, exist_ok=True)
            shutil.copy2(root_path / name, dst_dir / name)
            count += 1
    print(f"copied {count} npm license/notice files to {target}")
    return 0

if __name__ == "__main__":
    raise SystemExit(main())
