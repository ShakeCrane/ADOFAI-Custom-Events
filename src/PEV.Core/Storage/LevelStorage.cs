using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Model;
using PEV.Registry;
using PEV.Util;
using PropertyInfo = ADOFAI.PropertyInfo;

namespace PEV.Storage
{
    public sealed class RestoreSummary
    {
        public int Restored;
        public int Placeholders;
        public readonly List<string> Problems = new List<string>();
        public override string ToString() => $"restored={Restored}, placeholders={Placeholders}, problems={Problems.Count}";
    }

    public sealed class BakeSummary
    {
        public int Written;
        public int RemovedStale;
        public override string ToString() => $"written={Written}, removedStale={RemovedStale}";
    }

    /// <summary>
    /// Surface 1: Persistence & Identity.
    /// Bridges vanilla-safe EditorComment(@PEV2) & AddDecoration(pev2:) carriers to live LevelEvents
    /// with lossless round-trip preservation, cross-chart clipboard survival, strict provider/version
    /// compatibility checks, and two-pass UID resolution that never steals an original instance's UID.
    /// </summary>
    public static class LevelStorage
    {
        private static readonly Dictionary<string, EventInstanceData> ByUid =
            new Dictionary<string, EventInstanceData>(StringComparer.Ordinal);

        private static readonly HashSet<LevelEvent> ActiveEvents = new HashSet<LevelEvent>();

        private static ConditionalWeakTable<LevelEvent, EventInstanceData> ByRef =
            new ConditionalWeakTable<LevelEvent, EventInstanceData>();
        private static ConditionalWeakTable<LevelEvent, object> Detached =
            new ConditionalWeakTable<LevelEvent, object>();

        /// <summary>
        /// Weakly survives LevelStorage.Clear() across chart switches so editor clipboard items
        /// pasted into another chart keep their complete self-contained identity and parameters.
        /// </summary>
        private static readonly ConditionalWeakTable<LevelEvent, EventInstanceData> ClipboardByRef =
            new ConditionalWeakTable<LevelEvent, EventInstanceData>();

        private static readonly object DetachedMarker = new object();

        public static int AttachedCount => ByUid.Count;

        public static void Clear()
        {
            ByUid.Clear();
            ActiveEvents.Clear();
            ByRef = new ConditionalWeakTable<LevelEvent, EventInstanceData>();
            Detached = new ConditionalWeakTable<LevelEvent, object>();
        }

        internal static bool IsEventActive(LevelEvent ev, EventInstanceData data)
        {
            if (ev == null || data == null || data.IsPlaceholder) return false;
            if (!ActiveEvents.Contains(ev)) return false;
            if (!TryGetData(ev, out var live) || !ReferenceEquals(live, data)) return false;
            return !string.IsNullOrEmpty(data.Uid) &&
                   ByUid.TryGetValue(data.Uid, out var mapped) &&
                   ReferenceEquals(mapped, data);
        }

        public static bool TryGetData(LevelEvent ev, out EventInstanceData data)
        {
            data = null;
            if (ev == null || Detached.TryGetValue(ev, out _)) return false;
            return ByRef.TryGetValue(ev, out data);
        }

        internal static bool TryGetClipboardData(LevelEvent ev, out EventInstanceData data)
        {
            data = null;
            if (ev == null) return false;
            if (TryGetData(ev, out data)) return true;
            return ClipboardByRef.TryGetValue(ev, out data);
        }

        public static void Attach(LevelEvent ev, EventInstanceData data)
        {
            if (ev == null || data == null) return;
            if (string.IsNullOrEmpty(data.Uid)) data.Uid = StableId.NewUid();
            ByUid[data.Uid] = data;
            ActiveEvents.Add(ev);
            ByRef.Remove(ev);
            ByRef.Add(ev, data);
            Detached.Remove(ev);
        }

        public static void Detach(LevelEvent ev)
        {
            if (ev == null) return;
            ActiveEvents.Remove(ev);
            if (ByRef.TryGetValue(ev, out var existing))
            {
                if (!string.IsNullOrEmpty(existing.Uid) &&
                    ByUid.TryGetValue(existing.Uid, out var mapped) &&
                    ReferenceEquals(mapped, existing))
                {
                    ByUid.Remove(existing.Uid);
                }
            }
            ByRef.Remove(ev);
            Detached.Remove(ev);
            Detached.Add(ev, DetachedMarker);
        }

        /// <summary>Rebuilds the live ByUid and ActiveEvents index strictly from objects currently alive in the given level.</summary>
        internal static void ReconcileActiveIndex(LevelData level)
        {
            ByUid.Clear();
            ActiveEvents.Clear();
            if (level == null) return;
            void Scan(List<LevelEvent> list)
            {
                if (list == null) return;
                foreach (var ev in list)
                {
                    if (ev != null && TryGetData(ev, out var d) && !string.IsNullOrEmpty(d.Uid))
                    {
                        ByUid[d.Uid] = d;
                        ActiveEvents.Add(ev);
                    }
                }
            }
            Scan(level.decorations);
            Scan(level.levelEvents);
        }

