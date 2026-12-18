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
using UnityEngine.UI;

namespace PEV.Events.NoiseField
{
    /// <summary>
    /// Full 100%-parity self-contained NoiseField + NoiseFieldState native .event module.
    /// Executes all 7 NoiseFieldCoverage.compute kernels (including 5-pass DilateRing, BuildTouch,
    /// and WarpColors), selects among all 10 PEVNoise_* shader variants per depth layer, binds all
    /// exact Phira-Pro shader uniforms/textures, and tracks every duplicated decoration independently by EventUid.
    /// Zero code in PEV.Core.
    /// </summary>
    public sealed class NoiseFieldModule : IPevEventModule
    {
        private static readonly float[] RingGlowWeights =
        {
            0.458567970132f,
            0.282861223139f,
            0.156589227109f,
            0.07305908496f,
            0.024947807942f
        };

        private static readonly Color DefaultFieldColor = new Color(1f, 0.32941177f, 0.32941177f, 1f); // #ff5454

        [StructLayout(LayoutKind.Sequential)]
        private struct AreaGpu
        {
            public float cx, cy;
            public float hx, hy;
            public float angleRadians;
            public float yScale;
            public float opacity;
            public uint flags; // bit 0 active, bit 1 inverted, bit 2 ready
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TouchGpu
        {
            public float cx, cy;
            public float scale;
            public float opacity; // 1 + opacity
        }

        private struct AreaMeta
        {
            public AreaGpu Gpu;
            public Color Color;
            public float TouchOpacity;
            public float TouchSize;
            public bool IsActive;
            public bool IsInverted;
            public bool IsReady;
        }

        private enum FieldPhase { Disabled = 0, Ready = 1, Active = 2 }

        private sealed class ContactSlot
        {
            public int PlanetId;
            public bool Held;
            public bool Seen;
            public float StartTime;
            public float StartScale;
            public float EndScale;
            public float Scale;
            public float X, Y;
            public float Size;
            public float Opacity;
        }

        private IPackageContext _pkg;
        private ICoreServices _core;
        private ComputeShader _compute;
        private readonly Dictionary<string, Shader> _shaders = new Dictionary<string, Shader>(StringComparer.OrdinalIgnoreCase);
        private Texture2D _displaceTex;
        private Texture2D _sparkTex;
        private Texture2D _noiseTex;
        private Texture2D _touchTex;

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
                    RegisterShaderVariant(s);
                }
            }

            _displaceTex = _pkg.Assets.LoadTexture("assets/BlockNoise1.png", new TextureLoadOptions
            { WrapMode = TextureWrapMode.Mirror, FilterMode = FilterMode.Point, FlipY = true, Linear = true });
            _sparkTex = _pkg.Assets.LoadTexture("assets/PointNoise.png", new TextureLoadOptions
            { WrapMode = TextureWrapMode.Repeat, FilterMode = FilterMode.Point, FlipY = true, Linear = true });
            _noiseTex = _pkg.Assets.LoadTexture("assets/FD_Noise_00000.png", new TextureLoadOptions
            { WrapMode = TextureWrapMode.Mirror, FilterMode = FilterMode.Point, FlipY = true, Linear = true });
            _touchTex = _pkg.Assets.LoadTexture("assets/TouchHover.png", new TextureLoadOptions
            { WrapMode = TextureWrapMode.Clamp, FilterMode = FilterMode.Bilinear, FlipY = true, Linear = true });

