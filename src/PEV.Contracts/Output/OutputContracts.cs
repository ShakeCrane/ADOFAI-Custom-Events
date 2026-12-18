using System;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Contracts.Output
{
    /// <summary>Live Unity handle to a native AddDecoration object backing a custom decoration event.</summary>
    public readonly struct DecorationVisualHandle
    {
        public EventUid Uid { get; }
        public GameObject GameObject { get; }
        public Transform Transform { get; }
        public SpriteRenderer NativeRenderer { get; }
        public int SortingLayerId { get; }
        public int SortingOrder { get; }
        public int Depth { get; }
        public bool IsActive { get; }
        /// <summary>Native visibility, hierarchy and transform state; not an occlusion test.</summary>
        public bool IsVisible { get; }
        public Color Tint { get; }
        /// <summary>Native decoration opacity in [0, 1].</summary>
        public float Opacity { get; }

        public DecorationVisualHandle(
            EventUid uid,
            GameObject gameObject,
            Transform transform,
            SpriteRenderer nativeRenderer,
            int sortingLayerId,
            int sortingOrder,
            int depth,
            bool isActive,
            bool isVisible,
            Color tint,
            float opacity)
        {
            Uid = uid;
            GameObject = gameObject;
            Transform = transform;
            NativeRenderer = nativeRenderer;
            SortingLayerId = sortingLayerId;
            SortingOrder = sortingOrder;
            Depth = depth;
            IsActive = isActive;
            IsVisible = isVisible;
            Tint = tint;
            Opacity = opacity;
        }
    }

    /// <summary>Host interface exposing native decoration GameObjects and viewport projection without any effect semantics.</summary>
    public interface IDecorationVisualHost
    {
        bool TryGetVisual(EventUid uid, out DecorationVisualHandle handle);
        bool TryProjectViewportRect(EventUid uid, Camera camera, out Rect viewportRect);
        Camera MainCamera { get; }
        Camera UiCamera { get; }
    }

    /// <summary>Relative order inside PEV's OnRenderImage only. Other post effects run in Unity's order.</summary>
    public enum CameraPassStage
    {
        BeforePost = 0,
        AfterPost = 100,
        Overlay = 200
    }

    public enum CameraTargetKind
    {
        Main = 0,
        Ui = 1
    }

    public readonly struct CameraPassDescriptor
    {
        public string OwnerId { get; }
        public string PassName { get; }
        public CameraTargetKind Target { get; }
        public CameraPassStage Stage { get; }
        public int Order { get; }

        public CameraPassDescriptor(
            string ownerId,
            string passName,
            CameraTargetKind target = CameraTargetKind.Main,
            CameraPassStage stage = CameraPassStage.AfterPost,
            int order = 0)
        {
            OwnerId = ownerId ?? string.Empty;
            PassName = passName ?? string.Empty;
            Target = target;
            Stage = stage;
            Order = order;
        }
    }

    public readonly struct CameraPassContext
    {
        public Camera Camera { get; }
        public int Width { get; }
        public int Height { get; }
        public bool IsEditorPreview { get; }

        public CameraPassContext(Camera camera, int width, int height, bool isEditorPreview)
        {
            Camera = camera;
            Width = width;
            Height = height;
            IsEditorPreview = isEditorPreview;
        }
    }

    /// <summary>Generic camera render-pass host. Orders and isolates passes; knows zero shader/effect semantics.</summary>
    public interface ICameraPassHost
    {
        /// <summary>Runs by stage, order, then registration sequence per image. Disposing before a pass
        /// starts skips it immediately; new registrations begin on the next image.</summary>
        IDisposable RegisterPass(
            CameraPassDescriptor descriptor,
            Action<RenderTexture, RenderTexture, CameraPassContext> render);
    }

    /// <summary>Managed audio channel automatically paused, rewound, and disposed with the chart session.</summary>
    public interface IManagedAudioChannel : IDisposable
    {
        string Name { get; }
        AudioSource Source { get; }
        float Volume { get; set; }
        float Pitch { get; set; }
        bool FollowSongPitch { get; set; }
        bool Mute { get; set; }
        void SyncToSongTime(double clipTimeSeconds, double maxDriftSeconds = 0.06);
    }

    /// <summary>Audio and DSP bridge synchronized with ADOFAI's scrConductor.</summary>
    public interface IAudioHost
    {
        /// <summary>Conductor's DSP timestamp at song zero, in Unity DSP seconds.</summary>
        double SongDspZeroTime { get; }
        /// <summary>Unity DSP clock in seconds, before pitch and calibration.</summary>
        double CurrentDspTime { get; }
        /// <summary>Input-calibrated song seconds (minusi), matching IConductorQuery.SongPositionSeconds.</summary>
        double SongPositionSeconds { get; }
        float EffectivePitch { get; }
        bool IsSongPlaying { get; }
        bool IsPaused { get; }

        void GetSongSpectrum(float[] samples, FFTWindow window = FFTWindow.BlackmanHarris);
        IManagedAudioChannel CreateChannel(string ownerId, string channelName);

        /// <summary>Multiplies live native volume by the minimum requested gain (0..1), regardless of priority.
        /// The request survives rewind until disposed or the owning session ends.</summary>
        IDisposable RequestSongDuck(string ownerId, float gainMultiplier, int priority = 0);
    }

    /// <summary>Generic screen-space overlay canvas host.</summary>
    public interface IOverlayHost
    {
        Canvas GetOrCreateCanvas(int sortingOrder);
        GameObject CreateOverlayRoot(string ownerId, string name, int sortingOrder);
    }
}
