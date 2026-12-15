using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PEV.Scripting
{
    internal static partial class GameApi
    {
        private sealed class Property
        {
            internal Func<JObject, int, Object> Target;
            internal Func<Object, object> Read;
            internal Action<Object, object> Write;
            internal Func<JToken, object> Parse;
        }

        private static Property Bind<T, V>(Func<JObject, int, T> target, Func<T, V> read,
            Action<T, V> write, Func<JToken, V> parse) where T : Object =>
            new Property { Target = (query, floor) => target(query, floor), Read = obj => read((T)obj),
                Write = (obj, value) => write((T)obj, (V)value), Parse = token => parse(token) };

        private const int MaxActiveNativePerScope = 256;
        private const int MaxDecodeDepth = 16;

        private static scrFloor SelectFloor(JObject q, int floor) => Floor(Index(q, "floor", floor));
        private static scrPlayer SelectPlayer(JObject q, int _) =>
            Players().FirstOrDefault(player => player.playerID == Index(q, "player", 0));
        private static scrDecoration SelectDecoration(JObject q, int _)
        {
            var token = q["id"];
            if (IsMissing(token)) return null;
            if (token.Type != JTokenType.Integer) throw new ArgumentException("id must be an integer");
            long raw = token.Value<long>();
            if (raw < int.MinValue || raw > int.MaxValue) return null;
            int id = (int)raw;
            return Decorations(q).FirstOrDefault(dec => dec.GetInstanceID() == id);
        }
        private static scrCamera SelectCamera(JObject q, int _) => scrCamera.instance;
        private static scrController SelectController(JObject q, int _) => scrController.instance;
        private static scrConductor SelectConductor(JObject q, int _) => scrConductor.instance;
        private static AudioSource SelectSong(JObject q, int _) => scrConductor.instance?.song;

        private static readonly Dictionary<string, Property> Properties = new Dictionary<string, Property>(StringComparer.Ordinal)
        {
            ["floor.marginScale"] = Bind(SelectFloor, f => f.marginScale, (f, v) => f.marginScale = v, t => Number(t, 0, 100)),
            ["floor.radiusScale"] = Bind(SelectFloor, f => f.radiusScale, (f, v) => f.radiusScale = v, t => (float)Number(t, 0, 100)),
            ["floor.tapsNeeded"] = Bind(SelectFloor, f => f.tapsNeeded, (f, v) => f.tapsNeeded = v, t => Integer(t, 1, 1000)),
            ["floor.landable"] = Bind(SelectFloor, f => f.isLandable, (f, v) => f.isLandable = v, Boolean),
            ["floor.hideJudgment"] = Bind(SelectFloor, f => f.hideJudgment, (f, v) => f.hideJudgment = v, Boolean),
            ["floor.auto"] = Bind(SelectFloor, f => f.auto, (f, v) => f.auto = v, Boolean),
            ["player.responsive"] = Bind(SelectPlayer, p => p.responsive, (p, v) => p.responsive = v, Boolean),
            ["gameplay.noFail"] = Bind(SelectController, c => c.noFail, (c, v) => c.noFail = v, Boolean),
            ["gameplay.strictHolds"] = Bind(SelectController, c => c.strictHolds, (c, v) => c.strictHolds = v, Boolean),
            ["camera.offset"] = Bind(SelectCamera, c => c.offset, (c, v) => c.offset = v, Vector),
            ["camera.zoomSize"] = Bind(SelectCamera, c => c.zoomSize, (c, v) => c.zoomSize = v, t => (float)Number(t, .001, 100)),
            ["audio.volume"] = Bind(SelectSong, s => s.volume, (s, v) => s.volume = v, Unit),
            ["audio.muted"] = Bind(SelectSong, s => s.mute, (s, v) => s.mute = v, Boolean),
            ["audio.hitsoundVolume"] = Bind(SelectConductor, c => c.hitSoundVolume, (c, v) => c.hitSoundVolume = v, Unit),
            ["decoration.visible"] = Bind(SelectDecoration, d => d.GetVisible(), (d, v) => d.SetVisible(v), Boolean),
            ["decoration.pivot"] = Bind(SelectDecoration, d => d.pivotPosVec, (d, v) => d.SetPosition(v, d.pivotOffsetVec), Vector),
            ["decoration.scale"] = Bind(SelectDecoration, d => d.scaleVec, (d, v) => d.SetScale(v), Vector),
            ["decoration.rotation"] = Bind(SelectDecoration, d => d.rotAngle, (d, v) => d.SetRotation(v), t => (float)Number(t, -360000, 360000)),
            ["decoration.color"] = Bind(SelectDecoration, d => d.color, (d, v) => d.SetColor(v), ParseColor),
            ["decoration.opacity"] = Bind(SelectDecoration, d => d.opacity, (d, v) => d.SetOpacity(v), Unit)
        };

        private sealed class Override
        {
            internal Object Target;
            internal Property Property;
            internal object Baseline;
            internal object Applied;
            internal readonly Dictionary<string, (double Time, int Order, object Value)> Values =
                new Dictionary<string, (double, int, object)>(StringComparer.Ordinal);

            internal void Apply()
            {
                if (Target == null) return;
                var current = Property.Read(Target);
                if (!Equals(current, Applied)) Baseline = current;
                var value = Values.Count == 0 ? Baseline : Values.OrderBy(item => item.Value.Time)
                    .ThenBy(item => item.Value.Order).ThenBy(item => item.Key, StringComparer.Ordinal).Last().Value.Value;
                if (!Equals(value, current)) Property.Write(Target, value);
                Applied = Property.Read(Target);
            }
        }

        private static readonly Dictionary<(string, int), Override> Overrides = new Dictionary<(string, int), Override>();
        private static readonly Dictionary<string, List<ffxPlusBase>> ActiveNative = new Dictionary<string, List<ffxPlusBase>>(StringComparer.Ordinal);
        private static readonly Queue<(string Scope, long Id, Action Action)> Pending = new Queue<(string, long, Action)>();
        private static long _nextOperation;

        private static readonly string[] Commands =
            { "pause", "resume", "restart", "seekFloor", "killPlayer", "revivePlayer", "checkpoint",
              "addHit", "playHitsound", "cameraPulse", "emitParticles" };

        private static readonly LevelEventType[] NativeEvents =
        {
            LevelEventType.SetHitsound, LevelEventType.SetHoldSound, LevelEventType.CustomBackground,
            LevelEventType.MoveCamera, LevelEventType.Flash, LevelEventType.RecolorTrack, LevelEventType.MoveTrack,
            LevelEventType.MoveDecorations, LevelEventType.SetParticle, LevelEventType.EmitParticle,
            LevelEventType.SetText, LevelEventType.SetObject, LevelEventType.SetDefaultText,
            LevelEventType.SetFilter, LevelEventType.SetFilterAdvanced, LevelEventType.HallOfMirrors,
            LevelEventType.ShakeScreen, LevelEventType.Bloom, LevelEventType.ScreenTile, LevelEventType.ScreenScroll,
            LevelEventType.KillPlayer, LevelEventType.PlaySound, LevelEventType.ScalePlanets, LevelEventType.SetFrameRate
        };

        private static object Change(string method, JObject args, string scope, int floor, double time, int order)
        {
            switch (method)
            {
                case "set":
                    string name = RequireString(args, "property");
                    var binding = GetProperty(name);
                    object requested = binding.Parse(args["value"]);
                    var target = binding.Target(ReadObject(args, "target"), floor);
                    if (target == null) throw new InvalidOperationException("property target is unavailable");
                    var key = (name, target.GetInstanceID());
                    if (!Overrides.TryGetValue(key, out var current) || current.Target != target)
                    {
                        current = new Override { Target = target, Property = binding,
                            Baseline = binding.Read(target), Applied = binding.Read(target) };
                        Overrides[key] = current;
                    }
                    current.Values[scope] = (time, order, requested);
                    current.Apply();
                    return null;
                case "clear":
                    if (IsMissing(args["property"]))
                        ClearOverrides(scope);
                    else
                    {
                        string property = RequireString(args, "property");
                        var obj = GetProperty(property).Target(ReadObject(args, "target"), floor);
                        if (obj != null) ClearOverride(scope, (property, obj.GetInstanceID()));
                    }
                    return null;
                case "command":
                    return Enqueue(scope, ResolveCommand(RequireString(args, "command"), ReadObject(args, "args"), floor));
                case "native":
                    var type = NativeType(RequireString(args, "type"));
                    int index = Index(args, "floor", floor);
                    if (Floor(index) == null) throw new ArgumentException("native event floor is unavailable");
                    var row = DecodeNative(type, ReadObject(args, "values"), index);
                    return Enqueue(scope, () => RunNative(scope, row));
                case "spawnDecoration":
                    string decorationKey = RequireString(args, "key");
                    if (decorationKey.Length > 128) throw new ArgumentException("decoration key is too long");
                    if (TryGetSpawnedDecoration(scope, decorationKey, out int existingDecorationId))
                        return existingDecorationId;
                    var decorationType = DecorationType(RequireString(args, "type"));
                    int decorationFloor = Index(args, "floor", floor);
                    if (Floor(decorationFloor) == null) throw new ArgumentException("decoration floor is unavailable");
                    return SpawnDecoration(scope, decorationKey, DecodeNative(decorationType,
                        ReadObject(args, "values"), decorationFloor));
                case "destroyDecoration":
                    RemoveDecoration((scope, RequireString(args, "key")));
                    return null;
                case "hud":
                    GameHud.Set(scope, order, RequireString(args, "key"), ReadObject(args, "props"));
                    return null;
                case "hudDestroy":
                    GameHud.Remove(scope, RequireString(args, "key"));
                    return null;
                default: throw new ArgumentException("unknown game operation: " + method);
            }
        }

        private static Property GetProperty(string name) => Properties.TryGetValue(name, out var binding) ? binding :
            throw new ArgumentException("unknown game property: " + name);

        private static readonly LevelEventType[] PreparedOnly =
        {
            LevelEventType.SetSpeed, LevelEventType.Twirl, LevelEventType.Checkpoint, LevelEventType.ChangeTrack,
            LevelEventType.ColorTrack, LevelEventType.AnimateTrack, LevelEventType.PositionTrack,
            LevelEventType.SetPlanetRotation, LevelEventType.RepeatEvents, LevelEventType.Hold,
            LevelEventType.SetConditionalEvents, LevelEventType.MultiPlanet, LevelEventType.FreeRoam,
            LevelEventType.FreeRoamTwirl, LevelEventType.FreeRoamRemove, LevelEventType.FreeRoamWarning,
            LevelEventType.Pause, LevelEventType.AutoPlayTiles, LevelEventType.Hide, LevelEventType.ScaleMargin,
            LevelEventType.ScaleRadius, LevelEventType.Multitap, LevelEventType.TileDimensions,
            LevelEventType.SetFloorIcon, LevelEventType.SetInputEvent
        };

        private static LevelEventType NativeType(string name, bool prepare = false)
        {
            foreach (var type in NativeEvents) if (type.ToString() == name) return type;
            if (prepare)
                foreach (var type in PreparedOnly) if (type.ToString() == name) return type;
            throw new ArgumentException("native runtime event is unavailable: " + name);
        }

        private static bool Writable(ADOFAI.PropertyInfo property, bool prepare)
        {
            if (!property.encode || (property.pro && !LevelEvent.enableProEvents)) return false;
            switch (property.name)
            {
                case "floor": case "components": return false;
                case "eventTag": case "angleOffset": return prepare;
                default: return true;
            }
        }

        private static LevelEvent DecodeNative(LevelEventType type, JObject values, int floor, bool prepare = false)
        {
            var row = new LevelEvent(floor, type);
            var data = new Dictionary<string, object> { ["floor"] = floor, ["eventType"] = type.ToString() };
            foreach (var item in values.Properties())
            {
                if (!row.info.propertiesInfo.TryGetValue(item.Name, out var property) || !Writable(property, prepare))
                    throw new ArgumentException("unsupported native property: " + item.Name);
                if (property.type == PropertyType.Float)
                    Number(item.Value, -float.MaxValue, float.MaxValue);
                else if (property.type == PropertyType.Int || property.type == PropertyType.Rating)
                    Integer(item.Value, int.MinValue, int.MaxValue);
                else if (property.type == PropertyType.Vector2 || property.type == PropertyType.FloatPair)
                    Vector(item.Value);
                else if (property.type == PropertyType.Tile)
                    ValidateTile(item.Value);
                else if (property.type == PropertyType.Enum)
                {
                    object option = DecodeValue(item.Value);
                    bool validEnum = false;
                    if (option is string enumName)
                    {
                        validEnum = Enum.IsDefined(property.enumType, enumName);
                    }
                    else if (option is int enumInt)
                    {
                        try
                        {
                            object typed = Convert.ChangeType(enumInt, Enum.GetUnderlyingType(property.enumType));
                            validEnum = Enum.IsDefined(property.enumType, typed);
                        }
                        catch { validEnum = false; }
                    }
                    if (!validEnum) throw new ArgumentException("invalid native option: " + item.Name);
                }
                else if (property.type == PropertyType.Bool && item.Value.Type != JTokenType.Boolean &&
                    !Equals(item.Value.ToString(), "Enabled") && !Equals(item.Value.ToString(), "Disabled"))
                    throw new ArgumentException("invalid native boolean: " + item.Name);
                else if (property.type == PropertyType.File)
                {
                    if (item.Value.Type != JTokenType.String) throw new ArgumentException("native media path must be a string");
                    string path = item.Value.Value<string>();
                    if (path.Length != 0 && PEV.Loading.ChartPackages.ResolveChartAsset(path) == null)
                        throw new ArgumentException("native media must be an existing chart-relative file");
                }
                data[item.Name] = DecodeValue(item.Value);
            }
            // These fields trigger pre-metadata migrations when omitted by an old chart.
            // Generated rows use today's native defaults for the same fields.
            if (type == LevelEventType.AddDecoration && !data.ContainsKey("decorationImage"))
                data["decorationImage"] = row.GetString("decorationImage");
            if ((type == LevelEventType.AddDecoration || type == LevelEventType.AddText) && !data.ContainsKey("parallax"))
            {
                var value = (Vector2)row["parallax"];
                data["parallax"] = new List<object> { value.x, value.y };
            }
            if (type == LevelEventType.CustomBackground && !data.ContainsKey("scalingRatio"))
                data["scalingRatio"] = row.GetFloat("scalingRatio");
            var decoded = new LevelEvent(floor, type);
            var status = decoded.Decode(data);
            if (status != LevelEvent.DecodeResult.Success) throw new InvalidOperationException("native event decode: " + status);
            // The runtime expects non-encoded editor defaults such as AddText.depth.
            // Decode populates serialized fields only, so keep defaults from the native constructor.
            foreach (var item in decoded.GetData()) row.GetData()[item.Key] = item.Value;
            foreach (var item in decoded.disabled) row.disabled[item.Key] = item.Value;
            if (type == LevelEventType.SetFilterAdvanced)
            {
                string filter = row.GetString("filter");
                var filterType = !string.IsNullOrEmpty(filter) && filter.IndexOfAny(new[] { ',', '[', ']', '+', '\\' }) < 0
                    ? Type.GetType(filter + ", Assembly-CSharp-firstpass", false) : null;
                if (filterType == null || filterType.IsAbstract || filterType.IsGenericTypeDefinition ||
                    !typeof(MonoBehaviour).IsAssignableFrom(filterType) ||
                    filterType.GetMethod("OnRenderImage", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                        null, new[] { typeof(RenderTexture), typeof(RenderTexture) }, null) == null)
                    throw new ArgumentException("unknown native image filter");
            }
            return row;
        }

        private static void ValidateTile(JToken token)
        {
            if (!(token is JArray array) || array.Count != 2)
                throw new ArgumentException("expected a [offset, relativeTo] tile tuple");
            Integer(array[0], -1000000, 1000000);
            object rel = DecodeValue(array[1]);
            bool valid = (rel is string s && Enum.IsDefined(typeof(TileRelativeTo), s)) ||
                (rel is int i && Enum.IsDefined(typeof(TileRelativeTo), i));
            if (!valid) throw new ArgumentException("invalid tile relativeTo value");
        }

        private static object DecodeValue(JToken token, int depth = 0)
        {
            if (depth > MaxDecodeDepth) throw new ArgumentException("native event value exceeds nesting limit");
            if (token is JObject obj) return obj.Properties().ToDictionary(item => item.Name, item => DecodeValue(item.Value, depth + 1));
            if (token is JArray array) return array.Select(item => DecodeValue(item, depth + 1)).ToList();
            switch (token.Type)
            {
                case JTokenType.Integer:
                    long raw = token.Value<long>();
                    if (raw < int.MinValue || raw > int.MaxValue)
                        throw new ArgumentException("native integer value out of range");
                    return (int)raw;
                case JTokenType.Float: return (float)Number(token, -float.MaxValue, float.MaxValue);
                case JTokenType.String: return token.Value<string>();
                case JTokenType.Boolean: return token.Value<bool>();
                case JTokenType.Null: return null;
                default: throw new ArgumentException("invalid native event value");
            }
        }

        private static void RunNative(string scope, LevelEvent row)
        {
            var floor = Floor(row.floor);
            var conductor = scrConductor.instance;
            if (floor == null || conductor == null || conductor.song == null)
                throw new InvalidOperationException("native event target is no longer available");
            if (ActiveNative.TryGetValue(scope, out var existing))
            {
                existing.RemoveAll(item => item == null);
                if (existing.Count >= MaxActiveNativePerScope)
                    throw new InvalidOperationException("native effect limit reached for this event instance");
            }
            var previouslyAttached = new HashSet<ffxPlusBase>(floor.GetComponents<ffxPlusBase>());
            try
            {
                var effect = scnGame.ApplyEvent(row, conductor.bpm, conductor.song.pitch, Floors);
                if (effect == null) throw new InvalidOperationException("the game did not create the native event");
                floor.plusEffects.Remove(effect);
                if (!ActiveNative.TryGetValue(scope, out var effects))
                    ActiveNative[scope] = effects = new List<ffxPlusBase>();
                effect.PrepVfx();
                effect.startTime = GameSignals.SongTime();
                effect.StartEffect();
                effects.Add(effect);
            }
            catch
            {
                foreach (var effect in floor.GetComponents<ffxPlusBase>())
                    if (!previouslyAttached.Contains(effect))
                    {
                        floor.plusEffects.Remove(effect);
                        DisposeNative(effect);
                    }
                throw;
            }
        }

        private static Action ResolveCommand(string name, JObject args, int eventFloor)
        {
            var controller = scrController.instance;
            if (controller == null) throw new InvalidOperationException("game controller is unavailable");
            switch (name)
            {
                case "pause": return () => { var c = scrController.instance; if (c != null && !c.paused) c.TogglePauseGame(); };
                case "resume": return () => { var c = scrController.instance; if (c != null && c.paused) c.TogglePauseGame(); };
                case "restart":
                    bool beginning = !IsMissing(args["beginning"]) && Boolean(args["beginning"]);
                    return () => { var c = scrController.instance; if (c != null) c.Restart(beginning); };
                case "seekFloor":
                    int destination = Index(args, "floor", eventFloor);
                    if (Floor(destination) == null) throw new ArgumentException("destination floor is unavailable");
                    return () => { var c = scrController.instance; if (c != null && Floor(destination) != null) c.Scrub(destination, true); };
                case "killPlayer":
                    var victim = SelectPlayer(args, eventFloor) ?? throw new ArgumentException("player is unavailable");
                    return () => { if (victim != null && victim.alive) victim.Die(); };
                case "revivePlayer":
                    var player = SelectPlayer(args, eventFloor) ?? throw new ArgumentException("player is unavailable");
                    int reviveFloor = Index(args, "floor", eventFloor);
                    if (Floor(reviveFloor) == null) throw new ArgumentException("revive floor is unavailable");
                    return () => { if (player != null && !player.alive && Floor(reviveFloor) != null) player.Revive(reviveFloor); };
                case "checkpoint":
                    int checkpoint = Index(args, "floor", eventFloor);
                    if (Floor(checkpoint) == null) throw new ArgumentException("checkpoint floor is unavailable");
                    return () =>
                    {
                        var c = scrController.instance;
                        if (c == null || Floor(checkpoint) == null) return;
                        GCS.checkpointNum = checkpoint;
                        ADOBase.playerManager?.mistakesManager?.MarkCheckpoint(checkpoint - c.currentSeqID);
                    };
                case "addHit":
                    var scorer = SelectPlayer(args, eventFloor) ?? throw new ArgumentException("player is unavailable");
                    string margin = RequireString(args, "margin");
                    if (!GameSignals.TryMargin(margin, out var hit))
                        throw new ArgumentException("unknown hit margin");
                    return () => { if (scorer != null && scorer.marginTracker != null) scorer.marginTracker.AddHit(hit); };
                case "playHitsound":
                    var conductor = scrConductor.instance;
                    if (conductor == null) throw new InvalidOperationException("conductor is unavailable");
                    string sound = RequireString(args, "sound");
                    if (!Enum.TryParse(sound, out HitSound nativeSound) || nativeSound.ToString() != sound)
                        throw new ArgumentException("unknown native hitsound");
                    float volume = IsMissing(args["volume"]) ? 1f : Unit(args["volume"]);
                    return () =>
                    {
                        var liveConductor = scrConductor.instance;
                        if (liveConductor != null && nativeSound != HitSound.None)
                            AudioManager.Play("snd" + nativeSound, AudioSettings.dspTime, liveConductor.hitSoundGroup, volume);
                    };
                case "cameraPulse": return () => scrCamera.instance?.Pulse();
                case "emitParticles":
                    var target = SelectDecoration(args, eventFloor);
                    var particles = target != null ? target.GetComponentInChildren<ParticleSystem>() : null;
                    if (particles == null) throw new ArgumentException("decoration has no particle system");
                    int count = Index(args, "count", 1, 65536);
                    return () => { if (particles != null) particles.Emit(count); };
                default: throw new ArgumentException("unknown game command: " + name);
            }
        }

        private static long Enqueue(string scope, Action action)
        {
            if (Pending.Count >= MaxPending) throw new InvalidOperationException("game operation queue is full");
            long id = ++_nextOperation;
            Pending.Enqueue((scope, id, action));
            return id;
        }

        internal static void Tick()
        {
            if (!RuntimeHost.GameApiActive) return;
            foreach (var key in Overrides.Keys.ToArray())
            {
                var item = Overrides[key];
                if (item.Target == null) { Overrides.Remove(key); continue; }
                try { item.Apply(); }
                catch (Exception e)
                {
                    Overrides.Remove(key);
                    PEV.Core.Plugin.Log("game property update failed: " + e.Message);
                }
            }
            int count = Pending.Count;
            for (int i = 0; i < count && Pending.Count > 0 && RuntimeHost.GameApiActive; i++)
            {
                var item = Pending.Dequeue();
                if (!RuntimeHost.IsGameScopeActive(item.Scope)) continue;
                string error = null;
                try { item.Action(); }
                catch (Exception e)
                {
                    error = e.Message;
                    PEV.Core.Plugin.Log(item.Scope + ": native game command failed: " + error);
                }
                GameSignals.Publish("operation", new { id = item.Id, ok = error == null, error }, item.Scope);
            }
        }

        private static void ClearOverride(string scope, (string, int) key)
        {
            if (!Overrides.TryGetValue(key, out var item) || !item.Values.Remove(scope)) return;
            if (item.Values.Count == 0) Overrides.Remove(key);
            try { item.Apply(); }
            catch (Exception e) { PEV.Core.Plugin.Log(scope + ": game property restore failed: " + e.Message); }
        }

        private static void ClearOverrides(string scope)
        {
            foreach (var key in Overrides.Keys.ToArray()) ClearOverride(scope, key);
        }

        internal static void DestroyScope(string scope)
        {
            if (string.IsNullOrEmpty(scope)) return;
            try { RemovePending(scope); } catch { }
            try { ClearOverrides(scope); } catch { }
            try
            {
                if (ActiveNative.TryGetValue(scope, out var effects))
                {
                    ActiveNative.Remove(scope);
                    foreach (var effect in effects) DisposeNative(effect);
                }
            }
            catch { }
            try { GameHud.RemoveScope(scope); } catch { }
            try { DestroyDecorations(scope); } catch { }
        }

        internal static void DestroyAll()
        {
            Pending.Clear();
            foreach (var key in Overrides.Keys.ToArray())
            {
                var item = Overrides[key];
                Overrides.Remove(key);
                item.Values.Clear();
                try { item.Apply(); } catch { }
            }
            foreach (var effects in ActiveNative.Values.ToArray())
                foreach (var effect in effects) DisposeNative(effect);
            ActiveNative.Clear();
            try { GameHud.ClearAll(); } catch { }
            try { DestroyAllDecorations(); } catch { }
        }

        private static void RemovePending(string scope)
        {
            if (Pending.Count == 0) return;
            int remaining = Pending.Count;
            for (int i = 0; i < remaining; i++)
            {
                var item = Pending.Dequeue();
                if (!string.Equals(item.Scope, scope, StringComparison.Ordinal))
                    Pending.Enqueue(item);
            }
        }

        internal static void ClearPending() => Pending.Clear();

        private static void DisposeNative(ffxPlusBase effect)
        {
            if (effect == null) return;
            try { effect.Kill(); }
            catch (Exception e) { PEV.Core.Plugin.Log("game effect cleanup failed: " + e.Message); }
            Object.Destroy(effect);
        }

        private static double Number(JToken token, double min, double max)
        {
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float))
                throw new ArgumentException("expected a number");
            double value = token.Value<double>();
            if (!Finite(value).HasValue || value < min || value > max)
                throw new ArgumentException($"number must be between {min} and {max}");
            return value;
        }

        private static int Integer(JToken token, int min, int max) => token?.Type == JTokenType.Integer
            ? (int)Number(token, min, max) : throw new ArgumentException("expected an integer");
        private static float Unit(JToken token) => (float)Number(token, 0, 1);
        private static bool Boolean(JToken token) => token?.Type == JTokenType.Boolean
            ? token.Value<bool>() : throw new ArgumentException("expected a boolean");
        private static Vector2 Vector(JToken token) => token is JArray array && array.Count == 2
            ? new Vector2((float)Number(array[0], -1000000, 1000000), (float)Number(array[1], -1000000, 1000000))
            : throw new ArgumentException("expected a two-component vector");
        private static Color ParseColor(JToken token) => token?.Type == JTokenType.String &&
            ColorUtility.TryParseHtmlString("#" + token.Value<string>().TrimStart('#'), out var color)
            ? color : throw new ArgumentException("expected an RGB or RGBA hex color");
    }
}
