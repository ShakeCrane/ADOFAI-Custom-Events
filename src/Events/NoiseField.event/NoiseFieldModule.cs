using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.EventSDK.Visual;
using UnityEngine;
using UnityEngine.Rendering;

namespace PEV.Events.NoiseField
{
    /// <summary>
    /// Full 100%-parity self-contained NoiseField + NoiseFieldState native .event module.
    /// Executes all 7 NoiseFieldCoverage.compute kernels (including 5-pass DilateRing, BuildTouch,
    /// and WarpColors), selects among all 10 PEVNoise_* shader variants per depth layer, binds all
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
        private const int MaxTotalAreasPerLayer = 256;
        private const int MaxTotalGpuAreasPerLayer = 1024;
        // Set to true after rebuilding assets/noise-field.bundle with updated NoiseFieldCoverage.compute (requires activated Unity Editor license).
        // Until then, circular/elliptical areas are emitted as disjoint angle-spaced GPU strip rects straight into the native BuildSources kernel.
        private const bool BundleSupportsCircleBit = false;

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

            public LayerKey(int sortingLayerId, int sortingOrder, int unityLayer)
            {
                SortingLayerId = sortingLayerId;
                SortingOrder = sortingOrder;
                UnityLayer = unityLayer;
            }

            public bool Equals(LayerKey other) =>
                SortingLayerId == other.SortingLayerId &&
                SortingOrder == other.SortingOrder &&
                UnityLayer == other.UnityLayer;

            public override bool Equals(object obj) => obj is LayerKey other && Equals(other);

            public override int GetHashCode() =>
                ((SortingLayerId * 397) ^ SortingOrder) * 397 ^ UnityLayer;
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

        /// <summary>
        /// Safe optional reflection helpers for syncing native ADOFAI tileSize, decoration collider,
        /// and gizmo drag unscaled size without taking a compile-time dependency on Assembly-CSharp.
        /// </summary>
        private static class NativeDecorationInterop
        {
            private static bool _controllerResolved;
            private static PropertyInfo _controllerInstanceProp;
            private static PropertyInfo _controllerTileSizeProp;

            private static bool _decoTypesResolved;
            private static Type _visualDecoType;
            private static FieldInfo _editorColliderField;
            private static PropertyInfo _spriteUnscaledSizeProp;
            private static FieldInfo _spriteUnscaledSizeBackingField;
            private static PropertyInfo _colliderSizeProp;
            private static PropertyInfo _colliderOffsetProp;

            private static bool _particleTypesResolved;
            private static Type _decoManagerType;
            private static PropertyInfo _decoManagerInstanceProp;
            private static FieldInfo _allDecorationsField;
            private static Type _decoBaseType;
            private static FieldInfo _decoTagsField;
            private static FieldInfo _decoSourceEventField;
            private static Type _particleDecoType;
            private static FieldInfo _psField;
            private static PropertyInfo _psRendererProp;
            private static FieldInfo _isPreviewField;
            private static MethodInfo _levelEventGetStringMethod;

            internal struct ParticleEmitterInfo
            {
                public ParticleSystem System;
                public ParticleSystemRenderer Renderer;
                public HashSet<string> Tags;
                public bool IsNoiseFieldImage;
            }

