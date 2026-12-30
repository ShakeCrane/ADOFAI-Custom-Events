using System;
using System.Collections.Generic;
using System.Reflection;
using ADOFAI;
using UnityEngine;
using UnityEngine.UI;
using NativeMaskingType = global::MaskingType;
using NativeDecorationBlendMode = global::DecorationBlendMode;

namespace PEV.Host.ADOFAI
{
    /// <summary>
    /// Mutable snapshot of every live hitbox field on a native scrDecoration. The values are in
    /// native runtime units: ColliderScale is already the 0..n multiplier (the AddDecoration JSON
    /// failHitboxScale percent value divided by 100) and RepeatInterval is seconds
    /// (hitboxRepeatInterval, the JSON millisecond value divided by 1000).
    /// </summary>
    public sealed class HitboxSettings
    {
        public HitboxMode Mode { get; set; }
        public HitboxTriggerType TriggerType { get; set; }
        public float RepeatInterval { get; set; }
        public string[] EventTags { get; set; }
        public HitboxDetectTarget DetectTarget { get; set; }
        public HitboxTargetPlanet TargetPlanet { get; set; }
        public string[] DecoTags { get; set; }
        public HitboxColliderShape ColliderShape { get; set; }
        public Vector2 ColliderScale { get; set; }
        public Vector2 ColliderOffset { get; set; }
        public float ColliderRotation { get; set; }
    }

    /// <summary>
    /// Read/snapshot view over one live native scrDecoration. Control methods write to the live
    /// unmanaged/native object only; they do not silently edit a chart row or an undo snapshot.
    /// Persisting a value remains the job of the core editor/transaction APIs.
    /// </summary>
    public abstract class DecorationView
    {
        private readonly scrDecoration _native;

        internal DecorationView(scrDecoration native, int index)
        {
            _native = native ?? throw new ArgumentNullException(nameof(native));
            Index = index;
            Kind = KindOf(native);
        }

        /// <summary>The underlying native ADOFAI component (escape hatch for an unadapted game member).</summary>
        public scrDecoration Native => _native;

        /// <summary>Index in scrDecorationManager.allDecorations at the moment this view was created.</summary>
        public int Index { get; }

        public DecorationKind Kind { get; }

        public GameObject GameObject => _native != null ? _native.gameObject : null;
        public Transform Transform => _native != null ? _native.transform : null;
        public Transform PivotTransform => _native != null ? _native.pivotTrans : null;
        public Transform ChildTransform => _native != null ? _native.childTransform : null;

        public bool IsAlive => _native != null && _native.gameObject != null;
        public bool IsActiveInHierarchy => GameObject != null && GameObject.activeInHierarchy;

        /// <summary>Native GetVisible() result. It is a visibility state, not an occlusion or camera test.</summary>
        public bool IsVisible => IsAlive && GameObject.activeInHierarchy && _native.GetVisible();

        public string DisplayName
        {
            get
            {
                try { return _native.decorationName ?? string.Empty; }
                catch { return string.Empty; }
            }
        }

        public string DecorationImage
        {
            get
            {
                try { return _native.sourceLevelEvent != null ? _native.sourceLevelEvent.GetString("decorationImage") ?? string.Empty : string.Empty; }
                catch { return string.Empty; }
            }
        }

        public int Depth
        {
            get
            {
                try { return _native.sourceLevelEvent != null ? _native.sourceLevelEvent.GetInt("depth") : 0; }
                catch { return 0; }
            }
        }

        public int FloorIndex
        {
            get
            {
                try { return _native.sourceLevelEvent != null ? _native.sourceLevelEvent.floor : -1; }
                catch { return -1; }
            }
        }

