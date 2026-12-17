using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Model;
using PEV.Output;
using PEV.Storage;
using UnityEngine;

namespace PEV.Runtime
{
    /// <summary>
    /// Surface 4: Unified lifecycle host driving both Native (IEventRuntime) and Light Tier (ScriptSandbox)
    /// packages across CompileChart, SessionStart, deterministic stable-ordered Trigger, FrameUpdate,
    /// LateUpdate, Pause, and Rewind. Never instantiates idle packages with zero instances on the chart.
    /// </summary>
    internal sealed class RuntimeHost : MonoBehaviour
    {
        private sealed class ActivePackageRuntime
        {
            internal string PackageId;
            internal IEventRuntime Runtime;
            internal List<IParamSnapshot> Instances;
            internal List<(int Floor, double TriggerTime, IParamSnapshot Snapshot, bool Fired)> ActionQueue;
        }

        private sealed class SessionInfo : IRuntimeSession
        {
            public string ResourceOwnerId { get; set; }
            public bool IsCompileOnly { get; set; }
            public bool IsEditorPlaytest { get; set; }
            public int StartFloor { get; set; }
            public IReadOnlyList<IParamSnapshot> PackageInstances { get; set; }
        }

        private static RuntimeHost _instance;
        private static readonly List<ActivePackageRuntime> ActiveRuntimes = new List<ActivePackageRuntime>();
        private static bool _sessionArmed;
        private static bool _wasPlaying;
        private static int _lastFloor = -1;

        internal static RuntimeHost Ensure()
        {
            if (_instance != null) return _instance;
            var go = new GameObject("PEV.RuntimeHost");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<RuntimeHost>();
            return _instance;
        }

        internal static void Shutdown()
        {
            for (int i = 0; i < ActiveRuntimes.Count; i++)
            {
                try { ActiveRuntimes[i].Runtime?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{ActiveRuntimes[i].PackageId}] runtime dispose failed: {e.Message}"); }
            }
            ActiveRuntimes.Clear();
            _sessionArmed = false;
            _wasPlaying = false;
            _lastFloor = -1;
            CameraArbitratorHost.ClearAll();
            Bridge.GameControlArbitratorHost.ClearAll();
        }

        internal static void CompileChart(IChartCompiler compiler, LevelData level)
        {
            if (compiler == null || level == null) return;
            foreach (var pkg in ChartPackages.Active)
            {
                // Compile only enabled instances, and skip idle packages with zero instances.
                var instances = LevelStorage.CollectSnapshots(level, pkg.PackageId)
                    .Where(s => s.Enabled)
                    .ToList();
                if (instances.Count == 0) continue;

                if (pkg.NativeModule != null)
                {
                    string compileOwner = FaultGuardedModule.NextScopedOwner(pkg.PackageId, "compile");
                    using (var tempRt = pkg.NativeModule.CreateRuntime(new SessionInfo
                    {
                        ResourceOwnerId = compileOwner,
                        IsCompileOnly = true,
                        IsEditorPlaytest = ADOBase.isLevelEditor,
                        StartFloor = 0,
                        PackageInstances = instances
                    }))
                    {
                        tempRt?.OnCompileChart(compiler, instances);
                    }
                }

                if (pkg.Primary.Tier == RuntimeTier.Script || pkg.Primary.Tier == RuntimeTier.Hybrid)
                {
                    foreach (var group in GroupScriptSlices(pkg, instances))
                    {
                        if (group.Instances.Count == 0) continue;
                        string js = pkg.Context.Assets.ReadAllText(group.ScriptPath);
                        if (!string.IsNullOrEmpty(js))
                        {
                            var staging = compiler as Bridge.ChartCompilerHost;
                            int cp = staging?.BeginPackageTransaction() ?? 0;
                            using (var sb = new ScriptSandbox(group.OwnerId, js, pkg.Context, CoreServices.Instance))
                            {
                                sb.OnCompileChart(compiler, group.Instances);
                                if (sb.IsFaulted) staging?.RollbackPackageTransaction(cp);
                                else staging?.CommitPackageTransaction();
                            }
                        }
                    }
                }
            }
        }

