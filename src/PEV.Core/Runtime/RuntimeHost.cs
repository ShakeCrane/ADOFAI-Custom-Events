using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Model;
using PEV.Storage;
using UnityEngine;

namespace PEV.Runtime
{
    internal sealed class RuntimeHost : MonoBehaviour
    {
        private sealed class SessionInfo : IRuntimeSession
        {
            public string ResourceOwnerId { get; set; }
            public bool IsCompileOnly { get; set; }
            public bool IsEditorPlaytest { get; set; }
            public int StartFloor { get; set; }
            public IReadOnlyList<IParamSnapshot> PackageInstances { get; set; }
        }

        private sealed class Playback
        {
            internal readonly TriggerSchedule Schedule;
            internal readonly List<(string Owner, IEventRuntime Runtime, IReadOnlyList<IParamSnapshot> Instances)> Targets = new();
            internal bool Started, Rewinding;
            internal Playback(IReadOnlyList<IParamSnapshot> chart) => Schedule = new TriggerSchedule(chart);

            internal void Add(string owner, IEventRuntime runtime, IReadOnlyList<IParamSnapshot> instances)
            {
                if (runtime == null) return;
                if (this != _active) { runtime.Dispose(); return; }
                Schedule.Add(runtime, instances);
                Targets.Add((owner, runtime, instances));
            }
        }

        private static RuntimeHost _instance;
        private static Playback _active;

        internal static RuntimeHost Ensure()
        {
            if (_instance != null) return _instance;
            var go = new GameObject("PEV.RuntimeHost");
            DontDestroyOnLoad(go);
            return _instance = go.AddComponent<RuntimeHost>();
        }

        internal static void Shutdown()
        {
            var old = _active;
            _active = null;
            if (_instance != null) Destroy(_instance.gameObject);
            _instance = null;
            if (old == null) return;
            old.Schedule.Cancel();
            foreach (var target in old.Targets)
            {
                try { target.Runtime.Dispose(); }
                catch (Exception e) { FaultGuardedModule.Report(target.Owner, "Dispose", e); }
            }
        }

        private static List<IParamSnapshot> Enabled(LevelData level) =>
            LevelStorage.CollectSnapshots(level).Where(s => s.Enabled).ToList();

        // LINQ GroupBy preserves first appearance both across packages and within each slice.
        private static IEnumerable<(ChartPackages.LoadedPackage Package, IReadOnlyList<IParamSnapshot> Rows)> Packages(
            List<IParamSnapshot> all)
        {
            var packages = ChartPackages.Active.ToDictionary(p => p.PackageId, StringComparer.Ordinal);
            foreach (var group in all.GroupBy(s => s.PackageId, StringComparer.Ordinal))
                if (packages.TryGetValue(group.Key, out var package)) yield return (package, group.ToList().AsReadOnly());
        }

        internal static IEnumerable<(string Path, IReadOnlyList<IParamSnapshot> Rows)> ScriptSlices(
            ChartPackages.LoadedPackage package, IReadOnlyList<IParamSnapshot> rows)
        {
            if (package.Primary.Tier != RuntimeTier.Script && package.Primary.Tier != RuntimeTier.Hybrid) yield break;
            var paths = package.Events.Where(e => !string.IsNullOrWhiteSpace(e.ScriptEntry))
                .ToDictionary(e => e.Id, e => e.ScriptEntry, StringComparer.Ordinal);
            foreach (var group in rows.Where(s => s.Enabled && paths.ContainsKey(s.EventId))
                         .GroupBy(s => paths[s.EventId], StringComparer.OrdinalIgnoreCase))
                yield return (group.Key, group.ToList().AsReadOnly());
        }

        private static IEventRuntime Native(ChartPackages.LoadedPackage pkg, IReadOnlyList<IParamSnapshot> rows,
            bool compile, int floor, out string owner)
        {
            owner = FaultGuardedModule.NextScopedOwner(pkg.PackageId, compile ? "compile" : "rt");
            IEventRuntime rt = null;
            try
            {
                return rt = pkg.NativeModule.CreateRuntime(new SessionInfo
                {
                    ResourceOwnerId = owner, IsCompileOnly = compile, IsEditorPlaytest = ADOBase.isLevelEditor,
                    StartFloor = floor, PackageInstances = rows
                });
            }
            finally
            {
                if (rt == null && ResourceScopeRegistry.IsActive(owner)) ResourceScopeRegistry.CleanupOwner(owner);
            }
        }

