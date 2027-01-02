#!/usr/bin/env python3
"""Backward-compatibility gate for the seven official PEV event packages.

The frozen surface is what chart data and event authors can rely on:
package/event identity, runtime tier and entry points, capabilities,
allowFirstFloor, parameter shape/defaults/bounds/options, decoration defaults,
global settings, legacy fingerprint allowlists (append-only, verified against
the provenance ledger) and the external assemblies an official package is
allowed to bind to.

Existing entries may not be removed, renamed or changed. New packages, events,
parameters, choice options (appended), legacy fingerprints (only when verified
by tools/abi/PEV.LegacyFingerprints-3.0.0.json), capabilities and non-normative
UI metadata are additive. `hideNative` may only shrink so native player fields
can be returned over time; it may never grow.
"""
import argparse
import hashlib
import json
import os
import re
import sys
import tempfile
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
EVENTS_DIR = REPO / "src" / "Events"
BASELINE = REPO / "tools" / "abi" / "PEV.OfficialEvents-3.0.0.json"
LEGACY_LEDGER = REPO / "tools" / "abi" / "PEV.LegacyFingerprints-3.0.0.json"
HEX64 = re.compile(r"^[0-9A-Fa-f]{64}$")

# Real official assets used to prove where every legacy fingerprint came from.
# `legacyEligible` is false for the current candidate build: it is recorded for
# provenance only and only becomes legacy-eligible once it is superseded.
SOURCE_SPECS = [
    {
        "id": "release-2.0.0",
        "status": "historical-release",
        "legacyEligible": True,
        "rootKind": "repo",
        "root": "dist/release-2.0.0",
        "note": "Published v2.0.0 release event packages.",
    },
    {
        "id": "release-2.1.0",
        "status": "historical-release",
        "legacyEligible": True,
        "rootKind": "repo",
        "root": "dist/release-2.1.0",
        "note": "Published v2.1.0 (lts-2.1.0) release event packages.",
    },
    {
        "id": "v3.0.0-rc.1",
        "status": "historical-prerelease",
        "legacyEligible": False,
        "rootKind": "temp",
        "root": "%TEMP%/pev-rc1-assets",
        "note": "Historical v3.0.0-rc.1 prerelease assets preserved outside the repository (%TEMP%/pev-rc1-assets). Recorded for provenance only; v3.0.0-rc.1 is not supported and NOT legacyEligible, so adding its fingerprints to a manifest is rejected.",
    },
    {
        "id": "release-3.0.0-20261231",
        "status": "withdrawn-release",
        "legacyEligible": True,
        "rootKind": "repo",
        "root": "dist/withdrawn/release-3.0.0-20261231",
        "note": "Withdrawn 2026-12-31 release kept under dist/withdrawn for forensics only. Current legacyContentSha256V1 lists reference these content fingerprints.",
    },
    {
        "id": "release-3.0.0-20270102",
        "status": "superseded-release",
        "legacyEligible": True,
        "rootKind": "repo",
        "root": "dist/withdrawn/release-3.0.0-20270102",
        "note": "Superseded public v3.0.0 NoiseField packages: AD095857 (released from 8c1e3b1 and retained through 1b627fe) and 68F18BB1 (b68a6bd mask-edge rebuild). Kept for legacy lock migration to the contact-visibility rebuild; only the package whose bytes changed is archived here.",
    },
    {
        "id": "release-3.0.0",
        "status": "current-candidate",
        "legacyEligible": False,
        "rootKind": "repo",
        "root": "dist/release-3.0.0",
        "note": "Current candidate rebuilt from source (dist/release-3.0.0). Its own fingerprints are recorded but are not legacy-eligible until this build is superseded.",
    },
]

