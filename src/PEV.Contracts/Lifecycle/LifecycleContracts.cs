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

        IGameBridge Game { get; }
        IDecorationVisualHost DecorationVisuals { get; }
        ICameraPassHost CameraPasses { get; }
        ICameraArbitrator CameraArbitrator { get; }
        IAudioHost Audio { get; }
        IOverlayHost Overlays { get; }
        IControlArbitrator Controls { get; }
        IEditorHost Editor { get; }
    }

    /// <summary>Metadata about the current live gameplay/playtest session.</summary>
    public interface IRuntimeSession
    {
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

    public readonly struct RewindContext
    {
        public int TargetFloor { get; }
        public bool IsRestart { get; }

        public RewindContext(int targetFloor, bool isRestart)
        {
            TargetFloor = targetFloor;
            IsRestart = isRestart;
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
