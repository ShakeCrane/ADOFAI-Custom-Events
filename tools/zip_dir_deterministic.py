#!/usr/bin/env python3
"""Build a deterministic ZIP from one staged directory (fixed date, sorted paths)."""
from pathlib import Path
import sys
import zipfile

EXPECTED_DT = (2026, 1, 1, 0, 0, 0)


def main() -> int:
    out = Path(sys.argv[1]).resolve()
    root = Path(sys.argv[2]).resolve()
    prefix = sys.argv[3].strip("/")
    if out.exists():
        out.unlink()
    files = sorted((p for p in root.rglob("*") if p.is_file()),
                   key=lambda p: p.relative_to(root).as_posix())
    with zipfile.ZipFile(out, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for p in files:
            rel = p.relative_to(root).as_posix()
            zi = zipfile.ZipInfo(f"{prefix}/{rel}", EXPECTED_DT)
            zi.compress_type = zipfile.ZIP_DEFLATED
            zi.external_attr = 0o100644 << 16
            zf.writestr(zi, p.read_bytes())
    print(f"deterministic ZIP: {out} ({out.stat().st_size} bytes, {len(files)} files)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
