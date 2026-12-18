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

        // A chart FreeRoam temporarily clears gameworld while PlayerControl keeps
        // running. Do not mistake the game's standalone roaming/menu scenes for play.
        internal static bool IsGameplayActive(scrController ctrl)
        {
            if (ctrl == null) return false;
            if (ctrl.gameworld) return true;
            if (ctrl.currentState != States.PlayerControl || ADOBase.isFreeroamScene || ADOBase.isCLS)
                return false;
            var players = ADOBase.playerManager?.players;
            if (players != null)
                foreach (var player in players)
                {
                    var floor = player?.planetarySystem?.chosenPlanet?.currfloor;
                    if (floor != null && (floor.freeroam || floor.freeroamGenerated)) return true;
                }
            return false;
        }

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
            public bool IsPlaying => IsGameplayActive(ADOBase.controller) && !IsPaused;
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
                    var sr = DecorationVisualHostImpl.NativeSprite(deco);
                    Color tint = sr != null ? sr.color : Color.white;
                    int depth = 0;
                    try { depth = deco.sourceLevelEvent != null ? deco.sourceLevelEvent.GetInt("depth") : 0; } catch { }
                    result.Add(new DecorationTransformInfo(
                        tag, uid, tr.position, tr.eulerAngles, tr.localScale, tr.lossyScale,
                        tint, deco.opacity, depth, DecorationVisualHostImpl.IsVisible(deco, sr)));
                }
                return result;
            }
        }

        private sealed class InputQueryImpl : IInputQuery
        {
            public bool AnyKeyDown => UnityEngine.Input.anyKeyDown;

            // Sample Unity's current frame without touching the game's key limiter.
            // Count logical keys (including mouse and any-joystick buttons) once;
            // aliases and the per-device copies of JoystickButtonN are not extra keys.
            private static readonly KeyCode[] Keys = Enum.GetValues(typeof(KeyCode)).Cast<KeyCode>()
                .Where(k => k != KeyCode.None && k < KeyCode.Joystick1Button0).Distinct().ToArray();

            public int PressedKeyCount
            {
                get
                {
                    int total = 0;
                    foreach (var key in Keys)
                        if (UnityEngine.Input.GetKey(key)) total++;
                    return total;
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
                try
                {
                    var conductor = ADOBase.conductor;
                    var floors = ADOBase.lm?.listFloors;
                    if (conductor == null || floors == null ||
                        !ChartCompilerHost.TryCreateAction(floors.Count, floor, eventTypeName, properties,
                            out var ev, out _, immediate: true) || floors[floor] == null) return false;
                    float pitch = conductor.song != null ? conductor.song.pitch : 1f;
                    var effect = scnGame.ApplyEvent(ev, conductor.bpm, pitch, floors);
                    if (effect == null) return false;
                    floors[floor].plusEffects.Remove(effect);
                    effect.PrepVfx();
                    effect.startTime = conductor.songposition_minusi;
                    effect.StartEffect();
                    return true;
                }
                catch (Exception e)
                {
                    Plugin.Log($"TriggerNativeEvent({eventTypeName}) failed: {e.GetType().Name}");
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
                    touched |= ApplyDecoration(deco, position, rotation, scale, opacity, visible);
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
                return ApplyDecoration(h.GameObject.GetComponent<scrDecoration>(), position, rotation, scale, opacity, visible);
            }

            private static bool ApplyDecoration(scrDecoration deco, Vector3? position, Vector3? rotation,
                Vector3? scale, float? opacity, bool? visible)
            {
                if (deco == null || (opacity.HasValue && (float.IsNaN(opacity.Value) || float.IsInfinity(opacity.Value))))
                    return false;
                if (position.HasValue) deco.transform.position = position.Value;
                if (rotation.HasValue) deco.transform.eulerAngles = rotation.Value;
                if (scale.HasValue) deco.transform.localScale = scale.Value;
                // Only the serialized event is in percent. The live setter expects
                // unit alpha and applies it immediately to all native renderers.
                if (opacity.HasValue) deco.SetOpacity(Mathf.Clamp01(opacity.Value));
                if (visible.HasValue) deco.SetVisible(visible.Value);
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
                public void Dispose()
                {
                    var go = _go;
                    _go = null;
                    if (!ReferenceEquals(go, null)) OverlayHostImpl.ReleaseRoot(go);
                }
            }
        }
    }
}
