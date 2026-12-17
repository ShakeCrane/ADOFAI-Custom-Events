using System;
using System.Collections.Generic;
using PEV.Bridge;
using PEV.Output;

namespace PEV.Core
{
    /// <summary>
    /// Enforces deterministic owner-scoped cleanup across all PEV.Core subsystems whenever a
    /// package, runtime, or preview faults or disposes.
    /// </summary>
    internal static class ResourceScopeRegistry
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, List<IDisposable>> HandlesByOwner =
            new Dictionary<string, List<IDisposable>>(StringComparer.Ordinal);

        internal static void Track(string ownerId, IDisposable handle)
        {
            if (string.IsNullOrEmpty(ownerId) || handle == null) return;
            lock (Sync)
            {
                if (!HandlesByOwner.TryGetValue(ownerId, out var list))
                    HandlesByOwner[ownerId] = list = new List<IDisposable>();
                list.Add(handle);
            }
        }

        internal static void CleanupOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;

            List<IDisposable> owned = null;
            lock (Sync)
            {
                if (HandlesByOwner.TryGetValue(ownerId, out var list))
                {
                    owned = new List<IDisposable>(list);
                    HandlesByOwner.Remove(ownerId);
                }
            }

            if (owned != null)
            {
                foreach (var h in owned)
                {
                    try { h?.Dispose(); } catch { }
                }
            }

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
            List<IDisposable> all = new List<IDisposable>();
            lock (Sync)
            {
                foreach (var list in HandlesByOwner.Values) all.AddRange(list);
                HandlesByOwner.Clear();
            }
            foreach (var h in all)
            {
                try { h?.Dispose(); } catch { }
            }
            try { CoreServices.ClearAllExtensions(); } catch { }
        }
    }
}
