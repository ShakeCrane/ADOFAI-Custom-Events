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
import stat
import sys
import tempfile
import zipfile
from pathlib import Path


RESERVED_PARAMS = {"eventtype", "floor", "active", "visible", "locked", "selecttarget"}
RESERVED_DECORATION_PARAMS = RESERVED_PARAMS | {"maskingtarget", "decorationimage"}
PARAM_TYPES = {
    "Float", "Int", "Rating", "Bool", "String", "LongString", "Text", "Color",
    "Choice", "Tile", "Vector2", "FloatPair", "File", "Note",
}
NATIVE_DECORATION_TYPES = {"AddDecoration", "AddParticle", "AddText", "AddObject"}
MIB = 1024 * 1024
MAX_ENTRIES = 4096
MAX_PACKAGE_BYTES = 128 * MIB


def _control_char(c: str) -> bool:
    return ord(c) < 32 or 127 <= ord(c) <= 159


def _utf16_len(value: str) -> int:
    return len(value.encode("utf-16-le")) // 2


def is_valid_package_id(pkg_id: str) -> bool:
    if not pkg_id or pkg_id in (".", "..") or ".." in pkg_id:
        return False
    return not any(c.isspace() or _control_char(c) or c in '/\\:*?"<>|' for c in pkg_id)


def norm_rel(path: str) -> str:
    if not isinstance(path, str) or not path.strip():
        raise ValueError(f"invalid package path: {path!r}")
    path = path.replace("\\", "/")
    parts = path.split("/")
    if _utf16_len(path) > 1024 or len(parts) > 64:
        raise ValueError(f"package path too long or too deep: {path!r}")
    for part in parts:
        device = part.partition(".")[0].rstrip(" ").upper()
        if (not part or _utf16_len(part) > 255 or part.endswith((".", " ")) or
                device in ("CON", "AUX", "PRN", "NUL") or
                (len(device) == 4 and device[:3] in ("COM", "LPT") and device[3] in "0123456789¹²³") or
                any(ord(c) < 32 or c in ':*?"<>|' for c in part)):
            raise ValueError(f"unsafe package path: {path!r}")
    return path


