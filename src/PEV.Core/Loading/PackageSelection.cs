using System;
using System.Collections.Generic;
using System.Linq;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Loading
{
    /// <summary>Resolve sources before considering trust, registration, or any entry point.</summary>
    internal static class PackageSelection
    {
        internal static bool Matches(PackageSnapshot source, ChartDependencies.Entry entry) =>
            entry == null || source.Events.Count > 0 && entry.Matches(source.Events[0]);

        internal static List<PackageSnapshot> Resolve(IEnumerable<PackageSnapshot> sources,
            ChartDependencies.State state, IReadOnlyList<EventInstanceData> rows, List<string> problems,
            bool allowMigration = false)
        {
            var candidates = new List<PackageSnapshot>();
            var locks = new Dictionary<string, ChartDependencies.Entry>(StringComparer.Ordinal);
            if (state.Error != null || state.OpaqueRoot != null || state.InvalidRoot != null)
            {
                problems.Add("事件依赖声明无效：" + state.Error);
                return candidates;
            }
            foreach (var entry in state.Entries)
            {
                if (string.IsNullOrEmpty(entry.PackageId) || locks.ContainsKey(entry.PackageId))
                {
                    problems.Add("依赖缺失或重复：" + entry.PackageId);
                    return candidates;
                }
                locks.Add(entry.PackageId, entry);
            }

            var requested = rows.Where(r => !string.IsNullOrEmpty(r.PackageId))
                .ToLookup(r => r.Id, r => r.PackageId, StringComparer.Ordinal);
            foreach (var group in sources.GroupBy(s => s.PackageId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                locks.TryGetValue(group.Key, out var entry);
                var matches = group.Where(s => Matches(s, entry)).ToArray();
                // A version change only admits a *candidate*. Storage must obtain explicit
                // package migration and commit every row atomically before normal execution.
                if (matches.Length == 0 && allowMigration && entry != null && group.Count() == 1 &&
                    entry.ContentHash == null)
                {
                    var newer = group.First();
                    if (newer.Tier != RuntimeTier.Script && newer.Version != entry.Version &&
                        !string.IsNullOrEmpty(newer.AssemblySha256) &&
                        rows.Any(r => r.PackageId == newer.PackageId && r.Version == entry.Version && newer.Events.Any(m => m.Id == r.Id)))
                        matches = new[] { newer };
                }
                if (matches.Length != 1)
                {
                    problems.Add($"事件包来源不存在或不唯一：{group.Key}");
                    continue;
                }
                var package = matches[0];
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var markers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (package.Events.Count == 0 || package.Events.Any(m => m.Id == PlaceholderEvent.Id || !ids.Add(m.Id) ||
                    (m.DecorationBacked && !markers.Add(DecorationCarrier.MarkerFor(m)))))
                {
                    problems.Add($"事件 ID 或装饰标识冲突：{group.Key}");
                    continue;
                }
                candidates.Add(package);
            }

            var rejected = new HashSet<PackageSnapshot>();
            void ResolveConflict(string key, IEnumerable<(PackageSnapshot Package, EventManifest Event)> owners)
            {
                var list = owners.Select(x => x.Package).Distinct().ToList();
                // An explicit owner of Y cannot break a tie for X. The decoration
                // marker must resolve to the same owner as its underlying event ID.
                var ids = owners.Select(x => x.Event.Id).Distinct(StringComparer.Ordinal);
                var required = ids.SelectMany(id => requested[id]).Distinct(StringComparer.Ordinal).ToList();
                if (list.Count == 1 && required.Count == 0) return;
                var eligible = required.Count != 0 ? list.Where(p => required.Contains(p.PackageId)).ToList() :
                    list.Where(p => locks.ContainsKey(p.PackageId)).ToList();
                var winner = required.Count <= 1 && eligible.Count == 1 ? eligible[0] : null;
                foreach (var p in list)
                    if (p != winner && rejected.Add(p)) problems.Add($"事件来源冲突，已隔离整包：{p.PackageId} ({key})");
            }

            // Evaluate every collision against the same set. Removing a loser from one group
            // must never allow a different package to silently take over another event.
            var events = candidates.SelectMany(p => p.Events.Select(m => (Package: p, Event: m))).ToList();
            foreach (var group in events.GroupBy(x => x.Event.Id, StringComparer.Ordinal))
                ResolveConflict(group.Key, group);
            foreach (var group in events.Where(x => x.Event.DecorationBacked)
                .GroupBy(x => DecorationCarrier.MarkerFor(x.Event), StringComparer.OrdinalIgnoreCase))
                ResolveConflict(group.Key, group);
            candidates.RemoveAll(rejected.Contains);
            return candidates;
        }
    }
}