        internal static bool IsVirtualTypeRange(int typeNum) =>
            typeNum >= 0x40000000 && typeNum <= 0x7FFFFFFE;

        internal static bool IsProviderCompatibleForCopy(EventInstanceData data, EventManifest manifest)
        {
            if (data == null || manifest == null || manifest.IsPlaceholder) return false;
            if (!string.IsNullOrEmpty(data.PackageId) &&
                !string.Equals(data.PackageId, manifest.PackageId, StringComparison.Ordinal))
                return false;
            if (HasIncompatibleParameterTypes(data, manifest, out _)) return false;
            return true;
        }

        private static bool TryInterceptMissingProviderCopy(LevelEvent source, out LevelEvent portable)
        {
            portable = null;
            if (source == null || source.IsDecoration) return false;
            if (!IsVirtualTypeRange((int)source.eventType)) return false;

            bool hasTypeMapping = GCS.levelEventTypeString != null &&
                                  GCS.levelEventTypeString.TryGetValue(source.eventType, out string key) &&
                                  GCS.levelEventsInfo != null &&
                                  GCS.levelEventsInfo.ContainsKey(key);

            bool providerValid = hasTypeMapping;
            if (TryGetClipboardData(source, out var clipData))
            {
                if (!EventRegistry.TryGetById(clipData.Id, out var manifest) ||
                    !IsProviderCompatibleForCopy(clipData, manifest))
                {
                    providerValid = false;
                }
            }

            if (providerValid) return false;
            if (!TryGetClipboardData(source, out var fallbackData)) return false;

            var clone = fallbackData.Clone();
            clone.IsPlaceholder = true;
            clone.IsCopyPendingReUid = true;
            var commentEv = new LevelEvent(source.floor, LevelEventType.EditorComment);
            commentEv["comment"] = clone.ToComment();
            commentEv.active = source.active;
            commentEv.visible = source.visible;
            commentEv.locked = source.locked;
            ByRef.Remove(commentEv);
            ByRef.Add(commentEv, clone);
            Detached.Remove(commentEv);
            ClipboardByRef.Remove(commentEv);
            ClipboardByRef.Add(commentEv, clone.Clone());
            portable = commentEv;
            return true;
        }

        /// <summary>
        /// Clones EventInstanceData when ADOFAI copies a LevelEvent (Undo snapshots or clipboard copy).
        /// Persists a copy in ClipboardByRef so cross-chart paste survives LevelStorage.Clear().
        /// Marks the clone as IsCopyPendingReUid so EnsureUniqueIdentities always preserves the original's UID.
        /// </summary>
        internal static void PropagateCopy(LevelEvent source, LevelEvent copy)
        {
            if (source == null || copy == null) return;
            if (!TryGetClipboardData(source, out var data)) return;
            var clone = data.Clone();
            clone.IsCopyPendingReUid = true;
            ByRef.Remove(copy);
            ByRef.Add(copy, clone);
            Detached.Remove(copy);
            ClipboardByRef.Remove(copy);
            ClipboardByRef.Add(copy, clone.Clone());
        }

