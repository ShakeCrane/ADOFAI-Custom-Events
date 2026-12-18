using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Editor;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Model;
using PEV.Registry;
using PEV.Util;
using PEV.Storage;

namespace PEV.Editor
{
    /// <summary>
    /// Surface 3: Native ADOFAI Undo/Redo transaction host and structural editor bridge.
    /// SelectedInstances strictly returns frozen IParamSnapshot objects (never castable to IParamMutation).
    /// </summary>
    internal sealed class EditorHostImpl : IEditorHost
    {
        internal static readonly EditorHostImpl Instance = new EditorHostImpl();

        public string ResourceOwnerId => null;

        public bool IsInEditor => ADOBase.isLevelEditor && ADOBase.editor != null;

        private static readonly System.Reflection.FieldInfo UnsavedChangesField =
            AccessTools.Field(typeof(scnEditor), "_unsavedChanges");

        internal static bool HasUnsavedChanges(scnEditor editor)
        {
            if (editor == null || UnsavedChangesField == null) return false;
            try { return (bool)UnsavedChangesField.GetValue(editor); }
            catch { return false; }
        }

        internal static bool IsEditorPlayMode(scnEditor editor)
        {
            if (editor == null) return false;
            var ctrl = ADOBase.controller;
            if (ctrl == null) return false;
            try { return editor.playMode; }
            catch { return false; }
        }

        internal static bool IsEditing(scnEditor editor) => editor != null && !IsEditorPlayMode(editor);

        public bool IsPlayingInEditor => IsEditorPlayMode(ADOBase.editor);

        public int CurrentFloor
        {
            get
            {
                var editor = ADOBase.editor;
                if (editor == null) return 0;
                try
                {
                    if (editor.selectedFloors != null && editor.selectedFloors.Count > 0 && editor.selectedFloors[0] != null)
                        return editor.selectedFloors[0].seqID;
                }
                catch { }
                return 0;
            }
        }

        public IReadOnlyList<IParamSnapshot> AllInstances
        {
            get
            {
                var level = ADOBase.editor?.levelData;
                return level == null ? Array.Empty<IParamSnapshot>() : (IReadOnlyList<IParamSnapshot>)LevelStorage.CollectSnapshots(level);
            }
        }

        public IReadOnlyList<IParamSnapshot> SelectedInstances
        {
            get
            {
                var editor = ADOBase.editor;
                if (editor == null) return Array.Empty<IParamSnapshot>();
                var list = new List<IParamSnapshot>();
                try
                {
                    if (editor.selectedDecorations != null)
                    {
                        foreach (var ev in editor.selectedDecorations)
                            if (LevelStorage.TryCreateSnapshot(ev, out var snap, out _))
                                list.Add(snap);
                    }
                    var ip = editor.levelEventsPanel;
                    var selEv = ip != null && ip.showInspector ? ip.selectedEvent : null;
                    if (selEv != null && !selEv.IsDecoration && LevelStorage.TryCreateSnapshot(selEv, out var actionSnap, out _))
                        list.Add(actionSnap);
                }
                catch { }
                return list;
            }
        }

        public IDisposable BeginTransaction(string label = null) => new EditorSaveStateTransaction(label);

        public void NotifyPreviewDirty(EventUid? uid = null) => EditorPreviewHost.MarkDirty(uid);

        public void ReportDiagnostic(DiagnosticLevel level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Plugin.Log($"[Editor:{level}] {message}");
            if (level >= DiagnosticLevel.Warning)
            {
                EditorReport.Add("Event", message);
                EditorReport.Schedule();
            }
        }

        internal static bool AllowsFloor(EventManifest manifest, int floor, int count) =>
            manifest != null && !manifest.IsPlaceholder && floor >= 0 && floor < count &&
            (floor != 0 || manifest.AllowFirstFloor);

        internal static bool CanPlace(scnEditor editor, EventManifest manifest, int floor) =>
            AllowsFloor(manifest, floor, editor.floors?.Count ?? 0) && editor.floors[floor] != null &&
            editor.floors[floor].seqID == floor;