LEDGER_NOTE = (
    "Provenance ledger for official package fingerprints recomputed from real release assets with "
    "the production contentSha256V1 and assemblySha256 algorithms. A manifest's legacyContentSha256V1 "
    "/ legacyAssemblySha256V1 entries are accepted only when they belong to the same packageId and "
    "appear under a legacyEligible source. Unverified or unknown fingerprints are never allowed. "
    "unverified[] records claimed fingerprints that could not be verified, together with a reason; "
    "entries there are documentation only and never enter any allowed set. "
    "This ledger proves provenance only; it does not by itself add compatibility for any release "
    "(in particular v3.0.0-rc.1 manifests stay withdrawn)."
)
ALGORITHM_NOTE = {
    "contentSha256V1": "SHA-256 over entries sorted by UTF-16BE code units; for each entry in order: uint32 little-endian length + UTF-8 name bytes, then uint32 little-endian length + uncompressed file bytes. Uppercase hex.",
    "assemblySha256": "SHA-256 over runtime/**/*.dll sorted by ordinal-ignore-case key; for each DLL in order: invariant-lowercase relative path UTF-8 bytes + NUL byte, then DLL bytes. Uppercase hex; null for script-only packages.",
}


def load_packages():
    packages = {}
    for manifest_path in sorted(EVENTS_DIR.glob("*.event/manifest.json")):
        data = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
        package_id = data.get("packageId")
        if not isinstance(package_id, str) or not package_id:
            raise ValueError(f"{manifest_path}: missing packageId")
        folder = manifest_path.parent
        raw_events = data.get("events")
        if isinstance(raw_events, list):
            events = raw_events
        else:
            events = [data]
        event_list = []
        seen_event_ids = set()
        for event in events:
            event_id = event.get("id") or package_id
            if event_id in seen_event_ids:
                raise ValueError(f"{manifest_path}: duplicate event id {event_id!r}")
            seen_event_ids.add(event_id)
            event_list.append(normalize_event(event, event_id))
        settings = []
        raw_settings = data.get("settings") if isinstance(data.get("settings"), list) else []
        for setting in raw_settings:
            if not isinstance(setting, dict):
                continue
            settings.append({
                "name": setting.get("name"),
                "type": setting.get("type"),
                "default": setting.get("default"),
            })
        runtime = normalize_runtime(data)
        packages[package_id] = {
            "schema": data.get("schema"),
            "version": data.get("version"),
            "tier": runtime["tier"],
            "runtime": runtime,
            "capabilities": normalize_capabilities(data),
            "settings": settings,
            "events": event_list,
            "legacyContentSha256V1": sorted(data.get("legacyContentSha256V1") or []),
            "legacyAssemblySha256V1": sorted(data.get("legacyAssemblySha256V1") or []),
            "references": external_references(folder),
        }
    return packages


def normalize_runtime(data):
    raw = data.get("runtime") if isinstance(data.get("runtime"), dict) else {}
    return {
        "tier": raw.get("tier"),
        "script": raw.get("script"),
        "assembly": raw.get("assembly"),
        "entryType": raw.get("entryType"),
    }


def normalize_capabilities(data):
    raw = data.get("capabilities") if isinstance(data.get("capabilities"), dict) else {}
    result = {}
    for key in ("required", "optional"):
        values = raw.get(key) if isinstance(raw.get(key), list) else []
        result[key] = sorted({value for value in values if isinstance(value, str)})
    return result


def normalize_event(event, event_id):
    params = []
    for param in event.get("params") or []:
        if not isinstance(param, dict):
            continue
        item = {"name": param.get("name"), "type": param.get("type")}
        for key in ("default", "min", "max", "unit"):
            if key in param:
                item[key] = param[key]
        options = param.get("options")
        if isinstance(options, list):
            item["options"] = [option if isinstance(option, str) else option.get("value") for option in options]
        params.append(item)
    result = {
        "id": event_id,
        "kind": event.get("kind"),
        "allowFirstFloor": event.get("allowFirstFloor", True),
        "params": params,
    }
    decoration = event.get("decoration")
    if isinstance(decoration, dict):
        result["decoration"] = {
            "nativeType": decoration.get("nativeType") or "AddDecoration",
            "defaultColor": decoration.get("defaultColor"),
            "defaultTag": decoration.get("defaultTag", ""),
            "hideNative": sorted(decoration.get("hideNative") or []),
        }
    return result


