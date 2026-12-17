using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using PEV.Contracts.Arbitration;
using PEV.Core;
using UnityEngine;

namespace PEV.Bridge
{
    /// <summary>
    /// Surface 7: Priority-stacked gameplay/control override arbitrator with deterministic baseline
    /// capture, live enforcement via Harmony/state sync, and guaranteed rollback on Dispose/Rewind/Unload.
    /// </summary>
    internal sealed class GameControlArbitratorHost : IControlArbitrator
    {
        internal static readonly GameControlArbitratorHost Instance = new GameControlArbitratorHost();

        private sealed class OverrideHandle : IDisposable
        {
            internal string OwnerId;
            internal string Key;
            internal object Value;
            internal int Priority;
            internal long Seq;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Remove(this);
            }
        }

        private static readonly Dictionary<string, List<OverrideHandle>> Stacks =
            new Dictionary<string, List<OverrideHandle>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, object> Baselines =
            new Dictionary<string, object>(StringComparer.Ordinal);
        private static readonly Dictionary<int, bool> PlayerResponsiveBaselines =
            new Dictionary<int, bool>();
        private static long _nextSeq;

        public IDisposable SetOverride(string ownerId, string key, object value, int priority = 0)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            var h = new OverrideHandle
            {
                OwnerId = ownerId ?? "",
                Key = key,
                Value = value,
                Priority = priority,
                Seq = ++_nextSeq
            };
            if (!Stacks.TryGetValue(key, out var list))
                Stacks[key] = list = new List<OverrideHandle>();
            list.Add(h);
            list.Sort((a, b) =>
            {
                int c = a.Priority.CompareTo(b.Priority);
                return c != 0 ? c : a.Seq.CompareTo(b.Seq);
            });
            SyncKey(key);
            return h;
        }

        public bool TryGetEffective(string key, out object value)
        {
            value = null;
            if (string.IsNullOrEmpty(key) || !Stacks.TryGetValue(key, out var list) || list.Count == 0)
                return false;
            value = list[list.Count - 1].Value;
            return true;
        }

        public void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            var touched = new List<string>();
            foreach (var kv in Stacks)
            {
                if (kv.Value.RemoveAll(h => string.Equals(h.OwnerId, ownerId, StringComparison.Ordinal)) > 0)
                    touched.Add(kv.Key);
            }
            foreach (var k in touched) SyncKey(k);
        }

        internal static void ClearAll()
        {
            var keys = new List<string>(Stacks.Keys);
            Stacks.Clear();
            foreach (var k in keys) SyncKey(k);
            RestoreAllBaselines();
        }

        internal static bool TryGetEffectiveDouble(string key, out double result)
        {
            result = 0.0;
            if (!Instance.TryGetEffective(key, out var raw) || raw == null) return false;
            try
            {
                double v = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                if (double.IsNaN(v) || double.IsInfinity(v)) return false;
                result = v;
                return true;
            }
            catch { return false; }
        }

        internal static bool TryGetEffectiveBool(string key, out bool result)
        {
            result = false;
            if (!Instance.TryGetEffective(key, out var raw) || raw == null) return false;
            if (raw is bool b) { result = b; return true; }
            if (raw is string s && bool.TryParse(s, out b)) { result = b; return true; }
            try { result = Convert.ToDouble(raw, CultureInfo.InvariantCulture) != 0.0; return true; }
            catch { return false; }
        }

        internal static bool IsInputLocked() =>
            TryGetEffectiveBool(ControlKeys.InputLocked, out bool locked) && locked;

        internal static float GetEffectiveCameraZoomMultiplier()
        {
            if (!TryGetEffectiveDouble(ControlKeys.CameraZoom, out double z)) return 1f;
            return Mathf.Clamp((float)z, 0.05f, 20f);
        }

        /// <summary>Re-asserts active stateful overrides each gameplay frame if the game mutates them.</summary>
        internal static void SyncActiveFrame()
        {
            if (Stacks.Count == 0) return;
            foreach (var kv in Stacks)
            {
                if (kv.Value.Count > 0) SyncKey(kv.Key);
            }
        }

        private static void Remove(OverrideHandle handle)
        {
            if (Stacks.TryGetValue(handle.Key, out var list) && list.Remove(handle))
                SyncKey(handle.Key);
        }

        private static void SyncKey(string key)
        {
            try
            {
                bool active = Instance.TryGetEffective(key, out _);
                switch (key)
                {
                    case ControlKeys.NoFail:
                        SyncBoolProperty(key, active,
                            () => ADOBase.controller != null,
                            () => ADOBase.controller.noFail,
                            v => ADOBase.controller.noFail = v);
                        break;

                    case ControlKeys.StrictHolds:
                        SyncBoolProperty(key, active,
                            () => ADOBase.controller != null,
                            () => ADOBase.controller.strictHolds,
                            v => ADOBase.controller.strictHolds = v);
                        break;

                    case ControlKeys.InfiniteMargin:
                        SyncBoolProperty(key, active,
                            () => ADOBase.controller != null,
                            () => ADOBase.controller.noFailInfiniteMargin,
                            v => ADOBase.controller.noFailInfiniteMargin = v);
                        break;

                    case ControlKeys.HudVisible:
                        SyncHudVisible(active);
                        break;

                    case ControlKeys.PlayerResponsive:
                        SyncPlayerResponsive(active);
                        break;

                    case ControlKeys.HitsoundVolume:
                        SyncFloatProperty(key, active, 0f, 1f,
                            () => ADOBase.conductor != null,
                            () => ADOBase.conductor.hitSoundVolume,
                            v => ADOBase.conductor.hitSoundVolume = v);
                        break;

                    case ControlKeys.CameraZoom:
                        if (active) Output.CameraArbitratorHost.EnsureRunner();
                        break;

                    case ControlKeys.AudioMuted:
                        SyncBoolProperty(key, active,
                            () => ADOBase.conductor?.song != null,
                            () => ADOBase.conductor.song.mute,
                            v => ADOBase.conductor.song.mute = v);
                        break;
                }
            }
            catch (Exception e)
            {
                Plugin.Log($"control arbitrator sync '{key}' failed: {e.Message}");
            }
        }

        private static void SyncBoolProperty(string key, bool active, Func<bool> ready, Func<bool> getter, Action<bool> setter)
        {
            if (!ready())
            {
                if (!active) Baselines.Remove(key);
                return;
            }
            if (active && TryGetEffectiveBool(key, out bool desired))
            {
                if (!Baselines.ContainsKey(key)) Baselines[key] = getter();
                setter(desired);
            }
            else if (Baselines.TryGetValue(key, out var orig))
            {
                Baselines.Remove(key);
                if (orig is bool b) setter(b);
            }
        }

        private static void SyncFloatProperty(string key, bool active, float min, float max, Func<bool> ready, Func<float> getter, Action<float> setter)
        {
            if (!ready())
            {
                if (!active) Baselines.Remove(key);
                return;
            }
            if (active && TryGetEffectiveDouble(key, out double desired))
            {
                if (!Baselines.ContainsKey(key)) Baselines[key] = getter();
                setter(Mathf.Clamp((float)desired, min, max));
            }
            else if (Baselines.TryGetValue(key, out var orig))
            {
                Baselines.Remove(key);
                if (orig is float f) setter(f);
            }
        }

        private static void SyncHudVisible(bool active)
        {
            var ui = scrUIController.instance;
            var canvas = ui != null ? ui.canvas : null;
            if (canvas == null)
            {
                if (!active) Baselines.Remove(ControlKeys.HudVisible);
                return;
            }

            bool inStrictEdit = Editor.EditorHostImpl.IsEditing(ADOBase.editor);
            if (active && !inStrictEdit && TryGetEffectiveBool(ControlKeys.HudVisible, out bool visible))
            {
                if (!Baselines.ContainsKey(ControlKeys.HudVisible)) Baselines[ControlKeys.HudVisible] = canvas.enabled;
                canvas.enabled = visible;
            }
            else if (Baselines.TryGetValue(ControlKeys.HudVisible, out var orig))
            {
                Baselines.Remove(ControlKeys.HudVisible);
                if (orig is bool b) canvas.enabled = b;
            }
        }

        private static void SyncPlayerResponsive(bool active)
        {
            var players = ADOBase.playerManager?.players;
            if (players == null)
            {
                if (!active) PlayerResponsiveBaselines.Clear();
                return;
            }

            if (active && TryGetEffectiveBool(ControlKeys.PlayerResponsive, out bool desired))
            {
                foreach (var p in players)
                {
                    if (p == null) continue;
                    int id = p.GetInstanceID();
                    if (!PlayerResponsiveBaselines.ContainsKey(id))
                        PlayerResponsiveBaselines[id] = p.responsive;
                    p.responsive = desired;
                }
            }
            else if (PlayerResponsiveBaselines.Count > 0)
            {
                foreach (var p in players)
                {
                    if (p == null) continue;
                    int id = p.GetInstanceID();
                    if (PlayerResponsiveBaselines.TryGetValue(id, out bool orig))
                        p.responsive = orig;
                }
                PlayerResponsiveBaselines.Clear();
            }
        }

        private static void RestoreAllBaselines()
        {
            var keys = new List<string>(Baselines.Keys);
            foreach (var k in keys) SyncKey(k);
            SyncPlayerResponsive(false);
            Baselines.Clear();
            PlayerResponsiveBaselines.Clear();
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInDeg))]
        private static class JudgeScaleDegPatch
        {
            private static void Prefix(ref double marginScale)
            {
                if (TryGetEffectiveDouble(ControlKeys.JudgeScale, out double scale))
                {
                    double clamped = Math.Max(0.05, Math.Min(20.0, scale));
                    marginScale *= clamped;
                }
            }
        }

        [HarmonyPatch(typeof(scrMisc), nameof(scrMisc.GetHitMarginInSec))]
        private static class JudgeScaleSecPatch
        {
            private static void Prefix(ref double marginScale)
            {
                if (TryGetEffectiveDouble(ControlKeys.JudgeScale, out double scale))
                {
                    double clamped = Math.Max(0.05, Math.Min(20.0, scale));
                    marginScale *= clamped;
                }
            }
        }

        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.HitInputEvent))]
        private static class InputLockPatch
        {
            private static bool Prefix(bool isAuto, ref bool __result)
            {
                if (!isAuto && IsInputLocked())
                {
                    __result = false;
                    return false;
                }
                return true;
            }
        }
    }
}
