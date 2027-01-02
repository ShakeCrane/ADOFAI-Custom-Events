using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Editor;
using PEV.Contracts.Storage;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityModManagerNet;

namespace PEV.Tests
{
    /// <summary>
    /// Isolated game probe / acceptance matrix. It writes only inside PEV_NOISE_PROBE_DIR,
    /// patches persistence side effects, and never installs itself in the real game Mods folder.
    /// Modes:
    ///   all-loaded, all-roundtrip, native-families, native-e2e, trust-revoke, legacy-v20, legacy-v21,
    ///   star-target, text-target, star-normal[-flat], star-invert[-flat], text-normal[-flat],
    ///   star-mask-inside, star-mask-outside, text-mask-inside, text-mask-outside, and their
    ///   "-invert" variants. Non-target modes assert camera RGB pixels by toggling the
    ///   NoiseField editor preview roots off/on without advancing the frame.
    ///   rect-contact-inside/outside/normal read the final exported GPU field at the real
    ///   UpdateContacts call boundary and assert hidden raw geometry creates no contacts,
    ///   hover state or GPU touch ripples.
    /// </summary>
    public sealed partial class NoiseProbe : MonoBehaviour
    {
        private static string _root;
        private static string _mode;
        private static string _report;
        private static scnEditor _editor;

        private static string Loc(params string[] parts) => Path.Combine(_root, Path.Combine(parts));
        private static void Write(string message) => File.AppendAllText(_report, message + "\n");
        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            Write("PASS " + message);
        }

        public static bool Load(UnityModManager.ModEntry entry)
        {
            _root = Environment.GetEnvironmentVariable("PEV_NOISE_PROBE_DIR");
            _mode = Environment.GetEnvironmentVariable("PEV_NOISE_PROBE_MODE");
            if (string.IsNullOrEmpty(_root) || string.IsNullOrEmpty(_mode) || !File.Exists(Loc(".isolated"))) return false;
            _report = Loc(_mode + ".txt");
            File.WriteAllText(_report, "START " + _mode + "\n");
            var harmony = new Harmony("pev.tests.noiseprobe");
            foreach (var name in new[] { "UpdateLastUsedFolder", "UpdateLastOpenedLevel" })
            {
                var method = AccessTools.Method(typeof(Persistence), name);
                if (method != null) harmony.Patch(method, prefix: new HarmonyMethod(typeof(NoiseProbe), nameof(Skip)));
            }
            var go = new GameObject("PEV.Tests.NoiseProbe");
            DontDestroyOnLoad(go);
            go.AddComponent<NoiseProbe>();
            return true;
        }

        private static bool Skip() => false;

        private IEnumerator Start()
        {
            Application.runInBackground = true;
            var run = Run();
            bool completed = false;
            while (true)
            {
                try
                {
                    if (!run.MoveNext()) { completed = true; break; }
                }
                catch (Exception e)
                {
                    Write("FAIL " + e);
                    break;
                }
                yield return run.Current;
            }
            if (completed) Write("DONE");
            if (!completed)
            {
                yield return null;
                Environment.Exit(1);
                yield break;
            }
            // Application.Quit stays pending in this editor state after an offscreen camera.Render;
            // this probe is its own disposable process, so terminate with a clean exit code.
            yield return null;
            Environment.Exit(0);
        }

        private IEnumerator Ready()
        {
            yield return null;
            float start = Time.realtimeSinceStartup;
            while ((ADOBase.editor == null || ADOBase.editor.isLoading || !ADOBase.editor.initialized) &&
                   Time.realtimeSinceStartup - start < 30f) yield return null;
            yield return new WaitForSecondsRealtime(0.4f);
        }