        private static bool CanEdit(scnEditor editor) => IsEditing(editor) && editor.levelData != null &&
            ReferenceEquals(editor.levelData, LevelStorage.Current);

        public EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams = null)
        {
            if (string.IsNullOrEmpty(eventId) || !EventRegistry.TryGetById(eventId, out var manifest)) return null;
            return Place(ADOBase.editor, manifest, floor, initialParams);
        }

        // No write to the level, undo stack or UID index until every supplied value and default
        // has survived the same host projection used by the loader and mutation handles.
        internal static EventInstanceData PrepareRow(LevelEvent row, EventManifest manifest,
            IReadOnlyDictionary<string, object> initialParams)
        {
            var data = new EventInstanceData
            {
                Id = manifest.Id, PackageId = manifest.PackageId, Version = manifest.Version, Uid = StableId.NewUid()
            };
            if (initialParams != null)
            {
                foreach (var kv in initialParams)
                {
                    var spec = manifest.Params.Find(p => p.Name == kv.Key);
                    if (spec == null || spec.Type == "Note" || EventManifest.IsReservedParam(manifest.Kind, kv.Key))
                        throw new ArgumentException($"Not a writable parameter: '{kv.Key}'");
                    var key = manifest.DecorationBacked ? DecorationParams.PanelKey(manifest, kv.Key) : kv.Key;
                    row.info.propertiesInfo.TryGetValue(key, out var pi);
                    if (!ParamCoercion.TryParameter(spec, pi, kv.Value, out var value, out var reason))
                        throw new ArgumentException($"Invalid '{kv.Key}': {reason}");
                    data.Raw.Add(spec.Name, StorageValue.Canonical(null, value));
                }
            }
            if (manifest.DecorationBacked) LevelStorage.SeedDecorationProperties(row, manifest, data);
            else LevelStorage.SeedActionProperties(row, manifest, data);
            return data;
        }

        internal static EventUid? Place(scnEditor editor, EventManifest manifest, int? floor,
            IReadOnlyDictionary<string, object> initialParams)
        {
            if (!CanEdit(editor) || manifest.IsPlaceholder ||
                (floor.HasValue ? !CanPlace(editor, manifest, floor.Value) : !manifest.DecorationBacked)) return null;
            try
            {
                var row = manifest.DecorationBacked ? DecorationPlacement.Draft(editor, manifest, floor)
                    : new LevelEvent(floor.Value, EventRegistry.GetVirtualType(manifest.Id));
                var data = PrepareRow(row, manifest, initialParams);
                return Insert(editor, new[] { (row, data) }) ? new EventUid(data.Uid) : (EventUid?)null;
            }
            catch (Exception e)
            {
                Plugin.Log($"CreateInstance('{manifest.Id}', {floor}) failed: {e.Message}");
                return null;
            }
        }

        private static bool Find(scnEditor editor, EventUid uid, out LevelEvent row, out EventManifest manifest)
        {
            row = null;
            manifest = null;
            if (!CanEdit(editor) || !uid.IsValid) return false;
            var level = editor.levelData;
            foreach (var ev in level.levelEvents.Concat(level.decorations))
            {
                if (!LevelStorage.TryGetData(ev, out var data) || data.Uid != uid.Value) continue;
                if (row != null || !LevelStorage.IsEventActive(ev, data) ||
                    !LevelStorage.TryProvider(ev, data, out manifest)) return false;
                row = ev;
            }
            return row != null;
        }

        private static bool Contains(LevelData level, LevelEvent row) =>
            row.IsDecoration ? level.decorations.Contains(row) : level.levelEvents.Contains(row);

