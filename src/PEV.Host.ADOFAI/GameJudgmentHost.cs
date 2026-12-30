using System;
using System.Collections.Generic;
using HarmonyLib;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Game;
using PEV.Core;

namespace PEV.Bridge
{
    /// <summary>
    /// Surface 5 and 7: Priority-ordered pre/post judgment interceptor and real timing margin recorder.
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

        [ThreadStatic]
        private static Difficulty _difficulty;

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
            for (int i = Handlers.Count - 1; i >= 0; --i)
                if (string.Equals(Handlers[i].OwnerId, ownerId, StringComparison.Ordinal)) Handlers[i].Dispose();
        }

        internal static void ClearAll()
        {
            foreach (var h in Handlers) h.Disposed = true;
            Handlers.Clear();
        }

        private static JudgmentRequest RunInterceptors(
            double timeDiffSeconds,
            float floorBpm,
            float conductorPitch,
            double marginScale,
            bool isAngleApprox,
            ref HitMargin result)
        {
            double seconds = double.IsNaN(timeDiffSeconds) || double.IsInfinity(timeDiffSeconds) ? 0.0 : timeDiffSeconds;
            var hitFloor = GameSignalsHost.RecordTiming(seconds);
            if (Handlers.Count == 0) return null;

            int floor = hitFloor ?? 0;
            try
            {
                if (!hitFloor.HasValue && !ReferenceEquals(ADOBase.controller, null) && ADOBase.controller != null)
                    floor = ADOBase.controller.currentSeqID;
            }
            catch { }
            var req = new JudgmentRequest(floor, seconds, floorBpm, conductorPitch, marginScale, result.ToString(), isAngleApprox);
            var snapshot = Handlers.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                var h = snapshot[i];
                if (h.Disposed) continue;
                string prevOverride = req.OverrideMargin;
                double prevScale = req.MarginScale;
                try
                {
                    h.Handler(req);
                }
                catch (Exception e)
                {
                    // Faulted interceptor MUST NOT commit partial mutations (F13 / A8).
                    req.OverrideMargin = prevOverride;
                    req.MarginScale = prevScale;
                    h.Dispose();
                    Plugin.Log($"[{h.OwnerId}] judgment interceptor faulted; mutations rolled back and handler removed: {e.GetType().Name}");
                }
            }

            if (!string.IsNullOrEmpty(req.OverrideMargin) &&
                Enum.TryParse(req.OverrideMargin, ignoreCase: true, out HitMargin parsed) &&
                Enum.IsDefined(typeof(HitMargin), parsed))
            {
                result = parsed;
            }
            return req;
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

        // Capture outer arguments before either path increments depth. A scale
        // requested by an interceptor already includes the control multiplier.
        [HarmonyPatch]
        private static class JudgeScalePatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(scrMisc), nameof(scrMisc.GetHitMarginInSec));
                yield return AccessTools.Method(typeof(scrMisc), nameof(scrMisc.GetHitMarginInDeg));
            }

            [HarmonyPriority(Priority.First)]
            private static void Prefix(Difficulty difficulty, ref double marginScale)
            {
                if (_evalDepth != 0) return;
                _difficulty = difficulty;
                if (GameControlArbitratorHost.TryGetEffectiveDouble(ControlKeys.JudgeScale, out var scale))
                    marginScale *= scale;
            }
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInSec))]
        private static class MarginSecInterceptorPatch
        {
            private static void Prefix(out bool __state)
            {
                _evalDepth++;
                __state = true;
            }

            private static void Postfix(double timeDiff, float floorBpm, float conductorPitch, double marginScale, ref HitMargin __result, ref bool __state)
            {
                try
                {
                    if (_evalDepth == 1)
                    {
                        var req = RunInterceptors(timeDiff, floorBpm, conductorPitch, marginScale, isAngleApprox: false, ref __result);
                        // Honor MarginScale modification when no explicit OverrideMargin was supplied (F23).
                        if (req != null && string.IsNullOrEmpty(req.OverrideMargin) &&
                            !double.IsNaN(req.MarginScale) && !double.IsInfinity(req.MarginScale) &&
                            req.MarginScale > 0.0 && Math.Abs(req.MarginScale - marginScale) > 1e-9)
                        {
                            try { __result = scrMisc.GetHitMarginInSec(_difficulty, timeDiff, floorBpm, conductorPitch, req.MarginScale); }
                            catch { }
                        }
                    }
                }
                finally
                {
                    if (__state)
                    {
                        __state = false;
                        _evalDepth = Math.Max(0, _evalDepth - 1);
                    }
                }
            }

            private static void Finalizer(ref bool __state)
            {
                if (__state)
                {
                    __state = false;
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
                        // ADOFAI's GetHitMarginInDeg receives RADIANS despite its name (scrPlanet.SwitchChosen).
                        // Exact host sign & conversion: (hitAngle - refAngle) * (cw ? 1 : -1) * 60 / (PI * bpm * pitch).
                        double diffRad = (hitAngle - refAngle) * (clockwise ? 1.0 : -1.0);
                        double denom = Math.PI * Math.Max(1e-3, (double)floorBpm) * Math.Max(1e-3, (double)conductorPitch);
                        double approxSec = diffRad * 60.0 / denom;
                        var req = RunInterceptors(approxSec, floorBpm, conductorPitch, marginScale, isAngleApprox: true, ref __result);
                        if (req != null && string.IsNullOrEmpty(req.OverrideMargin) &&
                            !double.IsNaN(req.MarginScale) && !double.IsInfinity(req.MarginScale) &&
                            req.MarginScale > 0.0 && Math.Abs(req.MarginScale - marginScale) > 1e-9)
                        {
                            try { __result = scrMisc.GetHitMarginInDeg(_difficulty, hitAngle, refAngle, clockwise, floorBpm, conductorPitch, req.MarginScale); }
                            catch { }
                        }
                    }
                }
                finally
                {
                    _evalDepth = Math.Max(0, _evalDepth - 1);
                }
            }

            private static void Finalizer(Exception __exception)
            {
                if (__exception != null)
                    _evalDepth = Math.Max(0, _evalDepth - 1);
            }
        }
    }
}
