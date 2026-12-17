using System;
using System.Collections.Generic;
using HarmonyLib;
using PEV.Contracts.Game;
using PEV.Core;

namespace PEV.Bridge
{
    /// <summary>
    /// Surface 5 & 7: Priority-ordered pre/post judgment interceptor and real timing margin recorder.
    /// Uses a thread-local reentrancy guard so if ADOFAI's GetHitMarginInDeg calls GetHitMarginInSec
    /// internally (or vice-versa), interceptors execute strictly once per judgment.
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

        [ThreadStatic]
        private static int _evalDepth;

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

        private static void RunInterceptors(
            double timeDiffSeconds,
            float floorBpm,
            float conductorPitch,
            double marginScale,
            bool isAngleApprox,
            ref HitMargin result)
        {
            LastObservedMarginSeconds = double.IsNaN(timeDiffSeconds) || double.IsInfinity(timeDiffSeconds) ? 0.0 : timeDiffSeconds;
            if (Handlers.Count == 0) return;

            int floor = 0;
            try
            {
                if (!ReferenceEquals(ADOBase.controller, null) && ADOBase.controller != null)
                    floor = ADOBase.controller.currentSeqID;
            }
            catch { }
            var req = new JudgmentRequest(floor, LastObservedMarginSeconds, floorBpm, conductorPitch, marginScale, result.ToString(), isAngleApprox);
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

        internal static void EvaluateWithReentrancyGuard(
            double timeDiffSeconds,
            float floorBpm,
            float conductorPitch,
            double marginScale,
            bool isAngleApprox,
            ref HitMargin result)
        {
            _evalDepth++;
            try
            {
                if (_evalDepth == 1)
                    RunInterceptors(timeDiffSeconds, floorBpm, conductorPitch, marginScale, isAngleApprox, ref result);
            }
            finally
            {
                _evalDepth = Math.Max(0, _evalDepth - 1);
            }
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInSec))]
        private static class MarginSecInterceptorPatch
        {
            private static void Prefix() => _evalDepth++;
            private static void Postfix(double timeDiff, float floorBpm, float conductorPitch, double marginScale, ref HitMargin __result)
            {
                try
                {
                    if (_evalDepth == 1)
                        RunInterceptors(timeDiff, floorBpm, conductorPitch, marginScale, isAngleApprox: false, ref __result);
                }
                finally
                {
                    _evalDepth = Math.Max(0, _evalDepth - 1);
                }
            }
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInDeg))]
        private static class MarginDegInterceptorPatch
        {
            private static void Prefix() => _evalDepth++;
            private static void Postfix(float hitAngle, float refAngle, bool clockwise, float floorBpm, float conductorPitch, double marginScale, ref HitMargin __result)
            {
                try
                {
                    if (_evalDepth == 1)
                    {
                        double diffDeg = clockwise ? (refAngle - hitAngle) : (hitAngle - refAngle);
                        double secPerBeat = floorBpm > 1e-3f ? (60.0 / (floorBpm * Math.Max(0.01f, conductorPitch))) : 0.5;
                        double approxSec = (diffDeg / 180.0) * secPerBeat;
                        RunInterceptors(approxSec, floorBpm, conductorPitch, marginScale, isAngleApprox: true, ref __result);
                    }
                }
                finally
                {
                    _evalDepth = Math.Max(0, _evalDepth - 1);
                }
            }
        }
    }
}
