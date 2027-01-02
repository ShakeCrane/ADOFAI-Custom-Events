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
using PEV.Host.ADOFAI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace PEV.Events.NoiseField
{
    /// <summary>
    /// Full 100%-parity self-contained NoiseField + NoiseFieldState native .event module.
    /// Executes the NoiseFieldCoverage.compute kernels (including 5-pass DilateRing, BuildTouch,
    /// WarpColors, and the pre-warp + final native keep-mask passes), selects among all 10
    /// PEVNoise_* shader variants per depth layer, binds all
    /// exact Phira-Pro shader uniforms/textures, and tracks every duplicated decoration independently by EventUid.
    /// Scale convention: scale [100, 100] equals 1x1 ADOFAI tile (tileSize x tileSize world units),
    /// synced to the native AddDecoration carrier sprite, selection border, gizmo drag ratio, and collider.
    /// Zero code in PEV.Core.
    /// </summary>
    public sealed class NoiseFieldModule : IPevEventModule
    {
        private const float DefaultTileSize = 1.5f; // ADOFAI LongDimensions.x * 2f
        private const float CarrierPixelsPerUnit = 100f;
        private const string NoiseFieldVirtualImage = "pev/pev.noise-field";
        private const int MaxParticlesPerEmitter = 128;
        private const int MaxTotalAreasPerLayer = 1024;
        private const int MaxTotalGpuAreasPerLayer = 1024;
        private const int MaxMaskAlphaDimension = 96;
        private const int MaxMaskCaptureDimension = 1024;
        // Process-wide NoiseField budget (shared by every runtime/editor-preview driver): bounds
        // the number of depth layers and the estimated RenderTexture bytes they may allocate.
        internal const int MaxGlobalLayers = 12;
        internal const long MaxGlobalRtBytes = 256L * 1024 * 1024;
        // Set to true after rebuilding assets/noise-field.bundle with updated NoiseFieldCoverage.compute (requires activated Unity Editor license).
        // Until then, circular/elliptical areas are emitted as disjoint angle-spaced GPU strip rects straight into the native BuildSources kernel.
        private const bool BundleSupportsCircleBit = true;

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
            public uint flags; // bit 0 active, bit 1 inverted, bit 2 ready, bit 3 circle/ellipse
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
            public bool IsCircle;
        }

        private readonly struct LayerKey : IEquatable<LayerKey>
        {
            public readonly int SortingLayerId;
            public readonly int SortingOrder;
            public readonly int UnityLayer;
            public readonly int MaskMode;
            public readonly string MaskTag;
            // Normalized (ordinal-sorted, distinct) user tag tokens of the instances in this layer.
            // r150's SpriteAlphaMask matches providers by the target's own tags, so instances with
            // different tag sets must never share one layer's mask buffer.
            public readonly string MaskTagSet;

            public LayerKey(int sortingLayerId, int sortingOrder, int unityLayer, int maskMode = 0, string maskTag = "", string maskTagSet = "")
            {
                SortingLayerId = sortingLayerId;
                SortingOrder = sortingOrder;
                UnityLayer = unityLayer;
                MaskMode = maskMode;
                MaskTag = maskTag ?? "";
                MaskTagSet = maskTagSet ?? "";
            }

            public bool Equals(LayerKey other) =>
                SortingLayerId == other.SortingLayerId &&
                SortingOrder == other.SortingOrder &&
                UnityLayer == other.UnityLayer &&
                MaskMode == other.MaskMode &&
                string.Equals(MaskTag, other.MaskTag, StringComparison.Ordinal) &&
                string.Equals(MaskTagSet, other.MaskTagSet, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is LayerKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = SortingLayerId;
                    hash = (hash * 397) ^ SortingOrder;
                    hash = (hash * 397) ^ UnityLayer;
                    hash = (hash * 397) ^ MaskMode;
                    hash = (hash * 397) ^ (MaskTag != null ? MaskTag.GetHashCode() : 0);
                    hash = (hash * 397) ^ (MaskTagSet != null ? MaskTagSet.GetHashCode() : 0);
                    return hash;
                }
            }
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

        private sealed class AlphaShapeCache
        {
            public DecorationKind Kind;
            public Sprite Sprite;
            public string TextValue;
            public Font Font;
            public int FontSize;
            public FontStyle FontStyle;
            public TextAnchor Alignment;
            public float LineSpacing;
            public bool SupportRichText;
            public HorizontalWrapMode HorizontalOverflow;
            public VerticalWrapMode VerticalOverflow;
            public bool ResizeTextForBestFit;
            public int ResizeTextMinSize;
            public int ResizeTextMaxSize;
            public Vector2 RectSize;
            public int Width;
            public int Height;
            public float[] Alpha;
            public Vector4 UvRect; // xy = cropped rect origin, zw = cropped rect span, in [0,1] target quad UV space
            public bool HasAlpha;
        }

        private IPackageContext _pkg;
        private ICoreServices _core;
        private ComputeShader _compute;
        private readonly Dictionary<string, Shader> _shaders = new Dictionary<string, Shader>(StringComparer.OrdinalIgnoreCase);
        private Texture2D _displaceTex;
        private Texture2D _sparkTex;
        private Texture2D _noiseTex;
        private Texture2D _touchTex;
        private Texture2D _carrierTex;
        private Sprite _carrierSprite;
        private int _carrierPixelSize;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
            // Export-only scope: bundles/textures are intentionally unavailable and no runtime renders.
            if (core.HasCapability("scope.export-only")) return;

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

        internal Sprite EnsureCarrierSprite(float tileSize)
        {
            int px = Mathf.Clamp(Mathf.RoundToInt(tileSize * CarrierPixelsPerUnit), 16, 512);
            if (_carrierSprite != null && _carrierTex != null && _carrierPixelSize == px)
                return _carrierSprite;

            if (_carrierSprite != null) { UnityEngine.Object.Destroy(_carrierSprite); _carrierSprite = null; }
            if (_carrierTex != null) { UnityEngine.Object.Destroy(_carrierTex); _carrierTex = null; }

            _carrierTex = new Texture2D(px, px, TextureFormat.RGBA32, false)
            {
                name = "PEV.NoiseField.CarrierTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.DontSave
            };
            var clear = new Color32[px * px];
            _carrierTex.SetPixels32(clear);
            _carrierTex.Apply(false, true);

            _carrierSprite = Sprite.Create(
                _carrierTex,
                new Rect(0f, 0f, px, px),
                new Vector2(0.5f, 0.5f),
                CarrierPixelsPerUnit);
            _carrierSprite.name = "PEV.NoiseField.CarrierSprite";
            _carrierSprite.hideFlags = HideFlags.DontSave;
            _carrierPixelSize = px;
            return _carrierSprite;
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
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;

        public void Dispose()
        {
            _compute = null;
            _shaders.Clear();
            if (_carrierSprite != null) { UnityEngine.Object.Destroy(_carrierSprite); _carrierSprite = null; }
            if (_carrierTex != null) { UnityEngine.Object.Destroy(_carrierTex); _carrierTex = null; }
            _carrierPixelSize = 0;
        }

        /// <summary>
        /// Anchor semantics: the chosen anchor point sits on the decoration's origin so scaling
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

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private sealed class DepthLayerState : IDisposable
        {
            internal readonly LayerKey Key;
            internal readonly List<AreaMeta> Areas = new List<AreaMeta>();
            internal readonly List<AreaGpu> GpuAreas = new List<AreaGpu>();
            internal readonly List<TouchGpu> GpuTouches = new List<TouchGpu>();
            internal readonly List<ContactSlot> ContactSlots = new List<ContactSlot>();
            internal readonly Vector4[] TouchPosArray = new Vector4[10];
            internal float LastContactTime = -1f;

            internal ComputeBuffer AreaBuffer;
            internal ComputeBuffer TouchBuffer;
            internal RenderTexture SourcesRt, AuxSourcesRt, ComposeRt, AuxComposeRt, EffectRt, PingRt, PongRt, MainOutRt, AuxOutRt, MaskRt, MaskScratchRt;
            internal Texture2D RawActiveColorsTex, DisabledColorsTex;
            internal RenderTexture WarpedActiveColorsRt;
            internal Color32[] ActiveColorPixels, DisabledColorPixels;

            internal GameObject Root;
            internal GameObject SecondaryQuad, PrimaryQuad;
            internal MeshRenderer SecondaryRenderer, PrimaryRenderer;
            internal readonly Dictionary<Shader, Material> SecondaryMats = new Dictionary<Shader, Material>();
            internal readonly Dictionary<Shader, Material> PrimaryMats = new Dictionary<Shader, Material>();

            internal float CoastWidth = 0.5f;
            internal float OutlineWidth = 0.045f;
            internal float AnimSpeed = 1f;
            internal NoiseFieldDriver Owner;
            internal bool BudgetCounted;
            internal long ReservedBytes;
            internal bool HasActiveOrReady;
            internal bool HasDisabled;
            internal bool HasCircle;
            internal bool Colored;
            internal int IdleFrames;

            internal DepthLayerState(LayerKey key)
            {
                Key = key;
            }

            internal void ResetFrameInput()
            {
                Areas.Clear();
                GpuAreas.Clear();
                GpuTouches.Clear();
                HasActiveOrReady = false;
                HasDisabled = false;
                HasCircle = false;
                Colored = false;
            }

            internal void EnsureRoot()
            {
                if (Root != null) return;
                Root = new GameObject($"PEV.NF.Layer.{Key.SortingOrder}")
                {
                    layer = Key.UnityLayer,
                    hideFlags = HideFlags.DontSave
                };
                UnityEngine.Object.DontDestroyOnLoad(Root);
                var sorting = Root.AddComponent<SortingGroup>();
                sorting.sortingLayerID = Key.SortingLayerId;
                sorting.sortingOrder = Key.SortingOrder;
                Root.SetActive(false);
            }

            internal void SyncRootCamera(Camera cam, bool visible)
            {
                if (Root == null) return;
                if (!visible || cam == null || !cam.orthographic)
                {
                    Root.transform.localScale = Vector3.zero;
                    if (Root.activeSelf) Root.SetActive(false);
                    return;
                }
                float span = cam.farClipPlane - cam.nearClipPlane;
                if (span <= 1e-4f)
                {
                    if (Root.activeSelf) Root.SetActive(false);
                    return;
                }
                float distance = Mathf.Min(Mathf.Max(cam.nearClipPlane + 0.1f, 1f), cam.nearClipPlane + span * 0.5f);
                float h = cam.orthographicSize * 2f;
                float w = h * Mathf.Max(0.1f, cam.aspect);
                var camTr = cam.transform;
                Root.transform.position = camTr.position + camTr.forward * distance;
                Root.transform.rotation = camTr.rotation;
                Root.transform.localScale = new Vector3(w, h, 1f);
                if (!Root.activeSelf) Root.SetActive(true);
            }

            internal void EnsureChildQuad(ref GameObject quad, ref MeshRenderer renderer, string childName, Material mat, int childOrder)
            {
                EnsureRoot();
                if (quad == null)
                {
                    quad = QuadVisualHelpers.CreateQuad(childName, mat, out renderer);
                    quad.layer = Key.UnityLayer;
                    quad.hideFlags = HideFlags.DontSave;
                    quad.transform.SetParent(Root.transform, worldPositionStays: false);
                    quad.transform.localPosition = Vector3.zero;
                    quad.transform.localRotation = Quaternion.identity;
                    quad.transform.localScale = Vector3.one;
                    renderer.sortingLayerID = Key.SortingLayerId;
                    renderer.sortingOrder = childOrder;
                }
                else
                {
                    renderer.sharedMaterial = mat;
                    renderer.sortingLayerID = Key.SortingLayerId;
                    renderer.sortingOrder = childOrder;
                }
                if (!quad.activeSelf) quad.SetActive(true);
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
                if (Key.MaskMode == 2 || Key.MaskMode == 3)
                {
                    // MaskRt is the per-layer keep-mask. Classic SpriteMask providers accumulate
                    // their individually thresholded coverage into it, so it needs random write.
                    MaskRt = QuadVisualHelpers.EnsureRenderTexture(MaskRt, w, h, RenderTextureFormat.ARGB32, true, FilterMode.Point);
                    MaskScratchRt = QuadVisualHelpers.EnsureRenderTexture(MaskScratchRt, w, h, RenderTextureFormat.ARGB32, false, FilterMode.Point);
                }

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
                    mat = new Material(shader) { hideFlags = HideFlags.DontSave };
                    ApplyStaticConstants(mat);
                    cache[shader] = mat;
                }
                return mat;
            }

            internal void Hide()
            {
                if (SecondaryQuad != null && SecondaryQuad.activeSelf) SecondaryQuad.SetActive(false);
                if (PrimaryQuad != null && PrimaryQuad.activeSelf) PrimaryQuad.SetActive(false);
                if (Root != null)
                {
                    Root.transform.localScale = Vector3.zero;
                    if (Root.activeSelf) Root.SetActive(false);
                }
            }

            public void Dispose()
            {
                NoiseFieldRtBudget.ReleaseLayer(this);
                Hide();
                AreaBuffer?.Release(); AreaBuffer = null;
                TouchBuffer?.Release(); TouchBuffer = null;
                ReleaseRt(ref SourcesRt); ReleaseRt(ref AuxSourcesRt);
                ReleaseRt(ref ComposeRt); ReleaseRt(ref AuxComposeRt);
                ReleaseRt(ref EffectRt); ReleaseRt(ref PingRt); ReleaseRt(ref PongRt);
                ReleaseRt(ref MainOutRt); ReleaseRt(ref AuxOutRt);
                ReleaseRt(ref MaskRt); ReleaseRt(ref MaskScratchRt);
                ReleaseRt(ref WarpedActiveColorsRt);
                if (RawActiveColorsTex != null) { UnityEngine.Object.Destroy(RawActiveColorsTex); RawActiveColorsTex = null; }
                if (DisabledColorsTex != null) { UnityEngine.Object.Destroy(DisabledColorsTex); DisabledColorsTex = null; }
                if (Root != null) { UnityEngine.Object.Destroy(Root); Root = null; }
                SecondaryQuad = null; PrimaryQuad = null;
                SecondaryRenderer = null; PrimaryRenderer = null;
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

        /// <summary>
        /// Process-wide budget for NoiseField depth layers and their estimated RenderTexture bytes.
        /// Every driver (gameplay runtime or editor preview) registers here, so stacking many
        /// distinct sorting/mask layers or huge viewports cannot allocate unbounded GPU memory.
        /// Over-limit requests first reclaim layers that hold no areas this frame, then reject the
        /// new layer (layer cap) or skip rendering it (byte cap) while logging once per driver.
        /// </summary>
        private static class NoiseFieldRtBudget
        {
            private static readonly object Sync = new object();
            private static readonly List<NoiseFieldDriver> Drivers = new List<NoiseFieldDriver>();
            private static int _liveLayers;
            private static long _reservedBytes;

            internal static int LiveLayers { get { lock (Sync) return _liveLayers; } }
            internal static long ReservedBytes { get { lock (Sync) return _reservedBytes; } }

            internal static long EstimateLayerBytes(int width, int height, int maskMode, bool needColors)
            {
                long pixels = (long)Math.Max(1, width) * Math.Max(1, height);
                // 5 x ARGBInt (16 B/px) + 2 x RInt (4 B/px) + 2 x ARGB32 (4 B/px) = 96 B/px base.
                long bytesPerPixel = 96;
                if (maskMode == 2 || maskMode == 3) bytesPerPixel += 8; // MaskRt + MaskScratchRt (ARGB32)
                if (needColors) bytesPerPixel += 12;                    // Warped RT + two RGBA32 textures
                return pixels * bytesPerPixel;
            }

            // Global layer admission. Callers must set DepthLayerState.BudgetCounted = true once
            // admitted; DepthLayerState.Dispose releases the slot and byte reservation exactly once.
            internal static bool TryAcquireLayerSlot()
            {
                lock (Sync)
                {
                    if (_liveLayers >= MaxGlobalLayers) return false;
                    _liveLayers++;
                    return true;
                }
            }

            // Atomically replaces one layer's byte reservation (current -> next). Returns false when
            // the aggregate estimate would exceed MaxGlobalRtBytes; the budget is left unchanged.
            internal static bool TryReplaceReservation(long currentBytes, long nextBytes)
            {
                if (nextBytes < 0) nextBytes = 0;
                lock (Sync)
                {
                    if (nextBytes > MaxGlobalRtBytes) return false;
                    long total = _reservedBytes - Math.Max(0, currentBytes) + nextBytes;
                    if (total > MaxGlobalRtBytes) return false;
                    _reservedBytes = total;
                    return true;
                }
            }

            internal static void ReleaseLayer(DepthLayerState layer)
            {
                if (layer == null) return;
                lock (Sync)
                {
                    if (!layer.BudgetCounted) return;
                    layer.BudgetCounted = false;
                    _liveLayers = Math.Max(0, _liveLayers - 1);
                    _reservedBytes = Math.Max(0, _reservedBytes - Math.Max(0, layer.ReservedBytes));
                    layer.ReservedBytes = 0;
                }
            }

            internal static void RegisterDriver(NoiseFieldDriver driver)
            {
                if (driver == null) return;
                lock (Sync) { if (!Drivers.Contains(driver)) Drivers.Add(driver); }
            }

            internal static void UnregisterDriver(NoiseFieldDriver driver)
            {
                if (driver == null) return;
                lock (Sync) Drivers.Remove(driver);
            }

            // Reclaims layers that hold no areas (idle this frame) across all registered drivers.
            // Drivers snapshot their layer dictionary before rendering, so mid-frame eviction is safe.
            internal static int ReclaimIdleLayers()
            {
                List<NoiseFieldDriver> snapshot;
                lock (Sync) snapshot = new List<NoiseFieldDriver>(Drivers);
                int reclaimed = 0;
                foreach (var driver in snapshot)
                {
                    try { reclaimed += driver.EvictIdleLayers(); }
                    catch { }
                }
                return reclaimed;
            }

            internal static void ResetForTests()
            {
                lock (Sync)
                {
                    Drivers.Clear();
                    _liveLayers = 0;
                    _reservedBytes = 0;
                }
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
            private readonly IAdofaiHost _host;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private readonly Dictionary<string, (FieldPhase Phase, double ActivateAt)> _tagStates =
                new Dictionary<string, (FieldPhase, double)>(StringComparer.Ordinal);
            private readonly Dictionary<LayerKey, DepthLayerState> _layers = new Dictionary<LayerKey, DepthLayerState>();
            private readonly List<ParticleDecorationView> _emitters = new List<ParticleDecorationView>();
            private readonly HashSet<ParticleSystemRenderer> _boundRenderers = new HashSet<ParticleSystemRenderer>();
            private readonly Dictionary<ParticleSystemRenderer, ParticleDecorationView> _frameSuppressed =
                new Dictionary<ParticleSystemRenderer, ParticleDecorationView>();
            private readonly Dictionary<ParticleSystemRenderer, IParticleRendererLease> _particleLeases =
                new Dictionary<ParticleSystemRenderer, IParticleRendererLease>();
            private readonly List<ParticleSystemRenderer> _leaseScratch = new List<ParticleSystemRenderer>();
            private readonly Dictionary<int, AlphaShapeCache> _alphaShapeCache = new Dictionary<int, AlphaShapeCache>();
            private readonly Dictionary<int, Mesh> _spriteMaskMeshes = new Dictionary<int, Mesh>();
            private readonly List<(Sprite Sprite, Transform Transform)> _frameMasks = new List<(Sprite, Transform)>();
            private readonly List<float> _frameMaskCutoffs = new List<float>();
            private CommandBuffer _maskCmd;
            private Material _maskMaterial;
            private MaterialPropertyBlock _maskMpb;
            private Texture2D _contactReadback;
            private bool _contactReadbackWarned;
            private double _time;
            private bool _layerBudgetLogged;
            private bool _byteBudgetLogged;

            internal NoiseFieldDriver(NoiseFieldModule mod, bool editorPreview)
            {
                _mod = mod;
                _editorPreview = editorPreview;
                _host = AdofaiHost.For(mod._core);
                NoiseFieldRtBudget.RegisterDriver(this);
            }

            private void WarnBudgetOnce(ref bool flag, string message)
            {
                if (flag) return;
                flag = true;
                try { _mod._pkg.Log?.Warn(message); } catch { }
            }

            private bool TryCreateLayer(LayerKey key, out DepthLayerState layer)
            {
                layer = null;
                if (!NoiseFieldRtBudget.TryAcquireLayerSlot())
                {
                    NoiseFieldRtBudget.ReclaimIdleLayers();
                    if (!NoiseFieldRtBudget.TryAcquireLayerSlot())
                    {
                        WarnBudgetOnce(ref _layerBudgetLogged,
                            $"NoiseField: global layer limit reached ({MaxGlobalLayers} layers across drivers); extra field layer rejected");
                        return false;
                    }
                }
                layer = new DepthLayerState(key) { Owner = this, BudgetCounted = true };
                return true;
            }

            // Evicts layers that hold no areas this frame (idle). Called by the global budget when
            // a layer/byte reservation is over limit; their GPU resources are destroyed immediately.
            internal int EvictIdleLayers()
            {
                List<LayerKey> idle = null;
                foreach (var kv in _layers)
                {
                    if (kv.Value.Areas.Count == 0)
                        (idle ?? (idle = new List<LayerKey>())).Add(kv.Key);
                }
                if (idle == null) return 0;
                for (int i = 0; i < idle.Count; i++)
                {
                    if (!_layers.TryGetValue(idle[i], out var layer)) continue;
                    _layers.Remove(idle[i]);
                    layer.Dispose();
                }
                return idle.Count;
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

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
            {
                _instances = instances ?? Array.Empty<IParamSnapshot>();
                if (_instances.Count == 0)
                {
                    foreach (var l in _layers.Values) l.Hide();
                    RestoreAllSuppressedRenderers();
                }
            }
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

            /// <summary>Normalized (ordinal-sorted, distinct) user tag token set for a target decoration.</summary>
            private static string MaskTagSignature(string tag)
            {
                if (string.IsNullOrEmpty(tag)) return string.Empty;
                string[] parts = tag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return string.Empty;
                Array.Sort(parts, StringComparer.Ordinal);
                int unique = 0;
                for (int i = 0; i < parts.Length; i++)
                    if (i == 0 || !string.Equals(parts[i], parts[i - 1], StringComparison.Ordinal))
                        parts[unique++] = parts[i];
                return string.Join(" ", parts, 0, unique);
            }

            private static bool MaskTagSetContains(string tagSet, string tag)
            {
                if (string.IsNullOrEmpty(tagSet) || string.IsNullOrEmpty(tag)) return false;
                int start = 0;
                while (start < tagSet.Length)
                {
                    int end = tagSet.IndexOf(' ', start);
                    if (end < 0) end = tagSet.Length;
                    if (end - start == tag.Length &&
                        string.CompareOrdinal(tagSet, start, tag, 0, tag.Length) == 0) return true;
                    start = end + 1;
                }
                return false;
            }

            private void RenderAllLayers()
            {
                _frameSuppressed.Clear();
                _boundRenderers.Clear();

                Camera cam = _mod._core.DecorationVisuals.MainCamera;
                if (cam == null || !cam.orthographic || cam.pixelWidth <= 0 || cam.pixelHeight <= 0 ||
                    cam.orthographicSize <= 0f || cam.aspect <= 0f ||
                    !Finite(cam.orthographicSize) || !Finite(cam.aspect) ||
                    _mod._compute == null)
                {
                    foreach (var l in _layers.Values) l.Hide();
                    SyncSuppressedRenderers();
                    return;
                }

                CollectParticleEmitters();
                bool hasInstances = _instances != null && _instances.Count > 0;
                if (!hasInstances && _emitters.Count == 0)
                {
                    foreach (var l in _layers.Values) l.Hide();
                    SyncSuppressedRenderers();
                    return;
                }

                foreach (var l in _layers.Values) l.ResetFrameInput();

                float tileSize = _host.Tiles.TileSize;
                Sprite carrierSprite = _mod.EnsureCarrierSprite(tileSize);

                float screenAspect = Mathf.Max(0.1f, cam.aspect);
                float clampedAspect = Mathf.Min(screenAspect, 1.7777778f);
                float worldHeight = Mathf.Max(0.1f, cam.orthographicSize * 2f);

                if (hasInstances)
                {
                    bool useAlphaMask = !_host.Controller.DisableV15Features;
                    for (int i = 0; i < _instances.Count; i++)
                    {
                        var inst = _instances[i];
                        if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                        if (!_host.Decorations.TryGetByUid(inst.Uid, out var decoration)) continue;
                        if (!(decoration is VisualDecorationView visual) || visual.Transform == null) continue;

                        Vector2 anchorSign = ResolveAnchorSign(inst.GetString("anchor", "Center"));

                        // Sync the native AddDecoration carrier sprite & collider so 100%x100% == 1x1 tile
                        // in both editor selection gizmos/clickboxes and rendered output.
                        SyncDecorationCarrier(visual, carrierSprite, tileSize, anchorSign);

                        if (!visual.IsVisible) continue;

                        string shape = inst.GetString("shape", "Rect") ?? "Rect";
                        bool isCircle = string.Equals(shape, "Circle", StringComparison.OrdinalIgnoreCase);
                        SpriteRenderer nativeRenderer = visual.SpriteRenderer;
                        int sortingLayerId = nativeRenderer != null ? nativeRenderer.sortingLayerID : 0;
                        int sortingOrder = nativeRenderer != null ? nativeRenderer.sortingOrder : 0;
                        int unityLayer = nativeRenderer != null ? nativeRenderer.gameObject.layer : (visual.Depth >= 0 ? 9 : 7);
                        int nativeMaskMode = (int)visual.MaskingType;
                        string nativeMaskTag = visual.MaskingTarget ?? "NO TAG";
                        // r150's Mask is a single SpriteMask silhouette on the carrier sprite; the
                        // dynamic compute field cannot be a mask source. Let the native carrier
                        // behave as the mask and do not draw the GPU field on top.
                        if (nativeMaskMode == 1) continue;
                        // r150 SpriteAlphaMask picks providers from each target's own tag tokens
                        // (the union of the per-tag mask groups). Keep those sets in the layer key
                        // so tag=a and tag=b instances on one sorting layer cannot share providers.
                        string nativeMaskTagSet = useAlphaMask && (nativeMaskMode == 2 || nativeMaskMode == 3)
                            ? MaskTagSignature(inst.Tag)
                            : string.Empty;
                        var layerKey = new LayerKey(sortingLayerId, sortingOrder, unityLayer, nativeMaskMode, nativeMaskTag, nativeMaskTagSet);

                        var phase = ResolvePhase(inst.Tag);
                        bool active = phase == FieldPhase.Active;
                        bool ready = phase == FieldPhase.Ready;
                        bool inverted = inst.GetBool("invert", false);
                        float coastWidth = Mathf.Clamp(inst.GetFloat("coastWidth", 0.5f), 0f, 4f);
                        float outlineWidth = Mathf.Clamp(inst.GetFloat("outlineWidth", 0.045f), 0.005f, 0.5f);
                        float animSpeed = Mathf.Clamp(inst.GetFloat("animationSpeed", 1f), 0f, 3f);
                        float touchOpacity = Mathf.Clamp01(inst.GetFloat("touchOpacity", 1f));
                        float touchSize = Mathf.Clamp(inst.GetFloat("touchSize", 1f), 0f, 3f);
                        string emitterTag = (inst.GetString("emitterTag", "") ?? "").Trim();

                        if (emitterTag.Length > 0)
                        {
                            EmitBoundParticles(
                                emitterTag, cam, screenAspect, layerKey,
                                coastWidth, outlineWidth, animSpeed,
                                active, ready, inverted, isCircle,
                                visual.RendererColor, visual.Opacity, touchOpacity, touchSize);
                            continue;
                        }

                        if (string.Equals(shape, "Mask", StringComparison.OrdinalIgnoreCase))
                        {
                            string maskTag = (inst.GetString("maskTag", "") ?? "").Trim();
                            float maskThreshold = Mathf.Clamp(inst.GetFloat("maskThreshold", 0.5f), 0.05f, 0.95f);
                            if (maskTag.Length > 0)
                            {
                                EmitAlphaMaskTargets(
                                    maskTag, maskThreshold, cam, screenAspect, layerKey,
                                    coastWidth, outlineWidth, animSpeed,
                                    active, ready, inverted,
                                    visual.RendererColor, visual.Opacity, touchOpacity, touchSize);
                            }
                            continue;
                        }

                        // Prefer NativeRenderer.transform (childTransform) so native pivotOffset is honored identically to vanilla decorations.
                        Transform baseTr = nativeRenderer != null ? nativeRenderer.transform : visual.Transform;
                        float halfWorldX = 0.5f * tileSize * Mathf.Abs(baseTr.lossyScale.x);
                        float halfWorldY = 0.5f * tileSize * Mathf.Abs(baseTr.lossyScale.y);
                        if (halfWorldX <= 1e-5f || halfWorldY <= 1e-5f) continue;

                        Vector3 worldRight = baseTr.right * halfWorldX;
                        Vector3 worldUp = baseTr.up * halfWorldY;
                        Vector3 cWorld = baseTr.position + worldRight * anchorSign.x + worldUp * anchorSign.y;

                        AddProjectedArea(
                            cam, screenAspect, layerKey, cWorld, worldRight, worldUp,
                            coastWidth, outlineWidth, animSpeed,
                            active, ready, inverted, isCircle, fromParticle: false,
                            visual.RendererColor, visual.Opacity, touchOpacity, touchSize);
                    }
                }

                // Zero-config fallback: any AddParticle using decorationImage "pev/pev.noise-field"
                // not explicitly bound via emitterTag automatically emits default circular NoiseField particles.
                for (int e = 0; e < _emitters.Count; e++)
                {
                    var em = _emitters[e];
                    var renderer = em.ParticleRenderer;
                    if (renderer == null || !string.Equals(em.DecorationImage, NoiseFieldVirtualImage, StringComparison.OrdinalIgnoreCase) ||
                        _boundRenderers.Contains(renderer)) continue;
                    var layerKey = new LayerKey(renderer.sortingLayerID, renderer.sortingOrder, em.ParticleSystem.gameObject.layer);
                    _frameSuppressed[renderer] = em;
                    EmitFromParticleSystem(
                        em, cam, screenAspect, layerKey,
                        coastWidth: 0.5f, outlineWidth: 0.045f, animSpeed: 1f,
                        active: true, ready: false, inverted: false, isCircle: true,
                        baseTint: DefaultFieldColor, baseOpacity: 1f, touchOpacity: 1f, touchSize: 1f);
                }

                SyncSuppressedRenderers();

                var planets = _editorPreview ? Array.Empty<PlanetSnapshot>() : _mod._core.Game.Planets.GetPlanets();
                bool captureScene = _mod._pkg.Settings.GetBool("captureScene", true);

                List<DepthLayerState> frameLayers = null;
                List<LayerKey> staleKeys = null;
                foreach (var kv in _layers)
                {
                    var layer = kv.Value;
                    if (layer.Areas.Count == 0)
                    {
                        layer.Hide();
                        if (++layer.IdleFrames > 120)
                            (staleKeys ?? (staleKeys = new List<LayerKey>())).Add(kv.Key);
                        continue;
                    }
                    layer.IdleFrames = 0;
                    (frameLayers ?? (frameLayers = new List<DepthLayerState>())).Add(layer);
                }
                // Render from a snapshot: a budget reclaim triggered by one layer may evict another
                // idle layer from this dictionary, which would invalidate a live enumerator.
                if (frameLayers != null)
                {
                    for (int i = 0; i < frameLayers.Count; i++)
                    {
                        var layer = frameLayers[i];
                        if (!_layers.TryGetValue(layer.Key, out var current) || !ReferenceEquals(current, layer)) continue;
                        RenderLayer(layer, cam, clampedAspect, screenAspect, worldHeight, planets, captureScene);
                    }
                }
                if (staleKeys != null)
                {
                    for (int i = 0; i < staleKeys.Count; i++)
                    {
                        // A budget reclaim earlier in this frame may already have evicted the layer.
                        if (!_layers.TryGetValue(staleKeys[i], out var stale)) continue;
                        _layers.Remove(staleKeys[i]);
                        stale.Dispose();
                    }
                }
            }

            private void EmitBoundParticles(
                string emitterTag,
                Camera cam,
                float screenAspect,
                LayerKey layerKey,
                float coastWidth,
                float outlineWidth,
                float animSpeed,
                bool active,
                bool ready,
                bool inverted,
                bool isCircle,
                Color baseTint,
                float baseOpacity,
                float touchOpacity,
                float touchSize)
            {
                string[] wanted = emitterTag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (wanted.Length == 0) return;

                for (int e = 0; e < _emitters.Count; e++)
                {
                    var em = _emitters[e];
                    string[] tags = em.Tags;
                    if (tags == null || tags.Length == 0) continue;
                    bool matched = false;
                    for (int w = 0; w < wanted.Length; w++)
                    {
                        string token = wanted[w];
                        if (token != "NO TAG" && Array.IndexOf(tags, token) >= 0)
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched) continue;

                    var renderer = em.ParticleRenderer;
                    if (renderer == null) continue;
                    _boundRenderers.Add(renderer);
                    _frameSuppressed[renderer] = em;
                    EmitFromParticleSystem(
                        em, cam, screenAspect, layerKey,
                        coastWidth, outlineWidth, animSpeed,
                        active, ready, inverted, isCircle,
                        baseTint, baseOpacity, touchOpacity, touchSize);
                }
            }

            private void EmitFromParticleSystem(
                ParticleDecorationView emitter,
                Camera cam,
                float screenAspect,
                LayerKey layerKey,
                float coastWidth,
                float outlineWidth,
                float animSpeed,
                bool active,
                bool ready,
                bool inverted,
                bool isCircle,
                Color baseTint,
                float baseOpacity,
                float touchOpacity,
                float touchSize)
            {
                if (emitter == null) return;
                ParticleSystem ps = emitter.ParticleSystem;
                if (ps == null) return;

                ParticleSnapshot snapshot = _host.Particles.ReadSnapshot(emitter, MaxParticlesPerEmitter);
                if (snapshot.TotalParticleCount <= 0 || snapshot.Particles.Length == 0) return;

                Transform psTr = ps.transform;
                Transform customSpace = ps.main.customSimulationSpace;

                Vector3 sizeScale = Vector3.one;
                if (snapshot.ScalingMode == ParticleSystemScalingMode.Hierarchy)
                    sizeScale = psTr.lossyScale;
                else if (snapshot.ScalingMode == ParticleSystemScalingMode.Local)
                    sizeScale = psTr.localScale;

                for (int pIdx = 0; pIdx < snapshot.Particles.Length; pIdx++)
                {
                    ParticleSample p = snapshot.Particles[pIdx];
                    Color32 pc = p.Color;
                    float opacity = baseOpacity * (pc.a / 255f);
                    if (opacity <= 0.002f) continue;

                    Vector3 s3 = p.Size3D;
                    float halfWorldX = 0.5f * Mathf.Abs(s3.x * sizeScale.x);
                    float halfWorldY = 0.5f * Mathf.Abs(s3.y * sizeScale.y);
                    if (halfWorldX <= 1e-4f || halfWorldY <= 1e-4f) continue;

                    Vector3 cWorld;
                    Quaternion baseRot;
                    if (snapshot.SimulationSpace == ParticleSystemSimulationSpace.World)
                    {
                        cWorld = p.Position;
                        baseRot = Quaternion.Euler(0f, 0f, -p.Rotation3D.z);
                    }
                    else if (snapshot.SimulationSpace == ParticleSystemSimulationSpace.Custom && customSpace != null)
                    {
                        cWorld = customSpace.TransformPoint(p.Position);
                        baseRot = customSpace.rotation * Quaternion.Euler(0f, 0f, -p.Rotation3D.z);
                    }
                    else
                    {
                        cWorld = psTr.TransformPoint(p.Position);
                        baseRot = psTr.rotation * Quaternion.Euler(0f, 0f, -p.Rotation3D.z);
                    }

                    Vector3 worldRight = baseRot * Vector3.right * halfWorldX;
                    Vector3 worldUp = baseRot * Vector3.up * halfWorldY;
                    Color tint = new Color(
                        baseTint.r * (pc.r / 255f),
                        baseTint.g * (pc.g / 255f),
                        baseTint.b * (pc.b / 255f),
                        1f);

                    if (!AddProjectedArea(
                        cam, screenAspect, layerKey, cWorld, worldRight, worldUp,
                        coastWidth, outlineWidth, animSpeed,
                        active, ready, inverted, isCircle, fromParticle: true,
                        tint, opacity, touchOpacity, touchSize))
                    {
                        break;
                    }
                }
            }

            private bool AddProjectedArea(
                Camera cam,
                float screenAspect,
                LayerKey layerKey,
                Vector3 cWorld,
                Vector3 worldRight,
                Vector3 worldUp,
                float coastWidth,
                float outlineWidth,
                float animSpeed,
                bool active,
                bool ready,
                bool inverted,
                bool isCircle,
                bool fromParticle,
                Color tint,
                float opacity,
                float touchOpacity,
                float touchSize)
            {
                if (_layers.TryGetValue(layerKey, out var existing) &&
                    (existing.Areas.Count >= MaxTotalAreasPerLayer || existing.GpuAreas.Count >= MaxTotalGpuAreasPerLayer))
                    return false;

                // Cull against the shifted box (not the unshifted pivot) so edge-anchored fields stay visible.
                if (!IsShiftedBoxVisible(cam, cWorld, worldRight, worldUp)) return true;

                // Project center and oriented half-axes through camera viewport space (matches v1 ViewportRectangleProjection)
                // so camera rotation and arbitrary aspect ratios produce zero distortion.
                Vector3 cVp = cam.WorldToViewportPoint(cWorld);
                Vector3 rxVp = cam.WorldToViewportPoint(cWorld + worldRight);
                Vector3 uyVp = cam.WorldToViewportPoint(cWorld + worldUp);
                if (!Finite(cVp.z) || !Finite(rxVp.z) || !Finite(uyVp.z)) return true;

                float cx = cVp.x * 2f - 1f;
                float cy = (cVp.y * 2f - 1f) / screenAspect;
                Vector2 xAxis = new Vector2((rxVp.x - cVp.x) * 2f, (rxVp.y - cVp.y) * 2f / screenAspect);
                Vector2 yAxis = new Vector2((uyVp.x - cVp.x) * 2f, (uyVp.y - cVp.y) * 2f / screenAspect);
                float hx = xAxis.magnitude;
                float hy = yAxis.magnitude;
                if (!Finite(cx) || !Finite(cy) || !Finite(hx) || !Finite(hy) || hx <= 1e-5f || hy <= 1e-5f) return true;
                float angleRadians = Mathf.Atan2(xAxis.y, xAxis.x);

                if (!_layers.TryGetValue(layerKey, out var layer))
                {
                    if (!TryCreateLayer(layerKey, out layer)) return false;
                    _layers[layerKey] = layer;
                }

                if (layer.Areas.Count == 0)
                {
                    layer.CoastWidth = coastWidth;
                    layer.OutlineWidth = outlineWidth;
                    layer.AnimSpeed = animSpeed;
                }

                uint flags = (active ? 1u : 0u) | (inverted ? 2u : 0u) | (ready ? 4u : 0u) | (isCircle ? 8u : 0u);
                if (active || ready) layer.HasActiveOrReady = true;
                else layer.HasDisabled = true;
                if (isCircle) layer.HasCircle = true;

                if (Mathf.Abs(tint.r - DefaultFieldColor.r) > 0.03f ||
                    Mathf.Abs(tint.g - DefaultFieldColor.g) > 0.03f ||
                    Mathf.Abs(tint.b - DefaultFieldColor.b) > 0.03f)
                {
                    layer.Colored = true;
                }

                var gpu = new AreaGpu
                {
                    cx = cx,
                    cy = cy,
                    hx = hx,
                    hy = hy,
                    angleRadians = angleRadians,
                    yScale = 1f,
                    opacity = opacity,
                    flags = flags
                };

                if (isCircle && !BundleSupportsCircleBit)
                    AppendEllipseStripAreas(layer, gpu, screenAspect, fromParticle, inverted, opacity);
                else
                    layer.GpuAreas.Add(gpu);

                layer.Areas.Add(new AreaMeta
                {
                    Gpu = gpu,
                    Color = tint,
                    TouchOpacity = touchOpacity,
                    TouchSize = touchSize,
                    IsActive = active,
                    IsInverted = inverted,
                    IsReady = ready,
                    IsCircle = isCircle
                });
                return true;
            }

            private static void AppendEllipseStripAreas(
                DepthLayerState layer,
                AreaGpu source,
                float screenAspect,
                bool fromParticle,
                bool inverted,
                float opacity)
            {
                float diamPx = source.hy * screenAspect * 270f;
                int halfBands;
                if (fromParticle)
                {
                    if (diamPx < 10f) halfBands = 2;       // 4 strips
                    else if (diamPx < 24f) halfBands = 3;  // 6 strips
                    else if (diamPx < 56f) halfBands = 4;  // 8 strips
                    else halfBands = 6;                    // 12 strips
                }
                else
                {
                    halfBands = Mathf.Clamp(Mathf.CeilToInt(diamPx / 6f), 6, 12); // 12..24 strips
                }

                int remainingPairs = (MaxTotalGpuAreasPerLayer - layer.GpuAreas.Count) / 2;
                if (remainingPairs <= 0) return;
                if (halfBands > remainingPairs) halfBands = remainingPairs;

                float cosA = Mathf.Cos(source.angleRadians);
                float sinA = Mathf.Sin(source.angleRadians);
                float bleed = (!inverted && opacity >= 0.999f) ? 1e-4f : -1e-5f;
                uint stripFlags = source.flags & ~8u;

                for (int k = 0; k < halfBands; k++)
                {
                    float t0 = (Mathf.PI * 0.5f) * k / halfBands;
                    float t1 = (Mathf.PI * 0.5f) * (k + 1) / halfBands;
                    float y0 = Mathf.Sin(t0);
                    float y1 = Mathf.Sin(t1);
                    float yMid = 0.5f * (y0 + y1);
                    float yHalfNorm = Mathf.Max(1e-5f, 0.5f * (y1 - y0) + bleed);
                    float xHalfNorm = Mathf.Sqrt(Mathf.Max(0.0001f, 1f - yMid * yMid));

                    float ox = -sinA * (yMid * source.hy);
                    float oy = cosA * (yMid * source.hy);
                    float stripHx = xHalfNorm * source.hx;
                    float stripHy = yHalfNorm * source.hy;

                    layer.GpuAreas.Add(new AreaGpu
                    {
                        cx = source.cx + ox,
                        cy = source.cy + oy,
                        hx = stripHx,
                        hy = stripHy,
                        angleRadians = source.angleRadians,
                        yScale = 1f,
                        opacity = source.opacity,
                        flags = stripFlags
                    });
                    layer.GpuAreas.Add(new AreaGpu
                    {
                        cx = source.cx - ox,
                        cy = source.cy - oy,
                        hx = stripHx,
                        hy = stripHy,
                        angleRadians = source.angleRadians,
                        yScale = 1f,
                        opacity = source.opacity,
                        flags = stripFlags
                    });
                }
            }

            private void EmitAlphaMaskTargets(
                string maskTag,
                float threshold,
                Camera cam,
                float screenAspect,
                LayerKey layerKey,
                float coastWidth,
                float outlineWidth,
                float animSpeed,
                bool active,
                bool ready,
                bool inverted,
                Color tint,
                float opacity,
                float touchOpacity,
                float touchSize)
            {
                IReadOnlyList<DecorationView> targets = _host.Decorations.FindByTag(maskTag);
                for (int t = 0; t < targets.Count; t++)
                {
                    DecorationView target = targets[t];
                    if (target == null || !target.IsAlive) continue;
                    if (!TryGetAlphaShape(target, out AlphaShapeCache shape) ||
                        shape == null || !shape.HasAlpha || shape.Width <= 0 || shape.Height <= 0)
                        continue;

                    Vector3 center;
                    Vector3 right;
                    Vector3 up;
                    bool flipX = false;
                    bool flipY = false;
                    if (target is VisualDecorationView visual)
                    {
                        SpriteRenderer renderer = visual.SpriteRenderer;
                        Sprite sprite = visual.Sprite;
                        if (renderer == null || sprite == null) continue;
                        Transform tr = renderer.transform;
                        center = tr.TransformPoint(sprite.bounds.center);
                        float sx = Mathf.Abs(tr.lossyScale.x);
                        float sy = Mathf.Abs(tr.lossyScale.y);
                        right = tr.right * (sprite.bounds.extents.x * sx);
                        up = tr.up * (sprite.bounds.extents.y * sy);
                        flipX = renderer.flipX;
                        flipY = renderer.flipY;
                    }
                    else if (target is TextDecorationView textView)
                    {
                        Text text = textView.Text;
                        if (text == null) continue;
                        var corners = new Vector3[4];
                        text.rectTransform.GetWorldCorners(corners);
                        center = (corners[0] + corners[2]) * 0.5f;
                        right = (corners[3] - corners[0]) * 0.5f;
                        up = (corners[1] - corners[0]) * 0.5f;
                    }
                    else
                    {
                        continue;
                    }

                    if (right.sqrMagnitude <= 1e-10f || up.sqrMagnitude <= 1e-10f) continue;
                    if (!IsShiftedBoxVisible(cam, center, right, up)) continue;

                    Vector3 cVp = cam.WorldToViewportPoint(center);
                    Vector3 rxVp = cam.WorldToViewportPoint(center + right);
                    Vector3 uyVp = cam.WorldToViewportPoint(center + up);
                    if (!Finite(cVp.z) || !Finite(rxVp.z) || !Finite(uyVp.z)) continue;
                    float cx = cVp.x * 2f - 1f;
                    float cy = (cVp.y * 2f - 1f) / screenAspect;
                    Vector2 xAxis = new Vector2((rxVp.x - cVp.x) * 2f, (rxVp.y - cVp.y) * 2f / screenAspect);
                    Vector2 yAxis = new Vector2((uyVp.x - cVp.x) * 2f, (uyVp.y - cVp.y) * 2f / screenAspect);
                    float hx = xAxis.magnitude;
                    float hy = yAxis.magnitude;
                    if (!Finite(cx) || !Finite(cy) || !Finite(hx) || !Finite(hy) || hx <= 1e-5f || hy <= 1e-5f) continue;
                    float angleRadians = Mathf.Atan2(xAxis.y, xAxis.x);

                    AddAlphaShapeAreas(
                        layerKey, shape, flipX, flipY, threshold,
                        cx, cy, hx, hy, angleRadians,
                        coastWidth, outlineWidth, animSpeed,
                        active, ready, inverted, tint, opacity, touchOpacity, touchSize);
                }
            }

            private void AddAlphaShapeAreas(
                LayerKey layerKey,
                AlphaShapeCache shape,
                bool flipX,
                bool flipY,
                float threshold,
                float cx,
                float cy,
                float hx,
                float hy,
                float angleRadians,
                float coastWidth,
                float outlineWidth,
                float animSpeed,
                bool active,
                bool ready,
                bool inverted,
                Color tint,
                float opacity,
                float touchOpacity,
                float touchSize)
            {
                if (!_layers.TryGetValue(layerKey, out DepthLayerState layer))
                {
                    if (!TryCreateLayer(layerKey, out layer)) return;
                    _layers[layerKey] = layer;
                }

                int remaining = Mathf.Min(
                    MaxTotalGpuAreasPerLayer - layer.GpuAreas.Count,
                    MaxTotalAreasPerLayer - layer.Areas.Count);
                if (remaining <= 0) return;

                float cos = Mathf.Cos(angleRadians);
                float sin = Mathf.Sin(angleRadians);
                uint flags = (active ? 1u : 0u) | (inverted ? 2u : 0u) | (ready ? 4u : 0u);
                int width = shape.Width;
                int height = shape.Height;
                float[] alpha = shape.Alpha;
                int added = 0;

                for (int y = 0; y < height && added < remaining; y++)
                {
                    int row = y * width;
                    int x = 0;
                    while (x < width && added < remaining)
                    {
                        while (x < width && alpha[row + x] < threshold) x++;
                        if (x >= width) break;
                        int runStart = x;
                        while (x < width && alpha[row + x] >= threshold) x++;
                        int runEnd = x;

                        int destX0 = flipX ? width - runEnd : runStart;
                        int destX1 = flipX ? width - runStart : runEnd;
                        int destY = flipY ? height - 1 - y : y;

                        Vector4 uv = shape.UvRect;
                        float u0 = uv.x + uv.z * destX0 / width;
                        float u1 = uv.x + uv.z * destX1 / width;
                        float v0 = uv.y + uv.w * destY / height;
                        float v1 = uv.y + uv.w * (destY + 1) / height;
                        float lx = ((u0 + u1) - 1f) * hx;
                        float ly = ((v0 + v1) - 1f) * hy;
                        // Inverted areas use a tiny negative bleed: two overlapping AddR8 hits would
                        // push the accumulated inverse byte above r150's 23..30 band and break the
                        // whole mask into horizontal holes. Normal areas may overlap to close seams.
                        float bleedPixels = inverted ? -0.04f : 0.35f;
                        float subHx = hx * Mathf.Abs(uv.z) * (destX1 - destX0) / width
                                      + hx * Mathf.Abs(uv.z) / width * bleedPixels;
                        float subHy = hy * Mathf.Abs(uv.w) / height
                                      + hy * Mathf.Abs(uv.w) / height * bleedPixels;
                        var gpu = new AreaGpu
                        {
                            cx = cx + cos * lx - sin * ly,
                            cy = cy + sin * lx + cos * ly,
                            hx = subHx,
                            hy = subHy,
                            angleRadians = angleRadians,
                            yScale = 1f,
                            opacity = opacity,
                            flags = flags
                        };

                        if (added == 0)
                        {
                            if (layer.Areas.Count == 0)
                            {
                                layer.CoastWidth = coastWidth;
                                layer.OutlineWidth = outlineWidth;
                                layer.AnimSpeed = animSpeed;
                            }
                            if (active || ready) layer.HasActiveOrReady = true;
                            else layer.HasDisabled = true;
                            if (Mathf.Abs(tint.r - DefaultFieldColor.r) > 0.03f ||
                                Mathf.Abs(tint.g - DefaultFieldColor.g) > 0.03f ||
                                Mathf.Abs(tint.b - DefaultFieldColor.b) > 0.03f)
                                layer.Colored = true;
                        }

                        layer.GpuAreas.Add(gpu);
                        layer.Areas.Add(new AreaMeta
                        {
                            Gpu = gpu,
                            Color = tint,
                            TouchOpacity = touchOpacity,
                            TouchSize = touchSize,
                            IsActive = active,
                            IsInverted = inverted,
                            IsReady = ready,
                            IsCircle = false
                        });
                        added++;
                    }
                }
            }

            private bool TryGetAlphaShape(DecorationView target, out AlphaShapeCache cache)
            {
                cache = null;
                if (target == null || !target.IsAlive || target.GameObject == null) return false;
                int id = target.GameObject.GetInstanceID();
                if (_alphaShapeCache.TryGetValue(id, out AlphaShapeCache existing) && AlphaCacheMatches(existing, target))
                {
                    cache = existing;
                    return cache.HasAlpha;
                }

                var built = new AlphaShapeCache { Kind = target.Kind };
                if (target is VisualDecorationView visual)
                {
                    built.Sprite = visual.Sprite;
                    if (built.Sprite == null) return false;
                    if (!CaptureSpriteAlpha(built.Sprite, out built.Width, out built.Height, out built.Alpha, out built.UvRect))
                        return false;
                }
                else if (target is TextDecorationView textView)
                {
                    Text source = textView.Text;
                    if (source == null) return false;
                    built.TextValue = source.text;
                    built.Font = source.font;
                    built.FontSize = source.fontSize;
                    built.FontStyle = source.fontStyle;
                    built.Alignment = source.alignment;
                    built.LineSpacing = source.lineSpacing;
                    built.SupportRichText = source.supportRichText;
                    built.HorizontalOverflow = source.horizontalOverflow;
                    built.VerticalOverflow = source.verticalOverflow;
                    built.ResizeTextForBestFit = source.resizeTextForBestFit;
                    built.ResizeTextMinSize = source.resizeTextMinSize;
                    built.ResizeTextMaxSize = source.resizeTextMaxSize;
                    built.RectSize = source.rectTransform.rect.size;
                    if (!CaptureTextAlpha(source, out built.Width, out built.Height, out built.Alpha, out built.UvRect))
                        return false;
                }
                else
                {
                    return false;
                }

                built.HasAlpha = HasAnyAlpha(built.Alpha);
                _alphaShapeCache[id] = built;
                cache = built;
                return built.HasAlpha;
            }

            private static bool AlphaCacheMatches(AlphaShapeCache cache, DecorationView target)
            {
                if (cache == null || cache.Kind != target.Kind) return false;
                if (target is VisualDecorationView visual) return cache.Sprite != null && cache.Sprite == visual.Sprite;
                if (target is TextDecorationView textView)
                {
                    Text text = textView.Text;
                    if (text == null) return false;
                    return cache.TextValue == text.text &&
                           cache.Font == text.font &&
                           cache.FontSize == text.fontSize &&
                           cache.FontStyle == text.fontStyle &&
                           cache.Alignment == text.alignment &&
                           cache.LineSpacing == text.lineSpacing &&
                           cache.SupportRichText == text.supportRichText &&
                           cache.HorizontalOverflow == text.horizontalOverflow &&
                           cache.VerticalOverflow == text.verticalOverflow &&
                           cache.ResizeTextForBestFit == text.resizeTextForBestFit &&
                           cache.ResizeTextMinSize == text.resizeTextMinSize &&
                           cache.ResizeTextMaxSize == text.resizeTextMaxSize &&
                           cache.RectSize == text.rectTransform.rect.size;
                }
                return false;
            }

            private static bool HasAnyAlpha(float[] alpha)
            {
                if (alpha == null) return false;
                for (int i = 0; i < alpha.Length; i++)
                    if (alpha[i] > 0.01f) return true;
                return false;
            }

            private static bool CaptureSpriteAlpha(
                Sprite sprite, out int width, out int height, out float[] alpha, out Vector4 uvRect)
            {
                width = 0;
                height = 0;
                alpha = null;
                uvRect = Vector4.zero;
                if (sprite == null || sprite.texture == null) return false;
                Rect textureRect = sprite.textureRect;
                if (textureRect.width <= 0f || textureRect.height <= 0f) return false;
                float captureScale = Mathf.Min(1f,
                    (float)MaxMaskCaptureDimension / Mathf.Max(textureRect.width, textureRect.height));
                int rawW = Mathf.Clamp(Mathf.RoundToInt(textureRect.width * captureScale), 1, MaxMaskCaptureDimension);
                int rawH = Mathf.Clamp(Mathf.RoundToInt(textureRect.height * captureScale), 1, MaxMaskCaptureDimension);

                RenderTexture rt = RenderTexture.GetTemporary(rawW, rawH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                RenderTexture previous = RenderTexture.active;
                Texture2D readback = null;
                try
                {
                    Texture2D source = sprite.texture;
                    float sw = Mathf.Max(1, source.width);
                    float sh = Mathf.Max(1, source.height);
                    Graphics.Blit(source, rt,
                        new Vector2(textureRect.width / sw, textureRect.height / sh),
                        new Vector2(textureRect.x / sw, textureRect.y / sh));
                    RenderTexture.active = rt;
                    readback = new Texture2D(rawW, rawH, TextureFormat.RGBA32, false, true);
                    readback.ReadPixels(new Rect(0f, 0f, rawW, rawH), 0, 0, false);
                    readback.Apply(false, false);
                    float[] raw = AlphaFromPixels(readback.GetPixels32());
                    return CropAndResampleAlpha(raw, rawW, rawH, out width, out height, out alpha, out uvRect);
                }
                catch
                {
                    alpha = null;
                    width = 0;
                    height = 0;
                    uvRect = Vector4.zero;
                    return false;
                }
                finally
                {
                    RenderTexture.active = previous;
                    if (readback != null) UnityEngine.Object.Destroy(readback);
                    RenderTexture.ReleaseTemporary(rt);
                }
            }

            private static bool CaptureTextAlpha(
                Text source, out int width, out int height, out float[] alpha, out Vector4 uvRect)
            {
                width = 0;
                height = 0;
                alpha = null;
                uvRect = Vector4.zero;
                if (source == null || source.font == null) return false;
                Rect sourceRect = source.rectTransform.rect;
                float sourceW = Mathf.Max(1f, sourceRect.width);
                float sourceH = Mathf.Max(1f, sourceRect.height);
                // Capture the real 960x540 (or larger) text surface, crop to its ink bounds, then
                // resample that crop. Downscaling the full canvas first turned glyphs into 1-2px blocks.
                float captureScale = Mathf.Min(1f,
                    (float)MaxMaskCaptureDimension / Mathf.Max(sourceW, sourceH));
                int rawW = Mathf.Clamp(Mathf.RoundToInt(sourceW * captureScale), 1, MaxMaskCaptureDimension);
                int rawH = Mathf.Clamp(Mathf.RoundToInt(sourceH * captureScale), 1, MaxMaskCaptureDimension);

                RenderTexture rt = RenderTexture.GetTemporary(rawW, rawH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                RenderTexture previous = RenderTexture.active;
                GameObject root = null;
                Texture2D readback = null;
                Camera cam = null;
                try
                {
                    var canvasObject = new GameObject("PEV.NoiseField.MaskCanvas",
                        typeof(RectTransform), typeof(Canvas), typeof(CanvasRenderer));
                    root = canvasObject;
                    root.layer = 31;
                    root.hideFlags = HideFlags.HideAndDontSave;
                    var canvas = root.GetComponent<Canvas>();
                    canvas.renderMode = RenderMode.WorldSpace;
                    canvas.pixelPerfect = false;
                    var canvasRect = (RectTransform)root.transform;
                    canvasRect.sizeDelta = new Vector2(sourceW, sourceH);
                    canvasRect.localScale = Vector3.one;
                    canvasRect.position = Vector3.zero;

                    var camObject = new GameObject("PEV.NoiseField.MaskCamera", typeof(Camera));
                    camObject.layer = 31;
                    camObject.hideFlags = HideFlags.HideAndDontSave;
                    camObject.transform.SetParent(root.transform, false);
                    camObject.transform.localPosition = new Vector3(0f, 0f, -10f);
                    cam = camObject.GetComponent<Camera>();
                    cam.enabled = false;
                    cam.orthographic = true;
                    cam.orthographicSize = sourceH * 0.5f;
                    cam.aspect = sourceW / sourceH;
                    cam.nearClipPlane = 0.1f;
                    cam.farClipPlane = 20f;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                    cam.cullingMask = 1 << 31;
                    cam.allowHDR = false;
                    cam.allowMSAA = false;
                    cam.useOcclusionCulling = false;
                    canvas.worldCamera = cam;

                    var textObject = new GameObject("PEV.NoiseField.MaskText",
                        typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
                    textObject.layer = 31;
                    textObject.hideFlags = HideFlags.HideAndDontSave;
                    textObject.transform.SetParent(root.transform, false);
                    Text copy = textObject.GetComponent<Text>();
                    copy.font = source.font;
                    copy.text = source.text ?? string.Empty;
                    copy.fontSize = source.fontSize;
                    copy.fontStyle = source.fontStyle;
                    copy.alignment = source.alignment;
                    copy.lineSpacing = source.lineSpacing;
                    copy.supportRichText = source.supportRichText;
                    copy.horizontalOverflow = source.horizontalOverflow;
                    copy.verticalOverflow = source.verticalOverflow;
                    copy.resizeTextForBestFit = source.resizeTextForBestFit;
                    copy.resizeTextMinSize = source.resizeTextMinSize;
                    copy.resizeTextMaxSize = source.resizeTextMaxSize;
                    copy.color = Color.white;
                    copy.raycastTarget = false;
                    copy.maskable = false;
                    var copyRect = (RectTransform)textObject.transform;
                    copyRect.anchorMin = Vector2.zero;
                    copyRect.anchorMax = Vector2.one;
                    copyRect.offsetMin = Vector2.zero;
                    copyRect.offsetMax = Vector2.zero;
                    copyRect.pivot = new Vector2(0.5f, 0.5f);

                    Canvas.ForceUpdateCanvases();
                    cam.targetTexture = rt;
                    cam.Render();
                    RenderTexture.active = rt;
                    readback = new Texture2D(rawW, rawH, TextureFormat.RGBA32, false, true);
                    readback.ReadPixels(new Rect(0f, 0f, rawW, rawH), 0, 0, false);
                    readback.Apply(false, false);
                    float[] raw = AlphaFromPixels(readback.GetPixels32());
                    return CropAndResampleAlpha(raw, rawW, rawH, out width, out height, out alpha, out uvRect);
                }
                catch
                {
                    alpha = null;
                    width = 0;
                    height = 0;
                    uvRect = Vector4.zero;
                    return false;
                }
                finally
                {
                    if (cam != null) cam.targetTexture = null;
                    RenderTexture.active = previous;
                    if (readback != null) UnityEngine.Object.Destroy(readback);
                    RenderTexture.ReleaseTemporary(rt);
                    if (root != null) UnityEngine.Object.Destroy(root);
                }
            }

            private static float[] AlphaFromPixels(Color32[] pixels)
            {
                float[] alpha = new float[pixels.Length];
                for (int i = 0; i < pixels.Length; i++) alpha[i] = pixels[i].a / 255f;
                return alpha;
            }

            private static bool CropAndResampleAlpha(
                float[] raw, int rawW, int rawH,
                out int width, out int height, out float[] alpha, out Vector4 uvRect)
            {
                width = 0;
                height = 0;
                alpha = null;
                uvRect = Vector4.zero;
                if (raw == null || rawW <= 0 || rawH <= 0 || raw.Length != rawW * rawH) return false;
                int minX = rawW, minY = rawH, maxX = -1, maxY = -1;
                for (int y = 0; y < rawH; y++)
                {
                    int row = y * rawW;
                    for (int x = 0; x < rawW; x++)
                    {
                        if (raw[row + x] <= 0.01f) continue;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
                if (maxX < minX || maxY < minY) return false;
                int cropW = maxX - minX + 1;
                int cropH = maxY - minY + 1;
                float fit = Mathf.Min(1f,
                    (float)MaxMaskAlphaDimension / Mathf.Max(cropW, cropH));
                width = Mathf.Max(1, Mathf.RoundToInt(cropW * fit));
                height = Mathf.Max(1, Mathf.RoundToInt(cropH * fit));
                alpha = new float[width * height];
                for (int y = 0; y < height; y++)
                {
                    float sy = minY + (y + 0.5f) * cropH / height - 0.5f;
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        float sx = minX + (x + 0.5f) * cropW / width - 0.5f;
                        alpha[row + x] = SampleAlphaBilinear(raw, rawW, rawH, sx, sy);
                    }
                }
                uvRect = new Vector4(
                    minX / (float)rawW,
                    minY / (float)rawH,
                    cropW / (float)rawW,
                    cropH / (float)rawH);
                return true;
            }

            private static float SampleAlphaBilinear(float[] raw, int width, int height, float x, float y)
            {
                if (x < 0f) x = 0f; else if (x > width - 1) x = width - 1;
                if (y < 0f) y = 0f; else if (y > height - 1) y = height - 1;
                int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
                int x1 = Mathf.Min(width - 1, x0 + 1), y1 = Mathf.Min(height - 1, y0 + 1);
                float tx = x - x0, ty = y - y0;
                int row0 = y0 * width, row1 = y1 * width;
                float a = raw[row0 + x0] * (1f - tx) + raw[row0 + x1] * tx;
                float b = raw[row1 + x0] * (1f - tx) + raw[row1 + x1] * tx;
                return a * (1f - ty) + b * ty;
            }

            private void CollectParticleEmitters()
            {
                _emitters.Clear();
                var particles = _host.Particles.All;
                for (int i = 0; i < particles.Count; i++)
                {
                    ParticleDecorationView emitter = particles[i];
                    if (emitter == null || !emitter.IsAlive || emitter.IsPreview) continue;
                    ParticleSystem system = emitter.ParticleSystem;
                    if (system == null || !system.gameObject.activeInHierarchy || emitter.ParticleRenderer == null) continue;
                    _emitters.Add(emitter);
                }
            }

            private static void SyncDecorationCarrier(
                VisualDecorationView visual, Sprite carrierSprite, float tileSize, Vector2 anchorSign)
            {
                if (visual == null || carrierSprite == null) return;
                SpriteRenderer renderer = visual.SpriteRenderer;
                if (renderer == null) return;
                bool spriteChanged = !ReferenceEquals(renderer.sprite, carrierSprite);
                if (spriteChanged)
                {
                    visual.SetSprite(carrierSprite);
                    visual.TrySetSpriteUnscaledSize(new Vector2(tileSize, tileSize));
                }
                visual.SetEditorCollider(
                    new Vector2(tileSize, tileSize),
                    new Vector2(anchorSign.x * 0.5f * tileSize, anchorSign.y * 0.5f * tileSize));
            }

            private void SyncSuppressedRenderers()
            {
                _leaseScratch.Clear();
                foreach (var entry in _particleLeases)
                {
                    if (entry.Key == null || !_frameSuppressed.ContainsKey(entry.Key))
                        _leaseScratch.Add(entry.Key);
                }
                for (int i = 0; i < _leaseScratch.Count; i++)
                {
                    var renderer = _leaseScratch[i];
                    if (_particleLeases.TryGetValue(renderer, out var lease))
                    {
                        _particleLeases.Remove(renderer);
                        if (lease != null) lease.Dispose();
                    }
                }
                foreach (var entry in _frameSuppressed)
                {
                    if (entry.Key == null || _particleLeases.ContainsKey(entry.Key)) continue;
                    _particleLeases[entry.Key] = _host.Particles.SuppressRenderer(entry.Value);
                }
            }

            private void RestoreAllSuppressedRenderers()
            {
                foreach (var entry in _particleLeases)
                {
                    if (entry.Value != null) entry.Value.Dispose();
                }
                _particleLeases.Clear();
                _frameSuppressed.Clear();
                _boundRenderers.Clear();
            }

            private static void FitComputeResolution(int pixelWidth, int pixelHeight, out int baseH, out int w, out int h)
            {
                int fw = Mathf.Clamp(pixelWidth, 64, 16384);
                int fh = Mathf.Clamp(pixelHeight, 64, 16384);
                while (true)
                {
                    int bw = Mathf.Max(1, fw / 8);
                    int bh = Mathf.Max(1, fh / 8);
                    w = bw * 2;
                    h = bh * 2;
                    baseH = bh;
                    if (w <= 4096 && h <= 4096 && (long)w * h <= 1048576L)
                        break;
                    fw = Mathf.Max(64, fw / 2);
                    fh = Mathf.Max(64, fh / 2);
                }
                w = Mathf.Max(32, w);
                h = Mathf.Max(32, h);
                baseH = Mathf.Max(16, baseH);
            }

            private void RenderLayer(
                DepthLayerState layer,
                Camera cam,
                float clampedAspect,
                float screenAspect,
                float worldHeight,
                IReadOnlyList<PlanetSnapshot> planets,
                bool captureScene)
            {
                FitComputeResolution(cam.pixelWidth, cam.pixelHeight, out int baseH, out int w, out int h);
                long estimate = NoiseFieldRtBudget.EstimateLayerBytes(w, h, layer.Key.MaskMode, layer.Colored);
                if (layer.ReservedBytes != estimate)
                {
                    if (!NoiseFieldRtBudget.TryReplaceReservation(layer.ReservedBytes, estimate))
                    {
                        // Over budget: first reclaim idle layers from any driver, then retry once.
                        NoiseFieldRtBudget.ReclaimIdleLayers();
                        if (!NoiseFieldRtBudget.TryReplaceReservation(layer.ReservedBytes, estimate))
                        {
                            WarnBudgetOnce(ref _byteBudgetLogged,
                                $"NoiseField: estimated render-texture budget reached ({MaxGlobalRtBytes} bytes); layer rendering skipped");
                            layer.Hide();
                            return;
                        }
                    }
                    layer.ReservedBytes = estimate;
                }
                layer.EnsureTextures(w, h, layer.Colored);

                float scaledTime = (float)(_time * layer.AnimSpeed);
                float touchScale = 10f / worldHeight;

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
                cs.SetFloat("_Aspect", screenAspect);
                cs.SetFloat("_ScreenAspect", screenAspect);
                cs.SetFloat("_TimeSeconds", scaledTime);
                cs.SetFloat("_CoastScaleX", 1f + Mathf.Min(16f, coastScale / screenAspect));
                cs.SetFloat("_CoastScaleY", 1f + Mathf.Min(16f, coastScale));
                cs.SetFloat("_RingStep", Mathf.Min(16f, layer.OutlineWidth * baseH * 2f / worldHeight));

                // 1. BuildSources (100% GPU kernel; circles use disjoint angle-spaced strips until bundle is rebuilt with bit 3 support)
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

                // 2b. ApplyNativeMask BEFORE WarpActive & DilateRing so the flowing coastline,
                // outline (effect.y), and 5-pass outer glow (effect.z) are recomputed organically
                // from the masked boundary. Do NOT hard-clip _Effect afterwards, or the recomputed
                // outline, outer glow, and outward coastline waves are erased along the mask edge.
                bool maskApplied = false;
                float maskAlphaCutoff = 0.5f;
                if (layer.Key.MaskMode == 2 || layer.Key.MaskMode == 3)
                {
                    maskAlphaCutoff = RenderLayerNativeMask(layer, cam);
                    int kMask = cs.FindKernel("ApplyNativeMask");
                    cs.SetInt("_MaskMode", layer.Key.MaskMode);
                    cs.SetFloat("_MaskAlphaCutoff", maskAlphaCutoff);
                    cs.SetTexture(kMask, "_NativeMask", layer.MaskRt);
                    cs.SetTexture(kMask, "_Compose", layer.ComposeRt);
                    cs.SetTexture(kMask, "_AuxCompose", layer.AuxComposeRt);
                    cs.Dispatch(kMask, gx, gy, 1);
                    maskApplied = true;
                }

                // 3. WarpActive
                int kWarp = cs.FindKernel("WarpActive");
                cs.SetTexture(kWarp, "_NoiseTexture", displace);
                cs.SetTexture(kWarp, "_Compose", layer.ComposeRt);
                cs.SetTexture(kWarp, "_Effect", layer.EffectRt);
                cs.SetTexture(kWarp, "_RingOutput", layer.PingRt);
                cs.Dispatch(kWarp, gx, gy, 1);

                // 4. 5-Pass DilateRing (exact 1.0 Gaussian glow weights)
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

                // 5. ExportMasks (no post-dilate ApplyNativeMaskFinal clip: keeping _Effect intact
                // preserves the coastline, crisp outline and 5-pass outer glow recomputed around
                // the masked boundary; pixels that remain empty execute discard before reading
                // uAuxMasks.w, so BuildTouch does not leak outside active/outline/glow areas.)
                int kExport = cs.FindKernel("ExportMasks");
                cs.SetTexture(kExport, "_Effect", layer.EffectRt);
                cs.SetTexture(kExport, "_AuxCompose", layer.AuxComposeRt);
                cs.SetTexture(kExport, "_EffectNormalized", layer.MainOutRt);
                cs.SetTexture(kExport, "_AuxNormalized", layer.AuxOutRt);
                cs.Dispatch(kExport, gx, gy, 1);

                // 6. Resolve planet contacts against the final visible field exported above.
                // This runs after native masking, warping and glow recomputation so hidden or
                // displaced-away parts of the raw geometry cannot create contacts/hover state.
                bool hoverVisible = UpdateContacts(layer, scaledTime, screenAspect, touchScale, planets, out int contactCount);

                // 7. BuildTouch (planet contact ripples). It only writes _AuxCompose.a; re-export
                // the normalized auxiliary mask once so the hover shader sees the touch alpha.
                // Empty/no-touch frames keep the first export (AuxCompose.a is reset by ComposeSources).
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
                    cs.Dispatch(kExport, gx, gy, 1);
                }

                // 8. WarpColors (when any decoration uses a custom tint)
                if (layer.Colored)
                {
                    RasterizeColors(layer, w, h, screenAspect);
                    int kColors = cs.FindKernel("WarpColors");
                    cs.SetTexture(kColors, "_NoiseTexture", displace);
                    cs.SetTexture(kColors, "_RawActiveColors", layer.RawActiveColorsTex);
                    cs.SetTexture(kColors, "_WarpedActiveColors", layer.WarpedActiveColorsRt);
                    cs.Dispatch(kColors, gx, gy, 1);
                }

                // Exact v1 PackageSpriteLayer uniforms: uView = (pixelWidth, pixelHeight, clampedAspect, 0)
                Vector4 uTime = new Vector4(scaledTime / 20f, scaledTime, scaledTime * 2f, scaledTime * 3f);
                Vector4 screenVec = new Vector4(cam.pixelWidth, cam.pixelHeight, 1f + 1f / Mathf.Max(1, cam.pixelWidth), 1f + 1f / Mathf.Max(1, cam.pixelHeight));
                Vector4 texelSize = new Vector4(1f / w, 1f / h, w, h);
                Vector4 viewVec = new Vector4(cam.pixelWidth, cam.pixelHeight, clampedAspect, 0f);
                float touchShine = 0.63f + 0.37f * Mathf.Sin(scaledTime * 43f) * 2f;

                bool showSecondary = layer.HasDisabled;
                bool showPrimary = layer.HasActiveOrReady || hoverVisible;
                bool showAny = showSecondary || showPrimary;

                if (!showAny)
                {
                    layer.Hide();
                    return;
                }

                layer.EnsureRoot();

                // Secondary (Disabled) child quad (order 0 inside layer SortingGroup)
                if (showSecondary)
                {
                    Shader secShader = _mod.PickSecondaryShader(layer.Colored);
                    Material secMat = layer.GetMaterial(layer.SecondaryMats, secShader);
                    if (secMat != null)
                    {
                        BindSharedUniforms(secMat, layer, viewVec, uTime, screenVec, texelSize, cam.backgroundColor, touchShine, contactCount, maskApplied);
                        if (layer.Colored && layer.DisabledColorsTex != null) secMat.SetTexture("uDisabledColors", layer.DisabledColorsTex);
                        layer.EnsureChildQuad(ref layer.SecondaryQuad, ref layer.SecondaryRenderer, "Secondary", secMat, 0);
                    }
                    else if (layer.SecondaryQuad != null && layer.SecondaryQuad.activeSelf)
                        layer.SecondaryQuad.SetActive(false);
                }
                else if (layer.SecondaryQuad != null && layer.SecondaryQuad.activeSelf)
                {
                    layer.SecondaryQuad.SetActive(false);
                }

                // Primary (Active / Ready / Hover) child quad (order 1 inside layer SortingGroup)
                if (showPrimary)
                {
                    Shader priShader = _mod.PickPrimaryShader(captureScene, hoverVisible, layer.Colored);
                    Material priMat = layer.GetMaterial(layer.PrimaryMats, priShader);
                    if (priMat != null)
                    {
                        BindSharedUniforms(priMat, layer, viewVec, uTime, screenVec, texelSize, cam.backgroundColor, touchShine, contactCount, maskApplied);
                        if (layer.Colored)
                        {
                            if (layer.WarpedActiveColorsRt != null) priMat.SetTexture("uActiveColors", layer.WarpedActiveColorsRt);
                            if (layer.DisabledColorsTex != null) priMat.SetTexture("uDisabledColors", layer.DisabledColorsTex);
                        }
                        layer.EnsureChildQuad(ref layer.PrimaryQuad, ref layer.PrimaryRenderer, "Primary", priMat, 1);
                    }
                    else if (layer.PrimaryQuad != null && layer.PrimaryQuad.activeSelf)
                        layer.PrimaryQuad.SetActive(false);
                }
                else if (layer.PrimaryQuad != null && layer.PrimaryQuad.activeSelf)
                {
                    layer.PrimaryQuad.SetActive(false);
                }

                layer.SyncRootCamera(cam, true);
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
                int contactCount,
                bool maskApplied)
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
                // Masked layers are clipped pre-warp by ApplyNativeMask in compute so the
                // coastline, outline and 5-pass outer glow recompute organically along the mask
                // boundary. Stencil stays off so neither fragment stencil nor post-dilate
                // clipping chops the recomputed coastline/outline/glow again at the mask edge.
                ApplyLayerStencil(mat, maskApplied ? 0 : layer.Key.MaskMode);
            }

            private static int CompareSorting(int layerIdA, int orderA, int layerIdB, int orderB)
            {
                int valA = SortingLayer.GetLayerValueFromID(layerIdA);
                int valB = SortingLayer.GetLayerValueFromID(layerIdB);
                return valA != valB ? valA.CompareTo(valB) : orderA.CompareTo(orderB);
            }

            private static bool SpriteMaskCoversLayer(SpriteMask mask, int targetLayerId, int targetOrder)
            {
                if (!mask.isCustomRangeActive) return true;
                return CompareSorting(targetLayerId, targetOrder, mask.backSortingLayerID, mask.backSortingOrder) >= 0 &&
                       CompareSorting(targetLayerId, targetOrder, mask.frontSortingLayerID, mask.frontSortingOrder) < 0;
            }

            /// <summary>
            /// Native mask providers for one depth layer. r150 has two mutually exclusive paths:
            /// SpriteAlphaMask (disableV15Features=false) matches providers by the target's own tag
            /// tokens; any visual with a non-default maskingTarget is such a provider and only
            /// activeSelf objects count (RefreshMaskCache/UpdateAlphaMaskCache). The legacy
            /// SpriteMask path requires MaskingType.Mask, sm.enabled, the sorting range and each
            /// mask's own alphaCutoff.
            /// Both reduce to one alpha coverage buffer tested at 0.5 by the compute keep-mask.
            /// </summary>
            private float RenderLayerNativeMask(DepthLayerState layer, Camera cam)
            {
                _frameMasks.Clear();
                _frameMaskCutoffs.Clear();
                bool useAlphaMask = !_host.Controller.DisableV15Features;
                var all = _host.Decorations.All;
                for (int i = 0; i < all.Count; i++)
                {
                    if (!(all[i] is VisualDecorationView visual) || !visual.IsAlive) continue;
                    if (useAlphaMask)
                    {
                        // r150 indexes every SpriteAlphaMask by targetTag; it does not require
                        // MaskingType.Mask, so any visual with a maskingTarget is a provider.
                        var amSprite = visual.Sprite;
                        if (amSprite == null) continue;
                        // Match r150 UpdateAlphaMaskCache: keep masks whose GameObject is activeSelf.
                        GameObject maskObject = visual.GameObject;
                        if (maskObject == null || !maskObject.activeSelf) continue;
                        string targetTag = visual.AlphaMaskTargetTag;
                        if (string.IsNullOrEmpty(targetTag) || targetTag == "NO TAG") continue;
                        // Per-target tags, never the union of every instance tag on the layer.
                        if (!MaskTagSetContains(layer.Key.MaskTagSet, targetTag)) continue;
                        var tr = visual.SpriteRenderer != null ? visual.SpriteRenderer.transform : visual.Transform;
                        if (tr == null) continue;
                        _frameMasks.Add((amSprite, tr));
                        _frameMaskCutoffs.Add(0.5f);
                    }
                    else
                    {
                        if (!visual.IsMask) continue;
                        var sm = visual.SpriteMask;
                        if (sm == null || !sm.enabled || !sm.gameObject.activeInHierarchy || sm.sprite == null) continue;
                        if (!SpriteMaskCoversLayer(sm, layer.Key.SortingLayerId, layer.Key.SortingOrder)) continue;
                        _frameMasks.Add((sm.sprite, sm.transform));
                        // Keep each cutoff beside its mask; the old global minimum relaxed strict masks.
                        _frameMaskCutoffs.Add(Mathf.Clamp01(sm.alphaCutoff));
                    }
                }

                if (_maskMaterial == null)
                {
                    Shader spriteShader = Shader.Find("Sprites/Default");
                    if (spriteShader == null) return 0.5f;
                    _maskMaterial = new Material(spriteShader) { hideFlags = HideFlags.HideAndDontSave };
                }
                if (_maskCmd == null) _maskCmd = new CommandBuffer { name = "PEV.NF.NativeMask" };
                if (_maskMpb == null) _maskMpb = new MaterialPropertyBlock();

                _maskCmd.Clear();
                if (!useAlphaMask)
                {
                    // Legacy SpriteMask: render one silhouette at a time into the scratch target,
                    // threshold it with that mask's own alphaCutoff, then OR its coverage into the
                    // per-layer mask. This preserves the stencil-mask union without a global cutoff.
                    _maskCmd.SetRenderTarget(layer.MaskRt);
                    _maskCmd.ClearRenderTarget(false, true, Color.clear);
                    if (_frameMasks.Count == 0)
                    {
                        Graphics.ExecuteCommandBuffer(_maskCmd);
                        _maskCmd.Clear();
                        return 0.5f;
                    }
                    var cs = _mod._compute;
                    int kAccumulate = cs.FindKernel("AccumulateClassicMask");
                    int gx = (layer.MaskRt.width + 7) / 8;
                    int gy = (layer.MaskRt.height + 7) / 8;
                    for (int i = 0; i < _frameMasks.Count; i++)
                    {
                        var (sprite, tr) = _frameMasks[i];
                        if (sprite == null || sprite.texture == null || tr == null) continue;
                        Mesh mesh = GetOrCreateSpriteMesh(sprite);
                        if (mesh == null) continue;
                        _maskCmd.SetRenderTarget(layer.MaskScratchRt);
                        _maskCmd.ClearRenderTarget(false, true, Color.clear);
                        _maskCmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, GL.GetGPUProjectionMatrix(cam.projectionMatrix, false));
                        _maskMpb.Clear();
                        _maskMpb.SetTexture("_MainTex", sprite.texture);
                        _maskCmd.DrawMesh(mesh, tr.localToWorldMatrix, _maskMaterial, 0, 0, _maskMpb);
                        Graphics.ExecuteCommandBuffer(_maskCmd);
                        _maskCmd.Clear();
                        cs.SetFloat("_MaskAlphaCutoff", _frameMaskCutoffs[i]);
                        cs.SetTexture(kAccumulate, "_MaskSource", layer.MaskScratchRt);
                        cs.SetTexture(kAccumulate, "_MaskCoverage", layer.MaskRt);
                        cs.Dispatch(kAccumulate, gx, gy, 1);
                    }
                    return 0.5f;
                }

                // SpriteAlphaMask providers are drawn as raw alpha in one pass and thresholded
                // once at 0.5 by the compute keep-mask (the same threshold the old code used).
                _maskCmd.SetRenderTarget(layer.MaskRt);
                _maskCmd.ClearRenderTarget(false, true, Color.clear);
                if (_frameMasks.Count > 0)
                {
                    _maskCmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, GL.GetGPUProjectionMatrix(cam.projectionMatrix, false));
                    for (int i = 0; i < _frameMasks.Count; i++)
                    {
                        var (sprite, tr) = _frameMasks[i];
                        if (sprite == null || sprite.texture == null || tr == null) continue;
                        Mesh mesh = GetOrCreateSpriteMesh(sprite);
                        if (mesh == null) continue;
                        _maskMpb.Clear();
                        _maskMpb.SetTexture("_MainTex", sprite.texture);
                        _maskCmd.DrawMesh(mesh, tr.localToWorldMatrix, _maskMaterial, 0, 0, _maskMpb);
                    }
                }
                Graphics.ExecuteCommandBuffer(_maskCmd);
                _maskCmd.Clear();
                return 0.5f;
            }

            private Mesh GetOrCreateSpriteMesh(Sprite sprite)
            {
                int id = sprite.GetInstanceID();
                if (_spriteMaskMeshes.TryGetValue(id, out var mesh) && mesh != null)
                    return mesh;
                Vector2[] verts2 = sprite.vertices;
                ushort[] tris16 = sprite.triangles;
                Vector2[] uvs = sprite.uv;
                if (verts2 == null || verts2.Length == 0 || tris16 == null || tris16.Length == 0)
                    return null;
                var verts3 = new Vector3[verts2.Length];
                for (int i = 0; i < verts2.Length; i++) verts3[i] = new Vector3(verts2[i].x, verts2[i].y, 0f);
                var tris = new int[tris16.Length];
                for (int i = 0; i < tris16.Length; i++) tris[i] = tris16[i];
                mesh = new Mesh { name = "PEV.NF.MaskSpriteMesh", hideFlags = HideFlags.HideAndDontSave };
                mesh.vertices = verts3;
                mesh.uv = uvs;
                mesh.triangles = tris;
                mesh.RecalculateBounds();
                _spriteMaskMeshes[id] = mesh;
                return mesh;
            }

            /// <summary>
            /// Native AddDecoration maskingType=VisibleInsideMask/VisibleOutsideMask maps to Unity's
            /// SpriteRenderer.maskInteraction (stencil ref 1). Masked NoiseField layers are clipped
            /// pre-warp in compute (ApplyNativeMask) so the coastline, outline, and outer glow
            /// recompute around the masked edge, and pass maskMode 0 here; this helper only
            /// configures stencil for layers that have no compute keep-mask.
            /// </summary>
            private static void ApplyLayerStencil(Material mat, int maskMode)
            {
                bool inside = maskMode == 2;
                bool outside = maskMode == 3;
                mat.SetFloat("_Stencil", inside || outside ? 1f : 0f);
                mat.SetFloat("_StencilComp", inside ? 3f : outside ? 6f : 8f);
                mat.SetFloat("_StencilOp", 0f);
                mat.SetFloat("_StencilReadMask", 255f);
                mat.SetFloat("_StencilWriteMask", 0f);
                mat.SetFloat("_ColorMask", 15f);
            }

            private Texture2D EnsureContactReadback()
            {
                if (_contactReadback == null)
                {
                    _contactReadback = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
                    {
                        name = "PEV.NF.ContactReadback",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                }
                return _contactReadback;
            }

            /// <summary>
            /// Actual visible noise-field body at a viewport point, sampled from this frame's
            /// final exported GPU masks (after ApplyNativeMask, WarpActive and DilateRing).
            /// MainOut.r/.a are the active/disabled bodies. AuxOut.r/.g are the ready normal /
            /// subtract bodies. Outline and outer glow alone are not the field body and do not
            /// count as a contact surface. If the visibility pixel cannot be read back, fail
            /// closed (no contact) so hidden raw geometry can never produce a ghost contact.
            /// </summary>
            private bool IsContactVisible(DepthLayerState layer, Vector2 viewport)
            {
                RenderTexture main = layer.MainOutRt;
                RenderTexture aux = layer.AuxOutRt;
                if (main == null || aux == null || main.width <= 0 || main.height <= 0)
                    return false;
                int x = Mathf.Clamp(Mathf.FloorToInt(viewport.x * main.width), 0, main.width - 1);
                int y = Mathf.Clamp(Mathf.FloorToInt(viewport.y * main.height), 0, main.height - 1);
                RenderTexture previous = RenderTexture.active;
                try
                {
                    Texture2D readback = EnsureContactReadback();
                    RenderTexture.active = main;
                    readback.ReadPixels(new Rect(x, y, 1, 1), 0, 0, false);
                    readback.Apply(false, false);
                    Color mainPixel = readback.GetPixel(0, 0);
                    RenderTexture.active = aux;
                    readback.ReadPixels(new Rect(x, y, 1, 1), 0, 0, false);
                    readback.Apply(false, false);
                    Color auxPixel = readback.GetPixel(0, 0);
                    return mainPixel.r > 0f || mainPixel.a > 0f || auxPixel.r > 0f || auxPixel.g > 0f;
                }
                catch (Exception e)
                {
                    WarnBudgetOnce(ref _contactReadbackWarned,
                        "NoiseField: contact visibility readback failed; contacts fail closed: " + e.Message);
                    return false;
                }
                finally
                {
                    RenderTexture.active = previous;
                }
            }

            private bool UpdateContacts(
                DepthLayerState layer,
                float time,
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
                    float py = (pl.ViewportPosition.y * 2f - 1f) / screenAspect;

                    int normalIdx = -1, invertedIdx = -1, subtract = 0;
                    for (int a = 0; a < layer.Areas.Count; a++)
                    {
                        var area = layer.Areas[a];
                        if (!area.IsActive || area.Gpu.hx <= 0f || area.Gpu.hy <= 0f) continue;
                        float dx = px - area.Gpu.cx;
                        float dy = py - area.Gpu.cy;
                        float c = Mathf.Cos(-area.Gpu.angleRadians);
                        float sn = Mathf.Sin(-area.Gpu.angleRadians);
                        float lx = dx * c - dy * sn;
                        float ly = dx * sn + dy * c;
                        bool inside;
                        if (area.IsCircle)
                        {
                            float nx = lx / area.Gpu.hx;
                            float ny = ly / area.Gpu.hy;
                            inside = nx * nx + ny * ny <= 1f;
                        }
                        else
                        {
                            inside = Mathf.Abs(lx) <= area.Gpu.hx && Mathf.Abs(ly) <= area.Gpu.hy;
                        }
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

                    // Raw area parity is only a candidate test. A planet touching a part of the
                    // source geometry that is clipped away (or displaced away) by the final
                    // visible field has no contact and cannot start/freshen hover or ripple state.
                    if (!IsContactVisible(layer, pl.ViewportPosition)) continue;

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

            private static void RasterizeColors(DepthLayerState layer, int w, int h, float screenAspect)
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

                float invAspect = 1f / Mathf.Max(0.01f, screenAspect);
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
                    int minY = Mathf.Clamp(Mathf.FloorToInt((((area.Gpu.cy - extY) * screenAspect) * 0.5f + 0.5f) * h), 0, h - 1);
                    int maxY = Mathf.Clamp(Mathf.CeilToInt((((area.Gpu.cy + extY) * screenAspect) * 0.5f + 0.5f) * h), 0, h - 1);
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
                            bool inside;
                            if (area.IsCircle)
                            {
                                float nx = lx / area.Gpu.hx;
                                float ny = ly / area.Gpu.hy;
                                inside = nx * nx + ny * ny <= 1f;
                            }
                            else
                            {
                                inside = Mathf.Abs(lx) <= area.Gpu.hx && Mathf.Abs(ly) <= area.Gpu.hy;
                            }
                            if (inside)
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
                RestoreAllSuppressedRenderers();
                NoiseFieldRtBudget.UnregisterDriver(this);
                foreach (var l in _layers.Values) l.Dispose();
                _layers.Clear();
                if (_maskCmd != null) { _maskCmd.Release(); _maskCmd = null; }
                if (_maskMaterial != null) { UnityEngine.Object.Destroy(_maskMaterial); _maskMaterial = null; }
                if (_contactReadback != null) { UnityEngine.Object.Destroy(_contactReadback); _contactReadback = null; }
                foreach (var mesh in _spriteMaskMeshes.Values)
                    if (mesh != null) UnityEngine.Object.Destroy(mesh);
                _spriteMaskMeshes.Clear();
            }
        }
    }
}