def external_references(folder):
    refs = set()
    for project in sorted(folder.glob("*.csproj")):
        text = project.read_text(encoding="utf-8-sig")
        for line in text.splitlines():
            stripped = line.strip()
            if stripped.startswith("<Reference Include="):
                name = stripped.split('"', 2)[1]
                refs.add("Reference:" + name)
            elif stripped.startswith("<ProjectReference Include="):
                name = stripped.split('"', 2)[1].replace("\\", "/").split("/")[-1]
                refs.add("Project:" + name)
    return sorted(refs)


def compare_list(prefix, old, new, errors, allow_append=False, allow_shrink=False, additions=None):
    """Compare ordered named entries.

    `allow_append` permits new entries only at the end; existing entries keep
    their order and value. `allow_shrink` permits removals. The old
    implementation re-ran the "unexpected addition" check whenever
    allow_shrink was false, which rejected legal appended settings.
    """
    old_names = [item.get("name") for item in old]
    new_names = [item.get("name") for item in new]
    old_by_name = {item.get("name"): item for item in old}
    new_by_name = {item.get("name"): item for item in new}
    if len(new_by_name) != len(new_names):
        errors.append(f"{prefix}: duplicate entry names")
    for item in old:
        name = item.get("name")
        if name not in new_by_name:
            if not allow_shrink:
                errors.append(f"{prefix}/{name}: removed")
            continue
        if new_by_name[name] != item:
            errors.append(f"{prefix}/{name}: changed")
    if not allow_append:
        for item in new:
            if item.get("name") not in old_by_name:
                errors.append(f"{prefix}/{item.get('name')}: unexpected addition")
    elif additions is not None:
        for item in new:
            if item.get("name") not in old_by_name:
                additions.append(f"{prefix}/{item.get('name')}: new entry")
    if allow_shrink:
        common_old = [name for name in old_names if name in new_by_name]
        common_new = [name for name in new_names if name in old_by_name]
        if common_old != common_new:
            errors.append(f"{prefix}: existing order changed")
    elif all(name in new_by_name for name in old_names) and new_names[:len(old_names)] != old_names:
        # Existing order is part of the observable UI; new entries may only be appended.
        errors.append(f"{prefix}: existing order changed or new entry inserted before existing entries")


def compare_capabilities(prefix, old, new, errors, additions):
    old = old or {}
    new = new or {}
    for key in ("required", "optional"):
        old_values = list(old.get(key) or [])
        new_values = list(new.get(key) or [])
        for name in old_values:
            if name not in new_values:
                errors.append(f"{prefix}/capabilities/{key}: removed {name}")
        for name in new_values:
            if name not in old_values:
                additions.append(f"{prefix}/capabilities/{key}: +{name}")


def compare_runtime(prefix, old, new, errors):
    old = old or {}
    new = new or {}
    for key in ("tier", "script", "assembly", "entryType"):
        if old.get(key) != new.get(key):
            errors.append(f"{prefix}/runtime/{key}: {old.get(key)!r} -> {new.get(key)!r}")


