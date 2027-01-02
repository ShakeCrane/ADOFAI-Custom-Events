using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ADOFAI;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe : MonoBehaviour
    {
        private const int PixelChannelThreshold = 8;

        private IEnumerator VerifyNoisePixels(LevelEvent nfRow, scrVisualDecoration maskVisual,
            bool masked, bool outside, bool textMode)
        {
            yield return new WaitForEndOfFrame();
            Camera cam = ActiveCamera();
            Require(cam != null && cam.orthographic, "orthographic game camera available for pixel comparison");
            const int width = 960, height = 540;

            var packages = LoadedPackages();
            var package = packages.FirstOrDefault(p => p.PackageId == "pev.noise-field");
            object module = package != null ? UnwrapNativeModule(package.NativeModule, "NoiseFieldModule") : null;
            Require(module != null && module.GetType().Name == "NoiseFieldModule",
                "NoiseField native provider module loaded");
            var moduleType = module.GetType();
            var compute = moduleType.GetField("_compute", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(module) as ComputeShader;
            var shaders = moduleType.GetField("_shaders", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(module) as IDictionary;
            var shaderNames = new List<string>();
            if (shaders != null)
                foreach (DictionaryEntry entry in shaders)
                {
                    var shader = entry.Value as Shader;
                    if (shader != null) shaderNames.Add(shader.name);
                }
            bool disableV15 = ADOBase.controller != null && ADOBase.controller.disableV15Features;
            Write("pixel_provider=" + moduleType.FullName +
                  " package=pev.noise-field" +
                  " compute=" + (compute != null ? compute.name : "<missing>") +
                  " shaders=" + shaderNames.Count +
                  " shader_names=" + string.Join("|", shaderNames.OrderBy(n => n, StringComparer.Ordinal)) +
                  " loaded_packages=" + string.Join("|", packages.Select(p => p.PackageId)) +
                  " DisableV15Features=" + (disableV15 ? "True" : "False") +
                  " camera=" + cam.name + " size=" + cam.pixelWidth + "x" + cam.pixelHeight +
                  " mode=" + _mode);
            Require(compute != null, "NoiseField compute shader available");
            Require(shaderNames.Count > 0, "NoiseField render shader variants available");

            var roots = Resources.FindObjectsOfTypeAll<GameObject>()
                .Where(g => g != null && g.name.StartsWith("PEV.NF.Layer.", StringComparison.Ordinal))
                .Distinct().ToArray();
            var activeRoots = roots.Where(g => g.activeSelf).ToArray();
            Write("pixel_layers=" + string.Join("|", roots.Select(g => g.name + (g.activeSelf ? ":on" : ":off"))));
            Require(activeRoots.Length > 0, "NoiseField preview GPU layer is active (no missing preview)");

            int frameBefore = Time.frameCount;
            Color32[] baseline;
            Color32[] baselineRepeat;
            Color32[] frame;
            var canvases = Resources.FindObjectsOfTypeAll<Canvas>()
                .Where(c => c != null && c.enabled && c.gameObject.activeInHierarchy).Distinct().ToArray();
            var canvasStates = canvases.Select(c => c.enabled).ToArray();
            try
            {
                foreach (var root in activeRoots) root.SetActive(false);
                // Hide HUD canvases during the pixel comparison so key hints, zoom buttons and
                // other editor HUD overlays cannot be mistaken for NoiseField pixels.
                foreach (var canvas in canvases) canvas.enabled = false;
                baseline = CaptureCameraRgb(cam, width, height);
                // A second OFF render measures renderer/UI/anti-aliasing jitter without
                // NoiseField. Pixels unstable between two OFF frames are excluded from the
                // mask-leak assertion so UI/AA shimmer is never misclassified as leakage.
                baselineRepeat = CaptureCameraRgb(cam, width, height);
                foreach (var root in activeRoots) if (root != null) root.SetActive(true);
                frame = CaptureCameraRgb(cam, width, height);
            }
            finally
            {
                foreach (var root in activeRoots) if (root != null) root.SetActive(true);
                for (int i = 0; i < canvases.Length; i++) if (canvases[i] != null) canvases[i].enabled = canvasStates[i];
            }
            bool sameFrame = frameBefore == Time.frameCount;
            Require(sameFrame, "baseline(off)/frame(on) captured in the same rendered frame=" + frameBefore);

            var diff = new Color32[width * height];
            int totalChanged = 0, unstablePixels = 0;
            for (int i = 0; i < frame.Length; i++)
            {
                bool unstable = IsChanged(baseline[i], baselineRepeat[i]);
                bool changed = !unstable && IsChanged(baseline[i], frame[i]);
                if (changed)
                {
                    totalChanged++;
                    diff[i] = new Color32(255, 64, 64, 255);
                }
                else if (unstable)
                {
                    unstablePixels++;
                    diff[i] = new Color32(64, 64, 64, 255);
                }
                else diff[i] = new Color32(0, 0, 0, 255);
            }
            string baselinePath = Loc(_mode + "-baseline.png");
            string framePath = Loc(_mode + ".png");
            string diffPath = Loc(_mode + "-diff.png");
            SaveRgbPng(baselinePath, baseline, width, height);
            SaveRgbPng(framePath, frame, width, height);
            SaveRgbPng(diffPath, diff, width, height);
            Write("pixel_png_baseline=" + baselinePath);
            Write("pixel_png_frame=" + framePath);
            Write("pixel_png_diff=" + diffPath);
            Write("pixel_changed_total=" + totalChanged + "/" + frame.Length +
                  " unstable_baseline_pixels=" + unstablePixels + " channel_threshold=" + PixelChannelThreshold);
            // Missing shader/preview or a no-op render is always a hard failure.
            Require(totalChanged > 0, "NoiseField changed pixels > 0 (baseline off vs frame on)");

            if (masked)
            {
                Require(maskVisual != null && maskVisual.spriteRenderer != null &&
                        maskVisual.spriteRenderer.sprite != null,
                    "circular mask native sprite renderer available for pixel classification");
                var renderer = maskVisual.spriteRenderer;
                var sprite = renderer.sprite;
                Transform transform = renderer.transform;
                Vector3 centerWorld = transform.TransformPoint(sprite.bounds.center);
                // mask_circle.png clears alpha outside dx^2+dy^2 <= 0.62 of the sprite half-size.
                float radiusWorld = sprite.bounds.extents.x * Mathf.Abs(transform.lossyScale.x) * Mathf.Sqrt(0.62f);
                float pixelsPerWorld = height / (2f * cam.orthographicSize);
                Vector3 viewport = cam.WorldToViewportPoint(centerWorld);
                float cx = viewport.x * width;
                float cy = viewport.y * height;
                float radiusPx = radiusWorld * pixelsPerWorld;
                // The mask radius is derived from sprite bounds and alpha cutoff; allow a 4 px
                // anti-aliasing/filtering band around the analytic edge so subpixel rasterization
                // does not register as leakage. Real leaks beyond this band still fail hard.
                const float boundaryMarginPx = 4f;
                Write("pixel_mask_geometry=center=" + cx.ToString("0.###") + "," + cy.ToString("0.###") +
                      " radiusPx=" + radiusPx.ToString("0.###") +
                      " radiusWorld=" + radiusWorld.ToString("0.####") +
                      " marginPx=" + boundaryMarginPx +
                      " sprite=" + sprite.name +
                      " spriteBounds=" + sprite.bounds.size.ToString() +
                      " lossyScale=" + transform.lossyScale.ToString() +
                      " rawMaskScale=" + maskVisual.sourceLevelEvent.Get<Vector2>("scale").ToString());
                Require(viewport.z > 0 && radiusPx > 4f && cx > 0 && cx < width && cy > 0 && cy < height,
                    "circular mask projects visibly into the 960x540 camera frame");

                int insideChanged = 0, outsideChanged = 0, insideTotal = 0, outsideTotal = 0, boundary = 0;
                int insideUnstable = 0, outsideUnstable = 0;
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        double dx = x + 0.5 - cx;
                        double dy = y + 0.5 - cy;
                        double distance = Math.Sqrt(dx * dx + dy * dy);
                        bool inside = distance <= radiusPx - boundaryMarginPx;
                        bool outsideMask = distance >= radiusPx + boundaryMarginPx;
                        if (!inside && !outsideMask) { boundary++; continue; }
                        bool unstable = IsChanged(baseline[y * width + x], baselineRepeat[y * width + x]);
                        bool changed = !unstable && IsChanged(baseline[y * width + x], frame[y * width + x]);
                        if (inside)
                        {
                            insideTotal++;
                            if (unstable) insideUnstable++;
                            if (changed) insideChanged++;
                        }
                        else
                        {
                            outsideTotal++;
                            if (unstable) outsideUnstable++;
                            if (changed) outsideChanged++;
                        }
                    }
                }
                int threshold = textMode ? 8 : 24;
                Write("pixel_counts=mode=" + _mode + " masked=" + masked + " outside=" + outside +
                      " text=" + textMode + " invert=" + (_mode.IndexOf("invert", StringComparison.Ordinal) >= 0) +
                      " inside_changed=" + insideChanged + " outside_changed=" + outsideChanged +
                      " inside_unstable=" + insideUnstable + " outside_unstable=" + outsideUnstable +
                      " inside_total=" + insideTotal + " outside_total=" + outsideTotal +
                      " boundary_ignored=" + boundary + " threshold_gt=" + threshold);
                Require(insideTotal > 0 && outsideTotal > 0, "circular mask classification has both inside and outside pixels");
                if (outside)
                {
                    Require(outsideChanged > threshold,
                        "outside-mask changed pixels " + outsideChanged + " > " + threshold);
                    Require(insideChanged == 0,
                        "inside-mask changed pixels are exactly zero, got " + insideChanged);
                }
                else
                {
                    Require(insideChanged > threshold,
                        "inside-mask changed pixels " + insideChanged + " > " + threshold);
                    Require(outsideChanged == 0,
                        "outside-mask changed pixels are exactly zero, got " + outsideChanged);
                }
            }
            else
            {
                int threshold = textMode ? 8 : 24;
                Write("pixel_counts=mode=" + _mode + " masked=False outside=False text=" + textMode +
                      " total_changed=" + totalChanged + " threshold_gt=" + threshold);
                Require(totalChanged > threshold,
                    "unmasked changed pixels " + totalChanged + " > " + threshold);
            }
            yield return null;
        }

        private static bool IsChanged(Color32 a, Color32 b)
        {
            return Math.Abs(a.r - b.r) > PixelChannelThreshold ||
                   Math.Abs(a.g - b.g) > PixelChannelThreshold ||
                   Math.Abs(a.b - b.b) > PixelChannelThreshold;
        }
    }
}
