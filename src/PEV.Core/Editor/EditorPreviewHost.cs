using System;
using System.Collections.Generic;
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
    /// while strictly editing (automatically paused during editor playtest).
    /// </summary>
    internal sealed class EditorPreviewHost : MonoBehaviour
    {
        private sealed class ActivePreview
        {
            internal string PackageId;
            internal IEditorPreviewSession Session;
            internal bool Faulted;
        }

        private static EditorPreviewHost _instance;
        private static readonly List<ActivePreview> Previews = new List<ActivePreview>();
        private static bool _dirty = true;
        private static bool _wasPlaying;

        private static void EnsureHost()
        {
            if (_instance != null) return;
            var go = new GameObject("PEV.EditorPreviewHost");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<EditorPreviewHost>();
        }

        internal static void MarkDirty(EventUid? uid) => _dirty = true;

        internal static void Clear()
        {
            foreach (var p in Previews)
            {
                try { p.Session?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{p.PackageId}] editor preview dispose failed: {e.Message}"); }
            }
            Previews.Clear();
            _dirty = true;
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
                    var seenScripts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var ev in pkg.Events)
                    {
                        if (string.IsNullOrWhiteSpace(ev.ScriptEntry) || !seenScripts.Add(ev.ScriptEntry)) continue;
                        string js = pkg.Context.Assets.ReadAllText(ev.ScriptEntry);
                        if (!string.IsNullOrEmpty(js) && js.IndexOf("onEditorPreview", StringComparison.Ordinal) >= 0)
                        {
                            string ownerId = pkg.Primary.Tier == Model.RuntimeTier.Hybrid
                                ? $"{pkg.PackageId}#{ev.ScriptEntry}"
                                : pkg.PackageId;
                            var adapter = new ScriptPreviewSession(ownerId, js, pkg.Context);
                            Previews.Add(new ActivePreview { PackageId = pkg.PackageId, Session = adapter });
                        }
                    }
                }
            }
            _dirty = true;
        }

        private sealed class ScriptPreviewSession : IEditorPreviewSession
        {
            private readonly Runtime.ScriptSandbox _sandbox;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();

            internal ScriptPreviewSession(string packageId, string js, PEV.Contracts.Packages.IPackageContext ctx)
            {
                _sandbox = new Runtime.ScriptSandbox(packageId, js, ctx, CoreServices.Instance);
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
                    // Clear preview instances while live runtime owns the scene.
                    foreach (var p in Previews)
                    {
                        if (p.Faulted) continue;
                        try { p.Session.OnInstancesChanged(Array.Empty<IParamSnapshot>()); }
                        catch (Exception e) { Trip(p, "OnInstancesChanged(pause)", e); }
                    }
                }
                return;
            }

            if (_wasPlaying)
            {
                _wasPlaying = false;
                _dirty = true;
            }

            if (_dirty)
            {
                _dirty = false;
                var level = editor.levelData;
                foreach (var p in Previews)
                {
                    if (p.Faulted) continue;
                    var snapshots = LevelStorage.CollectSnapshots(level, p.PackageId);
                    try { p.Session.OnInstancesChanged(snapshots); }
                    catch (Exception e) { Trip(p, "OnInstancesChanged", e); }
                }
            }

            float dt = Time.unscaledDeltaTime;
            foreach (var p in Previews)
            {
                if (p.Faulted) continue;
                try { p.Session.OnEditorUpdate(dt); }
                catch (Exception e) { Trip(p, "OnEditorUpdate", e); }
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
