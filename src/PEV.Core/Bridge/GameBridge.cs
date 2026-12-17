using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using PEV.Contracts.Game;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Output;
using PEV.Storage;
using UnityEngine;
using UnityEngine.UI;

namespace PEV.Bridge
{
    /// <summary>Surface 5: Unified, version-resilient bridge over ADOFAI's runtime game state.</summary>
    internal sealed class GameBridgeImpl : IGameBridge
    {
        internal static readonly GameBridgeImpl Instance = new GameBridgeImpl();

        public IChartQuery Chart { get; } = new ChartQueryImpl();
        public IConductorQuery Clock { get; } = new ConductorQueryImpl();
        public IPlanetQuery Planets { get; } = new PlanetQueryImpl();
        public IPlayStateQuery PlayState { get; } = new PlayStateQueryImpl();
        public IDecorationQuery Decorations { get; } = new DecorationQueryImpl();
        public IInputQuery Input { get; } = new InputQueryImpl();
        public IGameSignals Signals => GameSignalsHost.Instance;
        public IJudgmentInterceptor Judgment => GameJudgmentHost.Instance;
        public IGameMutator Mutator { get; } = new GameMutatorImpl();

        private sealed class ChartQueryImpl : IChartQuery
        {
            private static List<scrFloor> Floors => ADOBase.lm?.listFloors;

            public int TileCount => Floors?.Count ?? 0;
            public float BaseBpm => scnGame.instance?.levelData != null ? scnGame.instance.levelData.bpm : 100f;
            public float SongOffsetMs => scnGame.instance?.levelData != null ? scnGame.instance.levelData.offset : 0f;

            public bool TryGetTile(int floor, out TileInfo tile)
            {
                tile = default;
                var floors = Floors;
                if (floors == null || floor < 0 || floor >= floors.Count) return false;
                var f = floors[floor];
                if (f == null) return false;
                float bpm = BaseBpm * (f.speed > 0f ? f.speed : 1f);
                tile = new TileInfo(
                    f.seqID,
                    f.transform.position,
                    (float)f.entryangle,
                    (float)f.exitangle,
                    bpm,
                    f.entryTime,
                    f.midSpin,
                    f.isCCW);
                return true;
            }

            public double FloorToSeconds(int floor)
            {
                var floors = Floors;
                if (floors == null || floors.Count == 0) return 0.0;
                int clamped = Mathf.Clamp(floor, 0, floors.Count - 1);
                return floors[clamped] != null ? floors[clamped].entryTime : 0.0;
            }

            public double SecondsToBeats(double seconds, int referenceFloor = 0)
            {
                float bpm = TryGetTile(referenceFloor, out var t) && t.Bpm > 1e-3f ? t.Bpm : Math.Max(1f, BaseBpm);
                return seconds * (bpm / 60.0);
            }

            public double BeatsToSeconds(double beats, int referenceFloor = 0)
            {
                float bpm = TryGetTile(referenceFloor, out var t) && t.Bpm > 1e-3f ? t.Bpm : Math.Max(1f, BaseBpm);
                return beats * (60.0 / bpm);
            }

            public int ResolveTargetFloor(int sourceFloor, string relativeTo, int offset)
            {
                int count = TileCount;
                if (count <= 0) return 0;
                int baseFloor;
                if (string.Equals(relativeTo, "Start", StringComparison.OrdinalIgnoreCase)) baseFloor = 0;
                else if (string.Equals(relativeTo, "End", StringComparison.OrdinalIgnoreCase)) baseFloor = count - 1;
                else baseFloor = sourceFloor;
                return Mathf.Clamp(baseFloor + offset, 0, count - 1);
            }
        }

