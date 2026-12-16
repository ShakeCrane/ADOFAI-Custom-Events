using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using PEV.Contracts.Editor;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Storage;
using UnityEngine;

namespace PEV.Editor
{
    /// <summary>
    /// Surface 3: Generic host slot for package-owned IInspectorWidget custom controls.
    /// Core knows zero widget semantics; each .event package renders its own custom controls.
    /// </summary>
    internal sealed class InspectorSlotHost : MonoBehaviour
    {
        private sealed class MountedWidget
        {
            internal string PackageId;
            internal IInspectorWidget Widget;
            internal bool Faulted;
            internal readonly List<IParamMutation> ActiveSelection = new List<IParamMutation>();
        }

        private static InspectorSlotHost _instance;
        private static readonly List<MountedWidget> Widgets = new List<MountedWidget>();
        private static string _lastSelectionFingerprint = "";

        private static void EnsureHost()
        {
            if (_instance != null) return;
            var go = new GameObject("PEV.InspectorSlotHost");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<InspectorSlotHost>();
        }

        internal static void Clear()
        {
            foreach (var w in Widgets)
            {
                try { w.Widget?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{w.PackageId}] inspector widget dispose failed: {e.Message}"); }
            }
            Widgets.Clear();
            _lastSelectionFingerprint = "";
        }

        internal static void RebuildFromActivePackages()
        {
            Clear();
            EnsureHost();
            foreach (var pkg in ChartPackages.Active)
            {
                if (pkg.NativeModule == null) continue;
                var widget = pkg.NativeModule.CreateInspectorWidget(EditorHostImpl.Instance);
                if (widget == null) continue;
                Widgets.Add(new MountedWidget { PackageId = pkg.PackageId, Widget = widget });
            }
        }

        internal static void BroadcastTransaction(EditorTransactionKind kind)
        {
            foreach (var w in Widgets)
            {
                if (w.Faulted) continue;
                try { w.Widget.OnTransactionApplied(kind); }
                catch (Exception e) { Trip(w, "OnTransactionApplied", e); }
            }
            _lastSelectionFingerprint = "";
        }

        private void Update()
        {
            if (Widgets.Count == 0) return;
            var editor = ADOBase.editor;
            bool active = editor != null && editor.inStrictlyEditingMode;
            if (!active)
            {
                if (_lastSelectionFingerprint.Length > 0)
                {
                    _lastSelectionFingerprint = "";
                    NotifyEmpty();
                }
                return;
            }

            var selectedByPkg = new Dictionary<string, List<IParamMutation>>(StringComparer.Ordinal);
            var fpParts = new List<string>();

            try
            {
                if (editor.selectedDecorations != null)
                {
                    foreach (var ev in editor.selectedDecorations)
                    {
                        if (!LevelStorage.TryCreateMutation(ev, out var mut, out var manifest)) continue;
                        AddToBucket(selectedByPkg, manifest.PackageId, mut);
                        fpParts.Add("D:" + mut.Uid.Value);
                    }
                }
                var selEv = editor.levelEventsPanel?.selectedEvent;
                if (selEv != null && !selEv.IsDecoration &&
                    LevelStorage.TryCreateMutation(selEv, out var aMut, out var aManifest))
                {
                    AddToBucket(selectedByPkg, aManifest.PackageId, aMut);
                    fpParts.Add("A:" + aMut.Uid.Value);
                }
            }
            catch { }

            string fp = string.Join("|", fpParts);
            if (fp == _lastSelectionFingerprint) return;
            _lastSelectionFingerprint = fp;

            foreach (var w in Widgets)
            {
                if (w.Faulted) continue;
                w.ActiveSelection.Clear();
                if (selectedByPkg.TryGetValue(w.PackageId, out var list))
                    w.ActiveSelection.AddRange(list);
                try { w.Widget.OnSelectionChanged(w.ActiveSelection); }
                catch (Exception e) { Trip(w, "OnSelectionChanged", e); }
            }
        }

        private void OnGUI()
        {
            if (Widgets.Count == 0) return;
            var editor = ADOBase.editor;
            if (editor == null || !editor.inStrictlyEditingMode) return;

            var safeArea = new Rect(16f, 64f, Mathf.Max(200f, Screen.width - 32f), Mathf.Max(200f, Screen.height - 128f));
            foreach (var w in Widgets)
            {
                if (w.Faulted || w.ActiveSelection.Count == 0) continue;
                try { w.Widget.OnDrawOverlayGui(safeArea); }
                catch (Exception e) { Trip(w, "OnDrawOverlayGui", e); }
            }
        }

        private static void NotifyEmpty()
        {
            foreach (var w in Widgets)
            {
                if (w.Faulted) continue;
                w.ActiveSelection.Clear();
                try { w.Widget.OnSelectionChanged(Array.Empty<IParamMutation>()); }
                catch (Exception e) { Trip(w, "OnSelectionChanged", e); }
            }
        }

        private static void AddToBucket(Dictionary<string, List<IParamMutation>> map, string key, IParamMutation item)
        {
            if (!map.TryGetValue(key, out var list))
                map[key] = list = new List<IParamMutation>();
            list.Add(item);
        }

        private static void Trip(MountedWidget w, string stage, Exception e)
        {
            w.Faulted = true;
            Plugin.Log($"[{w.PackageId}] inspector widget faulted in {stage}; disabled: {e}");
        }
    }
}
