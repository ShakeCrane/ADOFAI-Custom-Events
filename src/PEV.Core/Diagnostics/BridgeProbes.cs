#if PEV_DIAGNOSTICS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Bridge;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Output;
using PEV.Runtime;
using PEV.Storage;
using UnityEngine;

namespace PEV.Diagnostics
{
    // Call on the main thread during V2Harness playback. No yields or reports while
    // temporary native values are installed; each probe restores its own state.
    internal static class BridgeProbes
    {
        private static CoreServices Services => CoreServices.Instance;

        internal static void Run(Action<string, bool, string> record)
        {
            var owner = "pev.diag.bridge." + Guid.NewGuid().ToString("N");
            void Probe(string id, Func<string> run)
            {
                string detail;
                try { detail = run(); }
                catch (Exception e) { record("V2-BRIDGE-" + id, false, e.GetBaseException().ToString()); return; }
                record("V2-BRIDGE-" + id, true, detail);
            }

            Probe("CLOCK", Clock);
            Probe("JUDGMENT", () => Judgment(owner));
            Probe("DECORATION", () => Decoration(owner));
            Probe("AUDIO", () => Audio(owner));
            Probe("NOFAIL", () => NoFail(owner));
            Probe("INPUT", () => InputTimer(owner));
        }

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }

        private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;

        private static string Clock()
        {
            var c = ADOBase.conductor;
            var ctrl = ADOBase.controller;
            Require(c != null && c.song != null && ctrl != null, "no playback conductor/song/controller");
            var clock = Services.Game.Clock;
            var audio = Services.Audio;
            var buildFrame = AccessTools.Method(typeof(RuntimeHost), "BuildFrameContext");
            var saved = scrConductor.currentPreset;
            var visual = scrConductor.visualOffset;
            try
            {
                // Runtime caches only. CalibrationPreset is a struct; do not select
                // or edit a saved preset, invoke a settings setter, or persist it.
                var sample = saved;
                sample.inputOffset = 137;
                scrConductor.currentPreset = sample;
                scrConductor.visualOffset = -61;
                double input = c.songposition_minusi, view = c.songposition_minusv;
                double t0 = AudioSettings.dspTime;
                var frame = (FrameContext)buildFrame.Invoke(null, null);
                double gameDsp = clock.DspTime, audioDsp = audio.CurrentDspTime;
                double t1 = AudioSettings.dspTime;
                double pitch = c.song.pitch;
                string times = $"native={input:F6}/{view:F6} clock={clock.SongPositionSeconds:F6}/{clock.VisualSongPositionSeconds:F6} audio={audio.SongPositionSeconds:F6} frame={frame.SongPositionSeconds:F6}";
                Require(Near(view - input, .198) && Near(clock.SongPositionSeconds, input) && Near(audio.SongPositionSeconds, input)
                    && Near(clock.VisualSongPositionSeconds, view) && Near(frame.SongPositionSeconds, view), times);
                bool Within(double t) => t >= t0 && t <= t1;
                Require(Within(gameDsp) && Within(audioDsp) && Within(frame.DspTime) && pitch > 0
                    && Near(audio.SongDspZeroTime, c.dspTimeSong + c.addoffset / pitch),
                    $"dsp=[{t0:R},{t1:R}] got={gameDsp:R}/{audioDsp:R}/{frame.DspTime:R} zero={audio.SongDspZeroTime:R} pitch={pitch}");
                Require(Near(clock.EffectivePitch, pitch) && Near(audio.EffectivePitch, pitch) && Near(frame.EffectivePitch, pitch)
                    && clock.IsPaused == ctrl.paused && audio.IsPaused == ctrl.paused && frame.IsPaused == ctrl.paused
                    && clock.HasSongStarted == c.hasSongStarted && audio.IsSongPlaying == c.song.isPlaying
                    && Near(clock.Beat, c.beatNumber) && Near(frame.Beat, c.beatNumber) && frame.CurrentFloor == ctrl.currentSeqID,
                    $"pitch/paused/playback/beat/floor mismatch: {pitch}/{ctrl.paused}/{c.song.isPlaying}/{c.beatNumber}/{ctrl.currentSeqID}");
                return $"137/-61ms {times} dsp={gameDsp:F4} zero={audio.SongDspZeroTime:F4} pitch={pitch}";
            }
            finally
            {
                scrConductor.currentPreset = saved;
                scrConductor.visualOffset = visual;
            }
        }

