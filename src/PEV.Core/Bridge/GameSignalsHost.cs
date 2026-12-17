using System;
using System.Collections.Generic;
using HarmonyLib;
using PEV.Contracts.Game;
using PEV.Core;
using PEV.Output;
using PEV.Runtime;

namespace PEV.Bridge
{
    /// <summary>Surface 5: Live ADOFAI gameplay signal dispatcher.</summary>
    internal sealed class GameSignalsHost : IGameSignals
    {
        internal static readonly GameSignalsHost Instance = new GameSignalsHost();

        private sealed class Subscription : IDisposable
        {
            internal string OwnerId;
            internal GameSignalKind? Kind;
            internal Action<GameSignal> Handler;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Subscriptions.Remove(this);
            }
        }

        private static readonly List<Subscription> Subscriptions = new List<Subscription>();
        private static int _combo;
        private static int _maxCombo;
        private static bool _clearEmitted;

        internal static int CurrentCombo => _combo;
        internal static int MaxCombo => _maxCombo;
        internal static int ActiveSubscriptionCount => Subscriptions.Count;

        public IDisposable Subscribe(string ownerId, GameSignalKind kind, Action<GameSignal> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var sub = new Subscription { OwnerId = ownerId ?? "", Kind = kind, Handler = handler };
            Subscriptions.Add(sub);
            return sub;
        }

