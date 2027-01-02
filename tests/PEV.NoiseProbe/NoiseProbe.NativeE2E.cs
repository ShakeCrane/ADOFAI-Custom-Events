using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe : MonoBehaviour
    {
        private sealed class NativeFamilyCase
        {
            internal string Id;
            internal string ShortName;
            internal LevelEventType Family;
            internal Type DecorationType;
            internal List<KeyValuePair<string, object>> Defaults;
            internal List<KeyValuePair<string, object>> Edits;
        }

        private static NativeFamilyCase[] NativeFamilies()
        {
            const string longDefault = "PEV native default text";
            const string longEdit = "PEV native-e2e long text: alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu 0123456789";
            var defaults = new List<KeyValuePair<string, object>>
            {
                new KeyValuePair<string, object>("probeFloat", 1.25f),
                new KeyValuePair<string, object>("probeText", longDefault),
                new KeyValuePair<string, object>("probeEase", "Linear"),
                new KeyValuePair<string, object>("probeColor", "ff8800")
            };
            var edits = new List<KeyValuePair<string, object>>
            {
                new KeyValuePair<string, object>("probeFloat", 3.5f),
                new KeyValuePair<string, object>("probeText", longEdit),
                new KeyValuePair<string, object>("probeEase", "InOutCubic"),
                new KeyValuePair<string, object>("probeColor", "33aaff")
            };
            return new[]
            {
                new NativeFamilyCase
                {
                    Id = "test.native-families.text", ShortName = "text",
                    Family = LevelEventType.AddText, DecorationType = typeof(scrTextDecoration),
                    Defaults = defaults, Edits = edits
                },
                new NativeFamilyCase
                {
                    Id = "test.native-families.particle", ShortName = "particle",
                    Family = LevelEventType.AddParticle, DecorationType = typeof(scrParticleDecoration),
                    Defaults = defaults, Edits = edits
                },
                new NativeFamilyCase
                {
                    Id = "test.native-families.object", ShortName = "object",
                    Family = LevelEventType.AddObject, DecorationType = typeof(scrObjectDecoration),
                    Defaults = defaults, Edits = edits
                }
            };
        }

        private static string DecorationPanelKey(EventManifest manifest, string paramName)
        {
            var api = typeof(PEV.Core.Plugin).Assembly.GetType("PEV.Registry.DecorationParams", true);
            var method = api.GetMethod("PanelKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return (string)method.Invoke(null, new object[] { manifest, paramName });
        }

        private static void AssertNativeDecorationActive(LevelEvent row, NativeFamilyCase spec, string step)
        {
            var deco = scrDecorationManager.GetDecoration(row);
            Require(deco != null, spec.ShortName + " " + step + " native decoration present");
            Require(deco.GetType() == spec.DecorationType, spec.ShortName + " " + step + " native runtime type=" + deco.GetType().Name);
            Require(deco.gameObject != null && deco.gameObject.activeInHierarchy && deco.isActiveAndEnabled,
                spec.ShortName + " " + step + " native decoration active");
        }

        private static void AssertFamilyNativeFields(LevelEvent row, LevelEventInfo info, NativeFamilyCase spec)
        {
            var fields = row.GetData();
            ADOFAI.PropertyInfo prop;
            Require(fields != null, spec.ShortName + " native field bag readable");
            Require(fields.TryGetValue("tag", out var tag) && tag is string && info.propertiesInfo["tag"].type == PropertyType.String,
                spec.ShortName + " native tag is String");
            Require(fields.TryGetValue("position", out var position) && position is Vector2 && info.propertiesInfo["position"].type == PropertyType.Vector2,
                spec.ShortName + " native position is Vector2");
            Require(fields.TryGetValue("scale", out var scale) && scale is Vector2 && info.propertiesInfo["scale"].type == PropertyType.Vector2,
                spec.ShortName + " native scale is Vector2");
            Require(fields.TryGetValue("relativeTo", out var relative) && relative is DecPlacementType && info.propertiesInfo["relativeTo"].type == PropertyType.Enum,
                spec.ShortName + " native relativeTo is DecPlacementType");
            var inventory = string.Join(",", fields.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + ":" + (kv.Value != null ? kv.Value.GetType().Name : "null")));
            Write("native_field_inventory=" + spec.Family + " " + inventory);

            switch (spec.Family)
            {
                case LevelEventType.AddText:
                    Require(fields.TryGetValue("decText", out var decText) && decText is string && !string.IsNullOrEmpty(row.GetString("decText")),
                        "AddText native decText exists as String and is non-empty");
                    Require(info.propertiesInfo["decText"].type == PropertyType.String, "AddText metadata decText is String");
                    Require(fields.TryGetValue("font", out var font) && font is FontName && info.propertiesInfo["font"].type == PropertyType.Enum,
                        "AddText native font is FontName enum");
                    Require(fields.TryGetValue("color", out var textColor) && textColor is string && info.propertiesInfo["color"].type == PropertyType.Color,
                        "AddText native color is Color string");
                    Require(!info.propertiesInfo.ContainsKey("decorationImage") && !info.propertiesInfo.ContainsKey("maskingTarget") &&
                            !fields.ContainsKey("decorationImage") && !fields.ContainsKey("maskingTarget"),
                        "AddText native schema has no decorationImage/maskingTarget (field assumptions match real family)");
                    var textDeco = (scrTextDecoration)scrDecorationManager.GetDecoration(row);
                    Require(textDeco.text != null && textDeco.canvas != null,
                        "AddText scrTextDecoration.text and canvas initialized");
                    Write("native_text=decText=" + row.GetString("decText") + " text=" + (textDeco.text != null ? textDeco.text.text : "null") +
                          " canvas=" + (textDeco.canvas != null ? textDeco.canvas.renderMode.ToString() : "null"));
                    break;

                case LevelEventType.AddParticle:
                    Require(info.propertiesInfo.TryGetValue("color", out prop) && prop.type == PropertyType.MinMaxGradient,
                        "AddParticle metadata color is MinMaxGradient");
                    Require(fields.TryGetValue("color", out var gradientRaw) && gradientRaw != null &&
                            gradientRaw.GetType().Name == "SerializedMinMaxGradient",
                        "AddParticle native color backing value is SerializedMinMaxGradient");
                    var gradient = row.GetMinMaxGradient("color");
                    Require(gradient.GetType().FullName == "UnityEngine.ParticleSystem+MinMaxGradient",
                        "AddParticle row.GetMinMaxGradient(color) returns ParticleSystem.MinMaxGradient");
                    Require(fields.TryGetValue("decorationImage", out var particleImage) && particleImage is string &&
                            row.GetString("decorationImage") == string.Empty,
                        "AddParticle native decorationImage exists as String and is free for player use");
                    Require(fields.TryGetValue("maskingType", out var particleMasking) && particleMasking is MaskingType,
                        "AddParticle native maskingType is MaskingType enum");
                    Require(!info.propertiesInfo.ContainsKey("maskingTarget") && !fields.ContainsKey("maskingTarget"),
                        "AddParticle native schema has no maskingTarget (field assumptions match real family)");
                    var particleDeco = (scrParticleDecoration)scrDecorationManager.GetDecoration(row);
                    Require(particleDeco.particleSystem != null && particleDeco.particleRenderer != null,
                        "AddParticle scrParticleDecoration.particleSystem/renderer initialized");
                    Write("native_particle=colorRaw=" + gradientRaw.GetType().FullName +
                          " colorGetter=" + gradient.GetType().FullName +
                          " particleSystem=" + particleDeco.particleSystem.name +
                          " colorGradient=" + particleDeco.colorGradient.GetType().FullName);
                    break;

                case LevelEventType.AddObject:
                    Require(fields.TryGetValue("objectType", out var objectType) && objectType is ObjectDecorationType &&
                            info.propertiesInfo["objectType"].type == PropertyType.Enum,
                        "AddObject native objectType is ObjectDecorationType enum");
                    Require(fields.TryGetValue("trackColor", out var trackColor) && trackColor is string &&
                            info.propertiesInfo["trackColor"].type == PropertyType.Color,
                        "AddObject native trackColor is Color string");
                    Require(fields.TryGetValue("planetColor", out var planetColor) && planetColor is string &&
                            info.propertiesInfo["planetColor"].type == PropertyType.Color,
                        "AddObject native planetColor is Color string");
                    Require(!info.propertiesInfo.ContainsKey("decorationImage") && !info.propertiesInfo.ContainsKey("maskingTarget") &&
                            !info.propertiesInfo.ContainsKey("maskingType") &&
                            !fields.ContainsKey("decorationImage") && !fields.ContainsKey("maskingTarget") && !fields.ContainsKey("maskingType"),
                        "AddObject native schema has no decorationImage/maskingType/maskingTarget (field assumptions match real family)");
                    var objectDeco = (scrObjectDecoration)scrDecorationManager.GetDecoration(row);
                    Require(objectDeco.objectType == ObjectDecorationType.Floor,
                        "AddObject scrObjectDecoration.objectType initialized to native default Floor");
                    Write("native_object=objectType=" + objectDeco.objectType +
                          " trackColor=" + row.GetColor("trackColor") +
                          " planetObject=" + (objectDeco.planetObject != null) +
                          " floorObject=" + (objectDeco.floorObject != null) +
                          " bubbleObject=" + (objectDeco.bubbleObject != null));
                    break;
            }
        }

        private IEnumerator NativeE2E()
        {
            var cases = NativeFamilies();
            string dir = Loc("native-e2e");
            Directory.CreateDirectory(dir);
            string chart = Path.Combine(dir, "level.adofai");
            File.WriteAllText(chart, new LevelData().Encode(), Utf8NoBom);
            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 10f);
            foreach (var spec in cases)
            {
                Require(EventRegistry.TryGetById(spec.Id, out _), "fixture registered " + spec.Id);
                Require(GCS.levelEventTypeString.TryGetValue(spec.Family, out var typeName) &&
                        GCS.levelEventsInfo.TryGetValue(typeName, out _),
                    "real family metadata available " + spec.Family);
            }

            var uids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var spec in cases)
            {
                Require(EventRegistry.TryGetById(spec.Id, out var manifest), "manifest " + spec.Id);
                string typeName = GCS.levelEventTypeString[spec.Family];
                Require(GCS.levelEventsInfo.TryGetValue(typeName, out var familyInfo) && familyInfo != null,
                    "GCS.levelEventsInfo family " + spec.Family);
                int beforeCount = _editor.levelData.decorations.Count;
                _editor.DeselectAllDecorations();
                _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
                _editor.AddEventAtSelected(EventRegistry.GetVirtualType(spec.Id));
                yield return null;
                var row = FindOnlyRow(spec.Id);
                Require(row != null, spec.ShortName + " row created through editor.AddEventAtSelected");
                Require(_editor.levelData.decorations.Count == beforeCount + 1,
                    spec.ShortName + " placed exactly one native decoration row");
                Require(row.eventType == spec.Family, spec.ShortName + " row.eventType==" + spec.Family + " actual=" + row.eventType);
                Require(row.IsDecoration, spec.ShortName + " row.IsDecoration");
                Require(ReferenceEquals(row.info, familyInfo), spec.ShortName + " row.info is GCS family metadata table");
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder && data.Id == spec.Id &&
                data.PackageId == "test.native-families" && data.Version == manifest.Version,
                spec.ShortName + " row bound to non-placeholder fixture data v" + manifest.Version);
                uids[spec.Id] = data.Uid;
                AssertNativeDecorationActive(row, spec, "after add");
                AssertFamilyNativeFields(row, familyInfo, spec);
                RequireEffective(spec.ShortName + " defaults", row, spec.Defaults);
                AssertNoProtocolToken(row, spec.ShortName + " after add");

                var panelKeys = new Dictionary<string, PropertyType>(StringComparer.Ordinal);
                foreach (var pair in manifest.Params)
                {
                    string key = DecorationPanelKey(manifest, pair.Name);
                    panelKeys[pair.Name] = pair.Name == "probeFloat" ? PropertyType.Float :
                        pair.Name == "probeText" ? PropertyType.LongString :
                        pair.Name == "probeEase" ? PropertyType.Enum : PropertyType.Color;
                    Require(!string.IsNullOrEmpty(key), spec.ShortName + " PanelKey(" + pair.Name + ") non-empty");
                    Require(familyInfo.propertiesInfo.TryGetValue(key, out var meta) && meta != null,
                        spec.ShortName + " GCS family propertiesInfo has " + key);
                    Require(row.info != null && row.info.propertiesInfo.ContainsKey(key),
                        spec.ShortName + " row.info propertiesInfo has " + key);
                    Require(meta.type == panelKeys[pair.Name],
                        spec.ShortName + " panel property type " + meta.type + " expected=" + panelKeys[pair.Name] + " for " + pair.Name);
                    if (panelKeys[pair.Name] == PropertyType.Enum)
                        Require(meta.enumType != null && meta.enumType.Name == "Ease",
                            spec.ShortName + " Enum:Ease resolves to host Ease enum");
                    var hostFields = row.GetData();
                    Require(hostFields.ContainsKey(key) && hostFields[key] != null,
                        spec.ShortName + " host row has default for panel key " + key);
                    Write("native_panel_key=" + spec.Family + " param=" + pair.Name + " key=" + key +
                          " hostType=" + meta.type + " defaultPresent=true");
                }

                SetParams(row, "native-e2e-" + spec.ShortName, spec.Edits);
                yield return null;
                row = FindOnlyRow(spec.Id);
                Require(LevelStorage.TryGetData(row, out var editedData) && editedData.Uid == uids[spec.Id],
                    spec.ShortName + " UID stable after non-default mutation");
                RequireEffective(spec.ShortName + " after non-default set", row, spec.Edits);
                foreach (var pair in manifest.Params)
                {
                    string key = DecorationPanelKey(manifest, pair.Name);
                    Require(row.GetData().ContainsKey(key), spec.ShortName + " live host panel still has " + key);
                }

                _editor.Undo();
                yield return null;
                var undone = FindOnlyRow(spec.Id);
                RequireEffective(spec.ShortName + " after Undo restores defaults", undone, spec.Defaults);
                AssertNativeDecorationActive(undone, spec, "after Undo");

                _editor.Redo();
                yield return null;
                var redone = FindOnlyRow(spec.Id);
                RequireEffective(spec.ShortName + " after Redo restores edits", redone, spec.Edits);
                AssertNativeDecorationActive(redone, spec, "after Redo");

                _editor.RemoveEvent(redone);
                yield return null;
                Require(FindRow(spec.Id) == null && RowsWithId(spec.Id).Count == 0,
                    spec.ShortName + " RemoveEvent removes live row");
                _editor.Undo();
                yield return null;
                var restored = FindOnlyRow(spec.Id);
                Require(LevelStorage.TryGetData(restored, out var restoredData) && restoredData.Uid == uids[spec.Id],
                    spec.ShortName + " RemoveEvent+Undo restores UID");
                RequireEffective(spec.ShortName + " RemoveEvent+Undo restores edits", restored, spec.Edits);
                AssertNativeDecorationActive(restored, spec, "after RemoveEvent+Undo");

                // Real editor selection / Inspector state, then a best-effort full-screen ScreenCapture
                // (includes UGUI/IMGUI unlike Camera.Render). If the hidden runner window cannot present,
                // the report explicitly marks the remaining visual check as CUA-required.
            _editor.DeselectAllDecorations();
            yield return null;
            _editor.DeselectFloors(true);
            _editor.SelectDecoration(restored, false, true, true);
            var inspector = _editor.levelEventsPanel;
            if (inspector != null && !inspector.showInspector) inspector.ShowInspector(true, true);
            yield return null;
            yield return null;
            bool selected = _editor.selectedDecorations != null && _editor.selectedDecorations.Contains(restored);
            inspector = _editor.levelEventsPanel;
                bool inspectorOpen = inspector != null && inspector.showInspector && inspector.gameObject.activeInHierarchy;
                var propertiesPanel = inspector != null ? inspector.GetPanelOfType(restored) : null;
                bool panelActive = propertiesPanel != null && propertiesPanel.gameObject.activeInHierarchy;
                Require(selected, spec.ShortName + " inspector state: row selected in selectedDecorations");
                Require(inspectorOpen, spec.ShortName + " inspector state: showInspector and activeInHierarchy");
                Require(panelActive, spec.ShortName + " inspector state: native PropertiesPanel active");
                foreach (var pair in manifest.Params)
                {
                    string key = DecorationPanelKey(manifest, pair.Name);
                    Require(propertiesPanel.properties.TryGetValue(key, out var controlOwner) && controlOwner != null &&
                            controlOwner.gameObject.activeInHierarchy && controlOwner.control != null &&
                            controlOwner.control.gameObject.activeInHierarchy,
                        spec.ShortName + " inspector control active for " + pair.Name + " (" + key + ")");
                }
                Write("ui_state=" + spec.Family + " selected=" + selected + " inspectorOpen=" + inspectorOpen +
                      " panelActive=" + panelActive + " controlsActive=4");
                yield return new WaitForEndOfFrame();
                Texture2D uiShot = null;
                try
                {
                    uiShot = ScreenCapture.CaptureScreenshotAsTexture();
                    if (uiShot != null)
                    {
                        var pixels = uiShot.GetPixels32();
                        int nonBlack = pixels.Count(p => p.r != 0 || p.g != 0 || p.b != 0);
                        string uiPath = Loc("native-e2e-" + spec.ShortName + "-ui.png");
                        File.WriteAllBytes(uiPath, uiShot.EncodeToPNG());
                        Write("ui_screenshot=" + uiPath + " size=" + uiShot.width + "x" + uiShot.height + " nonblack=" + nonBlack);
                        if (nonBlack == 0)
                            Write("ui_screenshot_note=black/empty capture for " + spec.ShortName + "; CUA_REQUIRED for visual confirmation");
                    }
                    else
                    {
                        Write("ui_screenshot=null for " + spec.ShortName + "; CUA_REQUIRED for visual confirmation");
                    }
                }
                catch (Exception e)
                {
                    Write("ui_screenshot_error=" + spec.ShortName + ": " + e.GetType().Name + ": " + e.Message +
                          "; CUA_REQUIRED for visual confirmation");
                }
                finally { if (uiShot != null) Destroy(uiShot); }
                _editor.DeselectAllDecorations();
                yield return null;
            }

            yield return new WaitForEndOfFrame();
            yield return new WaitForSecondsRealtime(0.2f);
            Camera cam = ActiveCamera();
            Require(cam != null, "camera available for native-e2e report PNG");
            const int width = 960, height = 540;
            SaveRgbPng(Loc("native-e2e.png"), CaptureCameraRgb(cam, width, height), width, height);
            Write("screenshot=" + Loc("native-e2e.png"));

            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            string savedText = File.ReadAllText(chart, Encoding.UTF8);
            Write("saved_len=" + savedText.Length);
            Require(savedText.Length > 100 && savedText.IndexOf("pev3:", StringComparison.Ordinal) >= 0, "native-e2e chart saved with pev3 tokens");
            var savedRoot = ReadJson(chart);
            var savedDecorations = savedRoot["decorations"] as JArray;
            Require(savedDecorations != null && savedDecorations.Count == 3,
                "native-e2e saved decorations count==3 got=" + (savedDecorations != null ? savedDecorations.Count : -1));
            foreach (var spec in cases)
            {
                Require(savedDecorations.Count(t => (string)t["eventType"] == spec.Family.ToString()) == 1,
                    "native-e2e saved row " + spec.Family);
                var rawRow = savedDecorations.First(t => (string)t["eventType"] == spec.Family.ToString());
                Require(((string)rawRow["tag"] ?? "").IndexOf("pev3:", StringComparison.Ordinal) >= 0,
                    "native-e2e saved " + spec.Family + " tag carries pev3 token");
                Require(((string)rawRow["decorationImage"] ?? string.Empty) == string.Empty,
                    "native-e2e saved " + spec.Family + " decorationImage empty");
            }
            var expectedSaved = cases.Select(spec => new SavedInstance
            {
                Id = spec.Id, Kind = "decoration", Uid = uids[spec.Id], Tag = "", Expected = spec.Edits
            }).ToList();
            AssertSavedInstances("native-e2e-saved", chart, expectedSaved);

            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 8f);
            foreach (var spec in cases)
            {
                var row = FindOnlyRow(spec.Id);
                var expectedVersion = EventRegistry.TryGetById(spec.Id, out var reopenedManifest)
                    ? reopenedManifest.Version : "1.0.0";
                Require(row.eventType == spec.Family && row.IsDecoration,
                    "native-e2e reopened real family " + spec.Family + " actual=" + row.eventType);
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder &&
                data.Version == expectedVersion && data.Id == spec.Id && data.PackageId == "test.native-families",
                "native-e2e reopened non-placeholder fixture v" + expectedVersion + " " + spec.Id);
                Require(data.Uid == uids[spec.Id], "native-e2e reopened UID preserved " + spec.Id);
                RequireEffective("native-e2e reopened " + spec.ShortName, row, spec.Edits);
                AssertNativeDecorationActive(row, spec, "after reopen");
                AssertNoProtocolToken(row, "native-e2e reopened " + spec.ShortName);
                Require(row.info != null && row.info.propertiesInfo != null &&
                        GCS.levelEventsInfo.TryGetValue(GCS.levelEventTypeString[spec.Family], out var reopenedInfo) &&
                        ReferenceEquals(row.info, reopenedInfo),
                    "native-e2e reopened row.info is real family table " + spec.Family);
            }

            string unpackDir;
            var exportedNames = ExportAndUnpack("native-e2e", out unpackDir);
            Require(exportedNames.Contains("NativeFamilyFixture.event"), "native-e2e export includes NativeFamilyFixture.event");
            string exportedMain = Path.Combine(unpackDir, "main.adofai");
            var exportedRoot = ReadJson(exportedMain);
            var exportedDecorations = exportedRoot["decorations"] as JArray;
            Require(exportedDecorations != null && exportedDecorations.Count == 3,
                "native-e2e exported unpacked main.adofai decorations count==3");
            foreach (var spec in cases)
            {
                Require(exportedDecorations.Count(t => (string)t["eventType"] == spec.Family.ToString()) == 1,
                    "native-e2e exported unpacked main.adofai row " + spec.Family);
            }
            AssertSavedInstances("native-e2e-export", exportedMain, expectedSaved);
            Write("ui_note=ScreenCapture is best-effort in hidden runner windows; validate the three ui PNGs visually or with CUA if blank");
            Write("NATIVE_E2E_DONE");
            yield break;
        }
    }
}