        /// <summary>Tag tokens as native scrDecoration.Setup produced them. Untagged decorations contain "NO TAG".</summary>
        public string[] Tags
        {
            get
            {
                if (_native.tags != null && _native.tags.Count > 0)
                {
                    var result = new string[_native.tags.Count];
                    _native.tags.CopyTo(result);
                    return result;
                }
                try
                {
                    string raw = _native.sourceLevelEvent != null ? _native.sourceLevelEvent.GetString("tag") : null;
                    if (!string.IsNullOrEmpty(raw))
                    {
                        var tokens = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (tokens.Length > 0) return tokens;
                    }
                }
                catch { }
                return new[] { "NO TAG" };
            }
        }

        public Color Color
        {
            get => _native.color;
            set => _native.SetColor(value);
        }

        /// <summary>Native opacity in [0,1] (the AddDecoration JSON opacity value is percent).</summary>
        public float Opacity
        {
            get => _native.opacity;
            set => _native.SetOpacity(value);
        }

        public Vector2 PivotPosition
        {
            get => _native.pivotPosVec;
            set => _native.SetPosition(value, _native.pivotOffsetVec);
        }

        /// <summary>Native pivotOffsetVec, in world units after the game's tile-size conversion.</summary>
        public Vector2 PivotOffset
        {
            get => _native.pivotOffsetVec;
            set => _native.SetPosition(_native.pivotPosVec, value);
        }

        /// <summary>Live rotation offset passed through scrDecoration.SetRotation.</summary>
        public float RotationOffset
        {
            get => _native.rotAngle;
            set => _native.SetRotation(value);
        }

        public float StartRotation => _native.startRot;

        /// <summary>Live native scale vector (scaleVec, already divided by 100 from the JSON percent value).</summary>
        public Vector2 Scale
        {
            get => _native.scaleVec;
            set => _native.SetScale(value);
        }

        public float ScaleMultiplier => _native.scaleMultiplier;

        public DecorationPlacement Placement => (DecorationPlacement)(int)_native.placementType;
        public bool StickToFloor => _native.stickToFloor;
        public bool SyncFloorDepth => _native.syncFloorDepth;
        public bool ForceHide => _native.forceHide;
        public bool ForceLock => _native.forceLock;

        public bool LockRotation
        {
            get => _native.lockRotation;
            set
            {
                _native.lockRotation = value;
                _native.SetRotation(_native.rotAngle);
            }
        }

        public bool LockScale
        {
            get => _native.lockScale;
            set
            {
                _native.lockScale = value;
                _native.SetScale(_native.scaleVec);
            }
        }

        /// <summary>Native parallax strength in the AddDecoration JSON scale (multiplier * 100).</summary>
        public Vector2 Parallax
        {
            get => _native.parallax != null ? _native.parallax.multiplier * 100f : Vector2.zero;
            set => _native.SetParallax(value, _native.placementType);
        }

        /// <summary>Live parallaxOffset in world units after tile conversion.</summary>
        public Vector2 ParallaxOffset
        {
            get => _native.parallaxOffset;
            set
            {
                _native.parallaxOffset = value;
                if (_native.parallax != null) _native.parallax.SetTrans();
            }
        }

        public Vector2 WorldSize => _native.GetDecorationWorldSize();

        public HitboxSettings GetHitboxSettings()
        {
            return new HitboxSettings
            {
                Mode = (HitboxMode)(int)_native.hitbox,
                TriggerType = (HitboxTriggerType)(int)_native.hitboxTriggerType,
                RepeatInterval = _native.hitboxRepeatInterval,
                EventTags = CopyStrings(_native.hitboxEventTags),
                DetectTarget = (HitboxDetectTarget)(int)_native.hitboxDetectTarget,
                TargetPlanet = (HitboxTargetPlanet)(int)_native.hitboxTargetPlanet,
                DecoTags = CopySet(_native.hitboxDecoTags),
                ColliderShape = (HitboxColliderShape)(int)_native.hitboxType,
                ColliderScale = _native.hitboxScale,
                ColliderOffset = _native.hitboxOffset,
                ColliderRotation = _native.hitboxRotation
            };
        }

