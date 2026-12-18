using System;
using System.Collections.Generic;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Contracts.Game
{
    public readonly struct TileInfo
    {
        public int Floor { get; }
        public Vector3 Position { get; }
        public float EntryAngle { get; }
        public float ExitAngle { get; }
        public float Bpm { get; }
        public double TimeSeconds { get; }
        public bool IsMidspin { get; }
        public bool IsReversed { get; }

        public TileInfo(
            int floor,
            Vector3 position,
            float entryAngle,
            float exitAngle,
            float bpm,
            double timeSeconds,
            bool isMidspin,
            bool isReversed)
        {
            Floor = floor;
            Position = position;
            EntryAngle = entryAngle;
            ExitAngle = exitAngle;
            Bpm = bpm;
            TimeSeconds = timeSeconds;
            IsMidspin = isMidspin;
            IsReversed = isReversed;
        }
    }

    public readonly struct PlanetSnapshot
    {
        public int Index { get; }
        public Vector3 WorldPosition { get; }
        public Vector2 ViewportPosition { get; }
        public float Radius { get; }
        public bool IsAnchor { get; }

        public PlanetSnapshot(int index, Vector3 worldPosition, Vector2 viewportPosition, float radius, bool isAnchor)
        {
            Index = index;
            WorldPosition = worldPosition;
            ViewportPosition = viewportPosition;
            Radius = radius;
            IsAnchor = isAnchor;
        }
    }

    public readonly struct DecorationTransformInfo
    {
        public string Tag { get; }
        public EventUid Uid { get; }
        public Vector3 Position { get; }
        public Vector3 RotationEuler { get; }
        public Vector3 Scale { get; }
        public Vector3 LossyScale { get; }
        public Color Color { get; }
        /// <summary>Native decoration opacity in [0, 1], independent of the visibility switch.</summary>
        public float Opacity { get; }
        public int Depth { get; }
        public bool Visible { get; }

        public DecorationTransformInfo(
            string tag,
            EventUid uid,
            Vector3 position,
            Vector3 rotationEuler,
            Vector3 scale,
            Vector3 lossyScale,
            Color color,
            float opacity,
            int depth,
            bool visible)
        {
            Tag = tag ?? string.Empty;
            Uid = uid;
            Position = position;
            RotationEuler = rotationEuler;
            Scale = scale;
            LossyScale = lossyScale;
            Color = color;
            Opacity = opacity;
            Depth = depth;
            Visible = visible;
        }
    }

    public readonly struct PlayStatsSnapshot
    {
        public int CurrentFloor { get; }
        public int TotalFloors { get; }
        public float Progress { get; }
        /// <summary>Consecutive counted hits across all players this attempt; resets on miss, death or rewind.</summary>
        public int Combo { get; }
        public int MaxCombo { get; }
        /// <summary>v2.0 compatibility: zero if this host does not supply a score. Prefer LiveScore.</summary>
        public int Score => LiveScore.GetValueOrDefault();
        /// <summary>Live score when exposed by the host, or null when unavailable.</summary>
        public int? LiveScore { get; }
        public double Accuracy { get; }
        public double XAccuracy { get; }
        public int MissCount { get; }
        public int OverloadCount { get; }
        public bool AutoPlay { get; }
        public float SpeedTrial { get; }

        public PlayStatsSnapshot(int currentFloor, int totalFloors, float progress, int combo, int maxCombo,
            int score, double accuracy, double xAccuracy, int missCount, int overloadCount, bool autoPlay, float speedTrial)
            : this(currentFloor, totalFloors, progress, combo, maxCombo, (int?)score, accuracy, xAccuracy, missCount,
                overloadCount, autoPlay, speedTrial) { }

        public PlayStatsSnapshot(
            int currentFloor,
            int totalFloors,
            float progress,
            int combo,
            int maxCombo,
            int? score,
            double accuracy,
            double xAccuracy,
            int missCount,
            int overloadCount,
            bool autoPlay,
            float speedTrial)
        {
            CurrentFloor = currentFloor;
            TotalFloors = totalFloors;
            Progress = progress;
            Combo = combo;
            MaxCombo = maxCombo;
            LiveScore = score;
            Accuracy = accuracy;
            XAccuracy = xAccuracy;
            MissCount = missCount;
            OverloadCount = overloadCount;
            AutoPlay = autoPlay;
            SpeedTrial = speedTrial;
        }
    }

    public enum GameSignalKind
    {
        /// <summary>A counted player grade advanced a live player. TileEnter is separate.</summary>
        Hit = 0,
        /// <summary>A failed grade, including a NoFail advance; death is separately reported as Fail.</summary>
        Miss = 1,
        Beat = 2,
        TileEnter = 3,
        Checkpoint = 4,
        Fail = 5,
        Clear = 6,
        Pause = 7,
        Resume = 8,
        /// <summary>Floor is the resolved checkpoint tile (zero for a restart).</summary>
        Rewind = 9,
        /// <summary>Manual gameplay sample: queued Down or dispatched Up, not a judgment or a physical key id.</summary>
        KeyPress = 10
    }

    /// <summary>Aggregate observation across players; v2 does not correlate individual inputs and judgments.</summary>
    public readonly struct GameSignal
    {
        public GameSignalKind Kind { get; }
        public int Floor { get; }
        /// <summary>Input-calibrated song time at dispatch, in seconds.</summary>
        public double SongPositionSeconds { get; }
        public double Beat { get; }
        public string Detail { get; }
        /// <summary>Signed timing difference observed during this hit, or zero if unavailable.</summary>
        public double MarginSeconds { get; }

        public GameSignal(
            GameSignalKind kind,
            int floor,
            double songPositionSeconds,
            double beat,
            string detail = null,
            double marginSeconds = 0.0)
        {
            Kind = kind;
            Floor = floor;
            SongPositionSeconds = songPositionSeconds;
            Beat = beat;
            Detail = detail ?? string.Empty;
            MarginSeconds = marginSeconds;
        }
    }

    public interface IChartQuery
    {
        int TileCount { get; }
        float BaseBpm { get; }
        float SongOffsetMs { get; }
        bool TryGetTile(int floor, out TileInfo tile);
        double FloorToSeconds(int floor);
        double SecondsToBeats(double seconds, int referenceFloor = 0);
        double BeatsToSeconds(double beats, int referenceFloor = 0);
        int ResolveTargetFloor(int sourceFloor, string relativeTo, int offset);
    }

    public interface IConductorQuery
    {
        /// <summary>Input-calibrated conductor time (minusi), shared with IAudioHost and GameSignal.</summary>
        double SongPositionSeconds { get; }
        /// <summary>Visual-calibrated conductor time (minusv), used for drawing.</summary>
        double VisualSongPositionSeconds { get; }
        /// <summary>Unity audio DSP clock in seconds, independent of chart calibration.</summary>
        double DspTime { get; }
        double Beat { get; }
        float CurrentBpm { get; }
        float EffectivePitch { get; }
        bool HasSongStarted { get; }
        bool IsPaused { get; }
    }

    public interface IPlanetQuery
    {
        IReadOnlyList<PlanetSnapshot> GetPlanets();
    }

    public interface IPlayStateQuery
    {
        /// <summary>Unpaused gameplay, including in-chart FreeRoam. Does not imply input is accepted.</summary>
        bool IsPlaying { get; }
        bool IsPaused { get; }
        bool IsInEditor { get; }
        PlayStatsSnapshot GetStats();
    }

    public interface IDecorationQuery
    {
        bool TryGetByUid(EventUid uid, out DecorationTransformInfo info);
        IReadOnlyList<DecorationTransformInfo> FindByTag(string tag);
    }

    /// <summary>Raw Unity frame state across devices, independent of gameplay input filtering.</summary>
    public interface IInputQuery
    {
        bool AnyKeyDown { get; }
        /// <summary>Held logical keys, including mouse and any-joystick buttons; aliases count once.</summary>
        int PressedKeyCount { get; }
        bool IsKeyDown(KeyCode key);
        bool IsKeyHeld(KeyCode key);
    }

    public interface IGameSignals
    {
        /// <summary>v2.0 entry points. The host infers the owner from the current package callback.</summary>
        IDisposable Subscribe(GameSignalKind kind, Action<GameSignal> handler);
        IDisposable SubscribeAll(Action<GameSignal> handler);
        IDisposable Subscribe(string ownerId, GameSignalKind kind, Action<GameSignal> handler);
        IDisposable SubscribeAll(string ownerId, Action<GameSignal> handler);
    }

    public interface IGameMutator
    {
        bool TriggerNativeEvent(string eventTypeName, int floor, IReadOnlyDictionary<string, object> properties);
        bool SetDecorationTransform(string tag, Vector3? position = null, Vector3? rotation = null, Vector3? scale = null, float? opacity = null, bool? visible = null);
        bool SetDecorationTransformByUid(EventUid uid, Vector3? position = null, Vector3? rotation = null, Vector3? scale = null, float? opacity = null, bool? visible = null);
        IDisposable CreateHudText(string text, Vector2 normalizedPosition, int fontSize, Color color);
    }

    /// <summary>Mutable pre-judgment/post-judgment interception payload allowing events to inspect timing and override hit margin.</summary>
    public sealed class JudgmentRequest
    {
        public int Floor { get; }
        public double TimeDiffSeconds { get; }
        public bool IsAngleApproximation { get; }
        public float FloorBpm { get; }
        public float ConductorPitch { get; }
        /// <summary>Includes the control multiplier. A positive finite change recomputes the same native
        /// judgment with its original difficulty unless OverrideMargin is supplied.</summary>
        public double MarginScale { get; set; }
        public string NativeMargin { get; internal set; }
        public string OverrideMargin { get; set; }

        public JudgmentRequest(
            int floor,
            double timeDiffSeconds,
            float floorBpm,
            float conductorPitch,
            double marginScale,
            string nativeMargin,
            bool isAngleApproximation = false)
        {
            Floor = floor;
            TimeDiffSeconds = timeDiffSeconds;
            IsAngleApproximation = isAngleApproximation;
            FloorBpm = floorBpm;
            ConductorPitch = conductorPitch;
            MarginScale = marginScale;
            NativeMargin = nativeMargin ?? string.Empty;
        }
    }

    /// <summary>Priority-ordered pre/post judgment interceptor scoped by owner.</summary>
    public interface IJudgmentInterceptor
    {
        IDisposable Register(string ownerId, Action<JudgmentRequest> handler, int priority = 0);
    }

    public interface IChartCompiler
    {
        /// <summary>Injects a validated native ADOFAI event onto a tile before the level compiles its timeline.</summary>
        bool EmitNativeEvent(int floor, string eventTypeName, IReadOnlyDictionary<string, object> properties, out string error);
    }

    public interface IGameBridge
    {
        IChartQuery Chart { get; }
        IConductorQuery Clock { get; }
        IPlanetQuery Planets { get; }
        IPlayStateQuery PlayState { get; }
        IDecorationQuery Decorations { get; }
        IInputQuery Input { get; }
        IGameSignals Signals { get; }
        IJudgmentInterceptor Judgment { get; }
        IGameMutator Mutator { get; }
    }
}
