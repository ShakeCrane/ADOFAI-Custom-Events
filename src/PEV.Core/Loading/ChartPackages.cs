using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ADOFAI;
using PEV.Contracts.Lifecycle;
using PEV.Core;
using PEV.Editor;
using PEV.Model;
using PEV.Registry;
using PEV.Runtime;
using PEV.Storage;

namespace PEV.Loading
{
    /// <summary>
    /// Surface 2: Strict single-package chart isolation + SHA-256 trust enforcement.
    /// Never resolves dependencies from global folders or other .event packages.
    /// </summary>
    internal static class ChartPackages
    {
        internal sealed class LoadedPackage : IDisposable
        {
            internal string PackageId;
            internal EventManifest Primary;
            internal readonly List<EventManifest> Events = new List<EventManifest>();
            internal PackageContextImpl Context;
            internal IPevEventModule NativeModule;

            public void Dispose()
            {
                try { NativeModule?.Dispose(); } catch (Exception e) { Plugin.Log($"[{PackageId}] module dispose error: {e.Message}"); }
                NativeModule = null;
                try { Context?.Dispose(); } catch (Exception e) { Plugin.Log($"[{PackageId}] assets dispose error: {e.Message}"); }
                Context = null;
            }
        }

        internal sealed class LoadContext
        {
            internal LevelData Level;
            internal string Path;
            internal LoadContext PreviousContext;
            internal List<EventManifest> Previous;
            internal ChartDependencies.State PreviousState;
            internal readonly List<string> Problems = new List<string>();
            internal bool Prepared, Succeeded;
        }

        [ThreadStatic] private static LoadContext _current;
        [ThreadStatic] internal static bool Exporting;

        private static readonly Dictionary<string, LoadedPackage> ActivePackages =
            new Dictionary<string, LoadedPackage>(StringComparer.Ordinal);

        internal static IReadOnlyCollection<LoadedPackage> Active => ActivePackages.Values;

        internal static bool TryGetPackage(string packageId, out LoadedPackage pkg) =>
            ActivePackages.TryGetValue(packageId ?? "", out pkg);

        internal static bool IsCurrent(LevelData level) =>
            ReferenceEquals(_current?.Level, level) ||
            (scnGame.instance != null && ReferenceEquals(scnGame.instance.levelData, level));

