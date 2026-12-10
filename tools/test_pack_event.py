import copy
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

from pack_event import pack, validate


class PackageValidationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        (self.root / "main.js").write_text("function create() { return {}; }", encoding="utf-8")
        self.manifest = {"schemaVersion": 1, "id": "test.event", "version": "1.0.0", "entry": "main.js"}

    def test_valid_package(self):
        self.assertEqual([], validate(self.root, self.manifest))

    def test_chart_identity_and_carrier_fields(self):
        for event_id in ("pev.missing", "x" * 257, "🐦" * 129):
            self.assertTrue(validate(self.root, dict(self.manifest, id=event_id)))
        self.assertEqual([], validate(self.root, dict(self.manifest, id="🐦" * 128)))
        self.assertTrue(validate(self.root, dict(self.manifest, decoration="false")))
        for name in ("decorationImage", "maskingTarget", "components"):
            params = [{"name": name, "type": "String"}]
            self.assertTrue(validate(self.root, dict(self.manifest, params=params, decoration=True)))
            self.assertEqual([], validate(self.root, dict(self.manifest, params=params)))

    def test_compute_graph_declarations_are_package_local(self):
        (self.root / "graph.json").write_text("{}", encoding="utf-8")
        valid = dict(self.manifest, schemaVersion=4, computeGraphs={"coverage": "graph.json"})
        self.assertEqual([], validate(self.root, valid))
        for graphs in ({}, {"coverage": "../graph.json"}, {"coverage": "missing.json"},
                       {"__proto__": "graph.json"}, {"coverage": None}, []):
            with self.subTest(graphs=graphs):
                self.assertTrue(validate(self.root, dict(valid, computeGraphs=graphs)))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=3)))

    def test_runtime_bindings_reference_named_package_resources(self):
        (self.root / "graph.json").write_text("{}", encoding="utf-8")
        valid = dict(self.manifest, schemaVersion=4, vectorPrograms={"program": "main.js"},
                     computeGraphs={"graph": "graph.json"}, runtimeBindings={"mainGraph": "graph", "worker": "program"})
        self.assertEqual([], validate(self.root, valid))
        for bindings in ({}, {"worker": "missing"}, {"__proto__": "program"}, {"worker": None}, []):
            with self.subTest(bindings=bindings):
                self.assertTrue(validate(self.root, dict(valid, runtimeBindings=bindings)))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=3)))

    def test_key_specs_are_package_relative_and_bindable(self):
        (self.root / "key.json").write_text("{}", encoding="utf-8")
        valid = dict(self.manifest, schemaVersion=4, keySpecs={"key": "key.json"}, runtimeBindings={"frameKey": "key"})
        self.assertEqual([], validate(self.root, valid))
        for specs in ({}, {"key": "../key.json"}, {"key": "missing.json"}, {"__proto__": "key.json"}, []):
            with self.subTest(specs=specs):
                self.assertTrue(validate(self.root, dict(valid, keySpecs=specs)))

    def test_pixel_resources_are_package_local(self):
        (self.root / "texture.png").write_bytes(b"png fixture")
        valid = dict(self.manifest, schemaVersion=4, pixelResources={"texture": "texture.png"})
        self.assertEqual([], validate(self.root, valid))
        for resources in ({}, {"texture": "../outside"}, {"texture": "missing.png"},
                          {"constructor": "texture.png"}, {"texture": None}, []):
            with self.subTest(resources=resources):
                self.assertTrue(validate(self.root, dict(valid, pixelResources=resources)))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=3)))

    def test_generic_shader_and_image_assets(self):
        (self.root / "field.bundle").write_bytes(b"fixture")
        (self.root / "texture.png").write_bytes(b"fixture")
        image = {"path": "texture.png", "wrap": "mirror", "filter": "point", "flipY": True, "linear": True}
        valid = dict(self.manifest, schemaVersion=4, shaderBundle="field.bundle",
                     shaderAssets={"myShader": "assets/myShader"}, imageAssets={"myImage": image})
        self.assertEqual([], validate(self.root, valid))
        for bad in (dict(image, path="../escape"), dict(image, wrap="invalid"), dict(image, flipY="true"), {}):
            self.assertTrue(validate(self.root, dict(valid, imageAssets={"myImage": bad})))
        self.assertTrue(validate(self.root, dict(valid, shaderAssets={"myShader": "../escape"})))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=3)))

    def test_non_object_manifest(self):
        for value in (None, [], "manifest", 1):
            with self.subTest(value=value):
                self.assertTrue(validate(self.root, value))

    def test_invalid_fields_are_reported(self):
        for field, values in {
            "schemaVersion": (None, "1", True, 0, 6, []),
            "apiVersion": (None, "1", True, 0, 4, {}),
            "id": (None, "", "  ", 3),
            "version": (None, "", 3),
            "entry": (None, "", []),
            "category": (None, [], {}),
            "params": (None, {}, "params", [None]),
        }.items():
            for value in values:
                with self.subTest(field=field, value=value):
                    manifest = dict(self.manifest, **{field: value})
                    self.assertTrue(validate(self.root, manifest))

    def test_resources_stay_inside_package(self):
        for path in ("../main.js", "..\\main.js", "/main.js", "C:\\main.js", "assets/../../main.js"):
            with self.subTest(path=path):
                self.assertTrue(validate(self.root, dict(self.manifest, entry=path)))

    def test_missing_resource(self):
        self.assertTrue(validate(self.root, dict(self.manifest, entry="absent.js")))

    def test_shader_bundle_version_and_package_boundary(self):
        (self.root / "field.bundle").write_bytes(b"fixture")
        valid = dict(self.manifest, schemaVersion=2, shaderBundle="field.bundle")
        self.assertEqual([], validate(self.root, valid))
        for path in (None, "", "../field.bundle", "/field.bundle", "C:\\field.bundle", "missing.bundle"):
            with self.subTest(path=path):
                self.assertTrue(validate(self.root, dict(valid, shaderBundle=path)))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=1)))

    def test_only_exact_property_types_are_valid(self):
        for type_name in ("Enum", "Enum:", "Enum: ", "Float:bad", "Number", [], None):
            with self.subTest(type_name=type_name):
                manifest = dict(self.manifest, params=[{"name": "x", "type": type_name}])
                self.assertTrue(validate(self.root, manifest))

    def test_global_settings_validation_and_version(self):
        setting = {"name": "capture", "type": "Bool", "default": True}
        valid = dict(self.manifest, schemaVersion=3, apiVersion=2, globalSettings=[setting])
        self.assertEqual([], validate(self.root, valid))
        for replacement in (None, [], {"name": "__proto__", "type": "Bool", "default": True},
                            {"name": "capture", "type": "Bool", "default": "true"},
                            {"name": "capture", "type": "Int", "default": True},
                            {"name": "capture", "type": "Bool", "default": True, "binding": "../unsafe"}):
            with self.subTest(replacement=replacement):
                self.assertTrue(validate(self.root, dict(valid, globalSettings=[replacement])))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=2)))
        self.assertTrue(validate(self.root, dict(valid, apiVersion=1)))
        self.assertTrue(validate(self.root, dict(valid, globalSettings=[setting, setting])))
        self.assertEqual([], validate(self.root, dict(valid, globalSettings=[dict(setting, binding="custom.effect.toggle")])))

    def test_decoration_defaults_are_scoped_and_validated(self):
        valid = dict(self.manifest, schemaVersion=3, decoration=True, decorationDefaults={"color": "ff5454", "tag": "noise"})
        self.assertEqual([], validate(self.root, valid))
        for defaults in ({"color": "#ff5454"}, {"color": "oops"}, {"tag": " "}, {"tag": 1}, {"tag": "x" * 129}, {"depth": 2}, [], None):
            self.assertTrue(validate(self.root, dict(valid, decorationDefaults=defaults)))
        self.assertTrue(validate(self.root, dict(valid, decoration=False)))

    def test_decoration_migration_binding_validation(self):
        binding = {"source": "size", "target": "scale", "conversion": "tilesToScale"}
        valid = dict(self.manifest, schemaVersion=3, decoration=True, decorationMigration=[binding])
        self.assertEqual([], validate(self.root, valid))
        self.assertTrue(validate(self.root, dict(valid, decorationMigration=[binding, binding])))
        self.assertTrue(validate(self.root, dict(valid, decorationMigration=[dict(binding, target="color")])))
        self.assertTrue(validate(self.root, dict(valid, decorationMigration=[dict(binding, source="__private")])))

    def test_manifest_choice_validation(self):
        choice = {"name": "action", "type": "Choice", "options": ["Off", "On"], "default": "On"}
        valid = dict(self.manifest, schemaVersion=3, params=[choice])
        self.assertEqual([], validate(self.root, valid))
        for options in ([], ["On", "On"], ["has space"], ["value__"], ["1bad"], [None], list(range(65))):
            self.assertTrue(validate(self.root, dict(valid, params=[dict(choice, options=options)])))
        self.assertTrue(validate(self.root, dict(valid, schemaVersion=2)))
        self.assertTrue(validate(self.root, dict(valid, params=[dict(choice, default="missing")])))

    def test_field_uniforms_are_declared_and_validated(self):
        valid = dict(self.manifest, schemaVersion=3, hostPrimitive="fx.field",
                     fieldUniforms={"_EdgeOpacity": 0.8, "_EdgeColor": [1, 0.3, 0.3, 1]})
        self.assertEqual([], validate(self.root, valid))
        for values in ({"uView": 1}, {"bad-name": 1}, {"x": True}, {"x": [1, 2]}, {"x": 1e100}, None):
            self.assertTrue(validate(self.root, dict(valid, fieldUniforms=values)))
        self.assertTrue(validate(self.root, dict(valid, hostPrimitive="fx.field.state")))

    def test_field_asset_roles_are_package_declared(self):
        (self.root / "field.bundle").write_bytes(b"fixture")
        textures = {role: "main.js" for role in ("displacement", "spark", "noise", "touch")}
        roles = ("compute", "disabled", "activeCapture", "hoverCapture", "activeNoCapture", "hoverNoCapture",
                 "disabledColored", "activeCaptureColored", "hoverCaptureColored", "activeNoCaptureColored", "hoverNoCaptureColored")
        shaders = {role: f"assets/{role}" for role in roles}
        valid = dict(self.manifest, schemaVersion=3, hostPrimitive="fx.field", shaderBundle="field.bundle",
                     fieldTextures=textures, fieldShaders=shaders)
        self.assertEqual([], validate(self.root, valid))
        self.assertTrue(validate(self.root, dict(valid, fieldTextures=dict(textures, touch="../secret"))))
        self.assertTrue(validate(self.root, dict(valid, fieldShaders=dict(shaders, compute="../secret"))))
        self.assertTrue(validate(self.root, dict(valid, fieldTextures={"touch": "main.js"})))
        custom = dict(valid, schemaVersion=4, fieldShaders={"compute": "assets/compute", "customLayer": "assets/layer"})
        self.assertEqual([], validate(self.root, custom))
        self.assertTrue(validate(self.root, dict(custom, fieldShaders={"customLayer": "assets/layer"})))
        self.assertTrue(validate(self.root, dict(custom, fieldShaders={"compute": "assets/compute", "__unsafe": "assets/layer"})))
        self.assertTrue(validate(self.root, dict(custom, schemaVersion=3)))

    def test_field_wave_validation(self):
        wave = {"base": 0.63, "amplitude": 0.37, "frequency": 43, "scale": 2}
        valid = dict(self.manifest, schemaVersion=3, hostPrimitive="fx.field", fieldWaves={"shine": wave})
        self.assertEqual([], validate(self.root, valid))
        for bad in ({"shine": {"base": 1}}, {"uView": wave}, {"shine": dict(wave, scale=float("inf"))}, None):
            self.assertTrue(validate(self.root, dict(valid, fieldWaves=bad)))
        self.assertTrue(validate(self.root, dict(valid, fieldUniforms={"shine": 1})))

    def test_legacy_field_texture_roles(self):
        profile_path = Path(__file__).resolve().parents[1] / "src/Events/NoiseField.event/assets/legacy/reference.json"
        profile = json.loads(profile_path.read_text(encoding="utf-8"))["profile"]
        valid = dict(self.manifest, schemaVersion=3, hostPrimitive="fx.field",
                     legacyFieldTextures={"block": "main.js", "point": "main.js"}, legacyFieldProfile=profile)
        self.assertEqual([], validate(self.root, valid))
        self.assertTrue(validate(self.root, dict(valid, legacyFieldTextures={"block": "../secret", "point": "main.js"})))
        self.assertTrue(validate(self.root, dict(valid, legacyFieldTextures={"block": "main.js"})))
        self.assertTrue(validate(self.root, dict(valid, legacyFieldTextures={"block": "missing", "point": "main.js"})))
        self.assertTrue(validate(self.root, dict(valid, legacyFieldProfile=dict(profile, composeScale=0))))
        self.assertTrue(validate(self.root, dict(valid, legacyFieldProfile={})))

    def test_field_preview_bindings(self):
        preview = {"key": "field", "parameterMap": {"authorSpeed": "evolveSpeed"}}
        valid = dict(self.manifest, schemaVersion=3, hostPrimitive="fx.field", fieldPreview=preview)
        self.assertEqual([], validate(self.root, valid))
        for mapping in ({"__unsafe": "x"}, {"x": "__unsafe"}, {"x": "y", "z": "y"}):
            self.assertTrue(validate(self.root, dict(valid, fieldPreview={"key": "field", "parameterMap": mapping})))
        self.assertTrue(validate(self.root, dict(valid, fieldPreview={"key": "", "parameterMap": {}})))

    def test_schema_five_video_preview_and_clock(self):
        valid = dict(self.manifest, schemaVersion=5, decoration=True, decorationMarker="pev/clip",
                     hostPrimitive="fx.video", clock="level",
                     params=[{"name": "clip", "type": "File", "fileType": "Video"}],
                     videoPreview={"parameterMap": {"clip": "file"}})
        self.assertEqual([], validate(self.root, valid))
        for overrides in (
            {"schemaVersion": "5"}, {"schemaVersion": 4}, {"clock": "song"}, {"decoration": False},
            {"videoPreview": {"parameterMap": {"unknown": "file"}}},
            {"videoPreview": {"parameterMap": {"clip": "fit"}}},
        ):
            with self.subTest(overrides=overrides):
                self.assertTrue(validate(self.root, dict(valid, **overrides)))

    def test_api_three_preparation_is_opt_in(self):
        self.assertEqual([], validate(self.root, dict(self.manifest, apiVersion=3, prepareChart=True)))
        self.assertTrue(validate(self.root, dict(self.manifest, apiVersion=2, prepareChart=True)))
        self.assertTrue(validate(self.root, dict(self.manifest, apiVersion=3, prepareChart="true")))

    def test_qualified_enum_is_valid(self):
        manifest = dict(self.manifest, params=[{"name": "x", "type": "Enum:Example.Type, Assembly"}])
        self.assertEqual([], validate(self.root, manifest))

    def test_duplicate_and_reserved_names(self):
        for params in ([{"name": "x", "type": "Int"}] * 2, [{"name": "__pevUid", "type": "String"}]):
            with self.subTest(params=params):
                self.assertTrue(validate(self.root, dict(self.manifest, params=params)))

    def test_validation_does_not_mutate_manifest(self):
        before = copy.deepcopy(self.manifest)
        validate(self.root, self.manifest)
        self.assertEqual(before, self.manifest)

    def test_output_inside_source_is_not_archived(self):
        output = self.root / "output.zip"
        pack(self.root, output)
        with zipfile.ZipFile(output) as archive:
            self.assertEqual(["main.js"], archive.namelist())

    def test_included_events_require_valid_independent_definitions(self):
        nested = self.root / "included"
        nested.mkdir()
        child = {"schemaVersion": 1, "id": "example.state", "version": "1.0.0", "entry": "main.js"}
        (nested / "state.json").write_text(json.dumps(child), encoding="utf-8")
        parent = dict(self.manifest, schemaVersion=4, includedEvents=["included/state.json"])
        self.assertEqual([], validate(self.root, parent))
        self.assertTrue(validate(self.root, dict(parent, schemaVersion=3)))
        self.assertTrue(validate(self.root, dict(parent, includedEvents=["../outside.json"])))
        self.assertTrue(validate(self.root, dict(parent, includedEvents=["missing.json"])))
        self.assertTrue(validate(self.root, dict(parent, includedEvents=["included/state.json", "included/STATE.json"])))
        (nested / "state.json").write_text(json.dumps(dict(child, id=parent["id"])), encoding="utf-8")
        self.assertTrue(validate(self.root, parent))
        (nested / "state.json").write_text(json.dumps(dict(child, schemaVersion=4, includedEvents=["nested.json"])), encoding="utf-8")
        self.assertTrue(validate(self.root, parent))

    def test_vector_programs_are_package_relative_and_versioned(self):
        parent = dict(self.manifest, schemaVersion=4, vectorPrograms={"render": "main.js"})
        self.assertEqual([], validate(self.root, parent))
        for programs in ({}, {"__proto__": "main.js"}, {"render": "../outside"},
                         {"render": "missing.js"}, {"bad name": "main.js"}, []):
            self.assertTrue(validate(self.root, dict(parent, vectorPrograms=programs)))
        self.assertTrue(validate(self.root, dict(parent, schemaVersion=3)))


if __name__ == "__main__":
    unittest.main()