        /// <summary>
        /// Applies all hitbox fields then invokes the native UpdateHitbox. Only scrVisualDecoration
        /// implements the actual collider rebuild in r150; other subclasses expose the base fields
        /// but their native UpdateHitbox is a no-op.
        /// </summary>
        public void SetHitboxSettings(HitboxSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _native.hitbox = (global::HitboxType)(int)settings.Mode;
            _native.hitboxTriggerType = (global::HitboxTriggerType)(int)settings.TriggerType;
            _native.hitboxRepeatInterval = settings.RepeatInterval;
            _native.hitboxEventTags = new List<string>(settings.EventTags ?? Array.Empty<string>());
            _native.hitboxDetectTarget = (global::HitboxDetectTarget)(int)settings.DetectTarget;
            _native.hitboxTargetPlanet = (global::HitboxTargetPlanet)(int)settings.TargetPlanet;
            _native.hitboxDecoTags = new HashSet<string>(settings.DecoTags ?? Array.Empty<string>());
            _native.hitboxType = (global::Hitbox)(int)settings.ColliderShape;
            _native.hitboxScale = settings.ColliderScale;
            _native.hitboxOffset = settings.ColliderOffset;
            _native.hitboxRotation = settings.ColliderRotation;
            _native.UpdateHitbox();
        }

        public void SetVisible(bool visible) => _native.SetVisible(visible);
        public void SetDepth(int depth) => _native.SetDepth(depth);
        public void SetColliderEnabled(bool enabled) => _native.SetCollider(enabled);
        public void ShowSelectionBorders(bool show, bool white = true) => _native.ShowSelectionBorders(show, white);
        public void ShowHitboxBorders(bool show) => _native.ShowHitboxBorders(show);

        public void RefreshTransform()
        {
            _native.SetRotation(_native.rotAngle);
            _native.SetScale(_native.scaleVec);
            _native.UpdatePosition();
        }

        internal static string[] CopyStrings(List<string> source)
        {
            return source != null ? source.ToArray() : Array.Empty<string>();
        }

        private static string[] CopySet(HashSet<string> source)
        {
            if (source == null || source.Count == 0) return Array.Empty<string>();
            var result = new string[source.Count];
            source.CopyTo(result);
            return result;
        }

        private static DecorationKind KindOf(scrDecoration value)
        {
            if (value is scrVisualDecoration) return DecorationKind.Image;
            if (value is scrTextDecoration) return DecorationKind.Text;
            if (value is scrParticleDecoration) return DecorationKind.Particle;
            if (value is scrObjectDecoration) return DecorationKind.Object;
            if (value is scrPrefabDecoration) return DecorationKind.Prefab;
            return DecorationKind.Unknown;
        }
    }

    /// <summary>
    /// Live facade over one scrVisualDecoration. It exposes every AddDecoration visual field from
    /// r150. Values are native runtime units as documented on each property.
    /// </summary>
    public sealed class VisualDecorationView : DecorationView
    {
        internal VisualDecorationView(scrVisualDecoration native, int index) : base(native, index) { }

        public new scrVisualDecoration Native => (scrVisualDecoration)base.Native;
        public SpriteRenderer SpriteRenderer => Native.spriteRenderer;
        public MeshRenderer MeshRenderer => Native.meshRenderer;
        public SpriteMask SpriteMask => Native.spriteMask;
        public SpriteAlphaMask SpriteAlphaMask => Native.spriteAlphaMask;
        public Sprite Sprite => Native.spriteRenderer != null ? Native.spriteRenderer.sprite : null;
        public bool IsMask => Native.isMask();
        public string AlphaMaskTargetTag => Native.spriteAlphaMask != null ? Native.spriteAlphaMask.targetTag : "NO TAG";

        /// <summary>Composite SpriteRenderer color (color * opacity * floor opacity), as rendered by the SpriteRenderer path.</summary>
        public Color RendererColor => Native.spriteRenderer != null ? Native.spriteRenderer.color : Color.clear;

        public Vector2 TextureScaleMultiplier => Native.textureScaleMultiplier;
        public Vector2 CroppedPivotOffset => Native.croppedPivotOffset;
        public Vector2 SpriteUnscaledSize => Native.spriteUnscaledSize;

