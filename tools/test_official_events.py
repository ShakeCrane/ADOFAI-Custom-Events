#!/usr/bin/env python3
"""Self-tests for the official-event compatibility gate and legacy fingerprint ledger.

Run: python -B tools/test_official_events.py
"""
import copy
import json
import unittest
from pathlib import Path

import check_official_events as gate

REPO = Path(__file__).resolve().parent.parent


def fresh():
    baseline = json.loads(gate.BASELINE.read_text(encoding="utf-8"))
    current = gate.load_packages()
    return baseline, current


def setting(name="enabled", default=True):
    return {"name": name, "type": "Bool", "default": default}


def event(event_id="pev.contract.extra", kind="action", allow_first_floor=True):
    return {
        "id": event_id,
        "kind": kind,
        "allowFirstFloor": allow_first_floor,
        "params": [{"name": "value", "type": "Float", "default": 1}],
    }


class OfficialEventsGateTests(unittest.TestCase):
    def assertRegression(self, baseline, current, needle=None):
        errors, additions = gate.compare(baseline, current)
        self.assertTrue(errors, "expected a regression")
        if needle is not None:
            self.assertTrue(any(needle in error for error in errors), errors)
        return errors, additions

    def assertAdditive(self, baseline, current, needle=None):
        errors, additions = gate.compare(baseline, current)
        self.assertEqual(errors, [], "expected only additive changes")
        self.assertTrue(additions, "expected the additive change to be counted")
        if needle is not None:
            self.assertTrue(any(needle in addition for addition in additions), additions)
        return errors, additions

    def test_current_tree_passes_with_zero_additions(self):
        baseline, current = fresh()
        errors, additions = gate.compare(baseline, current)
        self.assertEqual(errors, [])
        self.assertEqual(additions, [])
        _ledger, allowed = gate.load_ledger()
        ledger_errors = []
        gate.validate_manifest_fingerprints(current, allowed, ledger_errors, "manifest")
        self.assertEqual(ledger_errors, [])

    def test_settings_append_is_additive_not_rejected(self):
        baseline, current = fresh()
        current["pev.camera-warp"]["settings"].append(setting())
        self.assertAdditive(baseline, current, "pev.camera-warp/settings/enabled")

    def test_compare_list_append_vs_removal_reorder_and_change(self):
        old = [setting("a", True), setting("b", False)]
        errors = []
        additions = []
        gate.compare_list("s", old, old + [setting("c", True)], errors, allow_append=True, additions=additions)
        self.assertEqual(errors, [])
        self.assertEqual(additions, ["s/c: new entry"])

        errors = []
        gate.compare_list("s", old, [setting("a", True)], errors, allow_append=True)
        self.assertIn("s/b: removed", errors)

        errors = []
        gate.compare_list("s", old, [setting("b", False), setting("a", True)], errors, allow_append=True)
        self.assertTrue(any("order" in error for error in errors), errors)

        errors = []
        gate.compare_list("s", old, [setting("a", False), setting("b", False)], errors, allow_append=True)
        self.assertIn("s/a: changed", errors)

        errors = []
        gate.compare_list("s", old, [setting("a", True), setting("x", True), setting("b", False)], errors, allow_append=True)
        self.assertTrue(any("before existing" in error for error in errors), errors)

    def test_settings_remove_change_reorder_rejected(self):
        baseline, current = fresh()
        current["pev.noise-field"]["settings"].clear()
        self.assertRegression(baseline, current, "settings/captureScene: removed")

        baseline, current = fresh()
        current["pev.noise-field"]["settings"][0]["default"] = False
        self.assertRegression(baseline, current, "settings/captureScene: changed")

        baseline, current = fresh()
        package_old = copy.deepcopy(baseline["packages"]["pev.camera-warp"])
        package_new = copy.deepcopy(current["pev.camera-warp"])
        package_old["settings"] = [setting("a"), setting("b")]
        package_new["settings"] = [setting("b"), setting("a")]
        baseline["packages"]["pev.camera-warp"] = package_old
        current["pev.camera-warp"] = package_new
        self.assertRegression(baseline, current, "settings: existing order changed")

    def test_param_append_is_additive(self):
        baseline, current = fresh()
        current["pev.camera-warp"]["events"][0]["params"].append(
            {"name": "extraAmount", "type": "Float", "default": 1}
        )
        self.assertAdditive(baseline, current, "extraAmount: new parameter")

    def test_params_removed_changed_or_reordered_rejected(self):
        baseline, current = fresh()
        current["pev.camera-warp"]["events"][0]["params"].pop()
        self.assertRegression(baseline, current, "removed")

        baseline, current = fresh()
        concrete = next(p for p in current["pev.color-grading"]["events"][0]["params"] if p["name"] == "mode")
        concrete["options"].reverse()
        self.assertRegression(baseline, current, "options: existing options changed or reordered")

        baseline, current = fresh()
        current["pev.camera-warp"]["events"][0]["params"][0]["default"] = 0.9
        self.assertRegression(baseline, current, "default: 0.8 -> 0.9")

        baseline, current = fresh()
        params = current["pev.camera-warp"]["events"][0]["params"]
        params[0], params[1] = params[1], params[0]
        self.assertRegression(baseline, current, "existing parameter order changed")

        baseline, current = fresh()
        params = current["pev.camera-warp"]["events"][0]["params"]
        params.insert(0, {"name": "inserted", "type": "Float", "default": 1})
        self.assertRegression(baseline, current, "inserted before existing")

    def test_choice_append_option_is_additive_and_existing_options_frozen(self):
        baseline, current = fresh()
        concrete = next(p for p in current["pev.color-grading"]["events"][0]["params"] if p["name"] == "mode")
        concrete["options"].append("Add")
        self.assertAdditive(baseline, current, "mode/options: +1")

        baseline, current = fresh()
        concrete = next(p for p in current["pev.color-grading"]["events"][0]["params"] if p["name"] == "mode")
        concrete["options"][0] = "Changed"
        self.assertRegression(baseline, current, "options: existing options changed or reordered")

        baseline, current = fresh()
        concrete = next(p for p in current["pev.camera-warp"]["events"][0]["params"] if p["name"] == "strength")
        concrete["options"] = ["A"]
        self.assertRegression(baseline, current, "added options to a non-Choice parameter")

    def test_event_order_and_allow_first_floor_are_frozen(self):
        baseline, current = fresh()
        events = current["pev.noise-field"]["events"]
        events[0], events[1] = events[1], events[0]
        self.assertRegression(baseline, current, "event order changed")

        baseline, current = fresh()
        current["pev.camera-warp"]["events"][0]["allowFirstFloor"] = False
        self.assertRegression(baseline, current, "allowFirstFloor: True -> False")

        baseline, current = fresh()
        current["pev.camera-warp"]["events"][0]["kind"] = "decoration"
        self.assertRegression(baseline, current, "kind: 'action' -> 'decoration'")

    def test_new_event_appended_is_additive(self):
        baseline, current = fresh()
        current["pev.noise-field"]["events"].append(event())
        self.assertAdditive(baseline, current, "pev.contract.extra: new event")

        baseline, current = fresh()
        current["pev.noise-field"]["events"].insert(0, event())
        self.assertRegression(baseline, current, "event order changed")

        baseline, current = fresh()
        current["pev.noise-field"]["events"].pop(0)
        self.assertRegression(baseline, current, "event removed")

    def test_external_dependencies_are_frozen(self):
        baseline, current = fresh()
        current["pev.video"]["references"].append("Reference:Fake.NewDependency")
        self.assertRegression(baseline, current, "new external dependency Reference:Fake.NewDependency")

        baseline, current = fresh()
        current["pev.video"]["references"].pop(0)
        self.assertRegression(baseline, current, "references: removed")

    def test_hide_native_may_shrink_but_never_grow(self):
        baseline, current = fresh()
        current["pev.video"]["events"][0]["decoration"]["hideNative"].pop()
        errors, _additions = gate.compare(baseline, current)
        self.assertEqual(errors, [])

        baseline, current = fresh()
        current["pev.video"]["events"][0]["decoration"]["hideNative"].append("blendMode")
        self.assertRegression(baseline, current, "hideNative: may only shrink")

    def test_runtime_entry_points_and_tier_are_frozen(self):
        baseline, current = fresh()
        current["pev.camera-warp"]["runtime"]["script"] = "script/other.js"
        self.assertRegression(baseline, current, "runtime/script")

        baseline, current = fresh()
        current["pev.video"]["runtime"]["assembly"] = "runtime/Other.Module.dll"
        self.assertRegression(baseline, current, "runtime/assembly")

        baseline, current = fresh()
        current["pev.video"]["runtime"]["entryType"] = "Other.Module"
        self.assertRegression(baseline, current, "runtime/entryType")

        baseline, current = fresh()
        current["pev.camera-warp"]["tier"] = "native"
        self.assertRegression(baseline, current, "tier")

    def test_capabilities_remove_or_change_rejected_append_allowed(self):
        baseline, current = fresh()
        current["pev.camera-warp"]["capabilities"]["optional"].append("control.arbitrator")
        self.assertAdditive(baseline, current, "capabilities/optional: +control.arbitrator")

        baseline, current = fresh()
        baseline["packages"]["pev.camera-warp"]["capabilities"]["required"] = ["storage.v2"]
        current["pev.camera-warp"]["capabilities"]["required"] = []
        self.assertRegression(baseline, current, "capabilities/required: removed storage.v2")

        baseline, current = fresh()
        baseline["packages"]["pev.camera-warp"]["capabilities"]["optional"] = ["camera.pass-stages"]
        self.assertRegression(baseline, current, "capabilities/optional: removed camera.pass-stages")

    def test_package_and_events_additive(self):
        baseline, current = fresh()
        current["pev.contract.new"] = copy.deepcopy(current["pev.pulse"])
        self.assertAdditive(baseline, current, "pev.contract.new: new package")

        baseline, current = fresh()
        del current["pev.pulse"]
        self.assertRegression(baseline, current, "pev.pulse: package removed")

    def test_legacy_lists_still_append_only(self):
        baseline, current = fresh()
        current["pev.pulse"]["legacyContentSha256V1"].pop()
        self.assertRegression(baseline, current, "removed fingerprints")

        baseline, current = fresh()
        ledger, allowed = gate.load_ledger()
        rc1 = next(s for s in ledger["sources"] if s["id"] == "v3.0.0-rc.1")
        rc1_pulse = next(p for p in rc1["packages"] if p["packageId"] == "pev.pulse")
        current["pev.pulse"]["legacyContentSha256V1"].append(rc1_pulse["contentSha256V1"])
        errors, additions = gate.compare(baseline, current)
        self.assertEqual(errors, [])
        self.assertTrue(additions)
        ledger_errors = []
        gate.validate_manifest_fingerprints(current, allowed, ledger_errors, "manifest")
        self.assertTrue(any("not backed by a legacyEligible" in error for error in ledger_errors), ledger_errors)


