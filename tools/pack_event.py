#!/usr/bin/env python3
"""
Pack and validate a self-contained PEV 2.0 .event package (ZIP archive).

Usage:
  python tools/pack_event.py <source-dir> <output.event>
  python tools/pack_event.py --check <source-dir>
  python tools/pack_event.py --host-enums <local-catalog.json> --check <source-dir>

Enum:<Name> validation needs an explicitly configured local host enum catalog
(--host-enums or PEV_HOST_ENUMS_PATH). The catalog is derived from the local game
installation, must stay outside the repository, and is never bundled or auto-discovered.
"""

import argparse
import hashlib
import json
import math
import os
import re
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
FLOAT_MAX = 3.4028234663852886e38
INTEGRAL_BOUND_TYPES = {"Int", "Rating", "Tile"}
SINGLE_BOUND_TYPES = {"Float", "FloatPair"}
NATIVE_PASSTHROUGH = {
    "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
    "tile", "color", "opacity", "depth", "parallax", "parallaxOffset", "tag", "hitbox",
    "hitboxEventTag", "failHitboxType", "failHitboxScale", "failHitboxOffset", "failHitboxRotation",
}
NATIVE_FIELDS_BY_FAMILY = {
    "AddDecoration": NATIVE_PASSTHROUGH,
    "AddText": {
        "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
        "color", "opacity", "depth", "parallax", "parallaxOffset", "tag",
    },
    "AddParticle": {
        "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
        "color", "depth", "parallax", "parallaxOffset", "tag",
    },
    "AddObject": {
        "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
        "depth", "parallax", "parallaxOffset", "tag",
    },
}
_HOST_ENUMS = None
_HOST_ENUMS_SOURCE = None
_HOST_ENUMS_OVERRIDE = None
KNOWN_SIMPLE_ENUMS = {"DecPlacementType", "LevelEventType", "TileRelativeTo", "DayOfWeek"}
NATIVE_CONDITION_TYPES = {
    "rotation": "Float", "opacity": "Float", "depth": "Int", "failHitboxRotation": "Float",
}


def set_host_enums_path(path):
    """Select an explicit local host enum catalog, or None to use PEV_HOST_ENUMS_PATH.

    Returns the previous programmatic override so callers can restore it. The catalog
    stays local: no docs/ or sibling-file search is performed, and the file is only read
    on demand when an Enum: parameter is validated.
    """
    global _HOST_ENUMS, _HOST_ENUMS_SOURCE, _HOST_ENUMS_OVERRIDE
    previous = _HOST_ENUMS_OVERRIDE
    _HOST_ENUMS_OVERRIDE = str(path) if path not in (None, "") else None
    _HOST_ENUMS = None
    _HOST_ENUMS_SOURCE = None
    return previous


def get_host_enums_path():
    """Return the programmatic local catalog override (None means use PEV_HOST_ENUMS_PATH)."""
    return _HOST_ENUMS_OVERRIDE


def _configured_host_enums_path():
    if _HOST_ENUMS_OVERRIDE is not None:
        return _HOST_ENUMS_OVERRIDE
    configured = os.environ.get("PEV_HOST_ENUMS_PATH", "").strip()
    return configured or None


def _host_enums():
    """Load an explicitly configured local host enum catalog (never auto-discovered)."""
    global _HOST_ENUMS, _HOST_ENUMS_SOURCE
    configured = _configured_host_enums_path()
    if configured is None:
        raise ValueError(
            "Enum validation requires an explicit local host enum catalog: set "
            "PEV_HOST_ENUMS_PATH or pass --host-enums <path> (generate it locally with "
            "tools/HostEnumCatalog; nothing is auto-discovered)")
    source_key = str(Path(configured).resolve())
    if _HOST_ENUMS is not None and _HOST_ENUMS_SOURCE == source_key:
        return _HOST_ENUMS
    try:
        data = json.loads(Path(configured).read_text(encoding="utf-8"))
    except OSError as error:
        raise ValueError(f"local host enum catalog is not readable: {configured} ({error})") from error
    except (ValueError, UnicodeError) as error:
        raise ValueError(f"invalid host enum catalog: {configured} ({error})") from error
    source = data.get("source") if isinstance(data, dict) and isinstance(data.get("source"), dict) else {}
    if (not isinstance(data, dict) or data.get("format") != "pev-host-enums-v1" or
            not isinstance(data.get("enums"), dict) or
            source.get("enumCount") != len(data["enums"]) or
            type(source.get("assembliesScanned")) is not int):
        raise ValueError(f"invalid host enum catalog: {configured}")
    _HOST_ENUMS = data["enums"]
    _HOST_ENUMS_SOURCE = source_key
    return _HOST_ENUMS


