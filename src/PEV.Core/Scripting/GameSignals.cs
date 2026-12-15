using System;
using System.Collections.Generic;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace PEV.Scripting
{
    internal static class GameSignals
    {
        internal static readonly string[] Names =
            { "beat", "input", "hit", "floor", "pause", "resume", "restart", "checkpoint", "death", "complete", "score", "hud", "operation" };

        internal static readonly string[] Margins =
            { "XPerfect", "PerfectMinus", "PerfectPlus", "EarlyPerfect", "LatePerfect", "VeryEarly", "VeryLate",
              "TooEarly", "TooLate", "FailedFloor", "FailMiss", "FailOverload" };

        internal static bool TryMargin(string name, out HitMargin value)
        {
            value = default;
            return Array.IndexOf(Margins, name) >= 0 && Enum.TryParse(name, out value);
        }

        internal struct Signal
        {
            internal string Scope;
            internal string Payload;
            internal double Time;
        }

        private static readonly Queue<Signal> Queue = new Queue<Signal>();
        internal static void Clear() => Queue.Clear();
        internal static bool TryNext(out Signal signal)
        {
            signal = Queue.Count == 0 ? default : Queue.Dequeue();
            return signal.Payload != null;
        }

        internal static void Publish(string type, object data, string scope = null)
        {
            if (!RuntimeHost.GameApiActive || Queue.Count >= 4096) return;
            try
            {
                double time = SongTime();
                Queue.Enqueue(new Signal { Scope = scope, Time = time,
                    Payload = JsonBoundary.Serialize(new { type, time, data }) });
            }
            catch (Exception e) { PEV.Core.Plugin.Log("game event " + type + ": " + e.Message); }
        }

        internal static double SongTime()
        {
            var conductor = scrConductor.instance;
            double time = conductor != null ? conductor.songposition_minusi : 0;
            return double.IsNaN(time) || double.IsInfinity(time) ? 0 : time;
        }

        [HarmonyPatch(typeof(scrConductor), nameof(scrConductor.PropagateOnBeat))]
        private static class Beat
        {
            private static void Postfix(scrConductor __instance)
            {
                if (RuntimeHost.GameApiActive)
                    Publish("beat", new { beat = __instance.beatNumber, bar = __instance.barNumber });
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.HitInputEvent))]
        private static class Input
        {
            private static void Postfix(scrPlayer __instance, bool isAuto, InputEventState state, ref bool __result)
            {
                if (!RuntimeHost.GameApiActive) return;
                __result = RuntimeHost.FilterGameInput(__instance.playerID, state, isAuto, __result);
                Publish("input", new { player = __instance.playerID, state = state.ToString(), auto = isAuto, allowed = __result });
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.Hit))]
        private static class Hit
        {
            private static void Prefix(scrPlayer __instance, out int? __state)
            {
                __state = RuntimeHost.GameApiActive ? CurrentFloor(__instance) : null;
            }
            private static void Postfix(scrPlayer __instance, bool isAuto, bool __result, int? __state)
            {
                if (!RuntimeHost.GameApiActive) return;
                int? floor = CurrentFloor(__instance);
                var data = new { player = __instance.playerID, from = __state, floor, auto = isAuto, advanced = __result };
                Publish("hit", data);
                if (floor.HasValue && floor != __state) Publish("floor", data);
            }
        }

        private static int? CurrentFloor(scrPlayer player) =>
            player.planetarySystem?.chosenPlanet?.currfloor?.seqID;

        [HarmonyPatch(typeof(scrController), nameof(scrController.TogglePauseGame))]
        private static class Pause
        {
            private static void Prefix(scrController __instance, out bool __state) => __state = __instance.paused;
            private static void Postfix(scrController __instance, bool __state)
            {
                if (__instance.paused != __state) Publish(__instance.paused ? "pause" : "resume", new { __instance.paused });
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.Start_Rewind))]
        private static class Rewind
        {
            private static void Postfix(int _currentSeqID)
            {
                RuntimeHost.NotifyRewind();
                if (RuntimeHost.GameApiActive) Publish("restart", new { floor = _currentSeqID });
            }
        }

        [HarmonyPatch(typeof(scrMistakesManager), nameof(scrMistakesManager.MarkCheckpoint))]
        private static class Checkpoint
        {
            private static void Postfix(int checkpointTileOffset) => Publish("checkpoint", new { offset = checkpointTileOffset });
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.Die))]
        private static class Death
        {
            private static void Prefix(scrPlayer __instance, out bool __state) => __state = __instance.alive;
            private static void Postfix(scrPlayer __instance, bool __state, bool overload, bool multipress, bool hitbox)
            {
                if (__state && !__instance.alive && RuntimeHost.GameApiActive)
                    Publish("death", new { player = __instance.playerID, floor = CurrentFloor(__instance), overload, multipress, hitbox });
            }
        }

        [HarmonyPatch(typeof(scrController), nameof(scrController.BeatLevel))]
        private static class Complete
        {
            private static void Postfix(scrController __instance) => Publish("complete", new { floor = __instance.currentSeqID });
        }

        [HarmonyPatch(typeof(scrMarginTracker), nameof(scrMarginTracker.AddHit))]
        private static class Score
        {
            private static void Prefix(scrMarginTracker __instance, ref HitMargin hit)
            {
                if (!RuntimeHost.HasScoreHandlers) return;
                var trackers = scrMistakesManager.marginTrackers;
                if (trackers == null) return;
                int player = Array.IndexOf(trackers, __instance);
                if (player < 0) return;
                var native = hit;
                hit = RuntimeHost.FilterGameMargin(hit, true,
                    current => new { player, nativeMargin = native.ToString(), margin = current.ToString() });
            }

            private static void Postfix(scrMarginTracker __instance, HitMargin hit)
            {
                if (!RuntimeHost.GameApiActive) return;
                var trackers = scrMistakesManager.marginTrackers;
                if (trackers == null) return;
                int player = Array.IndexOf(trackers, __instance);
                if (player < 0) return;
                Publish("score", new { player, margin = hit.ToString() });
            }
        }

        [ThreadStatic] private static scrPlanet _judging;