        public MaskingType MaskingType
        {
            get => (MaskingType)(int)HostVisualAccess.GetMaskingType(Native);
            set => Native.SetMaskingType((NativeMaskingType)(int)value);
        }

        /// <summary>
        /// Masking target tag. Empty input maps to native sentinel "NO TAG"; getter returns the live
        /// spriteAlphaMask.targetTag value used by r150's alpha-mask cache.
        /// </summary>
        public string MaskingTarget
        {
            get => Native.spriteAlphaMask != null ? Native.spriteAlphaMask.targetTag ?? "NO TAG" : "NO TAG";
            set => Native.SetMaskingTarget(string.IsNullOrEmpty(value) ? "NO TAG" : value);
        }

        public bool UseMaskingDepth
        {
            get => Native.spriteMask != null && Native.spriteMask.isCustomRangeActive;
            set => SetMaskingDepth(value, MaskingFrontDepth, MaskingBackDepth);
        }

        /// <summary>Derived from SpriteMask.frontSortingOrder using r150's -frontDepth+1 mapping.</summary>
        public int MaskingFrontDepth => Native.spriteMask != null ? 1 - Native.spriteMask.frontSortingOrder : 0;

        /// <summary>Derived from SpriteMask.backSortingOrder using r150's -backDepth mapping.</summary>
        public int MaskingBackDepth => Native.spriteMask != null ? -Native.spriteMask.backSortingOrder : 0;

        public void SetMaskingDepth(bool useCustomRange, int? frontDepth = null, int? backDepth = null)
        {
            Native.SetMaskingDepth(useCustomRange, frontDepth ?? MaskingFrontDepth, backDepth ?? MaskingBackDepth);
        }

        public DecorationBlendMode BlendMode
        {
            get => (DecorationBlendMode)(int)HostVisualAccess.GetBlendMode(Native);
            set => Native.SetBlendMode((NativeDecorationBlendMode)(int)value);
        }

        /// <summary>Live native repeatX/repeatY tiling (the AddDecoration JSON "tile" value).</summary>
        public Vector2 Tile
        {
            get => new Vector2(Native.repeatX, Native.repeatY);
            set => Native.SetTile(value);
        }

        public bool ImageSmoothing
        {
            get => Native.smoothing;
            set
            {
                Native.smoothing = value;
                var material = Native.spriteRenderer != null ? Native.spriteRenderer.material : null;
                if (material != null) RDUtils.SetPointSamplingVariant(material, !value);
            }
        }

        /// <summary>Replaces the rendered sprite and keeps the native SpriteMask/alpha mask sprite in sync.</summary>
        public void SetSprite(Sprite sprite) => Native.SetSprite(sprite);

        /// <summary>
        /// Sets the private-set auto-property used by the native editor drag gizmo. This is a
        /// deliberately isolated adapter over the r150 backing field; returns false if that r150
        /// layout is absent (e.g. a future game build), instead of claiming the value changed.
        /// </summary>
        public bool TrySetSpriteUnscaledSize(Vector2 size) => HostVisualAccess.TrySetUnscaledSize(Native, size);

        /// <summary>Sets the native editor selection collider. Returns false when no collider exists.</summary>
        public bool SetEditorCollider(Vector2 size, Vector2 offset)
        {
            if (Native.editorCollider == null) return false;
            Native.editorCollider.size = size;
            Native.editorCollider.offset = offset;
            return true;
        }

        public bool SetEditorColliderEnabled(bool enabled)
        {
            if (Native.editorCollider == null) return false;
            Native.editorCollider.gameObject.SetActive(enabled);
            Native.editorCollider.enabled = enabled;
            return true;
        }
    }

