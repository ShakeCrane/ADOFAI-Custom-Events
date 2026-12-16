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

namespace PEV.Events.NoiseField
{
    /// <summary>
    /// Self-contained NoiseField + NoiseFieldState native .event module.
    /// Drives NoiseFieldCoverage.compute + PEVNoise shaders directly via PEV.Contracts.
    /// Every duplicated decoration is indexed independently by its EventUid. Zero code in PEV.Core.
    /// </summary>
    public sealed class NoiseFieldModule : IPevEventModule
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct AreaData
        {
            public float cx, cy;
            public float hx, hy;
            public float angleRadians;
            public float yScale;
            public float opacity;
            public uint flags; // bit 0 active, bit 1 inverted, bit 2 ready
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TouchData
        {
            public float cx, cy;
            public float scale;
            public float opacity;
        }

        private enum FieldPhase { Disabled = 0, Ready = 1, Active = 2 }

        private IPackageContext _pkg;
        private ICoreServices _core;
        private ComputeShader _compute;
        private Shader _captureShader;
        private Shader _nocaptureShader;
        private Texture2D _blockNoiseTex;
        private Texture2D _pointNoiseTex;
        private Texture2D _touchHoverTex;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;

            var bundle = _pkg.Assets.LoadAssetBundle("assets/noise-field.bundle");
            if (bundle != null)
            {
                foreach (var c in bundle.LoadAllAssets<ComputeShader>()) { _compute = c; break; }
                foreach (var s in bundle.LoadAllAssets<Shader>())
                {
                    if (s == null) continue;
                    if (_captureShader == null && s.name.IndexOf("000_capture", StringComparison.OrdinalIgnoreCase) >= 0)
                        _captureShader = s;
                    if (_nocaptureShader == null && s.name.IndexOf("000_nocapture", StringComparison.OrdinalIgnoreCase) >= 0)
                        _nocaptureShader = s;
                }
                if (_captureShader == null)
                    foreach (var s in bundle.LoadAllAssets<Shader>()) { _captureShader = s; break; }
            }

            var texOpts = new TextureLoadOptions { WrapMode = TextureWrapMode.Repeat, FilterMode = FilterMode.Bilinear, Linear = true, FlipY = true };
            _blockNoiseTex = _pkg.Assets.LoadTexture("assets/BlockNoise1.png", texOpts);
            _pointNoiseTex = _pkg.Assets.LoadTexture("assets/PointNoise.png", texOpts);
            _touchHoverTex = _pkg.Assets.LoadTexture("assets/TouchHover.png", new TextureLoadOptions { WrapMode = TextureWrapMode.Clamp, FilterMode = FilterMode.Bilinear, Linear = true });

            if (_compute == null || (_captureShader == null && _nocaptureShader == null))
                _pkg.Log.Warn("NoiseField compute/shaders missing from assets/noise-field.bundle");
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) => new NoiseFieldDriver(this, editorPreview: false);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new NoiseFieldDriver(this, editorPreview: true);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
        public void Dispose() { _compute = null; _captureShader = null; _nocaptureShader = null; }

        private sealed class NoiseFieldDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly NoiseFieldModule _mod;
            private readonly bool _editorPreview;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private readonly Dictionary<string, (FieldPhase Phase, double ActivateAt)> _tagStates =
                new Dictionary<string, (FieldPhase, double)>(StringComparer.Ordinal);
            private readonly List<AreaData> _areas = new List<AreaData>();
            private readonly List<TouchData> _touches = new List<TouchData>();

            private ComputeBuffer _areaBuffer;
            private ComputeBuffer _touchBuffer;
            private RenderTexture _sourcesRt, _auxSourcesRt, _composeRt, _auxComposeRt, _effectRt, _ringA, _ringB, _effectNormRt, _auxNormRt;
            private Material _mat;
            private Shader _activeShader;
            private GameObject _quad;
            private MeshRenderer _renderer;
            private double _time;

            internal NoiseFieldDriver(NoiseFieldModule mod, bool editorPreview)
            {
                _mod = mod;
                _editorPreview = editorPreview;
                EnsureMaterial();
            }

