using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using PEV.Contracts.Editor;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Model;
using UnityEngine;

namespace PEV.Loading
{
    /// <summary>
    /// Loads and caches native .event managed assemblies keyed by (packageId, sha256)
    /// so Unity Mono (.NET 4.8) never leaks duplicate assemblies across chart reloads,
    /// while isolating sibling DLL resolution per package scope.
    /// </summary>
    internal static class NativeModuleLoader
    {
        private static readonly Dictionary<string, Assembly> AssemblyCache =
            new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<Assembly, string> ScopeByAssembly =
            new Dictionary<Assembly, string>();
        private static readonly Dictionary<string, Dictionary<string, byte[]>> SiblingDllsByScope =
            new Dictionary<string, Dictionary<string, byte[]>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Assembly> LoadedSiblingCache =
            new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        [ThreadStatic]
        private static string _activeLoadScope;

        private static bool _resolverInstalled;

        internal static void EnsureResolverInstalled()
        {
            if (_resolverInstalled) return;
            _resolverInstalled = true;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            var reqName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(reqName)) return null;

            if (string.Equals(reqName, "PEV.Contracts", StringComparison.OrdinalIgnoreCase))
                return typeof(IPevEventModule).Assembly;

            // 1. Prefer the exact package scope of the requesting assembly (or active load scope).
            string scopeKey = null;
            if (args.RequestingAssembly != null && ScopeByAssembly.TryGetValue(args.RequestingAssembly, out var reqScope))
                scopeKey = reqScope;
            else if (!string.IsNullOrEmpty(_activeLoadScope))
                scopeKey = _activeLoadScope;

            if (!string.IsNullOrEmpty(scopeKey))
                return TryLoadSiblingFromScope(scopeKey, reqName);

            // 2. If Mono passed null RequestingAssembly outside a scoped load, resolve ONLY when unambiguous.
            string matchedScope = null;
            int matches = 0;
            foreach (var kv in SiblingDllsByScope)
            {
                if (kv.Value.ContainsKey(reqName))
                {
                    matchedScope = kv.Key;
                    matches++;
                }
            }
            if (matches == 1)
                return TryLoadSiblingFromScope(matchedScope, reqName);

            if (matches > 1)
                Plugin.Log($"ambiguous sibling assembly '{reqName}' across {matches} packages with unknown requesting assembly; skipped");
            return null;
        }

        private static Assembly TryLoadSiblingFromScope(string scopeKey, string reqName)
        {
            if (!SiblingDllsByScope.TryGetValue(scopeKey, out var scope) || !scope.TryGetValue(reqName, out var bytes))
                return null;

            string siblingCacheKey = scopeKey + "|" + reqName;
            if (LoadedSiblingCache.TryGetValue(siblingCacheKey, out var cached) && cached != null)
                return cached;

            string prevScope = _activeLoadScope;
            _activeLoadScope = scopeKey;
            try
            {
                var loaded = Assembly.Load(bytes);
                LoadedSiblingCache[siblingCacheKey] = loaded;
                ScopeByAssembly[loaded] = scopeKey;
                return loaded;
            }
            catch (Exception e)
            {
                Plugin.Log($"sibling assembly load '{reqName}' (scope {scopeKey}) failed: {e.Message}");
                return null;
            }
            finally
            {
                _activeLoadScope = prevScope;
            }
        }