def _resolve_host_enum(declared: str):
    """Mirror EventManifest.ResolveEnumType and Studio's catalog resolver."""
    raw = declared.strip()
    if not raw:
        return None
    comma = raw.find(",")
    type_name = (raw[:comma] if comma >= 0 else raw).strip()
    assembly = raw[comma + 1:].split(",")[0].strip() if comma >= 0 else ""
    if not type_name:
        return None
    entries = _host_enums()

    def assembly_of(key):
        return key.split(":", 1)[0]

    def full_of(key):
        return key.split(":", 1)[1]

    if type_name in ("Ease", "ParticleArcMode"):
        alias_assembly = "DOTween" if type_name == "Ease" else "UnityEngine.ParticleSystemModule"
        alias_full = "DG.Tweening.Ease" if type_name == "Ease" else "UnityEngine.ParticleSystemShapeMultiModeValue"
        if not assembly or assembly.lower() == alias_assembly.lower():
            info = entries.get(alias_assembly + ":" + alias_full)
            if info is not None:
                return info
        if assembly:
            wanted = (assembly + ":" + alias_full).lower()
            return next((info for key, info in entries.items() if key.lower() == wanted), None)
        return next((info for key, info in entries.items() if full_of(key) == alias_full), None)

    candidates = [(k, v) for k, v in entries.items()
                  if not assembly or assembly_of(k).lower() == assembly.lower()]
    direct = [info for key, info in candidates if full_of(key) == type_name]
    if len(direct) == 1:
        return direct[0]
    if len(direct) > 1:
        return None
    if "." not in type_name and (assembly or type_name in KNOWN_SIMPLE_ENUMS):
        simple = [info for _, info in candidates if info.get("name") == type_name]
        if len(simple) == 1:
            return simple[0]
    return None


def _is_number(value) -> bool:
    return type(value) in (int, float)


def _finite_single(value) -> bool:
    return _is_number(value) and math.isfinite(value) and abs(value) <= FLOAT_MAX


def _int32(value) -> bool:
    return type(value) is int and -2147483648 <= value <= 2147483647


def _rating_default(value) -> bool:
    if not _finite_single(value):
        return False
    # Convert.ToInt32(double) uses banker's rounding and rejects overflow.
    try:
        return -2147483648 <= round(value) <= 2147483647
    except (OverflowError, ValueError):
        return False


def _condition_text(value):
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, str):
        return value
    if type(value) is int:
        return str(value)
    if type(value) is float and math.isfinite(value):
        return str(int(value)) if value.is_integer() else str(value)
    return None


def _choice_options(param):
    raw = param.get("options")
    if not isinstance(raw, list):
        raise ValueError("Choice requires options array")
    values = []
    for item in raw:
        if isinstance(item, str):
            values.append(item)
        elif isinstance(item, dict):
            value = item.get("value")
            if value is not None and not isinstance(value, str):
                raise ValueError("Choice option value must be a string")
            if not isinstance(value, str):
                continue
            value = value.strip()
            if value:
                values.append(value)
    if not 1 <= len(values) <= 64 or len(set(values)) != len(values):
        raise ValueError("Choice requires 1 to 64 unique options")
    for key in values:
        if key == "value__" or not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]{0,63}", key):
            raise ValueError(f"invalid Choice option key: {key!r}")
    default = param.get("default")
    if not isinstance(default, str) or default not in values:
        raise ValueError("Choice default must exactly match one of its options")
    return values


