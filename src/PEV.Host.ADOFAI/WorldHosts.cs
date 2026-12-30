using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PEV.Host.ADOFAI
{
    /// <summary>Live tile-size facts read from the current native scrController (never a hard-coded game constant).</summary>
    public interface ITileSizeQuery
    {
        bool IsAvailable { get; }

        /// <summary>scrController.tileSize (baseFloorDimensions.x * 2), or 1.5 when no controller exists.</summary>
        float TileSize { get; }

        /// <summary>scrController.baseFloorDimensions for the current tile shape.</summary>
        Vector2 BaseFloorDimensions { get; }
    }

    /// <summary>Native track-floor enumeration and floor view lookup.</summary>
    public interface IFloorHost
    {
        int Count { get; }
        IReadOnlyList<FloorView> All { get; }
        bool TryGet(int index, out FloorView view);
        bool TryGetBySeqId(int seqId, out FloorView view);
    }

    /// <summary>
    /// Live facade over one scrFloor. It exposes track geometry, timing, appearance renderers and
    /// the safe native appearance setters; raw Native remains available for less common members.
    /// </summary>
    public sealed class FloorView
    {
        internal FloorView(scrFloor native, int index)
        {
            Native = native ?? throw new ArgumentNullException(nameof(native));
            Index = index;
        }

        public scrFloor Native { get; }
        public int Index { get; }
        public int SeqId => Native.seqID;
        public GameObject GameObject => Native.gameObject;
        public Transform Transform => Native.transform;
        public int PreviousSeqId => Native.prevfloor != null ? Native.prevfloor.seqID : -1;
        public int NextSeqId => Native.nextfloor != null ? Native.nextfloor.seqID : -1;

        public Vector3 StartPosition => Native.startPos;
        public Vector3 StartRotation => Native.startRot;
        public Vector3 StartScale => Native.startScale;
        public Vector3 StartScaleVector => Native.startScale;
        public Vector3 OffsetPosition => Native.offsetPos;
        public Vector3 WorldPosition => Native.transform.position;
        public Vector3 WorldRotation => Native.transform.eulerAngles;
        public Vector3 WorldScale => Native.transform.lossyScale;

        public float Speed => Native.speed;
        public bool IsClockwise => !Native.isCCW;
        public int TapsNeeded => Native.tapsNeeded;
        public int TapsSoFar => Native.tapsSoFar;
        public bool IsLandable => Native.isLandable;
        public bool IsMidspin => Native.midSpin;
        public bool IsFake => Native.isFake;
        public bool IsSafe => Native.isSafe;
        public bool IsUnstable => Native.unstable;
        public bool Turnaround => Native.turnaround;
        public int HoldLength => Native.holdLength;
        public int NumPlanets => Native.numPlanets;
        public float RadiusScale => Native.radiusScale;
        public float LengthMultiply => Native.lengthMult;
        public float WidthMultiply => Native.widthMult;
        public float RotateCamera => Native.rotatecamera;
        public float RotationOffset => Native.rotationOffset;

        public double EntryAngle => Native.entryangle;
        public double ExitAngle => Native.exitangle;
        public double AngleLength => Native.angleLength;
        public double EntryBeat => Native.entryBeat;
        public double EntryTime => Native.entryTime;
        public double EntryTimePitchAdjusted => Native.entryTimePitchAdj;

        /// <summary>Base chart BPM times this floor's speed multiplier (same convention as the core chart query).</summary>
        public float Bpm
        {
            get
            {
                float baseBpm;
                try { baseBpm = scnGame.instance != null && scnGame.instance.levelData != null ? scnGame.instance.levelData.bpm : 100f; }
                catch { baseBpm = 100f; }
                if (baseBpm <= 0f)
                {
                    try { baseBpm = scrConductor.instance != null ? scrConductor.instance.bpm : 100f; }
                    catch { baseBpm = 100f; }
                }
                return baseBpm * (Native.speed > 0f ? Native.speed : 1f);
            }
        }

        public FloorRenderer Renderer => Native.floorRenderer;
        public SpriteRenderer LegacySpriteRenderer => Native.legacyFloorSpriteRenderer;
        public SpriteRenderer IconSprite => Native.iconsprite;
        public SpriteRenderer OutlineSprite => Native.outlineSprite;
        public SpriteRenderer TopGlow => Native.topGlow;
        public SpriteRenderer BottomGlow => Native.bottomGlow;

        public Color Color
        {
            get => Native.floorRenderer != null ? Native.floorRenderer.color : Color.white;
            set => Native.SetColor(value);
        }

        public float Opacity
        {
            get => Native.opacity;
            set => Native.SetOpacity(value);
        }

        public int SortingOrder
        {
            get => Native.floorRenderer != null ? Native.floorRenderer.sortingOrder : 0;
            set => Native.SetSortingOrder(value);
        }

        /// <summary>
        /// Gets/sets the enabled state of the floor's visual renderers (main, icon, outline, glows).
        /// This is a renderer visibility control only; it does not deactivate gameplay/collider state.
        /// </summary>
        public bool RenderersEnabled
        {
            get => Native.floorRenderer != null && Native.floorRenderer.renderer != null && Native.floorRenderer.renderer.enabled;
            set
            {
                var main = Native.floorRenderer != null ? Native.floorRenderer.renderer : null;
                if (main != null) main.enabled = value;
                SetRendererEnabled(Native.legacyFloorSpriteRenderer, value);
                SetRendererEnabled(Native.iconsprite, value);
                SetRendererEnabled(Native.outlineSprite, value);
                SetRendererEnabled(Native.topGlow, value);
                SetRendererEnabled(Native.bottomGlow, value);
            }
        }

        public void SetColor(Color color) => Native.SetColor(color);
        public void SetTileColor(Color color) => Native.SetTileColor(color);
        public void SetOpacity(float opacity) => Native.SetOpacity(opacity);
        public void SetSortingOrder(int order) => Native.SetSortingOrder(order);
        public void SetRotation(float angle) => Native.SetRotation(angle);
        public void ToggleCollider(bool enabled) => Native.ToggleCollider(enabled);
        public void UpdateIconSprite(bool resetToDefault = true) => Native.UpdateIconSprite(resetToDefault);

        private static void SetRendererEnabled(Renderer renderer, bool enabled)
        {
            if (renderer != null) renderer.enabled = enabled;
        }
    }

    internal sealed class FloorHostImpl : IFloorHost
    {
        public int Count
        {
            get
            {
                var list = CurrentList();
                return list != null ? list.Count : 0;
            }
        }

        public IReadOnlyList<FloorView> All
        {
            get
            {
                var list = CurrentList();
                if (list == null || list.Count == 0) return Array.Empty<FloorView>();
                var result = new FloorView[list.Count];
                for (int i = 0; i < list.Count; i++)
                    result[i] = list[i] != null ? new FloorView(list[i], i) : null;
                return result;
            }
        }

        public bool TryGet(int index, out FloorView view)
        {
            var list = CurrentList();
            if (list == null || index < 0 || index >= list.Count || list[index] == null)
            {
                view = null;
                return false;
            }
            view = new FloorView(list[index], index);
            return true;
        }

        public bool TryGetBySeqId(int seqId, out FloorView view)
        {
            view = null;
            var list = CurrentList();
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].seqID == seqId)
                {
                    view = new FloorView(list[i], i);
                    return true;
                }
            }
            return false;
        }

        private static List<scrFloor> CurrentList()
        {
            try
            {
                var maker = scrLevelMaker.instance;
                return maker != null ? maker.listFloors : null;
            }
            catch { return null; }
        }
    }

    /// <summary>Planet enumeration: All includes reusable/dormant planets, Active is the current planetList.</summary>
    public interface IPlanetHost
    {
        IReadOnlyList<PlanetView> All { get; }
        IReadOnlyList<PlanetView> Active { get; }
        PlanetView Chosen { get; }
        bool TryGet(GameObject owner, out PlanetView view);
        bool TryGetByIndex(int index, out PlanetView view);
    }

    /// <summary>Live facade over one scrPlanet and its PlanetRenderer.</summary>
    public sealed class PlanetView
    {
        internal PlanetView(scrPlanet native, int index)
        {
            Native = native ?? throw new ArgumentNullException(nameof(native));
            Index = index;
        }

        public scrPlanet Native { get; }
        public int Index { get; }
        public int NativePlanetIndex => Native.planetIndex;
        public GameObject GameObject => Native.gameObject;
        public Transform Transform => Native.transform;
        public PlanetRenderer Renderer => Native.planetRenderer;

        public bool IsChosen => Native.isChosen;
        public bool IsExtra => Native.isExtra;
        public bool IsRed => Native.isRed;
        public bool IsDead => Native.dead;
        public bool IsHittable => Native.hittable;
        public bool ShouldPrint => Native.shouldPrint;
        public bool OnlyRing => Native.onlyRing;
        public bool DummyPlanets => Native.dummyPlanets;
        public bool IsActiveInHierarchy => GameObject != null && GameObject.activeInHierarchy;

        public double Angle => Native.angle;
        public double VisualAngle => Native.visualAngle;
        public double TargetExitAngle => Native.targetExitAngle;
        public float CosmeticAngle => Native.cosmeticAngle;
        public float CosmeticRadius => Native.cosmeticRadius;
        public float PlanetScale => Native.planetScale;
        public Vector3 WorldPosition => Native.transform.position;
        public int CurrentFloorSeqId => Native.currfloor != null ? Native.currfloor.seqID : -1;
        public int NextPlanetIndex => Native.next != null ? Native.next.planetIndex : -1;
        public int PreviousPlanetIndex => Native.prev != null ? Native.prev.planetIndex : -1;

        public Color PlanetColor => Renderer != null ? Renderer.GetPlanetColor() : Color.clear;
        public Color TailColor => Renderer != null ? Renderer.GetTailColor() : Color.clear;

        public LineRenderer Ring => Renderer != null ? Renderer.ring : null;
        public ParticleSystem CoreParticles => Renderer != null ? Renderer.coreParticles : null;
        public ParticleSystem TailParticles => Renderer != null ? Renderer.tailParticles : null;
        public ParticleSystem Sparks => Renderer != null ? Renderer.sparks : null;
        public ParticleSystem DeathExplosion => Renderer != null ? Renderer.deathExplosion : null;
        public SpriteRenderer Glow => Renderer != null ? Renderer.glow : null;
        public SpriteRenderer FaceSprite => Renderer != null ? Renderer.faceSprite : null;
        public SpriteRenderer FaceDetails => Renderer != null ? Renderer.faceDetails : null;

        public void SetPlanetColor(Color color) { if (Renderer != null) Renderer.SetPlanetColor(color); }
        public void SetTailColor(Color color) { if (Renderer != null) Renderer.SetTailColor(color); }
        public void SetCoreColor(Color color) { if (Renderer != null) Renderer.SetCoreColor(color); }
        public void SetExplosionColor(Color color, Color secondary = default(Color))
        {
            if (Renderer != null) Renderer.SetExplosionColor(color, secondary);
        }
        public void SetLayer(string layer) { if (Renderer != null) Renderer.SetLayer(layer); }
        public void SetRainbow(bool enabled) { if (Renderer != null) Renderer.SetRainbow(enabled); }
        public void SetEmojiMode(bool enabled) { if (Renderer != null) Renderer.SetEmojiMode(enabled); }
        public void PlayParticles() { if (Renderer != null) Renderer.PlayParticles(); }
        public void StopParticles() { if (Renderer != null) Renderer.StopParticles(); }
        public void ClearParticles() { if (Renderer != null) Renderer.ClearParticles(); }
        public void DisableParticles() { if (Renderer != null) Renderer.DisableParticles(); }
    }

    internal sealed class PlanetHostImpl : IPlanetHost
    {
        public IReadOnlyList<PlanetView> All => Wrap(CurrentSystem()?.allPlanets);
        public IReadOnlyList<PlanetView> Active => Wrap(CurrentSystem()?.planetList);
        public PlanetView Chosen
        {
            get
            {
                var system = CurrentSystem();
                return system != null && system.chosenPlanet != null ? new PlanetView(system.chosenPlanet, -1) : null;
            }
        }

        public bool TryGet(GameObject owner, out PlanetView view)
        {
            view = null;
            if (owner == null) return false;
            var all = CurrentSystem()?.allPlanets;
            if (all == null) return false;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null && ReferenceEquals(all[i].gameObject, owner))
                {
                    view = new PlanetView(all[i], i);
                    return true;
                }
            }
            return false;
        }

        public bool TryGetByIndex(int index, out PlanetView view)
        {
            view = null;
            var all = CurrentSystem()?.allPlanets;
            if (all == null || index < 0 || index >= all.Count || all[index] == null) return false;
            view = new PlanetView(all[index], index);
            return true;
        }

        private static PlanetarySystem CurrentSystem()
        {
            try
            {
                var controller = scrController.instance;
                return controller != null ? controller.planetarySystem : null;
            }
            catch { return null; }
        }

        private static IReadOnlyList<PlanetView> Wrap(List<scrPlanet> list)
        {
            if (list == null || list.Count == 0) return Array.Empty<PlanetView>();
            var result = new PlanetView[list.Count];
            for (int i = 0; i < list.Count; i++)
                result[i] = list[i] != null ? new PlanetView(list[i], i) : null;
            return result;
        }
    }

    /// <summary>Controller read/control surface supplementing the core's pure gameplay query contracts.</summary>
    public interface IControllerHost : ITileSizeQuery
    {
        scrController Native { get; }
        bool DisableV15Features { get; set; }
        bool IsPaused { get; set; }
        bool GameWorld { get; }
        string StateName { get; }
        int CurrentFloorId { get; }
        string LevelName { get; }
        bool IsEditingLevel { get; }
        bool IsLevelEditor { get; }
    }

    internal sealed class ControllerHostImpl : IControllerHost
    {
        public scrController Native
        {
            get
            {
                try { return scrController.instance; }
                catch { return null; }
            }
        }

        public bool IsAvailable => Native != null;
        public float TileSize => Native != null ? Native.tileSize : 1.5f;
        public Vector2 BaseFloorDimensions => Native != null ? Native.baseFloorDimensions : new Vector2(0.75f, 0.4125f);

        public bool DisableV15Features
        {
            get => Native != null && Native.disableV15Features;
            set { if (Native != null) Native.disableV15Features = value; }
        }

        public bool IsPaused
        {
            get => Native != null && Native.paused;
            set { if (Native != null) Native.paused = value; }
        }

        public bool GameWorld => Native != null && Native.gameworld;
        public string StateName => Native != null ? Native.currentState.ToString() : "Unavailable";
        public int CurrentFloorId => Native != null ? Native.currentSeqID : -1;
        public string LevelName => Native != null ? Native.levelName ?? string.Empty : string.Empty;
        public bool IsEditingLevel => ADOBase.isEditingLevel;
        public bool IsLevelEditor => ADOBase.isLevelEditor;
    }

    /// <summary>Read-only conductor clock facts; song time conventions match ADOFAI's songposition_minusi/minusv.</summary>
    public interface IConductorHost
    {
        bool IsAvailable { get; }
        scrConductor Native { get; }
        double SongPositionSeconds { get; }
        double VisualSongPositionSeconds { get; }
        double DspTimeSong { get; }
        double DspTimeSongPosZero { get; }
        double AddOffsetSeconds { get; }
        float Bpm { get; }
        int BeatNumber { get; }
        int BarNumber { get; }
        float Pitch { get; }
        bool HasSongStarted { get; }
        bool IsPaused { get; }
        float InputCalibrationSeconds { get; }
        float VisualCalibrationSeconds { get; }
        AudioSource Song { get; }
    }

    internal sealed class ConductorHostImpl : IConductorHost
    {
        public scrConductor Native
        {
            get
            {
                try { return scrConductor.instance; }
                catch { return null; }
            }
        }

        public bool IsAvailable => Native != null;
        public double SongPositionSeconds => Native != null ? Native.songposition_minusi : 0.0;
        public double VisualSongPositionSeconds => Native != null ? Native.songposition_minusv : 0.0;
        public double DspTimeSong => Native != null ? Native.dspTimeSong : 0.0;
        public double DspTimeSongPosZero => Native != null ? Native.dspTimeSongPosZero : 0.0;
        public double AddOffsetSeconds => Native != null ? Native.addoffset : 0.0;
        public float Bpm => Native != null ? Native.bpm : 0f;
        public int BeatNumber => Native != null ? Native.beatNumber : 0;
        public int BarNumber => Native != null ? Native.barNumber : 0;
        public float Pitch => Native != null && Native.song != null ? Native.song.pitch : 1f;
        public bool HasSongStarted => Native != null && Native.hasSongStarted;
        public bool IsPaused => scrController.instance != null && scrController.instance.paused;
        public float InputCalibrationSeconds => scrConductor.calibration_i;
        public float VisualCalibrationSeconds => scrConductor.calibration_v;
        public AudioSource Song => Native != null ? Native.song : null;
    }

    /// <summary>
    /// Camera facade: exposes the native camera objects and forwards scrCamera's own setter methods.
    /// It does not replace the core's arbitration surface; use core camera passes when composing
    /// with other events.
    /// </summary>
    public interface ICameraHost
    {
        bool IsAvailable { get; }
        scrCamera Native { get; }
        Camera MainCamera { get; }
        Camera UiCamera { get; }
        Camera BackgroundCamera { get; }
        Camera StaticBackgroundCamera { get; }
        Camera OverlayCamera { get; }
        Camera PausePlanetsCamera { get; }

        float OrthographicSize { get; set; }
        Vector2 Position { get; set; }
        Color BackgroundColor { get; set; }
        bool FollowMode { get; set; }
        bool IsPulsingOnHit { get; set; }
        bool IsSizeTweening { get; set; }
        bool IsMoveTweening { get; set; }
        bool IsZoomingOut { get; }
        float CameraSpeed { get; set; }

        void SetPosition(Vector2 position);
        void SetSizeInstant(float size);
        void SetSizeSmooth(float size, float duration = -999f);
        void SetSizeLerp(float from, float to, float duration);
        void SetNewSizeNormal(float size, bool smooth);
        void RotateSmooth(float angle);
        void SetRotationLerp(float from, float to, float duration);
        void Refocus(Transform target);
        void Refocus(Vector2 destination);
        void SetToFreeMode();
        void SetXOffset(float offsetX);
        void SetYOffset(float offsetY);
        void SetHoldOffset(Vector2 offset);
        void FlashPlus(float duration = 0.4f, Color? startColor = null, Color? endColor = null, bool foreground = true);
        void Pulse();
        void ZoomOut();
        void SetCustomFrameRate(bool enable, float frame = 0f);
    }

    internal sealed class CameraHostImpl : ICameraHost
    {
        public scrCamera Native
        {
            get
            {
                try { return scrCamera.instance; }
                catch { return null; }
            }
        }

        public bool IsAvailable => Native != null;
        public Camera MainCamera => Native != null && Native.camobj != null ? Native.camobj : Camera.main;
        public Camera UiCamera
        {
            get
            {
                var cameras = Camera.allCameras;
                for (int i = 0; i < cameras.Length; i++)
                {
                    var camera = cameras[i];
                    if (camera != null && camera.isActiveAndEnabled &&
                        camera.name.IndexOf("UI", StringComparison.OrdinalIgnoreCase) >= 0)
                        return camera;
                }
                return null;
            }
        }
        public Camera BackgroundCamera => Native != null ? Native.BGcam : null;
        public Camera StaticBackgroundCamera => Native != null ? Native.Bgcamstatic : null;
        public Camera OverlayCamera => Native != null ? Native.Overlaycam : null;
        public Camera PausePlanetsCamera => Native != null ? Native.PausePlanetsCam : null;

        public float OrthographicSize
        {
            get => Native != null && Native.camobj != null ? Native.camobj.orthographicSize : 5f;
            set => SetSizeInstant(value);
        }

        public Vector2 Position
        {
            get
            {
                var camera = Native != null ? Native.camobj : null;
                return camera != null ? new Vector2(camera.transform.position.x, camera.transform.position.y) : Vector2.zero;
            }
            set => SetPosition(value);
        }

        public Color BackgroundColor
        {
            get => Native != null && Native.camobj != null ? Native.camobj.backgroundColor : Color.clear;
            set { if (Native != null && Native.camobj != null) Native.camobj.backgroundColor = value; }
        }

        public bool FollowMode
        {
            get => Native != null && Native.followMode;
            set { if (Native != null) Native.followMode = value; }
        }

        public bool IsPulsingOnHit
        {
            get => Native != null && Native.isPulsingOnHit;
            set { if (Native != null) Native.isPulsingOnHit = value; }
        }

        public bool IsSizeTweening
        {
            get => Native != null && Native.isSizeTweening;
            set { if (Native != null) Native.isSizeTweening = value; }
        }

        public bool IsMoveTweening
        {
            get => Native != null && Native.isMoveTweening;
            set { if (Native != null) Native.isMoveTweening = value; }
        }

        public bool IsZoomingOut => Native != null && Native.isZoomingOut;

        public float CameraSpeed
        {
            get => Native != null ? Native.camspeed : 0f;
            set { if (Native != null) Native.camspeed = value; }
        }

        public void SetPosition(Vector2 position) { if (Native != null) Native.SetPosition(position); }
        public void SetSizeInstant(float size) { if (Native != null) Native.setCamSizeInstant(size); }
        public void SetSizeSmooth(float size, float duration = -999f) { if (Native != null) Native.setCamSizeSmooth(size, duration); }
        public void SetSizeLerp(float from, float to, float duration) { if (Native != null) Native.setCamSizeLerp(from, to, duration); }
        public void SetNewSizeNormal(float size, bool smooth) { if (Native != null) Native.setNewCamSizeNormal(size, smooth); }
        public void RotateSmooth(float angle) { if (Native != null) Native.RotateSmooth(angle); }
        public void SetRotationLerp(float from, float to, float duration) { if (Native != null) Native.SetRotAngleLerp(from, to, duration); }
        public void Refocus(Transform target) { if (Native != null && target != null) Native.Refocus(target); }
        public void Refocus(Vector2 destination) { if (Native != null) Native.Refocus(destination); }
        public void SetToFreeMode() { if (Native != null) Native.SetToFreeMode(); }
        public void SetXOffset(float offsetX) { if (Native != null) Native.SetXOffset(offsetX); }
        public void SetYOffset(float offsetY) { if (Native != null) Native.SetYOffset(offsetY); }
        public void SetHoldOffset(Vector2 offset) { if (Native != null) Native.SetHoldOffset(offset); }
        public void FlashPlus(float duration = 0.4f, Color? startColor = null, Color? endColor = null, bool foreground = true)
        {
            if (Native != null) Native.FlashPlus(duration, startColor, endColor, foreground);
        }
        public void Pulse() { if (Native != null) Native.Pulse(); }
        public void ZoomOut() { if (Native != null) Native.ZoomOut(); }
        public void SetCustomFrameRate(bool enable, float frame = 0f) { if (Native != null) Native.SetCustomFrameRate(enable, frame); }
    }

    /// <summary>Stateless wrappers over scrMisc's pure angle/timing math (no game-state ownership).</summary>
    public interface IMiscHost
    {
        bool IsFloorHere(float x, float y);
        double GetAngleMoved(double entryAngle, double exitAngle, bool isClockwise);
        double GetTimeBetweenAngles(double entryAngle, double exitAngle, float speed, float bpm, bool isClockwise);
        double AngleToTime(double angle, double bpm);
        double BpmToCrotchet(double bpm);
        double Mod(double value, double modulus);
        double GetAcuteAngle(double a, double b);
        Vector3 VectorFromAngle(double angle, double radius);
        float Remap(float value, float fromMin, float fromMax, float toMin, float toMax);
    }

    internal sealed class MiscHostImpl : IMiscHost
    {
        public bool IsFloorHere(float x, float y) => scrMisc.IsFloorHere(x, y);
        public double GetAngleMoved(double entryAngle, double exitAngle, bool isClockwise) =>
            scrMisc.GetAngleMoved(entryAngle, exitAngle, isClockwise);
        public double GetTimeBetweenAngles(double entryAngle, double exitAngle, float speed, float bpm, bool isClockwise) =>
            scrMisc.GetTimeBetweenAngles(entryAngle, exitAngle, speed, bpm, isClockwise);
        public double AngleToTime(double angle, double bpm) => scrMisc.AngleToTime(angle, bpm);
        public double BpmToCrotchet(double bpm) => scrMisc.bpm2crotchet(bpm);
        public double Mod(double value, double modulus) => scrMisc.mod(value, modulus);
        public double GetAcuteAngle(double a, double b) => scrMisc.getAcuteAngle(a, b);
        public Vector3 VectorFromAngle(double angle, double radius) => scrMisc.getVectorFromAngle(angle, radius);
        public float Remap(float value, float fromMin, float fromMax, float toMin, float toMax) =>
            scrMisc.Remap(value, fromMin, fromMax, toMin, toMax);
    }
}