            private void EnsureMaterial()
            {
                bool capture = _mod._pkg.Settings.GetBool("captureScene", fallback: true);
                Shader want = capture ? (_mod._captureShader ?? _mod._nocaptureShader) : (_mod._nocaptureShader ?? _mod._captureShader);
                if (want == null || want == _activeShader) return;

                _activeShader = want;
                if (_mat != null) UnityEngine.Object.Destroy(_mat);
                _mat = new Material(want);

                if (_quad == null)
                {
                    _quad = QuadVisualHelpers.CreateQuad("PEV.NoiseField.Layer", _mat, out _renderer);
                    UnityEngine.Object.DontDestroyOnLoad(_quad);
                    _quad.SetActive(false);
                }
                else if (_renderer != null)
                {
                    _renderer.sharedMaterial = _mat;
                }
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }

            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
            {
                _instances = instances ?? Array.Empty<IParamSnapshot>();
                _tagStates.Clear();
            }

            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
            {
                if (instance == null || instance.EventId != "pev.noise-field-state") return;
                string tag = instance.GetString("tag", "").Trim();
                string action = instance.GetString("action", "Active");
                double warnDur = Math.Max(0.0, instance.GetDouble("warningDuration", 0.5));

                if (string.Equals(action, "Disabled", StringComparison.OrdinalIgnoreCase))
                    _tagStates[tag] = (FieldPhase.Disabled, double.PositiveInfinity);
                else if (string.Equals(action, "Ready", StringComparison.OrdinalIgnoreCase))
                    _tagStates[tag] = (FieldPhase.Ready, double.PositiveInfinity);
                else if (string.Equals(action, "WarnThenActive", StringComparison.OrdinalIgnoreCase))
                    _tagStates[tag] = warnDur <= 1e-4 ? (FieldPhase.Active, ctx.SongPositionSeconds) : (FieldPhase.Ready, ctx.SongPositionSeconds + warnDur);
                else
                    _tagStates[tag] = (FieldPhase.Active, ctx.SongPositionSeconds);
            }