        // Do not feed synthetic judgments to a live event, or mix with someone
        // else's duck/override. Missing or occupied fixtures are explicit failures.
        private static void RequireIdle(Type type, string field)
        {
            var entries = (ICollection)AccessTools.Field(type, field).GetValue(null);
            Require(entries.Count == 0, $"{type.Name}.{field} already has {entries.Count} entries");
        }

        private static void RequireFree(string key) =>
            Require(!Services.Controls.TryGetEffective(key, out _), key + " is already active");

        private static string Judgment(string owner)
        {
            RequireIdle(typeof(GameJudgmentHost), "Handlers");
            RequireFree(ControlKeys.JudgeScale);
            // Keep the 80 ms / 300 BPM fixture at the same angle even if the
            // trial speed scales native minimum time windows. No settings writes.
            float rate = GCS.currentSpeedTrial;
            Require(rate > 0 && !float.IsInfinity(rate), $"invalid trial speed {rate}");
            float bpm = 300f * rate;
            double seconds = .08 / rate;
            // The angle API takes radians; use a counterclockwise approach.
            HitMargin Sample(bool angle, Difficulty d, double scale) => angle
                ? scrMisc.GetHitMarginInDeg(d, (float)(-.4 * Math.PI), 0f, false, bpm, 1f, scale)
                : scrMisc.GetHitMarginInSec(d, seconds, bpm, 1f, scale);

            var details = new List<string>();
            foreach (bool angle in new[] { false, true })
            {
                var global = Sample(angle, GCS.difficulty, 1);
                var d = Sample(angle, Difficulty.Strict, 1) != global ? Difficulty.Strict : Difficulty.Lenient;
                var baseline = Sample(angle, d, 1);
                var wide = Sample(angle, d, 2);
                string label = $"{(angle ? "rad" : "sec")} {bpm}bpm {d} {baseline}->{wide}";
                Require(baseline != wide && baseline != global, label + $" ambiguous for {GCS.difficulty}={global}");
                int calls = 0;
                double scale = 0, dt = 0;
                bool angular = false;
                string native = null;
                using (Services.Controls.SetOverride(owner, ControlKeys.JudgeScale, 2d))
                using (Services.Controls.SetOverride(owner, ControlKeys.JudgeScale, double.NaN, 1))
                {
                    Require(Sample(angle, d, 1) == wide, label + " control != native x2");
                    using (Services.Game.Judgment.Register(owner, req =>
                    {
                        ++calls;
                        scale = req.MarginScale;
                        dt = req.TimeDiffSeconds;
                        angular = req.IsAngleApproximation;
                        native = req.NativeMargin;
                        req.MarginScale *= .5;
                    }))
                    {
                        var result = Sample(angle, d, 1);
                        label += $"->{result} calls={calls} scale={scale} dt={dt:F6} angle={angular} native={native}";
                        Require(calls == 1 && angular == angle && Near(scale, 2) && Near(dt, seconds)
                            && native == wide.ToString() && result == baseline, label);
                    }
                }
                Require(Sample(angle, d, 1) == baseline && calls == 1, label + " leaked");
                details.Add(label);
            }
            return string.Join("; ", details);
        }

