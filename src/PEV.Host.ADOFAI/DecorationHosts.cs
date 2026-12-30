using System;
using System.Collections.Generic;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Host.ADOFAI
{
    /// <summary>Enumeration and lookup for every live native scrDecoration (all decoration subtypes).</summary>
    public interface IDecorationHost
    {
        IReadOnlyList<DecorationView> All { get; }
        IReadOnlyList<DecorationView> FindByTag(string tag);
        bool TryGet(GameObject owner, out DecorationView view);
        bool TryGetByUid(EventUid uid, out DecorationView view);
    }

    /// <summary>
    /// Held, managed suppression of a native ParticleSystemRenderer. While at least one lease for a
    /// renderer is alive the host keeps it disabled; releasing the last lease restores the enabled
    /// state captured before the first lease. Dispose all leases before ending the owning session.
    /// </summary>
    public interface IParticleRendererLease : IDisposable
    {
        bool IsActive { get; }
        ParticleSystemRenderer Renderer { get; }
    }

    /// <summary>All live AddParticle objects plus native particle snapshots and renderer suppression leases.</summary>
    public interface IParticleHost
    {
        IReadOnlyList<ParticleDecorationView> All { get; }
        IReadOnlyList<ParticleDecorationView> FindByTag(string tag);
        bool TryGet(GameObject owner, out ParticleDecorationView view);
        bool TryGetByUid(EventUid uid, out ParticleDecorationView view);
        ParticleSnapshot ReadSnapshot(ParticleDecorationView view, int maxParticles = 256);

        /// <summary>
        /// Starts suppressing the view's native renderer. The caller owns the returned lease and
        /// must dispose it when it no longer needs the renderer hidden. A missing renderer yields
        /// an inactive lease (IsActive == false) rather than claiming success.
        /// </summary>
        IParticleRendererLease SuppressRenderer(ParticleDecorationView view);

        /// <summary>Restores every suppressed renderer owned by this host instance and invalidates all its leases.</summary>
        void RestoreAllRenderers();
    }

    /// <summary>All live AddText objects.</summary>
    public interface ITextDecorationHost
    {
        IReadOnlyList<TextDecorationView> All { get; }
        IReadOnlyList<TextDecorationView> FindByTag(string tag);
        bool TryGet(GameObject owner, out TextDecorationView view);
        bool TryGetByUid(EventUid uid, out TextDecorationView view);
    }

    internal sealed class DecorationHostImpl : IDecorationHost
    {
        private readonly ICoreServices _services;

        internal DecorationHostImpl(ICoreServices services) { _services = services; }

        public IReadOnlyList<DecorationView> All => WrapAll();

        public IReadOnlyList<DecorationView> FindByTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return Array.Empty<DecorationView>();
            var result = new List<DecorationView>();
            var all = WrapAll();
            for (int i = 0; i < all.Count; i++)
            {
                var tags = all[i].Tags;
                for (int j = 0; j < tags.Length; j++)
                {
                    if (string.Equals(tags[j], tag, StringComparison.Ordinal))
                    {
                        result.Add(all[i]);
                        break;
                    }
                }
            }
            return result;
        }

        public bool TryGet(GameObject owner, out DecorationView view)
        {
            view = null;
            if (owner == null) return false;
            var manager = scrDecorationManager.instance;
            if (manager != null && manager.allDecorations != null)
            {
                for (int i = 0; i < manager.allDecorations.Count; i++)
                {
                    var deco = manager.allDecorations[i];
                    if (deco == null) continue;
                    if (ReferenceEquals(deco.gameObject, owner))
                    {
                        view = Wrap(deco, i);
                        return true;
                    }
                }
            }
            var parent = owner.GetComponentInParent<scrDecoration>();
            if (parent == null) return false;
            int index = manager != null && manager.allDecorations != null ? manager.allDecorations.IndexOf(parent) : -1;
            view = Wrap(parent, index);
            return true;
        }

        public bool TryGetByUid(EventUid uid, out DecorationView view)
        {
            view = null;
            if (_services == null || !uid.IsValid) return false;
            if (!_services.DecorationVisuals.TryGetVisual(uid, out var handle) || handle.GameObject == null)
                return false;
            return TryGet(handle.GameObject, out view);
        }

        internal static IReadOnlyList<DecorationView> WrapAll()
        {
            var manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null || manager.allDecorations.Count == 0)
                return Array.Empty<DecorationView>();
            var result = new DecorationView[manager.allDecorations.Count];
            for (int i = 0; i < result.Length; i++)
                result[i] = manager.allDecorations[i] != null ? Wrap(manager.allDecorations[i], i) : null;
            return result;
        }

        internal static DecorationView Wrap(scrDecoration native, int index)
        {
            if (native is scrVisualDecoration visual) return new VisualDecorationView(visual, index);
            if (native is scrTextDecoration text) return new TextDecorationView(text, index);
            if (native is scrParticleDecoration particle) return new ParticleDecorationView(particle, index);
            if (native is scrObjectDecoration obj) return new ObjectDecorationView(obj, index);
            if (native is scrPrefabDecoration prefab) return new PrefabDecorationView(prefab, index);
            return new UnknownDecorationView(native, index);
        }

        private sealed class UnknownDecorationView : DecorationView
        {
            internal UnknownDecorationView(scrDecoration native, int index) : base(native, index) { }
        }
    }

    internal sealed class ParticleHostImpl : IParticleHost
    {
        private readonly IDecorationHost _decorations;
        private readonly object _sync = new object();
        private readonly Dictionary<ParticleSystemRenderer, RenderState> _suppressed =
            new Dictionary<ParticleSystemRenderer, RenderState>();

        internal ParticleHostImpl(IDecorationHost decorations) { _decorations = decorations; }

        public IReadOnlyList<ParticleDecorationView> All
        {
            get
            {
                var all = _decorations.All;
                var result = new List<ParticleDecorationView>();
                for (int i = 0; i < all.Count; i++)
                    if (all[i] is ParticleDecorationView particle) result.Add(particle);
                return result;
            }
        }

        public IReadOnlyList<ParticleDecorationView> FindByTag(string tag)
        {
            var views = _decorations.FindByTag(tag);
            var result = new List<ParticleDecorationView>();
            for (int i = 0; i < views.Count; i++)
                if (views[i] is ParticleDecorationView particle) result.Add(particle);
            return result;
        }

        public bool TryGet(GameObject owner, out ParticleDecorationView view)
        {
            view = null;
            if (!_decorations.TryGet(owner, out var decoration)) return false;
            view = decoration as ParticleDecorationView;
            return view != null;
        }

        public bool TryGetByUid(EventUid uid, out ParticleDecorationView view)
        {
            view = null;
            if (!_decorations.TryGetByUid(uid, out var decoration)) return false;
            view = decoration as ParticleDecorationView;
            return view != null;
        }

        public ParticleSnapshot ReadSnapshot(ParticleDecorationView view, int maxParticles = 256)
        {
            if (view == null) return ParticleSnapshot.Empty;
            return ReadSnapshot(view.ParticleSystem, maxParticles);
        }

        internal static ParticleSnapshot ReadSnapshot(ParticleSystem ps, int maxParticles)
        {
            if (ps == null) return ParticleSnapshot.Empty;
            var main = ps.main;
            var snapshot = new ParticleSnapshot
            {
                TotalParticleCount = ps.particleCount,
                SimulationSpace = main.simulationSpace,
                ScalingMode = main.scalingMode
            };
            if (maxParticles <= 0 || ps.particleCount == 0) return snapshot;

            int capacity = Mathf.Clamp(maxParticles, 1, 4096);
            var buffer = new ParticleSystem.Particle[capacity];
            int count = ps.GetParticles(buffer, capacity);
            if (count <= 0) return snapshot;
            if (count < buffer.Length) Array.Resize(ref buffer, count);
            var samples = new ParticleSample[count];
            for (int i = 0; i < count; i++)
            {
                var p = buffer[i];
                samples[i] = new ParticleSample
                {
                    Position = p.position,
                    Velocity = p.velocity,
                    Size3D = p.GetCurrentSize3D(ps),
                    Rotation3D = p.rotation3D,
                    Color = p.GetCurrentColor(ps),
                    StartLifetime = p.startLifetime,
                    RemainingLifetime = p.remainingLifetime,
                    StartSize = p.startSize,
                    RandomSeed = p.randomSeed
                };
            }
            snapshot.Particles = samples;
            return snapshot;
        }

        public IParticleRendererLease SuppressRenderer(ParticleDecorationView view)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));
            var renderer = view.ParticleRenderer;
            if (renderer == null) return new InactiveLease();
            lock (_sync)
            {
                if (!_suppressed.TryGetValue(renderer, out var state))
                {
                    state = new RenderState { OriginalEnabled = renderer.enabled };
                    _suppressed.Add(renderer, state);
                }
                state.Leases++;
                renderer.enabled = false;
                return new Lease(this, renderer, state);
            }
        }

        public void RestoreAllRenderers()
        {
            List<KeyValuePair<ParticleSystemRenderer, RenderState>> copy;
            lock (_sync)
            {
                copy = new List<KeyValuePair<ParticleSystemRenderer, RenderState>>(_suppressed);
                _suppressed.Clear();
            }
            for (int i = 0; i < copy.Count; i++)
            {
                var renderer = copy[i].Key;
                if (renderer != null) renderer.enabled = copy[i].Value.OriginalEnabled;
                copy[i].Value.Restored = true;
            }
        }

        private void Release(ParticleSystemRenderer renderer, RenderState state)
        {
            lock (_sync)
            {
                if (state.Restored) return;
                if (!_suppressed.TryGetValue(renderer, out var current) || !ReferenceEquals(current, state)) return;
                state.Leases--;
                if (state.Leases > 0) return;
                _suppressed.Remove(renderer);
                if (renderer != null) renderer.enabled = state.OriginalEnabled;
                state.Restored = true;
            }
        }

        private sealed class RenderState
        {
            internal bool OriginalEnabled;
            internal int Leases;
            internal bool Restored;
        }

        private sealed class Lease : IParticleRendererLease
        {
            private ParticleHostImpl _owner;
            private readonly RenderState _state;

            internal Lease(ParticleHostImpl owner, ParticleSystemRenderer renderer, RenderState state)
            {
                _owner = owner;
                Renderer = renderer;
                _state = state;
            }

            public ParticleSystemRenderer Renderer { get; }
            public bool IsActive => _owner != null && !_state.Restored;

            public void Dispose()
            {
                var owner = _owner;
                if (owner == null) return;
                _owner = null;
                owner.Release(Renderer, _state);
            }
        }

        private sealed class InactiveLease : IParticleRendererLease
        {
            public bool IsActive => false;
            public ParticleSystemRenderer Renderer => null;
            public void Dispose() { }
        }
    }

    internal sealed class TextDecorationHostImpl : ITextDecorationHost
    {
        private readonly IDecorationHost _decorations;
        internal TextDecorationHostImpl(IDecorationHost decorations) { _decorations = decorations; }

        public IReadOnlyList<TextDecorationView> All
        {
            get
            {
                var all = _decorations.All;
                var result = new List<TextDecorationView>();
                for (int i = 0; i < all.Count; i++)
                    if (all[i] is TextDecorationView text) result.Add(text);
                return result;
            }
        }

        public IReadOnlyList<TextDecorationView> FindByTag(string tag)
        {
            var views = _decorations.FindByTag(tag);
            var result = new List<TextDecorationView>();
            for (int i = 0; i < views.Count; i++)
                if (views[i] is TextDecorationView text) result.Add(text);
            return result;
        }

        public bool TryGet(GameObject owner, out TextDecorationView view)
        {
            view = null;
            if (!_decorations.TryGet(owner, out var decoration)) return false;
            view = decoration as TextDecorationView;
            return view != null;
        }

        public bool TryGetByUid(EventUid uid, out TextDecorationView view)
        {
            view = null;
            if (!_decorations.TryGetByUid(uid, out var decoration)) return false;
            view = decoration as TextDecorationView;
            return view != null;
        }
    }
}