            if (_compute == null || _shaders.Count == 0)
                _pkg.Log.Warn("NoiseField compute or shaders missing from assets/noise-field.bundle");
        }

        private void RegisterShaderVariant(Shader s)
        {
            string n = s.name ?? "";
            if (n.IndexOf("100_disabled", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["disabled"] = s;
            else if (n.IndexOf("101_disabled", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["disabledColored"] = s;
            else if (n.IndexOf("000_capture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["activeCapture"] = s;
            else if (n.IndexOf("010_capture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["hoverCapture"] = s;
            else if (n.IndexOf("000_nocapture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["activeNoCapture"] = s;
            else if (n.IndexOf("010_nocapture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["hoverNoCapture"] = s;
            else if (n.IndexOf("001_capture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["activeCaptureColored"] = s;
            else if (n.IndexOf("011_capture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["hoverCaptureColored"] = s;
            else if (n.IndexOf("001_nocapture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["activeNoCaptureColored"] = s;
            else if (n.IndexOf("011_nocapture", StringComparison.OrdinalIgnoreCase) >= 0) _shaders["hoverNoCaptureColored"] = s;
        }

        internal Shader PickPrimaryShader(bool capture, bool hover, bool colored)
        {
            string key = (hover ? "hover" : "active") + (capture ? "Capture" : "NoCapture") + (colored ? "Colored" : "");
            if (_shaders.TryGetValue(key, out var s) && s != null) return s;
            if (_shaders.TryGetValue("activeCapture", out s) && s != null) return s;
            if (_shaders.TryGetValue("activeNoCapture", out s) && s != null) return s;
            foreach (var v in _shaders.Values) if (v != null) return v;
            return null;
        }

        internal Shader PickSecondaryShader(bool colored)
        {
            string key = colored ? "disabledColored" : "disabled";
            if (_shaders.TryGetValue(key, out var s) && s != null) return s;
            if (_shaders.TryGetValue("disabled", out s) && s != null) return s;
            return null;
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) =>
            (session != null && session.IsCompileOnly) ? null : new NoiseFieldDriver(this, editorPreview: false);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new NoiseFieldDriver(this, editorPreview: true);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => new NoiseFieldAnchorWidget(editor);
        public void Dispose() { _compute = null; _shaders.Clear(); }

        /// <summary>
        /// Anchor semantics: the chosen anchor point sits on vis.Transform.position so scaling
        /// expands outward from that anchor (e.g., TopLeft shifts the center right and down).
        /// </summary>
        internal static Vector2 ResolveAnchorSign(string anchor)
        {
            if (string.IsNullOrEmpty(anchor)) return Vector2.zero;
            if (anchor.Equals("TopLeft", StringComparison.OrdinalIgnoreCase)) return new Vector2(1f, -1f);
            if (anchor.Equals("Top", StringComparison.OrdinalIgnoreCase)) return new Vector2(0f, -1f);
            if (anchor.Equals("TopRight", StringComparison.OrdinalIgnoreCase)) return new Vector2(-1f, -1f);
            if (anchor.Equals("Left", StringComparison.OrdinalIgnoreCase)) return new Vector2(1f, 0f);
            if (anchor.Equals("Right", StringComparison.OrdinalIgnoreCase)) return new Vector2(-1f, 0f);
            if (anchor.Equals("BottomLeft", StringComparison.OrdinalIgnoreCase)) return new Vector2(1f, 1f);
            if (anchor.Equals("Bottom", StringComparison.OrdinalIgnoreCase)) return new Vector2(0f, 1f);
            if (anchor.Equals("BottomRight", StringComparison.OrdinalIgnoreCase)) return new Vector2(-1f, 1f);
            return Vector2.zero;
        }

        private static bool IsShiftedBoxVisible(Camera cam, Vector3 cWorld, Vector3 right, Vector3 up)
        {
            Vector3 p0 = cam.WorldToViewportPoint(cWorld - right - up);
            Vector3 p1 = cam.WorldToViewportPoint(cWorld + right - up);
            Vector3 p2 = cam.WorldToViewportPoint(cWorld - right + up);
            Vector3 p3 = cam.WorldToViewportPoint(cWorld + right + up);
            float minX = Mathf.Min(Mathf.Min(p0.x, p1.x), Mathf.Min(p2.x, p3.x));
            float maxX = Mathf.Max(Mathf.Max(p0.x, p1.x), Mathf.Max(p2.x, p3.x));
            float minY = Mathf.Min(Mathf.Min(p0.y, p1.y), Mathf.Min(p2.y, p3.y));
            float maxY = Mathf.Max(Mathf.Max(p0.y, p1.y), Mathf.Max(p2.y, p3.y));
            return maxX > 0f && minX < 1f && maxY > 0f && minY < 1f;
        }

        private sealed class DepthLayerState : IDisposable
        {
            internal readonly int SortingLayerId;
            internal readonly int SortingOrder;
            internal readonly List<AreaMeta> Areas = new List<AreaMeta>();
            internal readonly List<AreaGpu> GpuAreas = new List<AreaGpu>();
            internal readonly List<TouchGpu> GpuTouches = new List<TouchGpu>();
            internal readonly List<ContactSlot> ContactSlots = new List<ContactSlot>();
            internal readonly Vector4[] TouchPosArray = new Vector4[10];
            internal float LastContactTime = -1f;

            internal ComputeBuffer AreaBuffer;
            internal ComputeBuffer TouchBuffer;
            internal RenderTexture SourcesRt, AuxSourcesRt, ComposeRt, AuxComposeRt, EffectRt, PingRt, PongRt, MainOutRt, AuxOutRt;
            internal Texture2D RawActiveColorsTex, DisabledColorsTex;
            internal RenderTexture WarpedActiveColorsRt;
            internal Color32[] ActiveColorPixels, DisabledColorPixels;

            internal GameObject SecondaryQuad, PrimaryQuad;
            internal MeshRenderer SecondaryRenderer, PrimaryRenderer;
            internal readonly Dictionary<Shader, Material> SecondaryMats = new Dictionary<Shader, Material>();
            internal readonly Dictionary<Shader, Material> PrimaryMats = new Dictionary<Shader, Material>();

            internal float CoastWidth = 0.5f;
            internal float OutlineWidth = 0.045f;
            internal float AnimSpeed = 1f;
            internal bool HasActiveOrReady;
            internal bool HasDisabled;
            internal bool Colored;
            internal int IdleFrames;

            internal DepthLayerState(int sortingLayerId, int sortingOrder)
            {
                SortingLayerId = sortingLayerId;
                SortingOrder = sortingOrder;
            }

            internal void ResetFrameInput()
            {
                Areas.Clear();
                GpuAreas.Clear();
                GpuTouches.Clear();
                HasActiveOrReady = false;
                HasDisabled = false;
                Colored = false;
            }

            internal void EnsureTextures(int w, int h, bool needColors)
            {
                SourcesRt = QuadVisualHelpers.EnsureRenderTexture(SourcesRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                AuxSourcesRt = QuadVisualHelpers.EnsureRenderTexture(AuxSourcesRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                ComposeRt = QuadVisualHelpers.EnsureRenderTexture(ComposeRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                AuxComposeRt = QuadVisualHelpers.EnsureRenderTexture(AuxComposeRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                EffectRt = QuadVisualHelpers.EnsureRenderTexture(EffectRt, w, h, RenderTextureFormat.ARGBInt, true, FilterMode.Point);
                PingRt = QuadVisualHelpers.EnsureRenderTexture(PingRt, w, h, RenderTextureFormat.RInt, true, FilterMode.Point);
                PongRt = QuadVisualHelpers.EnsureRenderTexture(PongRt, w, h, RenderTextureFormat.RInt, true, FilterMode.Point);
                MainOutRt = QuadVisualHelpers.EnsureRenderTexture(MainOutRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);
                AuxOutRt = QuadVisualHelpers.EnsureRenderTexture(AuxOutRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Bilinear);

                if (needColors)
                {
                    WarpedActiveColorsRt = QuadVisualHelpers.EnsureRenderTexture(WarpedActiveColorsRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Point);
                    if (RawActiveColorsTex == null || RawActiveColorsTex.width != w || RawActiveColorsTex.height != h)
                    {
                        if (RawActiveColorsTex != null) UnityEngine.Object.Destroy(RawActiveColorsTex);
                        if (DisabledColorsTex != null) UnityEngine.Object.Destroy(DisabledColorsTex);
                        RawActiveColorsTex = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point };
                        DisabledColorsTex = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point };
                        ActiveColorPixels = new Color32[w * h];
                        DisabledColorPixels = new Color32[w * h];
                    }
                }
            }

            internal Material GetMaterial(Dictionary<Shader, Material> cache, Shader shader)
            {
                if (shader == null) return null;
                if (!cache.TryGetValue(shader, out var mat) || mat == null)
                {
                    mat = new Material(shader);
                    ApplyStaticConstants(mat);
                    cache[shader] = mat;
                }
                return mat;
            }

            internal void Hide()
            {
                QuadVisualHelpers.SyncFullscreenQuad(SecondaryQuad, SecondaryRenderer, null, 0, 0, false);
                QuadVisualHelpers.SyncFullscreenQuad(PrimaryQuad, PrimaryRenderer, null, 0, 0, false);
            }

            public void Dispose()
            {
                Hide();
                AreaBuffer?.Release(); AreaBuffer = null;
                TouchBuffer?.Release(); TouchBuffer = null;
                ReleaseRt(ref SourcesRt); ReleaseRt(ref AuxSourcesRt);
                ReleaseRt(ref ComposeRt); ReleaseRt(ref AuxComposeRt);
                ReleaseRt(ref EffectRt); ReleaseRt(ref PingRt); ReleaseRt(ref PongRt);
                ReleaseRt(ref MainOutRt); ReleaseRt(ref AuxOutRt);
                ReleaseRt(ref WarpedActiveColorsRt);
                if (RawActiveColorsTex != null) { UnityEngine.Object.Destroy(RawActiveColorsTex); RawActiveColorsTex = null; }
                if (DisabledColorsTex != null) { UnityEngine.Object.Destroy(DisabledColorsTex); DisabledColorsTex = null; }
                if (SecondaryQuad != null) { UnityEngine.Object.Destroy(SecondaryQuad); SecondaryQuad = null; }
                if (PrimaryQuad != null) { UnityEngine.Object.Destroy(PrimaryQuad); PrimaryQuad = null; }
                foreach (var m in SecondaryMats.Values) if (m != null) UnityEngine.Object.Destroy(m);
                foreach (var m in PrimaryMats.Values) if (m != null) UnityEngine.Object.Destroy(m);
                SecondaryMats.Clear();
                PrimaryMats.Clear();
            }

            private static void ReleaseRt(ref RenderTexture rt)
            {
                if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); rt = null; }
            }
        }

        private static void ApplyStaticConstants(Material mat)
        {
            mat.SetFloat("_EdgeOpacity", 0.8f);
            mat.SetFloat("_FillStrength", 0.667f);
            mat.SetFloat("_FillOpacity", 0.667f);
            mat.SetFloat("_GlowIntensity", 0.8f);
            mat.SetFloat("_SparkMapOpacity", 5.69f);
            mat.SetFloat("_SparkHueShiftAmount", 0.2f);
            mat.SetFloat("_SparkDisplaceIntensity", 2.39f);
            mat.SetFloat("_DisplaceBlendIntensity", 0.411f);
            mat.SetFloat("_DisplaceSpeed", 1.5f);
            mat.SetFloat("_DisplaceStrength", 0.15f);
            mat.SetFloat("_TouchPosRadius", 0.5f);
            mat.SetFloat("_TouchPosSDFSmoothness", 0.47f);
            mat.SetFloat("_TouchPosSDFFalloff", 0.41f);
            mat.SetFloat("_BackgroundPixelScale", 6f);
            mat.SetFloat("uDisabledFillOpacity", 0.4f);
            mat.SetFloat("uDisabledSparkOpacity", 3.5f);
            mat.SetFloat("uDisabledSparkIntensity", 2.29f);
            mat.SetFloat("uDisabledSpeed", 0.3f);
            mat.SetFloat("_ShineSpeed", 37.9f);
            mat.SetFloat("_ShineBrightness", 0.12f);
            mat.SetFloat("_TouchDisplaceSpeed", 2.9f);
            mat.SetFloat("_TouchDisplaceStrength", 0.08f);
            mat.SetFloat("_NoiseEvoSpeed", 0.03f);
            mat.SetFloat("_NoiseDirChangeSpeed", 60f);
            mat.SetFloat("_NoiseDisplaceStrength", 1f);
            mat.SetFloat("_NoiseRadius", 0.48f);
            mat.SetFloat("_NoiseSmoothness", 1f);
            mat.SetFloat("_SDFCellSize", 0.11f);
            mat.SetFloat("_SDFSmoothness", 0.63f);
            mat.SetFloat("_SDFFalloff", 0.34f);
            mat.SetFloat("_SDFMoveSpeed", 9.3f);
            mat.SetFloat("_TouchBackgroundPixelScale", 8f);
            mat.SetFloat("uReadyExtra", 0f);
            mat.SetVector("_EdgeColor", new Vector4(1f, 0.33018857f, 0.33018857f, 1f));
            mat.SetVector("_FillColor", new Vector4(0.7132075f, 0.23549296f, 0.23549296f, 1f));
            mat.SetVector("_GlowColor", new Vector4(1f, 0.17924517f, 0.17924517f, 1f));
            mat.SetVector("_DisplaceDirection", new Vector4(1f, 1f, 0f, 0f));
            mat.SetVector("uDisabledFillColor", new Vector4(0.497f, 0.13766898f, 0.13766898f, 1f));
            mat.SetVector("_ShineColor", new Vector4(1f, 1f, 1f, 1f));
            mat.SetVector("_TouchDisplaceDirection", new Vector4(1f, 1f, 0f, 0f));
            mat.SetVector("_NoiseTint", new Vector4(1f, 0f, 0f, 1f));
            mat.SetVector("_TouchGlowColor", new Vector4(1f, 0f, 0f, 1f));
            mat.SetVector("_SparkTint", new Vector4(1f, 0.28490567f, 0.28490567f, 0f));
            mat.SetVector("uDisabledSparkTint", new Vector4(0.31132078f, 0.077830195f, 0.077830195f, 0f));
        }

        private sealed class NoiseFieldDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly NoiseFieldModule _mod;
            private readonly bool _editorPreview;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private readonly Dictionary<string, (FieldPhase Phase, double ActivateAt)> _tagStates =
                new Dictionary<string, (FieldPhase, double)>(StringComparer.Ordinal);
            private readonly Dictionary<long, DepthLayerState> _layers = new Dictionary<long, DepthLayerState>();
            private double _time;

            internal NoiseFieldDriver(NoiseFieldModule mod, bool editorPreview)
            {
                _mod = mod;
                _editorPreview = editorPreview;
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }

            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
            {
                _instances = instances ?? Array.Empty<IParamSnapshot>();
                _tagStates.Clear();
                foreach (var layer in _layers.Values) { layer.ContactSlots.Clear(); layer.LastContactTime = -1f; }
            }

            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
            {
                if (instance == null || instance.EventId != "pev.noise-field-state") return;
                string tag = instance.GetString("tag", "").Trim();
                string action = instance.GetString("action", "Active");
                double warnDur = Math.Max(0.0, instance.GetDouble("warningDuration", 0.5));
                double eventTime = (!double.IsNaN(ctx.TriggerTimeSeconds) && !double.IsInfinity(ctx.TriggerTimeSeconds))
                    ? ctx.TriggerTimeSeconds
                    : ctx.SongPositionSeconds;

                if (string.Equals(action, "Disabled", StringComparison.OrdinalIgnoreCase))
                    _tagStates[tag] = (FieldPhase.Disabled, double.PositiveInfinity);
                else if (string.Equals(action, "Ready", StringComparison.OrdinalIgnoreCase))
                    _tagStates[tag] = (FieldPhase.Ready, double.PositiveInfinity);
                else if (string.Equals(action, "WarnThenActive", StringComparison.OrdinalIgnoreCase))
                {
                    double activateAt = eventTime + warnDur;
                    bool alreadyActive = warnDur <= 1e-4 || ctx.SongPositionSeconds >= activateAt;
                    _tagStates[tag] = alreadyActive ? (FieldPhase.Active, activateAt) : (FieldPhase.Ready, activateAt);
                }
                else
                    _tagStates[tag] = (FieldPhase.Active, eventTime);
            }

            public void OnFrameUpdate(FrameContext ctx) => _time = ctx.SongPositionSeconds;
            public void OnLateUpdate(FrameContext ctx) => RenderAllLayers();
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(RewindContext ctx)
            {
                _tagStates.Clear();
                foreach (var l in _layers.Values) { l.ContactSlots.Clear(); l.LastContactTime = -1f; l.Hide(); }
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances) => _instances = instances ?? Array.Empty<IParamSnapshot>();
            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float dt) => _time += dt;
            public void OnEditorLateUpdate(float dt) => RenderAllLayers();

            private FieldPhase ResolvePhase(string tag)
            {
                if (_editorPreview) return FieldPhase.Active;
                if (!string.IsNullOrEmpty(tag))
                {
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

            private void RenderAllLayers()
            {
                Camera cam = _mod._core.DecorationVisuals.MainCamera;
                if (cam == null || _mod._compute == null || _instances == null || _instances.Count == 0)
                {
                    foreach (var l in _layers.Values) l.Hide();
                    return;
                }

                foreach (var l in _layers.Values) l.ResetFrameInput();

                float screenAspect = Mathf.Max(0.1f, cam.aspect);
                float aspect = Mathf.Min(screenAspect, 1.7777778f);
                float worldHeight = cam.orthographic ? Mathf.Max(0.1f, cam.orthographicSize * 2f) : 10f;

                for (int i = 0; i < _instances.Count; i++)
                {
                    var inst = _instances[i];
                    if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                    if (!_mod._core.DecorationVisuals.TryGetVisual(inst.Uid, out var vis) || !vis.IsVisible || vis.Transform == null) continue;

                    // Compute exact oriented box shifted by the 9-grid expansion anchor in world space
                    float halfWorldX = 0.5f * Mathf.Abs(vis.Transform.lossyScale.x);
                    float halfWorldY = 0.5f * Mathf.Abs(vis.Transform.lossyScale.y);
                    if (halfWorldX <= 1e-5f || halfWorldY <= 1e-5f) continue;

                    Vector3 worldRight = vis.Transform.right * halfWorldX;
                    Vector3 worldUp = vis.Transform.up * halfWorldY;
                    Vector2 anchorSign = ResolveAnchorSign(inst.GetString("anchor", "Center"));
                    Vector3 cWorld = vis.Transform.position + worldRight * anchorSign.x + worldUp * anchorSign.y;

                    // Cull against the shifted box (not the unshifted pivot) so edge-anchored fields stay visible.
                    if (!IsShiftedBoxVisible(cam, cWorld, worldRight, worldUp)) continue;

                    long key = ((long)vis.SortingLayerId << 32) | (uint)vis.SortingOrder;
                    if (!_layers.TryGetValue(key, out var layer))
                        _layers[key] = layer = new DepthLayerState(vis.SortingLayerId, vis.SortingOrder);

                    if (layer.Areas.Count == 0)
                    {
                        layer.CoastWidth = Mathf.Clamp(inst.GetFloat("coastWidth", 0.5f), 0f, 4f);
                        layer.OutlineWidth = Mathf.Clamp(inst.GetFloat("outlineWidth", 0.045f), 0.005f, 0.5f);
                        layer.AnimSpeed = Mathf.Clamp(inst.GetFloat("animationSpeed", 1f), 0f, 3f);
                    }

                    var phase = ResolvePhase(inst.Tag);
                    bool active = phase == FieldPhase.Active;
                    bool ready = phase == FieldPhase.Ready;
                    bool inverted = inst.GetBool("invert", false);
                    uint flags = (active ? 1u : 0u) | (inverted ? 2u : 0u) | (ready ? 4u : 0u);

                    if (active || ready) layer.HasActiveOrReady = true;
                    else layer.HasDisabled = true;

                    Color tint = vis.Tint;
                    if (Mathf.Abs(tint.r - DefaultFieldColor.r) > 0.03f ||
                        Mathf.Abs(tint.g - DefaultFieldColor.g) > 0.03f ||
                        Mathf.Abs(tint.b - DefaultFieldColor.b) > 0.03f)
                    {
                        layer.Colored = true;
                    }

                    Vector3 cVp = cam.WorldToViewportPoint(cWorld);
                    float cx = cVp.x * 2f - 1f;
                    float cy = (cVp.y * 2f - 1f) / aspect;
                    float worldWidth = worldHeight * screenAspect;
                    float hx = (halfWorldX / Math.Max(0.1f, worldWidth)) * 2f;
                    float hy = (halfWorldY / Math.Max(0.1f, worldHeight)) * 2f / aspect;

                    var gpu = new AreaGpu
                    {
                        cx = cx,
                        cy = cy,
                        hx = hx,
                        hy = hy,
                        angleRadians = vis.Transform.eulerAngles.z * Mathf.Deg2Rad,
                        yScale = 1f,
                        opacity = vis.Opacity,
                        flags = flags
                    };
                    layer.GpuAreas.Add(gpu);
                    layer.Areas.Add(new AreaMeta
                    {
                        Gpu = gpu,
                        Color = tint,
                        TouchOpacity = Mathf.Clamp01(inst.GetFloat("touchOpacity", 1f)),
                        TouchSize = Mathf.Clamp(inst.GetFloat("touchSize", 1f), 0f, 3f),
                        IsActive = active,
                        IsInverted = inverted,
                        IsReady = ready
                    });
                }

                var planets = _editorPreview ? Array.Empty<PlanetSnapshot>() : _mod._core.Game.Planets.GetPlanets();
                bool captureScene = _mod._pkg.Settings.GetBool("captureScene", true);

                List<long> staleKeys = null;
                foreach (var kv in _layers)
                {
                    var layer = kv.Value;
                    if (layer.Areas.Count == 0)
                    {
                        layer.Hide();
                        if (++layer.IdleFrames > 120)
                            (staleKeys ?? (staleKeys = new List<long>())).Add(kv.Key);
                        continue;
                    }
                    layer.IdleFrames = 0;
                    RenderLayer(layer, cam, aspect, screenAspect, worldHeight, planets, captureScene);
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

            private void RenderLayer(
                DepthLayerState layer,
                Camera cam,
                float aspect,
                float screenAspect,
                float worldHeight,
                IReadOnlyList<PlanetSnapshot> planets,
                bool captureScene)
            {
                int baseH = Mathf.Clamp(cam.pixelHeight / 8, 32, 270);
                int baseW = Mathf.Clamp(Mathf.RoundToInt(baseH * aspect), 32, 480);
                int w = baseW * 2;
                int h = baseH * 2;
                layer.EnsureTextures(w, h, layer.Colored);

                float scaledTime = (float)(_time * layer.AnimSpeed);
                float touchScale = 10f / worldHeight;
                bool hoverVisible = UpdateContacts(layer, scaledTime, aspect, screenAspect, touchScale, planets, out int contactCount);

                if (layer.AreaBuffer == null || layer.AreaBuffer.count < layer.GpuAreas.Count)
                {
                    layer.AreaBuffer?.Release();
                    layer.AreaBuffer = new ComputeBuffer(Mathf.Max(16, layer.GpuAreas.Count), 32);
                }
                layer.AreaBuffer.SetData(layer.GpuAreas);

                int gx = (w + 7) / 8;
                int gy = (h + 7) / 8;
                var cs = _mod._compute;
                var displace = _mod._displaceTex ?? Texture2D.grayTexture;
                var touchTex = _mod._touchTex ?? Texture2D.whiteTexture;

                float coastScale = layer.CoastWidth / (0.070703125f * worldHeight);
                cs.SetInts("_Dimensions", w, h);
                cs.SetInts("_NoiseDimensions", displace.width, displace.height);
                cs.SetInts("_TouchTextureDimensions", touchTex.width, touchTex.height);
                cs.SetInt("_AreaCount", layer.GpuAreas.Count);
                cs.SetFloat("_Aspect", aspect);
                cs.SetFloat("_ScreenAspect", screenAspect);
                cs.SetFloat("_TimeSeconds", scaledTime);
                cs.SetFloat("_CoastScaleX", 1f + Mathf.Min(16f, coastScale / aspect));
                cs.SetFloat("_CoastScaleY", 1f + Mathf.Min(16f, coastScale));
                cs.SetFloat("_RingStep", Mathf.Min(16f, layer.OutlineWidth * baseH * 2f / worldHeight));

                // 1. BuildSources
                int kBuild = cs.FindKernel("BuildSources");
                cs.SetBuffer(kBuild, "_Areas", layer.AreaBuffer);
                cs.SetTexture(kBuild, "_Sources", layer.SourcesRt);
                cs.SetTexture(kBuild, "_AuxSources", layer.AuxSourcesRt);
                cs.Dispatch(kBuild, gx, gy, 1);

                // 2. ComposeSources
                int kCompose = cs.FindKernel("ComposeSources");
                cs.SetTexture(kCompose, "_Sources", layer.SourcesRt);
                cs.SetTexture(kCompose, "_AuxSources", layer.AuxSourcesRt);
                cs.SetTexture(kCompose, "_Compose", layer.ComposeRt);
                cs.SetTexture(kCompose, "_AuxCompose", layer.AuxComposeRt);
                cs.Dispatch(kCompose, gx, gy, 1);

                // 3. BuildTouch (planet contact ripples)
                if (layer.GpuTouches.Count > 0)
                {
                    if (layer.TouchBuffer == null || layer.TouchBuffer.count < layer.GpuTouches.Count)
                    {
                        layer.TouchBuffer?.Release();
                        layer.TouchBuffer = new ComputeBuffer(10, 16);
                    }
                    layer.TouchBuffer.SetData(layer.GpuTouches);
                    cs.SetInt("_TouchCount", layer.GpuTouches.Count);
                    int kTouch = cs.FindKernel("BuildTouch");
                    cs.SetBuffer(kTouch, "_Touches", layer.TouchBuffer);
                    cs.SetTexture(kTouch, "_TouchTexture", touchTex);
                    cs.SetTexture(kTouch, "_AuxCompose", layer.AuxComposeRt);
                    cs.Dispatch(kTouch, gx, gy, 1);
                }

                // 4. WarpActive
                int kWarp = cs.FindKernel("WarpActive");
                cs.SetTexture(kWarp, "_NoiseTexture", displace);
                cs.SetTexture(kWarp, "_Compose", layer.ComposeRt);
                cs.SetTexture(kWarp, "_Effect", layer.EffectRt);
                cs.SetTexture(kWarp, "_RingOutput", layer.PingRt);
                cs.Dispatch(kWarp, gx, gy, 1);

                // 5. 5-Pass DilateRing (exact 1.0 Gaussian glow weights)
                int kDilate = cs.FindKernel("DilateRing");
                for (int pass = 0; pass < RingGlowWeights.Length; pass++)
                {
                    cs.SetFloat("_GlowWeight", RingGlowWeights[pass]);
                    cs.SetInt("_RingPass", pass);
                    cs.SetTexture(kDilate, "_Effect", layer.EffectRt);
                    cs.SetTexture(kDilate, "_RingInput", (pass & 1) == 0 ? layer.PingRt : layer.PongRt);
                    cs.SetTexture(kDilate, "_RingOutput", (pass & 1) == 0 ? layer.PongRt : layer.PingRt);
                    cs.Dispatch(kDilate, gx, gy, 1);
                }

                // 6. ExportMasks
                int kExport = cs.FindKernel("ExportMasks");
                cs.SetTexture(kExport, "_Effect", layer.EffectRt);
                cs.SetTexture(kExport, "_AuxCompose", layer.AuxComposeRt);
                cs.SetTexture(kExport, "_EffectNormalized", layer.MainOutRt);
                cs.SetTexture(kExport, "_AuxNormalized", layer.AuxOutRt);
                cs.Dispatch(kExport, gx, gy, 1);

                // 7. WarpColors (when any decoration uses a custom tint)
                if (layer.Colored)
                {
                    RasterizeColors(layer, w, h, aspect);
                    int kColors = cs.FindKernel("WarpColors");
                    cs.SetTexture(kColors, "_NoiseTexture", displace);
                    cs.SetTexture(kColors, "_RawActiveColors", layer.RawActiveColorsTex);
                    cs.SetTexture(kColors, "_WarpedActiveColors", layer.WarpedActiveColorsRt);
                    cs.Dispatch(kColors, gx, gy, 1);
                }

                Vector4 uTime = new Vector4(scaledTime * 0.05f, scaledTime, scaledTime * 2f, scaledTime * 3f);
                Vector4 screenVec = new Vector4(cam.pixelWidth, cam.pixelHeight, 1f + 1f / Mathf.Max(1, cam.pixelWidth), 1f + 1f / Mathf.Max(1, cam.pixelHeight));
                Vector4 texelSize = new Vector4(1f / w, 1f / h, w, h);
                Vector4 viewVec = new Vector4(aspect, screenAspect, 0f, 0f);
                float touchShine = 0.63f + 0.37f * Mathf.Sin(scaledTime * 43f) * 2f;

                // Secondary (Disabled) quad
                if (layer.HasDisabled)
                {
                    Shader secShader = _mod.PickSecondaryShader(layer.Colored);
                    Material secMat = layer.GetMaterial(layer.SecondaryMats, secShader);
                    if (secMat != null)
                    {
                        BindSharedUniforms(secMat, layer, viewVec, uTime, screenVec, texelSize, cam.backgroundColor, touchShine, contactCount);
                        if (layer.Colored && layer.DisabledColorsTex != null) secMat.SetTexture("uDisabledColors", layer.DisabledColorsTex);
                        if (layer.SecondaryQuad == null)
                        {
                            layer.SecondaryQuad = QuadVisualHelpers.CreateQuad($"PEV.NF.Sec.{layer.SortingOrder}", secMat, out layer.SecondaryRenderer);
                            UnityEngine.Object.DontDestroyOnLoad(layer.SecondaryQuad);
                        }
                        else layer.SecondaryRenderer.sharedMaterial = secMat;
                        QuadVisualHelpers.SyncFullscreenQuad(layer.SecondaryQuad, layer.SecondaryRenderer, cam, layer.SortingLayerId, layer.SortingOrder, true);
                    }
                }
                else
                {
                    QuadVisualHelpers.SyncFullscreenQuad(layer.SecondaryQuad, layer.SecondaryRenderer, null, 0, 0, false);
                }

                // Primary (Active / Ready / Hover) quad
                if (layer.HasActiveOrReady || hoverVisible)
                {
                    Shader priShader = _mod.PickPrimaryShader(captureScene, hoverVisible, layer.Colored);
                    Material priMat = layer.GetMaterial(layer.PrimaryMats, priShader);
                    if (priMat != null)
                    {
                        BindSharedUniforms(priMat, layer, viewVec, uTime, screenVec, texelSize, cam.backgroundColor, touchShine, contactCount);
                        if (layer.Colored)
                        {
                            if (layer.WarpedActiveColorsRt != null) priMat.SetTexture("uActiveColors", layer.WarpedActiveColorsRt);
                            if (layer.DisabledColorsTex != null) priMat.SetTexture("uDisabledColors", layer.DisabledColorsTex);
                        }
                        if (layer.PrimaryQuad == null)
                        {
                            layer.PrimaryQuad = QuadVisualHelpers.CreateQuad($"PEV.NF.Pri.{layer.SortingOrder}", priMat, out layer.PrimaryRenderer);
                            UnityEngine.Object.DontDestroyOnLoad(layer.PrimaryQuad);
                        }
                        else layer.PrimaryRenderer.sharedMaterial = priMat;
                        QuadVisualHelpers.SyncFullscreenQuad(layer.PrimaryQuad, layer.PrimaryRenderer, cam, layer.SortingLayerId, layer.SortingOrder + 1, true);
                    }
                }
                else
                {
                    QuadVisualHelpers.SyncFullscreenQuad(layer.PrimaryQuad, layer.PrimaryRenderer, null, 0, 0, false);
                }
            }

            private void BindSharedUniforms(
                Material mat,
                DepthLayerState layer,
                Vector4 viewVec,
                Vector4 uTime,
                Vector4 screenVec,
                Vector4 texelSize,
                Color bg,
                float touchShine,
                int contactCount)
            {
                mat.SetVector("uView", viewVec);
                mat.SetVector("uUnityTime", uTime);
                mat.SetVector("_PEVScreenParams", screenVec);
                mat.SetVector("_EffectRT_TexelSize", texelSize);
                mat.SetTexture("uMasks", layer.MainOutRt);
                mat.SetTexture("uAuxMasks", layer.AuxOutRt);
                if (_mod._displaceTex != null) mat.SetTexture("uDisplaceTex", _mod._displaceTex);
                if (_mod._sparkTex != null) mat.SetTexture("uSparkTex", _mod._sparkTex);
                if (_mod._noiseTex != null) mat.SetTexture("uNoiseTex", _mod._noiseTex);
                mat.SetColor("_PEVBackground", bg);
                mat.SetFloat("_TouchPosShine", touchShine);
                mat.SetInt("_TouchPosCount", contactCount);
                if (contactCount > 0) mat.SetVectorArray("_TouchPos", layer.TouchPosArray);
            }

            private bool UpdateContacts(
                DepthLayerState layer,
                float time,
                float aspect,
                float screenAspect,
                float touchScale,
                IReadOnlyList<PlanetSnapshot> planets,
                out int contactCount)
            {
                const int capacity = 10;
                if (layer.LastContactTime >= 0f && time < layer.LastContactTime)
                    layer.ContactSlots.Clear();
                layer.LastContactTime = time;

                for (int i = 0; i < layer.ContactSlots.Count; i++)
                {
                    var s = layer.ContactSlots[i];
                    float t = Mathf.Clamp01((time - s.StartTime) / 0.1f);
                    s.Scale = s.StartScale + (s.EndScale - s.StartScale) * t;
                    s.Seen = false;
                }

                contactCount = 0;
                for (int p = 0; p < planets.Count && contactCount < capacity; p++)
                {
                    var pl = planets[p];
                    float px = pl.ViewportPosition.x * 2f - 1f;
                    float py = (pl.ViewportPosition.y * 2f - 1f) / aspect;

                    int normalIdx = -1, invertedIdx = -1, subtract = 0;
                    for (int a = 0; a < layer.Areas.Count; a++)
                    {
                        var area = layer.Areas[a];
                        if (!area.IsActive || area.Gpu.hx <= 0f || area.Gpu.hy <= 0f) continue;
                        float dx = px - area.Gpu.cx;
                        float dy = py - area.Gpu.cy;
                        float c = Mathf.Cos(-area.Gpu.angleRadians);
                        float sn = Mathf.Sin(-area.Gpu.angleRadians);
                        bool inside = Mathf.Abs(dx * c - dy * sn) <= area.Gpu.hx && Mathf.Abs(dx * sn + dy * c) <= area.Gpu.hy;
                        if (!inside) continue;
                        if (area.IsInverted) { subtract++; if (invertedIdx < 0) invertedIdx = a; }
                        else if (normalIdx < 0) normalIdx = a;
                    }

                    bool hasNormal = normalIdx >= 0;
                    if (hasNormal == ((subtract & 1) != 0)) continue;

                    var styleArea = layer.Areas[hasNormal ? normalIdx : invertedIdx];
                    if (styleArea.TouchSize <= 0f || styleArea.TouchOpacity <= 0f)
                    {
                        for (int s = 0; s < layer.ContactSlots.Count; s++)
                        {
                            if (layer.ContactSlots[s].PlanetId == pl.Index)
                            {
                                layer.ContactSlots[s].Held = false;
                                layer.ContactSlots[s].Scale = 0f;
                                layer.ContactSlots[s].StartScale = 0f;
                                layer.ContactSlots[s].EndScale = 0f;
                            }
                        }
                        continue;
                    }

                    layer.TouchPosArray[contactCount++] = new Vector4(
                        pl.ViewportPosition.x * screenAspect,
                        pl.ViewportPosition.y,
                        styleArea.TouchSize * touchScale,
                        1f + styleArea.TouchOpacity);

                    int slotIdx = -1;
                    for (int s = 0; s < layer.ContactSlots.Count; s++)
                        if (layer.ContactSlots[s].Held && layer.ContactSlots[s].PlanetId == pl.Index) { slotIdx = s; break; }
                    bool existed = slotIdx >= 0;
                    if (!existed)
                        for (int s = 0; s < layer.ContactSlots.Count; s++)
                            if (!layer.ContactSlots[s].Held) { slotIdx = s; break; }
                    if (slotIdx < 0 && layer.ContactSlots.Count < capacity)
                    {
                        slotIdx = layer.ContactSlots.Count;
                        layer.ContactSlots.Add(new ContactSlot());
                    }
                    if (slotIdx < 0) continue;

                    var slot = layer.ContactSlots[slotIdx];
                    if (!existed)
                    {
                        slot.Held = true;
                        slot.PlanetId = pl.Index;
                        slot.StartTime = time;
                        slot.StartScale = slot.Scale = 0f;
                        slot.EndScale = 1f;
                    }
                    slot.X = pl.ViewportPosition.x;
                    slot.Y = pl.ViewportPosition.y;
                    slot.Size = styleArea.TouchSize;
                    slot.Opacity = styleArea.TouchOpacity;
                    slot.Seen = true;
                }

                bool anyVisible = false;
                for (int i = 0; i < layer.ContactSlots.Count; i++)
                {
                    var s = layer.ContactSlots[i];
                    if (s.Held && !s.Seen)
                    {
                        s.Held = false;
                        s.StartTime = time;
                        s.StartScale = s.Scale;
                        s.EndScale = 0f;
                    }
                    if (s.Held || s.Scale > 0f) anyVisible = true;
                    if (s.Scale > 0f)
                    {
                        layer.GpuTouches.Add(new TouchGpu
                        {
                            cx = s.X,
                            cy = s.Y,
                            scale = s.Scale * s.Size * touchScale,
                            opacity = 1f + s.Opacity
                        });
                    }
                }
                return anyVisible;
            }

            private static void RasterizeColors(DepthLayerState layer, int w, int h, float aspect)
            {
                var defCol = new Color32(
                    (byte)Mathf.RoundToInt(DefaultFieldColor.r * 255f),
                    (byte)Mathf.RoundToInt(DefaultFieldColor.g * 255f),
                    (byte)Mathf.RoundToInt(DefaultFieldColor.b * 255f),
                    255);
                for (int i = 0; i < layer.ActiveColorPixels.Length; i++)
                {
                    layer.ActiveColorPixels[i] = defCol;
                    layer.DisabledColorPixels[i] = defCol;
                }

                float invAspect = 1f / Mathf.Max(0.01f, aspect);
                for (int a = 0; a < layer.Areas.Count; a++)
                {
                    var area = layer.Areas[a];
                    if (area.Gpu.hx <= 0f || area.Gpu.hy <= 0f) continue;
                    var col32 = new Color32(
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(area.Color.r) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(area.Color.g) * 255f),
                        (byte)Mathf.RoundToInt(Mathf.Clamp01(area.Color.b) * 255f),
                        255);
                    float c = Mathf.Cos(area.Gpu.angleRadians);
                    float s = Mathf.Sin(area.Gpu.angleRadians);
                    float extX = Mathf.Abs(c) * area.Gpu.hx + Mathf.Abs(s) * area.Gpu.hy;
                    float extY = Mathf.Abs(s) * area.Gpu.hx + Mathf.Abs(c) * area.Gpu.hy;

                    int minX = Mathf.Clamp(Mathf.FloorToInt(((area.Gpu.cx - extX) * 0.5f + 0.5f) * w), 0, w - 1);
                    int maxX = Mathf.Clamp(Mathf.CeilToInt(((area.Gpu.cx + extX) * 0.5f + 0.5f) * w), 0, w - 1);
                    int minY = Mathf.Clamp(Mathf.FloorToInt((((area.Gpu.cy - extY) * aspect) * 0.5f + 0.5f) * h), 0, h - 1);
                    int maxY = Mathf.Clamp(Mathf.CeilToInt((((area.Gpu.cy + extY) * aspect) * 0.5f + 0.5f) * h), 0, h - 1);
                    var target = area.IsActive ? layer.ActiveColorPixels : layer.DisabledColorPixels;

                    for (int y = minY; y <= maxY; y++)
                    {
                        float py = (((y + 0.5f) / h) * 2f - 1f) * invAspect;
                        float dy = py - area.Gpu.cy;
                        int row = y * w;
                        for (int x = minX; x <= maxX; x++)
                        {
                            float px = ((x + 0.5f) / w) * 2f - 1f;
                            float dx = px - area.Gpu.cx;
                            float lx = c * dx + s * dy;
                            float ly = -s * dx + c * dy;
                            if (Mathf.Abs(lx) <= area.Gpu.hx && Mathf.Abs(ly) <= area.Gpu.hy)
                                target[row + x] = col32;
                        }
                    }
                }

                layer.RawActiveColorsTex.SetPixels32(layer.ActiveColorPixels);
                layer.RawActiveColorsTex.Apply(false, false);
                layer.DisabledColorsTex.SetPixels32(layer.DisabledColorPixels);
                layer.DisabledColorsTex.Apply(false, false);
            }

            public void Dispose()
            {
                foreach (var l in _layers.Values) l.Dispose();
                _layers.Clear();
            }
        }

        /// <summary>
        /// Embedded native UGUI 3x3 nine-grid expansion anchor picker mounted inside ADOFAI's
        /// AddDecoration inspector panel whenever one or more pev.noise-field decorations are selected.
        /// </summary>
        private sealed class NoiseFieldAnchorWidget : IInspectorWidget
        {
            private static readonly (string Value, string Glyph, string ZhLabel)[] GridCells =
            {
                ("TopLeft",     "↖", "左上"),
                ("Top",         "↑", "上"),
                ("TopRight",    "↗", "右上"),
                ("Left",        "←", "左"),
                ("Center",      "●", "中"),
                ("Right",       "→", "右"),
                ("BottomLeft",  "↙", "左下"),
                ("Bottom",      "↓", "下"),
                ("BottomRight", "↘", "右下")
            };

            private static readonly Color PanelBg = new Color(0.11f, 0.12f, 0.16f, 0.92f);
            private static readonly Color CellIdleBg = new Color(0.19f, 0.21f, 0.27f, 1f);
            private static readonly Color CellActiveBg = new Color(1f, 0.33f, 0.33f, 1f);
            private static readonly Color CellIdleFg = new Color(0.84f, 0.86f, 0.92f, 1f);
            private static readonly Color CellActiveFg = Color.white;
            private static readonly Color HeaderFg = new Color(0.95f, 0.96f, 0.99f, 1f);
            private static readonly Color SubFg = new Color(0.68f, 0.71f, 0.78f, 1f);

            private readonly IEditorHost _editor;
            private readonly List<IParamMutation> _selected = new List<IParamMutation>();
            private readonly Image[] _cellBgs = new Image[9];
            private readonly Text[] _cellTexts = new Text[9];
            private GameObject _root;
            private Text _statusText;
            private Font _font;

            internal NoiseFieldAnchorWidget(IEditorHost editor)
            {
                _editor = editor;
            }

            public void MountUnityUi(RectTransform hostContainer)
            {
                if (hostContainer == null) return;
                _font = ResolveUiFont();

                _root = new GameObject("NoiseFieldAnchorGrid", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                var rootRt = _root.GetComponent<RectTransform>();
                rootRt.SetParent(hostContainer, worldPositionStays: false);

                var bg = _root.GetComponent<Image>();
                bg.color = PanelBg;

                var rootLe = _root.GetComponent<LayoutElement>();
                rootLe.minHeight = 166f;
                rootLe.preferredHeight = 166f;

                var vlg = _root.GetComponent<VerticalLayoutGroup>();
                vlg.padding = new RectOffset(10, 10, 8, 8);
                vlg.spacing = 6f;
                vlg.childAlignment = TextAnchor.UpperCenter;
                vlg.childControlWidth = true;
                vlg.childControlHeight = false;
                vlg.childForceExpandWidth = true;
                vlg.childForceExpandHeight = false;

                // Header row: title + active anchor readout
                var headerGo = new GameObject("Header", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                headerGo.transform.SetParent(rootRt, worldPositionStays: false);
                headerGo.GetComponent<LayoutElement>().preferredHeight = 20f;
                var hlg = headerGo.GetComponent<HorizontalLayoutGroup>();
                hlg.childControlWidth = true;
                hlg.childControlHeight = true;
                hlg.childForceExpandWidth = true;

                CreateText(headerGo.transform, "Title", "展开锚点 / Anchor", 13, FontStyle.Bold, HeaderFg, TextAnchor.MiddleLeft);
                _statusText = CreateText(headerGo.transform, "Value", "中 · Center", 12, FontStyle.Normal, CellActiveBg, TextAnchor.MiddleRight);

                // Centering wrapper around the 3x3 grid
                var gridWrap = new GameObject("GridWrap", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                gridWrap.transform.SetParent(rootRt, worldPositionStays: false);
                gridWrap.GetComponent<LayoutElement>().preferredHeight = 116f;
                var wrapLayout = gridWrap.GetComponent<HorizontalLayoutGroup>();
                wrapLayout.childAlignment = TextAnchor.MiddleCenter;
                wrapLayout.childControlWidth = false;
                wrapLayout.childControlHeight = false;
                wrapLayout.childForceExpandWidth = false;
                wrapLayout.childForceExpandHeight = false;

                var gridGo = new GameObject("Grid3x3", typeof(RectTransform), typeof(GridLayoutGroup), typeof(LayoutElement));
                gridGo.transform.SetParent(gridWrap.transform, worldPositionStays: false);
                var gridLe = gridGo.GetComponent<LayoutElement>();
                gridLe.preferredWidth = 116f;
                gridLe.preferredHeight = 116f;
                var gridRt = gridGo.GetComponent<RectTransform>();
                gridRt.sizeDelta = new Vector2(116f, 116f);

                var grid = gridGo.GetComponent<GridLayoutGroup>();
                grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                grid.constraintCount = 3;
                grid.cellSize = new Vector2(36f, 36f);
                grid.spacing = new Vector2(4f, 4f);
                grid.childAlignment = TextAnchor.MiddleCenter;

                for (int i = 0; i < GridCells.Length; i++)
                {
                    int idx = i;
                    var cell = GridCells[i];
                    var btnGo = new GameObject("Cell_" + cell.Value, typeof(RectTransform), typeof(Image), typeof(Button));
                    btnGo.transform.SetParent(gridRt, worldPositionStays: false);

                    var img = btnGo.GetComponent<Image>();
                    img.color = CellIdleBg;
                    _cellBgs[i] = img;

                    var btn = btnGo.GetComponent<Button>();
                    btn.targetGraphic = img;
                    var colors = btn.colors;
                    colors.normalColor = Color.white;
                    colors.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
                    colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
                    btn.colors = colors;
                    btn.onClick.AddListener(() => OnSelectAnchor(GridCells[idx].Value));

                    var txt = CreateText(btnGo.transform, "Glyph", cell.Glyph, 16, FontStyle.Bold, CellIdleFg, TextAnchor.MiddleCenter);
                    var txtRt = txt.rectTransform;
                    txtRt.anchorMin = Vector2.zero;
                    txtRt.anchorMax = Vector2.one;
                    txtRt.offsetMin = Vector2.zero;
                    txtRt.offsetMax = Vector2.zero;
                    _cellTexts[i] = txt;
                }

                // Subtle hint row
                var hint = CreateText(rootRt, "Hint", "噪域缩放与旋转将围绕所选九宫格锚点展开", 11, FontStyle.Normal, SubFg, TextAnchor.MiddleCenter);
                var hintLe = hint.gameObject.AddComponent<LayoutElement>();
                hintLe.preferredHeight = 16f;

                RefreshVisuals();
            }

            public void OnSelectionChanged(IReadOnlyList<IParamMutation> selection)
            {
                _selected.Clear();
                if (selection != null)
                {
                    for (int i = 0; i < selection.Count; i++)
                    {
                        var m = selection[i];
                        if (m != null && m.IsAlive && string.Equals(m.EventId, "pev.noise-field", StringComparison.Ordinal))
                            _selected.Add(m);
                    }
                }
                RefreshVisuals();
            }

            public void OnTransactionApplied(EditorTransactionKind kind) => RefreshVisuals();
            public void OnDrawOverlayGui(Rect safeArea) { }

            private void OnSelectAnchor(string value)
            {
                if (_selected.Count == 0 || _editor == null) return;
                bool anyChanged = false;
                using (_editor.BeginTransaction("NoiseField.Anchor"))
                {
                    for (int i = 0; i < _selected.Count; i++)
                    {
                        var m = _selected[i];
                        if (m == null || !m.IsAlive) continue;
                        if (m.TrySet("anchor", value, out _))
                            anyChanged = true;
                    }
                }
                if (anyChanged) _editor.NotifyPreviewDirty();
                RefreshVisuals();
            }

            private void RefreshVisuals()
            {
                if (_root == null) return;
                bool show = _selected.Count > 0;
                if (_root.activeSelf != show) _root.SetActive(show);
                if (!show) return;

                string common = null;
                bool mixed = false;
                for (int i = 0; i < _selected.Count; i++)
                {
                    var m = _selected[i];
                    if (m == null || !m.IsAlive) continue;
                    string cur = m.GetString("anchor", "Center");
                    if (string.IsNullOrEmpty(cur)) cur = "Center";
                    if (common == null) common = cur;
                    else if (!string.Equals(common, cur, StringComparison.OrdinalIgnoreCase))
                    {
                        mixed = true;
                        break;
                    }
                }
                if (common == null) common = "Center";

                string zh = "中";
                for (int i = 0; i < GridCells.Length; i++)
                {
                    bool isSelected = !mixed && string.Equals(GridCells[i].Value, common, StringComparison.OrdinalIgnoreCase);
                    if (isSelected) zh = GridCells[i].ZhLabel;
                    if (_cellBgs[i] != null) _cellBgs[i].color = isSelected ? CellActiveBg : CellIdleBg;
                    if (_cellTexts[i] != null) _cellTexts[i].color = isSelected ? CellActiveFg : CellIdleFg;
                }

                if (_statusText != null)
                    _statusText.text = mixed ? "混合 · Mixed" : $"{zh} · {common}";
            }

            private Text CreateText(Transform parent, string name, string content, int size, FontStyle style, Color color, TextAnchor align)
            {
                var go = new GameObject(name, typeof(RectTransform), typeof(Text));
                go.transform.SetParent(parent, worldPositionStays: false);
                var t = go.GetComponent<Text>();
                if (_font != null) t.font = _font;
                t.text = content;
                t.fontSize = size;
                t.fontStyle = style;
                t.color = color;
                t.alignment = align;
                t.horizontalOverflow = HorizontalWrapMode.Overflow;
                t.verticalOverflow = VerticalWrapMode.Overflow;
                t.raycastTarget = false;
                return t;
            }

            private static Font ResolveUiFont()
            {
                try
                {
                    var f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    if (f != null) return f;
                }
                catch { }
                try
                {
                    var f = Resources.GetBuiltinResource<Font>("Arial.ttf");
                    if (f != null) return f;
                }
                catch { }
                try { return Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Segoe UI", "Arial" }, 14); }
                catch { return null; }
            }

            public void Dispose()
            {
                _selected.Clear();
                if (_root != null)
                {
                    UnityEngine.Object.Destroy(_root);
                    _root = null;
                }
            }
        }
    }
}
