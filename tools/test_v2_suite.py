#!/usr/bin/env python3
"""Automated unit, packaging, and micro-core purity checks for PEV 2.0."""

import base64
import json
import re
import tempfile
import unittest
import zipfile
from pathlib import Path

import check_contracts_abi
import pack_event

REPO = Path(__file__).resolve().parent.parent
FORBIDDEN_WORDS = re.compile(
    r"\b(noise|noisefield|video|ffmpeg|colorgrading|screeneffect|lut|curve|blackhole|pixelkernel|vectorcompute)\b",
    re.IGNORECASE,
)


class V2PurityAndPackagingTests(unittest.TestCase):
    def test_shared_v2_and_content_fingerprints(self):
        vector = json.loads((REPO / "tools/abi/package-vector.json").read_text(encoding="utf-8"))
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "src"
            dst = Path(td) / "package.event"
            for name, data in vector["entriesBase64"].items():
                target = src / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(base64.b64decode(data, validate=True))
            self.assertEqual(pack_event.pack(src, dst), vector["sha256"])
            with zipfile.ZipFile(dst) as archive:
                self.assertEqual(set(archive.namelist()), set(vector["entriesBase64"]))
                self.assertEqual(pack_event.content_sha256_v1(archive.namelist(), archive.read),
                                 vector["contentSha256V1"])
            (src / "assets/图.txt").write_bytes(b"changed")
            self.assertEqual(pack_event.pack(src, dst), vector["sha256"])
            with zipfile.ZipFile(dst) as archive:
                self.assertNotEqual(pack_event.content_sha256_v1(archive.namelist(), archive.read),
                                    vector["contentSha256V1"])

    def test_pack_rejects_bad_paths_and_keeps_previous_build(self):
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "src"
            (src / "script").mkdir(parents=True)
            (src / "script/main.js").write_bytes(b"")
            dst = Path(td) / "out.event"
            dst.write_bytes(b"last good build")
            for path in ("/script/main.js", r"\script\main.js", r"\\server\share\a.js", r"C:\a.js",
                         "../main.js", "script//main.js", "./a.js", "aux.txt", "dir/COM1", "a.",
                         "dir /x", "file:stream", "a" * 256, "a/" * 64 + "b"):
                with self.subTest(path=path):
                    with self.assertRaises(ValueError):
                        pack_event.norm_rel(path)
                    (src / "manifest.json").write_text(json.dumps({
                        "schema": 2, "id": "test.paths", "version": "1",
                        "runtime": {"tier": "script", "script": path},
                    }), encoding="utf-8")
                    with self.assertRaises(ValueError):
                        pack_event.pack(src, dst)
                    self.assertEqual(dst.read_bytes(), b"last good build")

    def test_capability_contract_and_duplicate_json_keys(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            (root / "main.js").write_bytes(b"")
            path = root / "manifest.json"
            manifest = {"schema": 2, "version": "1", "id": "test.caps", "runtime": {"script": "main.js"}}
            path.write_text('{"schema":2,' + json.dumps(manifest)[1:], encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "duplicate JSON"):
                pack_event.validate_package(root)
            for caps in ({"required": ["a"], "optional": ["A"]}, {"required": ["a", "a"]},
                         {"required": "a"}, {"optional": ["a" * 129]}, {"unknown": []},
                         {"required": [str(i) for i in range(129)]}):
                with self.subTest(caps=caps):
                    path.write_text(json.dumps(dict(manifest, capabilities=caps)), encoding="utf-8")
                    with self.assertRaises(ValueError):
                        pack_event.validate_package(root)
            manifest["capabilities"] = {"required": ["storage.v2"], "optional": ["future"]}
            path.write_text(json.dumps(manifest), encoding="utf-8")
            pack_event.validate_package(root)

    def test_abi_requires_v2_identity_members_and_callback_compatibility(self):
        old = check_contracts_abi.baseline()
        identity = "A\tPEV.Contracts, Version=2.0.0.0, Culture=neutral, PublicKeyToken=null"
        self.assertIn(identity, old)
        initialize = next(row for row in old if "IPevEventModule\t" in row and " Initialize(" in row)
        enum = next(row for row in old if "DiagnosticLevel Error=2" in row)
        for required in (identity, initialize, enum):
            self.assertTrue(check_contracts_abi.differences(old, old - {required}))
        callback = "M\tPEV.Contracts.Lifecycle.IPevEventModule\tpublic abstract newslot System.Void Extra()"
        service = callback.replace("IPevEventModule", "ICoreServices")
        self.assertEqual(check_contracts_abi.differences(old, old | {service}), [])
        self.assertTrue(check_contracts_abi.differences(old, old | {callback}))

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


    def test_colorgrading_gamma_clamp_matches_manifest(self):
        """CG-4: runtime clamp floor must equal manifest min (both 0.2)."""
        import ast, re
        src = (REPO / "src/Events/ColorGrading.event/ColorGradingModule.cs").read_text(encoding="utf-8-sig")
        m = re.search(r'Mathf\.Clamp\(snap\.GetFloat\("gamma".*?,\s*([\d.]+)f,', src)
        self.assertIsNotNone(m, "gamma clamp not found in ColorGradingModule.cs")
        clamp_min = float(m.group(1))

        mf = (REPO / "src/Events/ColorGrading.event/manifest.json").read_text(encoding="utf-8")
        manifest = json.loads(mf)
        # multi-event manifests use events[], single-event manifests have params[] at root
        params = manifest.get("params") or []
        for ev in manifest.get("events", []):
            params += ev.get("params", [])
        gamma_param = next((p for p in params if p["name"] == "gamma"), None)
        self.assertIsNotNone(gamma_param, "gamma param not in manifest")
        manifest_min = float(gamma_param.get("min", 0.0))
        self.assertAlmostEqual(clamp_min, manifest_min, places=4,
            msg=f"runtime gamma clamp min {clamp_min} != manifest min {manifest_min}")

    def test_blackhole_manifest_no_groups(self):
        """BH-8: group fields removed from decoration-backed BlackHole manifest."""
        mf = json.loads((REPO / "src/Events/BlackHole.event/manifest.json").read_text(encoding="utf-8"))
        for p in mf.get("params", []):
            self.assertNotIn("group", p,
                f"param '{p['name']}' has a group field (groups are silently discarded for decoration events)")

    def test_blackhole_readme_labels_match_manifest(self):
        """BH-7: README table must use the manifest labels."""
        mf = json.loads((REPO / "src/Events/BlackHole.event/manifest.json").read_text(encoding="utf-8"))
        readme = (REPO / "src/Events/BlackHole.event/README.md").read_text(encoding="utf-8")
        for p in mf.get("params", []):
            en_label = p.get("label", {}).get("en", "")
            if en_label:
                self.assertIn(en_label, readme,
                    f"manifest label '{en_label}' (param '{p['name']}') not found in README")

    def test_parade_srcbin_no_band_edge_wrap(self):
        """CG-6: RGB parade srcBin mapping must not produce srcBin >= Bins at band edges."""
        import ast, re
        src = (REPO / "src/PEV.EventSDK/Color/LiveScopeAnalyzer.cs").read_text(encoding="utf-8-sig")
        m = re.search(r'int srcBin\s*=\s*([^\n;]+)', src)
        self.assertIsNotNone(m, "srcBin assignment not found in LiveScopeAnalyzer.cs")
        expr = m.group(1).strip()
        # Verify the expression contains Bins/third as the multiplier, not *3
        self.assertNotIn("* 3", expr.replace("* 3f", "").replace("*3f", ""),
            "parade srcBin still uses *3 which wraps at band edge (x=85,170,255)")

    def test_widgets_use_hideanddontssave_flags(self):
        """CG-3: static _white texture and UnitQuad mesh must set HideAndDontSave."""
        imgui = (REPO / "src/PEV.EventSDK/UI/ImGuiColorControls.cs").read_text(encoding="utf-8-sig")
        self.assertIn("HideAndDontSave", imgui, "_white Texture2D missing HideFlags.HideAndDontSave")
        quad = (REPO / "src/PEV.EventSDK/Visual/QuadVisualHelpers.cs").read_text(encoding="utf-8-sig")
        self.assertIn("HideAndDontSave", quad, "UnitQuad Mesh missing HideFlags.HideAndDontSave")


