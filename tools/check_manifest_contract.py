#!/usr/bin/env python3
"""Machine freeze check for the PEV manifest schema 2 public contract.

The frozen snapshot lives in tools/abi/PEV.Manifest-3.0.0.json. The checker:
  1. validates the snapshot's constants against the current authoritative
     sources (docs/TRANSLATOR-CONTRACT.md rules as implemented by
     tools/pack_event.py, src/PEV.Core/Model/EventManifest.cs,
     src/PEV.Core/Registry/ChoiceEnumFactory.cs and
     studio/shared/spec.ts);
  2. executes every frozen valid/invalid manifest/parameter example through
     the contract validator and cross-checks against tools/pack_event.py;
  3. validates the seven official manifests in src/Events.

Run: python -B tools/check_manifest_contract.py
"""
import argparse
import copy
import json
import math
import os
import re
import sys
import tempfile
from pathlib import Path

import pack_event

REPO = Path(__file__).resolve().parent.parent
BASELINE = REPO / "tools" / "abi" / "PEV.Manifest-3.0.0.json"
EVENTS_DIR = REPO / "src" / "Events"
CORE_MANIFEST = REPO / "src" / "PEV.Core" / "Model" / "EventManifest.cs"
CORE_CHOICE = REPO / "src" / "PEV.Core" / "Registry" / "ChoiceEnumFactory.cs"
SPEC_TS = REPO / "studio" / "shared" / "spec.ts"
HEX64 = re.compile(r"^[0-9A-Fa-f]{64}$")

PARAM_VECTOR_SECTIONS = ("choice", "bounds", "defaults")


def read_text(path):
    return Path(path).read_text(encoding="utf-8")


def host_enum_catalog_configured():
    """Enum member resolution is only possible with an explicitly configured local catalog.

    The game/Unity-derived catalog is intentionally not committed or auto-discovered
    (see tools/pack_event.py and docs/HOST-ENUM-CATALOG.md). Without one, Enum:
    parameters are checked structurally here and member-resolution vectors are skipped.
    """
    getter = getattr(pack_event, "get_host_enums_path", None)
    override = getter() if callable(getter) else None
    return bool(override or os.environ.get("PEV_HOST_ENUMS_PATH", "").strip())


def _replace_enum_params(manifest):
    """Return a copy whose Enum:<Name> params are structurally placeholder-validated.

    pack_event fails closed on Enum: without a local host enum catalog. To keep the
    rest of the manifest (runtime, capabilities, events, conditions, other params)
    checkable without game-derived metadata, Enum params are replaced with Note
    (same bounds-rejection/default-unrestricted shape) and validated separately by
    enum_rule_errors(). When a catalog is configured the original manifest is used
    and pack_event performs full enum resolution.
    """
    copy_manifest = copy.deepcopy(manifest)
    if not isinstance(copy_manifest, dict):
        return copy_manifest
    events = copy_manifest.get("events")
    entries = events if isinstance(events, list) and events else [copy_manifest]
    for event in entries:
        if not isinstance(event, dict):
            continue
        params = event.get("params")
        if not isinstance(params, list):
            continue
        for param in params:
            if isinstance(param, dict) and isinstance(param.get("type"), str) and param["type"].startswith("Enum:"):
                param["type"] = "Note"
    return copy_manifest


def enum_rule_errors(manifest):
    """Catalog-independent Enum:<Name> shape rules (Core ParseParam/NormalizeEnum contract)."""
    errors = []
    if not isinstance(manifest, dict):
        return errors
    events = manifest.get("events")
    entries = events if isinstance(events, list) and events else [manifest]
    for event in entries:
        if not isinstance(event, dict) or not isinstance(event.get("params"), list):
            continue
        event_id = event.get("id") or manifest.get("packageId") or "?"
        for index, param in enumerate(event["params"]):
            if not isinstance(param, dict):
                continue
            ptype = param.get("type")
            if not isinstance(ptype, str) or not ptype.startswith("Enum:"):
                continue
            name = param.get("name")
            if not ptype[5:].strip():
                errors.append(f"{event_id}: param {name!r} has an empty Enum type")
            if "default" in param:
                value = param["default"]
                if not (isinstance(value, str) or type(value) is int):
                    errors.append(f"{event_id}: param {name!r} Enum default must be an exact member name or integer, got {value!r}")
            if "min" in param or "max" in param:
                errors.append(f"{event_id}: param {name!r} Enum does not support min/max bounds")
    return errors


