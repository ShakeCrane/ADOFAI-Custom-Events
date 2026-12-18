using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Model;
using PEV.Registry;
using PEV.Util;

namespace PEV.Storage
{
    public static partial class LevelStorage
    {
        private sealed class ImportRow
        {
            internal readonly IList Rows;
            internal readonly int Index;
            internal readonly bool Decoration;
            internal readonly EventInstanceData Original;
            internal readonly EventManifest Manifest;
            internal LevelEvent Source => (LevelEvent)Rows[Index];
            internal string PackageId => Original.PackageId ?? Manifest?.PackageId;
            internal EventInstanceData Candidate;
            internal LevelEvent Target;
            internal Dictionary<string, object> Panel;
            internal string Error;

            internal ImportRow(IList rows, int index, bool decoration, EventInstanceData data, string error = null)
            {
                Rows = rows;
                Index = index;
                Decoration = decoration;
                Original = data;
                Error = error;
                EventRegistry.TryGetById(data.Id, out Manifest);
            }
        }

        private static EventInstanceData ReadCarrier(LevelEvent ev, bool decoration, out string error)
        {
            error = null;
            if (ev == null || ev.eventType != (decoration ? LevelEventType.AddDecoration : LevelEventType.EditorComment))
                return null;
            return decoration
                ? DecorationCarrier.Read(ev.GetString("decorationImage"), ev.GetString("maskingTarget"), out error)
                : EventInstanceData.ParseComment(ev.GetString("comment"), out error);
        }

        public static RestoreSummary Restore(LevelData level)
        {
            var summary = new RestoreSummary();
            if (level == null) return summary;
            Activate(level);
            var rows = new List<ImportRow>();
            void Scan(List<LevelEvent> events, bool decoration)
            {
                if (events == null) return;
                for (int i = 0; i < events.Count; ++i)
                {
                    var data = ReadCarrier(events[i], decoration, out var error);
                    if (data != null) rows.Add(new ImportRow(events, i, decoration, data, error));
                }
            }
            Scan(level.levelEvents, false);
            Scan(level.decorations, true);
            Import(level, rows, summary);
            EnsureUniqueIdentities(level);
            return summary;
        }

        private static void PrepareImport(ImportRow row, ChartDependencies.State dependencies, bool paste)
        {
            var original = row.Original;
            var target = dependencies.Find(row.PackageId);
            if (!paste) original.Source = target?.Clone();
            if (row.Error != null) return;
            if (dependencies.Error != null || dependencies.OpaqueRoot != null || dependencies.InvalidRoot != null)
                throw new InvalidOperationException("Unsupported chart dependencies");
            var m = row.Manifest;
            if (original.UnparsedPayload != null || original.NonObjectPayload != null || m == null || m.IsPlaceholder ||
                m.PackageId != row.PackageId || m.DecorationBacked != row.Decoration ||
                (row.Decoration && (row.Source.eventType != LevelEventType.AddDecoration ||
                    row.Source.GetString("decorationImage") != m.DecorationMarker)))
                throw new InvalidOperationException("Invalid carrier, missing or mismatched provider");
            if (!paste && dependencies.Entries.Count != 0 && target == null)
                throw new InvalidOperationException($"Undeclared package '{row.PackageId}'");
            if (paste && target != null && !target.Matches(m))
                throw new InvalidOperationException($"Conflicting destination lock for '{row.PackageId}'");
            var source = original.Source;
            if (source != null && (source.PackageId != m.PackageId || source.Version != original.Version ||
                (!string.IsNullOrEmpty(source.Sha256) && string.IsNullOrEmpty(m.AssemblySha256)) ||
                ((source.Version == m.Version || source.ContentHash != null) && !source.Matches(m))))
                throw new InvalidOperationException($"Source lock mismatch for '{row.PackageId}'");

            var candidate = original.Clone();
            candidate.IsPlaceholder = false;
            candidate.IsCopyPendingReUid = false;
            candidate.PackageId = m.PackageId;
            if (candidate.Version != m.Version && !TryRunPackageMigration(candidate, m, out var reason))
                throw new InvalidOperationException(reason ?? $"No migration from '{candidate.Version}' to '{m.Version}'");
            candidate.Source = ChartDependencies.Entry.For(m, target ?? source);
            if (string.IsNullOrEmpty(candidate.Uid))
            {
                candidate.Uid = StableId.NewUid();
                candidate.OriginalBody = null;
            }
            LevelEvent ev = row.Source;
            if (!row.Decoration)
            {
                var type = EventRegistry.GetVirtualType(m.Id);
                if (!EventRegistry.TryGetByType(type, out var active) || !ReferenceEquals(active, m))
                    throw new InvalidOperationException("Event type not registered for this provider");
                if (ev.eventType != type || candidate.Version != original.Version)
                    ev = new LevelEvent(ev.floor, type) { active = ev.active, visible = ev.visible, locked = ev.locked };
            }
            row.Panel = PreparePanel(ev, m, candidate);
            row.Target = ev;
            row.Candidate = candidate;
        }