        private static void Add(scnEditor editor, LevelEvent row, EventInstanceData data, int index = -1)
        {
            LevelStorage.Attach(row, data, editor.levelData);
            if (row.IsDecoration)
            {
                row["maskingTarget"] = DecorationCarrier.Pack(data);
                if (row.disabled != null) row.disabled["maskingTarget"] = false;
                editor.AddDecoration(row, index);
            }
            else if (index < 0) editor.levelData.levelEvents.Add(row);
            else editor.levelData.levelEvents.Insert(index, row);
            if (!LevelStorage.TryCreateMutation(row, out var handle, out _) || !handle.IsAlive || handle.Uid.Value != data.Uid)
                throw new InvalidOperationException("Inserted row was not bound to the active document");
        }

        private static bool Insert(scnEditor editor, IReadOnlyList<(LevelEvent row, EventInstanceData data)> batch)
        {
            return Edit(editor, "insert", () =>
            {
                foreach (var item in batch) Add(editor, item.row, item.data);
            }, () =>
            {
                for (int i = batch.Count - 1; i >= 0; i--)
                {
                    var row = batch[i].row;
                    if (Contains(editor.levelData, row)) editor.RemoveEvent(row, false);
                    LevelStorage.Detach(row);
                }
            }, batch.Select(item => item.row));
        }