def manifest_for_param(param, kind="action"):
    event_id = "pev.contract.probe"
    return {
        "schema": 2,
        "packageId": "pev.contract.probe",
        "version": "2.0.0",
        "runtime": {"tier": "script", "script": "script/main.js"},
        "events": [{"id": event_id, "kind": kind, "params": [copy.deepcopy(param)]}],
    }


def _write_stub_tree(root, manifest):
    """Create just enough files for pack_event.validate_package to inspect the manifest."""
    root = Path(root)
    root.mkdir(parents=True, exist_ok=True)
    (root / "manifest.json").write_text(json.dumps(manifest, ensure_ascii=False), encoding="utf-8")
    if not isinstance(manifest, dict):
        return

    def stub_resource(value, data):
        if not isinstance(value, str) or not value.strip():
            return
        try:
            rel = pack_event.norm_rel(value.strip())
        except ValueError:
            return
        target = root / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)

    stub_resource(manifest.get("icon"), b"\x89PNG\r\n\x1a\n")
    runtime = manifest.get("runtime") if isinstance(manifest, dict) else None
    if isinstance(runtime, dict):
        stub_resource(runtime.get("script"), b"")
        stub_resource(runtime.get("assembly"), b"MZ")
    events = manifest.get("events")
    entries = events if isinstance(events, list) and events else [manifest]
    for event in entries:
        if not isinstance(event, dict):
            continue
        stub_resource(event.get("icon"), b"\x89PNG\r\n\x1a\n")
        stub_resource(event.get("script"), b"")


def pack_event_errors(manifest):
    """Return pack_event's validation error, or None when it accepts the manifest.

    Without a configured local host enum catalog, Enum params are validated
    structurally by enum_rule_errors() and replaced before delegating to pack_event.
    """
    candidate = manifest if host_enum_catalog_configured() else _replace_enum_params(manifest)
    with tempfile.TemporaryDirectory(prefix="pev-manifest-contract-") as tmp:
        root = Path(tmp) / "package"
        try:
            _write_stub_tree(root, candidate)
            pack_event.validate_package(str(root))
            return None
        except Exception as exc:  # pack_event reports ValueError; keep the message for diagnostics
            return str(exc)


def legacy_rule_errors(manifest):
    errors = []
    for key in ("legacyContentSha256V1", "legacyAssemblySha256V1"):
        if key not in manifest:
            continue
        values = manifest.get(key)
        if not isinstance(values, list):
            errors.append(f"{key} must be an array of 64-hex SHA-256 strings")
            continue
        seen = set()
        for value in values:
            if not isinstance(value, str) or not HEX64.fullmatch(value):
                errors.append(f"{key} entries must be 64-hex SHA-256 strings: {value!r}")
                continue
            folded = value.lower()
            if folded in seen:
                errors.append(f"{key} contains duplicate fingerprint {value}")
            seen.add(folded)
    return errors


def settings_rule_errors(manifest):
    errors = []
    settings = manifest.get("settings")
    if settings is None:
        return errors
    if not isinstance(settings, list):
        return ["settings must be an array"]
    names = set()
    for index, setting in enumerate(settings):
        if not isinstance(setting, dict):
            errors.append(f"settings[{index}] must be an object")
            continue
        name = setting.get("name")
        if not isinstance(name, str) or not name.strip():
            errors.append(f"settings[{index}] requires a non-empty name")
        elif name in names:
            errors.append(f"settings duplicate name: {name}")
        else:
            names.add(name)
        if "type" in setting and setting.get("type") != "Bool":
            errors.append(f"settings[{index}].type must be Bool (only Bool settings are supported): {setting.get('type')!r}")
        if "default" in setting and type(setting.get("default")) is not bool:
            errors.append(f"settings[{index}].default must be a boolean")
    return errors


def capability_rule_errors(manifest):
    errors = []
    capabilities = manifest.get("capabilities")
    if not isinstance(capabilities, dict):
        return errors
    runtime = manifest.get("runtime") if isinstance(manifest.get("runtime"), dict) else {}
    tier_raw = runtime.get("tier", "script")
    tier = tier_raw.strip().lower() if isinstance(tier_raw, str) else "script"
    required = capabilities.get("required")
    if tier == "script" and isinstance(required, list):
        for name in required:
            if not isinstance(name, str):
                continue
            lowered = name.lower()
            if not (lowered.startswith("storage.") or lowered == "runtime.stable-floor-order"):
                errors.append(
                    "script tier capabilities.required may only contain storage.* or runtime.stable-floor-order: " + name
                )
    return errors