def compare_package(package_id, old, new, errors, additions):
    prefix = package_id
    for key in ("schema", "version", "tier"):
        if old.get(key) != new.get(key):
            errors.append(f"{prefix}/{key}: {old.get(key)!r} -> {new.get(key)!r}")
    compare_runtime(prefix, old.get("runtime"), new.get("runtime"), errors)
    compare_capabilities(prefix, old.get("capabilities"), new.get("capabilities"), errors, additions)
    for key in ("legacyContentSha256V1", "legacyAssemblySha256V1"):
        missing = sorted(set(old.get(key, [])) - set(new.get(key, [])))
        if missing:
            errors.append(f"{prefix}/{key}: removed fingerprints {missing}")
        added = sorted(set(new.get(key, [])) - set(old.get(key, [])))
        if added:
            additions.append(f"{prefix}/{key}: +{len(added)}")
    for ref in old.get("references", []):
        if ref not in new.get("references", []):
            errors.append(f"{prefix}/references: removed {ref}")
    for ref in new.get("references", []):
        if ref not in old.get("references", []):
            errors.append(f"{prefix}/references: new external dependency {ref} must be promoted into the contract baseline")
    compare_list(f"{prefix}/settings", old.get("settings", []), new.get("settings", []), errors, allow_append=True, additions=additions)

    old_events = list(old.get("events", []))
    new_events = list(new.get("events", []))
    old_ids = [event.get("id") for event in old_events]
    new_ids = [event.get("id") for event in new_events]
    old_by_id = {event.get("id"): event for event in old_events}
    new_by_id = {event.get("id"): event for event in new_events}
    if len(new_by_id) != len(new_ids):
        errors.append(f"{prefix}/events: duplicate event ids")
    for event_id, old_event in zip(old_ids, old_events):
        if event_id not in new_by_id:
            errors.append(f"{prefix}/{event_id}: event removed")
            continue
        new_event = new_by_id[event_id]
        for key in ("kind", "allowFirstFloor"):
            if old_event.get(key) != new_event.get(key):
                errors.append(f"{prefix}/{event_id}/{key}: {old_event.get(key)!r} -> {new_event.get(key)!r}")
        old_deco, new_deco = old_event.get("decoration"), new_event.get("decoration")
        if old_deco != new_deco:
            if not (old_deco and new_deco):
                errors.append(f"{prefix}/{event_id}/decoration: carrier shape changed")
            else:
                for key in ("nativeType", "defaultColor", "defaultTag"):
                    if old_deco.get(key) != new_deco.get(key):
                        errors.append(f"{prefix}/{event_id}/decoration/{key}: changed")
                if not set(new_deco.get("hideNative", [])) <= set(old_deco.get("hideNative", [])):
                    errors.append(f"{prefix}/{event_id}/decoration/hideNative: may only shrink, never grow")
        params_prefix = f"{prefix}/{event_id}/params"
        compare_params(params_prefix, old_event.get("params", []), new_event.get("params", []), errors, additions)
    if all(event_id in new_by_id for event_id in old_ids) and new_ids[:len(old_ids)] != old_ids:
        errors.append(f"{prefix}/events: existing event order changed or new event inserted before existing events")
    for event_id in new_ids:
        if event_id not in old_by_id:
            additions.append(f"{prefix}/{event_id}: new event")


def compare_params(prefix, old, new, errors, additions):
    old_by_name = {item.get("name"): item for item in old}
    new_by_name = {item.get("name"): item for item in new}
    old_names = [item.get("name") for item in old]
    new_names = [item.get("name") for item in new]
    if len(new_by_name) != len(new_names):
        errors.append(f"{prefix}: duplicate parameter names")
    for item in old:
        name = item.get("name")
        current = new_by_name.get(name)
        if current is None:
            errors.append(f"{prefix}/{name}: removed")
            continue
        for key in ("type", "default", "min", "max", "unit"):
            if item.get(key) != current.get(key):
                errors.append(f"{prefix}/{name}/{key}: {item.get(key)!r} -> {current.get(key)!r}")
        if "options" in item:
            old_options = item.get("options", [])
            new_options = current.get("options", [])
            if new_options[:len(old_options)] != old_options:
                errors.append(f"{prefix}/{name}/options: existing options changed or reordered")
            if len(new_options) > len(old_options):
                additions.append(f"{prefix}/{name}/options: +{len(new_options) - len(old_options)}")
        elif "options" in current:
            errors.append(f"{prefix}/{name}/options: added options to a non-Choice parameter")
    if all(name in new_by_name for name in old_names) and new_names[:len(old_names)] != old_names:
        # Existing parameter order is observable in the inspector; new parameters are append-only.
        errors.append(f"{prefix}: existing parameter order changed or new parameter inserted before existing ones")
    for name in new_names:
        if name not in old_by_name:
            additions.append(f"{prefix}/{name}: new parameter")


def compare(baseline, current):
    errors, additions = [], []
    baseline_packages = baseline.get("packages", {})
    for package_id, old in baseline_packages.items():
        if package_id not in current:
            errors.append(f"{package_id}: package removed")
            continue
        compare_package(package_id, old, current[package_id], errors, additions)
    for package_id in current:
        if package_id not in baseline_packages:
            additions.append(f"{package_id}: new package")
    return errors, additions


