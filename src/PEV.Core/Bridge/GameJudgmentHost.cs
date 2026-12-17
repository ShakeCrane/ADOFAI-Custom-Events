using System;
using System.Collections.Generic;
using HarmonyLib;
using PEV.Contracts.Game;
using PEV.Core;

namespace PEV.Bridge
{
    /// <summary>
    /// Surface 5 & 7: Priority-ordered pre/post judgment interceptor and real timing margin recorder.
    /// Hooks scrMisc.GetHitMarginInSec / GetHitMarginInDeg so custom gameplay events can read exact
    /// hit timing offsets and optionally override the resulting HitMargin cleanly.
    /// </summary>
    internal sealed class GameJudgmentHost : IJudgmentInterceptor
    {
        internal static readonly GameJudgmentHost Instance = new GameJudgmentHost();

        private sealed class Registration : IDisposable
        {
            internal string OwnerId;
            internal int Priority;
            internal long Seq;
            internal Action<JudgmentRequest> Handler;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Handlers.Remove(this);
            }
        }

        private static readonly List<Registration> Handlers = new List<Registration>();
        private static long _nextSeq;

        /// <summary>Most recent timing margin in seconds observed during judgment evaluation.</summary>
        internal static double LastObservedMarginSeconds { get; private set; }

        public IDisposable Register(string ownerId, Action<JudgmentRequest> handler, int priority = 0)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var reg = new Registration
            {
                OwnerId = ownerId ?? "",
                Priority = priority,
                Seq = ++_nextSeq,
                Handler = handler
            };
            Handlers.Add(reg);
            Handlers.Sort((a, b) =>
            {
                int c = a.Priority.CompareTo(b.Priority);
                return c != 0 ? c : a.Seq.CompareTo(b.Seq);
            });
            return reg;
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            Handlers.RemoveAll(h => string.Equals(h.OwnerId, ownerId, StringComparison.Ordinal));
        }

        internal static void ClearAll()
        {
            Handlers.Clear();
            LastObservedMarginSeconds = 0.0;
        }

        private static void RunInterceptors(double timeDiffSeconds, float floorBpm, float conductorPitch, double marginScale, ref HitMargin result)
        {
            LastObservedMarginSeconds = double.IsNaN(timeDiffSeconds) || double.IsInfinity(timeDiffSeconds) ? 0.0 : timeDiffSeconds;
            if (Handlers.Count == 0) return;

            int floor = ADOBase.controller != null ? ADOBase.controller.currentSeqID : 0;
            var req = new JudgmentRequest(floor, LastObservedMarginSeconds, floorBpm, conductorPitch, marginScale, result.ToString());
            var snapshot = Handlers.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                var h = snapshot[i];
                if (h.Disposed) continue;
                try { h.Handler(req); }
                catch (Exception e)
                {
                    Plugin.Log($"[{h.OwnerId}] judgment interceptor faulted; removing: {e.Message}");
                    h.Dispose();
                }
            }

            if (!string.IsNullOrEmpty(req.OverrideMargin) &&
                Enum.TryParse(req.OverrideMargin, ignoreCase: true, out HitMargin parsed))
            {
                result = parsed;
            }
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInSec))]
        private static class MarginSecInterceptorPatch
        {
            private static void Postfix(double timeDiff, float floorBpm, float conductorPitch, double marginScale, ref HitMargin __result) =>
                RunInterceptors(timeDiff, floorBpm, conductorPitch, marginScale, ref __result);
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInDeg))]
        private static class MarginDegInterceptorPatch
        {
            private static void Postfix(float hitAngle, float refAngle, bool clockwise, float floorBpm, float conductorPitch, double marginScale, ref HitMargin __result)
            {
                double diffDeg = clockwise ? (refAngle - hitAngle) : (hitAngle - refAngle);
                double secPerBeat = floorBpm > 1e-3f ? (60.0 / (floorBpm * Math.Max(0.01f, conductorPitch))) : 0.5;
                double approxSec = (diffDeg / 180.0) * secPerBeat;
                RunInterceptors(approxSec, floorBpm, conductorPitch, marginScale, ref __result);
            }
        }
    }
}
