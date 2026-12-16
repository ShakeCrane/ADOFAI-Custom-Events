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
    /// using ConditionalWeakTable (zero synthetic keys in LevelEvent.data!) and immutable cloned
    /// snapshots across LevelEvent.Copy() for atomic Undo/Redo.
    /// </summary>
    public static class LevelStorage
    {
        private static readonly Dictionary<string, EventInstanceData> ByUid =
            new Dictionary<string, EventInstanceData>(StringComparer.Ordinal);

        private static ConditionalWeakTable<LevelEvent, EventInstanceData> ByRef =
            new ConditionalWeakTable<LevelEvent, EventInstanceData>();
        private static ConditionalWeakTable<LevelEvent, object> Detached =
            new ConditionalWeakTable<LevelEvent, object>();
        private static readonly object DetachedMarker = new object();

        public static int AttachedCount => ByUid.Count;

        public static void Clear()
        {
            ByUid.Clear();
            ByRef = new ConditionalWeakTable<LevelEvent, EventInstanceData>();
            Detached = new ConditionalWeakTable<LevelEvent, object>();
        }

        public static bool TryGetData(LevelEvent ev, out EventInstanceData data)
        {
            data = null;
            if (ev == null || Detached.TryGetValue(ev, out _)) return false;
            return ByRef.TryGetValue(ev, out data);
        }

        public static void Attach(LevelEvent ev, EventInstanceData data)
        {
            if (ev == null || data == null) return;
            if (string.IsNullOrEmpty(data.Uid)) data.Uid = StableId.NewUid();
            ByUid[data.Uid] = data;
            ByRef.Remove(ev);
            ByRef.Add(ev, data);
            Detached.Remove(ev);
        }

        public static void Detach(LevelEvent ev)
        {
            if (ev == null) return;
            ByRef.Remove(ev);
            Detached.Remove(ev);
            Detached.Add(ev, DetachedMarker);
        }

        /// <summary>
        /// Clones EventInstanceData when ADOFAI copies a LevelEvent (e.g. during SaveState Undo snapshots
        /// or clipboard copy) so live edits never mutate Undo history. Duplicate UIDs within the same live
        /// level are split by EnsureUniqueIdentities.
        /// </summary>
        internal static void PropagateCopy(LevelEvent source, LevelEvent copy)
        {
            if (source == null || copy == null) return;
            if (!TryGetData(source, out var data)) return;
            var clone = data.Clone();
            ByRef.Remove(copy);
            ByRef.Add(copy, clone);
            Detached.Remove(copy);
        }

        [HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.Copy))]
        internal static class LevelEventCopyPatch
        {
            private static void Postfix(LevelEvent __instance, LevelEvent __result) => PropagateCopy(__instance, __result);
        }

        [HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.CopyShallow))]
        internal static class LevelEventCopyShallowPatch
        {
            private static void Postfix(LevelEvent __instance, LevelEvent __result) => PropagateCopy(__instance, __result);
        }

        /// <summary>Rebinds every live event/decoration in a level to a distinct EventInstanceData and unique Uid.</summary>
        public static void EnsureUniqueIdentities(LevelData level)
        {
            if (level == null) return;
            var seenUids = new HashSet<string>(StringComparer.Ordinal);
            var seenData = new HashSet<EventInstanceData>();

            void ProcessList(List<LevelEvent> list, bool isDecoration)
            {
                if (list == null) return;
                foreach (var ev in list)
                {
                    if (ev == null) continue;
                    EventInstanceData data = null;
                    if (!TryGetData(ev, out data))
                    {
                        if (isDecoration && DecorationCarrier.IsOurs(ev.GetString("decorationImage")) &&
                            DecorationCarrier.TryUnpack(ev.GetString("maskingTarget"), out var recovered))
                        {
                            data = recovered;
                            if (EventRegistry.TryGetById(data.Id, out var m))
                                data.Materialize(m.Params);
                        }
                        else continue;
                    }

                    bool needsNewUid = string.IsNullOrEmpty(data.Uid) || !seenUids.Add(data.Uid);
                    bool needsClone = !seenData.Add(data);
                    if (needsNewUid || needsClone)
                    {
                        string uid = needsNewUid ? StableId.NewUid() : data.Uid;
                        seenUids.Add(uid);
                        data = data.Clone(uid);
                        seenData.Add(data);
                        Attach(ev, data);
                    }
                    else
                    {
                        ByUid[data.Uid] = data;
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
            }

            ProcessList(level.decorations, isDecoration: true);
            ProcessList(level.levelEvents, isDecoration: false);
        }

        /// <summary>Restores both @PEV2 EditorComments and pev2: AddDecoration rows after LevelData.Decode.</summary>
        public static RestoreSummary Restore(LevelData level)
        {
            var summary = new RestoreSummary();
            if (level == null) return summary;

            RestoreActions(level, summary);
            RestoreDecorations(level, summary);
            EnsureUniqueIdentities(level);
            return summary;
        }

        private static void RestoreActions(LevelData level, RestoreSummary summary)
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
                    var ph = BuildPlaceholderEvent(ev.floor, ev.active, data ?? new EventInstanceData { UnparsedPayload = comment, IsPlaceholder = true });
                    level.levelEvents[i] = ph;
                    continue;
                }

                if (EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.IsPlaceholder && !manifest.DecorationBacked)
                {
                    data.Materialize(manifest.Params);
                    var virtualType = (LevelEventType)StableId.FromEventId(manifest.Id);
                    var restored = new LevelEvent(ev.floor, virtualType) { active = ev.active };
                    SeedActionProperties(restored, manifest, data);
                    Attach(restored, data);
                    level.levelEvents[i] = restored;
                    summary.Restored++;
                }
                else
                {
                    data.IsPlaceholder = true;
                    var ph = BuildPlaceholderEvent(ev.floor, ev.active, data);
                    level.levelEvents[i] = ph;
                    summary.Placeholders++;
                    if (!EventRegistry.TryGetById(data.Id, out _))
                        summary.Problems.Add($"floor {ev.floor}: event '{data.Id}' is missing or untrusted (loaded as read-only placeholder)");
                }
            }
        }

        private static void RestoreDecorations(LevelData level, RestoreSummary summary)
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

                if (EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.IsPlaceholder && manifest.DecorationBacked)
                {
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

        private static LevelEvent BuildPlaceholderEvent(int floor, bool active, EventInstanceData data)
        {
            var phType = (LevelEventType)StableId.FromEventId(PlaceholderEvent.Id);
            var ph = new LevelEvent(floor, phType) { active = active };
            try
            {
                ph["originalId"] = data.Id ?? "(corrupted)";
                ph["originalVersion"] = data.Version ?? "";
                ph["payloadPreview"] = data.UnparsedPayload ?? data.ToPayload();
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
                if (!data.Effective.TryGetValue(spec.Name, out var val) || val == null) continue;
                try
                {
                    string panelKey = DecorationParams.PanelKey(manifest, spec.Name);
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
                catch { }
            }
        }

        /// <summary>Pulls edited action parameters back into EventInstanceData and bakes vanilla-safe EditorComments.</summary>
        public static BakeSummary Bake(LevelData level, List<Dictionary<string, object>> encodedActions)
        {
            var summary = new BakeSummary();
            if (level == null || encodedActions == null) return summary;

            EnsureUniqueIdentities(level);

            // Drop any virtual numeric eventType dicts emitted by LevelData.EncodeToDictionary for our custom actions.
            int before = encodedActions.Count;
            encodedActions.RemoveAll(dict =>
            {
                if (dict == null || !dict.TryGetValue("eventType", out var raw)) return false;
                string name = raw?.ToString();
                if (string.IsNullOrEmpty(name)) return false;
                if (int.TryParse(name, out int num) && EventRegistry.TryGetByType((LevelEventType)num, out _))
                    return true;
                if (string.Equals(name, "EditorComment", StringComparison.Ordinal) &&
                    dict.TryGetValue("comment", out var c) && EventInstanceData.IsPevComment(c?.ToString()))
                    return true;
                return false;
            });
            summary.RemovedStale = before - encodedActions.Count;

            if (level.levelEvents == null) return summary;
            foreach (var ev in level.levelEvents)
            {
                if (ev == null || ev.IsDecoration) continue;
                if (!TryGetData(ev, out var data)) continue;

                if (!data.IsPlaceholder && EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.DecorationBacked)
                    ReadBackParams(ev, manifest, data, isDecoration: false);

                var commentDict = new Dictionary<string, object>
                {
                    ["floor"] = ev.floor,
                    ["eventType"] = "EditorComment",
                    ["comment"] = data.ToComment()
                };
                if (!ev.active) commentDict["active"] = false;
                encodedActions.Add(commentDict);
                summary.Written++;
            }
            return summary;
        }

        /// <summary>Builds live read-only snapshots of all attached instances belonging to a package.</summary>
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

        private static void ReadBackParams(LevelEvent ev, EventManifest manifest, EventInstanceData data, bool isDecoration)
        {
            var info = ev.info;
            var dict = ev.GetData();
            if (dict == null) return;
            foreach (var spec in manifest.Params)
            {
                string key = isDecoration ? DecorationParams.PanelKey(manifest, spec.Name) : spec.Name;
                if (!dict.TryGetValue(key, out var live)) continue;
                PropertyInfo pi = null;
                info?.propertiesInfo?.TryGetValue(key, out pi);
                data.Raw[spec.Name] = StorageValue.Canonical(pi, live);
                data.Effective[spec.Name] = EventInstanceData.Unwrap(data.Raw[spec.Name]);
            }
        }
    }
}
