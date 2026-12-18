using System;
using System.Collections.Generic;
using System.Threading;
using PEV.Bridge;
using PEV.Contracts.Lifecycle;
using PEV.Output;

namespace PEV.Core
{
    /// <summary>Live grants for this document. Only the Unity thread may issue, use or revoke them.</summary>
    internal static class ResourceScopeRegistry
    {
        private sealed class Grant
        {
            internal string Package, Role, Module;
            internal List<IDisposable> Handles;
        }

        private static readonly Dictionary<string, Grant> Grants = new Dictionary<string, Grant>(StringComparer.Ordinal);
        private static int _mainThread;
        private static string _current;
        private static bool _clearing;

        internal static void BindMainThread()
        {
            int id = Thread.CurrentThread.ManagedThreadId;
            int bound = Interlocked.CompareExchange(ref _mainThread, id, 0);
            if (bound != 0 && id != bound) throw new InvalidOperationException("PEV resources require the Unity thread");
        }

        internal static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == Volatile.Read(ref _mainThread);

        internal static string Issue(string packageId, string role)
        {
            BindMainThread();
            if (_clearing) throw new InvalidOperationException("document closing");
            // The prefix is diagnostic only. ':' is illegal in a package ID, and no ID is ever reused.
            var id = $"{packageId}@{role}-:{Guid.NewGuid():N}";
            Grants.Add(id, new Grant { Package = packageId, Role = role, Module = id });
            return id;
        }

        internal static bool IsActive(string ownerId) => IsMainThread && !_clearing && ownerId != null &&
            Grants.TryGetValue(ownerId, out var grant) && Grants.ContainsKey(grant.Module);

        internal static bool Attach(string module, string child, string role)
        {
            if (!IsActive(module) || !IsActive(child) || Grants[module].Role != "module") return false;
            var g = Grants[child];
            if (g.Module != child || g.Package != Grants[module].Package || g.Role != role) return false;
            g.Module = module;
            return true;
        }

        // Legacy callers pass the package ID, or use APIs without an owner argument.
        // Resolve those only within the actual factory/callback, never by parsing a string.
        internal static string Resolve(string module, string requested = null)
        {
            if (!IsActive(module)) return null;
            var root = Grants[module];
            string id = requested == null || requested == root.Package
                ? (root.Role == "obj" ? module : _current) : requested;
            if (!IsActive(id) || Grants[id].Module != module) return null;
            if (root.Role != "obj" && _current != null && _current != id) return null;
            return Grants[id].Role == "compile" ? null : id;
        }

        internal static ICoreServices ServicesFor(string ownerId, ICoreServices core) => new ScopedServices(ownerId, core);

        internal readonly struct Callback : IDisposable
        {
            private readonly string _previous;
            internal Callback(string ownerId)
            {
                BindMainThread();
                _previous = _current;
                _current = ownerId;
            }
            public void Dispose() => _current = _previous;
        }

        internal static Callback Enter(string ownerId) => new Callback(ownerId);

        internal static void Track(string ownerId, IDisposable handle)
        {
            if (handle == null) return;
            BindMainThread();
            if (!IsActive(ownerId)) { handle.Dispose(); return; }
            (Grants[ownerId].Handles ??= new List<IDisposable>()).Add(handle);
        }

        internal static void CleanupOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            BindMainThread();
            // Revoke before calling third-party Dispose, including reentrant callbacks.
            if (!Grants.TryGetValue(ownerId, out var grant))
            {
                // Older host extensions can have a registration without a session grant.
                CoreServices.ClearExtensionOwner(ownerId);
                return;
            }
            Grants.Remove(ownerId);
            using var closing = Enter(ownerId);
            if (grant.Handles != null)
                foreach (var h in grant.Handles)
                    try { h.Dispose(); } catch { }

            try { GameControlArbitratorHost.Instance.ClearOwner(ownerId); } catch { }
            try { GameSignalsHost.ClearOwner(ownerId); } catch { }
            try { GameJudgmentHost.ClearOwner(ownerId); } catch { }
            try { CameraArbitratorHost.ClearOwner(ownerId); } catch { }
            try { CameraPassHost.ClearOwner(ownerId); } catch { }
            try { AudioHostImpl.ClearOwner(ownerId); } catch { }
            try { OverlayHostImpl.ClearOwner(ownerId); } catch { }
            try { CoreServices.ClearExtensionOwner(ownerId); } catch { }
        }

        internal static void ClearAll()
        {
            BindMainThread();
            if (_clearing) return;
            _clearing = true;
            try
            {
                foreach (string id in new List<string>(Grants.Keys)) CleanupOwner(id);
                CoreServices.ClearAllExtensions();
            }
            finally { _clearing = false; }
        }
    }
}