def _validate_enum_param(param, declared: str, default_present: bool):
    info = _resolve_host_enum(declared)
    if info is None:
        raise ValueError(f"enum type {declared!r} could not be resolved in host enum catalog")
    value = param.get("default")
    members = info.get("members", {})
    if value is None:
        if any(_member_int(text) == 0 for text in members.values()):
            return
        raise ValueError(f"Enum:{declared} requires an explicitly defined default")
    if isinstance(value, str):
        if value not in members:
            raise ValueError(f"Enum:{declared} default {value!r} is not an exact defined member")
        return
    if type(value) is int:
        if not any(_member_int(text) == value for text in members.values()):
            raise ValueError(f"Enum:{declared} default {value} is not a defined enum value")
        return
    raise ValueError(f"Enum:{declared} default must be an exact member name or integer")


def _member_int(text):
    try:
        return int(text, 10)
    except (TypeError, ValueError):
        return None


def _validate_param(param: dict, kind: str, eid: str):
    pname = _text(param.get("name", ""))
    ptype = _text(param.get("type", ""))
    effective = "LongString" if ptype == "Text" else ptype
    label = f"{eid}: param {pname!r}"
    for key in ("unit", "group", "fileKind", "fileType"):
        if key in param and param[key] is not None and not isinstance(param[key], str):
            raise ValueError(f"{label} {key} must be a string")
    if "options" in param and param["options"] is not None:
        raw_options = param["options"]
        if not isinstance(raw_options, list):
            raise ValueError(f"{label} options must be an array")
        for item in raw_options:
            if isinstance(item, str):
                continue
            if not isinstance(item, dict):
                raise ValueError(f"{label} options entries must be strings or objects")
            value = item.get("value")
            if value is not None and not isinstance(value, str):
                raise ValueError(f"{label} option value must be a string")
    if "order" in param and param["order"] is not None and not _int32(param["order"]):
        raise ValueError(f"{label} order must be a 32-bit integer")
    if "hidden" in param and param["hidden"] is not None and type(param["hidden"]) is not bool:
        raise ValueError(f"{label} hidden must be boolean")
    if effective == "Choice":
        _choice_options(param)
    elif effective.startswith("Enum:"):
        enum_name = effective[5:]
        if not enum_name.strip():
            raise ValueError(f"{label} has an empty Enum type")
        _validate_enum_param(param, enum_name, "default" in param)
    # Bounds follow Core's per-type host contract and are rejected for other types.
    for bound in ("min", "max"):
        value = param.get(bound)
        if value is None:
            continue
        if effective not in INTEGRAL_BOUND_TYPES and effective not in SINGLE_BOUND_TYPES:
            raise ValueError(f"{label} {bound} is not supported for type {effective}")
        if effective in INTEGRAL_BOUND_TYPES:
            if not _int32(value):
                raise ValueError(f"{label} {bound} must be an exact Int32 value")
        elif not _finite_single(value):
            raise ValueError(f"{label} {bound} must be a finite Single-range number")
    lo, hi = param.get("min"), param.get("max")
    if lo is not None and hi is not None and _is_number(lo) and _is_number(hi) and lo > hi:
        raise ValueError(f"{label} min cannot exceed max")

    value = param.get("default")
    if effective in ("Choice",) or effective.startswith("Enum:"):
        return
    if value is None:
        if effective == "FloatPair":
            raise ValueError(f"{label} FloatPair default must be two finite numbers")
        return
    if effective == "Float":
        ok = _finite_single(value)
    elif effective == "Rating":
        ok = _rating_default(value)
    elif effective == "Int":
        ok = _int32(value)
    elif effective == "Bool":
        ok = type(value) is bool
    elif effective in ("String", "LongString", "Color", "File"):
        ok = isinstance(value, str)
    elif effective in ("Vector2", "FloatPair"):
        ok = isinstance(value, list) and len(value) == 2 and all(_finite_single(x) for x in value)
    elif effective == "Tile":
        ok = (isinstance(value, list) and len(value) == 2 and _int32(value[0]) and
              isinstance(value[1], str) and value[1] in ("Start", "ThisTile", "End"))
    elif effective == "Note":
        ok = True
    else:
        ok = False
    if not ok:
        raise ValueError(f"{label} has invalid {ptype} default: {value!r}")