        [HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.Copy))]
        internal static class LevelEventCopyPatch
        {
            private static bool Prefix(LevelEvent __instance, ref LevelEvent __result)
            {
                if (TryInterceptMissingProviderCopy(__instance, out var portable))
                {
                    __result = portable;
                    return false;
                }
                return true;
            }
            private static void Postfix(LevelEvent __instance, LevelEvent __result, bool __runOriginal)
            {
                if (__runOriginal) PropagateCopy(__instance, __result);
            }
        }

        [HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.CopyShallow))]
        internal static class LevelEventCopyShallowPatch
        {
            private static bool Prefix(LevelEvent __instance, ref LevelEvent __result)
            {
                if (TryInterceptMissingProviderCopy(__instance, out var portable))
                {
                    __result = portable;
                    return false;
                }
                return true;
            }
            private static void Postfix(LevelEvent __instance, LevelEvent __result, bool __runOriginal)
            {
                if (__runOriginal) PropagateCopy(__instance, __result);
            }
        }

        /// <summary>
        /// Rebinds every live event/decoration in a level to a distinct EventInstanceData and unique Uid.
        /// Two-pass resolution guarantees originals ALWAYS retain their original UID even if a pasted copy
        /// is inserted ahead of the original in level.decorations or level.levelEvents.
        /// </summary>
        public static void EnsureUniqueIdentities(LevelData level)
        {
            if (level == null) return;
            var seenUids = new HashSet<string>(StringComparer.Ordinal);
            var seenData = new HashSet<EventInstanceData>();

            void CollectCandidates(List<LevelEvent> list, bool isDecoration, List<(LevelEvent Ev, EventInstanceData Data, bool IsDeco)> items)
            {
                if (list == null) return;
                foreach (var ev in list)
                {
                    if (ev == null) continue;
                    EventInstanceData data;
                    if (!TryGetData(ev, out data))
                    {
                        if (isDecoration && DecorationCarrier.IsOurs(ev.GetString("decorationImage")) &&
                            DecorationCarrier.TryUnpack(ev.GetString("maskingTarget"), out var recovered))
                        {
                            data = recovered;
                            if (EventRegistry.TryGetById(data.Id, out var m) && !m.IsPlaceholder)
                                data.Materialize(m.Params);
                            Attach(ev, data);
                        }
                        else continue;
                    }
                    items.Add((ev, data, isDecoration));
                }
            }

            var all = new List<(LevelEvent Ev, EventInstanceData Data, bool IsDeco)>();
            CollectCandidates(level.decorations, isDecoration: true, all);
            CollectCandidates(level.levelEvents, isDecoration: false, all);

            ByUid.Clear();

            // Pass 1: Non-copy originals claim their existing UIDs first regardless of list order.
            foreach (var item in all)
            {
                if (item.Data.IsCopyPendingReUid) continue;
                BindUnique(item.Ev, item.Data, item.IsDeco, seenUids, seenData);
            }

            // Pass 2: Copies (including Undo snapshots and pasted duplicates) claim free UIDs or get new ones.
            foreach (var item in all)
            {
                if (!item.Data.IsCopyPendingReUid) continue;
                item.Data.IsCopyPendingReUid = false;
                BindUnique(item.Ev, item.Data, item.IsDeco, seenUids, seenData);
            }
        }

        private static void BindUnique(
            LevelEvent ev,
            EventInstanceData data,
            bool isDecoration,
            HashSet<string> seenUids,
            HashSet<EventInstanceData> seenData)
        {
            bool needsNewUid = string.IsNullOrEmpty(data.Uid) || !seenUids.Add(data.Uid);
            bool needsClone = !seenData.Add(data);
            if (needsNewUid || needsClone)
            {
                string uid = needsNewUid ? StableId.NewUid() : data.Uid;
                seenUids.Add(uid);
                data = data.Clone(uid);
                data.IsCopyPendingReUid = false;
                if (needsNewUid) data.OriginalBody = null;
                seenData.Add(data);
                Attach(ev, data);
            }
            else
            {
                Attach(ev, data);
            }

            if (isDecoration)
            {
                try
                {
                    ev["maskingTarget"] = DecorationCarrier.Pack(data);
                    if (ev.disabled != null) ev.disabled["maskingTarget"] = false;
                }
                catch { }
            }
        }

        /// <summary>Restores both @PEV2 EditorComments and pev2: AddDecoration rows after LevelData.Decode.</summary>
        public static RestoreSummary Restore(LevelData level)
        {
            var summary = new RestoreSummary();
            if (level == null) return summary;

            var depState = ChartDependencies.Get(level);
            RestoreActions(level, depState, summary);
            RestoreDecorations(level, depState, summary);
            EnsureUniqueIdentities(level);
            return summary;
        }

        private static bool IsProviderCompatible(
            EventInstanceData data,
            EventManifest manifest,
            ChartDependencies.State depState,
            out string reason)
        {
            reason = null;
            if (manifest == null || manifest.IsPlaceholder)
            {
                reason = "package missing or untrusted";
                return false;
            }

            // 1. Explicit pkg in instance payload must match manifest.PackageId.
            if (!string.IsNullOrEmpty(data.PackageId) &&
                !string.Equals(data.PackageId, manifest.PackageId, StringComparison.Ordinal))
            {
                reason = $"provider mismatch: instance belongs to '{data.PackageId}' but '{manifest.PackageId}' provides '{data.Id}'";
                return false;
            }

            // 2. If the chart declared pev.packages[], verify this provider is among declared packages
            //    (when there are declared entries and none matches manifest.PackageId, refuse silent hijack).
            bool versionDiffers = !string.IsNullOrEmpty(data.Version) &&
                                  !string.IsNullOrEmpty(manifest.Version) &&
                                  !string.Equals(data.Version, manifest.Version, StringComparison.Ordinal);

            IPackageMigrator upgradeMigrator = null;
            bool canMigrateUpgrade = versionDiffers &&
                                     TryGetActiveMigrator(manifest.PackageId, out upgradeMigrator) &&
                                     upgradeMigrator.CanMigrate(data.Id, data.Version, manifest.Version);

            if (depState != null && depState.Entries.Count > 0)
            {
                var declared = depState.Entries.FirstOrDefault(e =>
                    string.Equals(e.PackageId, manifest.PackageId, StringComparison.Ordinal));
                if (declared == null)
                {
                    reason = $"provider '{manifest.PackageId}' is not declared in chart dependencies (declared: {string.Join(", ", depState.Entries.Select(e => e.PackageId))})";
                    return false;
                }
                if (!string.IsNullOrEmpty(declared.Sha256) && !string.IsNullOrEmpty(manifest.AssemblySha256) &&
                    !string.Equals(declared.Sha256, manifest.AssemblySha256, StringComparison.OrdinalIgnoreCase))
                {
                    // Same-version binary change or cross-version change without a matching migrator is rejected.
                    // When the user has trusted a newer package version that explicitly declares CanMigrate for
                    // (declared.Version -> manifest.Version), allow atomic staged migration to run below.
                    bool declaredVersionDiffers = !string.IsNullOrEmpty(declared.Version) &&
                                                  !string.Equals(declared.Version, manifest.Version, StringComparison.Ordinal);
                    if (!(declaredVersionDiffers && canMigrateUpgrade))
                    {
                        reason = $"SHA-256 mismatch for '{manifest.PackageId}': chart declared {declared.Sha256.Substring(0, Math.Min(12, declared.Sha256.Length))}...";
                        return false;
                    }
                }
            }

            // 3. Explicit version migration hook (S3 / F02): run atomically on a staged clone and
            //    validate compatibility BEFORE committing so failed migrations never mutate original data.
            if (canMigrateUpgrade)
            {
                if (!RunMigrator(upgradeMigrator, data, manifest, out string migErr))
                {
                    reason = $"migration failed for '{data.Id}' ({data.Version} -> {manifest.Version}): {migErr ?? "unknown error"}";
                    return false;
                }
            }

            // 4. Verify parameter type compatibility after optional migration; if still incompatible,
            //    attempt migration once more (for same-version schema fixes) or hold read-only.
            if (HasIncompatibleParameterTypes(data, manifest, out string badParam))
            {
                if (!TryRunPackageMigration(data, manifest, out string migErr) ||
                    HasIncompatibleParameterTypes(data, manifest, out badParam))
                {
                    reason = $"incompatible parameter '{badParam}' (instance v={data.Version}, package v={manifest.Version}): {migErr ?? "no migrator"}";
                    return false;
                }
            }

            return true;
        }

        private static bool IsExactInt32Token(Newtonsoft.Json.Linq.JToken tok)
        {
            if (tok == null) return false;
            if (tok.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
            {
                try
                {
                    decimal d = Convert.ToDecimal(((Newtonsoft.Json.Linq.JValue)tok).Value, System.Globalization.CultureInfo.InvariantCulture);
                    return d >= int.MinValue && d <= int.MaxValue && decimal.Truncate(d) == d;
                }
                catch { return false; }
            }
            if (tok.Type == Newtonsoft.Json.Linq.JTokenType.Float)
            {
                double d = Convert.ToDouble(((Newtonsoft.Json.Linq.JValue)tok).Value, System.Globalization.CultureInfo.InvariantCulture);
                return !double.IsNaN(d) && !double.IsInfinity(d) &&
                       d >= int.MinValue && d <= int.MaxValue && Math.Truncate(d) == d;
            }
            if (tok.Type == Newtonsoft.Json.Linq.JTokenType.String)
            {
                return int.TryParse(tok.ToString(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out _);
            }
            return false;
        }

        private static bool IsFiniteFloatToken(Newtonsoft.Json.Linq.JToken tok)
        {
            if (tok == null) return false;
            if (tok.Type == Newtonsoft.Json.Linq.JTokenType.Integer || tok.Type == Newtonsoft.Json.Linq.JTokenType.Float)
            {
                try
                {
                    double d = Convert.ToDouble(((Newtonsoft.Json.Linq.JValue)tok).Value, System.Globalization.CultureInfo.InvariantCulture);
                    return !double.IsNaN(d) && !double.IsInfinity(d) && !float.IsInfinity((float)d);
                }
                catch { return false; }
            }
            if (tok.Type == Newtonsoft.Json.Linq.JTokenType.String)
            {
                return float.TryParse(tok.ToString(), System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo.InvariantCulture, out float parsed) &&
                       !float.IsNaN(parsed) && !float.IsInfinity(parsed);
            }
            return false;
        }

        private static bool HasIncompatibleParameterTypes(EventInstanceData data, EventManifest manifest, out string badParam)
        {
            badParam = null;
            if (data.NonObjectPayload != null)
            {
                badParam = "p";
                return true;
            }
            if (manifest?.Params == null) return false;

            foreach (var spec in manifest.Params)
            {
                if (!data.Raw.TryGetValue(spec.Name, out var tok) || tok == null || tok.Type == Newtonsoft.Json.Linq.JTokenType.Null)
                    continue;

                string t = spec.Type ?? "";
                if (t.Equals("Int", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsExactInt32Token(tok))
                    {
                        badParam = spec.Name;
                        return true;
                    }
                }
                else if (t.Equals("Float", StringComparison.OrdinalIgnoreCase) ||
                         t.Equals("Rating", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsFiniteFloatToken(tok))
                    {
                        badParam = spec.Name;
                        return true;
                    }
                }
                else if (t.Equals("Bool", StringComparison.OrdinalIgnoreCase) &&
                         tok.Type != Newtonsoft.Json.Linq.JTokenType.Boolean)
                {
                    string s = tok.Type == Newtonsoft.Json.Linq.JTokenType.String ? tok.ToString() : "";
                    if (!bool.TryParse(s, out _) &&
                        !s.Equals("Enabled", StringComparison.OrdinalIgnoreCase) &&
                        !s.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        badParam = spec.Name;
                        return true;
                    }
                }
                else if (t.Equals("Vector2", StringComparison.OrdinalIgnoreCase) ||
                         t.Equals("FloatPair", StringComparison.OrdinalIgnoreCase))
                {
                    if (!(tok is Newtonsoft.Json.Linq.JArray arr && arr.Count >= 2 &&
                          IsFiniteFloatToken(arr[0]) && IsFiniteFloatToken(arr[1])))
                    {
                        badParam = spec.Name;
                        return true;
                    }
                }
                else if (t.Equals("Tile", StringComparison.OrdinalIgnoreCase))
                {
                    if (!(tok is Newtonsoft.Json.Linq.JArray arr && arr.Count >= 2 && IsExactInt32Token(arr[0])))
                    {
                        badParam = spec.Name;
                        return true;
                    }
                }
                else if (t.Equals("Choice", StringComparison.OrdinalIgnoreCase) &&
                         spec.Options != null && spec.Options.Count > 0)
                {
                    string s = tok.Type == Newtonsoft.Json.Linq.JTokenType.String ? tok.ToString() : "";
                    if (!spec.Options.Any(o => string.Equals(o, s, StringComparison.OrdinalIgnoreCase)))
                    {
                        badParam = spec.Name;
                        return true;
                    }
                }
            }
            return false;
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
            var originalTokens = new Dictionary<string, Newtonsoft.Json.Linq.JToken>(StringComparer.Ordinal);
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

            var candidate = data.Clone();
            candidate.Raw.Clear();
            foreach (var kv in mutableParams)
            {
                // Preserve untouched original JToken verbatim (prevents nested objects from flattening to strings).
                if (originalTokens.TryGetValue(kv.Key, out var origTok) &&
                    originalUnwrapped.TryGetValue(kv.Key, out var origVal) &&
                    UnwrappedValuesEqual(origVal, kv.Value))
                {
                    candidate.Raw[kv.Key] = origTok?.DeepClone();
                }
                else if (kv.Value is Newtonsoft.Json.Linq.JToken jt)
                {
                    candidate.Raw[kv.Key] = jt.DeepClone();
                }
                else
                {
                    candidate.Raw[kv.Key] = StorageValue.Canonical(null, kv.Value);
                }
            }
            candidate.Version = manifest.Version;
            candidate.PackageId = manifest.PackageId;

            if (HasIncompatibleParameterTypes(candidate, manifest, out string badParam))
            {
                error = $"migrated parameter '{badParam}' is incompatible with '{manifest.Id}' v{manifest.Version}";
                return false;
            }

            // Atomic commit only after validation succeeded!
            data.Raw.Clear();
            foreach (var kv in candidate.Raw)
                data.Raw[kv.Key] = kv.Value?.DeepClone();
            data.Version = candidate.Version;
            data.PackageId = candidate.PackageId;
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

        private static void RestoreActions(LevelData level, ChartDependencies.State depState, RestoreSummary summary)
        {
            if (level.levelEvents == null) return;
            for (int i = 0; i < level.levelEvents.Count; i++)
            {
                var ev = level.levelEvents[i];
                if (ev == null || ev.eventType != LevelEventType.EditorComment) continue;
                string comment = ev.GetString("comment");
                if (!EventInstanceData.IsPevComment(comment)) continue;

                var data = EventInstanceData.ParseComment(comment, out string err);
                if (data == null || data.UnparsedPayload != null)
                {
                    summary.Placeholders++;
                    summary.Problems.Add($"floor {ev.floor}: unparseable PEV2 comment ({err})");
                    var ph = TryBuildPlaceholderEvent(ev, data ?? new EventInstanceData { UnparsedPayload = comment, IsPlaceholder = true });
                    if (ph != null) level.levelEvents[i] = ph;
                    else Attach(ev, data ?? new EventInstanceData { UnparsedPayload = comment, IsPlaceholder = true });
                    continue;
                }

                if (EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.IsPlaceholder && !manifest.DecorationBacked)
                {
                    if (!IsProviderCompatible(data, manifest, depState, out string compatErr))
                    {
                        data.IsPlaceholder = true;
                        summary.Placeholders++;
                        summary.Problems.Add($"floor {ev.floor}: event '{data.Id}' held read-only ({compatErr})");
                        var ph = TryBuildPlaceholderEvent(ev, data);
                        if (ph != null) level.levelEvents[i] = ph;
                        else Attach(ev, data);
                        continue;
                    }

                    data.PackageId = manifest.PackageId;
                    data.Materialize(manifest.Params);
                    var virtualType = EventRegistry.GetVirtualType(manifest.Id);
                    var restored = new LevelEvent(ev.floor, virtualType)
                    {
                        active = ev.active,
                        visible = ev.visible,
                        locked = ev.locked
                    };
                    SeedActionProperties(restored, manifest, data);
                    Attach(restored, data);
                    level.levelEvents[i] = restored;
                    summary.Restored++;
                }
                else
                {
                    data.IsPlaceholder = true;
                    summary.Placeholders++;
                    if (!EventRegistry.TryGetById(data.Id, out _))
                        summary.Problems.Add($"floor {ev.floor}: event '{data.Id}' is missing or untrusted (loaded as read-only placeholder)");
                    var ph = TryBuildPlaceholderEvent(ev, data);
                    if (ph != null) level.levelEvents[i] = ph;
                    else Attach(ev, data);
                }
            }
        }

        private static void RestoreDecorations(LevelData level, ChartDependencies.State depState, RestoreSummary summary)
        {
            if (level.decorations == null) return;
            foreach (var row in level.decorations)
            {
                if (row == null || row.eventType != LevelEventType.AddDecoration) continue;
                string img = row.GetString("decorationImage");
                if (!DecorationCarrier.IsOurs(img)) continue;
                string payload = row.GetString("maskingTarget");
                if (!DecorationCarrier.TryUnpack(payload, out var data))
                {
                    summary.Problems.Add($"decoration carrier '{img}' has invalid payload");
                    continue;
                }

                // Verify decorationImage marker suffix matches payload event ID.
                string expectedMarker = DecorationCarrier.MarkerPrefix + data.Id;
                if (!string.Equals(img, expectedMarker, StringComparison.OrdinalIgnoreCase))
                {
                    data.IsPlaceholder = true;
                    Attach(row, data);
                    summary.Placeholders++;
                    summary.Problems.Add($"decoration carrier marker '{img}' does not match payload id '{data.Id}'; held read-only");
                    continue;
                }

                if (EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.IsPlaceholder && manifest.DecorationBacked)
                {
                    if (!IsProviderCompatible(data, manifest, depState, out string compatErr))
                    {
                        data.IsPlaceholder = true;
                        Attach(row, data);
                        summary.Placeholders++;
                        summary.Problems.Add($"decoration '{data.Id}' held read-only ({compatErr})");
                        continue;
                    }

                    data.PackageId = manifest.PackageId;
                    data.Materialize(manifest.Params);
                    SeedDecorationProperties(row, manifest, data);
                    Attach(row, data);
                    summary.Restored++;
                }
                else
                {
                    data.IsPlaceholder = true;
                    Attach(row, data);
                    summary.Placeholders++;
                }
            }
        }

        private static LevelEvent TryBuildPlaceholderEvent(LevelEvent source, EventInstanceData data)
        {
            var phType = EventRegistry.GetVirtualType(PlaceholderEvent.Id);
            string key = ((int)phType).ToString();
            if (GCS.levelEventsInfo == null || !GCS.levelEventsInfo.ContainsKey(key))
                return null;

            var ph = new LevelEvent(source.floor, phType)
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
            Attach(ph, data);
            return ph;
        }

        internal static void SeedActionProperties(LevelEvent ev, EventManifest manifest, EventInstanceData data)
        {
            var info = ev.info;
            foreach (var spec in manifest.Params)
            {
                if (!data.Effective.TryGetValue(spec.Name, out var val) || val == null) continue;
                try
                {
                    PropertyInfo pi = null;
                    info?.propertiesInfo?.TryGetValue(spec.Name, out pi);
                    ev[spec.Name] = ParamCoercion.Coerce(pi, val);
                    if (ev.disabled != null) ev.disabled[spec.Name] = false;
                }
                catch { }
            }
            try
            {
                if (ev.Get<object>("angleOffset") == null) ev["angleOffset"] = 0f;
            }
            catch { }
        }

        internal static void SeedDecorationProperties(LevelEvent row, EventManifest manifest, EventInstanceData data)
        {
            var info = row.info;
            foreach (var spec in manifest.Params)
            {
                if (EventManifest.IsReservedDecorationParam(spec.Name)) continue;
                if (!data.Effective.TryGetValue(spec.Name, out var val) || val == null) continue;
                try
                {
                    string panelKey = DecorationParams.PanelKey(manifest, spec.Name);
                    if (EventManifest.IsReservedDecorationParam(panelKey)) continue;
                    PropertyInfo pi = null;
                    info?.propertiesInfo?.TryGetValue(panelKey, out pi);
                    row[panelKey] = ParamCoercion.Coerce(pi, val);
                    if (row.disabled != null) row.disabled[panelKey] = false;
                }
                catch { }
            }
        }

        /// <summary>Pulls edited parameter values from AddDecoration panel rows back into maskingTarget.</summary>
        public static void SyncDecorations(LevelData level)
        {
            if (level?.decorations == null) return;
            EnsureUniqueIdentities(level);
            foreach (var row in level.decorations)
            {
                if (row == null || !TryGetData(row, out var data)) continue;
                if (!data.IsPlaceholder && EventRegistry.TryGetById(data.Id, out var manifest) && manifest.DecorationBacked)
                {
                    ReadBackParams(row, manifest, data, isDecoration: true);
                    row["decorationImage"] = DecorationCarrier.MarkerFor(manifest);
                }
                try
                {
                    row["maskingTarget"] = DecorationCarrier.Pack(data);
                    if (row.disabled != null) row.disabled["maskingTarget"] = false;
                }
                catch (Exception e)
                {
                    throw new InvalidOperationException(
                        $"Cannot save chart: failed updating decoration carrier for '{data.Id}' uid={data.Uid}: {e.Message}", e);
                }
            }
        }

        /// <summary>
        /// Replaces virtual numeric custom action rows IN PLACE with vanilla-safe EditorComments,
        /// preserving exact relative ordering with native events and never deleting unparsed EditorComments.
        /// Enforces bidirectional integrity: throws if any virtual numeric row lacks backing data OR if
        /// any live virtual custom action is missing from encodedActions (aborting save before silent loss).
        /// </summary>
        public static BakeSummary Bake(LevelData level, List<Dictionary<string, object>> encodedActions)
        {
            var summary = new BakeSummary();
            if (level == null) return summary;

            EnsureUniqueIdentities(level);

            // Group custom virtual actions by (floor, eventType) preserving exact author order within each bucket.
            var buckets = new Dictionary<(int Floor, int TypeNum), Queue<LevelEvent>>();
            int expectedVirtualCount = 0;
            if (level.levelEvents != null)
            {
                foreach (var ev in level.levelEvents)
                {
                    if (ev == null || ev.IsDecoration) continue;
                    bool isVirtual = EventRegistry.TryGetByType(ev.eventType, out _) || IsVirtualTypeRange((int)ev.eventType);
                    if (isVirtual || TryGetData(ev, out _))
                    {
                        var key = (ev.floor, (int)ev.eventType);
                        if (!buckets.TryGetValue(key, out var q))
                            buckets[key] = q = new Queue<LevelEvent>();
                        q.Enqueue(ev);
                        if (isVirtual && ev.floor >= 0)
                            expectedVirtualCount++;
                    }
                }
            }

            if (encodedActions == null)
            {
                if (expectedVirtualCount > 0)
                {
                    throw new InvalidOperationException(
                        $"Cannot save chart: encoded actions list is null while {expectedVirtualCount} live custom action(s) exist; aborting save to prevent silent data loss.");
                }
                return summary;
            }

            for (int i = 0; i < encodedActions.Count; i++)
            {
                var dict = encodedActions[i];
                if (dict == null || !dict.TryGetValue("eventType", out var rawType)) continue;
                string typeStr = rawType?.ToString();
                if (string.IsNullOrEmpty(typeStr)) continue;

                // Match BOTH currently registered custom types AND any bare numeric ID in PEV's virtual range
                // so a cleared/desynced registry can never silently write raw numeric eventType IDs to disk!
                if (!int.TryParse(typeStr, out int num) ||
                    (!EventRegistry.TryGetByType((LevelEventType)num, out _) && !IsVirtualTypeRange(num)))
                    continue;

                int floor = 0;
                if (dict.TryGetValue("floor", out var rawFloor) && rawFloor != null)
                {
                    try { floor = Convert.ToInt32(rawFloor, System.Globalization.CultureInfo.InvariantCulture); }
                    catch { }
                }

                LevelEvent matched = null;
                if (buckets.TryGetValue((floor, num), out var bucket) && bucket.Count > 0)
                    matched = bucket.Dequeue();

                if (matched == null || !TryGetData(matched, out var data))
                {
                    // Last-chance recovery from clipboard table if pasted across charts without CopyEventPatch.
                    if (matched != null && TryGetClipboardData(matched, out var clipData))
                    {
                        data = clipData.Clone(StableId.NewUid());
                        Attach(matched, data);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Cannot save chart: custom event type '{num}' at encoded index {i} is missing backing PEV data; aborting save to prevent silent data loss.");
                    }
                }

                if (!data.IsPlaceholder && EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.DecorationBacked)
                    ReadBackParams(matched, manifest, data, isDecoration: false);

                var commentDict = new Dictionary<string, object>
                {
                    ["floor"] = matched.floor,
                    ["eventType"] = "EditorComment",
                    ["comment"] = data.ToComment()
                };
                if (!matched.active) commentDict["active"] = false;
                if (!matched.visible) commentDict["visible"] = false;
                if (matched.locked) commentDict["locked"] = true;

                encodedActions[i] = commentDict;
                summary.RemovedStale++;
                summary.Written++;
            }

            // Reverse-direction integrity check (F05): ensure no eligible live virtual custom action was silently dropped!
            int droppedCount = 0;
            foreach (var kv in buckets)
            {
                if (!IsVirtualTypeRange(kv.Key.TypeNum) && !EventRegistry.TryGetByType((LevelEventType)kv.Key.TypeNum, out _))
                    continue;
                while (kv.Value.Count > 0)
                {
                    var rem = kv.Value.Dequeue();
                    if (rem.floor >= 0)
                        droppedCount++;
                }
            }
            if (droppedCount > 0)
            {
                throw new InvalidOperationException(
                    $"Cannot save chart: {droppedCount} live custom action(s) were missing from encoded actions; aborting save to prevent silent data loss.");
            }

            return summary;
        }

        /// <summary>Builds immutable read-only snapshots of all attached instances belonging to a package.</summary>
        internal static List<IParamSnapshot> CollectSnapshots(LevelData level, string packageId = null)
        {
            var list = new List<IParamSnapshot>();
            if (level == null) return list;

            void Scan(List<LevelEvent> events, bool isDecoration)
            {
                if (events == null) return;
                foreach (var ev in events)
                {
                    if (ev == null || !TryGetData(ev, out var data) || data.IsPlaceholder) continue;
                    if (!EventRegistry.TryGetById(data.Id, out var manifest) || manifest.IsPlaceholder) continue;
                    // Strictly verify instance PackageId matches manifest.PackageId to prevent cross-provider hijack!
                    if (!string.IsNullOrEmpty(data.PackageId) &&
                        !string.Equals(data.PackageId, manifest.PackageId, StringComparison.Ordinal))
                        continue;
                    if (packageId != null && !string.Equals(manifest.PackageId, packageId, StringComparison.Ordinal)) continue;
                    ReadBackParams(ev, manifest, data, isDecoration);
                    list.Add(new ParamSnapshotImpl(ev, data, manifest));
                }
            }

            Scan(level.decorations, isDecoration: true);
            Scan(level.levelEvents, isDecoration: false);
            return list;
        }

        internal static bool TryCreateMutation(LevelEvent ev, out IParamMutation mutation, out EventManifest manifest)
        {
            mutation = null;
            manifest = null;
            if (ev == null || !TryGetData(ev, out var data) || data.IsPlaceholder) return false;
            if (!EventRegistry.TryGetById(data.Id, out manifest) || manifest.IsPlaceholder) return false;
            ReadBackParams(ev, manifest, data, ev.IsDecoration);
            mutation = new ParamMutationImpl(ev, data, manifest);
            return true;
        }

        internal static bool TryCreateSnapshot(LevelEvent ev, out IParamSnapshot snapshot, out EventManifest manifest)
        {
            snapshot = null;
            manifest = null;
            if (ev == null || !TryGetData(ev, out var data) || data.IsPlaceholder) return false;
            if (!EventRegistry.TryGetById(data.Id, out manifest) || manifest.IsPlaceholder) return false;
            ReadBackParams(ev, manifest, data, ev.IsDecoration);
            snapshot = new ParamSnapshotImpl(ev, data, manifest);
            return true;
        }

        private static void ReadBackParams(LevelEvent ev, EventManifest manifest, EventInstanceData data, bool isDecoration)
        {
            var info = ev.info;
            var dict = ev.GetData();
            if (dict == null) return;
            foreach (var spec in manifest.Params)
            {
                if (isDecoration && EventManifest.IsReservedDecorationParam(spec.Name)) continue;
                string key = isDecoration ? DecorationParams.PanelKey(manifest, spec.Name) : spec.Name;
                if (isDecoration && EventManifest.IsReservedDecorationParam(key)) continue;
                if (!dict.TryGetValue(key, out var live)) continue;
                PropertyInfo pi = null;
                info?.propertiesInfo?.TryGetValue(key, out pi);
                var canonical = StorageValue.Canonical(pi, live);
                if (!data.Raw.TryGetValue(spec.Name, out var prev) || !Newtonsoft.Json.Linq.JToken.DeepEquals(prev, canonical))
                {
                    data.Raw[spec.Name] = canonical;
                    data.OriginalBody = null;
                }
                data.Effective[spec.Name] = EventInstanceData.Unwrap(canonical);
            }
        }
    }
}
