using System;
using System.Collections.Generic;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;

namespace PEV.Contracts.Lifecycle
{
    /// <summary>Root service container passed to every initialized native .event module.</summary>
    public interface ICoreServices
    {
        string CoreVersion { get; }
        int ContractVersion { get; }
        string HostGameVersion { get; }
        IReadOnlyCollection<string> Capabilities { get; }
        bool HasCapability(string capabilityName);

        /// <summary>Queries an optional service provided by this host. Not a package-to-package registry.</summary>
        bool TryGetExtension<T>(out T extension) where T : class;

        IGameBridge Game { get; }
        IDecorationVisualHost DecorationVisuals { get; }
        ICameraPassHost CameraPasses { get; }
        ICameraArbitrator CameraArbitrator { get; }
        IAudioHost Audio { get; }
        IOverlayHost Overlays { get; }
        IControlArbitrator Controls { get; }
        IEditorHost Editor { get; }
    }

    /// <summary>Metadata about the current live gameplay/playtest or compile-only session.</summary>
    public interface IRuntimeSession
    {
        /// <summary>Unique per-runtime-instance resource owner token. Pass this to host APIs so disposal/fault rollback is strictly scoped to this runtime instance.</summary>
        string ResourceOwnerId { get; }
        bool IsCompileOnly { get; }
        bool IsEditorPlaytest { get; }
        int StartFloor { get; }
        IReadOnlyList<IParamSnapshot> PackageInstances { get; }
    }

    public readonly struct FrameContext
    {
        public double SongPositionSeconds { get; }
        public double DspTime { get; }
        public double Beat { get; }
        public float DeltaTime { get; }
        public float UnscaledDeltaTime { get; }
        public int CurrentFloor { get; }
        public float EffectiveBpm { get; }
        public float EffectivePitch { get; }
        public bool IsPaused { get; }

        public FrameContext(
            double songPositionSeconds,
            double dspTime,
            double beat,
            float deltaTime,
            float unscaledDeltaTime,
            int currentFloor,
            float effectiveBpm,
            float effectivePitch,
            bool isPaused)
        {
            SongPositionSeconds = songPositionSeconds;
            DspTime = dspTime;
            Beat = beat;
            DeltaTime = deltaTime;
            UnscaledDeltaTime = unscaledDeltaTime;
            CurrentFloor = currentFloor;
            EffectiveBpm = effectiveBpm;
            EffectivePitch = effectivePitch;
            IsPaused = isPaused;
        }
    }

    public readonly struct TriggerContext
    {
        public int Floor { get; }
        public double SongPositionSeconds { get; }
        public double TriggerTimeSeconds { get; }
        public double Beat { get; }
        public float EffectiveBpm { get; }
        public float EffectivePitch { get; }
        public bool IsStartReplay { get; }

        public TriggerContext(
            int floor,
            double songPositionSeconds,
            double triggerTimeSeconds,
            double beat,
            float effectiveBpm,
            float effectivePitch,
            bool isStartReplay)
        {
            Floor = floor;
            SongPositionSeconds = songPositionSeconds;
            TriggerTimeSeconds = triggerTimeSeconds;
            Beat = beat;
            EffectiveBpm = effectiveBpm;
            EffectivePitch = effectivePitch;
            IsStartReplay = isStartReplay;
        }
    }

    public enum RewindReason
    {
        ExitPlayMode = 0,
        Restart = 1,
        CheckpointRewind = 2
    }

    public readonly struct RewindContext
    {
        public int TargetFloor { get; }
        public bool IsRestart { get; }
        public RewindReason Reason { get; }

        public RewindContext(int targetFloor, bool isRestart) : this(targetFloor, isRestart, null) { }

        public RewindContext(int targetFloor, bool isRestart, RewindReason? reason)
        {
            TargetFloor = targetFloor;
            IsRestart = isRestart;
            Reason = reason ?? (isRestart ? RewindReason.Restart : RewindReason.ExitPlayMode);
        }
    }

    /// <summary>Per-play-session runtime instance created by an IPevEventModule.</summary>
    public interface IEventRuntime : IDisposable
    {
        void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances);
        void OnSessionStart(IReadOnlyList<IParamSnapshot> instances);
        void OnTrigger(IParamSnapshot instance, TriggerContext ctx);
        void OnFrameUpdate(FrameContext ctx);
        void OnLateUpdate(FrameContext ctx);
        void OnPauseChanged(bool paused);
        void OnRewind(RewindContext ctx);
    }

    /// <summary>Entry point implemented by a native .event package's managed assembly.</summary>
    public interface IPevEventModule : IDisposable
    {
        void Initialize(IPackageContext package, ICoreServices core);
        IEventRuntime CreateRuntime(IRuntimeSession session);
        IEditorPreviewSession CreateEditorPreview(IEditorHost editor);
        IInspectorWidget CreateInspectorWidget(IEditorHost editor);
    }
}
