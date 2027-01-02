using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using ADOFAI;
using PEV.Contracts.Game;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe
    {
        private static void WriteCircleMaskPng(string path)
        {
            const int n = 128;
            var circle = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f;
                    float dy = (y + 0.5f) / n * 2f - 1f;
                    px[y * n + x] = new Color32(255, 255, 255, dx * dx + dy * dy <= 0.62f ? (byte)255 : (byte)0);
                }
            circle.SetPixels32(px);
            circle.Apply();
            File.WriteAllBytes(path, circle.EncodeToPNG());
            Destroy(circle);
        }

        private static object FindNoisePreviewDriver()
        {
            var hostType = Type.GetType("PEV.Editor.EditorPreviewHost, PEV.Host.ADOFAI", true);
            var previews = (IEnumerable)hostType.GetField("Previews", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            foreach (var preview in previews)
            {
                object session = preview.GetType().GetField("Session", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(preview);
                for (int depth = 0; session != null && depth < 8; depth++)
                {
                    if (session.GetType().Name.Contains("NoiseFieldDriver")) return session;
                    var inner = session.GetType().GetField("Inner", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (inner == null)
                    {
                        foreach (var field in session.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
                        {
                            if (field.FieldType.Name.Contains("IEditorPreviewSession") || field.Name == "inner" || field.Name == "_inner")
                            {
                                inner = field;
                                break;
                            }
                        }
                    }
                    if (inner == null) break;
                    session = inner.GetValue(session);
                }
            }
            return null;
        }

        private static (bool Hover, int Count, IList Slots, IList Touches) ResetAndInvokeContacts(
            object driver, MethodInfo update, object layer, float time, Camera cam, float worldHeight,
            IReadOnlyList<PlanetSnapshot> planets)
        {
            var lt = layer.GetType();
            var slots = (IList)lt.GetField("ContactSlots", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(layer);
            var touches = (IList)lt.GetField("GpuTouches", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(layer);
            slots.Clear();
            touches.Clear();
            lt.GetField("LastContactTime", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(layer, -1f);
            object[] args = { layer, time, cam.aspect, 10f / worldHeight, planets, 0 };
            bool hover = (bool)update.Invoke(driver, args);
            return (hover, (int)args[5], slots, touches);
        }

        /// <summary>
        /// Real editor preview renders one full-screen Rect noise field behind a native
        /// circular SpriteMask. Synthetic PlanetSnapshots are fed to the real driver's
        /// UpdateContacts only after the frame's final GPU masks have been exported:
        ///   rect-contact-inside  -> VisibleInsideMask: center visible, corner hidden
        ///   rect-contact-outside -> VisibleOutsideMask: center hidden, corner visible
        ///   rect-contact-normal  -> no mask: both visible
        /// A hidden planet must produce neither a held slot, a GPU touch, nor hover state.
        /// </summary>
        private IEnumerator RectContactMask()
        {
            string scenario = Loc("scenario");
            Directory.CreateDirectory(scenario);
            string chart = Path.Combine(scenario, "level.adofai");
            var level = new LevelData();
            File.WriteAllText(chart, level.Encode());
            bool nativeMask = !string.Equals(_mode, "rect-contact-normal", StringComparison.Ordinal);
            if (nativeMask) WriteCircleMaskPng(Path.Combine(scenario, "mask_circle.png"));

            _editor.OpenLevel(chart);
            yield return Ready();
            float wait = Time.realtimeSinceStartup;
            while (!EventRegistry.TryGetById("pev.noise-field", out _) &&
                   Time.realtimeSinceStartup - wait < 10f) yield return null;
            Require(EventRegistry.TryGetById("pev.noise-field", out _), "NoiseField registered");

            _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
            var nfType = EventRegistry.GetVirtualType("pev.noise-field");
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
            Require(nfRow != null, "NoiseField row added for contact test");
            SetParams(nfRow, "noise-contact-" + _mode, new List<KeyValuePair<string, object>>
            {
                new KeyValuePair<string, object>("shape", "Rect"),
                new KeyValuePair<string, object>("emitterTag", ""),
                new KeyValuePair<string, object>("coastWidth", 0.05f),
                new KeyValuePair<string, object>("outlineWidth", 0.01f),
                new KeyValuePair<string, object>("animationSpeed", 0f)
            });

            scrVisualDecoration nfDeco = scrDecorationManager.GetDecoration(nfRow) as scrVisualDecoration;
            scrVisualDecoration maskDeco = null;
            if (nativeMask)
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
                maskDeco = scrDecorationManager.GetDecoration(mask) as scrVisualDecoration;
                Require(maskDeco != null && maskDeco.spriteMask != null, "circular native mask created");
                var maskingType = _mode.EndsWith("-outside", StringComparison.Ordinal)
                    ? MaskingType.VisibleOutsideMask
                    : MaskingType.VisibleInsideMask;
                nfRow["maskingType"] = maskingType;
                nfRow["maskingTarget"] = "mask_circle";
                Require(nfDeco != null, "NoiseField native decoration found");
                nfDeco.SetMaskingType(maskingType);
                nfDeco.SetMaskingTarget("mask_circle");
            }

            _editor.DeselectAllDecorations();
            yield return new WaitForSecondsRealtime(1.5f);
            yield return new WaitForEndOfFrame();
            Camera cam = ActiveCamera();
            Require(cam != null && cam.orthographic && cam.pixelWidth > 0 && cam.pixelHeight > 0,
                "orthographic camera available for contact visibility");

            object driver = FindNoisePreviewDriver();
            Require(driver != null, "NoiseField preview driver available");
            var driverType = driver.GetType();
            var layers = (IDictionary)driverType.GetField("_layers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(driver);
            object layer = null;
            foreach (DictionaryEntry entry in layers) { layer = entry.Value; break; }
            Require(layer != null, "NoiseField preview layer rendered for contact test");
            var layerType = layer.GetType();
            object key = layerType.GetField("Key", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(layer);
            int maskMode = Convert.ToInt32(key.GetType().GetField("MaskMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(key));
            int expectedMaskMode = _mode.EndsWith("-inside", StringComparison.Ordinal) ? 2
                : _mode.EndsWith("-outside", StringComparison.Ordinal) ? 3 : 0;
            Require(maskMode == expectedMaskMode, "layer native mask mode=" + maskMode + " expected=" + expectedMaskMode);

            var areas = (IList)layerType.GetField("Areas", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(layer);
            Require(areas.Count == 1, "single Rect noise area available for contact test");
            object area = areas[0];
            object gpu = area.GetType().GetField("Gpu", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(area);
            var gpuType = gpu.GetType();
            float cx = (float)gpuType.GetField("cx").GetValue(gpu);
            float cy = (float)gpuType.GetField("cy").GetValue(gpu);
            float hx = (float)gpuType.GetField("hx").GetValue(gpu);
            float hy = (float)gpuType.GetField("hy").GetValue(gpu);
            float aspect = cam.aspect;
            Vector2 centerVp = new Vector2((cx + 1f) * 0.5f, (cy * aspect + 1f) * 0.5f);
            float cornerX = cx + hx * 0.75f;
            float cornerY = cy + hy * 0.75f;
            Vector2 cornerVp = new Vector2((cornerX + 1f) * 0.5f, (cornerY * aspect + 1f) * 0.5f);
            Require(centerVp.x > 0f && centerVp.x < 1f && centerVp.y > 0f && centerVp.y < 1f &&
                    cornerVp.x > 0f && cornerVp.x < 1f && cornerVp.y > 0f && cornerVp.y < 1f,
                "contact probe points project inside the camera viewport");
            Write("contact_probe=centerVp=" + centerVp.ToString("0.####") + " cornerVp=" + cornerVp.ToString("0.####") +
                  " rectHalf=" + hx.ToString("0.###") + "x" + hy.ToString("0.###") + " aspect=" + aspect.ToString("0.####"));

            float centerPx = centerVp.x * cam.pixelWidth, centerPy = centerVp.y * cam.pixelHeight;
            float cornerPx = cornerVp.x * cam.pixelWidth, cornerPy = cornerVp.y * cam.pixelHeight;
            if (nativeMask)
            {
                var sprite = maskDeco.spriteRenderer.sprite;
                Transform transform = maskDeco.spriteRenderer.transform;
                Vector3 centerWorld = transform.TransformPoint(sprite.bounds.center);
                float radiusWorld = sprite.bounds.extents.x * Mathf.Abs(transform.lossyScale.x) * Mathf.Sqrt(0.62f);
                Vector3 maskVp = cam.WorldToViewportPoint(centerWorld);
                float maskCx = maskVp.x * cam.pixelWidth, maskCy = maskVp.y * cam.pixelHeight;
                float radiusPx = radiusWorld * cam.pixelHeight / (2f * cam.orthographicSize);
                float centerDistance = Mathf.Sqrt((centerPx - maskCx) * (centerPx - maskCx) + (centerPy - maskCy) * (centerPy - maskCy));
                float cornerDistance = Mathf.Sqrt((cornerPx - maskCx) * (cornerPx - maskCx) + (cornerPy - maskCy) * (cornerPy - maskCy));
                Write("contact_mask_geometry=maskCenterPx=" + maskCx.ToString("0.###") + "," + maskCy.ToString("0.###") +
                      " radiusPx=" + radiusPx.ToString("0.###") +
                      " centerDistance=" + centerDistance.ToString("0.###") +
                      " cornerDistance=" + cornerDistance.ToString("0.###"));
                Require(centerDistance <= radiusPx - 4f, "center probe lies inside the native circle mask");
                Require(cornerDistance >= radiusPx + 4f, "corner probe lies outside the native circle mask with margin");
            }

            var update = driverType.GetMethod("UpdateContacts", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(update != null, "NoiseField.UpdateContacts available for contact regression");
            float worldHeight = 2f * cam.orthographicSize;
            var centerPlanet = new PlanetSnapshot(0, Vector3.zero, centerVp, 0.1f, false);
            var cornerPlanet = new PlanetSnapshot(1, Vector3.zero, cornerVp, 0.1f, false);
            var both = new List<PlanetSnapshot> { centerPlanet, cornerPlanet };

            bool expectCenter, expectCorner;
            if (_mode == "rect-contact-inside") { expectCenter = true; expectCorner = false; }
            else if (_mode == "rect-contact-outside") { expectCenter = false; expectCorner = true; }
            else { expectCenter = true; expectCorner = true; }
            int expectedCount = (expectCenter ? 1 : 0) + (expectCorner ? 1 : 0);
            var expectedIds = new List<int>();
            if (expectCenter) expectedIds.Add(0);
            if (expectCorner) expectedIds.Add(1);
            Write("contact_expect=mode=" + _mode + " center=" + expectCenter + " corner=" + expectCorner +
                  " visibleCount=" + expectedCount);

            var first = ResetAndInvokeContacts(driver, update, layer, 20f, cam, worldHeight, both);
            Write("contact_first=hover=" + first.Hover + " contactCount=" + first.Count +
                  " slots=" + first.Slots.Count + " gpuTouches=" + first.Touches.Count);
            Require(first.Count == expectedCount, "visible contacts counted=" + first.Count + " expected=" + expectedCount);
            Require(first.Hover == (expectedCount > 0), "hover state follows visible contacts only");
            Require(first.Slots.Count == expectedCount, "contact slots allocated only for visible planets");
            foreach (int id in expectedIds)
            {
                bool found = false;
                foreach (var slot in first.Slots)
                {
                    bool held = (bool)slot.GetType().GetField("Held", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(slot);
                    int planetId = (int)slot.GetType().GetField("PlanetId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(slot);
                    if (held && planetId == id) { found = true; break; }
                }
                Require(found, "visible contact slot held for planet " + id);
            }

            // Second update inside the 0.1 s fade-in: newly held contacts now emit GPU touches.
            // No reset between these two calls; GpuTouches was empty after the first (Scale == 0).
            object[] secondArgs = { layer, 20.05f, cam.aspect, 10f / worldHeight, both, 0 };
            bool secondHover = (bool)update.Invoke(driver, secondArgs);
            int secondCount = (int)secondArgs[5];
            var secondTouches = (IList)layerType.GetField("GpuTouches", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(layer);
            Write("contact_second=hover=" + secondHover + " contactCount=" + secondCount +
                  " gpuTouches=" + secondTouches.Count);
            Require(secondCount == expectedCount, "fade-in contact count remains gated=" + secondCount);
            Require(secondHover == (expectedCount > 0), "fade-in hover remains gated");
            Require(secondTouches.Count == expectedCount, "GPU touch ripples generated only for visible planets=" + secondTouches.Count);

            if (nativeMask)
            {
                // Only the masked-out planet: there must be no contact slot to fade, no GPU
                // touch, and no hover shader switch at all.
                var hidden = new List<PlanetSnapshot> { expectCenter ? cornerPlanet : centerPlanet };
                var hiddenFirst = ResetAndInvokeContacts(driver, update, layer, 21f, cam, worldHeight, hidden);
                object[] hiddenSecondArgs = { layer, 21.05f, cam.aspect, 10f / worldHeight, hidden, 0 };
                bool hiddenHover = (bool)update.Invoke(driver, hiddenSecondArgs);
                int hiddenCount = (int)hiddenSecondArgs[5];
                var hiddenTouches = (IList)layerType.GetField("GpuTouches", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(layer);
                Write("contact_hidden_only=firstHover=" + hiddenFirst.Hover + " firstCount=" + hiddenFirst.Count +
                      " secondHover=" + hiddenHover + " secondCount=" + hiddenCount +
                      " slots=" + hiddenFirst.Slots.Count + " gpuTouches=" + hiddenTouches.Count);
                Require(hiddenFirst.Count == 0 && hiddenCount == 0, "masked-out planet never produces a contact");
                Require(!hiddenFirst.Hover && !hiddenHover, "masked-out planet never switches to hover shader");
                Require(hiddenFirst.Slots.Count == 0 && hiddenTouches.Count == 0,
                    "masked-out planet produces no contact slot or GPU touch ripple");
            }
            yield return null;
        }
    }
}
