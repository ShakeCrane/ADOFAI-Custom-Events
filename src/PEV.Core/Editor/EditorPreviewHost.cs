using System;
using System.Collections.Generic;
using System.Linq;
using PEV.Contracts.Editor;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Storage;
using UnityEngine;

namespace PEV.Editor
{
    /// <summary>
    /// Surface 3: Generic editor preview host driving package-owned IEditorPreviewSession instances
    /// while editing (automatically paused during editor playtest).
    /// Dispatches both OnInstancesChanged and OnSelectionChanged accurately, scoped per script slice.
    /// </summary>
    internal sealed class EditorPreviewHost : MonoBehaviour
    {
        private sealed class ActivePreview
        {
            internal string PackageId;
            internal HashSet<string> AllowedEventIds; // null = all events of package
            internal IEditorPreviewSession Session;
            internal bool Faulted;
        }

        private static EditorPreviewHost _instance;
        private static readonly List<ActivePreview> Previews = new List<ActivePreview>();
        private static bool _dirty = true;
        private static bool _selectionDirty = true;
        private static string _lastSelectionFp = "";
        private static bool _wasPlaying;

        private static void EnsureHost()
        {
            if (_instance != null) return;
            var go = new GameObject("PEV.EditorPreviewHost");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<EditorPreviewHost>();
        }

        internal static void MarkDirty(EventUid? uid)
        {
            _dirty = true;
            _selectionDirty = true;
        }

        internal static void Clear()
        {
            foreach (var p in Previews)
            {
                try { p.Session?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{p.PackageId}] editor preview dispose failed: {e.Message}"); }
            }
            Previews.Clear();
            _dirty = true;
            _selectionDirty = true;
            _lastSelectionFp = "";
        }

        internal static void RebuildFromActivePackages()
        {
            Clear();
            EnsureHost();
            foreach (var pkg in ChartPackages.Active)
            {
                if (pkg.NativeModule != null)
                {
                    var session = pkg.NativeModule.CreateEditorPreview(EditorHostImpl.Instance);
                    if (session != null)
                        Previews.Add(new ActivePreview { PackageId = pkg.PackageId, Session = session });
                }

                if (pkg.Primary.Tier == Model.RuntimeTier.Script || pkg.Primary.Tier == Model.RuntimeTier.Hybrid)
                {
                    var byScript = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ev in pkg.Events)
                    {
                        if (string.IsNullOrWhiteSpace(ev.ScriptEntry)) continue;
                        if (!byScript.TryGetValue(ev.ScriptEntry, out var ids))
                            byScript[ev.ScriptEntry] = ids = new HashSet<string>(StringComparer.Ordinal);
                        ids.Add(ev.Id);
                    }

                    bool multi = byScript.Count > 1 || pkg.Primary.Tier == Model.RuntimeTier.Hybrid;
                    foreach (var kv in byScript)
                    {
                        string js = pkg.Context.Assets.ReadAllText(kv.Key);
                        if (string.IsNullOrEmpty(js)) continue;
                        string ownerId = multi ? $"{pkg.PackageId}#preview:{kv.Key}" : $"{pkg.PackageId}#preview";
                        var adapter = new ScriptPreviewSession(ownerId, js, pkg.Context);
                        if (!adapter.HasPreviewHandler)
                        {
                            adapter.Dispose();
                            continue;
                        }
                        Previews.Add(new ActivePreview
                        {
                            PackageId = pkg.PackageId,
                            AllowedEventIds = byScript.Count > 1 ? kv.Value : null,
                            Session = adapter
                        });
                    }
                }
            }
            _dirty = true;
            _selectionDirty = true;
        }

        private sealed class ScriptPreviewSession : IEditorPreviewSession
        {
            private readonly Runtime.ScriptSandbox _sandbox;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();

            internal bool HasPreviewHandler => _sandbox.HasHandler("onEditorPreview");