    /// <summary>One sampled particle in raw ParticleSystem simulation-space coordinates.</summary>
    public struct ParticleSample
    {
        public Vector3 Position;
        public Vector3 Velocity;
        public Vector3 Size3D;
        public Vector3 Rotation3D;
        public Color32 Color;
        public float StartLifetime;
        public float RemainingLifetime;
        public float StartSize;
        public uint RandomSeed;
    }

    /// <summary>Immutable-ish snapshot of one native ParticleSystem at the moment of reading.</summary>
    public sealed class ParticleSnapshot
    {
        public int TotalParticleCount { get; internal set; }
        public ParticleSystemSimulationSpace SimulationSpace { get; internal set; }
        public ParticleSystemScalingMode ScalingMode { get; internal set; }
        public ParticleSample[] Particles { get; internal set; } = Array.Empty<ParticleSample>();

        public static ParticleSnapshot Empty => new ParticleSnapshot();
    }

    /// <summary>Live facade over one scrParticleDecoration (AddParticle).</summary>
    public sealed class ParticleDecorationView : DecorationView
    {
        internal ParticleDecorationView(scrParticleDecoration native, int index) : base(native, index) { }

        public new scrParticleDecoration Native => (scrParticleDecoration)base.Native;
        public ParticleSystem ParticleSystem => Native.particleSystem;
        public ParticleSystemRenderer ParticleRenderer => Native.particleRenderer;
        public bool IsPreview => Native.isPreview;
        public bool AutoPlay => Native.autoPlay;
        public bool AtStart => Native.atStart;
        public float SimulationSpeed => Native.simulationSpeed;
        public Vector2 ShapeScale => Native.scale;
        public ParticleSystem.MinMaxGradient StartColor => Native.colorGradient;

        /// <summary>
        /// Maps the live ParticleSystemRenderer.maskInteraction. Native scrParticleDecoration's
        /// MaskingType.Mask branch is empty, so a particle never actually becomes a SpriteMask.
        /// </summary>
        public MaskingType MaskingType
        {
            get
            {
                var renderer = ParticleRenderer;
                if (renderer == null) return MaskingType.None;
                switch (renderer.maskInteraction)
                {
                    case SpriteMaskInteraction.VisibleInsideMask: return MaskingType.VisibleInsideMask;
                    case SpriteMaskInteraction.VisibleOutsideMask: return MaskingType.VisibleOutsideMask;
                    default: return MaskingType.None;
                }
            }
            set
            {
                if (ParticleRenderer == null) return;
                Native.SetMaskingType((NativeMaskingType)(int)value);
            }
        }

        public void Play(bool withChildren = false)
        {
            if (Native.particleSystem != null) Native.particleSystem.Play(withChildren);
        }

        public void Pause()
        {
            if (Native.particleSystem != null) Native.particleSystem.Pause();
        }

