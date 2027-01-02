#!/usr/bin/env python3
"""Self-tests for the manifest and storage machine-freeze checks.

Run: python -B tools/test_manifest_storage.py
"""
import copy
import json
import os
import tempfile
import unittest
from pathlib import Path

import check_manifest_contract as manifest_check
import check_storage_contract as storage_check
import pack_event


class ManifestContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.baseline = json.loads(manifest_check.BASELINE.read_text(encoding="utf-8"))

    def setUp(self):
        self._previous_override = pack_event.set_host_enums_path(None)
        self._previous_env = os.environ.pop("PEV_HOST_ENUMS_PATH", None)

    def tearDown(self):
        pack_event.set_host_enums_path(self._previous_override)
        if self._previous_env is not None:
            os.environ["PEV_HOST_ENUMS_PATH"] = self._previous_env

    def test_run_checks_passes_without_local_enum_catalog(self):
        errors, skipped = manifest_check.run_checks()
        self.assertEqual(errors, [])
        self.assertEqual(len(skipped), 5)

    def test_run_checks_passes_with_explicit_local_enum_catalog(self):
        catalog = {
            "format": "pev-host-enums-v1",
            "source": {"enumCount": 1, "assembliesScanned": 1},
            "enums": {"DOTween:DG.Tweening.Ease": {"name": "Ease", "members": {"OutQuad": "2", "InQuad": "1"}}},
        }
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "host-enums.json"
            path.write_text(json.dumps(catalog), encoding="utf-8")
            pack_event.set_host_enums_path(str(path))
            errors, skipped = manifest_check.vector_errors(self.baseline)
            self.assertEqual(errors, [])
            self.assertEqual(skipped, [])
            self.assertEqual(manifest_check.official_manifest_errors(), [])

    def test_valid_and_invalid_manifest_examples(self):
        for case in self.baseline["validManifests"]:
            with self.subTest(case=case["id"]):
                self.assertEqual(manifest_check.validate_manifest_contract(case["manifest"]), [])
                self.assertIsNone(manifest_check.pack_event_errors(case["manifest"]))
        for case in self.baseline["invalidManifests"]:
            with self.subTest(case=case["id"]):
                self.assertTrue(manifest_check.validate_manifest_contract(case["manifest"]))

    def test_param_vectors_are_executable(self):
        valid = manifest_check.manifest_for_param({"name": "v", "type": "Float", "default": 1.5,
                                                   "min": 0, "max": 10})
        self.assertEqual(manifest_check.validate_manifest_contract(valid), [])
        invalid = manifest_check.manifest_for_param({"name": "v", "type": "Float", "default": "abc"})
        self.assertTrue(manifest_check.validate_manifest_contract(invalid))
        choice_bad = manifest_check.manifest_for_param({"name": "mode", "type": "Choice", "default": "a",
                                                       "options": ["A", "B"]})
        self.assertTrue(manifest_check.validate_manifest_contract(choice_bad))
        choice_ok = manifest_check.manifest_for_param({"name": "mode", "type": "Choice", "default": "A",
                                                      "options": ["A", "B"]})
        self.assertEqual(manifest_check.validate_manifest_contract(choice_ok), [])
        bounds_bad = manifest_check.manifest_for_param({"name": "v", "type": "Bool", "default": True, "max": 1})
        self.assertTrue(manifest_check.validate_manifest_contract(bounds_bad))
        enum_shape_bad = manifest_check.manifest_for_param({"name": "v", "type": "Enum:Ease", "default": 1.5})
        self.assertTrue(manifest_check.validate_manifest_contract(enum_shape_bad))
        enum_shape_ok = manifest_check.manifest_for_param({"name": "v", "type": "Enum:Ease", "default": "OutQuad"})
        self.assertEqual(manifest_check.validate_manifest_contract(enum_shape_ok), [])

    def test_tampered_valid_vector_is_detected(self):
        tampered = copy.deepcopy(self.baseline)
        tampered["defaults"]["validExamples"][0]["param"]["default"] = "not-a-number"
        errors, _skipped = manifest_check.vector_errors(tampered)
        self.assertTrue(errors)

    def test_tampered_frozen_constant_is_detected_by_source_parity(self):
        tampered = copy.deepcopy(self.baseline)
        tampered["choice"]["keyPattern"] = "^[A-Za-z0-9_]+$"
        errors = manifest_check.parity_errors(tampered)
        self.assertTrue(any("ChoiceEnumFactory key regex" in error for error in errors), errors)
        tampered = copy.deepcopy(self.baseline)
        tampered["limits"]["maxRuntimeDlls"] = 32
        errors = manifest_check.parity_errors(tampered)
        self.assertTrue(any("maxRuntimeDlls" in error for error in errors), errors)
        tampered = copy.deepcopy(self.baseline)
        tampered["parameterTypes"]["declared"].remove("File")
        errors = manifest_check.parity_errors(tampered)
        self.assertTrue(errors)


class StorageContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.baseline = json.loads(storage_check.BASELINE.read_text(encoding="utf-8"))

    def test_run_checks_passes(self):
        self.assertEqual(storage_check.run_checks(), [])

    def test_action_envelope_roundtrip(self):
        data, error = storage_check.parse_body('{"id":"pev.pulse","uid":"u-1","p":{"duration":4,"cycles":2}}')
        self.assertIsNone(error)
        self.assertEqual(data.id, "pev.pulse")
        self.assertEqual(data.version, "2.0.0")
        self.assertEqual(data.uid, "u-1")
        self.assertEqual(storage_check.to_payload(data),
                         '{"id":"pev.pulse","uid":"u-1","p":{"duration":4,"cycles":2}}')
        self.assertTrue(storage_check.is_pev_comment('@PEV2 {"id":"pev.pulse","uid":"u-1"}'))
        self.assertFalse(storage_check.is_pev_comment("@PEV2 plain note"))
        self.assertFalse(storage_check.is_pev_comment('@PEV2x {"id":"pev.pulse","uid":"u-1"}'))
        self.assertIsNone(storage_check.parse_body('{"id":"x","uid":"u","p":{"a":1,"a":2}}')[0])

    def test_pev3_base64url_and_tag_rules(self):
        payload = '{"id":"pev.pulse","v":"2.0.0","uid":"uid-0001","pkg":"pev.pulse","p":{"cycles":2,"duration":4}}'
        token = "pev3:" + storage_check.encode_base64url(payload)
        self.assertNotIn("=", token)
        self.assertNotIn("+", token)
        self.assertNotIn("/", token)
        decoded, error = storage_check.try_decode_base64url(token[len("pev3:"):])
        self.assertIsNone(error)
        self.assertEqual(decoded, payload)
        is_carrier, user_tag, data, error, parsed_token = storage_check._split_tag("玩家 标签 " + token)
        self.assertTrue(is_carrier)
        self.assertEqual(user_tag, "玩家 标签")
        self.assertEqual(data.uid, "uid-0001")
        self.assertIsNone(error)
        self.assertEqual(parsed_token, token)
        self.assertEqual(storage_check.strip_tag_payload("玩家 标签 " + token), "玩家 标签")
        self.assertEqual(storage_check.compose_serialized_tag("玩家 标签 ", token), "玩家 标签 " + token)
        self.assertEqual(storage_check.compose_serialized_tag("", token), token)
        self.assertIsNone(storage_check.try_decode_base64url("ab+c")[0])
        self.assertIsNone(storage_check.try_decode_base64url("a")[0])

    def test_legacy_pair_and_v3_precedence(self):
        payload = '{"id":"pev.video","v":"2.0.0","uid":"legacy-0001","pkg":"pev.video","p":{"mode":"Fit"}}'
        data, error = storage_check.read_fields("AddDecoration", "old user", "pev/pev.video", "pev2:" + payload)
        self.assertIsNotNone(data)
        self.assertIsNone(error)
        self.assertFalse(data.is_placeholder)
        self.assertEqual(data.uid, "legacy-0001")
        self.assertEqual(storage_check.pack_data(data), "pev3:" + storage_check.encode_base64url(payload))
        mismatch, error = storage_check.read_fields("AddDecoration", "x", "pev/other.event", "pev2:" + payload)
        self.assertTrue(mismatch.is_placeholder)
        self.assertIn("does not match", error)
        self.assertIsNone(storage_check.read_fields("AddText", "", "pev/pev.video", "pev2:" + payload)[0])
        token = "pev3:" + storage_check.encode_base64url(payload)
        by_tag, error = storage_check.read_fields("AddDecoration", token, "pev/pev.video", "pev2:" + payload)
        self.assertIsNone(error)
        self.assertEqual(by_tag.uid, "legacy-0001")
        self.assertIsNone(by_tag.decoration_image)

    def test_uid_policy(self):
        counter = [0]

        def new_uid():
            counter[0] += 1
            return f"{counter[0]:032x}"

        rows = [{"uid": "same", "pendingCopy": True, "hasCopyUid": True}, {"uid": "same"}]
        actual = storage_check.ensure_unique_identities(rows, new_uid)
        self.assertEqual(actual[1], "same")
        self.assertNotEqual(actual[0], "same")
        self.assertRegex(actual[0], r"^[0-9a-f]{32}$")
        actual = storage_check.ensure_unique_identities([{"uid": "Abc"}, {"uid": "abc"}], new_uid)
        self.assertEqual(actual, ["Abc", "abc"])

    def test_tampered_golden_vector_is_detected(self):
        tampered = copy.deepcopy(self.baseline)
        tampered["vectors"]["pev3Tag"][0]["serializedTag"] = "wrong"
        self.assertTrue(storage_check.verify_vectors(tampered))
        tampered = copy.deepcopy(self.baseline)
        tampered["vectors"]["base64url"]["valid"][0]["encoded"] = "wrong"
        self.assertTrue(storage_check.verify_vectors(tampered))
        tampered = copy.deepcopy(self.baseline)
        tampered["vectors"]["uid"][0]["expected"] = ["dup", "dup", "<new>", "<new>"]
        self.assertTrue(storage_check.verify_vectors(tampered))

    def test_tampered_constant_is_detected_by_core_parity(self):
        tampered = copy.deepcopy(self.baseline)
        tampered["constants"]["pev3Prefix"] = "pev4:"
        errors = storage_check.core_parity_errors(tampered)
        self.assertTrue(any("pev3Prefix" in error or "PayloadPrefix" in error for error in errors), errors)
        tampered = copy.deepcopy(self.baseline)
        tampered["constants"]["generatedUidPattern"] = "^[0-9A-F]{32}$"
        errors = storage_check.core_parity_errors(tampered)
        self.assertTrue(errors)


if __name__ == "__main__":
    unittest.main(verbosity=2)
