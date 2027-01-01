#!/usr/bin/env python3
"""Build a deterministic ZIP from one staged directory (fixed date, sorted paths)."""
from pathlib import Path
import os
import sys
import zipfile

EXPECTED_DT = (2026, 1, 1, 0, 0, 0)


def main() -> int:
    out = Path(sys.argv[1]).resolve()
    root = Path(sys.argv[2]).resolve()
    prefix = sys.argv[3].strip("/")
    files = sorted((p for p in root.rglob("*") if p.is_file()),
                   key=lambda p: p.relative_to(root).as_posix())
    if not files:
        raise SystemExit(f"refusing to create an empty ZIP: {root} has no files")
    # Write beside the destination and atomically replace it only after a complete ZIP.
    # A failed build leaves the previous archive intact instead of a truncated/old file.
    tmp = out.with_name(out.name + f".{os.getpid()}.tmp")
    try:
        with zipfile.ZipFile(tmp, "w", compression=zipfile.ZIP_DEFLATED) as zf:
            for p in files:
                rel = p.relative_to(root).as_posix()
                zi = zipfile.ZipInfo(f"{prefix}/{rel}", EXPECTED_DT)
                zi.compress_type = zipfile.ZIP_DEFLATED
                zi.external_attr = 0o100644 << 16
                zf.writestr(zi, p.read_bytes())
        os.replace(tmp, out)
    finally:
        if tmp.exists():
            tmp.unlink()
    print(f"deterministic ZIP: {out} ({out.stat().st_size} bytes, {len(files)} files)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
