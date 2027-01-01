using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Editor;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityModManagerNet;

namespace PEV.Tests
{
    /// <summary>
    /// Isolated game probe for NoiseField shape=Mask. It writes only inside PEV_NOISE_PROBE_DIR,
    /// patches persistence side effects, and exits when its one scenario has rendered a PNG.
    /// </summary>
    public sealed class NoiseProbe : MonoBehaviour
    {
        private static string _root;
        private static string _mode;
        private static string _report;
        private scnEditor _editor;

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
            if (!completed) yield break;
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
                   Time.realtimeSinceStartup - start < 25f) yield return null;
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

            string scenario = Loc("scenario");
            Directory.CreateDirectory(scenario);
            string chart = Path.Combine(scenario, "level.adofai");
            var level = new LevelData();
            File.WriteAllText(chart, level.Encode());
            string star = Path.Combine(Path.GetDirectoryName(typeof(NoiseProbe).Assembly.Location), "star.png");
            if (File.Exists(star)) File.Copy(star, Path.Combine(scenario, "star.png"), true);
            bool masked = _mode.Contains("-mask-");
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
                   Time.realtimeSinceStartup - wait < 8f) yield return null;
            Require(EventRegistry.TryGetById("pev.noise-field", out _), "NoiseField registered");
            if (string.Equals(_mode, "all-loaded", StringComparison.Ordinal) ||
                string.Equals(_mode, "all-roundtrip", StringComparison.Ordinal))
            {
                foreach (var id in new[] { "pev.black-hole", "pev.camera-warp", "pev.color-grading",
                    "pev.noise-field", "pev.noise-field-state", "pev.pulse", "pev.screen-shake", "pev.video" })
                    Require(EventRegistry.TryGetById(id, out _), "registered " + id);
            }
            if (string.Equals(_mode, "all-roundtrip", StringComparison.Ordinal))
            {
                yield return AllRoundtrip();
                yield break;
            }
            if (string.Equals(_mode, "native-families", StringComparison.Ordinal))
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
                    string key = (string)panelKey.Invoke(null, new object[] { manifest, "probeParam" });
                    if (!GCS.levelEventTypeString.TryGetValue(pair.Item2, out var typeName) ||
                        !GCS.levelEventsInfo.TryGetValue(typeName, out var info) ||
                        !info.propertiesInfo.ContainsKey(key))
                        throw new InvalidOperationException("missing family panel key for " + pair.Item2);
                    Write("family_panel=" + pair.Item2 + " key=" + key + " present=true");
                }
                yield break;
            }

            _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
            bool textMode = _mode.StartsWith("text", StringComparison.Ordinal);
            bool targetOnly = _mode.EndsWith("-target", StringComparison.Ordinal);
            string tag = textMode ? "shape_text" : "shape_star";

            LevelEvent target;
            if (textMode)
            {
                target = new LevelEvent(1, LevelEventType.AddText);
                target["decText"] = "PEV";
                target["tag"] = tag;
                target["relativeTo"] = DecPlacementType.Tile;
                target["position"] = Vector2.zero;
                target["scale"] = new Vector2(100f, 100f);
            }
            else
            {
                target = new LevelEvent(1, LevelEventType.AddDecoration);
                target["decorationImage"] = "star.png";
                target["tag"] = tag;
                target["relativeTo"] = DecPlacementType.Tile;
                target["position"] = Vector2.zero;
                target["scale"] = new Vector2(100f, 100f);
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

            if (!targetOnly)
            {
                var nfType = EventRegistry.GetVirtualType("pev.noise-field");
                _editor.SelectFloor(_editor.floors[1], false);
                int before = _editor.levelData.decorations.Count;
                _editor.AddEventAtSelected(nfType);
                yield return null;
                LevelEvent nfRow = null;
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
                var servicesType = typeof(PEV.Core.Plugin).Assembly.GetType("PEV.Core.CoreServices", true);
                var services = (ICoreServices)servicesType.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
                using (services.Editor.BeginTransaction("noise-probe"))
                {
                    var create = typeof(LevelStorage).GetMethod("TryCreateMutation",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    var mutationArgs = new object[] { nfRow, null, null };
                    Require((bool)create.Invoke(null, mutationArgs), "NoiseField mutation available");
                    var mut = (IParamMutation)mutationArgs[1];
                    mut.Set("shape", "Mask");
                    mut.Set("maskTag", tag);
                    mut.Set("invert", _mode.StartsWith("star-invert", StringComparison.Ordinal));
                    mut.Set("emitterTag", "");
                    mut.Set("maskThreshold", 0.5f);
                    if (_mode.EndsWith("-flat", StringComparison.Ordinal))
                    {
                        mut.Set("coastWidth", 0.05f);
                        mut.Set("outlineWidth", 0.01f);
                        mut.Set("animationSpeed", 0f);
                    }
                    Write("nf_tag_after_set=" + nfRow.GetString("tag"));
                    Write("nf_decorationImage=" + (nfRow.GetString("decorationImage") ?? ""));
                    Require(string.IsNullOrEmpty(nfRow.GetString("decorationImage")), "NoiseField decorationImage is empty");
                    Require((nfRow.GetString("tag") ?? "").IndexOf("pev3:", StringComparison.Ordinal) < 0, "NoiseField live tag has no token");
                    Write("PASS NoiseField params updated");
                }
                if (masked)
                {
                    var mask = new LevelEvent(1, LevelEventType.AddDecoration);
                    mask["decorationImage"] = "mask_circle.png";
                    mask["tag"] = "mask_circle";
                    mask["relativeTo"] = DecPlacementType.Tile;
                    mask["position"] = Vector2.zero;
                    mask["scale"] = new Vector2(100f, 100f);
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
                    if (maskDeco != null && maskDeco.spriteMask != null)
                        Write("mask_spriteMask enabled=" + maskDeco.spriteMask.enabled + " sprite=" +
                              (maskDeco.spriteMask.sprite != null ? maskDeco.spriteMask.sprite.name : "null") +
                              " front=" + SortingLayer.IDToName(maskDeco.spriteMask.frontSortingLayerID) + ":" + maskDeco.spriteMask.frontSortingOrder +
                              " back=" + SortingLayer.IDToName(maskDeco.spriteMask.backSortingLayerID) + ":" + maskDeco.spriteMask.backSortingOrder);
                    if (nfDeco.spriteRenderer != null)
                        Write("nf_native_layer=" + SortingLayer.IDToName(nfDeco.spriteRenderer.sortingLayerID) + ":" + nfDeco.spriteRenderer.sortingOrder);
                    bool outside = _mode.Contains("-outside");
                    nfRow["maskingType"] = outside ? MaskingType.VisibleOutsideMask : MaskingType.VisibleInsideMask;
                    nfRow["maskingTarget"] = "mask_circle";
                    nfDeco.SetMaskingType(outside ? MaskingType.VisibleOutsideMask : MaskingType.VisibleInsideMask);
                    nfDeco.SetMaskingTarget("mask_circle");
                    Write("nf_maskingType=" + nfRow["maskingType"] + " nf_maskingTarget=" + nfRow["maskingTarget"]);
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
                                    // Native ADOFAI only shows maskingTarget when maskingType == Mask.
                                    // Temporarily satisfy that native condition on this PEV carrier:
                                    // before removing the host hide, this was still forced false.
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
            }
            yield return new WaitForEndOfFrame();
            yield return new WaitForSecondsRealtime(0.2f);

            Camera cam = scrCamera.instance != null && scrCamera.instance.camobj != null ? scrCamera.instance.camobj : Camera.main;
            Require(cam != null, "camera available");
            var output = RenderTexture.GetTemporary(960, 540, 24);
            var oldTarget = cam.targetTexture;
            var oldActive = RenderTexture.active;
            var frame = new Texture2D(output.width, output.height, TextureFormat.RGB24, false);
            try
            {
                cam.targetTexture = output;
                cam.Render();
                RenderTexture.active = output;
                frame.ReadPixels(new Rect(0, 0, output.width, output.height), 0, 0);
                frame.Apply();
                File.WriteAllBytes(Loc(_mode + ".png"), frame.EncodeToPNG());
                Write("screenshot=" + Loc(_mode + ".png"));
            }
            finally
            {
                cam.targetTexture = oldTarget;
                RenderTexture.active = oldActive;
                RenderTexture.ReleaseTemporary(output);
                Destroy(frame);
            }
            yield return null;
        }

        private IEnumerator AllRoundtrip()
        {
            var ids = new[] { "pev.black-hole", "pev.camera-warp", "pev.color-grading",
                "pev.noise-field", "pev.noise-field-state", "pev.pulse", "pev.screen-shake", "pev.video" };
            string chart = Path.Combine(Loc("all-roundtrip"), "level.adofai");
            Directory.CreateDirectory(Loc("all-roundtrip"));
            var level = new LevelData();
            File.WriteAllText(chart, level.Encode());
            _editor.OpenLevel(chart);
            yield return Ready();
            foreach (var id in ids)
            {
                _editor.SelectFloor(_editor.floors[1], false);
                _editor.AddEventAtSelected(EventRegistry.GetVirtualType(id));
                yield return null;
                Write("added " + id);
            }
            _editor.DeselectAllDecorations();
            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            string saved = File.ReadAllText(chart);
            Write("saved_len=" + saved.Length);
            Require(saved.Length > 100, "chart saved");
            _editor.OpenLevel(chart);
            yield return Ready();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (_editor.levelData.levelEvents != null)
                foreach (var row in _editor.levelData.levelEvents)
                    if (LevelStorage.TryGetData(row, out var data)) seen.Add(data.Id);
            if (_editor.levelData.decorations != null)
                foreach (var row in _editor.levelData.decorations)
                    if (LevelStorage.TryGetData(row, out var data)) seen.Add(data.Id);
            foreach (var id in ids) Require(seen.Contains(id), "roundtrip reloaded " + id);
            var method = AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles", new[] { typeof(string) });
            var files = (List<string>)method.Invoke(_editor, new object[] { Loc("all-roundtrip-export") });
            Require(files != null && files.Count > 0, "roundtrip export produced files");
            Write("export_files=" + string.Join(",", files.Select(Path.GetFileName).OrderBy(x => x)));
            Write("ALL_ROUNDTRIP_DONE");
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
                            if (f.FieldType.Name.Contains("IEditorPreviewSession") || f.Name == "inner") { innerField = f; break; }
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
