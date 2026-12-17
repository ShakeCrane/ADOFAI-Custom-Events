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
    /// Thread-safe native .event assembly loader.
    /// Loads strictly from immutable SHA-256-verified bytes captured during scanning (zero TOCTOU),
    /// keys caches by (packageId, assemblyPath, sha256), and scopes sibling DLL resolution strictly
    /// to the requesting assembly's package scope.
    /// </summary>
    internal static class NativeModuleLoader
    {
        private static readonly object Sync = new object();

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
            lock (Sync)
            {
                if (_resolverInstalled) return;
                _resolverInstalled = true;
                AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            var reqName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(reqName)) return null;

            if (string.Equals(reqName, "PEV.Contracts", StringComparison.OrdinalIgnoreCase))
                return typeof(IPevEventModule).Assembly;

            string scopeKey = null;
            lock (Sync)
            {
                if (args.RequestingAssembly != null && ScopeByAssembly.TryGetValue(args.RequestingAssembly, out var reqScope))
                    scopeKey = reqScope;
                else if (!string.IsNullOrEmpty(_activeLoadScope))
                    scopeKey = _activeLoadScope;
            }

            // Never guess from unrelated historical scopes when RequestingAssembly is unknown!
            if (string.IsNullOrEmpty(scopeKey)) return null;
            return TryLoadSiblingFromScope(scopeKey, reqName);
        }

        private static Assembly TryLoadSiblingFromScope(string scopeKey, string reqName)
        {
            byte[] bytes;
            string siblingCacheKey = scopeKey + "|" + reqName;
            lock (Sync)
            {
                if (LoadedSiblingCache.TryGetValue(siblingCacheKey, out var cached) && cached != null)
                    return cached;
                if (!SiblingDllsByScope.TryGetValue(scopeKey, out var scope) || !scope.TryGetValue(reqName, out bytes))
                    return null;
            }

            string prevScope = _activeLoadScope;
            _activeLoadScope = scopeKey;
            try
            {
                var loaded = Assembly.Load(bytes);
                lock (Sync)
                {
                    LoadedSiblingCache[siblingCacheKey] = loaded;
                    ScopeByAssembly[loaded] = scopeKey;
                }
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
            string normAsmPath = (manifest.AssemblyPath ?? "").Replace('\\', '/');
            string cacheKey = $"{manifest.PackageId}|{normAsmPath}|{manifest.AssemblySha256}";

            string prevScope = _activeLoadScope;
            _activeLoadScope = cacheKey;
            try
            {
                Assembly assembly;
                lock (Sync)
                {
                    AssemblyCache.TryGetValue(cacheKey, out assembly);
                }

                if (assembly == null)
                {
                    // Read strictly from immutable SHA-256-verified bytes captured during ScanChartDirectory!
                    var verified = manifest.VerifiedRuntimeBytes;
                    if (verified == null || verified.Count == 0)
                        throw new InvalidDataException("verified runtime byte snapshot missing for " + manifest.PackageId);

                    var siblings = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                    byte[] mainBytes = null;
                    foreach (var kv in verified)
                    {
                        string relNorm = kv.Key.Replace('\\', '/');
                        if (string.Equals(relNorm, normAsmPath, StringComparison.OrdinalIgnoreCase))
                            mainBytes = kv.Value;
                        else
                            siblings[Path.GetFileNameWithoutExtension(relNorm)] = kv.Value;
                    }

                    if (mainBytes == null || mainBytes.Length == 0)
                        throw new InvalidDataException("verified native assembly missing from snapshot: " + normAsmPath);

                    lock (Sync)
                    {
                        if (siblings.Count > 0) SiblingDllsByScope[cacheKey] = siblings;
                    }

                    assembly = Assembly.Load(mainBytes);
                    lock (Sync)
                    {
                        AssemblyCache[cacheKey] = assembly;
                        ScopeByAssembly[assembly] = cacheKey;
                    }
                }

                Type entry = assembly.GetType(manifest.EntryType, throwOnError: false, ignoreCase: false);
                if (entry == null)
                    throw new TypeLoadException($"entryType '{manifest.EntryType}' not found in {manifest.AssemblyPath}");
                if (!typeof(IPevEventModule).IsAssignableFrom(entry))
                    throw new InvalidCastException($"entryType '{manifest.EntryType}' does not implement IPevEventModule");

                var module = (IPevEventModule)Activator.CreateInstance(entry);
                var guarded = new FaultGuardedModule(manifest.PackageId, module);
                guarded.Initialize(context, core);
                if (guarded.Faulted)
                {
                    guarded.Dispose();
                    return null;
                }
                return guarded;
            }
            finally
            {
                _activeLoadScope = prevScope;
            }
        }
    }

    /// <summary>Isolates uncaught module exceptions and tracks optional contracts (IPackageMigrator, IExportAssetProvider).</summary>
    internal sealed class FaultGuardedModule : IPevEventModule, IPackageMigrator, IExportAssetProvider
    {
        private readonly string _packageId;
        private readonly IPevEventModule _inner;
        private readonly List<string> _childOwners = new List<string>();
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

        private static long _scopeSeq;

        internal static string NextScopedOwner(string packageId, string role) =>
            $"{packageId}@{role}-{System.Threading.Interlocked.Increment(ref _scopeSeq)}";

        private void TrackChildOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            lock (_childOwners) _childOwners.Add(ownerId);
        }

        private void UntrackChildOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            lock (_childOwners) _childOwners.Remove(ownerId);
        }

        private void CleanupAllTrackedOwners()
        {
            List<string> snapshot;
            lock (_childOwners)
            {
                snapshot = new List<string>(_childOwners);
                _childOwners.Clear();
            }
            for (int i = 0; i < snapshot.Count; i++)
                Core.ResourceScopeRegistry.CleanupOwner(snapshot[i]);
            Core.ResourceScopeRegistry.CleanupOwner(_packageId);
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session)
        {
            if (_faulted) return null;
            string ownerId = !string.IsNullOrEmpty(session?.ResourceOwnerId)
                ? session.ResourceOwnerId
                : NextScopedOwner(_packageId, "rt");
            TrackChildOwner(ownerId);
            try
            {
                var rt = _inner.CreateRuntime(session);
                if (rt == null)
                {
                    UntrackChildOwner(ownerId);
                    Core.ResourceScopeRegistry.CleanupOwner(ownerId);
                    return null;
                }
                return new FaultGuardedRuntime(ownerId, rt, () => UntrackChildOwner(ownerId));
            }
            catch (Exception e)
            {
                UntrackChildOwner(ownerId);
                Core.ResourceScopeRegistry.CleanupOwner(ownerId);
                Trip("CreateRuntime", e);
                return null;
            }
        }

        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor)
        {
            if (_faulted) return null;
            string ownerId = NextScopedOwner(_packageId, "preview");
            TrackChildOwner(ownerId);
            try
            {
                var scopedEditor = editor != null ? new Editor.ScopedEditorHost(editor, ownerId) : null;
                var preview = _inner.CreateEditorPreview(scopedEditor);
                if (preview == null)
                {
                    UntrackChildOwner(ownerId);
                    Core.ResourceScopeRegistry.CleanupOwner(ownerId);
                    return null;
                }
                return new FaultGuardedEditorPreview(ownerId, preview, () => UntrackChildOwner(ownerId));
            }
            catch (Exception e)
            {
                UntrackChildOwner(ownerId);
                Core.ResourceScopeRegistry.CleanupOwner(ownerId);
                Trip("CreateEditorPreview", e);
                return null;
            }
        }

        public IInspectorWidget CreateInspectorWidget(IEditorHost editor)
        {
            if (_faulted) return null;
            string ownerId = NextScopedOwner(_packageId, "inspector");
            TrackChildOwner(ownerId);
            try
            {
                var scopedEditor = editor != null ? new Editor.ScopedEditorHost(editor, ownerId) : null;
                var widget = _inner.CreateInspectorWidget(scopedEditor);
                if (widget == null)
                {
                    UntrackChildOwner(ownerId);
                    Core.ResourceScopeRegistry.CleanupOwner(ownerId);
                    return null;
                }
                return new FaultGuardedInspectorWidget(ownerId, widget, () => UntrackChildOwner(ownerId));
            }
            catch (Exception e)
            {
                UntrackChildOwner(ownerId);
                Core.ResourceScopeRegistry.CleanupOwner(ownerId);
                Trip("CreateInspectorWidget", e);
                return null;
            }
        }

        public bool CanMigrate(string eventId, string fromVersion, string toVersion)
        {
            if (_faulted || !(_inner is IPackageMigrator m)) return false;
            try { return m.CanMigrate(eventId, fromVersion, toVersion); }
            catch (Exception e)
            {
                Plugin.Log($"[{_packageId}] CanMigrate faulted (non-fatal): {e.Message}");
                return false;
            }
        }

        public bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error)
        {
            error = null;
            if (_faulted || !(_inner is IPackageMigrator m)) { error = "migrator unavailable"; return false; }
            try { return m.TryMigrate(eventId, fromVersion, toVersion, parameters, out error); }
            catch (Exception e)
            {
                error = e.Message;
                Plugin.Log($"[{_packageId}] TryMigrate faulted (non-fatal): {e.Message}");
                return false;
            }
        }

        public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted || !(_inner is IExportAssetProvider p)) return Array.Empty<ExportAssetRequest>();
            try { return p.CollectExportAssets(instances) ?? Array.Empty<ExportAssetRequest>(); }
            catch (Exception e)
            {
                Plugin.Log($"[{_packageId}] CollectExportAssets faulted (non-fatal): {e.Message}");
                return Array.Empty<ExportAssetRequest>();
            }
        }

        public void Dispose()
        {
            try { _inner.Dispose(); }
            catch (Exception e) { Plugin.Log($"[{_packageId}] Dispose failed: {e.Message}"); }
            finally { CleanupAllTrackedOwners(); }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            CleanupAllTrackedOwners();
            Plugin.Log($"[{_packageId}] module faulted in {stage}; isolated and resources cleaned: {e}");
        }
    }

    internal sealed class FaultGuardedRuntime : IEventRuntime
    {
        private readonly string _ownerId;
        private readonly IEventRuntime _inner;
        private readonly Action _onRelease;
        private bool _faulted;

        internal bool Faulted => _faulted;

        internal FaultGuardedRuntime(string ownerId, IEventRuntime inner, Action onRelease = null)
        {
            _ownerId = ownerId;
            _inner = inner;
            _onRelease = onRelease;
        }

        public void OnCompileChart(PEV.Contracts.Game.IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted) return;
            var staging = compiler as Bridge.ChartCompilerHost;
            int checkpoint = staging?.BeginPackageTransaction() ?? 0;
            try
            {
                _inner.OnCompileChart(compiler, instances);
                staging?.CommitPackageTransaction();
            }
            catch (Exception e)
            {
                staging?.RollbackPackageTransaction(checkpoint);
                Trip("OnCompileChart", e);
            }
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
            catch (Exception e) { Plugin.Log($"[{_ownerId}] runtime Dispose failed: {e.Message}"); }
            finally
            {
                Core.ResourceScopeRegistry.CleanupOwner(_ownerId);
                try { _onRelease?.Invoke(); } catch { }
            }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Core.ResourceScopeRegistry.CleanupOwner(_ownerId);
            Plugin.Log($"[{_ownerId}] runtime faulted in {stage}; isolated and side-effects rolled back: {e}");
        }
    }

    internal sealed class FaultGuardedEditorPreview : IEditorPreviewSession
    {
        private readonly string _ownerId;
        private readonly IEditorPreviewSession _inner;
        private readonly Action _onRelease;
        private bool _faulted;

        internal FaultGuardedEditorPreview(string ownerId, IEditorPreviewSession inner, Action onRelease = null)
        {
            _ownerId = ownerId;
            _inner = inner;
            _onRelease = onRelease;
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
            catch (Exception e) { Plugin.Log($"[{_ownerId}] editor preview Dispose failed: {e.Message}"); }
            finally
            {
                Core.ResourceScopeRegistry.CleanupOwner(_ownerId);
                try { _onRelease?.Invoke(); } catch { }
            }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Core.ResourceScopeRegistry.CleanupOwner(_ownerId);
            Plugin.Log($"[{_ownerId}] editor preview faulted in {stage}; isolated and disabled: {e}");
        }
    }

    internal sealed class FaultGuardedInspectorWidget : IInspectorWidget
    {
        private readonly string _ownerId;
        private readonly IInspectorWidget _inner;
        private readonly Action _onRelease;
        private bool _faulted;

        internal FaultGuardedInspectorWidget(string ownerId, IInspectorWidget inner, Action onRelease = null)
        {
            _ownerId = ownerId;
            _inner = inner;
            _onRelease = onRelease;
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
            catch (Exception e) { Plugin.Log($"[{_ownerId}] inspector widget Dispose failed: {e.Message}"); }
            finally
            {
                Core.ResourceScopeRegistry.CleanupOwner(_ownerId);
                try { _onRelease?.Invoke(); } catch { }
            }
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            Core.ResourceScopeRegistry.CleanupOwner(_ownerId);
            Plugin.Log($"[{_ownerId}] inspector widget faulted in {stage}; isolated and disabled: {e}");
        }
    }
}
