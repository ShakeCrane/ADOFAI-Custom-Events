using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Scripting;
using UnityEngine;

namespace PEV.Scripting
{
    /// <summary>
    /// One isolated JS engine per event instance.
    ///
    /// Isolation is a property, not a word: a shared engine would let one script poison
    /// another through prototype mutation and global leakage. Engines are created once
    /// per instance at level load, never per frame.
    ///
    /// No CLR objects cross the boundary. Everything the script sees arrives as JSON
    /// parsed inside JS, and everything it asks for comes back as a function call with
    /// a JSON string. That keeps Interop.Enabled = false meaning what it says.
    /// </summary>
    public class ScriptHost : IDisposable
    {
        private const string Bootstrap = @"
(function(__hostFx, __allowLegacyFieldState) {
  function __copyWithKey(key, o) {
    var a = Object.assign({}, o || {});
    a.key = key;
    return a;
  }
  var api = {
    flash: function (o) { return JSON.parse(__hostFx('flash', JSON.stringify(o || {}))); },
    shake: function (o) { return JSON.parse(__hostFx('shake', JSON.stringify(o || {}))); },
    create: function (key, o) { return JSON.parse(__hostFx('create', JSON.stringify(__copyWithKey(key, o)))); },
    set: function (key, o) { return JSON.parse(__hostFx('set', JSON.stringify(__copyWithKey(key, o)))); },
    destroy: function (key) { return JSON.parse(__hostFx('destroy', JSON.stringify({ key: key }))); },
    field: function (key, o) { return JSON.parse(__hostFx('field', JSON.stringify(__copyWithKey(key, o)))); },
    fieldDestroy: function (key) { return JSON.parse(__hostFx('fielddestroy', JSON.stringify({ key: key }))); },
    fieldMove: function (o) { return JSON.parse(__hostFx('fieldmove', JSON.stringify(o || {}))); },
    tagValue: function (o) { return JSON.parse(__hostFx('tagvalue', JSON.stringify(o || {}))); },
    video: function (key, o) { return JSON.parse(__hostFx('video', JSON.stringify(__copyWithKey(key, o)))); },
    videoDestroy: function (key) { return JSON.parse(__hostFx('videodestroy', JSON.stringify({ key: key }))); },
    screen: function (o) { return JSON.parse(__hostFx('screen', JSON.stringify({ __payload: JSON.stringify(o || {}) }))); },
    screenClear: function () { return JSON.parse(__hostFx('screenclear', JSON.stringify({}))); }
  };
  if (__allowLegacyFieldState) {
    api.fieldState = function (o) { return JSON.parse(__hostFx('fieldstate', JSON.stringify(o || {}))); };
  }
  return api;
})";

        private Engine _engine;
        private JsValue _instance;
        private JsValue _updateFn;
        private JsValue _disposeFn;
        private JsValue _context;
        private JsValue _invokeCallback;
        private JsValue _hostGameFn;
        private JsValue _signalFn;
        private JsValue _inputFn;
        private JsValue _judgmentFn;
        private JsValue _scoreFn;
        private bool _readOnlyCallback;
        private bool _initialized;
        private bool _runtime;

        public bool Faulted { get; private set; }

        /// <summary>Set from the P4 harness to log what each instance actually receives.</summary>
        public static bool LogInit;

        private int _setLogs;
        public string LastError { get; private set; }
        public double LastUpdateMs { get; private set; }
        public long UpdateCalls { get; private set; }

        private string _debugName;
        private PEV.Model.EventManifest _manifest;
        private ADOFAI.LevelEvent _decoration;

        /// <summary>
        /// Tile this instance belongs to, injected into every host call so the field
        /// renderer can resolve relativeTo=Tile without the script repeating it.
        /// </summary>
        private int _floorSeq = -1;
        private double _eventTime;
        private int _eventOrder;
        private ADOFAI.LevelData _compileLevel;
        private List<scrFloor> _compileFloors;