        private static bool Prepare(LevelData level)
        {
            if (level == null || ChartPackages.Exporting || !ChartPackages.IsCurrent(level)) return false;
            ChartPackages.RefreshActive(level);
            return ChartPackages.IsCurrent(level) && ChartPackages.Active.Count != 0;
        }

        internal static void CompileChart(IChartCompiler compiler, LevelData level)
        {
            if (compiler == null || !Prepare(level)) return;
            foreach (var (pkg, rows) in Packages(Enabled(level)))
            {
                if (!ChartPackages.IsCurrent(level)) return;
                using var package = HostRuntimeGateway.Runtime.BeginChartCompilerBatch(compiler);
                var emitter = package ?? compiler;
                try
                {
                    if (pkg.NativeModule != null)
                    {
                        using var native = Native(pkg, rows, true, 0, out _);
                        native?.OnCompileChart(emitter, rows);
                        if (pkg.NativeModule is FaultGuardedModule { Faulted: true } ||
                            native is FaultGuardedRuntime { Faulted: true }) continue;
                    }
                    var slices = ScriptSlices(pkg, rows).ToList();
                    if (slices.Count > 0 && ADOBase.isLevelEditor)
                        HostRuntimeGateway.Current?.PreviewSuspendScripts();
                    foreach (var (path, instances) in slices)
                    {
                        if (package?.Rejected == true) break;
                        var js = pkg.Context.Assets.ReadAllText(path);
                        if (js == null) throw new InvalidOperationException("unreadable script: " + path);
                        using var sandbox = new ScriptSandbox(pkg.PackageId, js, pkg.Context, CoreServices.Instance, compileOnly: true);
                        sandbox.OnCompileChart(emitter, instances);
                        if (sandbox.IsFaulted) package?.Reject();
                    }
                    package?.Commit();
                }
                catch (Exception e) { FaultGuardedModule.Report(pkg.PackageId, "CompileChart", e); }
            }
        }

        internal static void RebuildForLevel(LevelData level)
        {
            if (ADOBase.isLevelEditor) { Shutdown(); return; }
            StartPlayback(level);
        }

        internal void Rebuild(LevelData level) => RebuildForLevel(level);
        internal static void RebuildFromEditor()
        {
            var editor = ADOBase.editor;
            if (editor != null && !editor.inStrictlyEditingMode) StartPlayback(editor.levelData);
        }

        // Escape enters this method before TogglePause and before the editor resumes previews.
        // gameworld alone also changes during FreeRoam and cannot signal the end of a session.
        [HarmonyPatch(typeof(scnEditor), nameof(scnEditor.SwitchToEditMode))]
        private static class ExitPlayModePatch
        {
            private static void Prefix(scnEditor __instance)
            {
                if (_active != null && __instance == ADOBase.editor) NotifyRewind(0, false);
            }
        }

        private static void StartPlayback(LevelData level)
        {
            if (level == null || ChartPackages.Exporting || !ChartPackages.IsCurrent(level)) return;
            Shutdown();
            HostRuntimeGateway.Current?.PreviewSuspendScripts();
            // A synchronous close or refresh callback can already have started a newer playback.
            if (!Prepare(level) || _active != null) return;
            var all = Enabled(level);
            if (all.Count == 0) return;
            var playback = _active = new Playback(all);
            int floor = ResolveStartFloor();
            foreach (var (pkg, rows) in Packages(all))
            {
                if (_active != playback) return;
                try
                {
                    if (pkg.NativeModule != null)
                    {
                        var runtime = Native(pkg, rows, false, floor, out string owner);
                        playback.Add(owner, runtime, rows);
                    }
                    var slices = ScriptSlices(pkg, rows).ToList();
                    if (slices.Count > 0 && ADOBase.isLevelEditor)
                        HostRuntimeGateway.Current?.PreviewSuspendScripts();
                    foreach (var (path, instances) in slices)
                    {
                        if (_active != playback) return;
                        string js = pkg.Context.Assets.ReadAllText(path);
                        if (js == null) throw new InvalidOperationException("unreadable script: " + path);
                        var sandbox = new ScriptSandbox(pkg.PackageId, js, pkg.Context, CoreServices.Instance);
                        if (sandbox.IsFaulted) sandbox.Dispose();
                        else playback.Add(sandbox.ScopeOwnerId, sandbox, instances);
                    }
                }
                catch (Exception e) { FaultGuardedModule.Report(pkg.PackageId, "StartPlayback", e); }
            }
            if (_active != playback) return;
            if (playback.Targets.Count > 0) Ensure();
            else _active = null;
        }

