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
        internal PEV.Contracts.Packages.IPackageContext Context;
            internal IPevEventModule NativeModule;

            public void Dispose()
            {
                try { NativeModule?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{PackageId}] module dispose failed: {e.Message}"); }
                NativeModule = null;

            try { (Context as IDisposable)?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{PackageId}] context dispose failed: {e.Message}"); }
                Context = null;
            }
        }

        internal sealed class LoadContext
        {
            internal string Path;
            internal LevelData Level;
            internal bool Succeeded;
            internal LoadContext Parent;
            internal Dictionary<string, object> Root;
        }

        private sealed class ChartState
        {
            internal LevelData Level;
            internal string Path;
            internal string Directory;
            internal long SaveRevision;
            internal string SavedPath;
            internal readonly List<string> Problems = new List<string>();
            internal readonly List<PackageSnapshot> Catalog = new List<PackageSnapshot>();
            internal readonly List<PackageSnapshot> Migrators = new List<PackageSnapshot>();
            internal readonly Dictionary<string, EventManifest> ExistingTypes = new Dictionary<string, EventManifest>(StringComparer.Ordinal);
            internal readonly List<(EventManifest Manifest, bool Used)> Pending = new List<(EventManifest, bool)>();
            internal bool Editor, HasContent, Refreshed, EditorDirty;
        }

        [ThreadStatic] private static LoadContext _loading;
        private static ChartState _current;
        private static readonly List<LoadedPackage> ActivePackages = new List<LoadedPackage>();

        internal static bool Exporting;
        internal static IReadOnlyList<LoadedPackage> Active => ActivePackages;
        internal static string CurrentChartDirectory => _current == null ? ActiveDirectory() : _current.Directory;

        internal static LoadContext Begin(LevelData level, string path) =>
            _loading = new LoadContext { Path = path, Level = level, Parent = _loading };

        internal static bool IsLoading(LevelData level) => !Exporting && level != null &&
            ReferenceEquals(_loading?.Level, level);

        // LevelData.LoadLevel may decode twice. Neither attempt owns the live document.
        internal static void Prepare(LevelData level, Dictionary<string, object> root)
        {
            if (IsLoading(level)) _loading.Root = root;
        }

        internal static bool End(LoadContext context, bool succeeded)
        {
            if (context == null || !ReferenceEquals(_loading, context)) return false;
            _loading = context.Parent;
            if (!succeeded || Exporting || _loading != null || context.Level == null || context.Root == null)
                return false;
            Commit(context.Level, context.Path, context.Root);
            return true;
        }

        internal static void NewDocument(LevelData level, string path = null)
        {
            if (level == null || _loading != null || Exporting) return;
            // A proposed Save As destination does not own the document until ConfirmSave.
            Commit(level, null, new Dictionary<string, object>());
        }

        internal static bool IsCurrent(LevelData level) =>
            _current != null && ReferenceEquals(_current.Level, level);

        private static string DirectoryOf(string path)
        {
            try { return string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path)); }
            catch { return null; }
        }

        internal static bool SamePath(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            try { return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        internal static bool CanSave(LevelData level) => IsCurrent(level) && _loading == null && !Exporting;
        internal static long SaveRevision => _current?.SaveRevision ?? 0;

        internal static void ConfirmSave(LevelData level, string levelPath)
        {
            if (!CanSave(level) || !File.Exists(levelPath)) return;
            _current.SavedPath = Path.GetFullPath(levelPath);
            ++_current.SaveRevision;
            UpdateChartDirectory(_current.SavedPath);
        }

        internal static void UpdateChartDirectory(string levelPath)
        {
            var current = _current;
            string directory = DirectoryOf(levelPath);
            if (current == null || directory == null || _loading != null || Exporting) return;
            if (SamePath(current.Directory, directory)) current.Path = Path.GetFullPath(levelPath);
            else RebindAfterSaveAs(current, Path.GetFullPath(levelPath), directory);
        }

        internal static void UpdateActiveLevel(LevelData level)
        {
            if (_current == null || level == null || _loading != null || Exporting) return;
            _current.Level = level;
            MarkEditorDirty();
        }

        internal static void MarkEditorDirty()
        {
            if (_current?.Editor == true && _current.Catalog.Count > 0 && _loading == null && !Exporting)
                _current.EditorDirty = true;
        }

        internal static void FlushEditorChanges(scnEditor editor)
        {
            if (_current?.EditorDirty != true || _loading != null || Exporting || _refreshing ||
            !IsCurrent(editor.levelData) || !HostRuntimeGateway.Runtime.EditorIsEditing(editor)) return;
            RefreshActive(_current.Level);
        }

        internal static string ActiveDirectory()
        {
            if (_current != null) return _current.Directory;
            string path = null;
            try { path = scnGame.instance?.levelPath; } catch { }
            if (string.IsNullOrEmpty(path))
                try { path = ADOBase.levelPath; } catch { }
            return DirectoryOf(path);
        }

        internal static string ResolveChartAsset(string relative, string directory = null) =>
            EventLoader.ResolveFile(directory ?? CurrentChartDirectory, relative);

        private static void Commit(LevelData level, string path, Dictionary<string, object> root)
        {
            // No calls to modules, Unity registration, teardown, or trust UI while staging.
            // A failure here leaves the previous document, including its pending prompts, intact.
            var state = ChartDependencies.Read(root);
            var rows = ChartDependencies.UsedEvents(root).ToList();
            var editor = ADOBase.editor;
            var next = new ChartState { Level = level, Path = path, Directory = DirectoryOf(path),
                Editor = !ReferenceEquals(editor, null) && editor != null,
                HasContent = state.Error != null || state.Entries.Count > 0 ||
                    rows.Count > 0 || HasRawCarriers(root) };
            Stage(next, state, rows, null);
            Switch(next, state);
        }

        private static bool HasRawCarriers(Dictionary<string, object> root)
        {
            bool Any(string key, Func<IDictionary<string, object>, bool> match)
            {
                if (!root.TryGetValue(key, out var list) || !(list is System.Collections.IEnumerable items)) return false;
                foreach (var item in items)
                    if (item is IDictionary<string, object> d && match(d)) return true;
                return false;
            }
            string Field(IDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? v as string : null;
            return Any("actions", d => Field(d, "eventType") == "EditorComment" && EventInstanceData.IsPevComment(Field(d, "comment"))) ||
                Any("decorations", d => DecorationCarrier.ReadFields(
                    Field(d, "eventType"), Field(d, "tag"), Field(d, "decorationImage"), Field(d, "maskingTarget"), out _) != null);
        }

        private static IEnumerable<LevelEvent> Events(LevelData level)
        {
            if (level.levelEvents != null)
                foreach (var e in level.levelEvents) if (e != null) yield return e;
            if (level.decorations != null)
                foreach (var e in level.decorations) if (e != null) yield return e;
        }

        private static IEnumerable<EventInstanceData> EnabledRows(LevelData level, bool attached)
        {
            foreach (var ev in Events(level))
            {
                if (!ev.active) continue;
                EventInstanceData data = null;
                if (attached) LevelStorage.TryGetData(ev, out data);
                else if (ev.eventType == LevelEventType.EditorComment)
                    data = EventInstanceData.ParseComment(ev.GetString("comment"), out _);
                else if (DecorationCarrier.IsCarrierType(ev.eventType))
                    data = DecorationCarrier.ReadFields(ev.eventType.ToString(), ev.GetString("tag"),
                        ev.GetString("decorationImage"), ev.GetString("maskingTarget"), out _);
                if (data != null && !data.IsPlaceholder && data.UnparsedPayload == null && data.NonObjectPayload == null)
                    yield return data;
            }
        }

        private static void Stage(ChartState next, ChartDependencies.State state, List<EventInstanceData> rows, ChartState previous)
        {
            if (state.Error != null || state.OpaqueRoot != null || state.InvalidRoot != null)
            {
                next.Problems.Add("事件依赖声明无效：" + state.Error);
                return;
            }
            if (!next.Editor && rows.Count == 0) return;
            var report = EventLoader.ScanChartDirectory(next.Directory);
            foreach (string issue in report.Errors) next.Problems.Add("事件包无法加载：" + issue);
            var sources = report.Packages;
            if (previous != null)
            {
                // Save As preserves the exact contents in use, not just the runtime DLL hash.
                // Replacements and previously missing definitions require an explicit reopen.
                sources = sources.Where(s => previous.Catalog.All(p => p.PackageId != s.PackageId ||
                    p.ContentSha256V1 == s.ContentSha256V1) && s.Events.All(m =>
                    !next.ExistingTypes.TryGetValue(m.Id, out var prior) || prior.PackageId == s.PackageId)).ToList();
            }
            var chosen = PackageSelection.Resolve(sources, state, rows, next.Problems, allowMigration: previous == null);
            var enabled = EnabledRows(next.Level, previous != null).ToLookup(d => d.Id, StringComparer.Ordinal);
            var references = rows.ToLookup(d => d.Id, StringComparer.Ordinal);
            var native = new List<PackageSnapshot>();
            var plannedChoices = new HashSet<string>(StringComparer.Ordinal);
            foreach (var package in chosen)
            {
                var entry = state.Find(package.PackageId);
                bool Matches(EventManifest m, EventInstanceData d) => (entry != null || state.Entries.Count == 0 || previous != null) &&
                    (string.IsNullOrEmpty(d.PackageId) || d.PackageId == package.PackageId) &&
                    (previous != null || (d.Version == package.Version || package.Tier != RuntimeTier.Script && (entry == null || entry.Version == d.Version)));
                bool used = package.Events.Any(m => references[m.Id].Any(d => Matches(m, d)));
                if (!used && !next.Editor) continue;
                var feature = EventLoader.MissingCapability(package, next.Editor);
                if (feature != null)
                {
                    next.Problems.Add($"{package.PackageId} 缺少必要能力：{feature}");
                    continue;
                }
                bool run = used && package.Events.Any(m => enabled[m.Id].Any(d => Matches(m, d)));
                if (package.Tier != RuntimeTier.Script && !Plugin.Trust.IsTrusted(package.AssemblySha256))
                {
                    if (next.Editor || run) next.Pending.Add((package.Events[0], used));
                    if (used) next.Problems.Add("原生事件包未获信任，已只读保留：" + package.PackageId);
                    continue;
                }
                if (!ChoiceEnumFactory.TryReservePackage(package.Events, plannedChoices, out string choiceProblem))
                {
                    next.Problems.Add($"{package.PackageId}：{choiceProblem}");
                    continue;
                }
                next.Catalog.Add(package);
                if (!run || package.Tier == RuntimeTier.Script) continue;
                native.Add(package);
                // Only a migration can need an entry point during Restore. Ordinary modules
                // must wait until RefreshActive sees an enabled row bound to this provider.
                if (previous == null && package.Events.Any(m => enabled[m.Id].Any(d =>
                    d.Version != package.Version && Matches(m, d)))) next.Migrators.Add(package);
            }
            foreach (var pair in NativeModuleLoader.ValidateBatch(native))
            {
                next.Problems.Add(pair.Key.PackageId + "：" + pair.Value);
                next.Migrators.Remove(pair.Key);
                next.Catalog.Remove(pair.Key);
            }
        }

        private static void Switch(ChartState next, ChartDependencies.State state)
        {
            // Past this boundary the old document must never be reactivated with the new tables.
            Safe(HostRuntimeGateway.Runtime.ObjectHostClose);
            ResetSession();
            _current = next;
            try
            {
                ChartDependencies.Set(next.Level, state);
                foreach (var package in next.Migrators)
                    if (!StartPackage(package, next)) next.Catalog.Remove(package);
                Publish(next);
                foreach (var item in next.Pending) Plugin.Trust.QueueIfNeeded(item.Manifest, item.Used);
                if (Plugin.Trust.HasPending) Safe(TrustPromptOverlay.EnsureVisible);
                next.Pending.Clear();
                next.Migrators.Clear();
            }
            catch (Exception e)
            {
                next.Problems.Add("事件包注册失败，已转为只读占位：" + e.GetType().Name);
                ResetSession();
                next.Catalog.Clear();
                next.Pending.Clear();
                next.Migrators.Clear();
                Safe(() => Publish(next));
            }
        }

        private static void Publish(ChartState chart)
        {
            if (!chart.HasContent && chart.Catalog.Count == 0) return;
            var definitions = chart.Catalog.SelectMany(p => p.Events).ToList();
            var supplied = new HashSet<string>(definitions.Select(m => m.Id), StringComparer.Ordinal);
            definitions.AddRange(chart.ExistingTypes.Values.Where(m => !supplied.Contains(m.Id)));
            definitions.Insert(0, PlaceholderEvent.Build());
            EventRegistry.RegisterAll(definitions, Plugin.Log);
            EventRegistry.PublishToGame(Plugin.Log);
            if (chart.Editor) HostRuntimeGateway.Runtime.PalettePublishCurrentEditor();
        }

        private static bool StartPackage(PackageSnapshot package, ChartState chart)
        {
            var active = new LoadedPackage { PackageId = package.PackageId, Primary = package.Events[0] };
            try
            {
            active.Context = HostRuntimeGateway.Runtime.CreatePackageContext(active.Primary, chart.Directory);
                if (package.Tier != RuntimeTier.Script)
                {
                    active.NativeModule = NativeModuleLoader.CreateModule(active.Primary, active.Context, CoreServices.Instance);
                    if (active.NativeModule == null) throw new InvalidOperationException("native module initialization failed");
                }
                active.Events.AddRange(package.Events);
                ActivePackages.Add(active);
                return true;
            }
            catch (Exception e)
            {
                active.Dispose();
                string detail = e.GetType().Name;
                try { detail += ": " + e.Message; } catch { }
                chart.Problems.Add($"原生事件包初始化失败，已隔离：{package.PackageId} ({detail})");
                return false;
            }
        }

        internal static bool? Dirty(scnEditor editor)
        {
            try { return HarmonyLib.AccessTools.Field(typeof(scnEditor), "_unsavedChanges")?.GetValue(editor) as bool?; }
            catch { return null; }
        }

        internal static void ReloadCurrentChartAfterTrustChange()
        {
            try
            {
                var chart = _current;
                if (chart == null || _loading != null || Exporting) return;
                var game = scnGame.instance;
                var editor = ADOBase.editor;
                string path = chart.Path;
                bool StillCurrent() => ReferenceEquals(_current, chart) && _loading == null && !Exporting &&
                    game != null && ReferenceEquals(scnGame.instance, game) && ReferenceEquals(game.levelData, chart.Level) &&
                    SamePath(game.levelPath, path) && SamePath(chart.Path, path) && File.Exists(path);
                if (!StillCurrent())
                {
                    Plugin.Log("Trust updated; no saved current document to reload.");
                    return;
                }
                if (editor == null)
                {
                    game.LoadAndPlayLevel(path);
                    return;
                }
                var original = chart.Level;
                if (!ReferenceEquals(editor.levelData, original)) return;
                bool? dirty = Dirty(editor);
                if (dirty == true)
                {
                    long before = chart.SaveRevision;
                    editor.SaveLevel();
                    // SaveLevel handles some failures internally, leaving the previous file readable.
                    if (!StillCurrent() || !ReferenceEquals(ADOBase.editor, editor) ||
                        !ReferenceEquals(chart.Level, original) || !ReferenceEquals(editor.levelData, original) ||
                        chart.SaveRevision == before || !SamePath(chart.SavedPath, path)) dirty = null;
                    else dirty = Dirty(editor);
                }
                if (dirty != false)
                {
                    Plugin.Log("Trust updated; save could not be confirmed. Keeping the current edits.");
            PEV.Core.HostRuntimeGateway.Runtime.ReportAdd("ChartPackage", "无法确认谱面保存成功；已保留当前编辑。请手动保存后重新打开谱面。");
            PEV.Core.HostRuntimeGateway.Runtime.ReportSchedule();
                    return;
                }
                editor.OpenLevel(path);
            }
            catch (Exception e) { Plugin.Log("chart reload after trust approval failed: " + e.Message); }
        }

        internal static void AddProblems(LevelData level)
        {
            if (_current == null || !ReferenceEquals(_current.Level, level)) return;
                foreach (string p in _current.Problems) PEV.Core.HostRuntimeGateway.Runtime.ReportAdd("ChartPackage", p);
        }

        // Re-evaluate after Restore and after editor changes. Only bound, enabled rows may
        // create runtime or editor business objects; registration alone grants no callbacks.
        private static bool _refreshing;
        internal static void RefreshActive(LevelData level)
        {
            if (!IsCurrent(level) || Exporting || _loading != null || _refreshing) return;
            var chart = _current;
            chart.EditorDirty = false;
            if (chart.Catalog.Count == 0 && ActivePackages.Count == 0) return;
            _refreshing = true;
            try
            {
                var enabled = new HashSet<EventManifest>();
                foreach (var ev in Events(level))
                    if (ev.active && LevelStorage.TryGetData(ev, out var data) && !data.IsCopyPendingReUid &&
                        LevelStorage.TryProvider(ev, data, out var manifest)) enabled.Add(manifest);
                var wanted = chart.Catalog.Where(p => p.Events.Any(enabled.Contains)).ToList();
                if (chart.Refreshed && ActivePackages.Count == wanted.Count &&
                    ActivePackages.All(p => p.Events.All(enabled.Contains)) && ActivePackages.Sum(p => p.Events.Count) == enabled.Count) return;

                if (chart.Refreshed)
                {
                    Safe(HostRuntimeGateway.Runtime.PreviewClear);
                    Safe(HostRuntimeGateway.Runtime.InspectorSlotClear);
                    Safe(RuntimeHost.Shutdown);
                }
                for (int i = ActivePackages.Count - 1; i >= 0; --i)
                {
                    var active = ActivePackages[i];
                    if (wanted.Any(p => p.PackageId == active.PackageId)) continue;
                    ActivePackages.RemoveAt(i);
                    active.Dispose();
                }
                var rejected = NativeModuleLoader.ValidateBatch(wanted.Where(p => p.Tier != RuntimeTier.Script));
                foreach (var package in wanted)
                {
                    var active = ActivePackages.Find(p => p.PackageId == package.PackageId);
                    if (active == null)
                    {
                        if (rejected.TryGetValue(package, out var reason) || !StartPackage(package, chart))
                        {
                            if (reason != null) chart.Problems.Add(package.PackageId + "：" + reason);
                            Quarantine(chart, package);
                            continue;
                        }
                        active = ActivePackages[ActivePackages.Count - 1];
                    }
                    active.Events.Clear();
                    active.Events.AddRange(package.Events.Where(enabled.Contains));
                }
                chart.Refreshed = true;
                if (chart.Editor && ActivePackages.Count > 0)
                {
                    Safe(HostRuntimeGateway.Runtime.PreviewRebuild);
                    Safe(HostRuntimeGateway.Runtime.InspectorSlotRebuild);
                }
            }
            finally { _refreshing = false; }
        }

        private static void Quarantine(ChartState chart, PackageSnapshot package)
        {
            chart.Catalog.Remove(package);
            foreach (var row in Events(chart.Level))
                if (LevelStorage.TryGetData(row, out var data) && data.PackageId == package.PackageId) data.IsPlaceholder = true;
            foreach (var m in package.Events) m.IsPlaceholder = true;
            if (chart.Editor)
            {
                Safe(() => HostRuntimeGateway.Runtime.PaletteClearCurrentEditor());
                Safe(() => HostRuntimeGateway.Runtime.PalettePublishCurrentEditor());
            }
        }

        private static void RebindAfterSaveAs(ChartState previous, string path, string directory)
        {
            var next = new ChartState { Level = previous.Level, Path = path, Directory = directory,
                SavedPath = previous.SavedPath, SaveRevision = previous.SaveRevision, HasContent = previous.HasContent,
                Editor = previous.Editor };
            var state = ChartDependencies.Get(next.Level);
            var rows = new List<EventInstanceData>();
            try
            {
                foreach (var ev in Events(next.Level))
                {
                    if (!LevelStorage.TryGetData(ev, out var data)) continue;
                    rows.Add(data);
                    // The editor retains the original LevelEvent objects across Save As. Keep
                    // their type identity even when the destination has no matching provider,
                    // without retaining the old snapshot, DLLs, asset paths or controls.
                    if (EventRegistry.TryGetByType(ev.eventType, out var old) && old.Id != PlaceholderEvent.Id &&
                        !next.ExistingTypes.ContainsKey(old.Id))
                        next.ExistingTypes.Add(old.Id, new EventManifest { Id = old.Id, PackageId = old.PackageId,
                            Version = old.Version, Kind = old.Kind, Category = old.Category, IsPlaceholder = true });
                }
                next.HasContent |= rows.Count != 0;
                Stage(next, state, rows.Where(d => !d.IsPlaceholder).ToList(), previous);
            }
            catch (Exception e)
            {
                // The save has already completed. Never resume the previous directory's owners.
                next.Problems.Add("另存后无法验证新目录中的事件包：" + e.GetType().Name);
                next.Catalog.Clear();
                next.Pending.Clear();
                next.Migrators.Clear();
            }
            Switch(next, state);
            try
            {
                foreach (var ev in Events(next.Level))
                {
                    if (!LevelStorage.TryGetData(ev, out var data) || data.IsPlaceholder) continue;
                    if (LevelStorage.TryProvider(ev, data, out _)) continue;
                    data.IsPlaceholder = true;
                    next.Problems.Add("另存后原事件包不可用，已保留只读数据：" + data.Id);
                }
                RefreshActive(next.Level);
            }
            catch (Exception e)
            {
                state.WriteBlockReason = "另存后未能完整恢复事件，已阻止写入，请重新打开谱面。";
                next.Problems.Add(state.WriteBlockReason);
                Safe(() => Plugin.Log(state.WriteBlockReason + " " + e.GetType().Name));
            }
            finally { Safe(() => HostRuntimeGateway.Runtime.ObjectHostOpen(next.Level, next.Directory, ADOBase.editor)); }
            if (next.Problems.Count > 0)
            {
                Safe(() => AddProblems(next.Level));
            Safe(PEV.Core.HostRuntimeGateway.Runtime.ReportSchedule);
            }
        }

        internal static void Unload()
        {
            _loading = null;
            ResetSession();
            _current = null;
        }

        private static void Safe(Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                try { Plugin.Log($"chart operation {action.Method.Name} failed: {e.GetType().Name}"); } catch { }
            }
        }

        private static void ResetSession()
        {
            Safe(Plugin.Trust.ClearPending);
            Safe(TrustPromptOverlay.ResetBatchState);
            Safe(HostRuntimeGateway.Runtime.PreviewClear);
            Safe(HostRuntimeGateway.Runtime.InspectorSlotClear);
            Safe(RuntimeHost.Shutdown);
            for (int i = ActivePackages.Count - 1; i >= 0; i--) Safe(ActivePackages[i].Dispose);
            ActivePackages.Clear();
            Safe(ResourceScopeRegistry.ClearAll);
            // Host clears the seven services in the same order and isolates each failure.
            Safe(() => HostRuntimeGateway.Runtime.ClearAll());
            Safe(() => HostRuntimeGateway.Runtime.PaletteClearCurrentEditor());
            Safe(EventRegistry.ClearChart);
        }
    }
}