def _ordinal_upper_key(name):
    return "".join(u if len(u := c.upper()) == 1 else c for c in name).encode("utf-16-be")


def assembly_sha256(names, read):
    """Production assemblySha256: ordinal-ignore-case DLL order, lower path + NUL + bytes."""
    dlls = sorted(
        [name for name in names if name.lower().startswith("runtime/") and name.lower().endswith(".dll")],
        key=_ordinal_upper_key,
    )
    if not dlls:
        return None
    digest = hashlib.sha256()
    for rel in dlls:
        lower = "".join(l if len(l := c.lower()) == 1 else c for c in rel)
        digest.update((lower + "\0").encode("utf-8"))
        digest.update(read(rel))
    return digest.hexdigest().upper()


def fingerprint_package(path):
    """Recompute archive digest, embedded manifest digest and both production fingerprints."""
    import pack_event  # same tools/ directory; production contentSha256V1 implementation

    path = Path(path)
    raw = path.read_bytes()
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        manifest_bytes = archive.read("manifest.json")
        manifest = json.loads(manifest_bytes.decode("utf-8-sig"))
        content = pack_event.content_sha256_v1(names, archive.read)
        assembly = assembly_sha256(names, archive.read)
    runtime = manifest.get("runtime") if isinstance(manifest.get("runtime"), dict) else {}
    return {
        "assetSha256": hashlib.sha256(raw).hexdigest().upper(),
        "manifestSha256": hashlib.sha256(manifest_bytes).hexdigest().upper(),
        "packageId": manifest.get("packageId") or manifest.get("id"),
        "packageVersion": manifest.get("version"),
        "tier": runtime.get("tier"),
        "contentSha256V1": content,
        "assemblySha256": assembly,
    }


def resolve_source_root(spec):
    root = spec.get("root")
    if not isinstance(root, str) or not root:
        raise ValueError("source root missing")
    kind = spec.get("rootKind")
    if kind == "repo":
        return REPO / root
    if kind == "temp":
        return Path(root.replace("%TEMP%", os.environ.get("TEMP") or tempfile.gettempdir()))
    raise ValueError(f"unknown rootKind {kind!r}")


def build_ledger():
    sources = []
    for spec in SOURCE_SPECS:
        root = resolve_source_root(spec)
        if not root.is_dir():
            raise FileNotFoundError(f"legacy source root missing: {root}")
        entries = []
        for asset in sorted(root.glob("*.event"), key=lambda item: item.name):
            info = fingerprint_package(asset)
            entries.append({
                "asset": asset.name,
                "assetPath": spec["root"].rstrip("/") + "/" + asset.name,
                "assetSha256": info["assetSha256"],
                "manifestSha256": info["manifestSha256"],
                "packageId": info["packageId"],
                "packageVersion": info["packageVersion"],
                "tier": info["tier"],
                "contentSha256V1": info["contentSha256V1"],
                "assemblySha256": info["assemblySha256"],
            })
        entries.sort(key=lambda entry: entry["packageId"] or "")
        sources.append({
            "id": spec["id"],
            "status": spec["status"],
            "legacyEligible": spec["legacyEligible"],
            "rootKind": spec["rootKind"],
            "root": spec["root"],
            "note": spec["note"],
            "packages": entries,
        })
    return {
        "contract": 1,
        "productVersion": "3.0.0",
        "kind": "pev-legacy-fingerprint-ledger",
        "note": LEDGER_NOTE,
        "algorithm": ALGORITHM_NOTE,
        "sources": sources,
        "unverified": [],
    }


def _require_hex64(value, label):
    if not isinstance(value, str) or not HEX64.fullmatch(value):
        raise ValueError(f"{label} must be a 64-hex SHA-256 string")
    return value