        internal void Rebuild(LevelData level)
        {
            Shutdown();
            if (level == null || ChartPackages.Active.Count == 0) return;

            int startFloor = ResolveStartFloor();
            bool isEditor = ADOBase.isLevelEditor;

            foreach (var pkg in ChartPackages.Active)
            {
                var instances = LevelStorage.CollectSnapshots(level, pkg.PackageId);
                if (instances.Count == 0 || !instances.Any(i => i.Enabled)) continue;

                if (pkg.NativeModule != null)
                {
                    string rtOwner = FaultGuardedModule.NextScopedOwner(pkg.PackageId, "rt");
                    var nativeRt = pkg.NativeModule.CreateRuntime(new SessionInfo
                    {
                        ResourceOwnerId = rtOwner,
                        IsCompileOnly = false,
                        IsEditorPlaytest = isEditor,
                        StartFloor = startFloor,
                        PackageInstances = instances
                    });
                    if (nativeRt != null)
                    {
                        ActiveRuntimes.Add(new ActivePackageRuntime
                        {
                            PackageId = rtOwner,
                            Runtime = nativeRt,
                            Instances = instances,
                            ActionQueue = BuildActionQueue(instances)
                        });
                    }
                }

                if (pkg.Primary.Tier == RuntimeTier.Script || pkg.Primary.Tier == RuntimeTier.Hybrid)
                {
                    foreach (var group in GroupScriptSlices(pkg, instances))
                    {
                        if (group.Instances.Count == 0) continue;
                        string js = pkg.Context.Assets.ReadAllText(group.ScriptPath);
                        if (string.IsNullOrEmpty(js)) continue;
                        var sb = new ScriptSandbox(group.OwnerId, js, pkg.Context, CoreServices.Instance);
                        ActiveRuntimes.Add(new ActivePackageRuntime
                        {
                            PackageId = group.OwnerId,
                            Runtime = sb,
                            Instances = group.Instances,
                            ActionQueue = BuildActionQueue(group.Instances)
                        });
                    }
                }
            }

            _sessionArmed = ActiveRuntimes.Count > 0;
            _wasPlaying = false;
            _lastFloor = -1;
        }

        private static int ResolveStartFloor()
        {
            var editor = ADOBase.editor;
            if (editor != null && editor.selectedFloors != null && editor.selectedFloors.Count > 0 && editor.selectedFloors[0] != null)
                return editor.selectedFloors[0].seqID;
            return ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
        }

        private static List<(string OwnerId, string ScriptPath, List<IParamSnapshot> Instances)> GroupScriptSlices(
            ChartPackages.LoadedPackage pkg, List<IParamSnapshot> allInstances)
        {
            var byScript = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var ev in pkg.Events)
            {
                if (string.IsNullOrWhiteSpace(ev.ScriptEntry)) continue;
                if (!byScript.TryGetValue(ev.ScriptEntry, out var ids))
                    byScript[ev.ScriptEntry] = ids = new HashSet<string>(StringComparer.Ordinal);
                ids.Add(ev.Id);
            }

            var slices = new List<(string, string, List<IParamSnapshot>)>(byScript.Count);
            bool multi = byScript.Count > 1 || pkg.Primary.Tier == RuntimeTier.Hybrid;
            foreach (var kv in byScript)
            {
                var matched = byScript.Count == 1
                    ? allInstances
                    : allInstances.Where(i => kv.Value.Contains(i.EventId)).ToList();
                string ownerId = multi ? $"{pkg.PackageId}#{kv.Key}" : pkg.PackageId;
                slices.Add((ownerId, kv.Key, matched));
            }
            return slices;
        }

        internal static void RebuildFromEditor()
        {
            var level = ADOBase.editor?.levelData;
            if (level == null) return;
            Ensure().Rebuild(level);
        }

        internal static void NotifyPauseChanged(bool paused)
        {
            for (int i = 0; i < ActiveRuntimes.Count; i++)
                ActiveRuntimes[i].Runtime.OnPauseChanged(paused);
        }

        internal static void NotifyRewind(int targetFloor, bool isRestart, RewindReason? reason = null)
        {
            AudioHostImpl.OnRewindAll();
            CameraArbitratorHost.ClearAll();
            Bridge.GameControlArbitratorHost.ClearAll();
            var ctx = new RewindContext(Math.Max(0, targetFloor), isRestart, reason);
            for (int i = 0; i < ActiveRuntimes.Count; i++)
            {
                var rt = ActiveRuntimes[i];
                for (int j = 0; j < rt.ActionQueue.Count; j++)
                {
                    var item = rt.ActionQueue[j];
                    rt.ActionQueue[j] = (item.Floor, item.TriggerTime, item.Snapshot, false);
                }
                rt.Runtime.OnRewind(ctx);
            }
            _wasPlaying = false;
            _lastFloor = -1;
        }

        private void Update()
        {
            if (!_sessionArmed || ActiveRuntimes.Count == 0) return;

            var ctrl = ADOBase.controller;
            var editor = ADOBase.editor;
            bool playing = ctrl != null && ctrl.gameworld && (editor == null || Editor.EditorHostImpl.IsEditorPlayMode(editor));
            if (!playing)
            {
                if (_wasPlaying) NotifyRewind(0, isRestart: false);
                return;
            }

            if (!_wasPlaying)
            {
                _wasPlaying = true;
                RebuildActionTimes();
                for (int i = 0; i < ActiveRuntimes.Count; i++)
                    ActiveRuntimes[i].Runtime.OnSessionStart(ActiveRuntimes[i].Instances);
            }

            var frame = BuildFrameContext();
            DispatchTriggers(frame);
            CameraPassHost.EnsureRunners();

            for (int i = 0; i < ActiveRuntimes.Count; i++)
                ActiveRuntimes[i].Runtime.OnFrameUpdate(frame);

            Bridge.GameControlArbitratorHost.SyncActiveFrame();
            if (!frame.IsPaused) _lastFloor = frame.CurrentFloor;
        }

