using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PEV.Scripting
{
    /// <summary>Versioned, plain-data access to the chart's running game systems.</summary>
    internal static partial class GameApi
    {
        private const int MaxPending = 1024;
        private static readonly string[] Domains =
            { "level", "angles", "floor", "floors", "events", "players", "planets", "input",
              "decorations", "camera", "audio", "score", "gameplay", "nativeEvent" };

        internal static string Call(string method, string json, string scope, int floor, double eventTime,
            int eventOrder, bool runtime, LevelData compileLevel = null, List<scrFloor> compileFloors = null)
        {
            try
            {
                var args = JsonBoundary.ParseObject(json);
                object result;
                switch (method)
                {
                    case "describe":
                        result = new { apiVersion = 3, domains = Domains, properties = Properties.Keys.ToArray(),
                            commands = Commands, nativeEvents = NativeEvents.Select(item => item.ToString()).ToArray(),
                            prepareEvents = NativeEvents.Concat(PreparedOnly).Select(item => item.ToString()).ToArray(),
                            decorationEvents = DecorationEvents.Select(item => item.ToString()).ToArray(),
                            signals = GameSignals.Names, callbacks = new[] { "onGameEvent", "onInput", "onJudgment", "onScore" },
                            judgmentMargins = GameSignals.Margins,
                            limits = new { prepareRows = MaxPreparedRows, chartRows = MaxPreparedRowsPerChart,
                                repeats = MaxRepeats, pendingOperations = MaxPending, pageSize = 1024 } };
                        break;
                    case "read":
                        result = Read(RequireString(args, "domain"), ReadObject(args, "query"), floor, compileLevel, compileFloors);
                        break;
                    default:
                        if (!runtime || !RuntimeHost.GameApiActive)
                            throw new InvalidOperationException("game changes require a running event in the loaded chart");
                        result = Change(method, args, scope, floor, eventTime, eventOrder);
                        break;
                }
                return JsonBoundary.Serialize(new { ok = true, value = result, error = (string)null });
            }
            catch (Exception e)
            {
                if (!(e is ArgumentException) && !(e is InvalidOperationException))
                    Core.Plugin.Log("[game] " + method + ": " + e);
                return JsonBoundary.Serialize(new { ok = false, value = (object)null, error = e.Message });
            }
        }

        private static LevelData Level => ADOBase.editor != null ? ADOBase.editor.levelData : ADOBase.customLevel?.levelData;
        private static List<scrFloor> Floors => ADOBase.lm?.listFloors;

        private static object Read(string domain, JObject q, int eventFloor, LevelData compileLevel, List<scrFloor> compileFloors)
        {
            var ctrl = scrController.instance;
            var conductor = scrConductor.instance;
            var level = compileLevel ?? Level;
            var floors = compileFloors ?? Floors;
            switch (domain)
            {
                case "level":
                    return level == null ? null : new
                    {
                        floorCount = floors?.Count ?? 0,
                        eventCount = level.levelEvents?.Count ?? 0,
                        decorationCount = level.decorations?.Count ?? 0,
                        level.bpm, level.pitch, level.offset,
                        level.pathData,
                        settings = (level.settings ?? Enumerable.Empty<LevelEvent>())
                            .Where(row => row != null).Select(row => row.Encode(true)).ToArray()
                    };
                case "angles":
                    return level?.angleData?.Skip(Index(q, "start", 0)).Take(Count(q)).ToArray() ?? Array.Empty<float>();
                case "floor":
                    return FloorSnapshot(Floor(Index(q, "floor", eventFloor), floors));
                case "floors":
                    return (floors ?? Enumerable.Empty<scrFloor>()).Skip(Index(q, "start", 0))
                        .Take(Count(q)).Select(FloorSnapshot).ToArray();
                case "events":
                    int? atFloor = IsMissing(q["floor"]) ? (int?)null : Index(q, "floor", eventFloor);
                    return (level?.levelEvents ?? Enumerable.Empty<LevelEvent>())
                        .Where(row => row != null && (!atFloor.HasValue || row.floor == atFloor))
                        .Skip(Index(q, "start", 0)).Take(Count(q)).Select(row => row.Encode()).ToArray();
                case "players":
                    return Players().Select(PlayerSnapshot).ToArray();
                case "planets":
                    int? targetPlayer = IsMissing(q["player"]) ? (int?)null : Index(q, "player", 0);
                    return Players().Where(player => !targetPlayer.HasValue || player.playerID == targetPlayer.Value)
                        .SelectMany(player => player.planetarySystem?.planetList?
                            .Where(planet => planet != null && !planet.dummyPlanets && !planet.toDelete)
                            .Select(planet => PlanetSnapshot(player, planet)) ?? Enumerable.Empty<object>()).ToArray();
                case "input":
                    if (!IsMissing(q["key"]))
                    {
                        string keyName = RequireString(q, "key");
                        if (!Enum.TryParse(keyName, out KeyCode key) || key == KeyCode.None || key.ToString() != keyName)
                            throw new ArgumentException("unknown Unity key name");
                        return new { pressed = key.WentDown(), released = key.WentUp(), held = key.IsDown() };
                    }
                    var pressed = new List<AnyKeyCode>();
                    var held = new List<AnyKeyCode>();
                    RDInput.GetMainPressKeys(pressed);
                    RDInput.GetMainHeldKeys(held);
                    return new { pressed = pressed.Select(key => key.ToString()).ToArray(),
                        held = held.Select(key => key.ToString()).ToArray() };
                case "decorations":
                    return Decorations(q).Skip(Index(q, "start", 0)).Take(Count(q)).Select(DecorationSnapshot).ToArray();
                case "camera":
                    var camera = GameCamera.Current;
                    var gameCamera = scrCamera.instance;
                    return camera == null ? null : new
                    {
                        position = Vec(camera.transform.position), rotation = Vec(camera.transform.eulerAngles),
                        camera.orthographic, camera.orthographicSize, camera.aspect,
                        zoomSize = gameCamera?.zoomSize, offset = gameCamera == null ? null : Vec(gameCamera.offset),
                        viewport = new[] { camera.rect.x, camera.rect.y, camera.rect.width, camera.rect.height }
                    };
                case "audio":
                    var song = conductor?.song;
                    return conductor == null ? null : new
                    {
                        time = Finite(conductor.songposition_minusi), beat = conductor.beatNumber, bar = conductor.barNumber,
                        bpm = Finite(conductor.bpm), playing = song != null && song.isPlaying,
                        pitch = song?.pitch, volume = song?.volume, muted = song?.mute,
                        hitsound = conductor.hitSound.ToString(), hitsoundVolume = conductor.hitSoundVolume,
                        duration = song?.clip?.length
                    };
                case "score":
                    var score = ADOBase.playerManager?.mistakesManager;
                    var trackers = scrMistakesManager.marginTrackers;
                    return score == null ? null : new
                    {
                        score.percentAcc, score.percentXAcc, score.maxPossibleXAcc, score.percentComplete,
                        players = (trackers ?? Array.Empty<scrMarginTracker>()).Select((tracker, player) => tracker == null
                            ? (object)null
                            : new
                            {
                                player,
                                tracker.percentAcc, tracker.percentXAcc, tracker.percentComplete,
                                deaths = tracker.GetDeaths(),
                                hits = (tracker.hitMargins ?? Enumerable.Empty<HitMargin>()).GroupBy(m => m.ToString())
                                    .ToDictionary(group => group.Key, group => group.Count())
                            }).Where(entry => entry != null).ToArray()
                    };
                case "gameplay":
                    return ctrl == null ? null : new
                    {
                        floor = ctrl.currentSeqID, state = ctrl.currentState.ToString(), ctrl.paused,
                        practice = GCS.practiceMode, autoplay = RDC.auto, difficulty = GCS.difficulty.ToString(),
                        editor = ADOBase.isLevelEditor, ctrl.gameworld, ctrl.noFail, ctrl.strictHolds,
                        checkpoint = GCS.checkpointNum
                    };
                case "nativeEvent":
                    string nativeName = RequireString(q, "type");
                    var type = DecorationEvents.FirstOrDefault(item => item.ToString() == nativeName);
                    if (type == LevelEventType.None) type = NativeType(nativeName, prepare: true);
                    var definition = new LevelEvent(eventFloor < 0 ? 0 : eventFloor, type);
                    bool runtime = NativeEvents.Contains(type) || DecorationEvents.Contains(type);
                    bool prepare = !DecorationEvents.Contains(type);
                    var fields = definition.info.propertiesInfo;
                    var properties = fields.Where(pair => Writable(pair.Value, prepare)).Select(pair => pair.Key).ToArray();
                    var defaults = definition.Encode(true).Where(pair => properties.Contains(pair.Key))
                        .ToDictionary(pair => pair.Key, pair => pair.Value);
                    return new { type = type.ToString(), defaults, properties,
                        runtimeProperties = runtime ? properties.Where(name => Writable(fields[name], false)).ToArray() : Array.Empty<string>(),
                        prepareProperties = prepare ? properties : Array.Empty<string>() };
                default: throw new ArgumentException("unknown game data domain: " + domain);
            }
        }

        private static object FloorSnapshot(scrFloor floor) => floor == null ? null : new
        {
            floor = floor.seqID, previous = (int?)floor.prevfloor?.seqID, next = (int?)floor.nextfloor?.seqID,
            time = Finite(floor.entryTime), beat = Finite(floor.entryBeat), speed = Finite(floor.speed),
            entryAngle = Finite(floor.entryangle), exitAngle = Finite(floor.exitangle), position = Vec(floor.transform.position),
            startPosition = Vec(floor.startPos), rotation = Vec(floor.transform.eulerAngles), scale = Vec(floor.transform.localScale),
            floor.isCCW, floor.midSpin, floor.holdLength, floor.freeroam, floor.tapsNeeded, floor.tapsSoFar,
            floor.marginScale, floor.radiusScale, floor.auto, floor.isLandable, floor.hideJudgment, floor.isSafe
        };

        private static IEnumerable<scrPlayer> Players() =>
            ADOBase.playerManager?.players?.Where(player => player != null) ?? Enumerable.Empty<scrPlayer>();

        private static object PlayerSnapshot(scrPlayer player) => new
        {
            player = player.playerID, player.alive, player.responsive, player.auto, player.holding,
            player.invincible, player.tapsOnThisFloor, player.keyTotal,
            floor = player.planetarySystem?.chosenPlanet?.currfloor?.seqID
        };

        private static object PlanetSnapshot(scrPlayer player, scrPlanet planet)
        {
            var position = planet.transform.position;
            var camera = GameCamera.Current;
            return new { player = player.playerID, planet = planet.planetIndex,
                floor = planet.currfloor?.seqID, chosen = planet.isChosen, planet.isRed, planet.isExtra, planet.dead,
                planet.hittable, angle = Finite(planet.angle), exitAngle = Finite(planet.targetExitAngle),
                position = Vec(position), viewport = camera == null ? null : Vec(camera.WorldToViewportPoint(position)) };
        }

        private static IEnumerable<scrDecoration> Decorations(JObject q)
        {
            var manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null) return Enumerable.Empty<scrDecoration>();
            if (IsMissing(q["tag"])) return manager.allDecorations.Where(item => item != null);
            var tags = RequireString(q, "tag").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            return manager.GetTaggedDecorations(tags).Where(item => item != null);
        }

        private static object DecorationSnapshot(scrDecoration decoration)
        {
            var row = decoration.sourceLevelEvent;
            return new { id = decoration.GetInstanceID(), floor = row?.floor, type = row?.eventType.ToString(),
                tag = row?.GetString("tag"), depth = row?.GetInt("depth"), visible = decoration.GetVisible(),
                position = Vec(decoration.transform.position), pivot = Vec(decoration.pivotPosVec),
                scale = Vec(decoration.scaleVec), rotation = decoration.rotAngle,
                color = new[] { decoration.color.r, decoration.color.g, decoration.color.b, decoration.color.a },
                opacity = decoration.opacity };
        }

        private static scrFloor Floor(int index) => Floor(index, Floors);

        private static scrFloor Floor(int index, List<scrFloor> floors) =>
            floors != null && index >= 0 && index < floors.Count ? floors[index] : null;

        private static bool IsMissing(JToken token) => token == null || token.Type == JTokenType.Null;

        private static int Count(JObject obj) => Index(obj, "count", 128, 1024);
        private static int Index(JObject obj, string name, int fallback, int max = int.MaxValue)
        {
            if (IsMissing(obj[name])) return fallback;
            if (obj[name].Type != JTokenType.Integer || obj.Value<long>(name) < 0 || obj.Value<long>(name) > max)
                throw new ArgumentException(name + " must be an integer from 0 to " + max);
            return obj.Value<int>(name);
        }

        private static string RequireString(JObject obj, string name)
        {
            if (obj[name]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(obj.Value<string>(name)))
                throw new ArgumentException(name + " must be a nonempty string");
            return obj.Value<string>(name);
        }

        private static JObject ReadObject(JObject obj, string name)
        {
            if (obj[name] == null || obj[name].Type == JTokenType.Null) return new JObject();
            return obj[name] as JObject ?? throw new ArgumentException(name + " must be an object");
        }

        private static double? Finite(double number) => double.IsNaN(number) || double.IsInfinity(number) ? (double?)null : number;
        private static double?[] Vec(Vector3 value) => new[] { Finite(value.x), Finite(value.y), Finite(value.z) };
        private static double?[] Vec(Vector2 value) => new[] { Finite(value.x), Finite(value.y) };
    }
}