def _validate_ledger_data(data):
    if data.get("contract") != 1 or data.get("productVersion") != "3.0.0":
        raise ValueError("unsupported legacy fingerprint ledger contract/version")
    sources = data.get("sources")
    if not isinstance(sources, list) or not sources:
        raise ValueError("legacy fingerprint ledger has no sources")
    allowed = {}
    seen_ids = set()
    for source in sources:
        if not isinstance(source, dict):
            raise ValueError("ledger source must be an object")
        source_id = source.get("id")
        if not isinstance(source_id, str) or not source_id or source_id in seen_ids:
            raise ValueError(f"invalid or duplicate ledger source id: {source_id!r}")
        seen_ids.add(source_id)
        if source.get("rootKind") not in ("repo", "temp") or not isinstance(source.get("root"), str):
            raise ValueError(f"{source_id}: invalid root")
        if type(source.get("legacyEligible")) is not bool:
            raise ValueError(f"{source_id}: legacyEligible must be a boolean")
        packages = source.get("packages")
        if not isinstance(packages, list) or not packages:
            raise ValueError(f"{source_id}: missing packages list")
        for entry in packages:
            if not isinstance(entry, dict):
                raise ValueError(f"{source_id}: package entry must be an object")
            asset = entry.get("asset")
            if not isinstance(asset, str) or not asset.endswith(".event"):
                raise ValueError(f"{source_id}: invalid asset name {asset!r}")
            _require_hex64(entry.get("assetSha256"), f"{source_id}/{asset}/assetSha256")
            _require_hex64(entry.get("manifestSha256"), f"{source_id}/{asset}/manifestSha256")
            package_id = entry.get("packageId")
            if not isinstance(package_id, str) or not package_id:
                raise ValueError(f"{source_id}/{asset}: missing packageId")
            if not isinstance(entry.get("packageVersion"), str) or not entry.get("packageVersion"):
                raise ValueError(f"{source_id}/{asset}: missing packageVersion")
            if entry.get("tier") not in ("script", "native", "hybrid"):
                raise ValueError(f"{source_id}/{asset}: invalid tier {entry.get('tier')!r}")
            content = _require_hex64(entry.get("contentSha256V1"), f"{source_id}/{asset}/contentSha256V1")
            assembly = entry.get("assemblySha256")
            if assembly is not None:
                _require_hex64(assembly, f"{source_id}/{asset}/assemblySha256")
            if source["legacyEligible"]:
                slot = allowed.setdefault(package_id, {"content": set(), "assembly": set()})
                slot["content"].add(content.upper())
                if assembly is not None:
                    slot["assembly"].add(assembly.upper())
    unverified = data.get("unverified", [])
    if not isinstance(unverified, list):
        raise ValueError("unverified must be a list")
    for item in unverified:
        if not isinstance(item, dict) or not isinstance(item.get("reason"), str) or not item["reason"].strip():
            raise ValueError("every unverified history entry must record a reason")
        if not isinstance(item.get("packageId"), str) or not item["packageId"]:
            raise ValueError("every unverified history entry must record packageId")
        if item.get("kind") not in ("content", "assembly"):
            raise ValueError("every unverified history entry must record kind content|assembly")
        _require_hex64(item.get("fingerprint"), "unverified fingerprint")
        # Unverified histories are documentation only; they never enter `allowed`.
    return allowed


def load_ledger(path=LEGACY_LEDGER):
    """Validate the provenance ledger and return (ledger, allowed fingerprints per package)."""
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    allowed = _validate_ledger_data(data)
    return data, allowed


def validate_manifest_fingerprints(packages, allowed, errors, label):
    for package_id, package in packages.items():
        for field, kind in (("legacyContentSha256V1", "content"), ("legacyAssemblySha256V1", "assembly")):
            values = package.get(field) or []
            if not isinstance(values, list):
                errors.append(f"{label}/{package_id}/{field}: must be an array")
                continue
            permitted = allowed.get(package_id, {}).get(kind, set())
            for value in values:
                if not isinstance(value, str) or not HEX64.fullmatch(value):
                    errors.append(f"{label}/{package_id}/{field}: {value!r} is not a 64-hex SHA-256 fingerprint")
                    continue
                if value.upper() not in permitted:
                    errors.append(
                        f"{label}/{package_id}/{field}: fingerprint {value} is not backed by a legacyEligible "
                        "source in PEV.LegacyFingerprints-3.0.0.json (forged or unverified fingerprints are never allowed)"
                    )