        private sealed class ConductorQueryImpl : IConductorQuery
        {
            private static scrConductor C => ADOBase.conductor;
            public double SongPositionSeconds => C != null ? C.songposition_minusi : 0.0;
            public double VisualSongPositionSeconds => C != null ? C.songposition_minusv : 0.0;
            public double DspTime => AudioSettings.dspTime;
            public double Beat => C != null ? C.beatNumber : 0.0;
            public float CurrentBpm
            {
                get
                {
                    var floors = ADOBase.lm?.listFloors;
                    int cur = ADOBase.controller != null ? ADOBase.controller.currentSeqID : -1;
                    if (floors != null && cur >= 0 && cur < floors.Count && floors[cur] != null)
                    {
                        float baseBpm = scnGame.instance?.levelData != null ? scnGame.instance.levelData.bpm : (C != null ? C.bpm : 100f);
                        float speed = floors[cur].speed > 0f ? floors[cur].speed : 1f;
                        return baseBpm * speed;
                    }
                    return C != null ? C.bpm : 100f;
                }
            }
            public float EffectivePitch => C?.song != null ? C.song.pitch : 1f;
            public bool HasSongStarted => C != null && C.hasSongStarted;
            public bool IsPaused => ADOBase.controller != null && ADOBase.controller.paused;
        }

        private sealed class PlanetQueryImpl : IPlanetQuery
        {
            public IReadOnlyList<PlanetSnapshot> GetPlanets()
            {
                var pm = ADOBase.playerManager;
                var cam = DecorationVisualHostImpl.Instance.MainCamera;
                var list = new List<PlanetSnapshot>();
                if (pm?.players == null) return list;
                try
                {
                    int idx = 0;
                    foreach (var player in pm.players)
                    {
                        if (player == null || !player.alive || player.planetarySystem?.planetList == null) continue;
                        foreach (var p in player.planetarySystem.planetList)
                        {
                            if (p == null || !p.isActiveAndEnabled || p.dummyPlanets || p.toDelete) continue;
                            Vector3 wp = p.transform.position;
                            Vector3 vp = cam != null ? cam.WorldToViewportPoint(wp) : Vector3.zero;
                            float radius = p.transform.lossyScale.x * 0.5f;
                            list.Add(new PlanetSnapshot(idx++, wp, new Vector2(vp.x, vp.y), radius, p.isChosen));
                        }
                    }
                }
                catch { }
                return list;
            }
        }

        private sealed class PlayStateQueryImpl : IPlayStateQuery
        {
            public bool IsPlaying => ADOBase.controller != null && ADOBase.controller.gameworld && !IsPaused;
            public bool IsPaused => ADOBase.controller != null && ADOBase.controller.paused;
            public bool IsInEditor => ADOBase.isLevelEditor;

            public PlayStatsSnapshot GetStats()
            {
                var ctrl = ADOBase.controller;
                var mm = ctrl?.mistakesManager;
                int cur = ctrl != null ? ctrl.currentSeqID : 0;
                int total = ADOBase.lm?.listFloors?.Count ?? 0;
                float prog = total > 1 ? Mathf.Clamp01((float)cur / (total - 1)) : 0f;
                double acc = 100.0, xacc = 100.0;
                int misses = 0, overloads = 0;
                try
                {
                    if (mm != null)
                    {
                        acc = mm.percentAcc * 100.0;
                        xacc = mm.percentXAcc * 100.0;
                    }
                    var trackers = scrMistakesManager.marginTrackers;
                    if (trackers != null)
                    {
                        foreach (var t in trackers)
                        {
                            if (t?.hitMargins == null) continue;
                            foreach (var m in t.hitMargins)
                            {
                                if (m == HitMargin.FailMiss) misses++;
                                else if (m == HitMargin.FailOverload) overloads++;
                            }
                        }
                    }
                }
                catch { }
                return new PlayStatsSnapshot(
                    cur, total, prog, GameSignalsHost.CurrentCombo, GameSignalsHost.MaxCombo, null, acc, xacc, misses, overloads,
                    RDC.auto, GCS.currentSpeedTrial);
            }
        }