def validate_manifest_contract(manifest):
    """Return contract violations for one manifest object (empty list means valid).

    The executable baseline is tools/pack_event.py (shared with the packaging
    pipeline for manifest/param rules). Contract rules that pack_event does not
    enforce are layered on top: script required-capability restriction, Bool-only
    settings and 64-hex unique legacy fingerprint arrays.
    """
    errors = []
    base = pack_event_errors(manifest)
    if base:
        errors.append("pack_event: " + base)
    if isinstance(manifest, dict):
        errors.extend(capability_rule_errors(manifest))
        errors.extend(settings_rule_errors(manifest))
        errors.extend(legacy_rule_errors(manifest))
        errors.extend(enum_rule_errors(manifest))
    return errors


def _ts_array(text, name):
    match = re.search(rf"export const {name}\b[^=]*=\s*\[(.*?)\]\s*as const", text, re.S)
    if not match:
        raise ValueError(f"studio/shared/spec.ts: {name} array not found")
    return match.group(1)


def _ts_strings(block):
    return re.findall(r"'([^']*)'", block)


def _ts_limit(block, key):
    match = re.search(rf"\b{key}:\s*([^,\n]+)", block)
    if not match:
        raise ValueError(f"studio/shared/spec.ts: SANDBOX_LIMITS.{key} not found")
    expression = match.group(1).strip().replace("_", "")
    product = 1
    for part in expression.split("*"):
        part = part.strip()
        if not part.isdigit():
            raise ValueError(f"studio/shared/spec.ts: unsupported SANDBOX_LIMITS.{key} expression {expression!r}")
        product *= int(part)
    return product


def _core_hashset(text, name):
    match = re.search(rf"\b{name}\s*=\s*new HashSet<string>\([^)]*\)\s*\{{(.*?)\}};", text, re.S)
    if not match:
        raise ValueError(f"Core hash set {name} not found")
    return re.findall(r'"([^"]+)"', match.group(1))