        public IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids)
        {
            var editor = ADOBase.editor;
            if (uids == null || uids.Count == 0 || !CanEdit(editor)) return Array.Empty<EventUid>();
            var batch = new List<(LevelEvent row, EventInstanceData data)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var uid in uids)
                {
                    if (!seen.Add(uid.Value) || !Find(editor, uid, out var src, out var manifest) ||
                        (!(src.IsDecoration && src.floor == -1) && !CanPlace(editor, manifest, src.floor)) ||
                        !LevelStorage.TryCreateSnapshot(src, out _, out _) || !LevelStorage.TryGetData(src, out var data))
                        return Array.Empty<EventUid>();
                    var copy = src.Copy();
                    if (copy == null || copy.eventType != src.eventType || copy.floor != src.floor) return Array.Empty<EventUid>();
                    batch.Add((copy, data.Clone(StableId.NewUid())));
                }
                if (batch.Count > 0 && Insert(editor, batch)) return batch.Select(b => new EventUid(b.data.Uid)).ToArray();
            }
            catch (Exception e) { Plugin.Log("DuplicateInstances failed: " + e.Message); }
            return Array.Empty<EventUid>();
        }

        public bool DeleteInstance(EventUid uid)
        {
            var editor = ADOBase.editor;
            if (!Find(editor, uid, out var row, out _) || !LevelStorage.TryGetData(row, out var data)) return false;
            var level = editor.levelData;
            int index = row.IsDecoration ? level.decorations.IndexOf(row) : level.levelEvents.IndexOf(row);
            return Edit(editor, "delete", () =>
            {
                editor.RemoveEvent(row, false);
                if (Contains(level, row)) throw new InvalidOperationException("Host did not remove the requested row");
                LevelStorage.Detach(row);
            }, () =>
            {
                if (Contains(level, row)) LevelStorage.Attach(row, data, level);
                else Add(editor, row, data, index);
            }, new[] { row });
        }

        public bool MoveInstance(EventUid uid, int targetFloor)
        {
            var editor = ADOBase.editor;
            if (!Find(editor, uid, out var row, out var manifest) || !CanPlace(editor, manifest, targetFloor)) return false;
            int before = row.floor;
            return before == targetFloor || Edit(editor, "move", () => row.floor = targetFloor,
                () => row.floor = before, new[] { row }, before);
        }

        public bool SetTag(EventUid uid, string tag)
        {
            var editor = ADOBase.editor;
            if (!Find(editor, uid, out var row, out _)) return false;
            string value = tag ?? string.Empty;
            bool hadValue = row.GetData().TryGetValue("tag", out var previous);
            bool disabled = false;
            bool hadFlag = row.disabled?.TryGetValue("tag", out disabled) == true;
            if (hadValue && Equals(previous, value) && !disabled) return true;
            return Edit(editor, "set-tag", () =>
            {
                row["tag"] = value;
                if (row.disabled != null) row.disabled["tag"] = false;
                if (!LevelStorage.TryCreateSnapshot(row, out var snapshot, out _) || snapshot.Tag != value)
                    throw new InvalidOperationException("Tag did not round-trip through the panel");
            }, () =>
            {
                if (hadValue) row["tag"] = previous; else row.GetData().Remove("tag");
                if (hadFlag) row.disabled["tag"] = disabled; else row.disabled?.Remove("tag");
            }, new[] { row });
        }

        public bool SetEnabled(EventUid uid, bool enabled)
        {
            var editor = ADOBase.editor;
            if (!Find(editor, uid, out var row, out _)) return false;
            bool before = row.active;
            return before == enabled || Edit(editor, "set-enabled", () => row.active = enabled,
                () => row.active = before, new[] { row });
        }

        public void SelectInstances(IReadOnlyList<EventUid> uids)
        {
            var editor = ADOBase.editor;
            if (!CanEdit(editor)) return;
            var rows = new List<LevelEvent>();
            foreach (var uid in uids ?? Array.Empty<EventUid>())
            {
                if (!Find(editor, uid, out var row, out var manifest) || rows.Contains(row) ||
                    (!row.IsDecoration && (!CanPlace(editor, manifest, row.floor) || uids.Count != 1 || editor.levelEventsPanel == null)))
                {
                    Plugin.Log("Selection requires a single live action or a set of live decorations");
                    return;
                }
                rows.Add(row);
            }
            try
            {
                editor.DeselectAllDecorations();
                if (rows.Count == 1 && !rows[0].IsDecoration)
                {
                    editor.SelectFloor(editor.floors[rows[0].floor], false);
                    editor.levelEventsPanel.ShowPanelOfEvent(rows[0]);
                }
                else
                {
                    editor.DeselectFloors(true);
                    for (int i = 0; i < rows.Count; ++i)
                        editor.SelectDecoration(rows[i], jumpToDecoration: false, showPanel: i == rows.Count - 1, ignoreDeselection: true);
                }
                InspectorSlotHost.InvalidateSelection();
                EditorPreviewHost.MarkDirty(null);
            }
            catch (Exception e) { Plugin.Log("SelectInstances failed: " + e.Message); }
        }

        private static bool Edit(scnEditor editor, string label, Action apply, Action rollback,
            IEnumerable<LevelEvent> rows, int previousFloor = -1)
        {
            if (!CanEdit(editor)) return false;
            var level = editor.levelData;
            try
            {
                LevelStorage.SyncDecorations(level);
                using (var transaction = new EditorSaveStateTransaction(label, operation: true))
                {
                    if (!transaction.Valid) return false;
                    try
                    {
                        apply();
                        LevelStorage.SyncDecorations(level);
                        transaction.Complete();
                    }
                    catch
                    {
                        if (ReferenceEquals(editor.levelData, level))
                        {
                            rollback();
                            LevelStorage.SyncDecorations(level);
                        }
                        throw;
                    }
                    finally
                    {
                        if (ReferenceEquals(editor.levelData, level)) Refresh(editor, rows, previousFloor);
                    }
                }
                return true;
            }
            catch (Exception e) { Plugin.Log($"{label} failed: {e.Message}"); return false; }
        }

        private static void Refresh(scnEditor editor, IEnumerable<LevelEvent> rows, int previousFloor)
        {
            EditorPreviewHost.MarkDirty(null);
            InspectorSlotHost.InvalidateSelection();
            try
            {
                var floors = new HashSet<int> { previousFloor };
                foreach (var row in rows)
                    if (!row.IsDecoration) floors.Add(row.floor);
                    else if (Contains(editor.levelData, row)) editor.UpdateDecorationObject(row);
                if (floors.Count == 1 && previousFloor == -1) return;
                editor.ApplyEventsToFloors();
                foreach (int floor in floors)
                    if (floor >= 0 && floor < editor.floors.Count) editor.ShowEventIndicators(editor.floors[floor]);
                editor.DecideInspectorTabsAtSelected();
            }
            catch (Exception e) { Plugin.Log("Editor refresh failed: " + e.Message); }
        }

        // v2's public IDisposable groups native undo records; it cannot signal an exception in
        // the caller's using block. Structural operations explicitly complete only on success.
        private sealed class EditorSaveStateTransaction : IDisposable
        {
            [ThreadStatic] private static EditorSaveStateTransaction _current;
            private readonly EditorSaveStateTransaction _parent;
            private readonly LevelData _level;
            private readonly object _session;
            private readonly bool _operation;
            private readonly IDisposable _scope;
            private bool _changed, _disposed;
            internal bool Valid => _scope != null && !_disposed && ReferenceEquals(_session, LevelStorage.Session) &&
                ReferenceEquals(_level, ADOBase.editor?.levelData);
            internal void Complete() => _changed = true;
            internal static void NoteWrite()
            {
                if (_current != null && !_current._operation && _current.Valid) _current.Complete();
            }

            internal EditorSaveStateTransaction(string label, bool operation = false)
            {
                var editor = ADOBase.editor;
                if (!CanEdit(editor) || _current?._operation == true) return;
                _parent = _current;
                _level = editor.levelData;
                _session = LevelStorage.Session;
                _operation = operation;
                try
                {
                    _scope = new SaveStateScope(editor, clearRedo: true, dataHasChanged: true, skipSaving: false);
                    _current = this;
                }
                catch (Exception e) { Plugin.Log($"SaveStateScope({label ?? "edit"}) start failed: {e.Message}"); }
            }

            public void Dispose()
            {
                if (_scope == null || _disposed) return;
                bool commit = _changed && Valid;
                _disposed = true;
                if (ReferenceEquals(_current, this))
                    do { _current = _current._parent; } while (_current?._disposed == true);
                try
                {
                    try { if (commit && !_operation) LevelStorage.SyncDecorations(_level); }
                    finally { _scope.Dispose(); }
                }
                catch (Exception e) { Plugin.Log("SaveStateScope close failed: " + e.Message); return; }
                if (!commit) return;
                if (_current?.Valid == true) { _current.Complete(); return; }
                EditorPreviewHost.BroadcastTransaction(EditorTransactionKind.Commit);
                InspectorSlotHost.BroadcastTransaction(EditorTransactionKind.Commit);
            }
        }

        [HarmonyPatch(typeof(LevelEvent), "set_Item")]
        private static class PanelWritePatch
        {
            private static void Postfix(LevelEvent __instance)
            {
                if (!LevelStorage.TryGetData(__instance, out var data) || data.IsCopyPendingReUid) return;
                EditorSaveStateTransaction.NoteWrite();
                EditorPreviewHost.MarkDirty(null);
                InspectorSlotHost.InvalidateSelection();
            }
        }

        [HarmonyPatch(typeof(scnEditor), "UndoOrRedo", new[] { typeof(bool) })]
        private static class UndoRedoBroadcastPatch
        {
            private static void Prefix(scnEditor __instance, out LevelData __state) =>
                __state = __instance?.levelData;

            private static void Postfix(scnEditor __instance, bool redo, LevelData __state)
            {
                try
                {
                    // Only broadcast when Undo/Redo actually replaced LevelData (not on empty history no-op).
                    if (__instance?.levelData == null || ReferenceEquals(__instance.levelData, __state)) return;
                    LevelStorage.ReconcileActiveIndex(__instance.levelData);
                    Loading.ChartPackages.UpdateActiveLevel(__instance.levelData);
                    var kind = redo ? EditorTransactionKind.Redo : EditorTransactionKind.Undo;
                    EditorPreviewHost.BroadcastTransaction(kind);
                    InspectorSlotHost.BroadcastTransaction(kind);
                }
                catch (Exception e)
                {
                    Plugin.Log("Undo/Redo broadcast failed: " + e.Message);
                }
            }
        }
    }

}