        private static string Decoration(string tag)
        {
            var mgr = scrDecorationManager.instance;
            Require(mgr != null && mgr.allDecorations != null && mgr.taggedDecorations != null, "no decoration manager");
            var d = mgr.allDecorations.OfType<scrVisualDecoration>().FirstOrDefault(v =>
                v != null && v.gameObject.activeInHierarchy && !v.isMask() && v.spriteRenderer != null
                && v.spriteRenderer.gameObject.activeInHierarchy && v.color.a > 0f
                && (!v.stickToFloor || (v.parentFloor != null && v.parentFloor.opacity > 0f))
                && Mathf.Abs(v.transform.lossyScale.x) > 1e-5f && Mathf.Abs(v.transform.lossyScale.y) > 1e-5f
                && LevelStorage.TryGetData(v.sourceLevelEvent, out var data) && !string.IsNullOrEmpty(data.Uid));
            Require(d != null, $"no active bound non-mask sprite among {mgr.allDecorations.Count} decorations");
            LevelStorage.TryGetData(d.sourceLevelEvent, out var binding);
            var uid = new EventUid(binding.Uid);
            var sr = d.spriteRenderer;
            var visuals = Services.DecorationVisuals;
            var game = Services.Game;
            Require(visuals.TryGetVisual(uid, out var initial) && initial.GameObject == d.gameObject && initial.NativeRenderer == sr,
                $"uid {uid} did not resolve to its native sprite");

            // GetVisible folds in alpha and hitbox state. Preserve the actual switch,
            // cached color and renderer flags independently, even for a hidden object.
            var enabledField = AccessTools.Field(typeof(scrDecoration), "rendererEnabled");
            var colorField = AccessTools.Field(typeof(scrDecoration), "rendererColor");
            var mask = (Renderer)AccessTools.Field(typeof(scrVisualDecoration), "spriteMask").GetValue(d);
            Require(mask != null, $"{uid} missing native mask renderer");
            var oldColor = colorField.GetValue(d);
            var oldSwitch = enabledField.GetValue(d);
            var tint = sr.color;
            bool enabled = sr.enabled, maskEnabled = mask.enabled;
            float opacity = d.opacity, alpha = d.color.a * (d.stickToFloor ? d.parentFloor.opacity : 1f);

            void Check(float expected, bool show)
            {
                bool visible = show && expected > 0f;
                string stage = $"{uid} expected={expected}/{show} native={d.opacity}/{d.GetVisible()} sr={sr.color.a}/{sr.enabled}";
                Require(Near(d.opacity, expected) && Near(sr.color.a, alpha * expected) && sr.enabled == show
                    && (expected == 0 || d.GetVisible() == show), stage);
                Require(visuals.TryGetVisual(uid, out var h) && h.NativeRenderer == sr && Near(h.Opacity, expected)
                    && h.IsVisible == visible && Near(h.Tint.a, sr.color.a), stage + " visual");
                Require(game.Decorations.TryGetByUid(uid, out var byUid) && Near(byUid.Opacity, expected)
                    && byUid.Visible == visible, stage + " uid");
                var tagged = game.Decorations.FindByTag(tag);
                Require(tagged.Count == 1 && tagged[0].Uid == uid && Near(tagged[0].Opacity, expected)
                    && tagged[0].Visible == visible, stage + " tag");
                if (!visible) Require(!visuals.TryProjectViewportRect(uid, null, out _), stage + " projected hidden sprite");
            }

            // Isolate the tag path without editing the chart or touching siblings.
            mgr.taggedDecorations.Add(tag, new List<scrDecoration> { d });
            try
            {
                d.SetOpacity(.5f);
                d.SetVisible(true);
                Check(.5f, true);
                Require(game.Mutator.SetDecorationTransformByUid(uid, opacity: .375f, visible: false), "hide by uid");
                Check(.375f, false);
                Require(game.Mutator.SetDecorationTransform(tag, visible: true), "show by tag");
                Check(.375f, true);
                Require(game.Mutator.SetDecorationTransform(tag, opacity: 0f), "zero opacity");
                Check(0f, true);
                return $"uid={uid} native=.5 uid=.375/off tag=.375/on->0/on alphaBase={alpha}";
            }
            finally
            {
                mgr.taggedDecorations.Remove(tag);
                d.opacity = opacity;
                colorField.SetValue(d, oldColor);
                enabledField.SetValue(d, oldSwitch);
                sr.color = tint;
                sr.enabled = enabled;
                mask.enabled = maskEnabled;
            }
        }