        internal static IPevEventModule CreateModule(EventManifest manifest, IPackageContext context, ICoreServices core)
        {
            if (manifest == null || manifest.Tier == RuntimeTier.Script) return null;
            if (!Plugin.Trust.IsTrusted(manifest.AssemblySha256)) return null;

            EnsureResolverInstalled();
            string cacheKey = $"{manifest.PackageId}|{manifest.AssemblySha256}";

            string prevScope = _activeLoadScope;
            _activeLoadScope = cacheKey;
            try
            {
                if (!AssemblyCache.TryGetValue(cacheKey, out var assembly) || assembly == null)
                {
                    var siblings = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                    foreach (string relPath in manifest.RuntimeAssemblies)
                    {
                        if (string.Equals(relPath, manifest.AssemblyPath, StringComparison.OrdinalIgnoreCase)) continue;
                        byte[] sibBytes = EventLoader.ReadResource(manifest.SourcePath, relPath);
                        if (sibBytes != null && sibBytes.Length > 0)
                            siblings[Path.GetFileNameWithoutExtension(relPath)] = sibBytes;
                    }
                    if (siblings.Count > 0) SiblingDllsByScope[cacheKey] = siblings;

                    byte[] mainBytes = EventLoader.ReadResource(manifest.SourcePath, manifest.AssemblyPath);
                    if (mainBytes == null || mainBytes.Length == 0)
                        throw new InvalidDataException("native assembly missing: " + manifest.AssemblyPath);

                    assembly = Assembly.Load(mainBytes);
                    AssemblyCache[cacheKey] = assembly;
                    ScopeByAssembly[assembly] = cacheKey;
                }

                Type entry = assembly.GetType(manifest.EntryType, throwOnError: false, ignoreCase: false);
                if (entry == null)
                    throw new TypeLoadException($"entryType '{manifest.EntryType}' not found in {manifest.AssemblyPath}");
                if (!typeof(IPevEventModule).IsAssignableFrom(entry))
                    throw new InvalidCastException($"entryType '{manifest.EntryType}' does not implement IPevEventModule");

                var module = (IPevEventModule)Activator.CreateInstance(entry);
                var guarded = new FaultGuardedModule(manifest.PackageId, module);
                guarded.Initialize(context, core);
                return guarded;
            }
            finally
            {
                _activeLoadScope = prevScope;
            }
        }
    }

    /// <summary>Isolates uncaught module exceptions so one broken .event never crashes the host.</summary>
    internal sealed class FaultGuardedModule : IPevEventModule
    {
        private readonly string _packageId;
        private readonly IPevEventModule _inner;
        private bool _faulted;

        internal bool Faulted => _faulted;

        internal FaultGuardedModule(string packageId, IPevEventModule inner)
        {
            _packageId = packageId;
            _inner = inner;
        }

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            if (_faulted) return;
            try { _inner.Initialize(package, core); }
            catch (Exception e) { Trip("Initialize", e); }
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session)
        {
            if (_faulted) return null;
            try
            {
                var rt = _inner.CreateRuntime(session);
                return rt == null ? null : new FaultGuardedRuntime(_packageId, rt);
            }
            catch (Exception e) { Trip("CreateRuntime", e); return null; }
        }

        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor)
        {
            if (_faulted) return null;
            try
            {
                var preview = _inner.CreateEditorPreview(editor);
                return preview == null ? null : new FaultGuardedEditorPreview(_packageId, preview);
            }
            catch (Exception e) { Trip("CreateEditorPreview", e); return null; }
        }

        public IInspectorWidget CreateInspectorWidget(IEditorHost editor)
        {
            if (_faulted) return null;
            try
            {
                var widget = _inner.CreateInspectorWidget(editor);
                return widget == null ? null : new FaultGuardedInspectorWidget(_packageId, widget);
            }
            catch (Exception e) { Trip("CreateInspectorWidget", e); return null; }
        }

        public void Dispose()
        {
            try { _inner.Dispose(); }
            catch (Exception e) { Plugin.Log($"[{_packageId}] Dispose failed: {e.Message}"); }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Plugin.Log($"[{_packageId}] module faulted in {stage}; isolated and disabled: {e}");
        }
    }

    internal sealed class FaultGuardedRuntime : IEventRuntime
    {
        private readonly string _packageId;
        private readonly IEventRuntime _inner;
        private bool _faulted;

        internal FaultGuardedRuntime(string packageId, IEventRuntime inner)
        {
            _packageId = packageId;
            _inner = inner;
        }

        public void OnCompileChart(PEV.Contracts.Game.IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted) return;
            try { _inner.OnCompileChart(compiler, instances); }
            catch (Exception e) { Trip("OnCompileChart", e); }
        }

        public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted) return;
            try { _inner.OnSessionStart(instances); }
            catch (Exception e) { Trip("OnSessionStart", e); }
        }

        public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
        {
            if (_faulted) return;
            try { _inner.OnTrigger(instance, ctx); }
            catch (Exception e) { Trip("OnTrigger", e); }
        }

        public void OnFrameUpdate(FrameContext ctx)
        {
            if (_faulted) return;
            try { _inner.OnFrameUpdate(ctx); }
            catch (Exception e) { Trip("OnFrameUpdate", e); }
        }

        public void OnLateUpdate(FrameContext ctx)
        {
            if (_faulted) return;
            try { _inner.OnLateUpdate(ctx); }
            catch (Exception e) { Trip("OnLateUpdate", e); }
        }

        public void OnPauseChanged(bool paused)
        {
            if (_faulted) return;
            try { _inner.OnPauseChanged(paused); }
            catch (Exception e) { Trip("OnPauseChanged", e); }
        }

        public void OnRewind(RewindContext ctx)
        {
            if (_faulted) return;
            try { _inner.OnRewind(ctx); }
            catch (Exception e) { Trip("OnRewind", e); }
        }

        public void Dispose()
        {
            try { _inner.Dispose(); }
            catch (Exception e) { Plugin.Log($"[{_packageId}] runtime Dispose failed: {e.Message}"); }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Plugin.Log($"[{_packageId}] runtime faulted in {stage}; isolated and disabled: {e}");
        }
    }

    internal sealed class FaultGuardedEditorPreview : IEditorPreviewSession
    {
        private readonly string _packageId;
        private readonly IEditorPreviewSession _inner;
        private bool _faulted;

        internal FaultGuardedEditorPreview(string packageId, IEditorPreviewSession inner)
        {
            _packageId = packageId;
            _inner = inner;
        }

        public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted) return;
            try { _inner.OnInstancesChanged(instances); }
            catch (Exception e) { Trip("OnInstancesChanged", e); }
        }

        public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection)
        {
            if (_faulted) return;
            try { _inner.OnSelectionChanged(selection); }
            catch (Exception e) { Trip("OnSelectionChanged", e); }
        }

        public void OnTransactionApplied(EditorTransactionKind kind)
        {
            if (_faulted) return;
            try { _inner.OnTransactionApplied(kind); }
            catch (Exception e) { Trip("OnTransactionApplied", e); }
        }

        public void OnEditorUpdate(float deltaTime)
        {
            if (_faulted) return;
            try { _inner.OnEditorUpdate(deltaTime); }
            catch (Exception e) { Trip("OnEditorUpdate", e); }
        }

        public void OnEditorLateUpdate(float deltaTime)
        {
            if (_faulted) return;
            try { _inner.OnEditorLateUpdate(deltaTime); }
            catch (Exception e) { Trip("OnEditorLateUpdate", e); }
        }

        public void Dispose()
        {
            try { _inner.Dispose(); }
            catch (Exception e) { Plugin.Log($"[{_packageId}] editor preview Dispose failed: {e.Message}"); }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Plugin.Log($"[{_packageId}] editor preview faulted in {stage}; isolated and disabled: {e}");
        }
    }

    internal sealed class FaultGuardedInspectorWidget : IInspectorWidget
    {
        private readonly string _packageId;
        private readonly IInspectorWidget _inner;
        private bool _faulted;

        internal FaultGuardedInspectorWidget(string packageId, IInspectorWidget inner)
        {
            _packageId = packageId;
            _inner = inner;
        }

        public void OnSelectionChanged(IReadOnlyList<IParamMutation> selection)
        {
            if (_faulted) return;
            try { _inner.OnSelectionChanged(selection); }
            catch (Exception e) { Trip("OnSelectionChanged", e); }
        }

        public void OnTransactionApplied(EditorTransactionKind kind)
        {
            if (_faulted) return;
            try { _inner.OnTransactionApplied(kind); }
            catch (Exception e) { Trip("OnTransactionApplied", e); }
        }

        public void OnDrawOverlayGui(Rect safeArea)
        {
            if (_faulted) return;
            try { _inner.OnDrawOverlayGui(safeArea); }
            catch (Exception e) { Trip("OnDrawOverlayGui", e); }
        }

        public void MountUnityUi(RectTransform hostContainer)
        {
            if (_faulted) return;
            try { _inner.MountUnityUi(hostContainer); }
            catch (Exception e) { Trip("MountUnityUi", e); }
        }

        public void Dispose()
        {
            try { _inner.Dispose(); }
            catch (Exception e) { Plugin.Log($"[{_packageId}] inspector widget Dispose failed: {e.Message}"); }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Plugin.Log($"[{_packageId}] inspector widget faulted in {stage}; isolated and disabled: {e}");
        }
    }
}
