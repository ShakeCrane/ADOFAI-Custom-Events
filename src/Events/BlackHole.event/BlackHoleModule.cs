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
    /// Runs BlackHole.compute + Hidden/PEV/BlackHole directly via PEV.Contracts.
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
            if (_compute == null || _shader == null)
                _pkg.Log.Warn("BlackHole shader/compute missing from assets/blackhole.bundle");
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) => new BlackHoleDriver(this);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new BlackHoleDriver(this);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
        public void Dispose() { _compute = null; _shader = null; }

        private sealed class BlackHoleDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly BlackHoleModule _mod;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private readonly List<HoleData> _holes = new List<HoleData>();
            private ComputeBuffer _buffer;
            private RenderTexture _lensRt, _styleRt, _colorRt;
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
                if (cam == null || _mod._compute == null || _mat == null || _instances == null || _instances.Count == 0)
                {
                    Hide();
                    return;
                }

                float aspect = Mathf.Max(0.1f, cam.aspect);
                _holes.Clear();
                int sortingLayer = 0;
                int sortingOrder = 0;
                bool hasSort = false;

                for (int i = 0; i < _instances.Count; i++)
                {
                    var inst = _instances[i];
                    if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                    if (!_mod._core.DecorationVisuals.TryGetVisual(inst.Uid, out var vis) || !vis.IsVisible) continue;
                    if (!_mod._core.DecorationVisuals.TryProjectViewportRect(inst.Uid, cam, out var rect)) continue;

                    if (!hasSort) { sortingLayer = vis.SortingLayerId; sortingOrder = vis.SortingOrder; hasSort = true; }

                    float cx = rect.center.x * 2f - 1f;
                    float cy = (rect.center.y * 2f - 1f) / aspect;
                    float hx = rect.width;
                    float hy = rect.height / aspect;
                    Color tint = vis.Tint;

                    _holes.Add(new HoleData
                    {
                        centerX = cx,
                        centerY = cy,
                        halfX = hx,
                        halfY = hy,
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
                _mat.SetVector("_PEVTime", new Vector4(_time * 0.05f, _time, _time * 2f, _time * 3f));

                QuadVisualHelpers.SyncFullscreenQuad(_quad, _renderer, cam, sortingLayer, sortingOrder, visible: true);
            }

            private void Hide() => QuadVisualHelpers.SyncFullscreenQuad(_quad, _renderer, null, 0, 0, visible: false);

            public void Dispose()
            {
                Hide();
                _buffer?.Release();
                _buffer = null;
                if (_lensRt != null) { _lensRt.Release(); UnityEngine.Object.Destroy(_lensRt); _lensRt = null; }
                if (_styleRt != null) { _styleRt.Release(); UnityEngine.Object.Destroy(_styleRt); _styleRt = null; }
                if (_colorRt != null) { _colorRt.Release(); UnityEngine.Object.Destroy(_colorRt); _colorRt = null; }
                if (_quad != null) { UnityEngine.Object.Destroy(_quad); _quad = null; }
                if (_mat != null) { UnityEngine.Object.Destroy(_mat); _mat = null; }
            }
        }
    }
}