#if PEV_DIAGNOSTICS
        internal static HitMargin ProbeNativeJudgment(scrPlanet planet)
        {
            var previous = _judging;
            try
            {
                _judging = planet;
                return scrMisc.GetHitMarginInSec(GCS.difficulty, 0, 120, 1, 1);
            }
            finally { _judging = previous; }
        }
#endif

        [HarmonyPatch(typeof(scrPlanet), nameof(scrPlanet.SwitchChosen))]
        private static class JudgeAttempt
        {
            private static void Prefix(scrPlanet __instance, out scrPlanet __state)
            {
                __state = _judging;
                _judging = RuntimeHost.HasJudgmentHandlers ? __instance : null;
            }

            private static Exception Finalizer(Exception __exception, scrPlanet __state)
            {
                _judging = __state;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInSec))]
        private static class JudgeTime
        {
            private static void Postfix(Difficulty difficulty, double timeDiff, float floorBpm,
                float conductorPitch, double marginScale, ref HitMargin __result) =>
                __result = Judge(__result, difficulty, timeDiff, null, floorBpm, conductorPitch, marginScale);
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInDeg))]
        private static class JudgeAngle
        {
            private static void Postfix(Difficulty difficulty, float hitAngle, float refAngle, bool clockwise,
                float floorBpm, float conductorPitch, double marginScale, ref HitMargin __result) =>
                __result = Judge(__result, difficulty, null,
                    Mathf.DeltaAngle(refAngle * Mathf.Rad2Deg, hitAngle * Mathf.Rad2Deg) * (clockwise ? 1 : -1),
                    floorBpm, conductorPitch, marginScale);
        }

        private static HitMargin Judge(HitMargin native, Difficulty difficulty, double? seconds, double? degrees,
            float bpm, float pitch, double scale)
        {
            var planet = _judging;
            if (planet == null || !RuntimeHost.HasJudgmentHandlers) return native;
            return RuntimeHost.FilterGameMargin(native, false, current => new
            {
                player = planet.player?.playerID, planet = planet.planetIndex,
                floor = planet.currfloor?.seqID, nextFloor = planet.currfloor?.nextfloor?.seqID,
                nativeMargin = native.ToString(), margin = current.ToString(),
                difficulty = difficulty.ToString(), errorSeconds = seconds, errorDegrees = degrees,
                bpm, pitch, marginScale = scale
            });
        }
    }
}