        public static ScriptHost Create(string source, string debugName, out string error,
            PEV.Model.EventManifest manifest = null, ADOFAI.LevelEvent decoration = null, bool runtime = false,
            bool prepare = false)
        {
            error = null;
            var host = new ScriptHost { _debugName = debugName, _manifest = manifest, _decoration = decoration,
                _runtime = runtime, _readOnlyCallback = prepare };
            try
            {
                host._engine = new Engine(options =>
                {
                    // MaxStatements is the real guard on runaway scripts, and it is exact.
                    //
                    // The wall-clock backstop must be generous, because Jint measures it
                    // across the whole Evaluate call including our own host delegates: a
                    // field texture build inside fx.field counts as script time. At 50ms a
                    // single first-frame texture build faulted two of three instances.
                    options.TimeoutInterval(TimeSpan.FromMilliseconds(2000));
                    options.MaxStatements(200000);
                    options.LimitMemory(32 * 1024 * 1024);
                    options.MaxArraySize(65536);
                    options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(200));

                    options.LimitRecursion(64);
                    options.Strict();

                    options.Interop.Enabled = false;
                    options.Interop.AllowWrite = false;
                    options.Host.StringCompilationAllowed = false;

                    // Stack overflow inside a script kills the process; this guard is not optional.
                    options.Constraints.StackOverflowGuard = true;
                });

                host._engine.SetValue("__hostFx", new Func<string, string, string>(host.OnHostFx));
                var hostFx = host._engine.GetValue("__hostFx");
                host._engine.Execute("delete globalThis.__hostFx;");
                bool allowLegacyFieldState = manifest != null && manifest.ApiVersion <= 2;
                var fxObject = host._engine.Invoke(host._engine.Evaluate(Bootstrap), hostFx, allowLegacyFieldState);
                host._engine.SetValue("fx", fxObject);
                host._engine.SetValue("__pevReady", true);

                // Compile the adapter once per engine, including for synchronous judgment calls.
                host._invokeCallback = host._engine.Evaluate(
                    "(function(fn, self, ctx, stateJson, arg) {" +
                    "var state = JSON.parse(stateJson); if(state.settings) Object.freeze(state.settings);" +
                    "Object.keys(state).forEach(function(k){ ctx[k] = state[k]; });" +
                    "return fn.call(self, typeof arg === 'string' ? JSON.parse(arg) : arg); })");
                if (host.HasGameApi)
                {
                    host._engine.SetValue("__hostGame", new Func<string, string, string>(host.OnHostGame));
                    host._hostGameFn = host._engine.GetValue("__hostGame");
                    host._engine.Execute("delete globalThis.__hostGame;");
                }
                host._engine.Execute(source);
                return host;
            }
            catch (Exception e)
            {
                error = Describe(e, debugName);
                host.Dispose();
                return null;
            }
        }

        private bool HasGameApi => _manifest?.ApiVersion >= 3;
        internal bool HasGameSignal => IsCallable(_signalFn);
        internal bool HasInputFilter => IsCallable(_inputFn);
        internal bool HasJudgment => IsCallable(_judgmentFn);
        internal bool HasScore => IsCallable(_scoreFn);
#if PEV_DIAGNOSTICS
        internal string ReadGameProbe() => _engine?.Evaluate("JSON.stringify(gameProbe)").AsString();
#endif

        private bool IsCallable(JsValue fn) => !Faulted && _engine != null && fn != null && fn.IsCallable();

        internal string PrepareChart(EventContext context, IDictionary<string, object> parameters,
            ADOFAI.LevelData level, List<scrFloor> floors)
        {
            _compileLevel = level;
            _compileFloors = floors;
            _floorSeq = context.FloorSeq;
            _engine.SetValue("__ctx", context.ToStateJson());
            _engine.SetValue("__params", JsonBoundary.Serialize(SanitizeParams(parameters)));
            var ctx = _engine.Evaluate("(function(c){if(c.settings)Object.freeze(c.settings);return c;})(JSON.parse(__ctx))");
            _engine.Invoke(_engine.Evaluate(AttachGameApi), ctx, _hostGameFn);
            var call = _engine.Evaluate(
                "(function(c){if(typeof prepareChart!=='function')throw Error('missing prepareChart(ctx, params)');" +
                "return JSON.stringify(prepareChart(c,JSON.parse(__params)));})");
            var result = _engine.Invoke(call, ctx);
            return result.IsUndefined() ? null : result.AsString();
        }