        public IDisposable SubscribeAll(string ownerId, Action<GameSignal> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var sub = new Subscription { OwnerId = ownerId ?? "", Kind = null, Handler = handler };
            Subscriptions.Add(sub);
            return sub;
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            for (int i = Subscriptions.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Subscriptions[i].OwnerId, ownerId, StringComparison.Ordinal))
                {
                    Subscriptions[i].Disposed = true;
                    Subscriptions.RemoveAt(i);
                }
            }
        }

        internal static void ClearAll()
        {
            Subscriptions.Clear();
            _combo = 0;
            _maxCombo = 0;
            _clearEmitted = false;
        }

        private static void EmitClearOnce(int floor)
        {
            if (_clearEmitted) return;
            _clearEmitted = true;
            Emit(GameSignalKind.Clear, floor);
        }

        internal static void Emit(GameSignalKind kind, int floor, string detail = null, double margin = 0.0)
        {
            if (Subscriptions.Count == 0) return;
            double pos = 0.0;
            double beat = 0.0;
            try
            {
                var conductor = scrConductor.instance;
                if (!ReferenceEquals(conductor, null) && conductor != null)
                {
                    pos = conductor.songposition_minusv;
                    beat = conductor.beatNumber;
                }
            }
            catch { }
            if (double.IsNaN(pos) || double.IsInfinity(pos)) pos = 0.0;

            var signal = new GameSignal(kind, floor, pos, beat, detail, margin);
            var snapshot = Subscriptions.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                var sub = snapshot[i];
                if (sub.Disposed) continue;
                if (sub.Kind.HasValue && sub.Kind.Value != kind) continue;
                try { sub.Handler(signal); }
                catch (Exception e) { Plugin.Log($"signal handler ({kind}) faulted: {e.Message}"); }
            }
        }

        private static int CurrentFloor(scrPlayer player)
        {
            try { return player?.planetarySystem?.chosenPlanet?.currfloor?.seqID ?? 0; }
            catch { return 0; }
        }

        [HarmonyPatch(typeof(scrConductor), nameof(scrConductor.PropagateOnBeat))]
        private static class BeatPatch
        {
            private static void Postfix(scrConductor __instance)
            {
                int floor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
                Emit(GameSignalKind.Beat, floor, __instance.beatNumber.ToString());
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.Hit))]
        private static class HitPatch
        {
            private static void Prefix(scrPlayer __instance, out int __state) => __state = CurrentFloor(__instance);
            private static void Postfix(scrPlayer __instance, bool __result, int __state)
            {
                if (!__result) return;
                int floor = CurrentFloor(__instance);
                Emit(GameSignalKind.Hit, floor, "hit", GameJudgmentHost.LastObservedMarginSeconds);
                if (floor != __state) Emit(GameSignalKind.TileEnter, floor);
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.TogglePauseGame))]
        private static class PausePatch
        {
            private static void Prefix(scrController __instance, out bool __state) => __state = __instance.paused;
            private static void Postfix(scrController __instance, bool __state)
            {
                if (__instance.paused == __state) return;
                if (__instance.paused) AudioHostImpl.OnPauseAll();
                else AudioHostImpl.OnResumeAll();
                RuntimeHost.NotifyPauseChanged(__instance.paused);
                Emit(__instance.paused ? GameSignalKind.Pause : GameSignalKind.Resume, __instance.currentSeqID);
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.Start_Rewind))]
        private static class RewindPatch
        {
            private static void Postfix(scrController __instance, int _currentSeqID)
            {
                _combo = 0;
                _maxCombo = 0;
                _clearEmitted = false;
                // Only classify as CheckpointRewind when an explicit positive checkpoint tile is targeted
                // (prevents full restart from death on floor N with _currentSeqID=-1 from being misclassified).
                int resolvedFloor = _currentSeqID >= 0 ? _currentSeqID : 0;
                var reason = _currentSeqID > 0
                    ? PEV.Contracts.Lifecycle.RewindReason.CheckpointRewind
                    : PEV.Contracts.Lifecycle.RewindReason.Restart;
                RuntimeHost.NotifyRewind(resolvedFloor, isRestart: true, reason: reason);
                Emit(GameSignalKind.Rewind, resolvedFloor);
            }
        }

        [HarmonyPatch(typeof(scrMistakesManager), nameof(scrMistakesManager.MarkCheckpoint))]
        private static class CheckpointPatch
        {
            private static void Postfix(int checkpointTileOffset)
            {
                int floor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : checkpointTileOffset;
                Emit(GameSignalKind.Checkpoint, floor, checkpointTileOffset.ToString());
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.Die))]
        private static class FailPatch
        {
            private static void Prefix(scrPlayer __instance, out bool __state) => __state = __instance.alive;
            private static void Postfix(scrPlayer __instance, bool __state)
            {
                if (__state && !__instance.alive)
                {
                    _combo = 0;
                    Emit(GameSignalKind.Fail, CurrentFloor(__instance));
                }
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.BeatLevel))]
        private static class ClearPatch
        {
            private static void Postfix(scrController __instance) =>
                EmitClearOnce(__instance != null ? __instance.currentSeqID : 0);
        }

        [HarmonyPatch(typeof(scrController), "Won_Enter")]
        private static class WonEnterClearPatch
        {
            private static void Postfix(scrController __instance) =>
                EmitClearOnce(__instance != null ? __instance.currentSeqID : 0);
        }

        [HarmonyPatch(typeof(scrMarginTracker), nameof(scrMarginTracker.AddHit))]
        private static class MarginPatch
        {
            private static void Postfix(HitMargin hit)
            {
                if (hit == HitMargin.FailMiss || hit == HitMargin.FailOverload || hit == HitMargin.TooEarly || hit == HitMargin.TooLate)
                {
                    _combo = 0;
                    int floor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
                    Emit(GameSignalKind.Miss, floor, hit.ToString(), GameJudgmentHost.LastObservedMarginSeconds);
                }
                else if (hit != HitMargin.Auto && hit != HitMargin.Multipress)
                {
                    _combo++;
                    if (_combo > _maxCombo) _maxCombo = _combo;
                }
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.HitInputEvent))]
        private static class KeyPressPatch
        {
            private static void Postfix(scrPlayer __instance, bool isAuto, InputEventState state)
            {
                if (isAuto || GameControlArbitratorHost.IsInputLocked()) return;
                Emit(GameSignalKind.KeyPress, CurrentFloor(__instance), state.ToString());
            }
        }
    }
}
