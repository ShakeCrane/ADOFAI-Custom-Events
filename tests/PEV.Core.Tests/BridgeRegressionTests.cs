using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using PEV.Bridge;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Game;
using PEV.Contracts.Output;
using PEV.Output;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void RunBridgeRegressionTests()
        {
            Test("Bridge_Judgment_RealSecAndDegScaleOnce", BridgeNativeJudgment);
            Test("Bridge_Settlement_NoFailDeathAndSynthetic", BridgeSettlement);
            Test("Bridge_Lock_SampleNotSyntheticAdvance", BridgeInputLock);
            Test("Bridge_Camera_RevokeAndRegisterDuringPass", BridgePasses);
            Test("Bridge_Audio_RestoreLatestNativeGain", () =>
            {
                var volume = new AudioHostImpl.SongVolume();
                float current = volume.Apply(1f, .5f);
                Assert(current == .5f && volume.Apply(current, .5f) == .5f, "gain compounded");
                current = volume.Apply(.75f, 0);
                Assert(current == 0 && volume.Release(current) == .75f, "native fade lost under zero gain");
                volume.Apply(1f, .25f);
                Assert(volume.Release(.6f) == .6f, "overwrote native change on release");
            });
            Test("Bridge_Control_InvalidReplacementAndBounds", () =>
            {
                var controls = GameControlArbitratorHost.Instance;
                const string key = ControlKeys.InputLocked;
                controls.SetOverride("a", key, true);
                controls.SetOrReplaceOverride("b", key, "false", 1);
                Assert(controls.TryGetEffective(key, out var v) && v is false && !GameControlArbitratorHost.IsInputLocked(), "valid bool");
                controls.SetOrReplaceOverride("b", key, "?", 1);
                Assert(controls.TryGetEffective(key, out v) && v is true && GameControlArbitratorHost.IsInputLocked(), "fallback");
                controls.ClearOwner("a");
                Assert(!controls.TryGetEffective(key, out v) && v == null && !GameControlArbitratorHost.IsInputLocked(), "no valid value");
                controls.SetOverride("a", ControlKeys.JudgeScale, 500);
                controls.SetOverride("b", ControlKeys.JudgeScale, double.NaN, 10);
                Assert(controls.TryGetEffective(ControlKeys.JudgeScale, out v) && (double)v == 20, "bounded effective scale");
            });
        }

        private static void BridgePasses()
        {
            var calls = new List<string>();
            var host = CameraPassHost.Instance;
            void Draw()
            {
                foreach (var item in CameraPassHost.FramePasses(CameraTargetKind.Main)) item.Pass.Render(null, null, default);
            }
            host.RegisterPass(new CameraPassDescriptor("b", "last"), (s, d, c) => calls.Add("b"));
            host.RegisterPass(new CameraPassDescriptor("a", "first", stage: CameraPassStage.BeforePost), (s, d, c) =>
            {
                calls.Add("a");
                CameraPassHost.ClearOwner("b");
                CameraPassHost.ClearOwner("a");
                host.RegisterPass(new CameraPassDescriptor("c", "next"), (x, y, z) => calls.Add("c"));
            });
            Draw();
            Assert(calls.SequenceEqual(new[] { "a" }), "revoked or newly added callback ran in same image");
            Draw();
            Assert(calls.SequenceEqual(new[] { "a", "c" }) && CameraPassHost.ActivePassCount == 1, "next image registration");
        }

        private static void BridgeInputLock()
        {
            var player = (scrPlayer)FormatterServices.GetUninitializedObject(typeof(scrPlayer));
            bool Prefix(string type, params object[] args) => (bool)typeof(GameControlArbitratorHost)
                .GetNestedType(type, BindingFlags.NonPublic).GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);
            var sample = typeof(GameControlArbitratorHost).GetNestedType("InputSamplePatch", BindingFlags.NonPublic);
            var state = new object[] { player, null };
            var handle = GameControlArbitratorHost.Instance.SetOverride("a", ControlKeys.InputLocked, true);
            Assert(Prefix("InputLockPatch", player, true), "blocked menu input");
            sample.GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, state);
            try
            {
                handle.Dispose();
                Assert(!Prefix("InputLockPatch", player, true), "lock changed inside a sample");
                Assert(!Prefix("InputReleasePatch", player, false, InputEventState.Up, true), "manual Up escaped");
                Assert(Prefix("InputReleasePatch", player, true, InputEventState.Up, true), "auto Up blocked");
                Assert(Prefix("InputReleasePatch", player, false, InputEventState.Down, true), "NoFail or queued advance blocked");
            }
            finally { sample.GetMethod("Finalizer", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new[] { state[1] }); }
            Assert(Prefix("InputLockPatch", player, true), "leaked lock into next sample");
        }

        private static void BridgeSettlement()
        {
            var limit = GCS.hitMarginLimit;
            var signals = new List<GameSignal>();
            GameSignalsHost.Instance.SubscribeAll("probe", signals.Add);
            try
            {
                GCS.hitMarginLimit = HitMarginLimit.None;
                GameSignalsHost.SettleHit(HitMargin.XPerfect, true, true, 1, 2, -.02);
                GameSignalsHost.SettleHit(HitMargin.FailMiss, true, true, 2, 3, 0);
                Assert(signals.Select(s => s.Kind).SequenceEqual(new[] { GameSignalKind.Hit, GameSignalKind.TileEnter,
                    GameSignalKind.Miss, GameSignalKind.TileEnter }) && signals[0].MarginSeconds == -.02 &&
                    signals[2].Floor == 2 && signals[2].MarginSeconds == 0 && signals[3].Floor == 3, "NoFail duplicated a hit or carried timing");
                signals.Clear();
                GameSignalsHost.SettleHit(HitMargin.Auto, true, true, 3, 4, 0);
                GameSignalsHost.SettleHit(HitMargin.Midspin, true, true, 4, 5, 0);
                Assert(signals.Count == 2 && signals.All(s => s.Kind == GameSignalKind.TileEnter), "synthetic input counted");
                GCS.hitMarginLimit = HitMarginLimit.PurePerfectOnly;
                GameSignalsHost.SettleHit(HitMargin.VeryLate, true, false, 5, 6, .12);
                Assert(signals[2].Kind == GameSignalKind.Miss && GameSignalsHost.CurrentCombo == 0 && GameSignalsHost.MaxCombo == 1,
                    "post-death VeryLate restarted combo");
            }
            finally { GCS.hitMarginLimit = limit; }
        }

        // Use the game's own UMM Harmony in this headless process. Invoke by reflection
        // to avoid the CLR inlining one of the native entry points before it is patched.
        private static void BridgeNativeJudgment()
        {
            const string id = "pev.tests.bridge.judgment";
            var harmony = Assembly.Load("0Harmony").GetType("HarmonyLib.Harmony", true);
            var instance = Activator.CreateInstance(harmony, id);
            var oldDifficulty = GCS.difficulty;
            var sec = typeof(scrMisc).GetMethod(nameof(scrMisc.GetHitMarginInSec));
            var deg = typeof(scrMisc).GetMethod(nameof(scrMisc.GetHitMarginInDeg));
            HitMargin Seconds() => (HitMargin)sec.Invoke(null, new object[] { Difficulty.Strict, .08, 300f, 1f, 1d });
            HitMargin Angle() => (HitMargin)deg.Invoke(null, new object[] { Difficulty.Strict, (float)(.4 * Math.PI), 0f, true, 300f, 1f, 1d });
            try
            {
                GCS.difficulty = Difficulty.Lenient;
                var nativeSec = Seconds();
                var nativeDeg = Angle();
                Assert(nativeSec != scrMisc.GetHitMarginInSec(GCS.difficulty, .08, 300f, 1f, 1d), "probe must distinguish difficulty");
                foreach (string name in new[] { "JudgeScalePatch", "MarginSecInterceptorPatch", "MarginDegInterceptorPatch" })
                {
                    var type = typeof(GameJudgmentHost).GetNestedType(name, BindingFlags.NonPublic);
                    var processor = harmony.GetMethod("CreateClassProcessor").Invoke(instance, new object[] { type });
                    processor.GetType().GetMethod("Patch", Type.EmptyTypes).Invoke(processor, null);
                }
                GameControlArbitratorHost.Instance.SetOverride("A", ControlKeys.JudgeScale, 2);
                Assert(Seconds() != nativeSec && Angle() != nativeDeg, "control did not widen both windows");
                var seen = new List<JudgmentRequest>();
                GameJudgmentHost.Instance.Register("B", request =>
                {
                    seen.Add(request);
                    request.MarginScale /= 2;
                    GameJudgmentHost.ClearOwner("C");
                });
                GameJudgmentHost.Instance.Register("C", request => request.OverrideMargin = "XPerfect");
                Assert(Seconds() == nativeSec && Angle() == nativeDeg, "recalculation reapplied control or used GCS difficulty");
                Assert(seen.Count == 2 && !seen[0].IsAngleApproximation && seen[1].IsAngleApproximation &&
                    seen.All(r => r.MarginScale == 1d && Math.Abs(r.TimeDiffSeconds - .08) < 1e-6), "nested or incorrect timing callback");
            }
            finally
            {
                GCS.difficulty = oldDifficulty;
                harmony.GetMethod("UnpatchAll").Invoke(instance, new object[] { id });
            }
        }
    }
}