        private string OnHostGame(string name, string json) =>
            GameApi.Call(name, json, _debugName, _floorSeq, _eventTime, _eventOrder,
                _runtime && !_readOnlyCallback && _context != null && _context.IsObject(), _compileLevel, _compileFloors);

        private const string AttachGameApi = @"
(function(c, call){
  function send(name, args) { return JSON.parse(call(name, JSON.stringify(args))); }
  Object.defineProperty(c, 'game', { value: Object.freeze({
    describe: function(){ return send('describe', {}); },
    read: function(domain, query){ return send('read', { domain: domain, query: query }); },
    set: function(property, target, value){ return send('set', { property: property, target: target, value: value }); },
    clear: function(property, target){ return send('clear', { property: property, target: target }); },
    command: function(command, args){ return send('command', { command: command, args: args }); },
    native: function(type, values, floor){ return send('native', { type: type, values: values, floor: floor }); },
    spawnDecoration: function(key, type, values, floor){
      return send('spawnDecoration', { key: key, type: type, values: values, floor: floor });
    },
    destroyDecoration: function(key){ return send('destroyDecoration', { key: key }); },
    hud: function(key, props){ return send('hud', { key: key, props: props }); },
    hudDestroy: function(key){ return send('hudDestroy', { key: key }); }
  }), enumerable: true });
})";

        internal void NotifyGameEvent(string payload, string state) => InvokeGameCallback(_signalFn, payload, state, false);
        internal bool? FilterInput(string payload, string state)
        {
            var answer = InvokeGameCallback(_inputFn, payload, state, true);
            return answer.IsBoolean() ? (bool?)answer.AsBoolean() : null;
        }

        internal string FilterMargin(bool score, string payload, string state)
        {
            var answer = InvokeGameCallback(score ? _scoreFn : _judgmentFn, payload, state, true);
            return answer.IsString() ? answer.AsString() : null;
        }

        private JsValue InvokeGameCallback(JsValue fn, string payload, string state, bool readOnly)
        {
            if (!IsCallable(fn)) return JsValue.Undefined;
            bool wasReadOnly = _readOnlyCallback;
            try
            {
                _readOnlyCallback = readOnly;
                return _engine.Invoke(_invokeCallback, fn, _instance, _context, state, payload);
            }
            catch (Exception e)
            {
                Faulted = true;
                LastError = Describe(e, _debugName);
                return JsValue.Undefined;
            }
            finally { _readOnlyCallback = wasReadOnly; }
        }

