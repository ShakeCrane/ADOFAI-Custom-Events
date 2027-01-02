#!/usr/bin/env python3
"""Backward-compatibility gate for the seven official PEV event packages.

The frozen surface is what chart data and event authors can rely on:
package/event identity, runtime tier, parameter shape/defaults/bounds/options,
decoration defaults, global settings, legacy fingerprint allowlists (append-only)
and the external assemblies an official package is allowed to bind to.

Existing entries may not be removed, renamed or changed. New packages, events,
parameters, choice options (appended), legacy fingerprints and non-normative UI
metadata are additive. `hideNative` may only shrink so native player fields can
be returned over time; it may never grow.
"""
import argparse
import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
EVENTS_DIR = REPO / "src" / "Events"
BASELINE = REPO / "tools" / "abi" / "PEV.OfficialEvents-3.0.0.json"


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
        event_map = {}
        for event in events:
            event_id = event.get("id") or package_id
            event_map[event_id] = normalize_event(event, data)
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
        packages[package_id] = {
            "schema": data.get("schema"),
            "version": data.get("version"),
            "tier": (data.get("runtime") or {}).get("tier"),
            "settings": settings,
            "events": event_map,
            "legacyContentSha256V1": sorted(data.get("legacyContentSha256V1") or []),
            "legacyAssemblySha256V1": sorted(data.get("legacyAssemblySha256V1") or []),
            "references": external_references(folder),
        }
    return packages


def normalize_event(event, package):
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
        "kind": event.get("kind"),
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


def format_path(path):
    return "/".join(str(part) for part in path)


def compare_list(prefix, old, new, errors, allow_append=False, allow_shrink=False):
    old_names = [item.get("name") for item in old]
    new_by_name = {item.get("name"): item for item in new}
    for item in old:
        name = item.get("name")
        if name not in new_by_name or new_by_name[name] != item:
            errors.append(f"{prefix}/{name}: changed or removed")
    new_names = [item.get("name") for item in new]
    if not allow_append:
        for item in new:
            if item.get("name") not in old_names:
                errors.append(f"{prefix}/{item.get('name')}: unexpected addition")
    else:
        # Existing order is part of the observable UI; new entries may be appended.
        common_old = [name for name in old_names if name in new_names]
        common_new = [name for name in new_names if name in old_names]
        if common_old != common_new:
            errors.append(f"{prefix}: existing order changed")
    if not allow_shrink:
        for item in new:
            if item.get("name") not in old_names:
                errors.append(f"{prefix}/{item.get('name')}: unexpected addition")


def compare_package(package_id, old, new, errors, additions):
    prefix = package_id
    for key in ("schema", "version", "tier"):
        if old.get(key) != new.get(key):
            errors.append(f"{prefix}/{key}: {old.get(key)!r} -> {new.get(key)!r}")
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
    compare_list(f"{prefix}/settings", old.get("settings", []), new.get("settings", []), errors, allow_append=True)
    old_events, new_events = old.get("events", {}), new.get("events", {})
    for event_id, old_event in old_events.items():
        if event_id not in new_events:
            errors.append(f"{prefix}/{event_id}: event removed")
            continue
        new_event = new_events[event_id]
        for key in ("kind",):
            if old_event.get(key) != new_event.get(key):
                errors.append(f"{prefix}/{event_id}/{key}: changed")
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
        compare_params(f"{prefix}/{event_id}/params", old_event.get("params", []), new_event.get("params", []), errors, additions)
    for event_id in new_events:
        if event_id not in old_events:
            additions.append(f"{prefix}/{event_id}: new event")


def compare_params(prefix, old, new, errors, additions):
    new_by_name = {item.get("name"): item for item in new}
    old_names = [item.get("name") for item in old]
    new_names = [item.get("name") for item in new]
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
            if new_options[len(old_options):]:
                additions.append(f"{prefix}/{name}/options: +{len(new_options) - len(old_options)}")
        elif "options" in current:
            errors.append(f"{prefix}/{name}/options: added options to a non-Choice parameter")
    for name in new_names[len(old_names):]:
        additions.append(f"{prefix}/{name}: new parameter")


def compare(baseline, current):
    errors, additions = [], []
    for package_id, old in baseline.get("packages", {}).items():
        if package_id not in current:
            errors.append(f"{package_id}: package removed")
            continue
        compare_package(package_id, old, current[package_id], errors, additions)
    for package_id in current:
        if package_id not in baseline.get("packages", {}):
            additions.append(f"{package_id}: new package")
    return errors, additions


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write-baseline", action="store_true", help="rewrite the frozen baseline")
    args = parser.parse_args()
    current = load_packages()
    if args.write_baseline:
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
    if errors:
        for error in errors:
            print("EVENT ABI REGRESSION: " + error, file=sys.stderr)
        return 1
    print(f"PEV official event surface OK ({len(current)} packages, additive={len(additions)})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