def parity_errors(baseline):
    """Compare frozen constants with the authoritative implementations/spec sources."""
    errors = []

    def check(condition, message):
        if not condition:
            errors.append("source parity: " + message)

    manifest_src = read_text(CORE_MANIFEST)
    choice_src = read_text(CORE_CHOICE)
    spec_src = read_text(SPEC_TS)
    frozen_types = baseline["parameterTypes"]
    reserved = baseline["reservedParams"]
    fields = baseline["fields"]
    bounds = baseline["bounds"]
    choice = baseline["choice"]
    limits = baseline["limits"]

    # --- tools/pack_event.py (executable manifest validator shared with packaging) ---
    check(set(pack_event.PARAM_TYPES) == set(frozen_types["supportedCore"]),
          "pack_event.PARAM_TYPES != parameterTypes.supportedCore")
    check({value.lower() for value in reserved["all"]} ==
          {value.lower() for value in pack_event.RESERVED_PARAMS} | {"__pevuid"},
          "pack_event.RESERVED_PARAMS (+__pevUid) != reservedParams.all")
    check({value.lower() for value in reserved["decorationExtra"]} ==
          {value.lower() for value in pack_event.RESERVED_DECORATION_PARAMS - pack_event.RESERVED_PARAMS},
          "pack_event decoration-reserved extras != reservedParams.decorationExtra")
    check(set(pack_event.NATIVE_DECORATION_TYPES) == set(fields["decoration"]["nativeTypes"]),
          "pack_event.NATIVE_DECORATION_TYPES != decoration.nativeTypes")
    check(set(pack_event.INTEGRAL_BOUND_TYPES) == set(bounds["integralTypes"]),
          "pack_event.INTEGRAL_BOUND_TYPES != bounds.integralTypes")
    check(set(pack_event.SINGLE_BOUND_TYPES) == set(bounds["singleTypes"]),
          "pack_event.SINGLE_BOUND_TYPES != bounds.singleTypes")
    check(pack_event.FLOAT_MAX == limits["floatMax"] == bounds["floatMax"],
          "pack_event.FLOAT_MAX != frozen floatMax")
    check(pack_event.MAX_ENTRIES == limits["maxEntries"], "pack_event.MAX_ENTRIES != limits.maxEntries")
    check(pack_event.MAX_PACKAGE_BYTES == limits["maxPackageMiB"] * pack_event.MIB,
          "pack_event.MAX_PACKAGE_BYTES != limits.maxPackageMiB")
    check(pack_event.MIB == 1024 * 1024, "pack_event.MIB changed")

    # --- src/PEV.Core/Model/EventManifest.cs ---
    core_supported = _core_hashset(manifest_src, "SupportedParamTypes")
    check(set(core_supported) == set(frozen_types["supportedCore"]),
          "EventManifest.SupportedParamTypes != parameterTypes.supportedCore")
    core_reserved = _core_hashset(manifest_src, "ReservedParams")
    check({value.lower() for value in core_reserved} == {value.lower() for value in reserved["all"]},
          "EventManifest.ReservedParams != reservedParams.all")
    check(re.search(r'string\.Equals\(type, "Text", StringComparison\.Ordinal\)\)\s*type = "LongString";', manifest_src) is not None,
          'EventManifest Text -> LongString alias not found')
    integral_match = re.search(r"bool integral = (.*?);", manifest_src)
    single_match = re.search(r"bool single = (.*?);", manifest_src)
    check(integral_match is not None and set(re.findall(r'"([^"]+)"', integral_match.group(1))) == set(bounds["integralTypes"]),
          "EventManifest.ValidateBounds integral types != bounds.integralTypes")
    check(single_match is not None and set(re.findall(r'"([^"]+)"', single_match.group(1))) == set(bounds["singleTypes"]),
          "EventManifest.ValidateBounds single types != bounds.singleTypes")
    check("int.MinValue" in manifest_src and "int.MaxValue" in manifest_src,
          "EventManifest Int32 range constants not found")

    # --- src/PEV.Core/Registry/ChoiceEnumFactory.cs ---
    max_types_match = re.search(r"MaxEnumTypes\s*=\s*(\d+)", choice_src)
    max_options_match = re.search(r"options\.Count\s*<=\s*(\d+)", choice_src)
    key_match = re.search(r'Regex\.IsMatch\(k,\s*@"([^"]+)"\)', choice_src)
    check(max_types_match is not None and int(max_types_match.group(1)) == choice["maxProcessEmittedEnumTypes"],
          "ChoiceEnumFactory.MaxEnumTypes != choice.maxProcessEmittedEnumTypes")
    check(max_options_match is not None and int(max_options_match.group(1)) == choice["maxOptions"],
          "ChoiceEnumFactory max option count != choice.maxOptions")
    if key_match is not None:
        core_pattern = key_match.group(1).replace("\\A", "^").replace("\\z", "$")
        check(core_pattern == choice["keyPattern"], f"ChoiceEnumFactory key regex {core_pattern!r} != {choice['keyPattern']!r}")
    else:
        errors.append("source parity: ChoiceEnumFactory key regex not found")
    check('k != "value__"' in choice_src and choice["forbiddenKeys"] == ["value__"],
          "ChoiceEnumFactory value__ rejection != choice.forbiddenKeys")
    check("options.Count > 0" in choice_src and choice["minOptions"] == 1,
          "ChoiceEnumFactory min option count != choice.minOptions")

    # --- studio/shared/spec.ts ---
    schema_match = re.search(r"export const MANIFEST_SCHEMA\s*=\s*(\d+)", spec_src)
    check(schema_match is not None and int(schema_match.group(1)) == baseline["schema"],
          "spec.ts MANIFEST_SCHEMA != baseline.schema")
    spec_param_types = re.findall(r"\{\s*type:\s*'([^']+)'", _ts_array(spec_src, "PARAM_TYPES"))
    check(spec_param_types == frozen_types["declared"],
          "spec.ts PARAM_TYPES != parameterTypes.declared")
    spec_reserved = _ts_strings(_ts_array(spec_src, "RESERVED_PARAMS"))
    check(set(spec_reserved) == {value.lower() for value in reserved["all"]} or
          {value.lower() for value in spec_reserved} == {value.lower() for value in reserved["all"]},
          "spec.ts RESERVED_PARAMS != reservedParams.all")
    spec_deco_extra = _ts_strings(_ts_array(spec_src, "RESERVED_DECORATION_PARAMS"))
    check({value.lower() for value in spec_deco_extra} ==
          {value.lower() for value in reserved["decorationExtra"]},
          "spec.ts RESERVED_DECORATION_PARAMS extras != reservedParams.decorationExtra")
    spec_categories = _ts_strings(_ts_array(spec_src, "CATEGORIES"))
    check(spec_categories == baseline["categories"], "spec.ts CATEGORIES != baseline.categories")
    spec_passthrough = _ts_strings(_ts_array(spec_src, "DECORATION_PASSTHROUGH_PARAMS"))
    check(spec_passthrough == baseline["decorationPassthroughParams"],
          "spec.ts DECORATION_PASSTHROUGH_PARAMS != baseline.decorationPassthroughParams")
    limits_block_match = re.search(r"export const SANDBOX_LIMITS\s*=\s*\{(.*?)\}\s*as const", spec_src, re.S)
    if limits_block_match is None:
        errors.append("source parity: spec.ts SANDBOX_LIMITS not found")
    else:
        block = limits_block_match.group(1)
        for baseline_key, spec_key in (
            ("maxPackageEntries", "maxPackageEntries"),
            ("maxPackageMiB", "maxPackageMiB"),
            ("maxManifestMiB", "maxManifestMiB"),
            ("maxScriptMiB", "maxScriptMiB"),
            ("maxIconMiB", "maxIconMiB"),
            ("maxAssemblyMiB", "maxAssemblyMiB"),
            ("maxRuntimeDlls", "maxRuntimeDlls"),
        ):
            check(_ts_limit(block, spec_key) == limits[baseline_key],
                  f"spec.ts SANDBOX_LIMITS.{spec_key} != limits.{baseline_key}")
    return errors


