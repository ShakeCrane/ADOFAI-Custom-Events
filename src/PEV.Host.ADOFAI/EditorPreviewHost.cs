using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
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
            internal ChartPackages.LoadedPackage Package;
            internal string PackageId => Package.PackageId;
            internal string ScriptPath; // null only for the native session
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

        // EnableEvent writes active directly. Toggling one of several rows of the same type
        // leaves the package active, so no session rebuild will invalidate the cached rows.
        [HarmonyPatch(typeof(scnEditor), "EnableEvent", new[] { typeof(ADOFAI.LevelEvent), typeof(bool) })]
        private static class EnableEventPatch
        {
            private static void Postfix()
            {
                if (Previews.Count != 0) MarkDirty(null);
            }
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
                    var session = pkg.NativeModule.CreateEditorPreview(CoreServices.Instance.Editor);
                    if (session != null)
                        Previews.Add(new ActivePreview { Package = pkg, Session = session });
                }

                if (pkg.Primary.Tier == Model.RuntimeTier.Script || pkg.Primary.Tier == Model.RuntimeTier.Hybrid)
                {
                    var paths = pkg.Events.Select(e => e.ScriptEntry).Where(path => !string.IsNullOrWhiteSpace(path))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    bool multi = paths.Count > 1 || pkg.Primary.Tier == Model.RuntimeTier.Hybrid;
                    foreach (var path in paths)
                    {
                        string js = pkg.Context.Assets.ReadAllText(path);
                        if (string.IsNullOrEmpty(js)) continue;
                        string ownerId = multi ? $"{pkg.PackageId}#preview:{path}" : $"{pkg.PackageId}#preview";
                        var adapter = new ScriptPreviewSession(ownerId, js, pkg.Context);
                        if (!adapter.HasPreviewHandler)
                        {
                            adapter.Dispose();
                            continue;
                        }
                        Previews.Add(new ActivePreview
                        {
                            Package = pkg,
                            ScriptPath = path,
                            Session = adapter
                        });
                    }
                }
            }
            _dirty = true;
            _selectionDirty = true;
        }

        internal static void SuspendScriptsForPlaytest()
        {
            foreach (var p in Previews)
            {
                if (p.Session is ScriptPreviewSession scriptSession)
                {
                    try { scriptSession.SuspendSandbox(); }
                    catch (Exception e) { Plugin.Log($"[{p.PackageId}] editor preview suspend failed: {e.Message}"); }
                }
            }
            _dirty = true;
            _selectionDirty = true;
            _lastSelectionFp = "";
        }

        private sealed class ScriptPreviewSession : IEditorPreviewSession
        {
            private readonly string _ownerId;
            private readonly string _js;
            private readonly PEV.Contracts.Packages.IPackageContext _ctx;
            private readonly bool _hasPreviewHandler;
            private Runtime.ScriptSandbox _sandbox;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private bool _disposed;

            internal bool HasPreviewHandler => _hasPreviewHandler;

            internal ScriptPreviewSession(string ownerId, string js, PEV.Contracts.Packages.IPackageContext ctx)
            {
                _ownerId = ownerId;
                _js = js;
                _ctx = ctx;
                _sandbox = new Runtime.ScriptSandbox(ownerId, js, ctx, CoreServices.Instance);
                _hasPreviewHandler = _sandbox.HasHandler("onEditorPreview");
            }

            internal void SuspendSandbox()
            {
                _instances = Array.Empty<IParamSnapshot>();
                var sandbox = _sandbox;
                _sandbox = null;
                if (sandbox == null) return;
                try { sandbox.Dispose(); }
                finally { _sandbox = null; }
            }

            private bool EnsureSandbox()
            {
                if (_disposed) return false;
                if (_sandbox == null)
                    _sandbox = new Runtime.ScriptSandbox(_ownerId, _js, _ctx, CoreServices.Instance);
                return !_sandbox.IsFaulted;
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
            {
                _instances = instances ?? Array.Empty<IParamSnapshot>();
                if (_instances.Count == 0) _sandbox?.OnRewind(new PEV.Contracts.Lifecycle.RewindContext(0, false));
            }

            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float deltaTime) { }
            public void OnEditorLateUpdate(float deltaTime)
            {
                if (_instances.Count > 0 && EnsureSandbox()) _sandbox.RunEditorPreview(_instances, deltaTime);
            }
            public void Dispose()
            {
                _disposed = true;
                SuspendSandbox();
            }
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

            bool playing = HostRuntimeGateway.Runtime.EditorIsPlayMode(editor);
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
                    SuspendScriptsForPlaytest();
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
                DispatchRows(LevelStorage.CollectSnapshots(editor.levelData), selection: false);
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
            var selected = CoreServices.Instance.Editor.SelectedInstances;
            string fp = selected.Count == 0
                ? ""
                : string.Join("|", selected.Select(s => s.Uid.Value));

            if (!_selectionDirty && fp == _lastSelectionFp) return;
            _selectionDirty = false;
            _lastSelectionFp = fp;

            DispatchRows(selected, selection: true);
        }

        // Both callbacks use the same enabled package rows and the same script slices as playback.
        internal sealed class PreviewRows
        {
            private readonly IReadOnlyList<IParamSnapshot> _native;
            private readonly Dictionary<string, IReadOnlyList<IParamSnapshot>> _scripts;

            internal PreviewRows(ChartPackages.LoadedPackage package, IReadOnlyList<IParamSnapshot> source)
            {
                _native = source.Where(s => s.Enabled && s.PackageId == package.PackageId).ToList().AsReadOnly();
                _scripts = Runtime.RuntimeHost.ScriptSlices(package, _native)
                    .ToDictionary(s => s.Path, s => s.Rows, StringComparer.OrdinalIgnoreCase);
            }

            internal IReadOnlyList<IParamSnapshot> For(string path) => path == null ? _native :
                _scripts.TryGetValue(path, out var rows) ? rows : Array.Empty<IParamSnapshot>();
        }

        private static void DispatchRows(IReadOnlyList<IParamSnapshot> source, bool selection)
        {
            foreach (var group in Previews.Where(p => !p.Faulted).GroupBy(p => p.Package))
            {
                var rows = new PreviewRows(group.Key, source);
                foreach (var p in group)
                {
                    var filtered = rows.For(p.ScriptPath);
                    try
                    {
                        if (selection) p.Session.OnSelectionChanged(filtered);
                        else p.Session.OnInstancesChanged(filtered);
                    }
                    catch (Exception e) { Trip(p, selection ? "OnSelectionChanged" : "OnInstancesChanged", e); }
                }
            }
        }

        private void LateUpdate()
        {
            if (Previews.Count == 0) return;
            var editor = ADOBase.editor;
            if (!HostRuntimeGateway.Runtime.EditorIsEditing(editor)) return;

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
