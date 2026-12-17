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
        public int Combo { get; }
        public int MaxCombo { get; }
        /// <summary>Live score when exposed by the host, or null when unavailable.</summary>
        public int? Score { get; }
        public double Accuracy { get; }
        public double XAccuracy { get; }
        public int MissCount { get; }
        public int OverloadCount { get; }
        public bool AutoPlay { get; }
        public float SpeedTrial { get; }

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
            Score = score;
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
        Hit = 0,
        Miss = 1,
        Beat = 2,
        TileEnter = 3,
        Checkpoint = 4,
        Fail = 5,
        Clear = 6,
        Pause = 7,
        Resume = 8,
        Rewind = 9,
        KeyPress = 10
    }

    public readonly struct GameSignal
    {
        public GameSignalKind Kind { get; }
        public int Floor { get; }
        public double SongPositionSeconds { get; }
        public double Beat { get; }
        public string Detail { get; }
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
        double SongPositionSeconds { get; }
        double VisualSongPositionSeconds { get; }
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

    public interface IInputQuery
    {
        bool AnyKeyDown { get; }
        int PressedKeyCount { get; }
        bool IsKeyDown(KeyCode key);
        bool IsKeyHeld(KeyCode key);
    }

    public interface IGameSignals
    {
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