def verify_ledger_sources(ledger, require_all=False):
    """Recompute fingerprints from real assets that are available and compare to the ledger."""
    problems = []
    missing = []
    checked = 0
    for source in ledger["sources"]:
        root = resolve_source_root(source)
        if not root.is_dir():
            missing.append(source["id"])
            continue
        for entry in source["packages"]:
            asset = root / entry["asset"]
            if not asset.is_file():
                problems.append(f"{source['id']}/{entry['asset']}: asset missing under {root}")
                continue
            actual = fingerprint_package(asset)
            checked += 1
            for key in ("assetSha256", "manifestSha256", "packageId", "packageVersion", "tier",
                        "contentSha256V1", "assemblySha256"):
                if actual[key] != entry.get(key):
                    problems.append(
                        f"{source['id']}/{entry['asset']}: {key} recorded {entry.get(key)!r} "
                        f"but recomputed {actual[key]!r}"
                    )
    if require_all and missing:
        problems.append("legacy source roots unavailable: " + ", ".join(missing))
    return problems, checked, missing


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write-baseline", action="store_true", help="rewrite the frozen baseline")
    parser.add_argument("--write-legacy-ledger", action="store_true", help="rebuild the legacy fingerprint provenance ledger from real assets")
    parser.add_argument("--verify-legacy-sources", action="store_true", help="recompute ledger fingerprints from available real assets")
    parser.add_argument("--require-legacy-sources", action="store_true", help="with --verify-legacy-sources, fail when a source root is unavailable")
    args = parser.parse_args()
    if args.write_legacy_ledger:
        try:
            payload = build_ledger()
        except (OSError, ValueError, zipfile.BadZipFile) as exc:
            print(f"legacy ledger build failed: {exc}", file=sys.stderr)
            return 1
        LEGACY_LEDGER.write_text(json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
        total = sum(len(source["packages"]) for source in payload["sources"])
        print(f"WROTE {LEGACY_LEDGER} ({len(payload['sources'])} sources, {total} package assets)")
        return 0
    current = load_packages()
    try:
        ledger, allowed = load_ledger(LEGACY_LEDGER)
    except (OSError, ValueError) as exc:
        print(f"legacy fingerprint ledger invalid: {exc}", file=sys.stderr)
        return 1
    if args.verify_legacy_sources:
        problems, checked, missing = verify_ledger_sources(ledger, args.require_legacy_sources)
        if missing and not args.require_legacy_sources:
            print("legacy source roots unavailable (skipped, use --require-legacy-sources to fail): " + ", ".join(missing))
        if problems:
            for problem in problems:
                print("LEGACY SOURCE MISMATCH: " + problem, file=sys.stderr)
            return 1
        print(f"legacy fingerprint sources OK ({checked} assets recomputed from real releases)")
    if args.write_baseline:
        ledger_errors = []
        validate_manifest_fingerprints(current, allowed, ledger_errors, "manifest")
        if ledger_errors:
            for error in ledger_errors:
                print("EVENT ABI REGRESSION: " + error, file=sys.stderr)
            return 1
        payload = {
            "contract": 1,
            "productVersion": "3.0.0",
            "note": "Official event public surface frozen for PEV 3.0.0. Only additive changes are allowed; regenerate only for a new major contract with explicit review.",
            "packages": current,
        }
        BASELINE.write_text(json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
        print(f"WROTE {BASELINE} ({len(current)} packages)")
        return 0
    if not BASELINE.is_file():
        print(f"missing baseline: {BASELINE}", file=sys.stderr)
        return 1
    baseline = json.loads(BASELINE.read_text(encoding="utf-8"))
    errors, additions = compare(baseline, current)
    validate_manifest_fingerprints(baseline.get("packages", {}), allowed, errors, "baseline")
    validate_manifest_fingerprints(current, allowed, errors, "manifest")
    if errors:
        for error in errors:
            print("EVENT ABI REGRESSION: " + error, file=sys.stderr)
        return 1
    print(f"PEV official event surface OK ({len(current)} packages, additive={len(additions)}; legacy fingerprints verified against provenance ledger)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
