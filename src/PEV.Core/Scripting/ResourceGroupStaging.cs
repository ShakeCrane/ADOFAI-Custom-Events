using System;
using System.Collections.Generic;

namespace PEV.Scripting
{
    /// <summary>Keep committed resources alive until every replacement is ready.</summary>
    internal sealed class ResourceGroupStaging<TKey, TValue> : IDisposable where TValue : class, IDisposable
    {
        internal readonly Dictionary<TKey, TValue> Active = new Dictionary<TKey, TValue>();
        internal readonly Dictionary<TKey, TValue> Pending = new Dictionary<TKey, TValue>();
        private readonly List<TKey> _stale = new List<TKey>();
        internal bool Committed { get; private set; }

        internal void SetPending(TKey key, TValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (Pending.TryGetValue(key, out var old))
            {
                if (ReferenceEquals(old, value)) return;
                Pending.Remove(key);
                old.Dispose();
            }
            Pending.Add(key, value);
        }

        internal void DiscardPendingExcept<TPlan>(IReadOnlyDictionary<TKey, TPlan> keep)
        {
            _stale.Clear();
            foreach (var pair in Pending) if (!keep.ContainsKey(pair.Key)) _stale.Add(pair.Key);
            foreach (var key in _stale)
            {
                var value = Pending[key];
                Pending.Remove(key);
                if (!Active.TryGetValue(key, out var active) || !ReferenceEquals(active, value))
                    value.Dispose();
            }
        }

        internal void Commit<TPlan>(IReadOnlyDictionary<TKey, TPlan> keep)
        {
            if (keep == null) throw new ArgumentNullException(nameof(keep));
            // A pending resource can become obsolete between preparation and commit.
            // Commit must enforce this invariant even when called independently.
            DiscardPendingExcept(keep);
            _stale.Clear();
            foreach (var pair in Active)
                if (!keep.ContainsKey(pair.Key) || Pending.ContainsKey(pair.Key)) _stale.Add(pair.Key);
            foreach (var key in _stale)
            {
                var old = Active[key];
                Active.Remove(key);
                if (!Pending.TryGetValue(key, out var replacement) || !ReferenceEquals(old, replacement))
                    old.Dispose();
            }
            foreach (var pair in Pending) Active.Add(pair.Key, pair.Value);
            Pending.Clear();
            Committed = true;
        }

        public void Dispose()
        {
            var seen = new HashSet<TValue>();
            var active = new List<TValue>(Active.Values);
            var pending = new List<TValue>(Pending.Values);
            Active.Clear(); Pending.Clear(); Committed = false;
            foreach (var group in active) if (seen.Add(group)) group.Dispose();
            foreach (var group in pending) if (seen.Add(group)) group.Dispose();
        }
    }
}
