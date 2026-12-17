#!/usr/bin/env python3
"""
Pack and validate a self-contained PEV 2.0 .event package (ZIP archive).

Usage:
  python tools/pack_event.py <source-dir> <output.event>
  python tools/pack_event.py --check <source-dir>
"""

import argparse
import hashlib
import json
import os
import sys
import zipfile


RESERVED_DECORATION_PARAMS = {
    "maskingtarget", "decorationimage", "eventtype", "floor", "active", "visible", "locked", "__pevuid"
}


def is_valid_package_id(pkg_id: str) -> bool:
    if not pkg_id or pkg_id in (".", "..") or ".." in pkg_id:
        return False
    return not any(c.isspace() or ord(c) < 32 or c in '/\\:*?"<>|' for c in pkg_id)


def norm_rel(path: str) -> str:
    return path.replace("\\", "/").lstrip("/")


def collect_files(src_dir: str) -> dict[str, str]:
    files: dict[str, str] = {}
    for root, dirs, names in os.walk(src_dir):
        dirs[:] = sorted(d for d in dirs if d not in ("obj", "bin", ".vs", "__pycache__"))
        for name in sorted(names):
            if name.endswith((".csproj", ".cs", ".pdb", ".user")):
                continue
            full = os.path.join(root, name)
            rel = norm_rel(os.path.relpath(full, src_dir))
            files[rel] = full
    return files


def validate_package(src_dir: str) -> tuple[dict, dict[str, str], str]:
    if not os.path.isdir(src_dir):
        raise ValueError(f"source directory does not exist: {src_dir}")

    files = collect_files(src_dir)
    if "manifest.json" not in files:
        raise ValueError("manifest.json missing at package root")

    with open(files["manifest.json"], "r", encoding="utf-8-sig") as f:
        manifest = json.load(f)

    if manifest.get("schema") != 2:
        raise ValueError(f"manifest.json schema must be 2 (got {manifest.get('schema')!r})")

    pkg_id = (manifest.get("packageId") or manifest.get("id") or "").strip()
    version = (manifest.get("version") or "").strip()
    if not is_valid_package_id(pkg_id):
        raise ValueError(f"manifest.json invalid packageId/id: {pkg_id!r}")
    if not version:
        raise ValueError("manifest.json missing version")

    runtime = manifest.get("runtime") or {}
    tier = (runtime.get("tier") or "script").strip().lower()
    if tier not in ("script", "native", "hybrid"):
        raise ValueError(f"invalid runtime.tier: {tier!r}")

    if tier in ("script", "hybrid"):
        script = norm_rel(runtime.get("script") or "")
        if not script or script not in files:
            raise ValueError(f"missing declared runtime.script: {script!r}")

    sha_hex = ""
    if tier in ("native", "hybrid"):
        asm = norm_rel(runtime.get("assembly") or "")
        entry_type = (runtime.get("entryType") or "").strip()
        if not asm or asm not in files:
            raise ValueError(f"missing declared runtime.assembly: {asm!r}")
        if not entry_type:
            raise ValueError("missing runtime.entryType")
        dlls = sorted(
            [p for p in files if p.lower().startswith("runtime/") and p.lower().endswith(".dll")],
            key=lambda s: s.lower(),
        )
        if asm not in dlls:
            raise ValueError(f"runtime.assembly must live under runtime/: {asm}")
        h = hashlib.sha256()
        for rel in dlls:
            h.update((rel.lower() + "\0").encode("utf-8"))
            with open(files[rel], "rb") as f:
                h.update(f.read())
        sha_hex = h.hexdigest().upper()

    events = manifest.get("events") if isinstance(manifest.get("events"), list) else [manifest]
    seen_ids: set[str] = set()
    for ev in events:
        eid = (ev.get("id") or "").strip()
        if not eid:
            raise ValueError("event entry missing id")
        if eid in seen_ids:
            raise ValueError(f"duplicate event id: {eid}")
        seen_ids.add(eid)
        kind = (ev.get("kind") or "action").strip().lower()
        if kind not in ("action", "decoration"):
            raise ValueError(f"invalid kind for {eid}: {kind!r}")
        icon = ev.get("icon") or manifest.get("icon")
        if icon:
            icon_rel = norm_rel(icon)
            if icon_rel not in files:
                raise ValueError(f"missing icon asset for {eid}: {icon_rel}")
        ev_script = ev.get("script")
        if ev_script:
            ev_script_rel = norm_rel(ev_script)
            if ev_script_rel not in files:
                raise ValueError(f"missing declared script for {eid}: {ev_script_rel}")
        deco = ev.get("decoration")
        if isinstance(deco, dict) and deco.get("defaultTag", "") != "":
            raise ValueError(f"{eid}: decoration.defaultTag must be empty string")
        seen_params: set[str] = set()
        for param in ev.get("params") or []:
            if not isinstance(param, dict):
                raise ValueError(f"{eid}: param entry must be an object")
            pname = (param.get("name") or "").strip()
            if not pname:
                raise ValueError(f"{eid}: param missing name")
            if pname in seen_params:
                raise ValueError(f"{eid}: duplicate param name: {pname}")
            seen_params.add(pname)
            if kind == "decoration" and pname.lower() in RESERVED_DECORATION_PARAMS:
                raise ValueError(f"{eid}: param name {pname!r} is reserved by decoration carrier")

    return manifest, files, sha_hex


def pack(src_dir: str, out_path: str) -> str:
    manifest, files, sha_hex = validate_package(src_dir)
    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for rel in sorted(files.keys()):
            zi = zipfile.ZipInfo(rel, date_time=(2026, 1, 1, 0, 0, 0))
            zi.compress_type = zipfile.ZIP_DEFLATED
            with open(files[rel], "rb") as f:
                zf.writestr(zi, f.read())
    size = os.path.getsize(out_path)
    tier = (manifest.get("runtime") or {}).get("tier", "script")
    pkg_id = manifest.get("packageId") or manifest.get("id")
    extra = f" sha256={sha_hex}" if sha_hex else ""
    print(f"OK {pkg_id} ({tier}) -> {out_path} ({size} bytes{extra})")
    return sha_hex


def main() -> int:
    parser = argparse.ArgumentParser(description="Validate or pack a PEV 2.0 .event package.")
    parser.add_argument("--check", action="store_true", help="Validate without writing archive")
    parser.add_argument("source", help="Source .event directory")
    parser.add_argument("output", nargs="?", help="Output .event archive path")
    args = parser.parse_args()

    try:
        if args.check:
            manifest, files, sha_hex = validate_package(args.source)
            pkg_id = manifest.get("packageId") or manifest.get("id")
            tier = (manifest.get("runtime") or {}).get("tier", "script")
            extra = f" sha256={sha_hex}" if sha_hex else ""
            print(f"VALID {pkg_id} ({tier}, {len(files)} files{extra})")
            return 0
        if not args.output:
            parser.error("output path is required unless --check is specified")
        pack(args.source, args.output)
        return 0
    except Exception as e:
        print(f"ERROR: {e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
