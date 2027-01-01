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
using UnityEngine.UI;

namespace PEV.Editor
{
    /// <summary>
    /// Surface 3: Generic host slot for package-owned IInspectorWidget custom controls
    /// (both embedded UGUI via MountUnityUi and overlay IMGUI via OnDrawOverlayGui).
    /// Core knows zero widget semantics; each .event package renders its own custom controls.
    /// </summary>
    internal sealed class InspectorSlotHost : MonoBehaviour
    {
        private sealed class MountedWidget
        {
            internal string PackageId;
            internal IInspectorWidget Widget;
            internal bool Faulted;
            internal bool UnityUiMounted;
            internal GameObject UiSlotRoot;
            internal RectTransform UiSlotRect;
            internal readonly List<IParamMutation> ActiveSelection = new List<IParamMutation>();
        }

        private static InspectorSlotHost _instance;
        private static readonly List<MountedWidget> Widgets = new List<MountedWidget>();
        private static string _lastSelectionFingerprint = "";
        private static bool _selectionDirty = true;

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
                DestroyUiSlot(w);
                try { w.Widget?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{w.PackageId}] inspector widget dispose failed: {e.Message}"); }
            }
            Widgets.Clear();
            _lastSelectionFingerprint = "";
            _selectionDirty = true;
        }

        internal static void RebuildFromActivePackages()
        {
            Clear();
            EnsureHost();
            foreach (var pkg in ChartPackages.Active)
            {
                if (pkg.NativeModule == null) continue;
                    var widget = pkg.NativeModule.CreateInspectorWidget(CoreServices.Instance.Editor);
                if (widget == null) continue;
                Widgets.Add(new MountedWidget { PackageId = pkg.PackageId, Widget = widget });
            }
        }

        internal static void InvalidateSelection() => _selectionDirty = true;

        internal static void BroadcastTransaction(EditorTransactionKind kind)
        {
            foreach (var w in Widgets)
            {
                if (w.Faulted) continue;
                try { w.Widget.OnTransactionApplied(kind); }
                catch (Exception e) { Trip(w, "OnTransactionApplied", e); }
            }
            _selectionDirty = true;
        }

        private void Update()
        {
            if (Widgets.Count == 0) return;
            var editor = ADOBase.editor;
                bool active = HostRuntimeGateway.Runtime.EditorIsEditing(editor);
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
            var sampleEventByPkg = new Dictionary<string, LevelEvent>(StringComparer.Ordinal);
            var fpParts = new List<string>();

            try
            {
                if (editor.selectedDecorations != null)
                {
                    foreach (var ev in editor.selectedDecorations)
                    {
                        if (!LevelStorage.TryCreateMutation(ev, out var mut, out var manifest)) continue;
                        AddToBucket(selectedByPkg, manifest.PackageId, mut);
                        if (!sampleEventByPkg.ContainsKey(manifest.PackageId)) sampleEventByPkg[manifest.PackageId] = ev;
                        fpParts.Add("D:" + mut.Uid.Value);
                    }
                }
                var ip = editor.levelEventsPanel;
                var rawSel = ip != null ? ip.selectedEvent : null;
                var activePanel = rawSel != null && !rawSel.IsDecoration ? ip.GetPanelOfType(rawSel) : null;
                bool panelOpen = ip != null && ip.showInspector && ip.gameObject.activeInHierarchy &&
                                 activePanel != null && activePanel.gameObject.activeInHierarchy;
                var selEv = panelOpen ? rawSel : null;
                if (selEv != null &&
                    LevelStorage.TryCreateMutation(selEv, out var aMut, out var aManifest))
                {
                    AddToBucket(selectedByPkg, aManifest.PackageId, aMut);
                    if (!sampleEventByPkg.ContainsKey(aManifest.PackageId)) sampleEventByPkg[aManifest.PackageId] = selEv;
                    fpParts.Add("A:" + aMut.Uid.Value);
                }
            }
            catch { }

            string fp = string.Join("|", fpParts);
            bool selectionChanged = _selectionDirty || fp != _lastSelectionFingerprint;
            if (!selectionChanged)
            {
                // Retry lazy UGUI slot mounting if ADOFAI built the PropertiesPanel after initial selection.
                foreach (var w in Widgets)
                {
                    if (w.Faulted || w.UnityUiMounted || w.ActiveSelection.Count == 0) continue;
                    if (sampleEventByPkg.TryGetValue(w.PackageId, out var sampleEv))
                        SyncUnityUiSlot(w, editor, sampleEv);
                }
                return;
            }
            _selectionDirty = false;
            _lastSelectionFingerprint = fp;

            foreach (var w in Widgets)
            {
                if (w.Faulted) continue;
                w.ActiveSelection.Clear();
                if (selectedByPkg.TryGetValue(w.PackageId, out var list))
                    w.ActiveSelection.AddRange(list);

                sampleEventByPkg.TryGetValue(w.PackageId, out var sampleEv);
                SyncUnityUiSlot(w, editor, sampleEv);

                if (w.Faulted) continue;
                try { w.Widget.OnSelectionChanged(w.ActiveSelection); }
                catch (Exception e) { Trip(w, "OnSelectionChanged", e); }
            }
        }

        private static void SyncUnityUiSlot(MountedWidget w, scnEditor editor, LevelEvent sampleEv)
        {
            if (w.ActiveSelection.Count == 0 || sampleEv == null)
            {
                if (w.UiSlotRoot != null && w.UiSlotRoot.activeSelf)
                    w.UiSlotRoot.SetActive(false);
                return;
            }

            RectTransform hostContent = null;
            try
            {
                var panel = editor?.levelEventsPanel?.GetPanelOfType(sampleEv);
                hostContent = panel != null ? panel.content : null;
            }
            catch { }

            if (hostContent == null) return;

            if (!w.UnityUiMounted)
            {
                w.UnityUiMounted = true;
                var slotGo = new GameObject("PEV.InspectorUi." + w.PackageId, typeof(RectTransform));
                var rt = slotGo.GetComponent<RectTransform>();
                rt.SetParent(hostContent, worldPositionStays: false);
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.sizeDelta = Vector2.zero;

                var vlg = slotGo.AddComponent<VerticalLayoutGroup>();
                vlg.childControlWidth = true;
                vlg.childControlHeight = false;
                vlg.childForceExpandWidth = true;
                vlg.childForceExpandHeight = false;
                vlg.spacing = 4f;

                var csf = slotGo.AddComponent<ContentSizeFitter>();
                csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                w.UiSlotRoot = slotGo;
                w.UiSlotRect = rt;

                try { w.Widget.MountUnityUi(rt); }
                catch (Exception e)
                {
                    Trip(w, "MountUnityUi", e);
                    return;
                }
            }
            else if (w.UiSlotRect != null && w.UiSlotRect.parent != hostContent)
            {
                w.UiSlotRect.SetParent(hostContent, worldPositionStays: false);
            }

            if (w.UiSlotRoot != null)
            {
                bool hasChildren = w.UiSlotRoot.transform.childCount > 0;
                if (w.UiSlotRoot.activeSelf != hasChildren)
                    w.UiSlotRoot.SetActive(hasChildren);
                if (hasChildren)
                {
                    w.UiSlotRect.SetAsLastSibling();
                    LayoutRebuilder.MarkLayoutForRebuild(hostContent);
                }
            }
        }

        private void OnGUI()
        {
            if (Widgets.Count == 0) return;
            var editor = ADOBase.editor;
                if (!HostRuntimeGateway.Runtime.EditorIsEditing(editor)) return;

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
                if (w.UiSlotRoot != null && w.UiSlotRoot.activeSelf)
                    w.UiSlotRoot.SetActive(false);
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

        private static void DestroyUiSlot(MountedWidget w)
        {
            if (w.UiSlotRoot != null)
            {
                UnityEngine.Object.Destroy(w.UiSlotRoot);
                w.UiSlotRoot = null;
                w.UiSlotRect = null;
            }
            w.UnityUiMounted = false;
        }

        private static void Trip(MountedWidget w, string stage, Exception e)
        {
            w.Faulted = true;
            DestroyUiSlot(w);
            Plugin.Log($"[{w.PackageId}] inspector widget faulted in {stage}; disabled: {e}");
        }
    }
}