        private static string Audio(string owner)
        {
            RequireIdle(typeof(AudioHostImpl), "Ducks");
            var c = ADOBase.conductor;
            Require(c != null && c.song != null, "no song");
            var song = c.song;
            var audio = Services.Audio;
            var runner = AccessTools.Field(typeof(AudioHostImpl), "_runner");
            // Exercise the actual source, runner and handles, but never change the
            // volume, transport or clip of the song that is being heard.
            using (var channel = audio.CreateChannel(owner + ".source", "silent"))
            {
                var src = channel.Source;
                var samples = new List<string>();
                void Expect(float value)
                {
                    samples.Add(src.volume.ToString("F3"));
                    Require(Near(src.volume, value), $"{string.Join("->", samples)} expected {value}");
                }
                try
                {
                    src.volume = .8f;
                    c.song = src;
                    using (audio.RequestSongDuck(owner, .5f, 10))
                    {
                        Expect(.4f);
                        var tick = runner.GetValue(null) as MonoBehaviour;
                        Require(tick != null && tick.isActiveAndEnabled, "no active song runner");
                        var update = AccessTools.Method(tick.GetType(), "LateUpdate");
                        using (audio.RequestSongDuck(owner + ".b", .25f, -10))
                        {
                            Expect(.2f);
                            src.volume = .6f; // Native fade between duck applications.
                            update.Invoke(tick, null);
                            Expect(.15f);
                            update.Invoke(tick, null);
                            Expect(.15f);
                        }
                        Expect(.3f);
                        using (audio.RequestSongDuck(owner + ".mute", 0f))
                        {
                            Expect(0f);
                            src.volume = .72f;
                            AudioHostImpl.OnRewindOwner(owner);
                            Expect(0f);
                        }
                        Expect(.36f);
                    }
                    Expect(.72f);
                    using (audio.RequestSongDuck(owner, .5f)) src.volume = .61f;
                    Expect(.61f); // Native write immediately before the last release wins.
                    Require(runner.GetValue(null) == null, "runner leaked");
                    return string.Join("->", samples);
                }
                finally { c.song = song; }
            }
        }

        private static string NoFail(string owner)
        {
            const string key = ControlKeys.NoFail;
            RequireFree(key);
            var ctrl = ADOBase.controller;
            Require(ctrl != null, "no controller");
            bool old = ctrl.noFail;
            void Check(bool expected)
            {
                bool found = Services.Controls.TryGetEffective(key, out var value);
                Require(found && Equals(value, expected) && ctrl.noFail == expected,
                    $"expected={expected} effective={value} controller={ctrl.noFail}");
            }
            try
            {
                ctrl.noFail = true;
                using (Services.Controls.SetOverride(owner, key, true))
                {
                    ctrl.noFail = false; // New native baseline while control is active.
                    using (Services.Controls.SetOverride(owner, key, "invalid", 2))
                    {
                        Check(true);
                        using (Services.Controls.SetOverride(owner, key, false, 1)) Check(false);
                        Check(true);
                    }
                }
                Require(!ctrl.noFail, "restored stale NoFail baseline");
                RequireFree(key);
                return $"original={old} fallback=true->false->true released={ctrl.noFail}";
            }
            finally { ctrl.noFail = old; }
        }

        private static string InputTimer(string owner)
        {
            const string key = ControlKeys.PlayerResponsive;
            var controls = Services.Controls;
            RequireFree(key);
            RequireFree(ControlKeys.InputLocked);
            var players = ADOBase.playerManager?.players?.Where(x => x != null).ToArray();
            Require(players != null && players.Length > 0, "no live player");
            var states = players.Select(x => x.responsive).ToArray();
            var p = players[0];
            float saved = p.lockInput;
            try
            {
                using (controls.SetOverride(owner, ControlKeys.InputLocked, true))
                using (controls.SetOverride(owner, ControlKeys.InputLocked, "invalid", 1))
                    Require(controls.TryGetEffective(ControlKeys.InputLocked, out var value) && Equals(value, true)
                        && GameControlArbitratorHost.IsInputLocked(), "invalid winner masked input lock");
                Require(!GameControlArbitratorHost.IsInputLocked(), "leaked input lock");

                // Only the native timer; do not simulate a key, hit or player death.
                p.UnlockInput();
                float step = Time.deltaTime * ADOBase.conductor.song.pitch;
                Require(step > 0f && !float.IsInfinity(step), $"input timer not advancing: step={step}");
                float duration = 1f + step;
                using (controls.SetOverride(owner, key, true))
                {
                    p.LockInput(duration);
                    Require(p.responsive && Near(p.lockInput, duration), "LockInput bypassed override");
                    p.UpdateLockInput();
                    Require(p.responsive && Near(p.lockInput, 1), $"timer={p.lockInput} step={step} responsive={p.responsive}");
                }
                Require(!p.responsive, "discarded native lock");
                using (controls.SetOverride(owner, key, false))
                {
                    p.UnlockInput();
                    Require(!p.responsive && p.lockInput == 0f, "UnlockInput bypassed override");
                }
                Require(p.responsive, "discarded native unlock");
                return $"players={players.Length} timer={duration:F6}->1->0 lock/unlock restored";
            }
            finally
            {
                p.lockInput = saved;
                for (int i = 0; i < players.Length; i++) players[i].responsive = states[i];
            }
        }
    }
}
#endif
