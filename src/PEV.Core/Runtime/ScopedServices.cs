using System;
using System.Collections.Generic;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Core
{
    // Keep the v2 ABI. Validate at use time: callers may cache any interface or callback.
    internal sealed class ScopedServices : ICoreServices, IGameBridge, IGameMutator, IGameSignals,
        IJudgmentInterceptor, ICameraPassHost, ICameraArbitrator, IControlArbitrator, IAudioHost, IOverlayHost,
        IDecorationVisualHost
    {
        private readonly string _module;
        private readonly ICoreServices _core;

        internal ScopedServices(string module, ICoreServices core)
        {
            _module = module;
            _core = core;
            Editor = new LiveEditor(module, core.Editor);
        }

        private string Owner(string id = null) => ResourceScopeRegistry.Resolve(_module, id);
        public string CoreVersion => _core.CoreVersion;
        public int ContractVersion => _core.ContractVersion;
        public string HostGameVersion => _core.HostGameVersion;
        public IReadOnlyCollection<string> Capabilities => _core.Capabilities;
        public bool HasCapability(string name) => _core.HasCapability(name);
        public bool TryGetExtension<T>(out T extension) where T : class
        {
            extension = null;
            return Owner() != null && _core.TryGetExtension(out extension);
        }

        public IGameBridge Game => this;
        public IDecorationVisualHost DecorationVisuals => this;
        public Camera MainCamera => Owner() != null ? _core.DecorationVisuals.MainCamera : null;
        public Camera UiCamera => Owner() != null ? _core.DecorationVisuals.UiCamera : null;
        public bool TryGetVisual(EventUid uid, out DecorationVisualHandle handle)
        {
            handle = default;
            return Owner() != null && _core.DecorationVisuals.TryGetVisual(uid, out handle);
        }
        public bool TryProjectViewportRect(EventUid uid, Camera camera, out Rect rect)
        {
            rect = default;
            return Owner() != null && _core.DecorationVisuals.TryProjectViewportRect(uid, camera, out rect);
        }

        public ICameraPassHost CameraPasses => this;
        public ICameraArbitrator CameraArbitrator => this;
        public IAudioHost Audio => this;
        public IOverlayHost Overlays => this;
        public IControlArbitrator Controls => this;
        public IEditorHost Editor { get; }
        public IChartQuery Chart => _core.Game.Chart;
        public IConductorQuery Clock => _core.Game.Clock;
        public IPlanetQuery Planets => _core.Game.Planets;
        public IPlayStateQuery PlayState => _core.Game.PlayState;
        public IDecorationQuery Decorations => _core.Game.Decorations;
        public IInputQuery Input => _core.Game.Input;
        public IGameSignals Signals => this;
        public IJudgmentInterceptor Judgment => this;
        public IGameMutator Mutator => this;

        public bool TriggerNativeEvent(string type, int floor, IReadOnlyDictionary<string, object> properties) =>
            Owner() != null && _core.Game.Mutator.TriggerNativeEvent(type, floor, properties);
        public bool SetDecorationTransform(string tag, Vector3? p, Vector3? r, Vector3? s, float? a, bool? visible) =>
            Owner() != null && _core.Game.Mutator.SetDecorationTransform(tag, p, r, s, a, visible);
        public bool SetDecorationTransformByUid(EventUid uid, Vector3? p, Vector3? r, Vector3? s, float? a, bool? visible) =>
            Owner() != null && _core.Game.Mutator.SetDecorationTransformByUid(uid, p, r, s, a, visible);
        public IDisposable CreateHudText(string text, Vector2 pos, int size, Color color)
        {
            var id = Owner();
            if (id == null) return null;
            var hud = _core.Game.Mutator.CreateHudText(text, pos, size, color);
            ResourceScopeRegistry.Track(id, hud);
            return hud;
        }

        private static Action<T> Guard<T>(string id, Action<T> handler) => value =>
        {
            if (ResourceScopeRegistry.IsActive(id))
                using (ResourceScopeRegistry.Enter(id)) handler(value);
        };

        public IDisposable Subscribe(GameSignalKind kind, Action<GameSignal> handler) => Subscribe(null, kind, handler);
        public IDisposable SubscribeAll(Action<GameSignal> handler) => SubscribeAll(null, handler);
        public IDisposable Subscribe(string owner, GameSignalKind kind, Action<GameSignal> handler) =>
            Owner(owner) is string id && handler != null ? _core.Game.Signals.Subscribe(id, kind, Guard(id, handler)) : null;
        public IDisposable SubscribeAll(string owner, Action<GameSignal> handler) =>
            Owner(owner) is string id && handler != null ? _core.Game.Signals.SubscribeAll(id, Guard(id, handler)) : null;
        public IDisposable Register(string owner, Action<JudgmentRequest> handler, int priority) =>
            Owner(owner) is string id && handler != null ? _core.Game.Judgment.Register(id, Guard(id, handler), priority) : null;

        public IDisposable RegisterPass(CameraPassDescriptor desc, Action<RenderTexture, RenderTexture, CameraPassContext> render)
        {
            var id = Owner(desc.OwnerId);
            if (id == null || render == null) return null;
            var scoped = new CameraPassDescriptor(id, desc.PassName, desc.Target, desc.Stage, desc.Order);
            return _core.CameraPasses.RegisterPass(scoped, (src, dst, ctx) =>
            {
                if (!ResourceScopeRegistry.IsActive(id)) { Graphics.Blit(src, dst); return; }
                using (ResourceScopeRegistry.Enter(id)) render(src, dst, ctx);
            });
        }

        private sealed class Channel : IDisposable
        {
            internal string Owner;
            internal IDisposable Handle;
            public void Dispose() { Handle?.Dispose(); Handle = null; }
        }
        public IDisposable AcquireAdditiveChannel(string owner, int priority) => Owner(owner) is string id
            ? new Channel { Owner = id, Handle = _core.CameraArbitrator.AcquireAdditiveChannel(id, priority) } : null;
        public void SetAdditiveDelta(IDisposable channel, CameraTransformDelta delta)
        {
            if (channel is Channel c && c.Handle != null && Owner(c.Owner) != null)
                _core.CameraArbitrator.SetAdditiveDelta(c.Handle, delta);
        }
        public IDisposable SetOverride(string owner, string key, object value, int priority) =>
            Owner(owner) is string id ? _core.Controls.SetOverride(id, key, value, priority) : null;
        public bool TryGetEffective(string key, out object value) => _core.Controls.TryGetEffective(key, out value);
        public void ClearOwner(string owner) { if (Owner(owner) is string id) _core.Controls.ClearOwner(id); }

        public double SongDspZeroTime => _core.Audio.SongDspZeroTime;
        public double CurrentDspTime => _core.Audio.CurrentDspTime;
        public double SongPositionSeconds => _core.Audio.SongPositionSeconds;
        public float EffectivePitch => _core.Audio.EffectivePitch;
        public bool IsSongPlaying => _core.Audio.IsSongPlaying;
        public bool IsPaused => _core.Audio.IsPaused;
        public void GetSongSpectrum(float[] samples, FFTWindow window) => _core.Audio.GetSongSpectrum(samples, window);
        public IManagedAudioChannel CreateChannel(string owner, string name) =>
            Owner(owner) is string id ? _core.Audio.CreateChannel(id, name) : null;
        public IDisposable RequestSongDuck(string owner, float gain, int priority) =>
            Owner(owner) is string id ? _core.Audio.RequestSongDuck(id, gain, priority) : null;
        public Canvas GetOrCreateCanvas(int order) => Owner() != null ? _core.Overlays.GetOrCreateCanvas(order) : null;
        public GameObject CreateOverlayRoot(string owner, string name, int order) =>
            Owner(owner) is string id ? _core.Overlays.CreateOverlayRoot(id, name, order) : null;

        internal sealed class LiveEditor : IEditorHost
        {
            private readonly string _module, _owner;
            private readonly IEditorHost _editor;
            internal LiveEditor(string module, IEditorHost editor, string owner = null)
            {
                _module = module;
                _owner = owner;
                _editor = editor;
            }

            public string ResourceOwnerId => ResourceScopeRegistry.Resolve(_module, _owner);
            private IEditorHost Live => ResourceOwnerId != null ? _editor : null;
            public bool IsInEditor => Live?.IsInEditor ?? false;
            public bool IsPlayingInEditor => Live?.IsPlayingInEditor ?? false;
            public int CurrentFloor => Live?.CurrentFloor ?? 0;
            public IReadOnlyList<IParamSnapshot> AllInstances => Live?.AllInstances ?? Array.Empty<IParamSnapshot>();
            public IReadOnlyList<IParamSnapshot> SelectedInstances => Live?.SelectedInstances ?? Array.Empty<IParamSnapshot>();
            public IDisposable BeginTransaction(string label) => Live?.BeginTransaction(label);
            public void NotifyPreviewDirty(EventUid? uid) => Live?.NotifyPreviewDirty(uid);
            public void ReportDiagnostic(DiagnosticLevel level, string message) => Live?.ReportDiagnostic(level, message);
            public EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams) =>
                Live?.CreateInstance(eventId, floor, initialParams);
            public bool DeleteInstance(EventUid uid) => Live?.DeleteInstance(uid) ?? false;
            public bool MoveInstance(EventUid uid, int floor) => Live?.MoveInstance(uid, floor) ?? false;
            public void SelectInstances(IReadOnlyList<EventUid> uids) => Live?.SelectInstances(uids);
            public bool SetTag(EventUid uid, string tag) => Live?.SetTag(uid, tag) ?? false;
            public bool SetEnabled(EventUid uid, bool enabled) => Live?.SetEnabled(uid, enabled) ?? false;
            public IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids) =>
                Live?.DuplicateInstances(uids) ?? Array.Empty<EventUid>();
        }
    }
}
