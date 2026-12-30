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
    /// capture, bounded per-owner script updates, valid-value fallback, and guaranteed rollback.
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
        private static readonly object Invalid = new object();
        // Restore only the field we last wrote, on the same live host object. A
        // native write during the override supersedes the previous baseline.
        private sealed class Slot<TObject, T> where TObject : UnityEngine.Object where T : struct, IEquatable<T>
        {
            private readonly Func<TObject, T> _read;
            private readonly Action<TObject, T> _write;
            private TObject _target;
            private T _native, _last;

            internal Slot(Func<TObject, T> read, Action<TObject, T> write)
            {
                _read = read;
                _write = write;
            }

            internal void Sync(TObject target, T? desired)
            {
                if (!ReferenceEquals(target, _target) || target == null || !desired.HasValue)
                {
                    if (_target != null && _read(_target).Equals(_last)) _write(_target, _native);
                    _target = null;
                }
                if (target == null || !desired.HasValue) return;
                T value = _read(target);
                if (_target == null || !value.Equals(_last)) _native = value;
                _target = target;
                _last = desired.Value;
                if (!value.Equals(_last)) _write(target, _last);
            }
        }

        private static readonly Slot<scrController, bool> NoFail = new Slot<scrController, bool>(c => c.noFail, (c, v) => c.noFail = v);
        private static readonly Slot<scrController, bool> StrictHolds = new Slot<scrController, bool>(c => c.strictHolds, (c, v) => c.strictHolds = v);
        private static readonly Slot<scrController, bool> InfiniteMargin = new Slot<scrController, bool>(c => c.noFailInfiniteMargin, (c, v) => c.noFailInfiniteMargin = v);
        private static readonly Slot<scrConductor, float> Hitsound = new Slot<scrConductor, float>(c => c.hitSoundVolume, (c, v) => c.hitSoundVolume = v);
        private static readonly Slot<AudioSource, bool> Muted = new Slot<AudioSource, bool>(s => s.mute, (s, v) => s.mute = v);
        private static readonly Slot<Canvas, bool> Hud = new Slot<Canvas, bool>(c => c.enabled, (c, v) => c.enabled = v);
        private static readonly Dictionary<scrPlayer, bool> PlayerResponsiveBaselines = new Dictionary<scrPlayer, bool>();
        private static long _nextSeq;

        public IDisposable SetOverride(string ownerId, string key, object value, int priority = 0)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            var h = new OverrideHandle
            {
                OwnerId = ownerId ?? "",
                Key = key,
                Value = Normalize(key, value),
                Priority = priority,
                Seq = ++_nextSeq
            };
            if (!Stacks.TryGetValue(key, out var list))
                Stacks[key] = list = new List<OverrideHandle>();
            list.Add(h);
            SortStack(list);
            SyncKey(key);
            return h;
        }

        /// <summary>
        /// Updates an existing (ownerId, key) entry in place or inserts one, keeping per-frame
        /// script updates O(1) bounded instead of growing the stack unboundedly.
        /// </summary>
        internal IDisposable SetOrReplaceOverride(string ownerId, string key, object value, int priority = 0)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            string owner = ownerId ?? "";
            if (!Stacks.TryGetValue(key, out var list))
                Stacks[key] = list = new List<OverrideHandle>();

            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].OwnerId, owner, StringComparison.Ordinal))
                {
                    var handle = list[i];
                    handle.Value = Normalize(key, value);
                    handle.Priority = priority;
                    handle.Seq = ++_nextSeq;
                    SortStack(list);
                    SyncKey(key);
                    return handle;
                }
            }
            return SetOverride(owner, key, value, priority);
        }

        public bool TryGetEffective(string key, out object value)
        {
            value = null;
            if (string.IsNullOrEmpty(key) || !Stacks.TryGetValue(key, out var list) || list.Count == 0)
                return false;
            for (int i = list.Count - 1; i >= 0; --i)
            {
                if (ReferenceEquals(list[i].Value, Invalid)) continue;
                value = list[i].Value;
                return true;
            }
            return false;
        }

        public void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            var touched = new List<string>();
            var emptyKeys = new List<string>();
            foreach (var kv in Stacks)
            {
                if (kv.Value.RemoveAll(h => string.Equals(h.OwnerId, ownerId, StringComparison.Ordinal)) > 0)
                {
                    touched.Add(kv.Key);
                    if (kv.Value.Count == 0) emptyKeys.Add(kv.Key);
                }
            }
            foreach (var ek in emptyKeys) Stacks.Remove(ek);
            foreach (var k in touched) SyncKey(k);
        }

        internal static void ClearAll()
        {
            var keys = new List<string>(Stacks.Keys);
            Stacks.Clear();
            foreach (var k in keys) SyncKey(k);
            SyncPlayerResponsive(null);
        }

        // Freeze conversions at registration. A malformed native override remains removable
        // but cannot shadow a lower usable value, including in the public query.
        private static object Normalize(string key, object raw)
        {
            bool numeric;
            switch (key)
            {
                case ControlKeys.JudgeScale:
                case ControlKeys.CameraZoom:
                case ControlKeys.HitsoundVolume:
                    numeric = true;
                    break;
                case ControlKeys.InputLocked:
                case ControlKeys.PlayerResponsive:
                case ControlKeys.NoFail:
                case ControlKeys.StrictHolds:
                case ControlKeys.InfiniteMargin:
                case ControlKeys.HudVisible:
                case ControlKeys.AudioMuted:
                    if (raw is bool b) return b;
                    if (raw is string s) return bool.TryParse(s, out bool parsed) ? (object)parsed : Invalid;
                    numeric = false;
                    break;
                default: return raw; // Package-defined keys are opaque.
            }
            if (raw == null) return Invalid;
            double value;
            try { value = Convert.ToDouble(raw, CultureInfo.InvariantCulture); }
            catch { return Invalid; }
            if (double.IsNaN(value) || double.IsInfinity(value)) return Invalid;
            if (!numeric) return value != 0;
            if (key == ControlKeys.HitsoundVolume) return (float)Math.Max(0, Math.Min(1, value));
            value = Math.Max(0.05, Math.Min(20, value));
            return key == ControlKeys.CameraZoom ? (object)(float)value : value;
        }

        internal static bool TryGetEffectiveDouble(string key, out double result)
        {
            result = 0;
            if (!Instance.TryGetEffective(key, out object v)) return false;
            if (v is double d) result = d;
            else if (v is float f) result = f;
            else return false;
            return true;
        }

        internal static bool TryGetEffectiveBool(string key, out bool result)
        {
            result = false;
            if (!Instance.TryGetEffective(key, out object v) || !(v is bool b)) return false;
            result = b;
            return true;
        }

        internal static bool IsInputLocked() =>
            TryGetEffectiveBool(ControlKeys.InputLocked, out bool locked) && locked;

        internal static float GetEffectiveCameraZoomMultiplier()
        {
            if (!TryGetEffectiveDouble(ControlKeys.CameraZoom, out double z)) return 1f;
            return Mathf.Clamp((float)z, 0.05f, 20f);
        }

        internal static void SyncActiveFrame()
        {
            if (Stacks.Count == 0) return;
            foreach (var kv in Stacks)
            {
                if (kv.Value.Count > 0) SyncKey(kv.Key);
            }
        }

        private static void SortStack(List<OverrideHandle> list)
        {
            list.Sort((a, b) =>
            {
                int c = a.Priority.CompareTo(b.Priority);
                return c != 0 ? c : a.Seq.CompareTo(b.Seq);
            });
        }

        private static void Remove(OverrideHandle handle)
        {
            if (Stacks.TryGetValue(handle.Key, out var list) && list.Remove(handle))
            {
                if (list.Count == 0) Stacks.Remove(handle.Key);
                SyncKey(handle.Key);
            }
        }

        private static void SyncKey(string key)
        {
            try
            {
                Instance.TryGetEffective(key, out var value);
                switch (key)
                {
                    case ControlKeys.NoFail:
                        NoFail.Sync(ADOBase.controller, (bool?)value);
                        break;
                    case ControlKeys.StrictHolds:
                        StrictHolds.Sync(ADOBase.controller, (bool?)value);
                        break;
                    case ControlKeys.InfiniteMargin:
                        InfiniteMargin.Sync(ADOBase.controller, (bool?)value);
                        break;
                    case ControlKeys.HudVisible:
                        var ui = scrUIController.instance;
                        Hud.Sync(ui != null ? ui.canvas : null,
                            Editor.EditorHostImpl.IsEditing(ADOBase.editor) ? null : (bool?)value);
                        break;
                    case ControlKeys.PlayerResponsive:
                        SyncPlayerResponsive((bool?)value);
                        break;
                    case ControlKeys.HitsoundVolume:
                        Hitsound.Sync(ADOBase.conductor, (float?)value);
                        break;
                    case ControlKeys.CameraZoom:
                        Output.CameraArbitratorHost.SyncZoom((float?)value ?? 1f);
                        break;
                    case ControlKeys.AudioMuted:
                        Muted.Sync(ADOBase.conductor?.song, (bool?)value);
                        break;
                }
            }
            catch (Exception e)
            {
                Plugin.Log($"control arbitrator sync '{key}' failed: {e.GetType().Name}");
            }
        }

        private static void SyncPlayerResponsive(bool? desired)
        {
            if (!desired.HasValue)
            {
                foreach (var item in PlayerResponsiveBaselines)
                    if (item.Key != null) item.Key.responsive = item.Value;
                PlayerResponsiveBaselines.Clear();
                return;
            }
            var players = ADOBase.playerManager?.players;
            if (players == null) return;
            foreach (var p in players)
            {
                if (p == null) continue;
                if (!PlayerResponsiveBaselines.ContainsKey(p)) PlayerResponsiveBaselines[p] = p.responsive;
                p.responsive = desired.Value;
            }
        }

        // UpdateLockInput also *reads* responsive before decrementing its timer.
        // Give all native writers their own value, then layer the override back on.
        [HarmonyPatch]
        private static class PlayerInputTimerPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(scrPlayer), "LockInput");
                yield return AccessTools.Method(typeof(scrPlayer), "UnlockInput");
                yield return AccessTools.Method(typeof(scrPlayer), "UpdateLockInput");
            }

            private static void Prefix(scrPlayer __instance, out bool __state)
            {
                __state = PlayerResponsiveBaselines.TryGetValue(__instance, out bool native);
                if (__state) __instance.responsive = native;
            }

            private static void Finalizer(scrPlayer __instance, bool __state)
            {
                if (__state && TryGetEffectiveBool(ControlKeys.PlayerResponsive, out bool desired))
                {
                    PlayerResponsiveBaselines[__instance] = __instance.responsive;
                    __instance.responsive = desired;
                }
            }
        }

        [HarmonyPatch(typeof(scrPlayerManager), "SetAllPlayerResponsive")]
        private static class PlayerManagerInputPatch
        {
            private static void Postfix(scrPlayerManager __instance)
            {
                if (!TryGetEffectiveBool(ControlKeys.PlayerResponsive, out bool desired)) return;
                foreach (var player in __instance.players)
                {
                    if (player == null) continue;
                    PlayerResponsiveBaselines[player] = player.responsive;
                    player.responsive = desired;
                }
            }
        }

        // One lock decision per player simulation (including async input ticks). Do
        // not block menu/start queries or consume held keys behind the host's back.
        [ThreadStatic] private static scrPlayer _lockedSample;

        [HarmonyPatch(typeof(scrPlayer), "Simulated_PlayerControl_Update")]
        private static class InputSamplePatch
        {
            private static void Prefix(scrPlayer __instance, out scrPlayer __state)
            {
                __state = _lockedSample;
                _lockedSample = IsInputLocked() ? __instance : null;
            }

            private static void Finalizer(scrPlayer __state) => _lockedSample = __state;
        }

        [HarmonyPatch]
        private static class InputLockPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(scrPlayer), "ValidInputWasTriggered");
                yield return AccessTools.Method(typeof(scrPlayer), "ValidInputWasReleased");
            }

            private static bool Prefix(scrPlayer __instance, ref bool __result)
            {
                if (!ReferenceEquals(_lockedSample, __instance)) return true;
                __result = false;
                return false;
            }
        }

        // The final raw Up check bypasses ValidInputWasReleased. Hit(..., false)
        // also calls HitInputEvent for synthetic advances (NoFail, holds, spins);
        // those calls, and already queued Down events, must still run.
        [HarmonyPatch(typeof(scrPlayer), nameof(scrPlayer.HitInputEvent))]
        private static class InputReleasePatch
        {
            private static bool Prefix(scrPlayer __instance, bool isAuto, InputEventState state, ref bool __result)
            {
                if (isAuto || state != InputEventState.Up || !ReferenceEquals(_lockedSample, __instance)) return true;
                __result = false;
                return false;
            }
        }
    }
}
