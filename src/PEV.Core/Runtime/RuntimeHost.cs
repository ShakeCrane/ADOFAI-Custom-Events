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
    /// Surface 4: Deterministic dual-tier gameplay timeline driver.
    /// Drives both native IPevEventModule runtimes and ScriptSandbox runtimes uniformly across
    /// Compile -> SessionStart -> FloorTrigger -> FrameUpdate -> LateUpdate -> Pause -> Rewind -> Dispose.
    /// </summary>
    internal sealed class RuntimeHost : MonoBehaviour
    {
        private sealed class ActivePackageRuntime : IDisposable
        {
            internal string PackageId;
            internal IEventRuntime Runtime;
            internal List<IParamSnapshot> Instances;
            internal List<(int Floor, double TriggerTime, IParamSnapshot Snapshot, bool Fired)> ActionQueue;

            public void Dispose()
            {
                try { Runtime?.Dispose(); }
                catch (Exception e) { Plugin.Log($"[{PackageId}] runtime dispose error: {e.Message}"); }
                Runtime = null;
            }
        }

        private sealed class SessionInfo : IRuntimeSession
        {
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
            foreach (var rt in ActiveRuntimes) rt.Dispose();
            ActiveRuntimes.Clear();
            _sessionArmed = false;
            _wasPlaying = false;
            _lastFloor = -1;
            CameraArbitratorHost.ClearAll();
            AudioHostImpl.OnRewindAll();
            Bridge.GameControlArbitratorHost.ClearAll();
        }

        internal static void CompileChart(IChartCompiler compiler, LevelData level)
        {
            if (compiler == null || level == null) return;
            foreach (var pkg in ChartPackages.Active)
            {
                var instances = LevelStorage.CollectSnapshots(level, pkg.PackageId);
                if (instances.Count == 0) continue;

                if (pkg.NativeModule != null)
                {
                    using (var tempRt = pkg.NativeModule.CreateRuntime(new SessionInfo
                    {
                        IsEditorPlaytest = ADOBase.isLevelEditor,
                        StartFloor = 0,
                        PackageInstances = instances
                    }))
                    {
                        tempRt?.OnCompileChart(compiler, instances);
                    }
                }
                else if (pkg.Primary.Tier == RuntimeTier.Script)
                {
                    string js = pkg.Context.Assets.ReadAllText(pkg.Primary.ScriptEntry);
                    if (!string.IsNullOrEmpty(js))
                    {
                        using (var sb = new ScriptSandbox(pkg.PackageId, js, pkg.Context, CoreServices.Instance))
                            sb.OnCompileChart(compiler, instances);
                    }
                }
            }
        }

        internal void Rebuild(LevelData level)
        {
            Shutdown();
            if (level == null || ChartPackages.Active.Count == 0) return;

            int startFloor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
            bool isEditor = ADOBase.isLevelEditor;

            foreach (var pkg in ChartPackages.Active)
            {
                var instances = LevelStorage.CollectSnapshots(level, pkg.PackageId);
                IEventRuntime runtime = null;

                if (pkg.NativeModule != null)
                {
                    runtime = pkg.NativeModule.CreateRuntime(new SessionInfo
                    {
                        IsEditorPlaytest = isEditor,
                        StartFloor = startFloor,
                        PackageInstances = instances
                    });
                }
                else if (pkg.Primary.Tier == RuntimeTier.Script)
                {
                    string js = pkg.Context.Assets.ReadAllText(pkg.Primary.ScriptEntry);
                    if (!string.IsNullOrEmpty(js))
                        runtime = new ScriptSandbox(pkg.PackageId, js, pkg.Context, CoreServices.Instance);
                }

                if (runtime == null) continue;
                var entry = new ActivePackageRuntime
                {
                    PackageId = pkg.PackageId,
                    Runtime = runtime,
                    Instances = instances,
                    ActionQueue = BuildActionQueue(instances)
                };
                ActiveRuntimes.Add(entry);
            }

            _sessionArmed = ActiveRuntimes.Count > 0;
            _wasPlaying = false;
            _lastFloor = -1;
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

        internal static void NotifyRewind(int targetFloor, bool isRestart)
        {
            CameraArbitratorHost.ClearAll();
            Bridge.GameControlArbitratorHost.ClearAll();
            var ctx = new RewindContext(targetFloor, isRestart);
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
            bool playing = ctrl != null && ctrl.gameworld && (editor == null || !editor.inStrictlyEditingMode);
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

            _lastFloor = frame.CurrentFloor;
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
            int curFloor = frame.CurrentFloor;
            double songPos = frame.SongPositionSeconds;

            for (int i = 0; i < ActiveRuntimes.Count; i++)
            {
                var rt = ActiveRuntimes[i];
                for (int j = 0; j < rt.ActionQueue.Count; j++)
                {
                    var item = rt.ActionQueue[j];
                    if (item.Fired || !item.Snapshot.Enabled) continue;
                    bool floorReached = curFloor >= item.Floor;
                    bool timeReached = item.TriggerTime > 0 && songPos >= item.TriggerTime;
                    if (!floorReached && !timeReached) continue;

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

        private static List<(int Floor, double TriggerTime, IParamSnapshot Snapshot, bool Fired)> BuildActionQueue(List<IParamSnapshot> instances)
        {
            var q = new List<(int, double, IParamSnapshot, bool)>();
            if (instances == null) return q;
            foreach (var inst in instances)
            {
                if (inst.Kind != EventKind.Action || !inst.Floor.HasValue) continue;
                q.Add((inst.Floor.Value, 0.0, inst, false));
            }
            q.Sort((a, b) => a.Item1.CompareTo(b.Item1));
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
