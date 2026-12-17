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
        private Shader _shader;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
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
        public void Dispose() { _compute = null; _shader = null; _computeKernelValid = false; }

        private sealed class BlackHoleDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly BlackHoleModule _mod;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private readonly List<HoleData> _holes = new List<HoleData>();
            private ComputeBuffer _buffer;
            private RenderTexture _lensRt, _styleRt, _colorRt;
            private Texture2D _lensCpu, _styleCpu, _colorCpu;
            private Color32[] _lensPixels, _stylePixels, _colorPixels;
            private Material _mat;
            private GameObject _quad;
            private MeshRenderer _renderer;
            private float _time;

            internal BlackHoleDriver(BlackHoleModule mod)
            {
                _mod = mod;
                if (mod._shader != null)
                {
                    _mat = new Material(mod._shader);
                    _quad = QuadVisualHelpers.CreateQuad("PEV.BlackHole.Layer", _mat, out _renderer);
                    UnityEngine.Object.DontDestroyOnLoad(_quad);
                    _quad.SetActive(false);
                }
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) => _instances = instances ?? Array.Empty<IParamSnapshot>();
            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) { }
            public void OnFrameUpdate(FrameContext ctx) { _time = (float)ctx.SongPositionSeconds; }
            public void OnLateUpdate(FrameContext ctx) => RenderFrame();
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(RewindContext ctx) => Hide();

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances) => _instances = instances ?? Array.Empty<IParamSnapshot>();
            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float dt) { _time += dt; }
            public void OnEditorLateUpdate(float dt) => RenderFrame();

            private void RenderFrame()
            {
                Camera cam = _mod._core.DecorationVisuals.MainCamera;
                if (cam == null || _mat == null || _instances == null || _instances.Count == 0)
                {
                    Hide();
                    return;
                }

                float aspect = Mathf.Max(0.1f, cam.aspect);
                _holes.Clear();
                int sortingLayer = 0, sortingOrder = 0;
                bool hasSort = false;

                for (int i = 0; i < _instances.Count; i++)
                {
                    var inst = _instances[i];
                    if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                    if (!_mod._core.DecorationVisuals.TryGetVisual(inst.Uid, out var vis) || !vis.IsVisible) continue;
                    if (!_mod._core.DecorationVisuals.TryProjectViewportRect(inst.Uid, cam, out var rect)) continue;

                    if (!hasSort) { sortingLayer = vis.SortingLayerId; sortingOrder = vis.SortingOrder; hasSort = true; }

                    Color tint = vis.Tint;
                    _holes.Add(new HoleData
                    {
                        centerX = rect.center.x * 2f - 1f,
                        centerY = (rect.center.y * 2f - 1f) / aspect,
                        halfX = rect.width,
                        halfY = rect.height / aspect,
                        angle = vis.Transform.eulerAngles.z * Mathf.Deg2Rad,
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

                if (_holes.Count == 0) { Hide(); return; }

                if (_mod._computeKernelValid && _mod._compute != null)
                {
                    DispatchGpu(cam, aspect);
                }
                else
                {
                    BakeCpu(aspect);
                }

                _mat.SetVector("_PEVTime", new Vector4(_time * 0.05f, _time, _time * 2f, _time * 3f));
                QuadVisualHelpers.SyncFullscreenQuad(_quad, _renderer, cam, sortingLayer, sortingOrder, visible: true);
            }

            private void DispatchGpu(Camera cam, float aspect)
            {
                int w = Mathf.Clamp(cam.pixelWidth / 2, 160, 1920);
                int h = Mathf.Clamp(cam.pixelHeight / 2, 90, 1080);
                _lensRt = QuadVisualHelpers.EnsureRenderTexture(_lensRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
                _styleRt = QuadVisualHelpers.EnsureRenderTexture(_styleRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
                _colorRt = QuadVisualHelpers.EnsureRenderTexture(_colorRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);

                if (_buffer == null || _buffer.count < _holes.Count)
                {
                    _buffer?.Release();
                    _buffer = new ComputeBuffer(Mathf.Max(8, _holes.Count), 64);
                }
                _buffer.SetData(_holes);

                int kernel = _mod._compute.FindKernel("BuildLensData");
                _mod._compute.SetInts("_Dimensions", w, h);
                _mod._compute.SetInt("_HoleCount", _holes.Count);
                _mod._compute.SetFloat("_Aspect", aspect);
                _mod._compute.SetBuffer(kernel, "_Holes", _buffer);
                _mod._compute.SetTexture(kernel, "_LensData", _lensRt);
                _mod._compute.SetTexture(kernel, "_StyleData", _styleRt);
                _mod._compute.SetTexture(kernel, "_ColorData", _colorRt);
                _mod._compute.Dispatch(kernel, (w + 7) / 8, (h + 7) / 8, 1);

                _mat.SetTexture("_LensData", _lensRt);
                _mat.SetTexture("_StyleData", _styleRt);
                _mat.SetTexture("_ColorData", _colorRt);
            }

            private void BakeCpu(float aspect)
            {
                const int w = 160, h = 90;
                if (_lensCpu == null)
                {
                    _lensCpu = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    _styleCpu = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    _colorCpu = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                    _lensPixels = new Color32[w * h];
                    _stylePixels = new Color32[w * h];
                    _colorPixels = new Color32[w * h];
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

                        for (int i = 0; i < _holes.Count; i++)
                        {
                            var hole = _holes[i];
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
                            _lensPixels[row + x] = neutralLens;
                            _stylePixels[row + x] = zero;
                            _colorPixels[row + x] = zero;
                            continue;
                        }

                        var hData = _holes[bestIdx];
                        float core = Mathf.Clamp(hData.coreSize, 0.08f, 0.65f);
                        float rw = Mathf.Clamp(hData.ringWidth, 0.015f, 0.2f);
                        float edgeFade = 1f - Mathf.SmoothStep(0.94f, 1f, bestR);
                        float rp = Mathf.Clamp01((bestR - core) / Mathf.Max(1f - core, 0.001f));
                        float infl = Mathf.Pow(Mathf.Clamp01(1f - rp), Mathf.Clamp(hData.falloff, 0.5f, 4f));
                        float bend = Mathf.Clamp(hData.distortion, 0f, 2.5f) * bestRad * 0.08f * infl / Mathf.Max(bestR, 0.18f);
                        float invD = 1f / Mathf.Max(bestDist, 1e-5f);
                        float offU = Mathf.Clamp(bestDx * invD * bend * 0.5f, -0.075f, 0.075f);
                        float offV = Mathf.Clamp(bestDy * invD * bend * aspect * 0.5f, -0.075f, 0.075f);

                        _lensPixels[row + x] = new Color32(
                            ToByte(0.5f + offU / 0.15f),
                            ToByte(0.5f + offV / 0.15f),
                            ToByte(bestR),
                            ToByte(hData.opacity * edgeFade));
                        _stylePixels[row + x] = new Color32(
                            ToByte(core),
                            ToByte(rw),
                            ToByte(Mathf.Clamp01(hData.ringIntensity / 3f)),
                            255);
                        _colorPixels[row + x] = new Color32(
                            ToByte(hData.red),
                            ToByte(hData.green),
                            ToByte(hData.blue),
                            255);
                    }
                }

                _lensCpu.SetPixels32(_lensPixels); _lensCpu.Apply(false, false);
                _styleCpu.SetPixels32(_stylePixels); _styleCpu.Apply(false, false);
                _colorCpu.SetPixels32(_colorPixels); _colorCpu.Apply(false, false);

                _mat.SetTexture("_LensData", _lensCpu);
                _mat.SetTexture("_StyleData", _styleCpu);
                _mat.SetTexture("_ColorData", _colorCpu);
            }

            private static byte ToByte(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);

            private void Hide() => QuadVisualHelpers.SyncFullscreenQuad(_quad, _renderer, null, 0, 0, visible: false);

            public void Dispose()
            {
                Hide();
                _buffer?.Release(); _buffer = null;
                if (_lensRt != null) { _lensRt.Release(); UnityEngine.Object.Destroy(_lensRt); _lensRt = null; }
                if (_styleRt != null) { _styleRt.Release(); UnityEngine.Object.Destroy(_styleRt); _styleRt = null; }
                if (_colorRt != null) { _colorRt.Release(); UnityEngine.Object.Destroy(_colorRt); _colorRt = null; }
                if (_lensCpu != null) { UnityEngine.Object.Destroy(_lensCpu); _lensCpu = null; }
                if (_styleCpu != null) { UnityEngine.Object.Destroy(_styleCpu); _styleCpu = null; }
                if (_colorCpu != null) { UnityEngine.Object.Destroy(_colorCpu); _colorCpu = null; }
                if (_quad != null) { UnityEngine.Object.Destroy(_quad); _quad = null; }
                if (_mat != null) { UnityEngine.Object.Destroy(_mat); _mat = null; }
            }
        }
    }
}