        private static int ResolveStartFloor()
        {
            var editor = ADOBase.editor;
            if (editor != null && editor.selectedFloors != null && editor.selectedFloors.Count > 0 && editor.selectedFloors[0] != null)
                return editor.selectedFloors[0].seqID;
            return ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
        }

        internal static void NotifyPauseChanged(bool paused)
        {
            var playback = _active;
            if (playback == null) return;
            foreach (var target in playback.Targets)
            {
                if (_active != playback) return;
                target.Runtime.OnPauseChanged(paused);
            }
        }

        internal static void NotifyRewind(int targetFloor, bool isRestart, RewindReason? reason = null)
        {
            var playback = _active;
            if (playback == null) return;
            var ctx = new RewindContext(Math.Max(0, targetFloor), isRestart, reason);
            if (playback.Rewinding)
            {
                if (ctx.Reason == RewindReason.ExitPlayMode) Shutdown();
                return;
            }
            playback.Rewinding = true;
            playback.Started = false;
            playback.Schedule.Cancel();
            try
            {
                foreach (var target in playback.Targets)
                {
                    if (_active != playback) return;
                    if (ctx.Reason != RewindReason.ExitPlayMode)
                    {
                        HostRuntimeGateway.Runtime.RewindOwner(target.Owner);
                    }
                    target.Runtime.OnRewind(ctx);
                }
            }
            finally
            {
                playback.Rewinding = false;
                if (ctx.Reason == RewindReason.ExitPlayMode && _active == playback) Shutdown();
            }
        }

        private static bool Playing() => HostRuntimeGateway.Runtime.IsGameplayActive() &&
            (ADOBase.editor == null || HostRuntimeGateway.Runtime.EditorIsPlayMode(ADOBase.editor));

        private void Update()
        {
            var playback = _active;
            if (_instance != this || playback == null || !Playing()) return;
            var frame = BuildFrameContext();
            if (!playback.Started)
            {
                if (frame.IsPaused) return;
                playback.Started = true;
                playback.Schedule.Reset(CoreServices.Instance.Game.Chart);
                foreach (var target in playback.Targets)
                {
                    target.Runtime.OnSessionStart(target.Instances);
                    if (_active != playback || !playback.Started) return;
                }
            }
            playback.Schedule.Dispatch(frame);
            if (_active != playback || !playback.Started) return;
            HostRuntimeGateway.Runtime.EnsureCameraPassRunners();
            foreach (var target in playback.Targets)
            {
                target.Runtime.OnFrameUpdate(frame);
                if (_active != playback || !playback.Started) return;
            }
            HostRuntimeGateway.Runtime.SyncActiveFrame();
        }

        private void LateUpdate()
        {
            var playback = _active;
            if (_instance != this || playback == null || !playback.Started || !Playing()) return;
            var frame = BuildFrameContext();
            foreach (var target in playback.Targets)
            {
                target.Runtime.OnLateUpdate(frame);
                if (_active != playback || !playback.Started) return;
            }
        }

        private static FrameContext BuildFrameContext()
        {
            var clock = CoreServices.Instance.Game.Clock;
            int floor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
            return new FrameContext(clock.VisualSongPositionSeconds, clock.DspTime, clock.Beat,
                Time.deltaTime, Time.unscaledDeltaTime, floor, clock.CurrentBpm, clock.EffectivePitch, clock.IsPaused);
        }
    }
}