        /// <summary>Host-side effect dispatch. Only whitelisted names reach the game.</summary>
        private string OnHostFx(string name, string argsJson)
        {
            if (_readOnlyCallback) return "{\"ok\":false,\"error\":\"effects are unavailable inside read-only callbacks\"}";
            if (!_initialized) return "{\"ok\":false,\"error\":\"effects are unavailable before initialization\"}";
            try
            {
                if (LogInit && name == "set" && _setLogs < 2)
                {
                    _setLogs++;
                    PEV.Core.Plugin.Log($"fx.set args from {_debugName}: {argsJson}");
                }

                var args = string.IsNullOrEmpty(argsJson)
                    ? new Dictionary<string, object>()
                    : JsonBoundary.DeserializeDictionary(argsJson)
                      ?? new Dictionary<string, object>();

                // A script's key is only unique within its own instance. Stamping the
                // instance identity here means two fields on the same floor cannot collide,
                // and no script has to invent globally unique keys.
                args["__instance"] = _debugName ?? "";
                args["__manifest"] = _manifest;
                args["__event"] = _decoration;
                args["__floor"] = _floorSeq;
                args["__eventTime"] = _eventTime;
                args["__eventOrder"] = _eventOrder;

                bool ok = GameBridge.TryPlayNative(name, args, out string error);

                var reply = new Dictionary<string, object>
                {
                    { "ok", ok },
                    { "error", error }
                };

                // A video's effective end depends on the media duration, which only exists
                // after the decoder prepared the clip. Returning it lets the package clamp a
                // loop or a trim window to a value it could not otherwise know; scripts that
                // ignore the extra keys are unaffected.
                if (string.Equals(name, "video", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        PEV.Scripting.VideoSurface.DescribeForScript(Str(args, "key"), Str(args, "__instance"),
                            reply);
                    }
                    catch { }
                }

                return JsonBoundary.Serialize(reply);
            }
            catch (Exception e)
            {
                return JsonBoundary.Serialize(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", e.Message }
                });
            }
        }

        /// <summary>Reads a host-call argument as a string, without the crash on odd shapes.</summary>
        private static string Str(Dictionary<string, object> args, string key)
        {
            if (args != null && args.TryGetValue(key, out var value) && value != null) return value.ToString();
            return null;
        }

        /// <summary>
        /// Params cross into JS as JSON, and Unity structs (Vector2 and friends) expose
        /// self-referencing properties like normalized, which makes JsonConvert fail with a
        /// loop error before the script ever runs. Flatten them at the boundary.
        /// </summary>
        private static Dictionary<string, object> SanitizeParams(IDictionary<string, object> parameters)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            if (parameters == null) return result;

            foreach (var kv in parameters)
                result[kv.Key] = SanitizeValue(kv.Value);
            return result;
        }

        private static object SanitizeValue(object value)
        {
            if (value == null) return null;
            if (value is Newtonsoft.Json.Linq.JToken) return value;
            if (value is Vector2 v2) return new[] { v2.x, v2.y };
            if (value is Vector3 v3) return new[] { v3.x, v3.y, v3.z };
            if (value is Color c) return new[] { c.r, c.g, c.b, c.a };
            if (value is Tuple<int, TileRelativeTo> tile)
                return new object[] { tile.Item1, tile.Item2.ToString() };
            if (value is Tuple<float, float> pair) return new[] { pair.Item1, pair.Item2 };

            // Enums cross as their name, not their ordinal.
            //
            // JsonConvert serialises a boxed enum as its numeric value, so a script saw
            // shape=0 and had to know the declaration order. That made reordering an enum a
            // silent behaviour change for every chart, and it is why a string comparison like
            // `params.shape === "Circle"` never matched. The file already stores names, so
            // this is the same vocabulary everywhere.
            if (value is Enum) return value.ToString();

            if (value is IDictionary<string, object> map)
            {
                var copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in map) copy[kv.Key] = SanitizeValue(kv.Value);
                return copy;
            }

            if (value is System.Collections.IEnumerable list && !(value is string))
            {
                var copy = new List<object>();
                foreach (var item in list) copy.Add(SanitizeValue(item));
                return copy;
            }

            return value;
        }

        /// <summary>
        /// Re-runs create() with new parameters on the engine that already compiled the script.
        ///
        /// Recompiling the source for every slider movement is the obvious implementation and
        /// it makes the editor stutter: Jint parses and compiles the whole entry script on
        /// each create. The engine itself is stateless between instances, so disposing the
        /// previous instance and calling create again gives exactly the same result for a
        /// fraction of the cost.
        /// </summary>
        public bool Reinitialize(EventContext context, IDictionary<string, object> parameters, out string error)
        {
            error = null;
            if (_engine == null)
            {
                error = $"[{_debugName}] script host has been disposed";
                return false;
            }
            bool wasReadOnly = _readOnlyCallback;
            try
            {
                if (!Faulted && _instance != null && _instance.IsObject() && _disposeFn != null && _disposeFn.IsCallable())
                {
                    _readOnlyCallback = true;
                    var call = _engine.Evaluate("(function(fn, self){ return fn.call(self); })");
                    _engine.Invoke(call, _disposeFn, _instance);
                }
            }
            catch { /* a throwing dispose must not prevent the rebuild */ }
            finally
            {
                _readOnlyCallback = wasReadOnly;
                _instance = JsValue.Undefined;
                _updateFn = JsValue.Undefined;
                _disposeFn = JsValue.Undefined;
                _signalFn = _inputFn = _judgmentFn = _scoreFn = JsValue.Undefined;
                _initialized = false;
                Faulted = false;
                LastError = null;
                if (!wasReadOnly) CleanupScope();
            }
            return Initialize(context, parameters, out error);
        }

        public bool Initialize(EventContext context, IDictionary<string, object> parameters, out string error)
        {
            error = null;
            if (_engine == null)
            {
                error = $"[{_debugName}] script host has been disposed";
                return false;
            }
            try
            {
                string paramsJson = JsonBoundary.Serialize(SanitizeParams(parameters));
                string ctxJson = context != null ? context.ToStateJson() : "{}";

                if (LogInit) PEV.Core.Plugin.Log($"init {_debugName}: params={paramsJson}");

                // Must be set before create() runs: a script may call fx.field on its very
                // first line, and the host stamps this value into that call.
                _floorSeq = context != null ? context.FloorSeq : -1;
                _eventTime = context != null ? context.EventTime : 0;
                _eventOrder = context != null ? context.EventOrder : 0;

                _engine.SetValue("__ctx", ctxJson);
                _engine.SetValue("__params", paramsJson);

                _context = _engine.Evaluate("(function(c){if(c.settings)Object.freeze(c.settings);return c;})(JSON.parse(__ctx))");
                if (HasGameApi)
                    _engine.Invoke(_engine.Evaluate(AttachGameApi), _context, _hostGameFn);
                _initialized = true;
                var createFn = _engine.Evaluate(
                    "(function(ctx){ return (typeof create === 'function') ? create(ctx, JSON.parse(__params)) : null; })");
                var result = _engine.Invoke(createFn, _context);

                _instance = result;
                if (_instance != null && _instance.IsObject())
                {
                    var obj = _instance.AsObject();
                    _updateFn = obj.Get("update");
                    _disposeFn = obj.Get("dispose");
                    if (HasGameApi)
                    {
                        _signalFn = obj.Get("onGameEvent");
                        _inputFn = obj.Get("onInput");
                        _judgmentFn = obj.Get("onJudgment");
                        _scoreFn = obj.Get("onScore");
                    }
                }
                return true;
            }
            catch (Exception e)
            {
                error = Describe(e, _debugName);
                LastError = error;
                Faulted = true;
                Dispose();
                return false;
            }
        }

        public void Update(double t, string stateJson)
        {
            if (Faulted || _engine == null) return;
            if (_instance == null || !_instance.IsObject()) return;
            if (_updateFn == null || !_updateFn.IsCallable()) return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                _engine.Invoke(_invokeCallback, _updateFn, _instance, _context, stateJson, t);
                UpdateCalls++;
            }
            catch (Exception e)
            {
                Faulted = true;
                LastError = Describe(e, _debugName);
            }
            finally
            {
                sw.Stop();
                LastUpdateMs = sw.Elapsed.TotalMilliseconds;
            }
        }

        public void Dispose()
        {
            bool wasReadOnly = _readOnlyCallback;
            try
            {
                if (!Faulted && _engine != null && _instance != null && _instance.IsObject() &&
                    _disposeFn != null && _disposeFn.IsCallable())
                {
                    _readOnlyCallback = true;
                    var call = _engine.Evaluate("(function(fn, self){ return fn.call(self); })");
                    _engine.Invoke(call, _disposeFn, _instance);
                }
            }
            catch { /* a throwing dispose must not block cleanup of the rest */ }
            finally
            {
                _readOnlyCallback = wasReadOnly;
                _initialized = false;
                _instance = JsValue.Undefined;
                _updateFn = JsValue.Undefined;
                _disposeFn = JsValue.Undefined;
                _signalFn = _inputFn = _judgmentFn = _scoreFn = JsValue.Undefined;
                _context = JsValue.Undefined;
                _invokeCallback = JsValue.Undefined;
                _hostGameFn = JsValue.Undefined;
                try { _engine?.Dispose(); } catch { }
                _engine = null;
                if (!wasReadOnly) CleanupScope();
            }
        }

        private void CleanupScope()
        {
            if (HasGameApi)
            {
                try { GameApi.DestroyScope(_debugName); } catch { }
            }
            try { GameBridge.DestroyScope(_debugName); } catch { }
        }

        private static string Describe(Exception e, string debugName)
        {
            if (e is JavaScriptException js) return $"[{debugName}] JS error: {js.Message}";
            if (e is StatementsCountOverflowException) return $"[{debugName}] statement budget exceeded";
            if (e is MemoryLimitExceededException) return $"[{debugName}] memory budget exceeded";
            if (e is TimeoutException) return $"[{debugName}] time budget exceeded";
            if (e is RecursionDepthOverflowException) return $"[{debugName}] recursion limit hit";
            return $"[{debugName}] {e.GetType().Name}: {e.Message}";
        }
    }

    /// <summary>
    /// Shared JSON boundary between C# and Jint: enforces payload length and nesting depth on
    /// inbound JSON, and serializes non-finite IEEE floats as JSON null so JSON.parse never fails.
    /// </summary>
    internal static class JsonBoundary
    {
        internal const int MaxJsonLength = 1024 * 1024;
        internal const int MaxJsonDepth = 32;

        private sealed class FiniteFloatConverter : JsonConverter
        {
            public override bool CanRead => false;

            public override bool CanConvert(Type objectType) =>
                objectType == typeof(float) || objectType == typeof(double) ||
                objectType == typeof(float?) || objectType == typeof(double?);

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer) =>
                throw new NotSupportedException();

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                if (value == null) { writer.WriteNull(); return; }
                if (value is float f)
                {
                    if (float.IsNaN(f) || float.IsInfinity(f)) writer.WriteNull();
                    else writer.WriteValue(f);
                    return;
                }
                if (value is double d)
                {
                    if (double.IsNaN(d) || double.IsInfinity(d)) writer.WriteNull();
                    else writer.WriteValue(d);
                    return;
                }
                writer.WriteValue(value);
            }
        }

        private static readonly JsonSerializerSettings WriteSettings = new JsonSerializerSettings
        {
            Converters = new List<JsonConverter> { new FiniteFloatConverter() }
        };

        private static readonly JsonSerializer ReadSerializer = new JsonSerializer
        {
            DateParseHandling = DateParseHandling.None,
            MaxDepth = MaxJsonDepth
        };

        internal static string Serialize(object value) => JsonConvert.SerializeObject(value, WriteSettings);

        internal static JToken ParseToken(string json, int maxLength = MaxJsonLength)
        {
            if (json == null) throw new ArgumentException("JSON payload is null");
            if (json.Length > maxLength) throw new ArgumentException("JSON payload exceeds size limit");
            using (var sr = new StringReader(json))
            using (var reader = new JsonTextReader(sr)
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = MaxJsonDepth
            })
            {
                var token = JToken.ReadFrom(reader);
                if (reader.Read() && reader.TokenType != JsonToken.None)
                    throw new ArgumentException("unexpected trailing content in JSON payload");
                return token;
            }
        }

        internal static JObject ParseObject(string json, int maxLength = MaxJsonLength) =>
            ParseToken(json, maxLength) as JObject ?? throw new ArgumentException("expected a JSON object");

        internal static JArray ParseArray(string json, int maxLength = MaxJsonLength) =>
            ParseToken(json, maxLength) as JArray ?? throw new ArgumentException("expected a JSON array");

        internal static Dictionary<string, object> DeserializeDictionary(string json, int maxLength = MaxJsonLength)
        {
            if (json == null) return new Dictionary<string, object>();
            if (json.Length > maxLength) throw new ArgumentException("JSON payload exceeds size limit");
            using (var sr = new StringReader(json))
            using (var reader = new JsonTextReader(sr)
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = MaxJsonDepth
            })
            {
                return ReadSerializer.Deserialize<Dictionary<string, object>>(reader);
            }
        }
    }
}
