#!/usr/bin/env python3
"""Automated unit, packaging, and micro-core purity checks for PEV 2.0."""

import json
import os
import re
import tempfile
import unittest
from pathlib import Path

import pack_event

REPO = Path(__file__).resolve().parent.parent
FORBIDDEN_WORDS = re.compile(
    r"\b(noise|noisefield|video|ffmpeg|colorgrading|screeneffect|lut|curve|blackhole|pixelkernel|vectorcompute)\b",
    re.IGNORECASE,
)


class V2PurityAndPackagingTests(unittest.TestCase):
    def test_contracts_and_core_contain_zero_business_terms(self):
        hits = []
        for rel in ("src/PEV.Contracts", "src/PEV.Core"):
            base = REPO / rel
            for cs in sorted(base.rglob("*.cs")):
                parts = {p.lower() for p in cs.parts}
                if parts & {"obj", "bin", "diagnostics"}:
                    continue
                text = cs.read_text(encoding="utf-8-sig")
                for idx, line in enumerate(text.splitlines(), 1):
                    if FORBIDDEN_WORDS.search(line):
                        hits.append(f"{cs.relative_to(REPO)}:{idx}: {line.strip()}")
        self.assertEqual(hits, [], "Business terms leaked into micro-core:\n" + "\n".join(hits))

    def test_all_7_sample_events_validate_cleanly(self):
        expected = {
            "CameraWarp.event": "script",
            "ScreenShake.event": "script",
            "Pulse.event": "script",
            "BlackHole.event": "native",
            "ColorGrading.event": "native",
            "Video.event": "native",
            "NoiseField.event": "native",
        }
        for name, expected_tier in expected.items():
            src = REPO / "src" / "Events" / name
            manifest, files, sha = pack_event.validate_package(str(src))
            self.assertEqual(manifest["schema"], 2)
            self.assertEqual(manifest["runtime"]["tier"], expected_tier)
            if expected_tier == "native":
                self.assertEqual(len(sha), 64)
            else:
                self.assertEqual(sha, "")
            self.assertTrue((REPO / "template-events" / name).is_file())

    def test_rejects_non_empty_default_tag(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)
            (p / "script").mkdir()
            (p / "script" / "main.js").write_text("", encoding="utf-8")
            (p / "manifest.json").write_text(json.dumps({
                "schema": 2,
                "id": "test.bad",
                "version": "1.0.0",
                "kind": "decoration",
                "decoration": {"defaultTag": "leak"},
                "runtime": {"tier": "script", "script": "script/main.js"},
            }), encoding="utf-8")
            with self.assertRaises(ValueError):
                pack_event.validate_package(str(p))

    def test_rejects_legacy_schema_1(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)
            (p / "manifest.json").write_text(json.dumps({
                "schema": 1,
                "id": "test.old",
                "version": "1.0.0",
                "runtime": {"tier": "script", "script": "script/main.js"},
            }), encoding="utf-8")
            with self.assertRaises(ValueError):
                pack_event.validate_package(str(p))

    def test_rejects_missing_native_assembly(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)
            (p / "manifest.json").write_text(json.dumps({
                "schema": 2,
                "id": "test.missingdll",
                "version": "1.0.0",
                "runtime": {
                    "tier": "native",
                    "assembly": "runtime/Missing.dll",
                    "entryType": "Test.Mod",
                },
            }), encoding="utf-8")
            with self.assertRaises(ValueError):
                pack_event.validate_package(str(p))

    def test_rejects_duplicate_params_and_reserved_decoration_fields(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)
            (p / "script").mkdir()
            (p / "script" / "main.js").write_text("", encoding="utf-8")
            (p / "manifest.json").write_text(json.dumps({
                "schema": 2,
                "id": "test.dup",
                "version": "1.0.0",
                "runtime": {"tier": "script", "script": "script/main.js"},
                "params": [{"name": "same", "type": "Int"}, {"name": "same", "type": "String"}],
            }), encoding="utf-8")
            with self.assertRaises(ValueError):
                pack_event.validate_package(str(p))

            (p / "manifest.json").write_text(json.dumps({
                "schema": 2,
                "id": "test.reserved",
                "version": "1.0.0",
                "kind": "decoration",
                "runtime": {"tier": "script", "script": "script/main.js"},
                "params": [{"name": "maskingTarget", "type": "String"}],
            }), encoding="utf-8")
            with self.assertRaises(ValueError):
                pack_event.validate_package(str(p))


if __name__ == "__main__":
    unittest.main(verbosity=2)