        private IEnumerator Run()
        {
            while (GCS.levelEventsInfo == null) yield return null;
            yield return new WaitForSecondsRealtime(2.5f);
            SceneManager.LoadScene("scnEditor");
            yield return Ready();
            _editor = ADOBase.editor;
            Require(_editor != null && _editor.initialized && !_editor.isLoading, "editor ready");
            if (string.Equals(_mode, "legacy-packages", StringComparison.Ordinal))
            {
                yield return LegacyPackages();
                yield break;
            }

            if (string.Equals(_mode, "all-roundtrip", StringComparison.Ordinal))
            {
                yield return AllRoundtrip();
                yield break;
            }
            if (string.Equals(_mode, "native-e2e", StringComparison.Ordinal))
            {
                yield return NativeE2E();
                yield break;
            }
            if (string.Equals(_mode, "trust-revoke", StringComparison.Ordinal))
            {
                yield return TrustRevoke();
                yield break;
            }
            if (string.Equals(_mode, "legacy-v20", StringComparison.Ordinal) ||
                string.Equals(_mode, "legacy-v21", StringComparison.Ordinal))
            {
                yield return LegacyMigration();
                yield break;
            }
            if (_mode.StartsWith("rect-contact-", StringComparison.Ordinal))
            {
                yield return RectContactMask();
                yield break;
            }

            string scenario = Loc("scenario");
            Directory.CreateDirectory(scenario);
            string chart = Path.Combine(scenario, "level.adofai");
            var level = new LevelData();
            File.WriteAllText(chart, level.Encode());
            string star = Path.Combine(Path.GetDirectoryName(typeof(NoiseProbe).Assembly.Location), "star.png");
            if (File.Exists(star) && !File.Exists(Path.Combine(scenario, "star.png")))
                File.Copy(star, Path.Combine(scenario, "star.png"), true);
            bool masked = _mode.IndexOf("-mask-", StringComparison.Ordinal) >= 0;
            bool outside = _mode.IndexOf("-outside", StringComparison.Ordinal) >= 0;
            bool textMode = _mode.StartsWith("text", StringComparison.Ordinal);
            bool targetOnly = _mode.EndsWith("-target", StringComparison.Ordinal);
            bool invert = _mode.IndexOf("invert", StringComparison.Ordinal) >= 0;
            if (masked)
            {
                const int n = 128;
                var circle = new Texture2D(n, n, TextureFormat.RGBA32, false);
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                        px[y * n + x] = new Color32(255, 255, 255, dx * dx + dy * dy <= 0.62f ? (byte)255 : (byte)0);
                    }
                circle.SetPixels32(px); circle.Apply();
                File.WriteAllBytes(Path.Combine(scenario, "mask_circle.png"), circle.EncodeToPNG());
                Destroy(circle);
            }
            _editor.OpenLevel(chart);
            yield return Ready();

            float wait = Time.realtimeSinceStartup;
            while (!EventRegistry.TryGetById("pev.noise-field", out _) &&
                   Time.realtimeSinceStartup - wait < 10f) yield return null;
            Require(EventRegistry.TryGetById("pev.noise-field", out _), "NoiseField registered");
            if (string.Equals(_mode, "all-loaded", StringComparison.Ordinal) ||
                string.Equals(_mode, "all-roundtrip", StringComparison.Ordinal))
            {
                foreach (var id in new[] { "pev.black-hole", "pev.camera-warp", "pev.color-grading",
                    "pev.noise-field", "pev.noise-field-state", "pev.pulse", "pev.screen-shake", "pev.video" })
                    Require(EventRegistry.TryGetById(id, out _), "registered " + id);
            }
            if (string.Equals(_mode, "native-families", StringComparison.Ordinal))
            {
                yield return NativeFamilyMetadata();
                yield break;
            }

            _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
            string tag = textMode ? "shape_text" : "shape_star";

            LevelEvent target;
            if (textMode)
            {
                target = new LevelEvent(1, LevelEventType.AddText);
                target["decText"] = "PEV";
                target["tag"] = tag;
                target["relativeTo"] = DecPlacementType.Tile;
                target["position"] = Vector2.zero;
                target["scale"] = (masked && outside) ? new Vector2(320f, 320f) : new Vector2(100f, 100f);
            }
            else
            {
                target = new LevelEvent(1, LevelEventType.AddDecoration);
                target["decorationImage"] = "star.png";
                target["tag"] = tag;
                target["relativeTo"] = DecPlacementType.Tile;
                target["position"] = Vector2.zero;
                target["scale"] = (masked && outside) ? new Vector2(320f, 320f) : new Vector2(100f, 100f);
                target["imageSmoothing"] = false;
                target["depth"] = -1;
            }
            target.floor = 1;
            _editor.AddDecoration(target);
            yield return null;