        internal static string CurrentChartDirectory
        {
            get
            {
                try
                {
                    string path = _current?.Path ?? ADOBase.levelPath;
                    return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path));
                }
                catch { return null; }
            }
        }

        internal static string ResolveChartAsset(string relative, string directory = null)
        {
            if (!EventLoader.IsPackageRelativePath(relative)) return null;
            directory = directory ?? CurrentChartDirectory;
            if (string.IsNullOrEmpty(directory)) return null;
            try
            {
                string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(root, relative));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
                for (string p = full; p.Length >= root.Length; p = Path.GetDirectoryName(p))
                    if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return null;
                return full;
            }
            catch { return null; }
        }

        internal static LoadContext Begin(LevelData level, string path)
        {
            var ctx = new LoadContext
            {
                Level = level,
                Path = path,
                PreviousContext = _current,
                Previous = EventRegistry.All.ToList(),
                PreviousState = ChartDependencies.Get(level)
            };
            _current = ctx;
            return ctx;
        }

        internal static void End(LoadContext context, bool success)
        {
            if (context == null) return;
            try
            {
                if (!success && context.Prepared)
                {
                    ChartDependencies.Set(context.Level, context.PreviousState);
                    Replace(context.Previous);
                }
            }
            catch (Exception e) { Plugin.Log("chart package rollback failed: " + e); }
            finally { if (ReferenceEquals(_current, context)) _current = context.PreviousContext; }
        }

        internal static void Prepare(LevelData level, Dictionary<string, object> root)
        {
            if (Exporting) return;
            var state = ChartDependencies.Read(root);
            ChartDependencies.Set(level, state);
            if (_current == null || !ReferenceEquals(_current.Level, level) || _current.Prepared) return;
            _current.Prepared = true;

            Plugin.Trust.ClearPending();

            string directory = null;
            try
            {
                if (!string.IsNullOrEmpty(_current.Path) && File.Exists(_current.Path))
                    directory = Path.GetDirectoryName(Path.GetFullPath(_current.Path));
            }
            catch (Exception e) { _current.Problems.Add("谱面路径无效：" + e.Message); }

            var report = EventLoader.ScanChartDirectory(directory);
            foreach (var err in report.Errors) _current.Problems.Add("事件包无法加载：" + err);
            if (state.Error != null) _current.Problems.Add("事件依赖声明无效：" + state.Error);

            var selected = new List<EventManifest>();
            var seenEventIds = new HashSet<string>(StringComparer.Ordinal);
            var markerOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pkgGroup in report.Loaded.GroupBy(m => m.PackageId, StringComparer.Ordinal))
            {
                var pkgEvents = pkgGroup.ToList();
                var primary = pkgEvents[0];

                // Enforce SHA-256 trust gate for native/hybrid .event packages.
                if (primary.Tier != RuntimeTier.Script && !Plugin.Trust.IsTrusted(primary.AssemblySha256))
                {
                    Plugin.Trust.QueueIfNeeded(primary);
                    _current.Problems.Add($"原生事件包等待信任确认（已以只读占位加载）：{primary.DisplayName} ({Path.GetFileName(primary.SourcePath)})");
                    continue;
                }

                bool valid = true;
                foreach (var m in pkgEvents)
                {
                    if (m.Id == PlaceholderEvent.Id)
                    {
                        _current.Problems.Add("事件 ID 为内部保留名称：" + m.Id);
                        valid = false;
                        break;
                    }
                    if (!seenEventIds.Add(m.Id))
                    {
                        _current.Problems.Add("谱面目录中事件 ID 重复：" + m.Id);
                        valid = false;
                        break;
                    }
                    if (m.DecorationBacked)
                    {
                        string marker = DecorationCarrier.MarkerFor(m);
                        if (markerOwners.TryGetValue(marker, out var owner) && owner != m.Id)
                        {
                            _current.Problems.Add($"装饰标识冲突：{marker} ({owner} / {m.Id})");
                            valid = false;
                            break;
                        }
                        markerOwners[marker] = m.Id;
                    }
                }
                if (valid) selected.AddRange(pkgEvents);
            }

            bool hasUsedEvents = ChartDependencies.UsedEvents(root).Any();
            if (selected.Count > 0 || state.Entries.Count > 0 || hasUsedEvents)
                selected.Insert(0, PlaceholderEvent.Build());

            Replace(selected);
            Plugin.Log($"chart packages: {directory ?? "<none>"}; {report.Summary()}; registered={selected.Count}; activeModules={ActivePackages.Count}");
        }

        internal static void ReloadCurrentChartAfterTrustChange()
        {
            try
            {
                var editor = ADOBase.editor;
                string path = !string.IsNullOrEmpty(scnGame.instance?.levelPath)
                    ? scnGame.instance.levelPath
                    : ADOBase.levelPath;

                if (editor != null && !string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    Plugin.Log("reloading editor chart after trust approval: " + path);
                    editor.OpenLevel(path);
                    return;
                }

                var game = scnGame.instance;
                if (game != null && !string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    var ctrl = ADOBase.controller;
                    if (ctrl != null && ctrl.paused)
                    {
                        try { ctrl.TogglePauseGame(); } catch { }
                    }
                    Plugin.Log("reloading play-mode chart after trust approval: " + path);
                    game.LoadAndPlayLevel(path);
                }
            }
            catch (Exception e) { Plugin.Log("chart reload after trust approval failed: " + e.Message); }
        }

        internal static void AddProblems(LevelData level)
        {
            if (_current == null || !ReferenceEquals(_current.Level, level)) return;
            foreach (string p in _current.Problems) EditorReport.Add("ChartPackage", p);
        }

        internal static void Unload()
        {
            EditorPreviewHost.Clear();
            InspectorSlotHost.Clear();
            RuntimeHost.Shutdown();
            DisposeActivePackages();
            Output.CameraPassHost.ClearAll();
            Output.CameraArbitratorHost.ClearAll();
            Output.AudioHostImpl.ClearAll();
            Output.OverlayHostImpl.ClearAll();
            Bridge.GameControlArbitratorHost.ClearAll();
            Bridge.GameSignalsHost.ClearAll();
            ClearPaletteAndRegistry();
        }

        private static void Replace(List<EventManifest> manifests)
        {
            EditorPreviewHost.Clear();
            InspectorSlotHost.Clear();
            RuntimeHost.Shutdown();
            DisposeActivePackages();
            Bridge.GameControlArbitratorHost.ClearAll();
            Bridge.GameSignalsHost.ClearAll();
            ClearPaletteAndRegistry();

            if (manifests == null || manifests.Count == 0) return;

            EventRegistry.RegisterAll(manifests, Plugin.Log);
            EventRegistry.PublishToGame(Plugin.Log);

            var coreServices = CoreServices.Instance;
            foreach (var grp in manifests.Where(m => !m.IsPlaceholder).GroupBy(m => m.PackageId, StringComparer.Ordinal))
            {
                var list = grp.ToList();
                var primary = list[0];
                var pkg = new LoadedPackage
                {
                    PackageId = primary.PackageId,
                    Primary = primary,
                    Context = new PackageContextImpl(primary)
                };
                pkg.Events.AddRange(list);

                if (primary.Tier != RuntimeTier.Script)
                {
                    try
                    {
                        pkg.NativeModule = NativeModuleLoader.CreateModule(primary, pkg.Context, coreServices);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log($"[{primary.PackageId}] native module load failed: {e}");
                        EditorReport.Add("NativeModule", $"事件包 '{primary.DisplayName}' 原生模块加载失败：{e.Message}");
                    }
                }
                ActivePackages[primary.PackageId] = pkg;
            }

            if (ADOBase.editor != null) ChartEventPalette.Publish(ADOBase.editor);
            EditorPreviewHost.RebuildFromActivePackages();
            InspectorSlotHost.RebuildFromActivePackages();
        }

        private static void DisposeActivePackages()
        {
            foreach (var pkg in ActivePackages.Values) pkg.Dispose();
            ActivePackages.Clear();
        }

        private static void ClearPaletteAndRegistry()
        {
            if (ADOBase.editor != null) ChartEventPalette.Clear(ADOBase.editor);
            DecorationParams.ClearChart();
            EventRegistry.ClearChart();
        }
    }
}