            public void OnFrameUpdate(FrameContext ctx) => _time = ctx.SongPositionSeconds;
            public void OnLateUpdate(FrameContext ctx) => RenderFrame();
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(RewindContext ctx)
            {
                _tagStates.Clear();
                Hide();
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances) => _instances = instances ?? Array.Empty<IParamSnapshot>();
            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float dt) => _time += dt;
            public void OnEditorLateUpdate(float dt) => RenderFrame();

            private FieldPhase ResolvePhase(string tag)
            {
                if (_editorPreview) return FieldPhase.Active;
                if (string.IsNullOrEmpty(tag)) return FieldPhase.Active;
                foreach (string part in tag.Split(' '))
                {
                    string t = part.Trim();
                    if (t.Length == 0) continue;
                    if (_tagStates.TryGetValue(t, out var st))
                    {
                        if (st.Phase == FieldPhase.Ready && _time >= st.ActivateAt)
                        {
                            _tagStates[t] = (FieldPhase.Active, st.ActivateAt);
                            return FieldPhase.Active;
                        }
                        return st.Phase;
                    }
                }
                if (_tagStates.TryGetValue("", out var globalSt))
                {
                    if (globalSt.Phase == FieldPhase.Ready && _time >= globalSt.ActivateAt)
                    {
                        _tagStates[""] = (FieldPhase.Active, globalSt.ActivateAt);
                        return FieldPhase.Active;
                    }
                    return globalSt.Phase;
                }
                return FieldPhase.Active;
            }

            private void RenderFrame()
            {
                EnsureMaterial();
                Camera cam = _mod._core.DecorationVisuals.MainCamera;
                if (cam == null || _mod._compute == null || _mat == null || _instances == null || _instances.Count == 0)
                {
                    Hide();
                    return;
                }

                float aspect = Mathf.Max(0.1f, cam.aspect);
                _areas.Clear();
                int sortingLayer = 0;
                int sortingOrder = 0;
                bool hasSort = false;
                float coastWorld = 0.5f;
                float outlineWorld = 0.045f;
                Color primaryColor = new Color(1f, 0.33f, 0.33f, 1f);

                for (int i = 0; i < _instances.Count; i++)
                {
                    var inst = _instances[i];
                    if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                    if (!_mod._core.DecorationVisuals.TryGetVisual(inst.Uid, out var vis) || !vis.IsVisible) continue;
                    if (!_mod._core.DecorationVisuals.TryProjectViewportRect(inst.Uid, cam, out var rect)) continue;

                    if (!hasSort)
                    {
                        sortingLayer = vis.SortingLayerId;
                        sortingOrder = vis.SortingOrder;
                        coastWorld = inst.GetFloat("coastWidth", 0.5f);
                        outlineWorld = inst.GetFloat("outlineWidth", 0.045f);
                        primaryColor = vis.Tint;
                        hasSort = true;
                    }

                    var phase = ResolvePhase(inst.Tag);
                    uint flags = 0u;
                    if (phase == FieldPhase.Active) flags |= 1u;
                    if (inst.GetBool("invert", false)) flags |= 2u;
                    if (phase == FieldPhase.Ready) flags |= 4u;

                    _areas.Add(new AreaData
                    {
                        cx = rect.center.x * 2f - 1f,
                        cy = (rect.center.y * 2f - 1f) / aspect,
                        hx = rect.width,
                        hy = rect.height / aspect,
                        angleRadians = vis.Transform.eulerAngles.z * Mathf.Deg2Rad,
                        yScale = 1f,
                        opacity = vis.Opacity,
                        flags = flags
                    });
                }

                if (_areas.Count == 0) { Hide(); return; }

                int w = Mathf.Clamp(cam.pixelWidth / 4, 128, 960);
                int h = Mathf.Clamp(cam.pixelHeight / 4, 72, 540);
                EnsureTextures(w, h);

                if (_areaBuffer == null || _areaBuffer.count < _areas.Count)
                {
                    _areaBuffer?.Release();
                    _areaBuffer = new ComputeBuffer(Mathf.Max(16, _areas.Count), 32);
                }
                _areaBuffer.SetData(_areas);

                var planets = _mod._core.Game.Planets.GetPlanets();
                _touches.Clear();
                for (int i = 0; i < planets.Count; i++)
                {
                    var p = planets[i];
                    _touches.Add(new TouchData
                    {
                        cx = p.ViewportPosition.x * 2f - 1f,
                        cy = (p.ViewportPosition.y * 2f - 1f) / aspect,
                        scale = 0.08f,
                        opacity = 1.8f
                    });
                }
                if (_touchBuffer == null || _touchBuffer.count < Math.Max(1, _touches.Count))
                {
                    _touchBuffer?.Release();
                    _touchBuffer = new ComputeBuffer(Math.Max(4, _touches.Count), 16);
                }
                if (_touches.Count > 0) _touchBuffer.SetData(_touches);

                int gx = (w + 7) / 8;
                int gy = (h + 7) / 8;
                var cs = _mod._compute;
                cs.SetInts("_Dimensions", w, h);
                cs.SetInt("_AreaCount", _areas.Count);
                cs.SetFloat("_Aspect", aspect);
                cs.SetFloat("_ScreenAspect", aspect);
                cs.SetFloat("_TimeSeconds", (float)_time);

                float worldH = cam.orthographic ? cam.orthographicSize * 2f : 10f;
                float pxPerWorld = h / Mathf.Max(0.1f, worldH);
                cs.SetFloat("_CoastScaleX", Mathf.Clamp(coastWorld * pxPerWorld / w, 0.002f, 0.2f));
                cs.SetFloat("_CoastScaleY", Mathf.Clamp(coastWorld * pxPerWorld / h, 0.002f, 0.2f));
                cs.SetFloat("_RingStep", Mathf.Clamp(outlineWorld * pxPerWorld, 1f, 8f));
                cs.SetFloat("_GlowWeight", 0.65f);

                int kBuild = cs.FindKernel("BuildSources");
                cs.SetBuffer(kBuild, "_Areas", _areaBuffer);
                cs.SetTexture(kBuild, "_Sources", _sourcesRt);
                cs.SetTexture(kBuild, "_AuxSources", _auxSourcesRt);
                cs.Dispatch(kBuild, gx, gy, 1);

                int kCompose = cs.FindKernel("ComposeSources");
                cs.SetTexture(kCompose, "_Sources", _sourcesRt);
                cs.SetTexture(kCompose, "_AuxSources", _auxSourcesRt);
                cs.SetTexture(kCompose, "_Compose", _composeRt);
                cs.SetTexture(kCompose, "_AuxCompose", _auxComposeRt);
                cs.Dispatch(kCompose, gx, gy, 1);

                var noiseTex = _mod._blockNoiseTex ?? Texture2D.grayTexture;
                cs.SetInts("_NoiseDimensions", noiseTex.width, noiseTex.height);
                int kWarp = cs.FindKernel("WarpActive");
                cs.SetTexture(kWarp, "_Compose", _composeRt);
                cs.SetTexture(kWarp, "_AuxCompose", _auxComposeRt);
                cs.SetTexture(kWarp, "_NoiseTexture", noiseTex);
                cs.SetTexture(kWarp, "_Effect", _effectRt);
                cs.SetTexture(kWarp, "_RingOutput", _ringA);
                cs.Dispatch(kWarp, gx, gy, 1);

                int kExport = cs.FindKernel("ExportMasks");
                cs.SetTexture(kExport, "_Effect", _effectRt);
                cs.SetTexture(kExport, "_AuxCompose", _auxComposeRt);
                cs.SetTexture(kExport, "_EffectNormalized", _effectNormRt);
                cs.SetTexture(kExport, "_AuxNormalized", _auxNormRt);
                cs.Dispatch(kExport, gx, gy, 1);

                _mat.SetTexture("_MaskTex", _effectNormRt);
                _mat.SetTexture("_EffectTex", _effectNormRt);
                _mat.SetTexture("_AuxMaskTex", _auxNormRt);
                if (_mod._blockNoiseTex != null) _mat.SetTexture("_NoiseTex", _mod._blockNoiseTex);
                if (_mod._pointNoiseTex != null) _mat.SetTexture("_PointNoiseTex", _mod._pointNoiseTex);
                _mat.SetColor("_Color", primaryColor);
                _mat.SetVector("_PEVTime", new Vector4((float)_time * 0.05f, (float)_time, (float)_time * 2f, (float)_time * 3f));

                QuadVisualHelpers.SyncFullscreenQuad(_quad, _renderer, cam, sortingLayer, sortingOrder, visible: true);
            }

            private void EnsureTextures(int w, int h)
            {
                _sourcesRt = QuadVisualHelpers.EnsureRenderTexture(_sourcesRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                _auxSourcesRt = QuadVisualHelpers.EnsureRenderTexture(_auxSourcesRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                _composeRt = QuadVisualHelpers.EnsureRenderTexture(_composeRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                _auxComposeRt = QuadVisualHelpers.EnsureRenderTexture(_auxComposeRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                _effectRt = QuadVisualHelpers.EnsureRenderTexture(_effectRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                _ringA = QuadVisualHelpers.EnsureRenderTexture(_ringA, w, h, RenderTextureFormat.RInt, true, FilterMode.Point);
                _ringB = QuadVisualHelpers.EnsureRenderTexture(_ringB, w, h, RenderTextureFormat.RInt, true, FilterMode.Point);
                _effectNormRt = QuadVisualHelpers.EnsureRenderTexture(_effectNormRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
                _auxNormRt = QuadVisualHelpers.EnsureRenderTexture(_auxNormRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
            }

            private void Hide() => QuadVisualHelpers.SyncFullscreenQuad(_quad, _renderer, null, 0, 0, visible: false);

            public void Dispose()
            {
                Hide();
                _areaBuffer?.Release(); _areaBuffer = null;
                _touchBuffer?.Release(); _touchBuffer = null;
                ReleaseRt(ref _sourcesRt); ReleaseRt(ref _auxSourcesRt);
                ReleaseRt(ref _composeRt); ReleaseRt(ref _auxComposeRt);
                ReleaseRt(ref _effectRt); ReleaseRt(ref _ringA); ReleaseRt(ref _ringB);
                ReleaseRt(ref _effectNormRt); ReleaseRt(ref _auxNormRt);
                if (_quad != null) { UnityEngine.Object.Destroy(_quad); _quad = null; }
                if (_mat != null) { UnityEngine.Object.Destroy(_mat); _mat = null; }
            }

            private static void ReleaseRt(ref RenderTexture rt)
            {
                if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); rt = null; }
            }
        }
    }
}