def _validate_conditions(params: list[dict], family, eid: str):
    by_name = {}
    family_fields = NATIVE_FIELDS_BY_FAMILY.get(family, set()) if family else set()
    for param in params:
        name = _text(param.get("name", ""))
        ptype = _text(param.get("type", ""))
        by_name[name] = "LongString" if ptype == "Text" else ptype
    for param in params:
        pname = _text(param.get("name", ""))
        for field in ("showIf", "hideIf"):
            if field not in param or param[field] is None:
                continue
            pairs = param[field]
            if not isinstance(pairs, list) or len(pairs) % 2:
                raise ValueError(f"{eid}: param {pname!r} {field} requires name/value pairs")
            for i in range(0, len(pairs), 2):
                ref, value = pairs[i], pairs[i + 1]
                if isinstance(value, (dict, list)) or value is None:
                    raise ValueError(f"{eid}: param {pname!r} {field} comparison value must be scalar")
                if not isinstance(ref, str) or not ref:
                    raise ValueError(f"{eid}: param {pname!r} {field} reference must be a parameter name")
                target = by_name.get(ref)
                if target is None:
                    if ref in family_fields:
                        native_type = NATIVE_CONDITION_TYPES.get(ref)
                        if native_type is not None:
                            text = _condition_text(value)
                            if native_type == "Int":
                                stripped = (text or "").strip()
                                if not re.fullmatch(r"[+-]?\d+", stripped) or not _int32(int(stripped)):
                                    raise ValueError(f"{eid}: param {pname!r} {field} requires an Int32 value for native {ref!r}")
                            elif native_type == "Float":
                                stripped = (text or "").strip()
                                if not re.fullmatch(r"[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", stripped):
                                    raise ValueError(f"{eid}: param {pname!r} {field} requires a finite float value for native {ref!r}")
                                try:
                                    parsed = float(stripped)
                                except ValueError:
                                    parsed = math.inf
                                if not math.isfinite(parsed) or abs(parsed) > FLOAT_MAX:
                                    raise ValueError(f"{eid}: param {pname!r} {field} requires a finite float value for native {ref!r}")
                        continue
                    raise ValueError(f"{eid}: param {pname!r} {field} references unknown parameter {ref!r}")
                text = _condition_text(value)
                if text is None:
                    raise ValueError(f"{eid}: param {pname!r} {field} comparison value must be finite scalar")
                if target in ("Int", "Rating"):
                    stripped = text.strip()
                    if not re.fullmatch(r"[+-]?\d+", stripped) or not _int32(int(stripped)):
                        raise ValueError(f"{eid}: param {pname!r} {field} requires an Int32 value for {ref!r}")
                elif target == "Float":
                    stripped = text.strip()
                    if not re.fullmatch(r"[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", stripped):
                        raise ValueError(f"{eid}: param {pname!r} {field} requires a finite float value for {ref!r}")
                    try:
                        parsed = float(stripped)
                    except ValueError:
                        parsed = math.inf
                    if not math.isfinite(parsed) or abs(parsed) > FLOAT_MAX:
                        raise ValueError(f"{eid}: param {pname!r} {field} requires a finite float value for {ref!r}")
                elif target == "Bool" and text not in ("true", "false", "Enabled"):
                    raise ValueError(f"{eid}: param {pname!r} {field} requires true/false/Enabled for {ref!r}")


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
    if not stat.S_ISDIR(info.st_mode) and getattr(info, "st_nlink", 1) != 1:
        raise ValueError(f"hard-linked package entry: {path}")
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
    dev_suffixes = (".csproj", ".cs", ".pdb", ".user")
    # Arbitrary resource layouts (shaders/, locales/, data/, LICENSE without extension,
    # Windows casing) remain supported. Only development artifacts, editor/VCS output,
    # hidden/system entries and known secret/log/package caches are excluded.
    secret_suffixes = (
        ".log", ".key", ".pem", ".pfx", ".p12", ".env", ".tmp", ".bak", ".swp", ".swo",
        ".ulf", ".adofai", ".adozip", ".event", ".zip", ".ppk", ".kdbx", ".jks", ".gpg", ".ovpn",
    )
    sensitive_names = {
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "id_ecdsa_sk", "id_ed25519_sk",
        "id_rsa.txt", "private-key.txt", "credentials.json", "secrets.json",
        "service-account.json", "service_account.json", "token.json", "client_secret.json",
        "credentials", "private_key.txt", "server.p8", "server.keystore", "backup.kdb",
    }
    image_suffixes = (".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".svg")
    hidden_mask = 0x2 | 0x4  # FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM

    def excluded_name(name: str) -> bool:
        lower = name.lower()
        return (name.startswith(".") or lower.endswith(dev_suffixes) or
                lower.endswith(secret_suffixes) or
                bool(re.search(r"\.log(?:\.\d+(?:\.gz)?|\.(?:old|gz|bz2|xz|zip|txt)|\.\d{4}-\d{2}-\d{2}(?:\.gz)?)?$", lower)) or
                ".env." in lower or ".pem." in lower or ".key." in lower or
                lower in sensitive_names or lower.startswith("unity_lic") or
                (not lower.endswith(image_suffixes) and lower.startswith((
                    "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519",
                    "private_key", "private-key", "client_secret", "client-secret", "service_account", "service-account",
                    "credentials", "token_", "token.", "api_token", "api-token"))))

    def visible(info: os.stat_result) -> bool:
        return not (getattr(info, "st_file_attributes", 0) & hidden_mask)

    def fail(error):
        raise error

    for root, dirs, names in os.walk(src_dir, onerror=fail):
        kept = []
        for directory in sorted(dirs):
            if directory.lower() in ("obj", "bin", ".vs", "__pycache__") or excluded_name(directory):
                continue
            info = _check_entry(os.path.join(root, directory))
            if visible(info):
                kept.append(directory)
        dirs[:] = kept
        for name in sorted(names):
            full = os.path.join(root, name)
            rel = norm_rel(os.path.relpath(full, src_dir))
            if excluded_name(name):
                continue
            info = _check_entry(full)
            if not visible(info):
                continue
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
        if deco is not None and not isinstance(deco, dict):
            raise ValueError(f"{eid}: decoration must be an object")
        if isinstance(deco, dict):
            for key in ("defaultColor", "nativeType"):
                if key in deco and deco[key] is not None and not isinstance(deco[key], str):
                    raise ValueError(f"{eid}: decoration.{key} must be a string")
            hide_native = deco.get("hideNative")
            if hide_native is not None and (not isinstance(hide_native, list) or
                                             any(not isinstance(x, str) for x in hide_native)):
                raise ValueError(f"{eid}: decoration.hideNative must be an array of strings")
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
            _validate_param(param, kind, eid)
            for field in ("showIf", "hideIf"):
                if field in param and param[field] is not None and (not isinstance(param[field], list) or len(param[field]) % 2):
                    raise ValueError(f"{eid}: {field} requires name/value pairs")
        family = None
        if kind == "decoration":
            family = deco.get("nativeType", "AddDecoration") if isinstance(deco, dict) else "AddDecoration"
        _validate_conditions(params, family, eid)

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
    parser.add_argument("--host-enums", metavar="PATH",
                        help="Local host enum catalog JSON generated with tools/HostEnumCatalog "
                             "(overrides PEV_HOST_ENUMS_PATH; never auto-discovered)")
    parser.add_argument("source", help="Source .event directory")
    parser.add_argument("output", nargs="?", help="Output .event archive path")
    args = parser.parse_args()
    set_host_enums_path(args.host_enums)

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
