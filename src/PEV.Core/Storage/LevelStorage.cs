using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ADOFAI;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;
using PEV.Model;
using PropertyInfo = ADOFAI.PropertyInfo;
using PEV.Registry;
using PEV.Util;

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
    public static partial class LevelStorage
    {
        private sealed class Binding
        {
            internal EventInstanceData Data;
            internal WeakReference<LevelData> Owner;
            internal bool HasCopyUid;
        }

        private static ConditionalWeakTable<LevelEvent, Binding> ByRef = new ConditionalWeakTable<LevelEvent, Binding>();
        private static readonly ConditionalWeakTable<LevelEvent, EventInstanceData> Clipboard =
            new ConditionalWeakTable<LevelEvent, EventInstanceData>();
        // Survives registry and document teardown without reserving anyone else's numeric IDs.
        private static readonly ConditionalWeakTable<LevelEvent, object> ManagedRows = new ConditionalWeakTable<LevelEvent, object>();
        private static WeakReference<LevelData> _current;
        internal static object Session { get; private set; } = new object();
        internal static LevelData Current => _current != null && _current.TryGetTarget(out var level) ? level : null;
        public static int AttachedCount => Rows(Current).Count(ev => TryGetData(ev, out _));

        private static IEnumerable<LevelEvent> Rows(LevelData level)
        {
            if (level?.levelEvents != null)
                foreach (var ev in level.levelEvents) if (ev != null) yield return ev;
            if (level?.decorations != null)
                foreach (var ev in level.decorations) if (ev != null) yield return ev;
        }

        public static void Clear()
        {
            Session = new object();
            _current = null;
            ByRef = new ConditionalWeakTable<LevelEvent, Binding>();
        }

        private static bool Contains(LevelData level, LevelEvent ev) => ev.IsDecoration
            ? level?.decorations?.Contains(ev) == true : level?.levelEvents?.Contains(ev) == true;

        internal static bool IsEventActive(LevelEvent ev, EventInstanceData data)
        {
            if (ev == null || data == null || data.IsPlaceholder || data.IsCopyPendingReUid ||
                !ByRef.TryGetValue(ev, out var binding) || !ReferenceEquals(binding.Data, data)) return false;
            // Native overwrite uses RemoveAll without calling RemoveEvent. Check membership on
            // every write; merely visiting another chart's index cannot revoke this document.
            return binding.Owner != null && binding.Owner.TryGetTarget(out var owner) &&
                   ReferenceEquals(owner, Current) && Contains(owner, ev);
        }

        public static bool TryGetData(LevelEvent ev, out EventInstanceData data)
        {
            data = null;
            if (ev == null || !ByRef.TryGetValue(ev, out var binding)) return false;
            data = binding.Data;
            return true;
        }

        internal static bool TryGetClipboardData(LevelEvent ev, out EventInstanceData data) =>
            TryGetData(ev, out data) || (ev != null && Clipboard.TryGetValue(ev, out data));

        public static void Attach(LevelEvent ev, EventInstanceData data) => Attach(ev, data, Current);

        internal static void Attach(LevelEvent ev, EventInstanceData data, LevelData level)
        {
            if (ev == null || data == null) return;
            if (string.IsNullOrEmpty(data.Uid))
            {
                data.Uid = StableId.NewUid();
                if (!data.IsPlaceholder) data.OriginalBody = null;
            }
            ManagedRows.GetValue(ev, _ => new object());
            if (data.Source == null && !data.IsPlaceholder && EventRegistry.TryGetById(data.Id, out var manifest) &&
                manifest.PackageId == data.PackageId && (data.Version == null || manifest.Version == data.Version))
            {
                data.Version = manifest.Version;
                data.Source = ChartDependencies.Entry.For(manifest, ChartDependencies.Get(level).Find(data.PackageId));
            }
            ByRef.Remove(ev);
            ByRef.Add(ev, new Binding { Data = data, Owner = level == null ? null : new WeakReference<LevelData>(level) });
        }

        public static void Detach(LevelEvent ev)
        {
            if (ev != null) ByRef.Remove(ev);
        }

        private static void Activate(LevelData level)
        {
            if (ReferenceEquals(level, Current)) return;
            Session = new object();
            _current = level == null ? null : new WeakReference<LevelData>(level);
        }

        internal static void ReconcileActiveIndex(LevelData level)
        {
            Activate(level);
            EnsureUniqueIdentities(level);
        }

        internal static bool IsVirtualTypeRange(int typeNum) => EventRegistry.TryGetByType((LevelEventType)typeNum, out _);

        private static bool IsVirtual(LevelEvent ev) => ManagedRows.TryGetValue(ev, out _) ||
            EventRegistry.TryGetByType(ev.eventType, out _);

        private static EventInstanceData Capture(LevelEvent source, EventInstanceData data)
        {
            var copy = data.Clone();
            if (!data.IsCopyPendingReUid && TryProvider(source, data, out var manifest))
                ReadBackParams(source, manifest, copy);
            return copy;
        }

        private static void BindCopy(LevelEvent copy, EventInstanceData data, bool hasCopyUid = false)
        {
            data.IsCopyPendingReUid = true;
            Attach(copy, data, null);
            if (hasCopyUid && ByRef.TryGetValue(copy, out var binding)) binding.HasCopyUid = true;
            Clipboard.Remove(copy);
            Clipboard.Add(copy, data);
        }

        private static bool TryInterceptMissingProviderCopy(LevelEvent source, out LevelEvent portable)
        {
            portable = null;
            if (source == null || source.IsDecoration || !TryGetClipboardData(source, out var data)) return false;
            bool placeholder = data.IsPlaceholder && EventRegistry.TryGetByType(source.eventType, out var type) && type.IsPlaceholder;
            if (source.eventType == LevelEventType.EditorComment || ((placeholder || TryProvider(source, data, out _)) &&
                GCS.levelEventTypeString.TryGetValue(source.eventType, out var key) && GCS.levelEventsInfo.ContainsKey(key)))
                return false;
            var clone = Capture(source, data);
            clone.IsPlaceholder = true;
            portable = CommentRow(source, clone);
            BindCopy(portable, clone);
            return true;
        }

        private static LevelEvent CommentRow(LevelEvent source, EventInstanceData data)
        {
            var row = new LevelEvent(source.floor, LevelEventType.EditorComment)
            {
                active = source.active, visible = source.visible, locked = source.locked
            };
            row["comment"] = data.ToComment();
            return row;
        }

        internal static void PropagateCopy(LevelEvent source, LevelEvent copy)
        {
            if (copy == null || !TryGetClipboardData(source, out var data)) return;
            copy.active = source.active;
            copy.visible = source.visible;
            copy.locked = source.locked;
            BindCopy(copy, Capture(source, data));
        }

        internal static void FinishEditorCopy(LevelEvent source, LevelEvent copy)
        {
            if (copy == null) return;
            if (!TryGetData(copy, out var data))
            {
                PropagateCopy(source, copy);
                if (!TryGetData(copy, out data)) return;
            }
            var clone = data.Clone(StableId.NewUid());
            BindCopy(copy, clone, hasCopyUid: true);
            if (copy.IsDecoration) WriteCarrier(copy, clone);
            else if (copy.eventType == LevelEventType.EditorComment) copy["comment"] = clone.ToComment();
        }

        // LevelData.Copy is a document snapshot (including undo), not an insertion. Keep UIDs
        // and detached state until that exact snapshot becomes current. Plugin copies its lock.
        [HarmonyPatch(typeof(LevelData), nameof(LevelData.Copy))]
        private static class HistoryCopyPatch
        {
            private static void Postfix(LevelData __result)
            {
                foreach (var ev in Rows(__result))
                    if (TryGetData(ev, out var data)) data.IsCopyPendingReUid = false;
            }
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


        public static void EnsureUniqueIdentities(LevelData level)
        {
            if (level == null) return;
            if (Current == null) Activate(level);
            // Reserve all non-copy identities first, even if the paste was inserted earlier.
            var used = new HashSet<string>(StringComparer.Ordinal);
            var pending = new List<(List<LevelEvent> Rows, int Index, bool Decoration, Binding Binding)>();
            string Reserve(string uid)
            {
                while (string.IsNullOrEmpty(uid) || !used.Add(uid)) uid = StableId.NewUid();
                return uid;
            }
            void Scan(List<LevelEvent> rows, bool decoration)
            {
                if (rows == null) return;
                for (int i = 0; i < rows.Count; ++i)
                {
                    var ev = rows[i];
                    if (ev == null || !ByRef.TryGetValue(ev, out var binding)) continue;
                    var data = binding.Data;
                    if (data.IsCopyPendingReUid)
                    {
                        pending.Add((rows, i, decoration, binding));
                        continue;
                    }
                    if (!used.Add(data.Uid))
                    {
                        data = data.Clone(Reserve(null));
                        Attach(ev, data, level);
                        if (decoration) WriteCarrier(ev, data);
                        else if (ev.eventType == LevelEventType.EditorComment) ev["comment"] = data.ToComment();
                    }
                    else if (binding.Owner == null || !binding.Owner.TryGetTarget(out var owner) || !ReferenceEquals(level, owner))
                        binding.Owner = new WeakReference<LevelData>(level);
                }
            }
            Scan(level.levelEvents, false);
            Scan(level.decorations, true);
            if (pending.Count == 0) return;
            var copies = new List<ImportRow>(pending.Count);
            foreach (var item in pending)
            {
                var data = item.Binding.Data;
                var uid = Reserve(item.Binding.HasCopyUid ? data.Uid : null);
                copies.Add(new ImportRow(item.Rows, item.Index, item.Decoration, data.Clone(uid)));
            }
            Import(level, copies, null);
        }

        internal static bool TryProvider(LevelEvent ev, EventInstanceData data, out EventManifest manifest)
        {
            manifest = null;
            if (ev == null || data == null || data.IsPlaceholder || string.IsNullOrEmpty(data.Id) ||
                !EventRegistry.TryGetById(data.Id, out var m) || m.IsPlaceholder || m.PackageId != data.PackageId ||
                m.Version != data.Version || data.Source?.Matches(m) != true || m.DecorationBacked != ev.IsDecoration) return false;
            if (ev.IsDecoration)
            {
                if (ev.eventType != LevelEventType.AddDecoration || ev.GetString("decorationImage") != m.DecorationMarker) return false;
            }
            else if (ev.eventType != LevelEventType.EditorComment &&
                (!EventRegistry.TryGetByType(ev.eventType, out var actual) || !ReferenceEquals(m, actual))) return false;
            manifest = m;
            return true;
        }

        private static string PanelKey(EventManifest manifest, ParamSpec spec) =>
            manifest.DecorationBacked ? DecorationParams.PanelKey(manifest, spec.Name) : spec.Name;

        private static object Project(LevelEvent ev, ParamSpec spec, string key, object value)
        {
            PropertyInfo info = null;
            ev.info?.propertiesInfo?.TryGetValue(key, out info);
            if (!ParamCoercion.TryParameter(spec, info, value, out var projected, out var error))
                throw new InvalidOperationException($"Invalid parameter '{spec.Name}': {error}");
            return projected;
        }

        // Prepare all fields before changing an existing AddDecoration. Failed migration or
        // validation must leave both the old carrier and the host property bag untouched.
        private static Dictionary<string, object> PreparePanel(LevelEvent ev, EventManifest manifest, EventInstanceData data)
        {
            data.Materialize(manifest.Params);
            data.Panel.Clear();
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var spec in manifest.Params)
            {
                if (EventManifest.IsReservedParam(manifest.Kind, spec.Name))
                    throw new InvalidOperationException($"Reserved parameter '{spec.Name}'");
                string key = PanelKey(manifest, spec);
                if (!data.Raw.TryGetValue(spec.Name, out var raw) && spec.Default == null) continue;
                object projected = Project(ev, spec, key, (object)raw ?? spec.Default);
                values.Add(key, projected);
                data.Panel.Add(spec.Name, StorageValue.Canonical(null, projected));
            }
            if (!manifest.DecorationBacked)
            {
                if (data.ActionTag.Length != 0) values["tag"] = data.ActionTag;
                if (!values.ContainsKey("angleOffset")) values["angleOffset"] = 0f;
            }
            return values;
        }

        private static void ApplyPanel(LevelEvent ev, Dictionary<string, object> values)
        {
            foreach (var field in values)
            {
                ev[field.Key] = field.Value;
                if (ev.disabled != null) ev.disabled[field.Key] = false;
            }
        }

        internal static void SeedActionProperties(LevelEvent ev, EventManifest manifest, EventInstanceData data) =>
            ApplyPanel(ev, PreparePanel(ev, manifest, data));

        internal static void SeedDecorationProperties(LevelEvent ev, EventManifest manifest, EventInstanceData data) =>
            ApplyPanel(ev, PreparePanel(ev, manifest, data));

        private static void ReadBackParams(LevelEvent ev, EventManifest manifest, EventInstanceData data)
        {
            var fields = ev.GetData();
            if (fields == null) return;
            foreach (var spec in manifest.Params)
            {
                string key = PanelKey(manifest, spec);
                if (!fields.TryGetValue(key, out var live)) continue;
                var value = StorageValue.Canonical(null, Project(ev, spec, key, live));
                if (!data.Panel.TryGetValue(spec.Name, out var before))
                {
                    object input = data.Raw.TryGetValue(spec.Name, out var raw) ? raw : spec.Default;
                    if (input != null) before = StorageValue.Canonical(null, Project(ev, spec, key, input));
                    data.Panel[spec.Name] = before;
                }
                if (JToken.DeepEquals(before, value)) continue;
                data.Panel[spec.Name] = value;
                data.Raw[spec.Name] = value.DeepClone();
                data.Effective[spec.Name] = EventInstanceData.Unwrap(value);
                data.OriginalBody = null;
            }
            if (!manifest.DecorationBacked && fields.TryGetValue("tag", out var tag) && tag is string text && text != data.ActionTag)
            {
                data.ExtraTopLevel["tag"] = text;
                data.OriginalBody = null;
            }
        }

        private static bool TryRead(LevelEvent ev, out EventInstanceData data, out EventManifest manifest)
        {
            manifest = null;
            if (!TryGetData(ev, out data) || data.IsCopyPendingReUid || !TryProvider(ev, data, out manifest)) return false;
            try { ReadBackParams(ev, manifest, data); return true; }
            catch (InvalidOperationException) { return false; } // Save still validates and reports the offending field.
        }

        internal static List<IParamSnapshot> CollectSnapshots(LevelData level, string packageId = null)
        {
            var list = new List<IParamSnapshot>();
            foreach (var ev in Rows(level))
            {
                if (!TryRead(ev, out var data, out var manifest)) continue;
                if (packageId == null || manifest.PackageId == packageId)
                    list.Add(new ParamSnapshotImpl(ev, data, manifest));
            }
            return list;
        }

        internal static bool TryCreateMutation(LevelEvent ev, out IParamMutation mutation, out EventManifest manifest)
        {
            mutation = null;
            if (!TryRead(ev, out var data, out manifest)) return false;
            mutation = new ParamMutationImpl(ev, data, manifest);
            return true;
        }

        internal static bool TryCreateSnapshot(LevelEvent ev, out IParamSnapshot snapshot, out EventManifest manifest)
        {
            snapshot = null;
            if (!TryRead(ev, out var data, out manifest)) return false;
            snapshot = new ParamSnapshotImpl(ev, data, manifest);
            return true;
        }
    }
}