        private void LateUpdate()
        {
            if (!_wasPlaying || ActiveRuntimes.Count == 0) return;
            var frame = BuildFrameContext();
            for (int i = 0; i < ActiveRuntimes.Count; i++)
                ActiveRuntimes[i].Runtime.OnLateUpdate(frame);
        }

        private static void DispatchTriggers(FrameContext frame)
        {
            // Never dispatch gameplay triggers while paused!
            if (frame.IsPaused) return;

            int curFloor = frame.CurrentFloor;
            double songPos = frame.SongPositionSeconds;

            for (int i = 0; i < ActiveRuntimes.Count; i++)
            {
                var rt = ActiveRuntimes[i];
                for (int j = 0; j < rt.ActionQueue.Count; j++)
                {
                    var item = rt.ActionQueue[j];
                    if (item.Fired || !item.Snapshot.Enabled) continue;

                    // Support negative angleOffset firing ahead of the floor by allowing songPos >= TriggerTime
                    // when TriggerTime precedes floor entry; otherwise require both curFloor >= Floor and songPos >= TriggerTime.
                    double angleOffset = item.Snapshot.GetDouble("angleOffset", 0.0);
                    bool ready;
                    if (item.TriggerTime > 0.0)
                    {
                        ready = angleOffset < -1e-6
                            ? (songPos >= item.TriggerTime)
                            : (curFloor >= item.Floor && songPos >= item.TriggerTime);
                    }
                    else
                    {
                        ready = curFloor >= item.Floor;
                    }
                    if (!ready) continue;

                    rt.ActionQueue[j] = (item.Floor, item.TriggerTime, item.Snapshot, true);
                    var tCtx = new TriggerContext(
                        item.Floor,
                        songPos,
                        item.TriggerTime,
                        frame.Beat,
                        frame.EffectiveBpm,
                        frame.EffectivePitch,
                        isStartReplay: _lastFloor < 0 && item.Floor < curFloor);
                    rt.Runtime.OnTrigger(item.Snapshot, tCtx);
                }
            }
        }

        /// <summary>Builds a deterministically stable-sorted action queue preserving exact author order within each floor.</summary>
        private static List<(int Floor, double TriggerTime, IParamSnapshot Snapshot, bool Fired)> BuildActionQueue(List<IParamSnapshot> instances)
        {
            var indexed = new List<(int Floor, int Order, IParamSnapshot Snapshot)>();
            if (instances != null)
            {
                for (int i = 0; i < instances.Count; i++)
                {
                    var inst = instances[i];
                    if (inst == null || inst.Kind != EventKind.Action || !inst.Floor.HasValue) continue;
                    indexed.Add((inst.Floor.Value, i, inst));
                }
            }
            indexed.Sort((a, b) =>
            {
                int c = a.Floor.CompareTo(b.Floor);
                return c != 0 ? c : a.Order.CompareTo(b.Order);
            });

            var q = new List<(int, double, IParamSnapshot, bool)>(indexed.Count);
            for (int i = 0; i < indexed.Count; i++)
                q.Add((indexed[i].Floor, 0.0, indexed[i].Snapshot, false));
            return q;
        }

        private static void RebuildActionTimes()
        {
            var chart = CoreServices.Instance.Game.Chart;
            for (int i = 0; i < ActiveRuntimes.Count; i++)
            {
                var q = ActiveRuntimes[i].ActionQueue;
                for (int j = 0; j < q.Count; j++)
                {
                    var item = q[j];
                    double t = chart.FloorToSeconds(item.Floor);
                    double angleOffset = item.Snapshot.GetDouble("angleOffset", 0.0);
                    if (Math.Abs(angleOffset) > 1e-6)
                        t += chart.BeatsToSeconds(angleOffset / 180.0, item.Floor);
                    q[j] = (item.Floor, t, item.Snapshot, false);
                }
            }
        }

        private static FrameContext BuildFrameContext()
        {
            var clock = CoreServices.Instance.Game.Clock;
            int floor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
            return new FrameContext(
                clock.VisualSongPositionSeconds,
                clock.DspTime,
                clock.Beat,
                Time.deltaTime,
                Time.unscaledDeltaTime,
                floor,
                clock.CurrentBpm,
                clock.EffectivePitch,
                clock.IsPaused);
        }
    }
}