def vector_errors(baseline):
    errors = []
    skipped = []
    catalog_available = host_enum_catalog_configured()
    for section in PARAM_VECTOR_SECTIONS:
        data = baseline[section]
        for key, expect_accept in (("validExamples", True), ("invalidExamples", False)):
            for entry in data[key]:
                label = f"{section}/{key}/{entry.get('why', '?')}"
                if entry.get("requiresHostEnumCatalog") and not catalog_available:
                    skipped.append(label)
                    continue
                manifest = manifest_for_param(entry["param"])
                contract = validate_manifest_contract(manifest)
                pack = pack_event_errors(manifest)
                if expect_accept:
                    if contract:
                        errors.append(f"{label}: valid vector rejected by contract validator: {contract}")
                    if pack:
                        errors.append(f"{label}: valid vector rejected by pack_event: {pack}")
                else:
                    if not contract:
                        errors.append(f"{label}: invalid vector accepted by contract validator")
                    if not pack:
                        errors.append(f"{label}: invalid vector accepted by pack_event")
    for case in baseline["validManifests"]:
        label = f"validManifests/{case['id']}"
        contract = validate_manifest_contract(case["manifest"])
        pack = pack_event_errors(case["manifest"])
        if contract:
            errors.append(f"{label}: valid manifest rejected: {contract}")
        if pack:
            errors.append(f"{label}: valid manifest rejected by pack_event: {pack}")
    for case in baseline["invalidManifests"]:
        label = f"invalidManifests/{case['id']}"
        contract = validate_manifest_contract(case["manifest"])
        pack = pack_event_errors(case["manifest"])
        if not contract:
            errors.append(f"{label}: invalid manifest accepted by contract validator")
        expected_pack_reject = case.get("packEventRejects", True)
        if expected_pack_reject and not pack:
            errors.append(f"{label}: invalid manifest unexpectedly accepted by pack_event")
        if not expected_pack_reject and pack:
            errors.append(f"{label}: baseline expects pack_event to accept this documented gap, but it rejected: {pack}")
    return errors, skipped


def official_manifest_errors():
    errors = []
    for manifest_path in sorted(EVENTS_DIR.glob("*.event/manifest.json")):
        manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
        violations = validate_manifest_contract(manifest)
        if violations:
            errors.append("official manifest " + manifest_path.parent.name + " violates schema 2 contract: " + "; ".join(violations))
    return errors


def run_checks(baseline_path=BASELINE):
    baseline = json.loads(Path(baseline_path).read_text(encoding="utf-8"))
    errors = []
    errors.extend(parity_errors(baseline))
    vector_errors_found, skipped = vector_errors(baseline)
    errors.extend(vector_errors_found)
    errors.extend(official_manifest_errors())
    return errors, skipped


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, default=BASELINE)
    args = parser.parse_args()
    try:
        errors, skipped = run_checks(args.baseline)
    except (OSError, ValueError, KeyError) as exc:
        print(f"manifest contract check failed to run: {exc}", file=sys.stderr)
        return 1
    if errors:
        for error in errors:
            print("MANIFEST CONTRACT: " + error, file=sys.stderr)
        return 1
    baseline = json.loads(args.baseline.read_text(encoding="utf-8"))
    vector_count = sum(len(baseline[section][kind]) for section in PARAM_VECTOR_SECTIONS
                       for kind in ("validExamples", "invalidExamples"))
    vector_count += len(baseline["validManifests"]) + len(baseline["invalidManifests"])
    catalog_note = "host enum catalog: local" if host_enum_catalog_configured() else "host enum catalog: not configured"
    skip_note = f", {len(skipped)} catalog-dependent enum-member vectors skipped" if skipped else ""
    print(f"PEV manifest schema 2 contract OK ({vector_count} frozen vectors{skip_note}, "
          f"{len(list(EVENTS_DIR.glob('*.event/manifest.json')))} official manifests, {catalog_note}; source parity verified)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
