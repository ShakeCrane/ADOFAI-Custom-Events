using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// <summary>One content identity per CLR simple name in the process. The UMM resolver can
    /// run first, so enforce isolation before binding, not by assuming resolver precedence.</summary>
    internal static class NativeModuleLoader
    {
        private const int MaxImages = 256;
        private const long MaxImageBytes = 256L * 1024 * 1024;
        private static readonly object Sync = new object();
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        private static readonly Dictionary<string, (NativeImage Image, Assembly Bound)> Loaded =
            new Dictionary<string, (NativeImage, Assembly)>(Names);
        private static readonly Dictionary<Assembly, HashSet<string>> Allowed = new Dictionary<Assembly, HashSet<string>>();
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
            var requested = new AssemblyName(args.Name);
            lock (Sync)
            {
                if (args.RequestingAssembly == null || !Allowed.TryGetValue(args.RequestingAssembly, out var scope)) return null;
                if (Names.Equals(requested.Name, "PEV.Contracts")) return typeof(IPevEventModule).Assembly;
                // The game-facing host ships inside the Core install directory and is loaded by
                // Plugin.Load. A module compiled against it must bind to that one resident copy,
                // never to a second copy bundled in a package or to a default-probed duplicate.
                var host = HostRuntimeGateway.HostAssembly;
                if (host != null && Names.Equals(requested.Name, host.GetName().Name) &&
                    (requested.Version == null || requested.Version.Equals(host.GetName().Version)))
                    return host;
                if (!scope.Contains(requested.Name) || !Loaded.TryGetValue(requested.Name, out var image)) return null;
                return requested.Version == null || Names.Equals(requested.FullName, image.Image.FullName) ? image.Bound : null;
            }
        }

        private static Dictionary<string, NativeImage> Inspect(PackageSnapshot package)
        {
            if (package.Images != null) return package.Images;
            var images = new Dictionary<string, NativeImage>(Names);
            foreach (var item in package.VerifiedRuntimeBytes)
            {
                var image = NativeImage.Inspect(item.Key, item.Value);
                if (images.ContainsKey(image.Name)) throw new InvalidDataException("duplicate assembly: " + image.Name);
                images.Add(image.Name, image);
            }
            if (images.Count == 0) throw new InvalidDataException("no native assembly");
            package.Images = images;
            return images;
        }

        // The entire batch is checked before the first Assembly.Load. Do not allow the first
        // entry in an archive or in the chart directory to reserve a conflicting CLR name.
        internal static Dictionary<PackageSnapshot, string> ValidateBatch(IEnumerable<PackageSnapshot> sources)
        {
            var errors = new Dictionary<PackageSnapshot, string>();
            var packages = sources.Distinct().ToList();
            if (packages.Count == 0) return errors;
            lock (Sync)
            {
                var foreign = new HashSet<string>(Names);
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var name = assembly.GetName().Name;
                    if (!Loaded.TryGetValue(name, out var existing) || !ReferenceEquals(existing.Bound, assembly)) foreign.Add(name);
                }
                var claims = new Dictionary<string, List<(PackageSnapshot Package, NativeImage Image)>>(Names);
                foreach (var package in packages)
                {
                    try
                    {
                        foreach (var image in Inspect(package).Values)
                        {
                            if (!claims.TryGetValue(image.Name, out var list))
                                claims.Add(image.Name, list = new List<(PackageSnapshot, NativeImage)>());
                            list.Add((package, image));
                        }
                    }
                    catch (Exception e)
                    {
                        errors[package] = "无法验证原生程序集元数据：" + (e.InnerException ?? e).Message;
                    }
                }

                var external = new HashSet<string>(Names);
                foreach (var bound in Loaded.Values)
                    foreach (var reference in bound.Image.References)
                        if (!Loaded.ContainsKey(reference.Name)) external.Add(reference.Name);
                foreach (var claim in claims)
                {
                    var name = claim.Key;
                    var hash = claim.Value[0].Image.Hash;
                    if (foreign.Contains(name) || external.Contains(name) ||
                        (Loaded.TryGetValue(name, out var existing) && existing.Image.Hash != hash) ||
                        claim.Value.Any(c => c.Image.Hash != hash))
                        foreach (var owner in claim.Value) errors[owner.Package] = "进程内程序集身份冲突：" + name;
                }
                foreach (var package in packages)
                {
                    if (errors.ContainsKey(package)) continue;
                    var scope = Inspect(package);
                    foreach (var image in scope.Values)
                        foreach (var reference in image.References)
                        {
                            if (scope.TryGetValue(reference.Name, out var target))
                            {
                                if (!Names.Equals(reference.FullName, target.FullName))
                                    errors[package] = "包内依赖版本不符：" + reference.FullName;
                            }
                            else if (Loaded.ContainsKey(reference.Name) || claims.ContainsKey(reference.Name))
                                errors[package] = "缺少本包依赖，不能借用其他包的 DLL：" + reference.Name;
                        }
                }
                var additions = claims.Where(c => !Loaded.ContainsKey(c.Key) && c.Value.Any(i => !errors.ContainsKey(i.Package)))
                    .Select(c => c.Value[0].Image).ToList();
                if (Loaded.Count + additions.Count > MaxImages ||
                    Loaded.Values.Sum(v => (long)v.Image.Length) + additions.Sum(i => (long)i.Length) > MaxImageBytes)
                    foreach (var package in packages)
                        if (!errors.ContainsKey(package) && package.Images.Keys.Any(n => !Loaded.ContainsKey(n)))
                            errors[package] = "已达进程原生程序集累计上限，请重启游戏";
            }
            return errors;
        }

        private static Assembly Bind(PackageSnapshot package, string mainPath)
        {
            lock (Sync)
            {
                // Recheck the resident set in case another load intervened during chart setup.
                if (ValidateBatch(new[] { package }).TryGetValue(package, out var reason))
                    throw new InvalidDataException(reason);
                var scope = Inspect(package);
                var main = scope.Values.Single(i => Names.Equals(i.Path, mainPath));
                foreach (var image in scope.Values.OrderBy(i => i == main))
                {
                    if (Loaded.ContainsKey(image.Name)) continue;
                    var assembly = Assembly.Load(package.VerifiedRuntimeBytes[image.Path]);
                    if (assembly.ManifestModule.ModuleVersionId != image.Mvid || !Names.Equals(assembly.FullName, image.FullName))
                        throw new FileLoadException("unexpected loaded assembly identity: " + image.Name);
                    Loaded.Add(image.Name, (image, assembly));
                    Allowed.Add(assembly, new HashSet<string>(scope.Keys, Names));
                }
                return Loaded[main.Name].Bound;
            }
        }

        internal static IPevEventModule CreateModule(EventManifest manifest, IPackageContext context, ICoreServices core)
        {
            if (manifest == null || manifest.Tier == RuntimeTier.Script) return null;
            var package = EventLoader.SnapshotOf(manifest);
            if (package == null || !Plugin.Trust.IsTrusted(package.AssemblySha256) ||
                !Names.Equals(manifest.AssemblySha256, package.AssemblySha256)) return null;
            EnsureResolverInstalled();
            var assembly = Bind(package, manifest.AssemblyPath.Replace('\\', '/'));
            var entry = assembly.GetType(manifest.EntryType, throwOnError: true, ignoreCase: false);
            if (entry.Assembly != assembly || !typeof(IPevEventModule).IsAssignableFrom(entry))
                throw new InvalidCastException($"invalid module entry '{manifest.EntryType}' in {manifest.AssemblyPath}");
            var module = (IPevEventModule)Activator.CreateInstance(entry);
            var guarded = new FaultGuardedModule(manifest.PackageId, module);
            guarded.Initialize(context, core);
            if (!guarded.Faulted) return guarded;
            guarded.Dispose();
            return null;
        }
    }

    /// <summary>The module and every one of its children own separate, revocable grants.</summary>
    internal sealed class FaultGuardedModule : IPevEventModule, IPackageMigrator, IExportAssetProvider
    {
        private readonly string _packageId, _module;
        private readonly IPevEventModule _inner;
        private readonly HashSet<string> _children = new HashSet<string>(StringComparer.Ordinal);
        private bool _disposed;
        internal bool Faulted { get; private set; }
        private bool Live => !_disposed && !Faulted && ResourceScopeRegistry.IsActive(_module);

        internal FaultGuardedModule(string packageId, IPevEventModule inner)
        {
            _packageId = packageId;
            _inner = inner;
            _module = NextScopedOwner(packageId, "module");
        }

        internal static string NextScopedOwner(string packageId, string role) => ResourceScopeRegistry.Issue(packageId, role);

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            if (!Live) return;
            try
            {
                using (ResourceScopeRegistry.Enter(_module))
                    _inner.Initialize(package, ResourceScopeRegistry.ServicesFor(_module, core));
            }
            catch (Exception e) { Trip("Initialize", e); }
        }

        private T Create<T>(string id, string role, string stage, Func<Action, T> create) where T : class, IDisposable
        {
            if (!ResourceScopeRegistry.Attach(_module, id, role)) return null;
            _children.Add(id);
            void Release() => _children.Remove(id);
            try
            {
                using var callback = ResourceScopeRegistry.Enter(id);
                var child = create(Release);
                if (child != null && Live && ResourceScopeRegistry.IsActive(id))
                {
                    ResourceScopeRegistry.Track(id, child);
                    return child;
                }
                child?.Dispose();
                Release();
                ResourceScopeRegistry.CleanupOwner(id);
            }
            catch (Exception e) { Trip(stage, e); }
            return null;
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session)
        {
            if (!Live || session == null) return null;
            string id = session.ResourceOwnerId;
            return Create(id, session.IsCompileOnly ? "compile" : "rt", "CreateRuntime", done =>
            {
                var rt = _inner.CreateRuntime(session);
                return rt == null ? null : new FaultGuardedRuntime(id, rt, done);
            });
        }

        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor)
        {
            if (!Live) return null;
            var id = NextScopedOwner(_packageId, "preview");
            return Create(id, "preview", "CreateEditorPreview", done =>
            {
                var session = _inner.CreateEditorPreview(editor == null ? null : new ScopedServices.LiveEditor(_module, editor, id));
                return session == null ? null : new FaultGuardedEditorPreview(id, session, done);
            });
        }

        public IInspectorWidget CreateInspectorWidget(IEditorHost editor)
        {
            if (!Live) return null;
            var id = NextScopedOwner(_packageId, "inspector");
            return Create(id, "inspector", "CreateInspectorWidget", done =>
            {
                var widget = _inner.CreateInspectorWidget(editor == null ? null : new ScopedServices.LiveEditor(_module, editor, id));
                return widget == null ? null : new FaultGuardedInspectorWidget(id, widget, done);
            });
        }

        public bool CanMigrate(string eventId, string fromVersion, string toVersion)
        {
            if (!Live || !(_inner is IPackageMigrator m)) return false;
            try { return m.CanMigrate(eventId, fromVersion, toVersion); }
            catch (Exception e) { Report(_packageId, "CanMigrate", e); return false; }
        }

        public bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error)
        {
            error = "migrator unavailable";
            if (!Live || !(_inner is IPackageMigrator m)) return false;
            try { return m.TryMigrate(eventId, fromVersion, toVersion, parameters, out error); }
            catch (Exception e)
            {
                error = Report(_packageId, "TryMigrate", e);
                return false;
            }
        }

        public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)
        {
            if (!Live) return null;
            if (!(_inner is IExportAssetProvider provider)) return Array.Empty<ExportAssetRequest>();
            try { return provider.CollectExportAssets(instances); }
            catch (Exception e) { Report(_packageId, "CollectExportAssets", e); return null; }
        }

        internal static string Report(string id, string stage, Exception e)
        {
            string detail = e.GetType().Name;
            try { detail += ": " + e.Message; } catch { }
            try { Plugin.Log($"[{id}] {stage} failed: {detail}"); } catch { }
            return detail;
        }

        private void Revoke()
        {
            ResourceScopeRegistry.CleanupOwner(_module);
            foreach (string id in new List<string>(_children)) ResourceScopeRegistry.CleanupOwner(id);
            _children.Clear();
        }

        public void Dispose()
        {
            if (_disposed || !ResourceScopeRegistry.IsMainThread) return;
            _disposed = true;
            Revoke();
            try { _inner.Dispose(); }
            catch (Exception e) { Report(_packageId, "Dispose", e); }
        }

        private void Trip(string stage, Exception e)
        {
            Faulted = true;
            Revoke();
            Report(_packageId, stage, e);
        }
    }

    internal abstract class FaultGuardedChild<T> : IDisposable where T : IDisposable
    {
        protected readonly string Owner;
        protected readonly T Inner;
        private readonly Action _release;
        private bool _disposed;
        internal bool Faulted { get; private set; }
        protected bool Live => !_disposed && !Faulted && ResourceScopeRegistry.IsActive(Owner);

        protected FaultGuardedChild(string owner, T inner, Action release)
        {
            Owner = owner;
            Inner = inner;
            _release = release;
        }

        protected void Trip(string stage, Exception e)
        {
            Faulted = true;
            ResourceScopeRegistry.CleanupOwner(Owner);
            FaultGuardedModule.Report(Owner, stage, e);
        }

        public void Dispose()
        {
            if (_disposed || !ResourceScopeRegistry.IsMainThread) return;
            _disposed = true;
            using var closing = ResourceScopeRegistry.Enter(Owner);
            if (ResourceScopeRegistry.IsActive(Owner)) ResourceScopeRegistry.CleanupOwner(Owner);
            try { Inner.Dispose(); }
            catch (Exception e) { FaultGuardedModule.Report(Owner, "Dispose", e); }
            finally { _release?.Invoke(); }
        }
    }

    internal sealed class FaultGuardedRuntime : FaultGuardedChild<IEventRuntime>, IEventRuntime
    {
        internal FaultGuardedRuntime(string ownerId, IEventRuntime inner, Action onRelease = null)
            : base(ownerId, inner, onRelease) { }

        public void OnCompileChart(PEV.Contracts.Game.IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)
        {
            if (!Live) return;
            using var batch = HostRuntimeGateway.Runtime.BeginChartCompilerBatch(compiler);
            try
            {
                using (ResourceScopeRegistry.Enter(Owner)) Inner.OnCompileChart(batch ?? compiler, instances);
                if (Live) batch?.Commit();
            }
            catch (Exception e) { Trip("OnCompileChart", e); }
        }

        public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnSessionStart(instances); }
            catch (Exception e) { Trip("OnSessionStart", e); }
        }

        public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnTrigger(instance, ctx); }
            catch (Exception e) { Trip("OnTrigger", e); }
        }

        public void OnFrameUpdate(FrameContext ctx)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnFrameUpdate(ctx); }
            catch (Exception e) { Trip("OnFrameUpdate", e); }
        }

        public void OnLateUpdate(FrameContext ctx)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnLateUpdate(ctx); }
            catch (Exception e) { Trip("OnLateUpdate", e); }
        }

        public void OnPauseChanged(bool paused)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnPauseChanged(paused); }
            catch (Exception e) { Trip("OnPauseChanged", e); }
        }

        public void OnRewind(RewindContext ctx)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnRewind(ctx); }
            catch (Exception e) { Trip("OnRewind", e); }
        }
    }

    internal sealed class FaultGuardedEditorPreview : FaultGuardedChild<IEditorPreviewSession>, IEditorPreviewSession
    {
        internal FaultGuardedEditorPreview(string ownerId, IEditorPreviewSession inner, Action onRelease = null)
            : base(ownerId, inner, onRelease) { }

        public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnInstancesChanged(instances); }
            catch (Exception e) { Trip("OnInstancesChanged", e); }
        }

        public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnSelectionChanged(selection); }
            catch (Exception e) { Trip("OnSelectionChanged", e); }
        }

        public void OnTransactionApplied(EditorTransactionKind kind)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnTransactionApplied(kind); }
            catch (Exception e) { Trip("OnTransactionApplied", e); }
        }

        public void OnEditorUpdate(float deltaTime)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnEditorUpdate(deltaTime); }
            catch (Exception e) { Trip("OnEditorUpdate", e); }
        }

        public void OnEditorLateUpdate(float deltaTime)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnEditorLateUpdate(deltaTime); }
            catch (Exception e) { Trip("OnEditorLateUpdate", e); }
        }
    }

    internal sealed class FaultGuardedInspectorWidget : FaultGuardedChild<IInspectorWidget>, IInspectorWidget
    {
        internal FaultGuardedInspectorWidget(string ownerId, IInspectorWidget inner, Action onRelease = null)
            : base(ownerId, inner, onRelease) { }

        public void OnSelectionChanged(IReadOnlyList<IParamMutation> selection)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnSelectionChanged(selection); }
            catch (Exception e) { Trip("OnSelectionChanged", e); }
        }

        public void OnTransactionApplied(EditorTransactionKind kind)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnTransactionApplied(kind); }
            catch (Exception e) { Trip("OnTransactionApplied", e); }
        }

        public void OnDrawOverlayGui(Rect safeArea)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.OnDrawOverlayGui(safeArea); }
            catch (Exception e) { Trip("OnDrawOverlayGui", e); }
        }

        public void MountUnityUi(RectTransform hostContainer)
        {
            if (!Live) return;
            try { using (ResourceScopeRegistry.Enter(Owner)) Inner.MountUnityUi(hostContainer); }
            catch (Exception e) { Trip("MountUnityUi", e); }
        }
    }
}
