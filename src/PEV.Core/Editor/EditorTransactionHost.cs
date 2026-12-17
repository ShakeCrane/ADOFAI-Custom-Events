using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Editor;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Registry;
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

        public EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams = null)
        {
            var editor = ADOBase.editor;
            var level = editor?.levelData;
            if (editor == null || level == null || string.IsNullOrEmpty(eventId)) return null;
            if (!EventRegistry.TryGetById(eventId, out var manifest) || manifest.IsPlaceholder) return null;

            try
            {
                var virtualType = EventRegistry.GetVirtualType(manifest.Id);
                LevelEvent created = null;
                if (manifest.DecorationBacked)
                {
                    var before = new HashSet<LevelEvent>(level.decorations ?? Enumerable.Empty<LevelEvent>());
                    editor.AddEventAtSelected(virtualType);
                    created = level.decorations?.FirstOrDefault(d => d != null && !before.Contains(d));
                    if (created != null && floor >= 0) created.floor = floor;
                }
                else
                {
                    var addMethod = AccessTools.Method(typeof(scnEditor), "AddEvent", new[] { typeof(int), typeof(LevelEventType) });
                    var before = new HashSet<LevelEvent>(level.levelEvents ?? Enumerable.Empty<LevelEvent>());
                    addMethod?.Invoke(editor, new object[] { Math.Max(0, floor), virtualType });
                    created = level.levelEvents?.LastOrDefault(e => e != null && !before.Contains(e));
                }

                if (created == null || !LevelStorage.TryCreateMutation(created, out var mut, out _))
                    return null;

                if (initialParams != null)
                {
                    foreach (var kv in initialParams)
                        mut.TrySet(kv.Key, kv.Value, out _);
                }
                EditorPreviewHost.MarkDirty(mut.Uid);
                return mut.Uid;
            }
            catch (Exception e)
            {
                Plugin.Log($"CreateInstance('{eventId}', {floor}) failed: {e.Message}");
                return null;
            }
        }

        public bool DeleteInstance(EventUid uid)
        {
            var editor = ADOBase.editor;
            var level = editor?.levelData;
            if (editor == null || level == null || !uid.IsValid) return false;
            var target = FindLiveEventByUid(level, uid);
            if (target == null) return false;
            try
            {
                var rem = AccessTools.Method(typeof(scnEditor), "RemoveEvent", new[] { typeof(LevelEvent), typeof(bool) });
                if (rem != null)
                {
                    rem.Invoke(editor, new object[] { target, true });
                    EditorPreviewHost.MarkDirty(uid);
                    return true;
                }
            }
            catch (Exception e) { Plugin.Log($"DeleteInstance({uid}) failed: {e.Message}"); }
            return false;
        }

        public bool MoveInstance(EventUid uid, int targetFloor)
        {
            var editor = ADOBase.editor;
            var level = editor?.levelData;
            if (editor == null || level == null || !uid.IsValid || targetFloor < 0) return false;
            var target = FindLiveEventByUid(level, uid);
            if (target == null) return false;
            try
            {
                using (BeginTransaction("move-instance"))
                {
                    target.floor = targetFloor;
                }
                EditorPreviewHost.MarkDirty(uid);
                return true;
            }
            catch (Exception e) { Plugin.Log($"MoveInstance({uid}, {targetFloor}) failed: {e.Message}"); return false; }
        }

        public void SelectInstances(IReadOnlyList<EventUid> uids)
        {
            var editor = ADOBase.editor;
            var level = editor?.levelData;
            if (editor == null || level == null) return;
            try
            {
                editor.DeselectAllDecorations();
                if (uids == null || uids.Count == 0) return;
                foreach (var uid in uids)
                {
                    var ev = FindLiveEventByUid(level, uid);
                    if (ev == null) continue;
                    if (ev.IsDecoration)
                        editor.SelectDecoration(ev, jumpToDecoration: false, showPanel: false, ignoreDeselection: true);
                    else
                        editor.levelEventsPanel?.ShowPanelOfEvent(ev);
                }
                InspectorSlotHost.InvalidateSelection();
                EditorPreviewHost.MarkDirty(null);
            }
            catch (Exception e) { Plugin.Log($"SelectInstances failed: {e.Message}"); }
        }

        public bool SetTag(EventUid uid, string tag)
        {
            var level = ADOBase.editor?.levelData;
            if (level == null || !uid.IsValid) return false;
            var target = FindLiveEventByUid(level, uid);
            if (target == null) return false;
            try
            {
                using (BeginTransaction("set-tag"))
                {
                    target["tag"] = tag ?? string.Empty;
                    if (target.disabled != null) target.disabled["tag"] = false;
                }
                EditorPreviewHost.MarkDirty(uid);
                return true;
            }
            catch (Exception e) { Plugin.Log($"SetTag({uid}) failed: {e.Message}"); return false; }
        }

        public bool SetEnabled(EventUid uid, bool enabled)
        {
            var level = ADOBase.editor?.levelData;
            if (level == null || !uid.IsValid) return false;
            var target = FindLiveEventByUid(level, uid);
            if (target == null) return false;
            try
            {
                using (BeginTransaction("set-enabled"))
                {
                    target.active = enabled;
                }
                EditorPreviewHost.MarkDirty(uid);
                return true;
            }
            catch (Exception e) { Plugin.Log($"SetEnabled({uid}) failed: {e.Message}"); return false; }
        }

        public IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids)
        {
            var result = new List<EventUid>();
            var editor = ADOBase.editor;
            var level = editor?.levelData;
            if (editor == null || level == null || uids == null || uids.Count == 0) return result;
            try
            {
                var copyEvent = AccessTools.Method(typeof(scnEditor), "CopyEvent", new[] { typeof(LevelEvent), typeof(int) });
                using (BeginTransaction("duplicate-instances"))
                {
                    foreach (var uid in uids)
                    {
                        var src = FindLiveEventByUid(level, uid);
                        if (src == null) continue;
                        if (src.IsDecoration)
                        {
                            var copy = src.Copy();
                            level.decorations.Add(copy);
                            LevelStorage.EnsureUniqueIdentities(level);
                            if (LevelStorage.TryGetData(copy, out var cd)) result.Add(new EventUid(cd.Uid));
                        }
                        else if (copyEvent != null)
                        {
                            var copy = copyEvent.Invoke(editor, new object[] { src, src.floor }) as LevelEvent;
                            if (copy != null)
                            {
                                level.levelEvents.Add(copy);
                                if (LevelStorage.TryGetData(copy, out var cd)) result.Add(new EventUid(cd.Uid));
                            }
                        }
                    }
                }
                EditorPreviewHost.MarkDirty(null);
            }
            catch (Exception e) { Plugin.Log($"DuplicateInstances failed: {e.Message}"); }
            return result;
        }

        private static LevelEvent FindLiveEventByUid(LevelData level, EventUid uid)
        {
            if (level.decorations != null)
                foreach (var d in level.decorations)
                    if (d != null && LevelStorage.TryGetData(d, out var data) && data.Uid == uid.Value) return d;
            if (level.levelEvents != null)
                foreach (var e in level.levelEvents)
                    if (e != null && LevelStorage.TryGetData(e, out var data) && data.Uid == uid.Value) return e;
            return null;
        }

        private sealed class EditorSaveStateTransaction : IDisposable
        {
            private readonly IDisposable _scope;
            private readonly bool _valid;
            private bool _disposed;

            internal EditorSaveStateTransaction(string label)
            {
                var editor = ADOBase.editor;
                if (editor == null) return;
                try
                {
                    _scope = new SaveStateScope(editor, clearRedo: true, dataHasChanged: true, skipSaving: false);
                    _valid = true;
                }
                catch (Exception e)
                {
                    Plugin.Log($"SaveStateScope({label ?? "edit"}) start failed: {e.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (!_valid) return;

                bool syncedOk = true;
                try
                {
                    var level = ADOBase.editor?.levelData;
                    if (level != null) LevelStorage.SyncDecorations(level);
                }
                catch (Exception e)
                {
                    syncedOk = false;
                    Plugin.Log($"SaveStateScope sync failed: {e.Message}");
                }

                try { _scope?.Dispose(); }
                catch (Exception e)
                {
                    syncedOk = false;
                    Plugin.Log($"SaveStateScope dispose failed: {e.Message}");
                }

                if (syncedOk)
                {
                    EditorPreviewHost.BroadcastTransaction(EditorTransactionKind.Commit);
                    InspectorSlotHost.BroadcastTransaction(EditorTransactionKind.Commit);
                }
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

    internal sealed class ScopedEditorHost : IEditorHost
    {
        private readonly IEditorHost _inner;
        private readonly string _ownerId;

        internal ScopedEditorHost(IEditorHost inner, string ownerId)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _ownerId = ownerId;
        }

        public string ResourceOwnerId => _ownerId;
        public bool IsInEditor => _inner.IsInEditor;
        public bool IsPlayingInEditor => _inner.IsPlayingInEditor;
        public int CurrentFloor => _inner.CurrentFloor;
        public IReadOnlyList<IParamSnapshot> AllInstances => _inner.AllInstances;
        public IReadOnlyList<IParamSnapshot> SelectedInstances => _inner.SelectedInstances;
        public IDisposable BeginTransaction(string label = null) => _inner.BeginTransaction(label);
        public void NotifyPreviewDirty(EventUid? uid = null) => _inner.NotifyPreviewDirty(uid);
        public void ReportDiagnostic(DiagnosticLevel level, string message) => _inner.ReportDiagnostic(level, message);
        public EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams = null) => _inner.CreateInstance(eventId, floor, initialParams);
        public bool DeleteInstance(EventUid uid) => _inner.DeleteInstance(uid);
        public bool MoveInstance(EventUid uid, int targetFloor) => _inner.MoveInstance(uid, targetFloor);
        public void SelectInstances(IReadOnlyList<EventUid> uids) => _inner.SelectInstances(uids);
        public bool SetTag(EventUid uid, string tag) => _inner.SetTag(uid, tag);
        public bool SetEnabled(EventUid uid, bool enabled) => _inner.SetEnabled(uid, enabled);
        public IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids) => _inner.DuplicateInstances(uids);
    }
}