            internal ScriptPreviewSession(string ownerId, string js, PEV.Contracts.Packages.IPackageContext ctx)
            {
                _sandbox = new Runtime.ScriptSandbox(ownerId, js, ctx, CoreServices.Instance);
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
            {
                _instances = instances ?? Array.Empty<IParamSnapshot>();
                if (_instances.Count == 0) _sandbox.OnRewind(new PEV.Contracts.Lifecycle.RewindContext(0, false));
            }

            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float deltaTime) { }
            public void OnEditorLateUpdate(float deltaTime)
            {
                if (_instances.Count > 0) _sandbox.RunEditorPreview(_instances, deltaTime);
            }
            public void Dispose() => _sandbox.Dispose();
        }

        internal static void BroadcastTransaction(EditorTransactionKind kind)
        {
            foreach (var p in Previews)
            {
                if (p.Faulted) continue;
                try { p.Session.OnTransactionApplied(kind); }
                catch (Exception e) { Trip(p, "OnTransactionApplied", e); }
            }
            _dirty = true;
            _selectionDirty = true;
        }

        private void Update()
        {
            if (Previews.Count == 0) return;
            var editor = ADOBase.editor;
            if (editor == null) return;

            bool playing = EditorHostImpl.IsEditorPlayMode(editor);
            if (playing)
            {
                if (!_wasPlaying)
                {
                    _wasPlaying = true;
                    foreach (var p in Previews)
                    {
                        if (p.Faulted) continue;
                        try
                        {
                            p.Session.OnSelectionChanged(Array.Empty<IParamSnapshot>());
                            p.Session.OnInstancesChanged(Array.Empty<IParamSnapshot>());
                        }
                        catch (Exception e) { Trip(p, "OnInstancesChanged(pause)", e); }
                    }
                    _lastSelectionFp = "";
                }
                return;
            }

            if (_wasPlaying)
            {
                _wasPlaying = false;
                _dirty = true;
                _selectionDirty = true;
            }

            if (_dirty)
            {
                _dirty = false;
                var level = editor.levelData;
                foreach (var p in Previews)
                {
                    if (p.Faulted) continue;
                    var snapshots = LevelStorage.CollectSnapshots(level, p.PackageId);
                    if (p.AllowedEventIds != null)
                        snapshots = snapshots.Where(s => p.AllowedEventIds.Contains(s.EventId)).ToList();
                    try { p.Session.OnInstancesChanged(snapshots); }
                    catch (Exception e) { Trip(p, "OnInstancesChanged", e); }
                }
            }

            SyncSelectionToPreviews();

            float dt = Time.unscaledDeltaTime;
            foreach (var p in Previews)
            {
                if (p.Faulted) continue;
                try { p.Session.OnEditorUpdate(dt); }
                catch (Exception e) { Trip(p, "OnEditorUpdate", e); }
            }
        }

        private static void SyncSelectionToPreviews()
        {
            var selected = EditorHostImpl.Instance.SelectedInstances;
            string fp = selected.Count == 0
                ? ""
                : string.Join("|", selected.Select(s => s.Uid.Value));

            if (!_selectionDirty && fp == _lastSelectionFp) return;
            _selectionDirty = false;
            _lastSelectionFp = fp;

            foreach (var p in Previews)
            {
                if (p.Faulted) continue;
                var filtered = new List<IParamSnapshot>();
                foreach (var snap in selected)
                {
                    if (!string.Equals(snap.PackageId, p.PackageId, StringComparison.Ordinal)) continue;
                    if (p.AllowedEventIds != null && !p.AllowedEventIds.Contains(snap.EventId)) continue;
                    filtered.Add(snap);
                }
                try { p.Session.OnSelectionChanged(filtered); }
                catch (Exception e) { Trip(p, "OnSelectionChanged", e); }
            }
        }

        private void LateUpdate()
        {
            if (Previews.Count == 0) return;
            var editor = ADOBase.editor;
            if (!EditorHostImpl.IsEditing(editor)) return;

            float dt = Time.unscaledDeltaTime;
            foreach (var p in Previews)
            {
                if (p.Faulted) continue;
                try { p.Session.OnEditorLateUpdate(dt); }
                catch (Exception e) { Trip(p, "OnEditorLateUpdate", e); }
            }
        }

        private static void Trip(ActivePreview p, string stage, Exception e)
        {
            p.Faulted = true;
            Plugin.Log($"[{p.PackageId}] editor preview faulted in {stage}; disabled: {e}");
        }
    }
}