        private sealed class DecorationQueryImpl : IDecorationQuery
        {
            public bool TryGetByUid(EventUid uid, out DecorationTransformInfo info)
            {
                info = default;
                if (!DecorationVisualHostImpl.Instance.TryGetVisual(uid, out var h) || h.Transform == null)
                    return false;
                string tag = "";
                try
                {
                    var deco = h.GameObject?.GetComponent<scrDecoration>();
                    tag = deco?.sourceLevelEvent?.GetString("tag") ?? "";
                }
                catch { }
                info = new DecorationTransformInfo(
                    tag, uid, h.Transform.position, h.Transform.eulerAngles,
                    h.Transform.localScale, h.Transform.lossyScale, h.Tint, h.Opacity, h.Depth, h.IsVisible);
                return true;
            }

            public IReadOnlyList<DecorationTransformInfo> FindByTag(string tag)
            {
                var result = new List<DecorationTransformInfo>();
                if (string.IsNullOrEmpty(tag)) return result;
                var mgr = scrDecorationManager.instance;
                if (mgr?.taggedDecorations == null || !mgr.taggedDecorations.TryGetValue(tag, out var list) || list == null)
                    return result;

                foreach (var deco in list)
                {
                    if (deco == null) continue;
                    EventUid uid = default;
                    if (deco.sourceLevelEvent != null && LevelStorage.TryGetData(deco.sourceLevelEvent, out var d))
                        uid = new EventUid(d.Uid);
                    var tr = deco.transform;
                    var sr = deco.GetComponentInChildren<SpriteRenderer>(true);
                    Color tint = sr != null ? sr.color : Color.white;
                    float op = 1f;
                    try { op = deco.opacity / 100f; } catch { }
                    int depth = 0;
                    try { depth = deco.sourceLevelEvent != null ? deco.sourceLevelEvent.GetInt("depth") : 0; } catch { }
                    result.Add(new DecorationTransformInfo(
                        tag, uid, tr.position, tr.eulerAngles, tr.localScale, tr.lossyScale,
                        tint, op, depth, deco.gameObject.activeInHierarchy && op > 0.0001f));
                }
                return result;
            }
        }

        private sealed class InputQueryImpl : IInputQuery
        {
            public bool AnyKeyDown => UnityEngine.Input.anyKeyDown;