            var deco = scrDecorationManager.GetDecoration(target);
            Require(deco != null, "native target created");
            Write("target_type=" + deco.GetType().Name + " tag=" + tag);
            if (deco is scrTextDecoration textDeco && textDeco.text != null)
            {
                var r = textDeco.text.rectTransform.rect;
                Write("text_rect=" + r.width.ToString("0.###") + "x" + r.height.ToString("0.###") +
                      " font=" + textDeco.text.fontSize + " canvas=" + (textDeco.canvas != null ? textDeco.canvas.renderMode.ToString() : "null"));
            }
            if (deco is scrVisualDecoration visualDeco && visualDeco.spriteRenderer != null)
            {
                var s = visualDeco.spriteRenderer.sprite;
                Write("sprite=" + (s != null ? s.name : "null") + " bounds=" + (s != null ? s.bounds.size.ToString() : "null"));
            }

            scrVisualDecoration maskVisual = null;
            LevelEvent nfRow = null;
            if (!targetOnly)
            {
                var nfType = EventRegistry.GetVirtualType("pev.noise-field");
                _editor.SelectFloor(_editor.floors[1], false);
                int before = _editor.levelData.decorations.Count;
                _editor.AddEventAtSelected(nfType);
                yield return null;
                for (int i = _editor.levelData.decorations.Count - 1; i >= 0; i--)
                {
                    var row = _editor.levelData.decorations[i];
                    if (LevelStorage.TryGetData(row, out var data) && data.Id == "pev.noise-field")
                    {
                        nfRow = row;
                        break;
                    }
                }
                Require(nfRow != null, "NoiseField row added");
                var edits = new List<KeyValuePair<string, object>>
                {
                    new KeyValuePair<string, object>("shape", "Mask"),
                    new KeyValuePair<string, object>("maskTag", tag),
                    new KeyValuePair<string, object>("invert", invert),
                    new KeyValuePair<string, object>("emitterTag", ""),
                    new KeyValuePair<string, object>("maskThreshold", 0.5f)
                };
                if (_mode.EndsWith("-flat", StringComparison.Ordinal))
                {
                    edits.Add(new KeyValuePair<string, object>("coastWidth", 0.05f));
                    edits.Add(new KeyValuePair<string, object>("outlineWidth", 0.01f));
                    edits.Add(new KeyValuePair<string, object>("animationSpeed", 0f));
                }
                else if (masked && outside)
                {
                    // Size the coastline/outline so the recomputed edge wraps cleanly inside the
                    // hole rim while leaving a clean far-inside core that must remain strictly zero.
                    edits.Add(new KeyValuePair<string, object>("coastWidth", 0.08f));
                    edits.Add(new KeyValuePair<string, object>("outlineWidth", 0.01f));
                }
                SetParams(nfRow, "noise-pixel-" + _mode, edits);
                Write("nf_tag_after_set=" + nfRow.GetString("tag"));
                Write("nf_decorationImage=" + (nfRow.GetString("decorationImage") ?? ""));
                Require(string.IsNullOrEmpty(nfRow.GetString("decorationImage")), "NoiseField decorationImage is empty");
                Require((nfRow.GetString("tag") ?? "").IndexOf("pev3:", StringComparison.Ordinal) < 0, "NoiseField live tag has no token");
                Write("PASS NoiseField params updated");
                if (masked)
                {
                    var mask = new LevelEvent(1, LevelEventType.AddDecoration);
                    mask["decorationImage"] = "mask_circle.png";
                    mask["tag"] = "mask_circle";
                    mask["relativeTo"] = DecPlacementType.Tile;
                    mask["position"] = Vector2.zero;
                    // In outside mode, enlarge the mask hole around the scaled-up target so the
                    // recomputed coastline/outline/glow wrap visibly inside the rim while leaving
                    // a clear far-inside core (zero leakage) and plenty of target ink outside.
                    mask["scale"] = outside ? new Vector2(200f, 200f) : new Vector2(100f, 100f);
                    mask["imageSmoothing"] = false;
                    mask["depth"] = -1;
                    mask["maskingType"] = MaskingType.Mask;
                    mask["maskingTarget"] = "";
                    mask.floor = 1;
                    _editor.AddDecoration(mask);
                    yield return null;
                    var nfDeco = scrDecorationManager.GetDecoration(nfRow) as scrVisualDecoration;
                    Require(nfDeco != null, "NoiseField native decoration found for mask");
                    var maskDeco = scrDecorationManager.GetDecoration(mask) as scrVisualDecoration;
                    Require(maskDeco != null, "circle mask native decoration found");
                    maskVisual = maskDeco;
                    if (maskDeco.spriteMask != null)
                        Write("mask_spriteMask enabled=" + maskDeco.spriteMask.enabled + " sprite=" +
                              (maskDeco.spriteMask.sprite != null ? maskDeco.spriteMask.sprite.name : "null") +
                              " front=" + SortingLayer.IDToName(maskDeco.spriteMask.frontSortingLayerID) + ":" + maskDeco.spriteMask.frontSortingOrder +
                              " back=" + SortingLayer.IDToName(maskDeco.spriteMask.backSortingLayerID) + ":" + maskDeco.spriteMask.backSortingOrder);
                    if (nfDeco.spriteRenderer != null)
                        Write("nf_native_layer=" + SortingLayer.IDToName(nfDeco.spriteRenderer.sortingLayerID) + ":" + nfDeco.spriteRenderer.sortingOrder);
                    string targetMaskTag = nfRow.GetString("maskingTarget") ?? "";
                    Require(string.IsNullOrEmpty(targetMaskTag) || targetMaskTag == "mask_circle" || targetMaskTag == "mask_circle",
                        "NoiseField native maskingTarget starts player-owned");
                    var maskingType = outside ? MaskingType.VisibleOutsideMask : MaskingType.VisibleInsideMask;
                    nfRow["maskingType"] = maskingType;
                    nfRow["maskingTarget"] = "mask_circle";
                    nfDeco.SetMaskingType(maskingType);
                    nfDeco.SetMaskingTarget("mask_circle");
                    Write("nf_maskingType=" + nfRow["maskingType"] + " nf_maskingTarget=" + nfRow["maskingTarget"] +
                          " mask_scale=" + mask["scale"] + " invert=" + invert);
                    // Check after maskingType is set: native ADOFAI itself hides maskingTarget
                    // while maskingType is None. This proves PEV no longer force-hides it.
                    if (GCS.levelEventTypeString.TryGetValue(LevelEventType.AddDecoration, out var familyName) &&
                        GCS.levelEventsInfo.TryGetValue(familyName, out var familyInfo) && familyInfo.propertiesInfo != null)
                    {
                        foreach (string playerField in new[] { "maskingTarget", "decorationImage" })
                            if (familyInfo.propertiesInfo.TryGetValue(playerField, out var playerProperty))
                            {
                                Write("native_" + playerField + "_shown=" + playerProperty.CheckIfShown(nfRow, playerProperty.groupName));
                                if (playerField == "maskingTarget")
                                {
                                    object actualMaskingType = nfRow["maskingType"];
                                    nfRow["maskingType"] = MaskingType.Mask;
                                    Write("native_maskingTarget_shown_when_Mask=" + playerProperty.CheckIfShown(nfRow, playerProperty.groupName));
                                    nfRow["maskingType"] = actualMaskingType;
                                }
                            }
                    }
                    Write("nf_decorationTag=" + nfDeco.decorationTag + " nf_gameObject=" + nfDeco.gameObject.name);
                    Require(nfDeco.decorationTag.IndexOf("pev3:", StringComparison.Ordinal) < 0, "decorationTag has no token");
                }
                _editor.DeselectAllDecorations();
                yield return new WaitForSecondsRealtime(1.5f);
                yield return new WaitForEndOfFrame();
                Write("decoration_rows=" + (_editor.levelData.decorations.Count - before));
                DumpAlphaShape();
                yield return VerifyNoisePixels(nfRow, maskVisual, masked, outside, textMode);
                yield break;
            }