        private static void PrepareImports(ChartDependencies.State dependencies, List<ImportRow> rows, bool paste)
        {
            foreach (var row in rows)
            {
                try { PrepareImport(row, dependencies, paste); }
                catch (Exception ex) { row.Error = ex.Message; }
            }
            // A single lock covers actions AND decorations. No staged upgrade may survive
            // a rejected sibling or be visible to validation of a later row in the file.
            foreach (var group in rows.GroupBy(r => r.PackageId, StringComparer.Ordinal))
            {
                if (!group.Any(r => r.Error != null) ||
                    !group.Any(r => r.Manifest != null && r.Original.Version != r.Manifest.Version)) continue;
                foreach (var row in group)
                    if (row.Error == null) row.Error = $"Migration of '{group.Key}' was not committed";
            }
        }

        private static void Import(LevelData level, List<ImportRow> rows, RestoreSummary summary)
        {
            if (rows.Count == 0) return;
            var dependencies = ChartDependencies.Get(level);
            PrepareImports(dependencies, rows, summary == null);
            foreach (var row in rows) CommitRow(row, level, summary);
            if (summary == null) return;
            foreach (var row in rows)
            {
                if (row.Error != null || row.Original.Version == row.Candidate.Version) continue;
                var previous = dependencies.Find(row.PackageId);
                if (previous != null) dependencies.Entries[dependencies.Entries.IndexOf(previous)] = row.Candidate.Source.Clone();
            }
        }

        private static void CommitRow(ImportRow row, LevelData level, RestoreSummary summary)
        {
            var data = row.Error == null ? row.Candidate : row.Original;
            LevelEvent ev;
            if (row.Error == null)
            {
                ev = row.Target;
                ApplyPanel(ev, row.Panel);
                if (summary != null) summary.Restored++;
            }
            else
            {
                data.IsPlaceholder = true;
                data.IsCopyPendingReUid = false;
                ev = row.Source;
                if (!row.Decoration)
                {
                    ev = TryBuildPlaceholderEvent(ev, data) ?? (ev.eventType == LevelEventType.EditorComment ? ev : CommentRow(ev, data));
                    if (ev.eventType == LevelEventType.EditorComment) ev["comment"] = data.ToComment();
                }
                if (summary != null)
                {
                    summary.Placeholders++;
                    summary.Problems.Add($"{data.Id ?? "?"} at {ev.floor}: {row.Error}");
                }
            }
            if (row.Decoration) WriteCarrier(ev, data);
            if (!ReferenceEquals(ev, row.Source)) row.Rows[row.Index] = ev;
            if (level == null) BindCopy(ev, data);
            else Attach(ev, data, level);
        }

        // A paste may remove the destination before the host makes its first copy. Stage
        // independent rows for the whole command, including every floor and decoration.
        internal sealed class PasteBatch
        {
            private readonly List<ImportRow> _rows = new List<ImportRow>();
            internal bool HasRows => _rows.Count != 0;

            internal List<T> Stage<T>(List<T> source, bool decoration) where T : class
            {
                if (source == null) return null;
                var staged = source;
                for (int i = 0; i < source.Count; ++i)
                {
                    if (!(source[i] is LevelEvent ev)) continue;
                    string error = null;
                    var data = TryGetClipboardData(ev, out var bound) ? Capture(ev, bound) : ReadCarrier(ev, decoration, out error);
                    if (data == null)
                    {
                        if (IsVirtual(ev)) throw new InvalidOperationException("Unbound virtual clipboard row");
                        continue;
                    }
                    if (data.UnparsedPayload != null || ev.IsDecoration != decoration || (decoration &&
                        (ev.eventType != LevelEventType.AddDecoration || (data.DecorationImage != null &&
                         data.DecorationImage != ev.GetString("decorationImage")))))
                        throw new InvalidOperationException(error ?? "Invalid clipboard carrier");
                    if (ReferenceEquals(source, staged)) staged = new List<T>(source);
                    // Never run a stale virtual constructor. The target registry chooses the
                    // action type, which the host also reads from this list for ShowPanel.
                    var draft = decoration ? ev.Copy() : CommentRow(ev, data);
                    ((IList)staged)[i] = draft;
                    _rows.Add(new ImportRow(staged, i, decoration, data, error));
                }
                return staged;
            }