        public void Stop(bool withChildren = false)
        {
            if (Native.particleSystem != null)
                Native.particleSystem.Stop(withChildren, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        public void Clear()
        {
            if (Native.particleSystem != null) Native.particleSystem.Clear();
        }

        /// <summary>Re-applies every AddParticle field from the source row and restarts at time zero.</summary>
        public bool Restart()
        {
            if (Native.particleSystem == null || Native.sourceLevelEvent == null) return false;
            Native.ResetParticle(Native.sourceLevelEvent, true);
            return true;
        }

        public ParticleSnapshot ReadSnapshot(int maxParticles = 256)
        {
            var ps = Native.particleSystem;
            if (ps == null) return ParticleSnapshot.Empty;
            return ParticleHostImpl.ReadSnapshot(ps, maxParticles);
        }
    }

    /// <summary>Live facade over one scrTextDecoration (AddText).</summary>
    public sealed class TextDecorationView : DecorationView
    {
        internal TextDecorationView(scrTextDecoration native, int index) : base(native, index) { }

        public new scrTextDecoration Native => (scrTextDecoration)base.Native;
        public Text Text => Native.text;
        public Canvas Canvas => Native.canvas;

        public string Value
        {
            get => Native.text != null ? Native.text.text : string.Empty;
            set
            {
                if (Native.text != null) Native.SetText(value ?? string.Empty);
            }
        }

        public TextFont Font
        {
            get
            {
                try
                {
                    if (Native.text != null && scrTextDecoration.nameToFont != null)
                    {
                        foreach (var pair in scrTextDecoration.nameToFont)
                        {
                            if (pair.Value == Native.text.font && Enum.TryParse(pair.Key.ToString(), out TextFont result))
                                return result;
                        }
                    }
                }
                catch { }
                return TextFont.Default;
            }
            set
            {
                try { Native.SetFont((global::FontName)Enum.Parse(typeof(global::FontName), value.ToString())); }
                catch { }
            }
        }
    }

    /// <summary>Live facade over scrPrefabDecoration. In r150 this native class has no visual setters:
    /// SetVisible/SetDepth/ApplyColor/SetTile are intentionally empty and GetAlpha returns 1.
    /// Custom charts only instantiate it in the Unity Editor/official-level branch.</summary>
    public sealed class PrefabDecorationView : DecorationView
    {
        internal PrefabDecorationView(scrPrefabDecoration native, int index) : base(native, index) { }

        public new scrPrefabDecoration Native => (scrPrefabDecoration)base.Native;
        public string PrefabType => Native.prefabType.ToString();
    }

    /// <summary>Live facade over scrObjectDecoration (AddObject).</summary>
    public sealed class ObjectDecorationView : DecorationView
    {
        internal ObjectDecorationView(scrObjectDecoration native, int index) : base(native, index) { }

        public new scrObjectDecoration Native => (scrObjectDecoration)base.Native;
        public string ObjectType => Native.objectType.ToString();
        public PlanetRenderer PlanetRenderer => Native.planetRenderer;
        public scrFloor Floor => Native.floor;
        public PlayerBubble Bubble => Native.bubble;
        public GameObject PlanetObject => Native.planetObject;
        public GameObject FloorObject => Native.floorObject;
        public GameObject BubbleObject => Native.bubbleObject;
    }

    internal static class HostVisualAccess
    {
        private static readonly FieldInfo MaskingTypeField =
            typeof(scrVisualDecoration).GetField("maskingType", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BlendModeField =
            typeof(scrVisualDecoration).GetField("blendMode", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo UnscaledBackingField =
            typeof(scrVisualDecoration).GetField("<spriteUnscaledSize>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly System.Reflection.PropertyInfo UnscaledProperty =
            typeof(scrVisualDecoration).GetProperty("spriteUnscaledSize", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        internal static NativeMaskingType GetMaskingType(scrVisualDecoration visual)
        {
            if (visual == null) return NativeMaskingType.None;
            try
            {
                if (MaskingTypeField != null) return (NativeMaskingType)MaskingTypeField.GetValue(visual);
            }
            catch { }
            try
            {
                if (visual.sourceLevelEvent != null) return (NativeMaskingType)visual.sourceLevelEvent["maskingType"];
            }
            catch { }
            return NativeMaskingType.None;
        }

        internal static NativeDecorationBlendMode GetBlendMode(scrVisualDecoration visual)
        {
            if (visual == null) return NativeDecorationBlendMode.None;
            try
            {
                if (BlendModeField != null) return (NativeDecorationBlendMode)BlendModeField.GetValue(visual);
            }
            catch { }
            try
            {
                if (visual.sourceLevelEvent != null) return (NativeDecorationBlendMode)visual.sourceLevelEvent["blendMode"];
            }
            catch { }
            return NativeDecorationBlendMode.None;
        }

        internal static bool TrySetUnscaledSize(scrVisualDecoration visual, Vector2 size)
        {
            if (visual == null) return false;
            try
            {
                if (UnscaledBackingField != null)
                {
                    UnscaledBackingField.SetValue(visual, size);
                    return true;
                }
                var setter = UnscaledProperty != null ? UnscaledProperty.GetSetMethod(true) : null;
                if (setter != null)
                {
                    setter.Invoke(visual, new object[] { size });
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
