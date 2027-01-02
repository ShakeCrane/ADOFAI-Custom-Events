#!/usr/bin/env python3
"""Automated unit, packaging, and micro-core purity checks for PEV 2.0."""

import base64
import json
import os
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

    def test_rejects_strict_parameter_rule_violations(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)
            (p / "script").mkdir()
            (p / "script" / "main.js").write_text("", encoding="utf-8")

            def check(params, kind="action", decoration=None):
                manifest = {
                    "schema": 2, "id": "test.params", "version": "1.0.0", "kind": kind,
                    "runtime": {"tier": "script", "script": "script/main.js"},
                    "params": params,
                }
                if decoration is not None:
                    manifest["decoration"] = decoration
                (p / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
                return pack_event.validate_package(str(p))

            bad = [
                {"name": "c", "type": "Choice", "options": ["A"], "default": "B"},
                {"name": "c", "type": "Choice", "options": ["A"], "default": "A", "min": 0},
                {"name": "b", "type": "Bool", "default": False, "max": 1},
                {"name": "s", "type": "String", "default": "", "min": 1},
                {"name": "r", "type": "Rating", "default": 1e20},
                {"name": "r", "type": "Rating", "default": 2147483648},
                {"name": "r", "type": "Rating", "default": 1, "min": 0.5},
                {"name": "t", "type": "Tile", "default": [0, "thistile"]},
                {"name": "t", "type": "Tile", "default": [0, "ThisTile"], "min": 0.5},
                {"name": "t", "type": "Tile", "default": [0, "ThisTile"], "max": 2147483648},
                {"name": "e", "type": "Enum:Ease", "default": "NotAnEase"},
                {"name": "e", "type": "Enum:Ease", "default": "6"},
                {"name": "e", "type": "Enum:NoSuchEnum", "default": "A"},
                {"name": "e", "type": "Enum:NoSuch.Type, NoSuchAssembly", "default": "A"},
                {"name": "fp", "type": "FloatPair"},
                {"name": "x", "type": "Int", "default": 0, "order": 1.5},
                {"name": "x", "type": "Int", "default": 0, "hidden": "yes"},
                {"name": "x", "type": "Float", "default": 0, "unit": {"x": 1}},
                {"name": "x", "type": "Float", "default": 0, "group": ["g"]},
                {"name": "x", "type": "File", "default": "", "fileKind": {"k": 1}},
                {"name": "x", "type": "Enum:Type", "default": "All"},
                {"name": "x", "type": "Enum:System.ExceptionResource", "default": "Argument_CannotExtractScalar"},
                {"name": "guard", "type": "Int", "default": 0, "showIf": ["missing", "1"]},
                [{"name": "n", "type": "Int", "default": 0},
                 {"name": "guard", "type": "Int", "default": 0, "showIf": ["n", "1.5"]}],
                [{"name": "f", "type": "Float", "default": 0},
                 {"name": "guard", "type": "Bool", "default": False, "showIf": ["f", "NaN"]}],
                [{"name": "b", "type": "Bool", "default": False},
                 {"name": "guard", "type": "Bool", "default": False, "hideIf": ["b", "yes"]}],
            ]
            for case in bad:
                params = case if isinstance(case, list) else [case]
                with self.subTest(params=params), self.assertRaises(ValueError):
                    check(params)

            good = [
                {"name": "c", "type": "Choice", "options": ["A", {"value": " B ", "label": {"en": "B"}}],
                 "default": "B"},
                {"name": "r", "type": "Rating", "default": 2.5, "min": 0, "max": 5},
                {"name": "t", "type": "Tile", "default": [-1, "End"], "min": -4, "max": 4},
                {"name": "e1", "type": "Enum:Ease", "default": "OutQuad"},
                {"name": "e2", "type": "Enum:Ease", "default": 6},
                {"name": "e3", "type": "Enum:Ease"},
                {"name": "e4", "type": "Enum:DecPlacementType", "default": 0},
                {"name": "e5", "type": "Enum:LevelEventType", "default": "SetSpeed"},
                {"name": "e6", "type": "Enum:DayOfWeek", "default": "Monday"},
                {"name": "e7", "type": "Enum:System.Net.HttpStatusCode", "default": "Processing"},
                {"name": "fp", "type": "FloatPair", "default": [1, 2], "min": -4, "max": 4},
                {"name": "n", "type": "Int", "default": 0},
                {"name": "f", "type": "Float", "default": 0},
                {"name": "b", "type": "Bool", "default": False},
                {"name": "guard", "type": "Int", "default": 0,
                 "showIf": ["n", "1", "f", "0.5", "b", "Enabled"]},
            ]
            self.assertTrue(check(good)[0]["params"])
            # Decoration manifests may reference undeclared native carrier fields.
            self.assertTrue(check([{"name": "x", "type": "Float", "default": 1,
                                     "hideIf": ["opacity", 0]}], kind="decoration")[0]["params"])
            self.assertTrue(check([{"name": "x", "type": "Float", "default": 1,
                                     "showIf": ["rotation", "45.5", "depth", "5"]}], kind="decoration")[0]["params"])
            for field, value in (("rotation", "abc"), ("depth", "abc"), ("depth", "1.5")):
                with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                    check([{"name": "x", "type": "Float", "default": 1,
                            "showIf": [field, value]}], kind="decoration")
            for bad_decoration in (
                {"defaultColor": {"x": 1}}, {"nativeType": ["AddText"]}, {"hideNative": [{"a": 1}]},
            ):
                with self.subTest(decoration=bad_decoration), self.assertRaises(ValueError):
                    (p / "manifest.json").write_text(json.dumps({
                        "schema": 2, "id": "test.deco", "version": "1.0.0", "kind": "decoration",
                        "decoration": bad_decoration,
                        "runtime": {"tier": "script", "script": "script/main.js"},
                    }), encoding="utf-8")
                    pack_event.validate_package(str(p))
            for family, field, value in (
                ("AddParticle", "opacity", "50"), ("AddParticle", "tile", "Start"),
                ("AddText", "hitbox", "None"), ("AddText", "tile", "Start"),
                ("AddObject", "color", "abc"), ("AddObject", "opacity", "50"),
            ):
                with self.subTest(family=family, field=field), self.assertRaises(ValueError):
                    check([{"name": "x", "type": "Float", "default": 1,
                            "showIf": [field, value]}], kind="decoration", decoration={"nativeType": family})
            for family, field, value in (
                ("AddParticle", "depth", "5"), ("AddText", "opacity", "50"), ("AddObject", "rotation", "45.5"),
            ):
                (p / "manifest.json").write_text(json.dumps({
                    "schema": 2, "id": "test.deco.ok", "version": "1.0.0", "kind": "decoration",
                    "decoration": {"nativeType": family},
                    "runtime": {"tier": "script", "script": "script/main.js"},
                    "params": [{"name": "x", "type": "Float", "default": 1, "showIf": [field, value]}],
                }), encoding="utf-8")
                self.assertTrue(pack_event.validate_package(str(p))[0]["params"])
            with self.assertRaises(ValueError):
                check([{"name": "c", "type": "Choice", "options": [{"value": 5}, "A"], "default": "A"}])

    def test_collect_files_uses_package_allowlist(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td)
            for directory in ("script", "assets", "src", "notes", "included", "shaders", "locales", "data",
                              "Bin", "OBJ",
                              "assets/dir.log", "assets/private.key", "assets/leak.env"):
                (p / directory).mkdir(parents=True, exist_ok=True)
            files = {
                "manifest.json": json.dumps({
                    "schema": 2, "id": "test.allowlist", "version": "1.0.0",
                    "icon": "icon.png",
                    "runtime": {"tier": "script", "script": "script/main.js"},
                }),
                "README.md": "docs", "LICENSE.txt": "license", "icon.PNG": "png",
                "script/main.js": "onStart(){}", "assets/data.txt": "asset",
                "shaders/fx.bundle": "bundle", "locales/en.json": "{}", "data/table.bin": "bin",
                "shaders/dialog.log.json": "{}",
                "LICENSE": "license", "NOTICE": "notice",
                "included/extra.png": "png", "audit-leak.log": "secret", "audit-leak.key": "secret",
                "assets/audit-leak.log": "secret", ".env": "secret", "notes/data.txt": "payload",
                "assets/dir.log/inner.txt": "secret", "assets/private.key/id_rsa": "secret",
                "assets/leak.env/payload.json": "secret", "assets/id_rsa": "secret",
                "assets/credentials.json": "secret", "assets/audit-leak.log.1": "secret",
                "assets/Unity_lic.ulf": "secret", "assets/chart-cache.adofai": "secret",
                "assets/private.adozip": "secret", "assets/old.zip": "secret", "included/old.event": "secret",
                "assets/private.ppk": "secret", "assets/prod.env.local": "secret",
                "assets/credentials.json": "secret", "Bin/leak.txt": "secret", "OBJ/leak.txt": "secret",
            }
            for name, data in files.items():
                (p / name).write_text(data, encoding="utf-8")
            collected = set(pack_event.collect_files(str(p)))
            self.assertEqual(collected, {"manifest.json", "README.md", "LICENSE.txt", "icon.PNG",
                                         "script/main.js", "assets/data.txt",
                                         "shaders/fx.bundle", "shaders/dialog.log.json", "locales/en.json", "data/table.bin",
                                         "LICENSE", "NOTICE", "included/extra.png", "notes/data.txt"})
            # The real validator resolves manifest resource paths case-insensitively.
            self.assertTrue(pack_event.validate_package(str(p))[0]["id"] == "test.allowlist")
            self.assertFalse(any(name.endswith((".log", ".key", ".ulf", ".zip", ".event")) or
                                 name.startswith(".env") for name in collected))

    def test_collect_files_rejects_hardlinks(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            p = root / "src"
            (p / "script").mkdir(parents=True)
            (p / "assets").mkdir(parents=True)
            (p / "script" / "main.js").write_text("", encoding="utf-8")
            (p / "manifest.json").write_text(json.dumps({
                "schema": 2, "id": "test.hardlink", "version": "1.0.0",
                "runtime": {"tier": "script", "script": "script/main.js"},
            }), encoding="utf-8")
            outside = root / "outside-secret.log"
            outside.write_text("PRIVATE KEY OUTSIDE MARKER", encoding="utf-8")
            try:
                os.link(outside, p / "assets" / "ordinary.txt")
            except OSError:
                self.skipTest("hard links are not supported on this filesystem")
            with self.assertRaises(ValueError):
                pack_event.collect_files(str(p))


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

    def test_noise_shader_sources_expose_stencil_controls_with_preserving_defaults(self):
        """NF-1: the source template exposes stencil knobs without changing default appearance."""
        folder = REPO / "src/UnityShaders/Runtime/Generated"
        shaders = sorted(folder.glob("PEVNoise_*.shader"))
        self.assertEqual(len(shaders), 10)
        required = [
            '_Stencil ("Stencil ID", Float) = 0',
            '_StencilComp ("Stencil Comparison", Float) = 8',
            '_StencilOp ("Stencil Operation", Float) = 0',
            '_StencilReadMask ("Stencil Read Mask", Float) = 255',
            '_StencilWriteMask ("Stencil Write Mask", Float) = 255',
            '_ColorMask ("Color Mask", Float) = 15',
            'Ref [_Stencil]',
            'ReadMask [_StencilReadMask]',
            'WriteMask [_StencilWriteMask]',
            'Comp [_StencilComp]',
            'Pass [_StencilOp]',
            'ColorMask [_ColorMask]',
        ]
        for shader in shaders:
            text = shader.read_text(encoding="utf-8")
            self.assertIn("Stencil {", text, shader.name)
            for token in required:
                self.assertIn(token, text, f"{shader.name}: missing {token}")
        template = (REPO / "tools/generate_noise_unity_shaders.py").read_text(encoding="utf-8")
        self.assertIn("_StencilComp", template)
        self.assertIn("_ColorMask", template)

    def test_noise_field_uses_host_layer_without_handwritten_reflection(self):
        """NF-2: the event uses the standard host and keeps its new shape params additive."""
        source = (REPO / "src/Events/NoiseField.event/NoiseFieldModule.cs").read_text(encoding="utf-8-sig")
        self.assertIn("AdofaiHost.For(", source)
        for forbidden in ("FindHostType", "NativeDecorationInterop", "System.Reflection",
                          "BindingFlags", ".GetField(", ".GetProperty(", "Type.GetType("):
            self.assertNotIn(forbidden, source, f"NoiseField must not hand-reflect: {forbidden}")
        csproj = (REPO / "src/Events/NoiseField.event/NoiseField.Module.csproj").read_text(encoding="utf-8-sig")
        self.assertIn(r"PEV.Host.ADOFAI\PEV.Host.ADOFAI.csproj", csproj)
        self.assertNotIn("$(OutputPath)PEV.Host.ADOFAI.dll", csproj)
        runtime = sorted(p.name for p in (REPO / "src/Events/NoiseField.event/runtime").glob("*") if p.is_file())
        self.assertEqual(runtime, ["NoiseField.Module.dll"])

        manifest = json.loads((REPO / "src/Events/NoiseField.event/manifest.json").read_text(encoding="utf-8"))
        self.assertEqual(manifest["version"], "2.0.0")
        event = next(e for e in manifest["events"] if e["id"] == "pev.noise-field")
        params = {p["name"]: p for p in event["params"]}
        self.assertEqual([o["value"] for o in params["shape"]["options"]], ["Rect", "Circle", "Mask"])
        self.assertEqual(params["shape"]["default"], "Rect")
        self.assertEqual(params["maskTag"]["type"], "String")
        self.assertEqual(params["maskTag"]["default"], "")
        self.assertEqual(params["maskThreshold"]["default"], 0.5)
        self.assertEqual(set(event["decoration"]["hideNative"]), {"blendMode"})


if __name__ == "__main__":
    unittest.main(verbosity=2)
