using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.EventSDK.Visual;
using UnityEngine;

namespace PEV.Events.BlackHole
{
    /// <summary>
    /// Self-contained Black Hole gravitational-lens decoration .event module.
    /// Uses BlackHole.compute when a valid GPU kernel is present, and seamlessly falls back to
    /// fast native C# field baking feeding Hidden/PEV/BlackHole so it works on any GPU/bundle.
    /// Zero code in PEV.Core.
    /// </summary>
    public sealed class BlackHoleModule : IPevEventModule
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct HoleData
        {
            public float centerX, centerY, halfX, halfY, angle;
            public float distortion, radiusScale, coreSize, ringWidth, ringIntensity, falloff, opacity;
            public float red, green, blue, padding;
        }

        private IPackageContext _pkg;
        private ICoreServices _core;
        private ComputeShader _compute;
        private bool _computeKernelValid;
        private int _lensKernel = -1;
        private Shader _shader;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
            // Export-only scope: bundles are intentionally unavailable and no runtime renders.
            if (core.HasCapability("scope.export-only")) return;
            var bundle = _pkg.Assets.LoadAssetBundle("assets/blackhole.bundle");
            if (bundle != null)
            {
                foreach (var c in bundle.LoadAllAssets<ComputeShader>()) { _compute = c; break; }
                foreach (var s in bundle.LoadAllAssets<Shader>()) { _shader = s; break; }
            }
            if (_compute != null && SystemInfo.supportsComputeShaders)
            {
                try
                {
                    int k = _compute.FindKernel("BuildLensData");
                    _computeKernelValid = k >= 0 && _compute.IsSupported(k);
                    if (_computeKernelValid) _lensKernel = k;
                }
                catch { _computeKernelValid = false; }
            }
            if (_shader == null)
                _pkg.Log.Warn("BlackHole fragment shader missing from assets/blackhole.bundle");
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) =>
            (session != null && session.IsCompileOnly) ? null : new BlackHoleDriver(this);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new BlackHoleDriver(this);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
        public void Dispose() { _compute = null; _shader = null; _computeKernelValid = false; _lensKernel = -1; }

        private sealed class BlackHoleDepthLayer : IDisposable
        {
            internal readonly int SortingLayerId;
            internal readonly int SortingOrder;
            internal readonly List<HoleData> Holes = new List<HoleData>();
            internal ComputeBuffer Buffer;
            internal RenderTexture LensRt, StyleRt, ColorRt;
            internal Texture2D LensCpu, StyleCpu, ColorCpu;
            internal Color32[] LensPixels, StylePixels, ColorPixels;
            internal Material Mat;
            internal GameObject Quad;
            internal MeshRenderer Renderer;
            internal int IdleFrames;

            internal BlackHoleDepthLayer(Shader shader, int sortingLayerId, int sortingOrder)
            {
                SortingLayerId = sortingLayerId;
                SortingOrder = sortingOrder;
                if (shader != null)
                {
                    Mat = new Material(shader);
                    Quad = QuadVisualHelpers.CreateQuad($"PEV.BlackHole.Layer.{sortingLayerId}.{sortingOrder}", Mat, out Renderer);
                    UnityEngine.Object.DontDestroyOnLoad(Quad);
                    Quad.SetActive(false);
                }
            }

            internal void Hide() => QuadVisualHelpers.SyncFullscreenQuad(Quad, Renderer, null, 0, 0, visible: false);

            public void Dispose()
            {
                Hide();
                Buffer?.Release(); Buffer = null;
                if (LensRt != null) { LensRt.Release(); UnityEngine.Object.Destroy(LensRt); LensRt = null; }
                if (StyleRt != null) { StyleRt.Release(); UnityEngine.Object.Destroy(StyleRt); StyleRt = null; }
                if (ColorRt != null) { ColorRt.Release(); UnityEngine.Object.Destroy(ColorRt); ColorRt = null; }
                if (LensCpu != null) { UnityEngine.Object.Destroy(LensCpu); LensCpu = null; }
                if (StyleCpu != null) { UnityEngine.Object.Destroy(StyleCpu); StyleCpu = null; }
                if (ColorCpu != null) { UnityEngine.Object.Destroy(ColorCpu); ColorCpu = null; }
                if (Quad != null) { UnityEngine.Object.Destroy(Quad); Quad = null; }
                if (Mat != null) { UnityEngine.Object.Destroy(Mat); Mat = null; }
            }
        }

        private sealed class BlackHoleDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly BlackHoleModule _mod;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private readonly Dictionary<long, BlackHoleDepthLayer> _layers = new Dictionary<long, BlackHoleDepthLayer>();
            private float _time;

            internal BlackHoleDriver(BlackHoleModule mod)
            {
                _mod = mod;
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) => _instances = instances ?? Array.Empty<IParamSnapshot>();
            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) { }
            public void OnFrameUpdate(FrameContext ctx) { _time = (float)ctx.SongPositionSeconds; }
            public void OnLateUpdate(FrameContext ctx) => RenderFrame();
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(RewindContext ctx) => HideAll();

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances) => _instances = instances ?? Array.Empty<IParamSnapshot>();
            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float dt) { _time += dt; }
            public void OnEditorLateUpdate(float dt) => RenderFrame();

            private void RenderFrame()
            {
                Camera cam = _mod._core.DecorationVisuals.MainCamera;
                if (cam == null || _mod._shader == null || _instances == null || _instances.Count == 0)
                {
                    HideAll();
                    return;
                }

                foreach (var l in _layers.Values) l.Holes.Clear();

                float aspect = Mathf.Max(0.1f, cam.aspect);
                for (int i = 0; i < _instances.Count; i++)
                {
                    var inst = _instances[i];
                    if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                    // Single lookup per instance per frame: TryGetVisual yields everything the
                    // direct viewport projection below needs, so no second resolve is required.
                    if (!_mod._core.DecorationVisuals.TryGetVisual(inst.Uid, out var vis) || !vis.IsVisible) continue;
                    if (vis.Transform == null) continue;

                    // Project the oriented quad directly instead of the clamped host AABB helper:
                    // the lens needs the true off-screen center/radius when a hole partially or fully
                    // straddles a viewport edge, and the smaller half-extent defines its radius.
                    Transform baseTr = vis.NativeRenderer != null ? vis.NativeRenderer.transform : vis.Transform;
                    Vector3 c = baseTr.position;
                    Vector3 right = baseTr.right * (0.5f * Mathf.Abs(baseTr.lossyScale.x));
                    Vector3 up = baseTr.up * (0.5f * Mathf.Abs(baseTr.lossyScale.y));

                    Vector3 p0 = cam.WorldToViewportPoint(c - right - up);
                    Vector3 p1 = cam.WorldToViewportPoint(c + right - up);
                    Vector3 p2 = cam.WorldToViewportPoint(c - right + up);
                    Vector3 p3 = cam.WorldToViewportPoint(c + right + up);
                    if (!Finite(p0.z) || !Finite(p1.z) || !Finite(p2.z) || !Finite(p3.z)) continue;
                    if (p0.z <= 0f && p1.z <= 0f && p2.z <= 0f && p3.z <= 0f) continue;

                    // Viewport-space oriented axes: unclamped, so edge/center-of-screen holes keep
                    // their exact geometry; rotation projects as a real rotated ellipse rather than
                    // an inflated axis-aligned box.
                    float minX = Mathf.Min(Mathf.Min(p0.x, p1.x), Mathf.Min(p2.x, p3.x));
                    float maxX = Mathf.Max(Mathf.Max(p0.x, p1.x), Mathf.Max(p2.x, p3.x));
                    float minY = Mathf.Min(Mathf.Min(p0.y, p1.y), Mathf.Min(p2.y, p3.y));
                    float maxY = Mathf.Max(Mathf.Max(p0.y, p1.y), Mathf.Max(p2.y, p3.y));
                    if (maxX <= 0f || minX >= 1f || maxY <= 0f || minY >= 1f) continue;

                    // Exact oriented center/half-extents: center from the projected quad centre,
                    // half-extents from projected edge midpoints of the rotated quad.
                    Vector3 cVp = cam.WorldToViewportPoint(c);
                    Vector3 eX = cam.WorldToViewportPoint(c + right);
                    Vector3 eY = cam.WorldToViewportPoint(c + up);
                    float cx = cVp.x, cy = cVp.y;
                    float hx = Mathf.Max(Mathf.Abs(eX.x - cVp.x), Mathf.Abs(eY.x - cVp.x));
                    float hy = Mathf.Max(Mathf.Abs(eX.y - cVp.y), Mathf.Abs(eY.y - cVp.y));
                    // Rotate the sampling frame into the quad's local axes so radiusScale acts on
                    // the true minor axis regardless of decoration rotation.
                    float angle = baseTr.eulerAngles.z * Mathf.Deg2Rad;

                    long key = ((long)vis.SortingLayerId << 32) | (uint)vis.SortingOrder;
                    if (!_layers.TryGetValue(key, out var layer))
                        _layers[key] = layer = new BlackHoleDepthLayer(_mod._shader, vis.SortingLayerId, vis.SortingOrder);

                    Color tint = vis.Tint;
                    layer.Holes.Add(new HoleData
                    {
                        centerX = cx * 2f - 1f,
                        centerY = (cy * 2f - 1f) / aspect,
                        halfX = hx * 2f,
                        halfY = hy * 2f / aspect,
                        angle = angle,
                        distortion = inst.GetFloat("distortion", 1f),
                        radiusScale = inst.GetFloat("radiusScale", 1f),
                        coreSize = inst.GetFloat("coreSize", 0.26f),
                        ringWidth = inst.GetFloat("ringWidth", 0.06f),
                        ringIntensity = inst.GetFloat("ringIntensity", 1.6f),
                        falloff = inst.GetFloat("falloff", 1.8f),
                        opacity = vis.Opacity,
                        red = tint.r,
                        green = tint.g,
                        blue = tint.b,
                        padding = 0f
                    });
                }

                List<long> staleKeys = null;
                var timeVec = new Vector4(_time * 0.05f, _time, _time * 2f, _time * 3f);
                foreach (var kv in _layers)
                {
                    var layer = kv.Value;
                    if (layer.Holes.Count == 0 || layer.Mat == null)
                    {
                        layer.Hide();
                        if (++layer.IdleFrames > 120)
                            (staleKeys ?? (staleKeys = new List<long>())).Add(kv.Key);
                        continue;
                    }
                    layer.IdleFrames = 0;

                    if (_mod._computeKernelValid && _mod._compute != null)
                        DispatchGpu(layer, cam, aspect);
                    else
                        BakeCpu(layer, aspect);

                    layer.Mat.SetVector("_PEVTime", timeVec);
                    QuadVisualHelpers.SyncFullscreenQuad(layer.Quad, layer.Renderer, cam, layer.SortingLayerId, layer.SortingOrder, visible: true);
                }

                if (staleKeys != null)
                {
                    for (int i = 0; i < staleKeys.Count; i++)
                    {
                        _layers[staleKeys[i]].Dispose();
                        _layers.Remove(staleKeys[i]);
                    }
                }
            }

            private void DispatchGpu(BlackHoleDepthLayer layer, Camera cam, float aspect)
            {
                int w = Mathf.Clamp(cam.pixelWidth / 2, 160, 1920);
                int h = Mathf.Clamp(cam.pixelHeight / 2, 90, 1080);
                layer.LensRt = QuadVisualHelpers.EnsureRenderTexture(layer.LensRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
                layer.StyleRt = QuadVisualHelpers.EnsureRenderTexture(layer.StyleRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
                layer.ColorRt = QuadVisualHelpers.EnsureRenderTexture(layer.ColorRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);

                if (layer.Buffer == null || layer.Buffer.count < layer.Holes.Count)
                {
                    layer.Buffer?.Release();
                    layer.Buffer = new ComputeBuffer(Mathf.Max(8, layer.Holes.Count), 64);
                }
                layer.Buffer.SetData(layer.Holes);

                int kernel = _mod._lensKernel >= 0 ? _mod._lensKernel : _mod._compute.FindKernel("BuildLensData");
                _mod._compute.SetInts("_Dimensions", w, h);
                _mod._compute.SetInt("_HoleCount", layer.Holes.Count);
                _mod._compute.SetFloat("_Aspect", aspect);
                _mod._compute.SetBuffer(kernel, "_Holes", layer.Buffer);
                _mod._compute.SetTexture(kernel, "_LensData", layer.LensRt);
                _mod._compute.SetTexture(kernel, "_StyleData", layer.StyleRt);
                _mod._compute.SetTexture(kernel, "_ColorData", layer.ColorRt);
                _mod._compute.Dispatch(kernel, (w + 7) / 8, (h + 7) / 8, 1);

                layer.Mat.SetTexture("_LensData", layer.LensRt);
                layer.Mat.SetTexture("_StyleData", layer.StyleRt);
                layer.Mat.SetTexture("_ColorData", layer.ColorRt);
            }

            private void BakeCpu(BlackHoleDepthLayer layer, float aspect)
            {
                const int w = 160, h = 90;
                if (layer.LensCpu == null)
                {
                    layer.LensCpu = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    layer.StyleCpu = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    layer.ColorCpu = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    layer.LensPixels = new Color32[w * h];
                    layer.StylePixels = new Color32[w * h];
                    layer.ColorPixels = new Color32[w * h];
                }

                float invAspect = 1f / Mathf.Max(aspect, 0.01f);
                var neutralLens = new Color32(128, 128, 255, 0);
                var zero = new Color32(0, 0, 0, 0);

                for (int y = 0; y < h; y++)
                {
                    float py = (((y + 0.5f) / h) * 2f - 1f) * invAspect;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float px = ((x + 0.5f) / w) * 2f - 1f;
                        float bestR = 2f;
                        int bestIdx = -1;
                        float bestDx = 0f, bestDy = 0f, bestDist = 0f, bestRad = 0f;

                        for (int i = 0; i < layer.Holes.Count; i++)
                        {
                            var hole = layer.Holes[i];
                            float rad = Mathf.Min(Mathf.Abs(hole.halfX), Mathf.Abs(hole.halfY)) * Mathf.Clamp(hole.radiusScale, 0.2f, 1f);
                            if (rad <= 1e-5f) continue;
                            float dx = px - hole.centerX;
                            float dy = py - hole.centerY;
                            if (Mathf.Abs(dx) > rad || Mathf.Abs(dy) > rad) continue;
                            float dist = Mathf.Sqrt(dx * dx + dy * dy);
                            float nr = dist / rad;
                            if (nr <= 1f && nr < bestR)
                            {
                                bestR = nr; bestIdx = i; bestDx = dx; bestDy = dy; bestDist = dist; bestRad = rad;
                            }
                        }

                        if (bestIdx < 0)
                        {
                            layer.LensPixels[row + x] = neutralLens;
                            layer.StylePixels[row + x] = zero;
                            layer.ColorPixels[row + x] = zero;
                            continue;
                        }

                        var hData = layer.Holes[bestIdx];
                        float core = Mathf.Clamp(hData.coreSize, 0.08f, 0.65f);
                        float rw = Mathf.Clamp(hData.ringWidth, 0.015f, 0.2f);
                        float edgeFade = 1f - Mathf.SmoothStep(0.94f, 1f, bestR);
                        float rp = Mathf.Clamp01((bestR - core) / Mathf.Max(1f - core, 0.001f));
                        float infl = Mathf.Pow(Mathf.Clamp01(1f - rp), Mathf.Clamp(hData.falloff, 0.5f, 4f));
                        float bend = Mathf.Clamp(hData.distortion, 0f, 2.5f) * bestRad * 0.08f * infl / Mathf.Max(bestR, 0.18f);
                        float invD = 1f / Mathf.Max(bestDist, 1e-5f);
                        float offU = Mathf.Clamp(bestDx * invD * bend * 0.5f, -0.075f, 0.075f);
                        float offV = Mathf.Clamp(bestDy * invD * bend * aspect * 0.5f, -0.075f, 0.075f);

                        layer.LensPixels[row + x] = new Color32(
                            ToByte(0.5f + offU / 0.15f),
                            ToByte(0.5f + offV / 0.15f),
                            ToByte(bestR),
                            ToByte(hData.opacity * edgeFade));
                        layer.StylePixels[row + x] = new Color32(
                            ToByte(core),
                            ToByte(rw),
                            ToByte(Mathf.Clamp01(hData.ringIntensity / 3f)),
                            255);
                        layer.ColorPixels[row + x] = new Color32(
                            ToByte(hData.red),
                            ToByte(hData.green),
                            ToByte(hData.blue),
                            255);
                    }
                }

                layer.LensCpu.SetPixels32(layer.LensPixels); layer.LensCpu.Apply(false, false);
                layer.StyleCpu.SetPixels32(layer.StylePixels); layer.StyleCpu.Apply(false, false);
                layer.ColorCpu.SetPixels32(layer.ColorPixels); layer.ColorCpu.Apply(false, false);

                layer.Mat.SetTexture("_LensData", layer.LensCpu);
                layer.Mat.SetTexture("_StyleData", layer.StyleCpu);
                layer.Mat.SetTexture("_ColorData", layer.ColorCpu);
            }

            private static byte ToByte(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);

            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

            private void HideAll()
            {
                foreach (var l in _layers.Values) l.Hide();
            }

            public void Dispose()
            {
                foreach (var l in _layers.Values) l.Dispose();
                _layers.Clear();
            }
        }
    }
}
