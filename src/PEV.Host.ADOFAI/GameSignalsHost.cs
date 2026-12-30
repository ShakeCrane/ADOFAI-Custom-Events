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
        private static int _attempt;

        private struct HitObservation
        {
            internal scrPlayer Player;
            internal int Attempt, StartFloor;
            internal double Seconds;
            internal HitMargin? Grade;
        }

        [ThreadStatic] private static HitObservation _hit;

        internal static int? RecordTiming(double seconds)
        {
            if (ReferenceEquals(_hit.Player, null)) return null;
            _hit.Seconds = seconds;
            return _hit.StartFloor;
        }

        internal static int CurrentCombo => _combo;
        internal static int MaxCombo => _maxCombo;
        internal static int ActiveSubscriptionCount => Subscriptions.Count;

        public IDisposable Subscribe(GameSignalKind kind, Action<GameSignal> handler) => Subscribe(null, kind, handler);
        public IDisposable SubscribeAll(Action<GameSignal> handler) => SubscribeAll(null, handler);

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
            foreach (var s in Subscriptions) s.Disposed = true;
            Subscriptions.Clear();
            ResetAttempt();
        }

        private static void ResetAttempt()
        {
            _attempt++;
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
                    pos = conductor.songposition_minusi;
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
                catch (Exception e) { Plugin.Log($"signal handler ({kind}) faulted: {e.GetType().Name}"); }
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
            private static void Prefix(scrPlayer __instance, out HitObservation __state)
            {
                __state = _hit;
                _hit = new HitObservation { Player = __instance, StartFloor = CurrentFloor(__instance), Attempt = _attempt };
            }

            private static void Postfix(scrPlayer __instance, bool __result, bool __runOriginal)
            {
                var hit = _hit;
                if (!__runOriginal || hit.Attempt != _attempt || !ReferenceEquals(hit.Player, __instance)) return;
                int floor = CurrentFloor(__instance);
                SettleHit(hit.Grade, __result, __instance.alive, hit.StartFloor, floor, hit.Seconds);
            }

            private static void Finalizer(HitObservation __state) => _hit = __state;
        }

        // Hit returns whether the chosen planet changed. Only the tracker knows the
        // recorded grade. A NoFail advance is a Miss and TileEnter, never also Hit.
        internal static void SettleHit(HitMargin? grade, bool advanced, bool alive, int from, int to, double seconds)
        {
            int attempt = _attempt;
            if (grade.HasValue && HitMarginHelper.IsPlayerHitMargin(grade.Value))
            {
                if (advanced && alive && HitMarginHelper.IsCounted(grade.Value, GCS.hitMarginLimit))
                {
                    _maxCombo = Math.Max(_maxCombo, ++_combo);
                    Emit(GameSignalKind.Hit, to, "hit", seconds);
                }
                else
                {
                    _combo = 0;
                    Emit(GameSignalKind.Miss, from, grade.Value.ToString(), seconds);
                }
            }
            if (advanced && from != to && _attempt == attempt) Emit(GameSignalKind.TileEnter, to);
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
            private static void Postfix()
            {
                ResetAttempt();
                // Start_Rewind(-1) preserves GCS.checkpointNum, not the death tile.
                // Read the host's final target after its midspin correction, too.
                int resolvedFloor = Math.Max(0, GCS.checkpointNum);
                var reason = resolvedFloor > 0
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
            private static void Postfix(scrMarginTracker __instance, HitMargin hit)
            {
                var player = _hit.Player;
                if (!ReferenceEquals(player, null) && ReferenceEquals(__instance, player.marginTracker))
                {
                    _hit.Grade = hit;
                    return;
                }
                // Standalone host hazards also record failures, outside scrPlayer.Hit.
                if (HitMarginHelper.IsFail(hit))
                {
                    _combo = 0;
                    Emit(GameSignalKind.Miss, ADOBase.controller?.currentSeqID ?? 0, hit.ToString());
                }
            }
        }

        // HitAutoFloors is the host's *manual* key sampler. It enqueues one time per
        // accepted Down. NoFail, midspin and hold helpers call Hit directly instead.
        [HarmonyPatch(typeof(scrPlayer), "HitAutoFloors")]
        private static class KeyDownPatch
        {
            private static void Prefix(scrPlayer __instance, out int __state) =>
                __state = Subscriptions.Count == 0 ? -1 : __instance.keyTimes?.Count ?? 0;

            private static void Postfix(scrPlayer __instance, int __state)
            {
                if (__state < 0 || Subscriptions.Count == 0) return;
                int count = (__instance.keyTimes?.Count ?? 0) - __state;
                int attempt = _attempt;
                for (int i = 0; i < count && attempt == _attempt; i++)
                    Emit(GameSignalKind.KeyPress, CurrentFloor(__instance), nameof(InputEventState.Down));
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.HitInputEvent))]
        private static class KeyUpPatch
        {
            private static void Postfix(scrPlayer __instance, bool isAuto, InputEventState state, bool __runOriginal)
            {
                if (__runOriginal && !isAuto && state == InputEventState.Up && Subscriptions.Count != 0)
                    Emit(GameSignalKind.KeyPress, CurrentFloor(__instance), nameof(InputEventState.Up));
            }
        }
    }
}
