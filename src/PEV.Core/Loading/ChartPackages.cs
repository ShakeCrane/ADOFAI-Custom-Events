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
    /// Chart-scoped package discovery, strict per-physical-package validation, SHA-256 trust gating,
    /// atomic activation/rollback, and session cleanup.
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
                try { NativeModule?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{PackageId}] module dispose failed: {e.Message}"); }
                NativeModule = null;

                try { Context?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{PackageId}] context dispose failed: {e.Message}"); }
                Context = null;
            }
        }

        internal sealed class LoadContext
        {
            internal string Path;
            internal LevelData Level;
            internal ChartDependencies.State PreviousDeps;
            internal List<EventManifest> PreviousManifests;
            internal ChartState PreviousChartState;
            internal bool Succeeded;
        }

        internal sealed class ChartState
        {
            internal LevelData Level;
            internal string Directory;
            internal readonly List<string> Problems = new List<string>();
        }

        private static LoadContext _loading;
        private static ChartState _current;
        private static readonly List<LoadedPackage> ActivePackages = new List<LoadedPackage>();

        internal static bool Exporting;
        internal static IReadOnlyList<LoadedPackage> Active => ActivePackages;
        internal static string CurrentChartDirectory => _current?.Directory ?? ActiveDirectory();

        internal static LoadContext Begin(LevelData level, string path)
        {
            var prev = EventRegistry.All.ToList();
            return _loading = new LoadContext
            {
                Path = path,
                Level = level,
                PreviousDeps = ChartDependencies.Get(level),
                PreviousManifests = prev,
                PreviousChartState = _current
            };
        }

        internal static void End(LoadContext context, bool succeeded)
        {
            if (ReferenceEquals(_loading, context)) _loading = null;
            if (succeeded || context == null) return;

            // Full rollback on failed load: restore dependencies, chart directory state, clear pending
            // trust prompts from the failed chart, and re-arm previous session.
            Plugin.Trust.ClearPending();
            TrustPromptOverlay.ResetBatchState();
            ChartDependencies.Set(context.Level, context.PreviousDeps);
            _current = context.PreviousChartState;
            Replace(context.PreviousManifests, _current?.Directory);
            if (_current?.Level != null && EventRegistry.All.Count > 0)
                RuntimeHost.Ensure().Rebuild(_current.Level);
        }

        internal static bool IsCurrent(LevelData level) =>
            _current != null && ReferenceEquals(_current.Level, level);

        internal static void UpdateChartDirectory(string levelPath)
        {
            if (string.IsNullOrEmpty(levelPath)) return;
            string dir = Path.GetDirectoryName(levelPath);
            if (string.IsNullOrEmpty(dir)) return;
            if (_current != null) _current.Directory = dir;
        }

        internal static void UpdateActiveLevel(LevelData level)
        {
            if (_current != null && level != null)
                _current.Level = level;
        }

        internal static string ActiveDirectory()
        {
            if (!string.IsNullOrEmpty(_loading?.Path))
            {
                try { return Path.GetDirectoryName(_loading.Path); } catch { }
            }
            string path = null;
            try { path = scnGame.instance?.levelPath; } catch { }
            if (string.IsNullOrEmpty(path))
            {
                try { path = ADOBase.levelPath; } catch { }
            }
            try { return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path); }
            catch { return null; }
        }

        internal static string ResolveChartAsset(string relative, string directory = null)
        {
            string root = directory ?? ActiveDirectory();
            if (string.IsNullOrEmpty(root) || !EventLoader.IsPackageRelativePath(relative)) return null;
            try
            {
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(fullRoot, relative));
                return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
            }
            catch { return null; }
        }

        internal static void Prepare(LevelData level, Dictionary<string, object> root)
        {
            if (Exporting) return;

            var state = ChartDependencies.Read(root);
            ChartDependencies.Set(level, state);

            string directory = ActiveDirectory();
            _current = new ChartState { Level = level, Directory = directory };
            Plugin.Trust.ClearPending();
            TrustPromptOverlay.ResetBatchState();

            var usedEvents = ChartDependencies.UsedEvents(root).ToList();
            var usedEventIds = new HashSet<string>(usedEvents.Select(e => e.Id), StringComparer.Ordinal);
            var declaredByPkgId = new Dictionary<string, ChartDependencies.Entry>(StringComparer.Ordinal);
            foreach (var entry in state.Entries)
                if (!declaredByPkgId.ContainsKey(entry.PackageId))
                    declaredByPkgId[entry.PackageId] = entry;

            var report = EventLoader.ScanChartDirectory(directory);
            foreach (var err in report.Errors) _current.Problems.Add("事件包无法加载：" + err);
            if (state.Error != null) _current.Problems.Add("事件依赖声明无效：" + state.Error);

            // Resolve duplicate physical packages sharing the same PackageId WITHOUT merging files.
            var resolvedPackages = SelectUniquePhysicalPackages(report.Packages, declaredByPkgId, _current.Problems);

            bool isPlayModeOnly = ADOBase.editor == null;
            var selected = new List<EventManifest>();
            var seenEventIds = new HashSet<string>(StringComparer.Ordinal);
            var markerOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var snap in resolvedPackages)
            {
                if (snap.Events.Count == 0) continue;
                var primary = snap.Events[0];

                // In pure play mode (non-editor), never activate or prompt for unused packages sitting
                // in the same folder! Only activate packages actually referenced by this chart.
                bool referencedByChart = declaredByPkgId.ContainsKey(snap.PackageId) ||
                                         snap.Events.Any(e => usedEventIds.Contains(e.Id));
                if (isPlayModeOnly && !referencedByChart)
                    continue;

                // Enforce SHA-256 trust gate for native/hybrid .event packages.
                if (snap.Tier != RuntimeTier.Script && !Plugin.Trust.IsTrusted(snap.AssemblySha256))
                {
                    Plugin.Trust.QueueIfNeeded(primary, usedByChart: referencedByChart);
                    _current.Problems.Add($"原生事件包等待信任确认（已以只读占位加载）：{primary.DisplayName} ({Path.GetFileName(snap.SourcePath)})");
                    continue;
                }

                // Atomic per-package validation: validate into local sets FIRST so a rejected package
                // NEVER pollutes seenEventIds or markerOwners for subsequent valid packages!
                var localIds = new HashSet<string>(StringComparer.Ordinal);
                var localMarkers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool valid = true;

                foreach (var m in snap.Events)
                {
                    if (m.Id == PlaceholderEvent.Id)
                    {
                        _current.Problems.Add("事件 ID 为内部保留名称：" + m.Id);
                        valid = false;
                        break;
                    }
                    if (!localIds.Add(m.Id) || seenEventIds.Contains(m.Id))
                    {
                        _current.Problems.Add($"谱面目录中事件 ID 重复：{m.Id} ({Path.GetFileName(snap.SourcePath)})");
                        valid = false;
                        break;
                    }
                    if (m.DecorationBacked)
                    {
                        string marker = DecorationCarrier.MarkerFor(m);
                        if ((markerOwners.TryGetValue(marker, out var owner) && owner != m.Id) ||
                            (localMarkers.TryGetValue(marker, out owner) && owner != m.Id))
                        {
                            _current.Problems.Add($"装饰标识冲突：{marker} ({owner} / {m.Id})");
                            valid = false;
                            break;
                        }
                        localMarkers[marker] = m.Id;
                    }
                }

                if (valid)
                {
                    foreach (var id in localIds) seenEventIds.Add(id);
                    foreach (var kv in localMarkers) markerOwners[kv.Key] = kv.Value;
                    selected.AddRange(snap.Events);
                }
            }

            // Always register PlaceholderEvent when any custom event, dependency, or @PEV2 comment exists
            // (including unparseable @PEV2 comments!) so read-only placeholders can always be displayed.
            bool hasAnyPevContent = selected.Count > 0 || state.Entries.Count > 0 || usedEvents.Count > 0 || HasRawPevComments(root);
            if (hasAnyPevContent)
                selected.Insert(0, PlaceholderEvent.Build());

            Replace(selected, directory);
            Plugin.Log($"chart packages: {directory ?? "<none>"}; {report.Summary()}; registered={selected.Count}; activeModules={ActivePackages.Count}");
        }

        private static bool HasRawPevComments(Dictionary<string, object> root)
        {
            if (root == null || !root.TryGetValue("actions", out var rawActions) || !(rawActions is System.Collections.IEnumerable actions))
                return false;
            foreach (var obj in actions)
            {
                if (obj is IDictionary<string, object> d &&
                    d.TryGetValue("comment", out var c) &&
                    EventInstanceData.IsPevComment(c?.ToString()))
                    return true;
            }
            return false;
        }

        private static List<PackageSnapshot> SelectUniquePhysicalPackages(
            List<PackageSnapshot> snapshots,
            Dictionary<string, ChartDependencies.Entry> declaredByPkgId,
            List<string> problems)
        {
            var result = new List<PackageSnapshot>();
            foreach (var grp in snapshots.GroupBy(s => s.PackageId, StringComparer.Ordinal))
            {
                var list = grp.ToList();
                if (list.Count == 1)
                {
                    result.Add(list[0]);
                    continue;
                }

                // Multiple physical files claim the same packageId: pick ONLY if the chart explicitly
                // disambiguates by filename or SHA-256; never merge two physical files!
                if (declaredByPkgId.TryGetValue(grp.Key, out var dep))
                {
                    var bySha = !string.IsNullOrEmpty(dep.Sha256)
                        ? list.Where(s => string.Equals(s.AssemblySha256, dep.Sha256, StringComparison.OrdinalIgnoreCase)).ToList()
                        : new List<PackageSnapshot>();
                    if (bySha.Count == 1) { result.Add(bySha[0]); continue; }

                    var byFile = !string.IsNullOrEmpty(dep.File)
                        ? list.Where(s => string.Equals(Path.GetFileName(s.SourcePath), dep.File, StringComparison.OrdinalIgnoreCase)).ToList()
                        : new List<PackageSnapshot>();
                    if (byFile.Count == 1) { result.Add(byFile[0]); continue; }
                }

                problems.Add($"谱面目录中存在多个相同 packageId 的物理事件包 '{grp.Key}'（{string.Join(", ", list.Select(s => Path.GetFileName(s.SourcePath)))}），已全部跳过以防错绑");
            }
            return result;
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
                    if (EditorHostImpl.HasUnsavedChanges(editor))
                    {
                        Plugin.Log("saving unsaved editor changes before trust reload: " + path);
                        try { editor.SaveLevel(); }
                        catch (Exception saveEx)
                        {
                            Plugin.Log("save before trust reload failed; aborting reload to protect edits: " + saveEx.Message);
                            return;
                        }
                    }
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
            Plugin.Trust.ClearPending();
            TrustPromptOverlay.ResetBatchState();
            _current = null;
            CleanupSessionResources();
            ClearPaletteAndRegistry();
        }

        private static void CleanupSessionResources()
        {
            EditorPreviewHost.Clear();
            InspectorSlotHost.Clear();
            RuntimeHost.Shutdown();
            DisposeActivePackages();
            Core.ResourceScopeRegistry.ClearAll();
            Output.CameraPassHost.ClearAll();
            Output.CameraArbitratorHost.ClearAll();
            Output.AudioHostImpl.ClearAll();
            Output.OverlayHostImpl.ClearAll();
            Bridge.GameControlArbitratorHost.ClearAll();
            Bridge.GameSignalsHost.ClearAll();
            Bridge.GameJudgmentHost.ClearAll();
        }

        private static void Replace(List<EventManifest> manifests, string chartDirectory = null)
        {
            CleanupSessionResources();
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
                    Context = new PackageContextImpl(primary, chartDirectory)
                };
                pkg.Events.AddRange(list);

                if (primary.Tier != RuntimeTier.Script)
                {
                    try
                    {
                        pkg.NativeModule = NativeModuleLoader.CreateModule(primary, pkg.Context, coreServices);
                        if (pkg.NativeModule == null)
                        {
                            string msg = $"原生事件模块初始化失败（已隔离）：{primary.DisplayName}";
                            _current?.Problems.Add(msg);
                            EditorReport.Add("NativeModule", msg);
                        }
                    }
                    catch (Exception e)
                    {
                        string msg = $"原生事件模块加载失败：{primary.DisplayName} ({e.Message})";
                        Plugin.Log(msg);
                        _current?.Problems.Add(msg);
                        EditorReport.Add("NativeModule", msg);
                    }
                }
                ActivePackages.Add(pkg);
            }

            if (ADOBase.editor != null)
            {
                ChartEventPalette.Publish(ADOBase.editor);
                EditorPreviewHost.RebuildFromActivePackages();
                InspectorSlotHost.RebuildFromActivePackages();
            }
        }

        private static void DisposeActivePackages()
        {
            for (int i = ActivePackages.Count - 1; i >= 0; i--)
                ActivePackages[i].Dispose();
            ActivePackages.Clear();
        }

        private static void ClearPaletteAndRegistry()
        {
            try { ChartEventPalette.Clear(ADOBase.editor); }
            catch (Exception e) { Plugin.Log("chart palette clear failed: " + e.Message); }
            DecorationParams.ClearChart();
            EventRegistry.ClearChart();
        }
    }
}