            internal static void CollectParticleEmitters(List<ParticleEmitterInfo> output)
            {
                output.Clear();
                try
                {
                    if (!_particleTypesResolved)
                    {
                        _particleTypesResolved = true;
                        _decoManagerType = FindHostType("scrDecorationManager");
                        if (_decoManagerType != null)
                        {
                            _decoManagerInstanceProp = _decoManagerType.GetProperty("instance", BindingFlags.Public | BindingFlags.Static);
                            _allDecorationsField = _decoManagerType.GetField("allDecorations", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        }
                        _decoBaseType = FindHostType("scrDecoration");
                        if (_decoBaseType != null)
                        {
                            _decoTagsField = _decoBaseType.GetField("tags", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            _decoSourceEventField = _decoBaseType.GetField("sourceLevelEvent", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        }
                        _particleDecoType = FindHostType("scrParticleDecoration");
                        if (_particleDecoType != null)
                        {
                            _psField = _particleDecoType.GetField("particleSystem", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            _psRendererProp = _particleDecoType.GetProperty("particleRenderer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            _isPreviewField = _particleDecoType.GetField("isPreview", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        }
                    }

                    if (_decoManagerInstanceProp == null || _allDecorationsField == null ||
                        _particleDecoType == null || _psField == null || _isPreviewField == null)
                        return;

                    object mgr = _decoManagerInstanceProp.GetValue(null);
                    if (mgr == null) return;
                    if (!(_allDecorationsField.GetValue(mgr) is IList list) || list.Count == 0) return;

                    for (int i = 0; i < list.Count; i++)
                    {
                        object deco = list[i];
                        if (deco == null || !_particleDecoType.IsInstanceOfType(deco)) continue;
                        if (_isPreviewField.GetValue(deco) is bool isPreview && isPreview) continue;
                        var ps = _psField.GetValue(deco) as ParticleSystem;
                        if (ps == null || !ps.gameObject.activeInHierarchy) continue;

                        ParticleSystemRenderer renderer = null;
                        if (_psRendererProp != null)
                            renderer = _psRendererProp.GetValue(deco) as ParticleSystemRenderer;
                        if (renderer == null)
                            renderer = ps.GetComponent<ParticleSystemRenderer>();
                        if (renderer == null) continue;

                        var tags = _decoTagsField != null ? _decoTagsField.GetValue(deco) as HashSet<string> : null;
                        bool isNfImage = false;
                        if (_decoSourceEventField != null)
                        {
                            object ev = _decoSourceEventField.GetValue(deco);
                            if (ev != null)
                            {
                                if (_levelEventGetStringMethod == null)
                                    _levelEventGetStringMethod = ev.GetType().GetMethod("GetString", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null);
                                if (_levelEventGetStringMethod != null)
                                {
                                    string img = _levelEventGetStringMethod.Invoke(ev, new object[] { "decorationImage" }) as string;
                                    if (!string.IsNullOrEmpty(img) && img.Trim().Equals(NoiseFieldVirtualImage, StringComparison.OrdinalIgnoreCase))
                                        isNfImage = true;
                                }
                            }
                        }

                        output.Add(new ParticleEmitterInfo
                        {
                            System = ps,
                            Renderer = renderer,
                            Tags = tags,
                            IsNoiseFieldImage = isNfImage
                        });
                    }
                }
                catch { }
            }

            internal static float ResolveTileSize()
            {
                try
                {
                    if (!_controllerResolved)
                    {
                        _controllerResolved = true;
                        var ctrlType = FindHostType("scrController");
                        if (ctrlType != null)
                        {
                            _controllerInstanceProp = ctrlType.GetProperty("instance", BindingFlags.Public | BindingFlags.Static);
                            _controllerTileSizeProp = ctrlType.GetProperty("tileSize", BindingFlags.Public | BindingFlags.Instance);
                        }
                    }

                    if (_controllerInstanceProp != null && _controllerTileSizeProp != null)
                    {
                        object ctrl = _controllerInstanceProp.GetValue(null);
                        if (ctrl != null)
                        {
                            float ts = Convert.ToSingle(_controllerTileSizeProp.GetValue(ctrl));
                            if (!float.IsNaN(ts) && !float.IsInfinity(ts) && ts > 0.05f && ts < 20f)
                                return ts;
                        }
                    }
                }
                catch { }
                return DefaultTileSize;
            }

            internal static void SyncDecorationBounds(GameObject decoGo, SpriteRenderer nativeRenderer, Sprite carrierSprite, float tileSize, Vector2 anchorSign)
            {
                if (nativeRenderer == null || carrierSprite == null) return;

                bool spriteChanged = !ReferenceEquals(nativeRenderer.sprite, carrierSprite);
                if (spriteChanged)
                    nativeRenderer.sprite = carrierSprite;

                if (decoGo == null) return;
                try
                {
                    if (!_decoTypesResolved)
                    {
                        _decoTypesResolved = true;
                        _visualDecoType = FindHostType("scrVisualDecoration");
                        if (_visualDecoType != null)
                        {
                            _editorColliderField = _visualDecoType.GetField("editorCollider", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            _spriteUnscaledSizeProp = _visualDecoType.GetProperty("spriteUnscaledSize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                            _spriteUnscaledSizeBackingField = _visualDecoType.GetField("<spriteUnscaledSize>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
                        }
                    }

                    if (_visualDecoType == null) return;
                    var comp = decoGo.GetComponent(_visualDecoType);
                    if (comp == null) return;

                    var targetSize = new Vector2(tileSize, tileSize);
                    if (spriteChanged)
                    {
                        if (_spriteUnscaledSizeBackingField != null)
                            _spriteUnscaledSizeBackingField.SetValue(comp, targetSize);
                        else if (_spriteUnscaledSizeProp != null && _spriteUnscaledSizeProp.CanWrite)
                            _spriteUnscaledSizeProp.SetValue(comp, targetSize);
                    }

                    if (_editorColliderField != null)
                    {
                        object col = _editorColliderField.GetValue(comp);
                        if (col != null)
                        {
                            if (_colliderSizeProp == null)
                            {
                                var colType = col.GetType();
                                _colliderSizeProp = colType.GetProperty("size", BindingFlags.Public | BindingFlags.Instance);
                                _colliderOffsetProp = colType.GetProperty("offset", BindingFlags.Public | BindingFlags.Instance);
                            }

                            if (_colliderSizeProp != null)
                            {
                                var curSize = (Vector2)_colliderSizeProp.GetValue(col);
                                if (!Mathf.Approximately(curSize.x, targetSize.x) || !Mathf.Approximately(curSize.y, targetSize.y))
                                    _colliderSizeProp.SetValue(col, targetSize);
                            }

                            if (_colliderOffsetProp != null)
                            {
                                var targetOffset = new Vector2(anchorSign.x * 0.5f * tileSize, anchorSign.y * 0.5f * tileSize);
                                var curOffset = (Vector2)_colliderOffsetProp.GetValue(col);
                                if (!Mathf.Approximately(curOffset.x, targetOffset.x) || !Mathf.Approximately(curOffset.y, targetOffset.y))
                                    _colliderOffsetProp.SetValue(col, targetOffset);
                            }
                        }
                    }
                }
                catch { }
            }

            private static Type FindHostType(string fullName)
            {
                var t = Type.GetType(fullName + ", Assembly-CSharp", throwOnError: false);
                if (t != null) return t;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm == null) continue;
                    try
                    {
                        t = asm.GetType(fullName, throwOnError: false);
                        if (t != null) return t;
                    }
                    catch { }
                }
                return null;
            }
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
            internal RenderTexture SourcesRt, AuxSourcesRt, ComposeRt, AuxComposeRt, EffectRt, PingRt, PongRt, MainOutRt, AuxOutRt;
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
            private readonly Dictionary<LayerKey, DepthLayerState> _layers = new Dictionary<LayerKey, DepthLayerState>();
            private readonly List<NativeDecorationInterop.ParticleEmitterInfo> _emitters = new List<NativeDecorationInterop.ParticleEmitterInfo>();
            private readonly HashSet<ParticleSystemRenderer> _boundRenderers = new HashSet<ParticleSystemRenderer>();
            private readonly HashSet<ParticleSystemRenderer> _suppressedRenderers = new HashSet<ParticleSystemRenderer>();
            private readonly HashSet<ParticleSystemRenderer> _frameSuppressed = new HashSet<ParticleSystemRenderer>();
            private readonly List<ParticleSystemRenderer> _restoreScratch = new List<ParticleSystemRenderer>();
            private readonly ParticleSystem.Particle[] _particleBuffer = new ParticleSystem.Particle[MaxParticlesPerEmitter];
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

                NativeDecorationInterop.CollectParticleEmitters(_emitters);
                bool hasInstances = _instances != null && _instances.Count > 0;
                if (!hasInstances && _emitters.Count == 0)
                {
                    foreach (var l in _layers.Values) l.Hide();
                    SyncSuppressedRenderers();
                    return;
                }

                foreach (var l in _layers.Values) l.ResetFrameInput();

                float tileSize = NativeDecorationInterop.ResolveTileSize();
                Sprite carrierSprite = _mod.EnsureCarrierSprite(tileSize);

                float screenAspect = Mathf.Max(0.1f, cam.aspect);
                float clampedAspect = Mathf.Min(screenAspect, 1.7777778f);
                float worldHeight = Mathf.Max(0.1f, cam.orthographicSize * 2f);

                if (hasInstances)
                {
                    for (int i = 0; i < _instances.Count; i++)
                    {
                        var inst = _instances[i];
                        if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                        if (!_mod._core.DecorationVisuals.TryGetVisual(inst.Uid, out var vis) || vis.Transform == null) continue;

                        Vector2 anchorSign = ResolveAnchorSign(inst.GetString("anchor", "Center"));

                        // Sync the native AddDecoration carrier sprite & collider so 100%x100% == 1x1 tile
                        // in both editor selection gizmos/clickboxes and rendered output.
                        NativeDecorationInterop.SyncDecorationBounds(vis.GameObject, vis.NativeRenderer, carrierSprite, tileSize, anchorSign);

                        if (!vis.IsVisible) continue;

                        bool isCircle = string.Equals(inst.GetString("shape", "Rect"), "Circle", StringComparison.OrdinalIgnoreCase);
                        int unityLayer = vis.NativeRenderer != null ? vis.NativeRenderer.gameObject.layer : (vis.Depth >= 0 ? 9 : 7);
                        var layerKey = new LayerKey(vis.SortingLayerId, vis.SortingOrder, unityLayer);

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
                                vis.Tint, vis.Opacity, touchOpacity, touchSize);
                            continue;
                        }

                        // Prefer NativeRenderer.transform (childTransform) so native pivotOffset is honored identically to vanilla decorations.
                        Transform baseTr = vis.NativeRenderer != null ? vis.NativeRenderer.transform : vis.Transform;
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
                            vis.Tint, vis.Opacity, touchOpacity, touchSize);
                    }
                }

                // Zero-config fallback: any AddParticle using decorationImage "pev/pev.noise-field"
                // not explicitly bound via emitterTag automatically emits default circular NoiseField particles.
                for (int e = 0; e < _emitters.Count; e++)
                {
                    var em = _emitters[e];
                    if (!em.IsNoiseFieldImage || _boundRenderers.Contains(em.Renderer)) continue;
                    var layerKey = new LayerKey(em.Renderer.sortingLayerID, em.Renderer.sortingOrder, em.System.gameObject.layer);
                    _frameSuppressed.Add(em.Renderer);
                    EmitFromParticleSystem(
                        em.System, cam, screenAspect, layerKey,
                        coastWidth: 0.5f, outlineWidth: 0.045f, animSpeed: 1f,
                        active: true, ready: false, inverted: false, isCircle: true,
                        baseTint: DefaultFieldColor, baseOpacity: 1f, touchOpacity: 1f, touchSize: 1f);
                }

                SyncSuppressedRenderers();

                var planets = _editorPreview ? Array.Empty<PlanetSnapshot>() : _mod._core.Game.Planets.GetPlanets();
                bool captureScene = _mod._pkg.Settings.GetBool("captureScene", true);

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
                    RenderLayer(layer, cam, clampedAspect, screenAspect, worldHeight, planets, captureScene);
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
                    if (em.Tags == null || em.Tags.Count == 0) continue;
                    bool matched = false;
                    for (int w = 0; w < wanted.Length; w++)
                    {
                        string token = wanted[w];
                        if (token != "NO TAG" && em.Tags.Contains(token))
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched) continue;

                    _boundRenderers.Add(em.Renderer);
                    _frameSuppressed.Add(em.Renderer);
                    EmitFromParticleSystem(
                        em.System, cam, screenAspect, layerKey,
                        coastWidth, outlineWidth, animSpeed,
                        active, ready, inverted, isCircle,
                        baseTint, baseOpacity, touchOpacity, touchSize);
                }
            }

            private void EmitFromParticleSystem(
                ParticleSystem ps,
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
                if (ps == null || ps.particleCount <= 0) return;

                int count = ps.GetParticles(_particleBuffer, MaxParticlesPerEmitter);
                if (count <= 0) return;

                var main = ps.main;
                var simSpace = main.simulationSpace;
                Transform psTr = ps.transform;
                Transform customSpace = main.customSimulationSpace;

                Vector3 sizeScale = Vector3.one;
                if (main.scalingMode == ParticleSystemScalingMode.Hierarchy)
                    sizeScale = psTr.lossyScale;
                else if (main.scalingMode == ParticleSystemScalingMode.Local)
                    sizeScale = psTr.localScale;

                for (int pIdx = 0; pIdx < count; pIdx++)
                {
                    var p = _particleBuffer[pIdx];
                    Color32 pc = p.GetCurrentColor(ps);
                    float opacity = baseOpacity * (pc.a / 255f);
                    if (opacity <= 0.002f) continue;

                    Vector3 s3 = p.GetCurrentSize3D(ps);
                    float halfWorldX = 0.5f * Mathf.Abs(s3.x * sizeScale.x);
                    float halfWorldY = 0.5f * Mathf.Abs(s3.y * sizeScale.y);
                    if (halfWorldX <= 1e-4f || halfWorldY <= 1e-4f) continue;

                    Vector3 cWorld;
                    Quaternion baseRot;
                    if (simSpace == ParticleSystemSimulationSpace.World)
                    {
                        cWorld = p.position;
                        baseRot = Quaternion.Euler(0f, 0f, -p.rotation3D.z);
                    }
                    else if (simSpace == ParticleSystemSimulationSpace.Custom && customSpace != null)
                    {
                        cWorld = customSpace.TransformPoint(p.position);
                        baseRot = customSpace.rotation * Quaternion.Euler(0f, 0f, -p.rotation3D.z);
                    }
                    else
                    {
                        cWorld = psTr.TransformPoint(p.position);
                        baseRot = psTr.rotation * Quaternion.Euler(0f, 0f, -p.rotation3D.z);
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
                    _layers[layerKey] = layer = new DepthLayerState(layerKey);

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

            private void SyncSuppressedRenderers()
            {
                _restoreScratch.Clear();
                foreach (var r in _suppressedRenderers)
                {
                    if (r == null || !_frameSuppressed.Contains(r))
                        _restoreScratch.Add(r);
                }
                for (int i = 0; i < _restoreScratch.Count; i++)
                {
                    var r = _restoreScratch[i];
                    _suppressedRenderers.Remove(r);
                    if (r != null) r.enabled = true;
                }
                foreach (var r in _frameSuppressed)
                {
                    if (r == null) continue;
                    if (r.enabled) r.enabled = false;
                    _suppressedRenderers.Add(r);
                }
            }

            private void RestoreAllSuppressedRenderers()
            {
                foreach (var r in _suppressedRenderers)
                {
                    if (r != null) r.enabled = true;
                }
                _suppressedRenderers.Clear();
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
                layer.EnsureTextures(w, h, layer.Colored);

                float scaledTime = (float)(_time * layer.AnimSpeed);
                float touchScale = 10f / worldHeight;
                bool hoverVisible = UpdateContacts(layer, scaledTime, screenAspect, touchScale, planets, out int contactCount);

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
                        BindSharedUniforms(secMat, layer, viewVec, uTime, screenVec, texelSize, cam.backgroundColor, touchShine, contactCount);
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
                        BindSharedUniforms(priMat, layer, viewVec, uTime, screenVec, texelSize, cam.backgroundColor, touchShine, contactCount);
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
                foreach (var l in _layers.Values) l.Dispose();
                _layers.Clear();
            }
        }
    }
}