            internal void Prepare(LevelData destination, int? floor = null)
            {
                if (!HasRows) return;
                var dependencies = ChartDependencies.Get(destination);
                if (destination == null || dependencies.Error != null || dependencies.WriteBlockReason != null)
                    throw new InvalidOperationException("Destination cannot accept event dependencies");
                PrepareImports(dependencies, _rows, paste: true);
                var locks = new Dictionary<string, ChartDependencies.Entry>(StringComparer.Ordinal);
                void Include(ChartDependencies.Entry entry)
                {
                    if (entry == null) return;
                    locks.TryGetValue(entry.PackageId, out var previous);
                    locks[entry.PackageId] = ChartDependencies.Entry.Merge(previous, entry);
                }
                foreach (var entry in dependencies.Entries) Include(entry);
                foreach (var ev in Rows(destination))
                    if (TryGetData(ev, out var existing)) Include(existing.Source);
                foreach (var row in _rows)
                {
                    if (row.Error == null)
                    {
                        if (floor == 0 && !row.Manifest.AllowFirstFloor)
                            throw new InvalidOperationException($"'{row.Manifest.Id}' cannot be placed on the first floor");
                        Include(row.Candidate.Source);
                    }
                    else
                    {
                        // An unresolved package can travel as a read-only original. A failed
                        // migration cannot be retried one row at a time during AddDecoration.
                        var original = row.Original;
                        if (row.Manifest != null && row.Manifest.PackageId == row.PackageId &&
                            original.Version != row.Manifest.Version)
                            throw new InvalidOperationException(row.Error);
                        Include(original.Source);
                    }
                }
                foreach (var row in _rows) CommitRow(row, null, null);
            }
        }

        private static bool TryGetActiveMigrator(string packageId, out IPackageMigrator migrator)
        {
            migrator = null;
            var pkg = Loading.ChartPackages.Active.FirstOrDefault(p =>
                string.Equals(p.PackageId, packageId, StringComparison.Ordinal));
            if (pkg?.NativeModule is IPackageMigrator m)
            {
                migrator = m;
                return true;
            }
            return false;
        }

        private static bool TryRunPackageMigration(EventInstanceData data, EventManifest manifest, out string error)
        {
            error = null;
            if (!TryGetActiveMigrator(manifest.PackageId, out var migrator))
                return false;
            if (!migrator.CanMigrate(data.Id, data.Version ?? "", manifest.Version ?? ""))
            {
                error = "migrator declined version range";
                return false;
            }
            return RunMigrator(migrator, data, manifest, out error);
        }

        /// <summary>
        /// Runs migration on an isolated clone, preserves untouched JToken values (such as nested
        /// unknown objects) verbatim, and commits ONLY if the migrated payload passes full validation.
        /// </summary>
        private static bool RunMigrator(IPackageMigrator migrator, EventInstanceData data, EventManifest manifest, out string error)
        {
            var originalTokens = new Dictionary<string, JToken>(StringComparer.Ordinal);
            var originalUnwrapped = new Dictionary<string, object>(StringComparer.Ordinal);
            var mutableParams = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in data.Raw)
            {
                var clonedTok = kv.Value?.DeepClone();
                object unwrapped = EventInstanceData.Unwrap(clonedTok);
                originalTokens[kv.Key] = clonedTok;
                originalUnwrapped[kv.Key] = unwrapped;
                mutableParams[kv.Key] = EventInstanceData.Unwrap(kv.Value?.DeepClone());
            }

            if (!migrator.TryMigrate(data.Id, data.Version ?? "", manifest.Version ?? "", mutableParams, out error))
                return false;

            data.Raw.Clear();
            foreach (var kv in mutableParams)
            {
                // Preserve untouched original JToken verbatim (prevents nested objects from flattening to strings).
                if (originalTokens.TryGetValue(kv.Key, out var origTok) &&
                    originalUnwrapped.TryGetValue(kv.Key, out var origVal) &&
                    UnwrappedValuesEqual(origVal, kv.Value))
                {
                    data.Raw[kv.Key] = origTok?.DeepClone();
                }
                else if (kv.Value is JToken jt)
                {
                    data.Raw[kv.Key] = jt.DeepClone();
                }
                else
                {
                    data.Raw[kv.Key] = StorageValue.Canonical(null, kv.Value);
                }
            }
            data.Version = manifest.Version;
            data.PackageId = manifest.PackageId;
            data.OriginalBody = null;
            return true;
        }

        private static bool UnwrappedValuesEqual(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a is IList<object> la && b is IList<object> lb)
            {
                if (la.Count != lb.Count) return false;
                for (int i = 0; i < la.Count; i++)
                    if (!UnwrappedValuesEqual(la[i], lb[i])) return false;
                return true;
            }
            return Equals(a, b);
        }

        private static LevelEvent TryBuildPlaceholderEvent(LevelEvent source, EventInstanceData data)
        {
            if (!EventRegistry.TryGetById(PlaceholderEvent.Id, out var m) || !m.IsPlaceholder) return null;
            var phType = EventRegistry.GetVirtualType(PlaceholderEvent.Id);
            string key = ((int)phType).ToString();
            if (GCS.levelEventsInfo == null || !GCS.levelEventsInfo.ContainsKey(key))
                return null;

            var ph = source.eventType == phType ? source : new LevelEvent(source.floor, phType)
            {
                active = source.active,
                visible = source.visible,
                locked = source.locked
            };
            try
            {
                ph["originalId"] = data.Id ?? "(corrupted)";
                ph["originalVersion"] = data.Version ?? "";
                ph["payloadPreview"] = data.UnparsedPayload ?? data.OriginalBody ?? data.ToPayload();
                ph["angleOffset"] = 0f;
            }
            catch { }
            return ph;
        }
    }
}