class LegacyLedgerTests(unittest.TestCase):
    def setUp(self):
        self.ledger, self.allowed = gate.load_ledger()
        self.baseline, self.current = fresh()

    def test_ledger_contains_every_historical_source(self):
        ids = [source["id"] for source in self.ledger["sources"]]
        self.assertEqual(ids, ["release-2.0.0", "release-2.1.0", "v3.0.0-rc.1",
                               "release-3.0.0-20261231", "release-3.0.0-20270102",
                               "release-3.0.0"])
        by_id = {source["id"]: source for source in self.ledger["sources"]}
        self.assertEqual(len(by_id["release-2.0.0"]["packages"]), 7)
        self.assertEqual(len(by_id["release-2.1.0"]["packages"]), 7)
        self.assertEqual(len(by_id["v3.0.0-rc.1"]["packages"]), 7)
        self.assertEqual(len(by_id["release-3.0.0-20261231"]["packages"]), 7)
        self.assertEqual(len(by_id["release-3.0.0-20270102"]["packages"]), 2)
        self.assertTrue(by_id["release-3.0.0-20270102"]["legacyEligible"])
        for entry in by_id["release-3.0.0-20270102"]["packages"]:
            self.assertEqual(entry["packageId"], "pev.noise-field")
            self.assertIn(entry["contentSha256V1"], (
                "3ED992FD212B1B89B03DB7BF647E45F2A1A54156A71C0EC4B6792029C42BEB33",
                "9EC51B0A1BCB0C361868D9C70BF585133AAF8092D13830A1367B56563D710EBB"))
        self.assertEqual(len(by_id["release-3.0.0"]["packages"]), 7)
        for source in self.ledger["sources"]:
            for entry in source["packages"]:
                for key in ("assetPath", "assetSha256", "manifestSha256", "contentSha256V1"):
                    self.assertTrue(entry[key], (source["id"], entry["asset"], key))
                self.assertRegex(entry["assetSha256"], r"^[0-9A-F]{64}$")
                self.assertRegex(entry["manifestSha256"], r"^[0-9A-F]{64}$")
                self.assertRegex(entry["contentSha256V1"], r"^[0-9A-F]{64}$")
                if entry["tier"] == "native":
                    self.assertRegex(entry["assemblySha256"] or "", r"^[0-9A-F]{64}$")
                else:
                    self.assertIsNone(entry["assemblySha256"])

    def test_current_manifests_only_reference_verified_history(self):
        errors = []
        gate.validate_manifest_fingerprints(self.current, self.allowed, errors, "manifest")
        self.assertEqual(errors, [])
        # Current manifests intentionally do not list rc.1 fingerprints (rc.1 compatibility WIP stays withdrawn).
        rc1 = next(s for s in self.ledger["sources"] if s["id"] == "v3.0.0-rc.1")
        rc1_content = {entry["contentSha256V1"] for entry in rc1["packages"]}
        for package in self.current.values():
            for value in package["legacyContentSha256V1"]:
                self.assertNotIn(value, rc1_content)

    def test_forged_fingerprint_rejected(self):
        current = copy.deepcopy(self.current)
        forged = "A" * 64
        current["pev.pulse"]["legacyContentSha256V1"].append(forged)
        errors = []
        gate.validate_manifest_fingerprints(current, self.allowed, errors, "manifest")
        self.assertTrue(any(forged in error and "not backed" in error for error in errors), errors)

    def test_forged_assembly_fingerprint_rejected(self):
        current = copy.deepcopy(self.current)
        forged = "B" * 64
        current["pev.video"]["legacyAssemblySha256V1"].append(forged)
        errors = []
        gate.validate_manifest_fingerprints(current, self.allowed, errors, "manifest")
        self.assertTrue(any(forged in error for error in errors), errors)

    def test_fingerprint_from_other_package_rejected(self):
        current = copy.deepcopy(self.current)
        other = self.allowed["pev.pulse"]["content"]
        foreign = sorted(other)[0]
        current["pev.camera-warp"]["legacyContentSha256V1"].append(foreign)
        errors = []
        gate.validate_manifest_fingerprints(current, self.allowed, errors, "manifest")
        self.assertTrue(any(foreign in error for error in errors), errors)

    def test_current_candidate_fingerprint_not_legacy_eligible(self):
        current = copy.deepcopy(self.current)
        candidate = next(s for s in self.ledger["sources"] if s["id"] == "release-3.0.0")
        candidate_pulse = next(p for p in candidate["packages"] if p["packageId"] == "pev.pulse")
        current["pev.pulse"]["legacyContentSha256V1"].append(candidate_pulse["contentSha256V1"])
        errors = []
        gate.validate_manifest_fingerprints(current, self.allowed, errors, "manifest")
        self.assertTrue(any(candidate_pulse["contentSha256V1"] in error for error in errors), errors)

    def test_malformed_fingerprint_rejected(self):
        current = copy.deepcopy(self.current)
        current["pev.pulse"]["legacyContentSha256V1"].append("NOT-A-HASH")
        errors = []
        gate.validate_manifest_fingerprints(current, self.allowed, errors, "manifest")
        self.assertTrue(any("not a 64-hex" in error for error in errors), errors)

    def test_ledger_rejects_missing_or_incomplete_entries(self):
        broken = copy.deepcopy(self.ledger)
        broken["sources"][0]["packages"][0]["assetSha256"] = "short"
        with self.assertRaises(ValueError):
            gate._validate_ledger_data(broken)

    def test_available_real_assets_match_ledger(self):
        problems, checked, missing = gate.verify_ledger_sources(self.ledger, require_all=False)
        if checked == 0:
            self.skipTest("historical release assets are not present in a clean checkout")
        self.assertEqual(problems, [])
        self.assertGreaterEqual(checked, 28)  # four repo source trees; rc.1 only when %TEMP% assets exist
        for source_id in missing:
            self.assertEqual(source_id, "v3.0.0-rc.1")

    def test_tampered_ledger_entry_detected(self):
        tampered = copy.deepcopy(self.ledger)
        entry = tampered["sources"][0]["packages"][0]
        entry["contentSha256V1"] = "C" * 64
        problems, _checked, _missing = gate.verify_ledger_sources(tampered, require_all=False)
        if _checked == 0:
            self.skipTest("historical release assets are not present in a clean checkout")
        self.assertTrue(any("contentSha256V1" in problem for problem in problems), problems)

    def test_unverified_claims_are_recorded_but_never_allowed(self):
        data = copy.deepcopy(self.ledger)
        forged = "D" * 64
        data["unverified"].append({
            "packageId": "pev.pulse",
            "kind": "content",
            "fingerprint": forged,
            "reason": "asset unavailable; claim could not be recomputed",
        })
        allowed = gate._validate_ledger_data(data)
        self.assertNotIn(forged, allowed["pev.pulse"]["content"])
        current = copy.deepcopy(self.current)
        current["pev.pulse"]["legacyContentSha256V1"].append(forged)
        errors = []
        gate.validate_manifest_fingerprints(current, allowed, errors, "manifest")
        self.assertTrue(any(forged in error for error in errors), errors)
        broken = copy.deepcopy(data)
        broken["unverified"][0].pop("reason")
        with self.assertRaises(ValueError):
            gate._validate_ledger_data(broken)


if __name__ == "__main__":
    unittest.main(verbosity=2)
