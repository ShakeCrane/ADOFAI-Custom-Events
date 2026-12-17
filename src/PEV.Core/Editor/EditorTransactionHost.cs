using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Editor;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Storage;

namespace PEV.Editor
{
    /// <summary>
    /// Surface 3: IEditorHost implementation + native ADOFAI Undo/Redo transaction bridge.
    /// </summary>
    internal sealed class EditorHostImpl : IEditorHost
    {
        internal static readonly EditorHostImpl Instance = new EditorHostImpl();

        public bool IsInEditor => ADOBase.isLevelEditor && ADOBase.editor != null;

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
                return level == null ? Array.Empty<IParamSnapshot>() : LevelStorage.CollectSnapshots(level);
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
                            if (LevelStorage.TryCreateMutation(ev, out var m, out _)) list.Add(m);
                    }
                    var selectedEv = editor.levelEventsPanel?.selectedEvent;
                    if (selectedEv != null && !selectedEv.IsDecoration &&
                        LevelStorage.TryCreateMutation(selectedEv, out var am, out _))
                    {
                        list.Add(am);
                    }
                }
                catch { }
                return list;
            }
        }

        public IDisposable BeginTransaction(string label = null) => new EditorTransactionScope(label);

        public void NotifyPreviewDirty(EventUid? uid = null) => EditorPreviewHost.MarkDirty(uid);

        public void ReportDiagnostic(DiagnosticLevel level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Plugin.Log($"[Editor/{level}] {message}");
            if (level != DiagnosticLevel.Info)
                EditorReport.Add("Event", message);
        }

        private sealed class EditorTransactionScope : IDisposable
        {
            private readonly IDisposable _nativeScope;
            private bool _disposed;

            internal EditorTransactionScope(string label)
            {
                var editor = ADOBase.editor;
                if (editor != null)
                {
                    try { _nativeScope = new SaveStateScope(editor, clearRedo: true, dataHasChanged: true); }
                    catch (Exception e) { Plugin.Log("SaveStateScope begin failed: " + e.Message); }
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    var level = ADOBase.editor?.levelData;
                    if (level != null) LevelStorage.SyncDecorations(level);
                }
                catch { }
                try { _nativeScope?.Dispose(); }
                catch (Exception e) { Plugin.Log("SaveStateScope dispose failed: " + e.Message); }
                EditorPreviewHost.BroadcastTransaction(EditorTransactionKind.Commit);
                InspectorSlotHost.BroadcastTransaction(EditorTransactionKind.Commit);
            }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "UndoOrRedo")]
    internal static class EditorUndoRedoTransactionPatch
    {
        private static void Postfix(bool redo)
        {
            try
            {
                var level = ADOBase.editor?.levelData;
                if (level != null)
                {
                    LevelStorage.EnsureUniqueIdentities(level);
                    LevelStorage.SyncDecorations(level);
                }
                var kind = redo ? EditorTransactionKind.Redo : EditorTransactionKind.Undo;
                EditorPreviewHost.BroadcastTransaction(kind);
                InspectorSlotHost.BroadcastTransaction(kind);
                EditorPreviewHost.MarkDirty(null);
            }
            catch (Exception e)
            {
                Plugin.Log("Undo/Redo transaction notification failed: " + e.Message);
            }
        }
    }
}
