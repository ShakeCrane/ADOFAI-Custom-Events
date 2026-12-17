using System;
using System.Collections.Generic;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Contracts.Editor
{
    public enum EditorTransactionKind
    {
        Commit = 0,
        Undo = 1,
        Redo = 2
    }

    public enum DiagnosticLevel
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    /// <summary>Host interface for editor selection, native Undo/Redo transactions, and preview invalidation.</summary>
    public interface IEditorHost
    {
        /// <summary>Unique resource owner token assigned to this editor preview/widget scope for CameraPasses/Overlays/Signals cleanup.</summary>
        string ResourceOwnerId { get; }
        bool IsInEditor { get; }
        bool IsPlayingInEditor { get; }
        int CurrentFloor { get; }
        IReadOnlyList<IParamSnapshot> AllInstances { get; }
        IReadOnlyList<IParamSnapshot> SelectedInstances { get; }

        /// <summary>Opens a native ADOFAI SaveState transaction scope so edits participate in Ctrl+Z / Ctrl+Y.</summary>
        IDisposable BeginTransaction(string label = null);

        /// <summary>Marks editor previews dirty so active preview sessions re-sync on the next update.</summary>
        void NotifyPreviewDirty(EventUid? uid = null);

        /// <summary>Reports a user-facing diagnostic note in the editor report panel.</summary>
        void ReportDiagnostic(DiagnosticLevel level, string message);

        /// <summary>Creates a new custom event or decoration instance on the target floor.</summary>
        EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams = null);

        /// <summary>Deletes a live custom event or decoration instance by UID.</summary>
        bool DeleteInstance(EventUid uid);

        /// <summary>Moves a live custom event or decoration instance to another floor.</summary>
        bool MoveInstance(EventUid uid, int targetFloor);

        /// <summary>Updates the editor's active selection to the specified instance UIDs.</summary>
        void SelectInstances(IReadOnlyList<EventUid> uids);

        /// <summary>Sets the native decoration/event tag on an existing instance.</summary>
        bool SetTag(EventUid uid, string tag);

        /// <summary>Enables or disables an existing instance.</summary>
        bool SetEnabled(EventUid uid, bool enabled);

        /// <summary>Duplicates the specified instances and returns the newly allocated UIDs.</summary>
        IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids);
    }

    /// <summary>Optional package-owned custom inspector/overlay UI mounted into the editor host slot.</summary>
    public interface IInspectorWidget : IDisposable
    {
        void OnSelectionChanged(IReadOnlyList<IParamMutation> selection);
        void OnTransactionApplied(EditorTransactionKind kind);
        void OnDrawOverlayGui(Rect safeArea);
        void MountUnityUi(RectTransform hostContainer);
    }

    /// <summary>Optional package-owned editor preview controller driven while editing (outside play mode).</summary>
    public interface IEditorPreviewSession : IDisposable
    {
        void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances);
        void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection);
        void OnTransactionApplied(EditorTransactionKind kind);
        void OnEditorUpdate(float deltaTime);
        void OnEditorLateUpdate(float deltaTime);
    }
}
