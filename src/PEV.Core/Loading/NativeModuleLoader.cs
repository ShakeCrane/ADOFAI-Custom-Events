using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using PEV.Contracts.Editor;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Packages;
using PEV.Core;
using PEV.Model;

namespace PEV.Loading
{
    /// <summary>
    /// Loads and caches native .event managed assemblies keyed by (packageId, sha256)
    /// so Unity Mono (.NET 4.8) never leaks duplicate assemblies across chart reloads.
    /// </summary>
    internal static class NativeModuleLoader
    {
        private static readonly Dictionary<string, Assembly> AssemblyCache =
            new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Dictionary<string, byte[]>> SiblingDllsByScope =
            new Dictionary<string, Dictionary<string, byte[]>>(StringComparer.OrdinalIgnoreCase);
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

            foreach (var scope in SiblingDllsByScope.Values)
            {
                if (scope.TryGetValue(reqName, out var bytes))
                {
                    try { return Assembly.Load(bytes); }
                    catch (Exception e) { Plugin.Log($"sibling assembly load '{reqName}' failed: {e.Message}"); }
                }
            }
            return null;
        }

        internal static IPevEventModule CreateModule(EventManifest manifest, IPackageContext context, ICoreServices core)
        {
            if (manifest == null || manifest.Tier == RuntimeTier.Script) return null;
            if (!Plugin.Trust.IsTrusted(manifest.AssemblySha256)) return null;

            EnsureResolverInstalled();
            string cacheKey = $"{manifest.PackageId}|{manifest.AssemblySha256}";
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
            try { return _inner.CreateEditorPreview(editor); }
            catch (Exception e) { Trip("CreateEditorPreview", e); return null; }
        }

        public IInspectorWidget CreateInspectorWidget(IEditorHost editor)
        {
            if (_faulted) return null;
            try { return _inner.CreateInspectorWidget(editor); }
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

        public void OnCompileChart(PEV.Contracts.Game.IChartCompiler compiler, IReadOnlyList<PEV.Contracts.Storage.IParamSnapshot> instances)
        {
            if (_faulted) return;
            try { _inner.OnCompileChart(compiler, instances); }
            catch (Exception e) { Trip("OnCompileChart", e); }
        }

        public void OnSessionStart(IReadOnlyList<PEV.Contracts.Storage.IParamSnapshot> instances)
        {
            if (_faulted) return;
            try { _inner.OnSessionStart(instances); }
            catch (Exception e) { Trip("OnSessionStart", e); }
        }

        public void OnTrigger(PEV.Contracts.Storage.IParamSnapshot instance, TriggerContext ctx)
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
}