            public int PressedKeyCount
            {
                get
                {
                    // Pure read-only Unity input sampling; never calls scrPlayer.CountValidKeysPressed()
                    // because that host method mutates key-limiter counters and frequency tracking (F14).
                    if (!UnityEngine.Input.anyKey) return 0;
                    int total = 0;
                    for (int k = (int)KeyCode.A; k <= (int)KeyCode.Z; k++)
                        if (UnityEngine.Input.GetKey((KeyCode)k)) total++;
                    for (int k = (int)KeyCode.Alpha0; k <= (int)KeyCode.Alpha9; k++)
                        if (UnityEngine.Input.GetKey((KeyCode)k)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.Space)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.Return)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.LeftShift)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.RightShift)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.LeftControl)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.RightControl)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.Semicolon)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.Comma)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.Period)) total++;
                    if (UnityEngine.Input.GetKey(KeyCode.Slash)) total++;
                    return total > 0 ? total : 1;
                }
            }

            public bool IsKeyDown(KeyCode key) => UnityEngine.Input.GetKeyDown(key);
            public bool IsKeyHeld(KeyCode key) => UnityEngine.Input.GetKey(key);
        }

        private sealed class GameMutatorImpl : IGameMutator
        {
            public bool TriggerNativeEvent(string eventTypeName, int floor, IReadOnlyDictionary<string, object> properties)
            {
                var game = scnGame.instance;
                if (game == null || string.IsNullOrWhiteSpace(eventTypeName)) return false;
                if (!Enum.TryParse(eventTypeName, false, out LevelEventType type)) return false;
                if (type == LevelEventType.None || type == LevelEventType.AddDecoration) return false;
                try
                {
                    var ev = new LevelEvent(floor, type);
                    var info = ev.info;
                    if (properties != null && info?.propertiesInfo != null)
                    {
                        foreach (var kv in properties)
                        {
                            if (!info.propertiesInfo.TryGetValue(kv.Key, out var pi)) continue;
                            ev[kv.Key] = ParamCoercion.Coerce(pi, kv.Value);
                            if (ev.disabled != null) ev.disabled[kv.Key] = false;
                        }
                    }
                    var conductor = ADOBase.conductor;
                    var floors = ADOBase.lm?.listFloors;
                    if (conductor == null || floors == null || floors.Count == 0) return false;
                    float pitch = conductor.song != null ? conductor.song.pitch : 1f;
                    var effect = scnGame.ApplyEvent(ev, conductor.bpm, pitch, floors);
                    if (effect == null) return false;
                    if (floor >= 0 && floor < floors.Count && floors[floor] != null)
                        floors[floor].plusEffects.Remove(effect);
                    effect.PrepVfx();
                    effect.startTime = conductor.songposition_minusi;
                    effect.StartEffect();
                    return true;
                }
                catch (Exception e)
                {
                    Plugin.Log($"TriggerNativeEvent({eventTypeName}) failed: {e.Message}");
                    return false;
                }
            }

            public bool SetDecorationTransform(
                string tag,
                Vector3? position = null,
                Vector3? rotation = null,
                Vector3? scale = null,
                float? opacity = null,
                bool? visible = null)
            {
                if (string.IsNullOrEmpty(tag)) return false;
                var mgr = scrDecorationManager.instance;
                if (mgr?.taggedDecorations == null || !mgr.taggedDecorations.TryGetValue(tag, out var list) || list == null)
                    return false;
                bool touched = false;
                foreach (var deco in list)
                {
                    if (deco == null) continue;
                    if (position.HasValue) deco.transform.position = position.Value;
                    if (rotation.HasValue) deco.transform.eulerAngles = rotation.Value;
                    if (scale.HasValue) deco.transform.localScale = scale.Value;
                    if (opacity.HasValue) deco.opacity = Mathf.Clamp(opacity.Value * 100f, 0f, 100f);
                    if (visible.HasValue) deco.gameObject.SetActive(visible.Value);
                    touched = true;
                }
                return touched;
            }

            public bool SetDecorationTransformByUid(
                EventUid uid,
                Vector3? position = null,
                Vector3? rotation = null,
                Vector3? scale = null,
                float? opacity = null,
                bool? visible = null)
            {
                if (!uid.IsValid) return false;
                if (!DecorationVisualHostImpl.Instance.TryGetVisual(uid, out var h) || h.Transform == null)
                    return false;
                if (position.HasValue) h.Transform.position = position.Value;
                if (rotation.HasValue) h.Transform.eulerAngles = rotation.Value;
                if (scale.HasValue) h.Transform.localScale = scale.Value;
                var deco = h.GameObject?.GetComponent<scrDecoration>();
                if (opacity.HasValue && deco != null) deco.opacity = Mathf.Clamp(opacity.Value * 100f, 0f, 100f);
                if (visible.HasValue && h.GameObject != null) h.GameObject.SetActive(visible.Value);
                return true;
            }

            public IDisposable CreateHudText(string text, Vector2 normalizedPosition, int fontSize, Color color)
            {
                var root = OverlayHostImpl.Instance.CreateOverlayRoot("hud", "PEV.HudText", 500);
                var txt = root.AddComponent<Text>();
                txt.text = text ?? "";
                txt.fontSize = Mathf.Clamp(fontSize, 8, 200);
                txt.color = color;
                txt.alignment = TextAnchor.MiddleCenter;
                try { txt.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf"); }
                catch { }
                var rt = txt.rectTransform;
                rt.anchorMin = normalizedPosition;
                rt.anchorMax = normalizedPosition;
                rt.sizeDelta = new Vector2(800f, 120f);
                rt.anchoredPosition = Vector2.zero;
                return new DisposableGo(root);
            }

            private sealed class DisposableGo : IDisposable
            {
                private GameObject _go;
                internal DisposableGo(GameObject go) { _go = go; }
                public void Dispose() { if (_go != null) { UnityEngine.Object.Destroy(_go); _go = null; } }
            }
        }
    }
}