def _check_entry(path: str) -> os.stat_result:
    info = os.lstat(path)
    if (stat.S_ISLNK(info.st_mode) or
            getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise ValueError(f"linked package entry: {path}")
    return info


def _read_entry(path: str) -> bytes:
    info = _check_entry(path)
    if not stat.S_ISREG(info.st_mode) or info.st_size > 64 * MIB:
        raise ValueError(f"not a regular file or exceeds 64 MiB: {path}")
    with open(path, "rb") as stream:
        data = stream.read(info.st_size + 1)
    if len(data) != info.st_size:
        raise ValueError(f"package entry length changed: {path}")
    return data


def _ordinal_key(name: str) -> bytes:
    # v2 uses OrdinalIgnoreCase (uppercase UTF-16 code units), not lowercase sort.
    # Avoid full Unicode expansions such as sharp s -> SS.
    return "".join(u if len(u := c.upper()) == 1 else c for c in name).encode("utf-16-be")


def content_sha256_v1(files, read) -> str:
    """PackageFiles.ContentHash: ordinal names and length-framed, uncompressed bytes."""
    digest = hashlib.sha256()
    for name in sorted(files, key=lambda value: value.encode("utf-16-be")):
        for data in (name.encode("utf-8"), read(name)):
            digest.update(len(data).to_bytes(4, "little"))
            digest.update(data)
    return digest.hexdigest().upper()


def collect_files(src_dir: str) -> dict[str, str]:
    if not os.path.isdir(src_dir):
        raise ValueError(f"source directory does not exist: {src_dir}")
    source = Path(src_dir).absolute()
    for directory in (source, *source.parents):
        _check_entry(directory)
    files: dict[str, str] = {}
    seen: set[bytes] = set()
    total = 0

    def fail(error):
        raise error

    for root, dirs, names in os.walk(src_dir, onerror=fail):
        dirs[:] = sorted(d for d in dirs if d not in ("obj", "bin", ".vs", "__pycache__"))
        for directory in dirs:
            _check_entry(os.path.join(root, directory))
        for name in sorted(names):
            if name.endswith((".csproj", ".cs", ".pdb", ".user")):
                continue
            full = os.path.join(root, name)
            rel = norm_rel(os.path.relpath(full, src_dir))
            info = _check_entry(full)
            if not stat.S_ISREG(info.st_mode) or info.st_size > 64 * MIB:
                raise ValueError(f"not a regular file or exceeds 64 MiB: {rel}")
            total += info.st_size
            if len(files) >= MAX_ENTRIES or total > MAX_PACKAGE_BYTES:
                raise ValueError("package exceeds 4096 entries or 128 MiB expanded size")
            key = _ordinal_key(rel)
            if key in seen:
                raise ValueError(f"duplicate archive entry: {rel}")
            seen.add(key)
            files[rel] = full
    return files


def _unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate JSON property: {key}")
        result[key] = value
    return result


def _text(value) -> str:
    if not isinstance(value, str):
        raise ValueError(f"expected string, got {value!r}")
    return value.strip()


def _capabilities(value):
    if not isinstance(value, dict):
        raise ValueError("capabilities must be an object")
    seen = set()
    for key, names in value.items():
        if key not in ("required", "optional") or not isinstance(names, list):
            raise ValueError("expected capabilities.required/optional arrays")
        for name in names:
            if (not _text(name) or name != name.strip() or _utf16_len(name) > 128 or
                _ordinal_key(name) in seen or len(seen) == 128):
                raise ValueError(f"invalid or duplicate capability: {name!r}")
            if _ordinal_key(name) == _ordinal_key("scope.export-only"):
                raise ValueError("capability 'scope.export-only' is runtime-only and cannot be declared in manifests")
            seen.add(_ordinal_key(name))


def _validate(files: dict[str, str], read, size) -> tuple[dict, dict[str, str], str]:
    names = {_ordinal_key(name): name for name in files}

    def resource(value, label, limit):
        relative = norm_rel(value.strip() if isinstance(value, str) else value)
        actual = names.get(_ordinal_key(relative))
        if actual is None or size(actual) > limit * MIB:
            raise ValueError(f"missing {label} or exceeds {limit} MiB: {relative}")
        return actual

    filename = resource("manifest.json", "manifest.json", 2)
    manifest = json.loads(read(filename).decode("utf-8-sig"), object_pairs_hook=_unique_object)
    if not isinstance(manifest, dict):
        raise ValueError("manifest.json must be an object")
    if manifest.get("schema") != 2:
        raise ValueError(f"manifest.json schema must be 2 (got {manifest.get('schema')!r})")

    _capabilities(manifest.get("capabilities", {}))
    pkg_id = _text(manifest.get("packageId", manifest.get("id", "")))
    version = _text(manifest.get("version", ""))
    if not is_valid_package_id(pkg_id):
        raise ValueError(f"manifest.json invalid packageId/id: {pkg_id!r}")
    if not version:
        raise ValueError("manifest.json missing version")

    runtime = manifest.get("runtime", {})
    if not isinstance(runtime, dict):
        raise ValueError("runtime must be an object")
    tier = _text(runtime.get("tier", "script")).lower()
    if tier not in ("script", "native", "hybrid"):
        raise ValueError(f"invalid runtime.tier: {tier!r}")

    if tier in ("script", "hybrid"):
        resource(runtime.get("script"), "runtime.script", 4)

    sha_hex = ""
    if tier in ("native", "hybrid"):
        asm = resource(runtime.get("assembly"), "runtime.assembly", 64)
        entry_type = _text(runtime.get("entryType", ""))
        if not entry_type:
            raise ValueError("missing runtime.entryType")
        dlls = sorted(
            [p for p in files if p.lower().startswith("runtime/") and p.lower().endswith(".dll")],
            key=_ordinal_key,
        )
        if asm not in dlls:
            raise ValueError(f"runtime.assembly must live under runtime/: {asm}")
        if len(dlls) > 64 or len({_ordinal_key(p.rsplit("/", 1)[-1]) for p in dlls}) != len(dlls):
            raise ValueError("too many runtime DLLs or duplicate DLL name")
        h = hashlib.sha256()
        for rel in dlls:
            # Preserve v2's unframed UTF-8 invariant-lower path + NUL + DLL bytes.
            lower = "".join(l if len(l := c.lower()) == 1 else c for c in rel)
            h.update((lower + "\0").encode("utf-8"))
            h.update(read(rel))
        sha_hex = h.hexdigest().upper()

    events = manifest.get("events", [])
    if not isinstance(events, list) or len(events) > 4096:
        raise ValueError("events must be an array of at most 4096 entries")
    seen_ids: set[str] = set()
    markers: set[bytes] = set()
    for ev in events or [manifest]:
        if not isinstance(ev, dict):
            raise ValueError("every entry in events[] must be an object")
        eid = _text(ev.get("id", ""))
        if not eid or eid == "pev.missing" or any(c.isspace() or _control_char(c) or c in '/\\:' for c in eid):
            raise ValueError(f"invalid event id: {eid!r}")
        if eid in seen_ids:
            raise ValueError(f"duplicate event id: {eid}")
        seen_ids.add(eid)
        kind = _text(ev.get("kind", "action")).lower()
        if kind not in ("action", "decoration"):
            raise ValueError(f"invalid kind for {eid}: {kind!r}")
        if kind == "decoration":
            if _ordinal_key(eid) in markers:
                raise ValueError(f"duplicate decoration marker: {eid}")
            markers.add(_ordinal_key(eid))
        slot = ev.get("preferredSlot", 1)
        if type(slot) is not int or not 1 <= slot <= 2147483647:
            raise ValueError(f"{eid}: preferredSlot must be a positive integer")
        if type(ev.get("allowFirstFloor", True)) is not bool:
            raise ValueError(f"{eid}: allowFirstFloor must be a boolean")
        icon = ev.get("icon") or manifest.get("icon")
        if icon:
            resource(icon, f"icon for {eid}", 8)
        ev_script = ev.get("script")
        if ev_script:
            resource(ev_script, f"script for {eid}", 4)
        deco = ev.get("decoration")
        if isinstance(deco, dict) and deco.get("defaultTag") not in (None, ""):
            raise ValueError(f"{eid}: decoration.defaultTag must be empty string")
        if isinstance(deco, dict) and "nativeType" in deco and deco.get("nativeType") not in NATIVE_DECORATION_TYPES:
            raise ValueError(f"{eid}: decoration.nativeType must be AddDecoration, AddParticle, AddText or AddObject")
        seen_params: set[str] = set()
        params = ev.get("params", [])
        if not isinstance(params, list):
            raise ValueError(f"{eid}: params must be an array")
        for param in params:
            if not isinstance(param, dict):
                raise ValueError(f"{eid}: param entry must be an object")
            pname = _text(param.get("name", ""))
            if not pname:
                raise ValueError(f"{eid}: param missing name")
            if pname in seen_params:
                raise ValueError(f"{eid}: duplicate param name: {pname}")
            seen_params.add(pname)
            reserved = RESERVED_DECORATION_PARAMS if kind == "decoration" else RESERVED_PARAMS
            if (pname.lower() in reserved or pname.lower().startswith("__pev") or
                    any(_control_char(c) for c in pname)):
                raise ValueError(f"{eid}: param name {pname!r} is reserved by event carrier")
            ptype = _text(param.get("type", ""))
            if ptype.startswith("Enum:"):
                if not ptype[5:].strip():
                    raise ValueError(f"{eid}: param {pname!r} has an empty Enum type")
            elif ptype not in PARAM_TYPES:
                raise ValueError(f"{eid}: param {pname!r} uses unsupported type {ptype!r}")
            if (not ptype or (pname == "tag" and ptype != "String") or
                    (kind == "action" and pname == "angleOffset" and ptype != "Float")):
                raise ValueError(f"{eid}: missing or incompatible type for {pname!r}")
            for field in ("showIf", "hideIf"):
                if field in param and (not isinstance(param[field], list) or len(param[field]) % 2):
                    raise ValueError(f"{eid}: {field} requires name/value pairs")

    return manifest, files, sha_hex


def validate_package(src_dir: str) -> tuple[dict, dict[str, str], str]:
    files = collect_files(src_dir)
    return _validate(files, lambda rel: _read_entry(files[rel]),
                     lambda rel: os.path.getsize(files[rel]))


def pack(src_dir: str, out_path: str) -> str:
    if Path(src_dir).resolve() in Path(out_path).resolve().parents:
        raise ValueError("output must be outside the package source directory")
    files = collect_files(src_dir)
    # ZIP central directory: 46 fixed bytes and a UTF-8 name per entry, no comments or extras.
    if sum(46 + len(rel.encode("utf-8")) for rel in files) > 2 * MIB:
        raise ValueError("ZIP directory exceeds 2 MiB")
    parent = Path(out_path).absolute().parent
    parent.mkdir(parents=True, exist_ok=True)
    # Validate and fingerprint exactly the bytes that will be delivered, before replacing an old build.
    with tempfile.TemporaryDirectory(dir=parent) as tmp:
        archive = Path(tmp) / "package.event"
        with zipfile.ZipFile(archive, "w") as zf:
            total = 0
            for rel in sorted(files):
                zi = zipfile.ZipInfo(rel, date_time=(2026, 1, 1, 0, 0, 0))
                zi.compress_type = zipfile.ZIP_DEFLATED
                data = _read_entry(files[rel])
                total += len(data)
                if total > MAX_PACKAGE_BYTES:
                    raise ValueError("package exceeds 128 MiB expanded size")
                zf.writestr(zi, data)
                del data
        if archive.stat().st_size > MAX_PACKAGE_BYTES:
            raise ValueError("compressed package exceeds 128 MiB")
        with zipfile.ZipFile(archive) as zf:
            manifest, _, sha_hex = _validate(files, zf.read, lambda rel: zf.getinfo(rel).file_size)
            content = content_sha256_v1(files, zf.read)
        os.replace(archive, out_path)
    size = os.path.getsize(out_path)
    tier = (manifest.get("runtime") or {}).get("tier", "script")
    pkg_id = manifest.get("packageId") or manifest.get("id")
    extra = f" sha256={sha_hex}" if sha_hex else ""
    print(f"OK {pkg_id} ({tier}) -> {out_path} ({size} bytes{extra} contentSha256V1={content})")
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
            content = content_sha256_v1(files, lambda rel: _read_entry(files[rel]))
            print(f"VALID {pkg_id} ({tier}, {len(files)} files{extra} contentSha256V1={content})")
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