            yield return new WaitForEndOfFrame();
            yield return new WaitForSecondsRealtime(0.2f);
            Camera cam = ActiveCamera();
            Require(cam != null, "camera available");
            const int width = 960, height = 540;
            var pixels = CaptureCameraRgb(cam, width, height);
            SaveRgbPng(Loc(_mode + ".png"), pixels, width, height);
            Write("screenshot=" + Loc(_mode + ".png"));
            yield return null;
        }

        private IEnumerator NativeFamilyMetadata()
        {
            var api = typeof(PEV.Core.Plugin).Assembly.GetType("PEV.Registry.DecorationParams", true);
            var panelKey = api.GetMethod("PanelKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var families = new[] {
                ("test.native-families.text", LevelEventType.AddText),
                ("test.native-families.particle", LevelEventType.AddParticle),
                ("test.native-families.object", LevelEventType.AddObject)
            };
            foreach (var pair in families)
            {
                Require(EventRegistry.TryGetById(pair.Item1, out var manifest), "registered " + pair.Item1);
                if (!GCS.levelEventTypeString.TryGetValue(pair.Item2, out var typeName) ||
                    !GCS.levelEventsInfo.TryGetValue(typeName, out var info))
                    throw new InvalidOperationException("missing family metadata for " + pair.Item2);
                foreach (var spec in manifest.Params)
                {
                    string key = (string)panelKey.Invoke(null, new object[] { manifest, spec.Name });
                    if (!info.propertiesInfo.ContainsKey(key))
                        throw new InvalidOperationException("missing family panel key for " + pair.Item2 + "." + spec.Name);
                    Write("family_panel=" + pair.Item2 + " param=" + spec.Name + " key=" + key + " present=true");
                }
            }
            yield break;
        }

        private void DumpAlphaShape()
        {
            try
            {
                var hostType = Type.GetType("PEV.Editor.EditorPreviewHost, PEV.Host.ADOFAI", true);
                var previews = (IEnumerable)hostType.GetField("Previews", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                foreach (var preview in previews)
                {
                    object session = preview.GetType().GetField("Session", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(preview);
                    while (session != null && !session.GetType().Name.Contains("NoiseFieldDriver"))
                    {
                        var innerField = session.GetType().GetField("Inner", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (innerField == null) foreach (var f in session.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
                            if (f.FieldType.Name.Contains("IEditorPreviewSession") || f.Name == "inner" || f.Name == "_inner") { innerField = f; break; }
                        if (innerField == null) break;
                        session = innerField.GetValue(session);
                    }
                    if (session == null || !session.GetType().Name.Contains("NoiseFieldDriver")) continue;
                    var cache = (IDictionary)session.GetType().GetField("_alphaShapeCache", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(session);
                    if (cache == null) continue;
                    foreach (DictionaryEntry entry in cache)
                    {
                        var shape = entry.Value;
                        int w = (int)shape.GetType().GetField("Width").GetValue(shape);
                        int h = (int)shape.GetType().GetField("Height").GetValue(shape);
                        var a = (float[])shape.GetType().GetField("Alpha").GetValue(shape);
                        var uv = (Vector4)shape.GetType().GetField("UvRect").GetValue(shape);
                        Write("alpha_shape=" + w + "x" + h + " uv=" + uv);
                        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                        var px = new Color32[w * h];
                        for (int i = 0; i < px.Length; i++) { byte v = (byte)Mathf.RoundToInt(Mathf.Clamp01(a[i]) * 255f); px[i] = new Color32(v, v, v, 255); }
                        tex.SetPixels32(px);
                        tex.Apply();
                        File.WriteAllBytes(Loc(_mode + "-alpha.png"), tex.EncodeToPNG());
                        Destroy(tex);
                    }
                    return;
                }
                Write("alpha_shape=NOT_FOUND");
            }
            catch (Exception e) { Write("alpha_dump_error=" + e.Message); }
        }
    }
}
