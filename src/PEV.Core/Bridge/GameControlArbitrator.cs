using System;
using System.Collections.Generic;
using PEV.Contracts.Arbitration;

namespace PEV.Bridge
{
    /// <summary>Surface 7: Priority-stacked gameplay/control override arbitrator with deterministic owner cleanup.</summary>
    internal sealed class GameControlArbitratorHost : IControlArbitrator
    {
        internal static readonly GameControlArbitratorHost Instance = new GameControlArbitratorHost();

        private sealed class OverrideHandle : IDisposable
        {
            internal string OwnerId;
            internal string Key;
            internal object Value;
            internal int Priority;
            internal long Seq;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Remove(this);
            }
        }

        private static readonly Dictionary<string, List<OverrideHandle>> Stacks =
            new Dictionary<string, List<OverrideHandle>>(StringComparer.Ordinal);
        private static long _nextSeq;

        public IDisposable SetOverride(string ownerId, string key, object value, int priority = 0)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            var h = new OverrideHandle
            {
                OwnerId = ownerId ?? "",
                Key = key,
                Value = value,
                Priority = priority,
                Seq = ++_nextSeq
            };
            if (!Stacks.TryGetValue(key, out var list))
                Stacks[key] = list = new List<OverrideHandle>();
            list.Add(h);
            list.Sort((a, b) =>
            {
                int c = a.Priority.CompareTo(b.Priority);
                return c != 0 ? c : a.Seq.CompareTo(b.Seq);
            });
            return h;
        }

        public bool TryGetEffective(string key, out object value)
        {
            value = null;
            if (string.IsNullOrEmpty(key) || !Stacks.TryGetValue(key, out var list) || list.Count == 0)
                return false;
            value = list[list.Count - 1].Value;
            return true;
        }

        public void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            foreach (var list in Stacks.Values)
                list.RemoveAll(h => string.Equals(h.OwnerId, ownerId, StringComparison.Ordinal));
        }

        internal static void ClearAll() => Stacks.Clear();

        private static void Remove(OverrideHandle handle)
        {
            if (Stacks.TryGetValue(handle.Key, out var list))
                list.Remove(handle);
        }
    }
}
