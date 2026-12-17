using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Jint;
using Jint.Native;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PEV.Runtime
{
    /// <summary>
    /// Surface 7 (Light Tier): Hardened Jint JS sandbox exposing the safe, feature-agnostic subset
    /// of Surfaces 4-7 under global "pev". Zero trust prompt required; bounded memory/time/JSON.
    /// </summary>
    internal sealed class ScriptSandbox : IEventRuntime
    {
        private const int MaxMemoryBytes = 32 * 1024 * 1024;
        private const uint MaxArraySize = 65536;
        private const int MaxStatementsPerCall = 200_000;
        private const int ColdStartBudgetMs = 400;
        private const int LifecycleBudgetMs = 150;
        private const int WarmupCallBudgetMs = 400;
        private const int FrameBudgetMs = 25;
        private const int MaxJsonBytes = 1024 * 1024;
        private const int MaxJsonDepth = 32;
        private const int MaxOverlayBoxes = 64;
        private const int MaxDecoQuads = 256;
        private const int MaxCompileEmits = 512;

        private static long _nextScopeSeq;

        private sealed class BudgetedTimeoutConstraint : Constraint
        {
            private readonly Stopwatch _sw = new Stopwatch();
            private long _budgetTicks;
            private int _budgetMs;

            internal BudgetedTimeoutConstraint(int initialBudgetMs) => SetBudgetMs(initialBudgetMs);

            internal void SetBudgetMs(int ms)
            {
                _budgetMs = Math.Max(1, ms);
                _budgetTicks = (long)(Stopwatch.Frequency * (_budgetMs / 1000.0));
            }

            public override bool IsAmortizable => true;

            public override void Reset() => _sw.Restart();

            public override void Check()
            {
                if (_sw.ElapsedTicks > _budgetTicks)
                    throw new TimeoutException($"script execution exceeded {_budgetMs}ms budget");
            }
        }

        private readonly string _packageId;
        private readonly string _scopeOwnerId;
        private readonly string _scriptSource;
        private readonly IPackageContext _package;
        private readonly ICoreServices _core;

        private Engine _engine;
        private BudgetedTimeoutConstraint _timeoutConstraint;
        private IDisposable _cameraChannel;
        private readonly Dictionary<string, GameObject> _overlaySprites = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, (GameObject Quad, Material Mat)> _decoQuads = new Dictionary<string, (GameObject, Material)>(StringComparer.Ordinal);
        private readonly Dictionary<string, Shader> _shaderCache = new Dictionary<string, Shader>(StringComparer.OrdinalIgnoreCase);
        private static Sprite _whiteSprite;
        private bool _warmedUp;
        private bool _faulted;
        private bool _disposed;

        internal bool IsFaulted => _faulted;
        internal bool HasHandler(string name) => !_faulted && !_disposed && HasFunction(name);

        internal ScriptSandbox(string packageId, string scriptSource, IPackageContext package, ICoreServices core)
        {
            _packageId = packageId;
            // Unique per-instance owner scope prevents short-lived compile/preview sandboxes from
            // clearing live runtime overrides owned by the same package!
            _scopeOwnerId = $"{packageId}@sb{System.Threading.Interlocked.Increment(ref _nextScopeSeq)}";
            _scriptSource = scriptSource ?? "";
            _package = package;
            _core = core;
            try
            {
                BuildEngine(ColdStartBudgetMs);
            }
            catch (Exception e)
            {
                Trip("init", e);
            }
        }

        private void BuildEngine(int coldTimeoutMs)
        {
            _engine?.Dispose();
            _timeoutConstraint = new BudgetedTimeoutConstraint(coldTimeoutMs);
            _engine = new Engine(opts =>
            {
                opts.LimitMemory(MaxMemoryBytes);
                opts.MaxArraySize(MaxArraySize);
                opts.MaxStatements(MaxStatementsPerCall);
                opts.RegexTimeoutInterval(TimeSpan.FromMilliseconds(200));
                opts.LimitRecursion(64);
                opts.Strict(false);
                opts.Constraints.Constraints.Add(_timeoutConstraint);
            });

            var host = new JsHostBridge(this);
            _engine.SetValue("__pevHost", host);
            _timeoutConstraint.SetBudgetMs(coldTimeoutMs);
            _engine.Constraints.Reset();
            _engine.Execute(BootstrapJs);
            _timeoutConstraint.SetBudgetMs(coldTimeoutMs);
            _engine.Constraints.Reset();
            _engine.Execute(_scriptSource);
        }

        public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted || _disposed) return;
            if (!HasFunction("onCompile")) return;

            var emitted = new List<(int floor, string type, Dictionary<string, object> values)>();
            _activeCompilerList = emitted;
            try
            {
                string json = SerializeInstances(instances);
                InvokeJs("onCompile", LifecycleBudgetMs, json);
                foreach (var item in emitted)
                {
                    if (!compiler.EmitNativeEvent(item.floor, item.type, item.values, out string err))
                        _package.Log.Warn($"compile emit failed: {err}");
                }
            }
            catch (Exception e) { Trip("onCompile", e); }
            finally { _activeCompilerList = null; }
        }

        public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
        {
            if (_faulted || _disposed || !HasFunction("onStart")) return;
            try { InvokeJs("onStart", LifecycleBudgetMs, SerializeInstances(instances)); }
            catch (Exception e) { Trip("onStart", e); }
        }

        public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
        {
            if (_faulted || _disposed || !HasFunction("onTrigger")) return;
            try
            {
                string instJson = SerializeInstance(instance);
                string ctxJson = JsonConvert.SerializeObject(new
                {
                    floor = ctx.Floor,
                    songPosition = SafeNum(ctx.SongPositionSeconds),
                    triggerTime = SafeNum(ctx.TriggerTimeSeconds),
                    beat = SafeNum(ctx.Beat),
                    bpm = SafeNum(ctx.EffectiveBpm),
                    pitch = SafeNum(ctx.EffectivePitch),
                    isStartReplay = ctx.IsStartReplay
                });
                InvokeJs("onTrigger", FrameBudgetMs, instJson, ctxJson);
            }
            catch (Exception e) { Trip("onTrigger", e); }
        }

        public void OnFrameUpdate(FrameContext ctx)
        {
            if (_faulted || _disposed || !HasFunction("onUpdate")) return;
            try
            {
                string ctxJson = JsonConvert.SerializeObject(new
                {
                    songPosition = SafeNum(ctx.SongPositionSeconds),
                    dspTime = SafeNum(ctx.DspTime),
                    beat = SafeNum(ctx.Beat),
                    deltaTime = SafeNum(ctx.DeltaTime),
                    unscaledDeltaTime = SafeNum(ctx.UnscaledDeltaTime),
                    floor = ctx.CurrentFloor,
                    bpm = SafeNum(ctx.EffectiveBpm),
                    pitch = SafeNum(ctx.EffectivePitch),
                    paused = ctx.IsPaused
                });
                InvokeJs("onUpdate", FrameBudgetMs, ctxJson);
            }
            catch (Exception e) { Trip("onUpdate", e); }
        }

        public void OnLateUpdate(FrameContext ctx)
        {
            if (_faulted || _disposed || !HasFunction("onLateUpdate")) return;
            try
            {
                string ctxJson = JsonConvert.SerializeObject(new
                {
                    songPosition = SafeNum(ctx.SongPositionSeconds),
                    beat = SafeNum(ctx.Beat),
                    deltaTime = SafeNum(ctx.DeltaTime),
                    floor = ctx.CurrentFloor,
                    bpm = SafeNum(ctx.EffectiveBpm),
                    pitch = SafeNum(ctx.EffectivePitch),
                    paused = ctx.IsPaused
                });
                InvokeJs("onLateUpdate", FrameBudgetMs, ctxJson);
            }
            catch (Exception e) { Trip("onLateUpdate", e); }
        }

        public void OnPauseChanged(bool paused)
        {
            if (_faulted || _disposed || !HasFunction("onPause")) return;
            try { InvokeJs("onPause", FrameBudgetMs, paused ? "true" : "false"); }
            catch (Exception e) { Trip("onPause", e); }
        }

        public void OnRewind(RewindContext ctx)
        {
            ClearVisualResources();
            if (_faulted || _disposed) return;
            if (HasFunction("onRewind"))
            {
                try { InvokeJs("onRewind", FrameBudgetMs, JsonConvert.SerializeObject(new { floor = ctx.TargetFloor, isRestart = ctx.IsRestart, reason = ctx.Reason.ToString() })); }
                catch (Exception e) { Trip("onRewind", e); }
            }
        }

        internal void RunEditorPreview(IReadOnlyList<IParamSnapshot> instances, float dt)
        {
            if (_faulted || _disposed || !HasFunction("onEditorPreview")) return;
            try { InvokeJs("onEditorPreview", FrameBudgetMs, SerializeInstances(instances), SafeNum(dt).ToString(CultureInfo.InvariantCulture)); }
            catch (Exception e) { Trip("onEditorPreview", e); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (!_faulted && HasFunction("onDispose"))
                    InvokeJs("onDispose", FrameBudgetMs);
            }
            catch { }
            finally
            {
                ClearVisualResources();
                _shaderCache.Clear();
                _engine?.Dispose();
                _engine = null;
            }
        }

        private void ClearVisualResources()
        {
            _cameraChannel?.Dispose();
            _cameraChannel = null;
            _core.Controls.ClearOwner(_scopeOwnerId);
            Core.ResourceScopeRegistry.CleanupOwner(_scopeOwnerId);

            foreach (var go in _overlaySprites.Values)
                if (go != null) UnityEngine.Object.Destroy(go);
            _overlaySprites.Clear();

            foreach (var item in _decoQuads.Values)
            {
                if (item.Quad != null) UnityEngine.Object.Destroy(item.Quad);
                if (item.Mat != null) UnityEngine.Object.Destroy(item.Mat);
            }
            _decoQuads.Clear();
        }

        private bool HasFunction(string name)
        {
            if (_engine == null || _faulted) return false;
            try
            {
                var val = _engine.GetValue(name);
                return val != null && !val.IsUndefined() && !val.IsNull() && val.IsCallable();
            }
            catch { return false; }
        }

        private void InvokeJs(string fnName, int budgetMs, params string[] jsonArgs)
        {
            if (_engine == null || _faulted) return;
            int effectiveBudget = !_warmedUp && budgetMs < WarmupCallBudgetMs ? WarmupCallBudgetMs : budgetMs;
            _timeoutConstraint.SetBudgetMs(effectiveBudget);
            _engine.Constraints.Reset();
            var fn = _engine.GetValue("__pevInvoke");
            var args = new JsValue[jsonArgs.Length + 1];
            args[0] = fnName;
            for (int i = 0; i < jsonArgs.Length; i++) args[i + 1] = jsonArgs[i] ?? "null";
            _engine.Invoke(fn, args);
            _warmedUp = true;
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            ClearVisualResources();
            _package.Log.Error($"script faulted in {stage}; isolated", e);
        }

        // ---- Host Bridge Methods Invoked from JS ----

        private List<(int floor, string type, Dictionary<string, object> values)> _activeCompilerList;

        internal sealed class JsHostBridge
        {
            private readonly ScriptSandbox _owner;
            internal JsHostBridge(ScriptSandbox owner) { _owner = owner; }

            public void log(string msg) => _owner._package.Log.Info(msg ?? "");

            public string getClock()
            {
                var c = _owner._core.Game.Clock;
                return JsonConvert.SerializeObject(new
                {
                    songPosition = SafeNum(c.SongPositionSeconds),
                    visualPosition = SafeNum(c.VisualSongPositionSeconds),
                    dspTime = SafeNum(c.DspTime),
                    beat = SafeNum(c.Beat),
                    bpm = SafeNum(c.CurrentBpm),
                    pitch = SafeNum(c.EffectivePitch),
                    started = c.HasSongStarted,
                    paused = c.IsPaused
                });
            }

            public string getChartInfo()
            {
                var ch = _owner._core.Game.Chart;
                return JsonConvert.SerializeObject(new
                {
                    tileCount = ch.TileCount,
                    baseBpm = SafeNum(ch.BaseBpm),
                    songOffsetMs = SafeNum(ch.SongOffsetMs)
                });
            }

            public double floorToSeconds(int floor) => SafeNum(_owner._core.Game.Chart.FloorToSeconds(floor));
            public double beatsToSeconds(double beats, int refFloor) => SafeNum(_owner._core.Game.Chart.BeatsToSeconds(beats, refFloor));
            public double secondsToBeats(double seconds, int refFloor) => SafeNum(_owner._core.Game.Chart.SecondsToBeats(seconds, refFloor));
            public int resolveTargetFloor(int sourceFloor, string rel, int offset) => _owner._core.Game.Chart.ResolveTargetFloor(sourceFloor, rel, offset);

            public string getTile(int floor)
            {
                if (!_owner._core.Game.Chart.TryGetTile(floor, out var t)) return "null";
                return JsonConvert.SerializeObject(new
                {
                    floor = t.Floor,
                    x = SafeNum(t.Position.x),
                    y = SafeNum(t.Position.y),
                    bpm = SafeNum(t.Bpm),
                    time = SafeNum(t.TimeSeconds),
                    midspin = t.IsMidspin,
                    reversed = t.IsReversed
                });
            }

            public void setCameraDelta(double dx, double dy, double rotDeg, double zoomMul)
            {
                if (_owner._cameraChannel == null)
                    _owner._cameraChannel = _owner._core.CameraArbitrator.AcquireAdditiveChannel(_owner._scopeOwnerId);
                _owner._core.CameraArbitrator.SetAdditiveDelta(_owner._cameraChannel, new CameraTransformDelta
                {
                    PositionOffset = new Vector2((float)SafeNum(dx), (float)SafeNum(dy)),
                    RotationOffsetDegrees = (float)SafeNum(rotDeg),
                    ZoomMultiplier = zoomMul > 0.05 && zoomMul < 20 ? (float)zoomMul : 1f
                });
            }

            public void clearCameraDelta()
            {
                _owner._cameraChannel?.Dispose();
                _owner._cameraChannel = null;
            }

            public bool triggerNative(string eventType, int floor, string propsJson)
            {
                var props = ParseShallowDict(propsJson);
                return _owner._core.Game.Mutator.TriggerNativeEvent(eventType, floor, props);
            }

            public void emitCompile(int floor, string eventType, string propsJson)
            {
                if (_owner._activeCompilerList == null || _owner._activeCompilerList.Count >= MaxCompileEmits) return;
                _owner._activeCompilerList.Add((floor, eventType, ParseShallowDict(propsJson)));
            }

            public void setOverlayBox(string key, string optsJson)
            {
                if (string.IsNullOrEmpty(key)) return;
                var obj = ParseSafeObject(optsJson);
                if (obj == null) return;

                if (!_owner._overlaySprites.TryGetValue(key, out var go) || go == null)
                {
                    if (_owner._overlaySprites.Count >= MaxOverlayBoxes) return;
                    go = _owner._core.Overlays.CreateOverlayRoot(_owner._scopeOwnerId, "Overlay_" + key, 100);
                    var img = go.AddComponent<Image>();
                    img.sprite = GetWhiteSprite();
                    img.raycastTarget = false;
                    _owner._overlaySprites[key] = go;
                }

                var image = go.GetComponent<Image>();
                var rt = go.GetComponent<RectTransform>();
                float x = obj.Value<float?>("x") ?? 0.5f;
                float y = obj.Value<float?>("y") ?? 0.5f;
                float w = obj.Value<float?>("width") ?? 1f;
                float h = obj.Value<float?>("height") ?? 1f;
                float alpha = Mathf.Clamp01(obj.Value<float?>("alpha") ?? 1f);
                string hex = obj.Value<string>("color") ?? "#FFFFFF";
                if (!ColorUtility.TryParseHtmlString(hex.StartsWith("#") ? hex : "#" + hex, out var col))
                    col = Color.white;
                col.a = alpha;
                image.color = col;

                rt.anchorMin = new Vector2(x - w * 0.5f, y - h * 0.5f);
                rt.anchorMax = new Vector2(x + w * 0.5f, y + h * 0.5f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                go.SetActive(alpha > 0.0005f && w > 0f && h > 0f);
            }

            public void clearOverlayBox(string key)
            {
                if (string.IsNullOrEmpty(key)) return;
                if (_owner._overlaySprites.TryGetValue(key, out var go))
                {
                    if (go != null) UnityEngine.Object.Destroy(go);
                    _owner._overlaySprites.Remove(key);
                }
            }

            public void setDecorationShader(string uid, string bundlePath, string shaderName, string uniformsJson)
            {
                if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(bundlePath) || string.IsNullOrEmpty(shaderName)) return;
                if (!_owner._core.DecorationVisuals.TryGetVisual(new EventUid(uid), out var handle) || handle.Transform == null)
                    return;

                string shaderKey = bundlePath + "|" + shaderName;
                if (!_owner._shaderCache.TryGetValue(shaderKey, out var shader) || shader == null)
                {
                    var bundle = _owner._package.Assets.LoadAssetBundle(bundlePath);
                    shader = bundle != null ? bundle.LoadAsset<Shader>(shaderName) : null;
                    if (shader == null) return;
                    _owner._shaderCache[shaderKey] = shader;
                }

                if (!_owner._decoQuads.TryGetValue(uid, out var entry) || entry.Quad == null || entry.Mat == null || entry.Mat.shader != shader)
                {
                    if (!_owner._decoQuads.ContainsKey(uid) && _owner._decoQuads.Count >= MaxDecoQuads) return;
                    if (entry.Quad != null) UnityEngine.Object.Destroy(entry.Quad);
                    if (entry.Mat != null) UnityEngine.Object.Destroy(entry.Mat);

                    var quad = CreatePureQuad("PEV.ShaderQuad." + uid);
                    var mat = new Material(shader);
                    var mr = quad.GetComponent<MeshRenderer>();
                    mr.sharedMaterial = mat;
                    entry = (quad, mat);
                    _owner._decoQuads[uid] = entry;
                }

                entry.Quad.transform.SetParent(handle.Transform, worldPositionStays: false);
                entry.Quad.transform.localPosition = Vector3.zero;
                entry.Quad.transform.localRotation = Quaternion.identity;
                entry.Quad.transform.localScale = handle.IsVisible ? Vector3.one : Vector3.zero;
                entry.Quad.SetActive(handle.IsVisible);

                var mr2 = entry.Quad.GetComponent<MeshRenderer>();
                if (mr2 != null)
                {
                    mr2.sortingLayerID = handle.SortingLayerId;
                    mr2.sortingOrder = handle.SortingOrder;
                }

                var uniforms = ParseSafeObject(uniformsJson);
                if (uniforms != null) ApplyUniforms(entry.Mat, uniforms);
            }

            public void clearDecorationShader(string uid)
            {
                if (string.IsNullOrEmpty(uid)) return;
                if (_owner._decoQuads.TryGetValue(uid, out var entry))
                {
                    if (entry.Quad != null) UnityEngine.Object.Destroy(entry.Quad);
                    if (entry.Mat != null) UnityEngine.Object.Destroy(entry.Mat);
                    _owner._decoQuads.Remove(uid);
                }
            }

            public string projectDecorationViewport(string uid)
            {
                if (!_owner._core.DecorationVisuals.TryProjectViewportRect(new EventUid(uid), null, out var rect))
                    return "null";
                return JsonConvert.SerializeObject(new
                {
                    x = SafeNum(rect.x),
                    y = SafeNum(rect.y),
                    width = SafeNum(rect.width),
                    height = SafeNum(rect.height),
                    centerX = SafeNum(rect.center.x),
                    centerY = SafeNum(rect.center.y)
                });
            }

            public string getAudioSpectrum(int bins)
            {
                int size = 64;
                if (bins >= 128) size = 128;
                if (bins >= 256) size = 256;
                if (bins >= 512) size = 512;
                var buf = new float[size];
                _owner._core.Audio.GetSongSpectrum(buf);
                return JsonConvert.SerializeObject(buf);
            }

            public void setControl(string key, string valueJson, int priority)
            {
                if (string.IsNullOrEmpty(key)) return;
                object val = null;
                if (!string.IsNullOrEmpty(valueJson) && valueJson != "null")
                {
                    if (valueJson.Length > MaxJsonBytes) return;
                    try
                    {
                        using (var sr = new System.IO.StringReader(valueJson))
                        using (var jr = new JsonTextReader(sr) { MaxDepth = MaxJsonDepth, DateParseHandling = DateParseHandling.None })
                            val = Storage.EventInstanceData.Unwrap(JToken.ReadFrom(jr));
                    }
                    catch { return; }
                }
                Bridge.GameControlArbitratorHost.Instance.SetOrReplaceOverride(_owner._scopeOwnerId, key, val, priority);
            }

            public string getControl(string key)
            {
                if (string.IsNullOrEmpty(key) || !_owner._core.Controls.TryGetEffective(key, out var val))
                    return "null";
                return JsonConvert.SerializeObject(val);
            }

            public void clearControls() => _owner._core.Controls.ClearOwner(_owner._scopeOwnerId);
        }

        private static void ApplyUniforms(Material mat, JObject uniforms)
        {
            foreach (var prop in uniforms.Properties())
            {
                string key = prop.Name;
                var val = prop.Value;
                if (val.Type == JTokenType.Float || val.Type == JTokenType.Integer)
                {
                    float f = val.Value<float>();
                    if (!float.IsNaN(f) && !float.IsInfinity(f)) mat.SetFloat(key, f);
                }
                else if (val.Type == JTokenType.String)
                {
                    string s = val.Value<string>();
                    if (!string.IsNullOrEmpty(s) && ColorUtility.TryParseHtmlString(s.StartsWith("#") ? s : "#" + s, out var col))
                        mat.SetColor(key, col);
                }
                else if (val is JArray arr && arr.Count >= 2)
                {
                    float x = arr[0].Value<float>();
                    float y = arr[1].Value<float>();
                    float z = arr.Count > 2 ? arr[2].Value<float>() : 0f;
                    float w = arr.Count > 3 ? arr[3].Value<float>() : 0f;
                    mat.SetVector(key, new Vector4(x, y, z, w));
                }
            }
        }

        private static Mesh _unitQuadMesh;
        private static GameObject CreatePureQuad(string name)
        {
            if (_unitQuadMesh == null)
            {
                _unitQuadMesh = new Mesh { name = "PEV.UnitQuad" };
                _unitQuadMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f)
                };
                _unitQuadMesh.uv = new[]
                {
                    new Vector2(0f, 0f), new Vector2(1f, 0f),
                    new Vector2(0f, 1f), new Vector2(1f, 1f)
                };
                _unitQuadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                _unitQuadMesh.RecalculateBounds();
            }
            var go = new GameObject(name);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _unitQuadMesh;
            go.AddComponent<MeshRenderer>();
            return go;
        }

        private static Sprite GetWhiteSprite()
        {
            if (_whiteSprite != null) return _whiteSprite;
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            _whiteSprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f));
            return _whiteSprite;
        }

        private static string SerializeInstances(IReadOnlyList<IParamSnapshot> instances)
        {
            var list = new List<object>(instances?.Count ?? 0);
            if (instances != null)
            {
                foreach (var inst in instances)
                    list.Add(ToPlainObject(inst));
            }
            return JsonConvert.SerializeObject(list);
        }

        private static string SerializeInstance(IParamSnapshot inst) =>
            JsonConvert.SerializeObject(ToPlainObject(inst));

        private static object ToPlainObject(IParamSnapshot inst)
        {
            if (inst == null) return null;
            return new
            {
                uid = inst.Uid.Value,
                id = inst.EventId,
                kind = inst.Kind == EventKind.Decoration ? "decoration" : "action",
                floor = inst.Floor,
                enabled = inst.Enabled,
                tag = inst.Tag,
                @params = inst.Raw
            };
        }

        private static JObject ParseSafeObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonBytes) return null;
            try
            {
                using (var sr = new System.IO.StringReader(json))
                using (var jr = new JsonTextReader(sr) { MaxDepth = MaxJsonDepth })
                    return JObject.Load(jr);
            }
            catch { return null; }
        }

        private static Dictionary<string, object> ParseShallowDict(string json)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            var obj = ParseSafeObject(json);
            if (obj == null) return dict;
            foreach (var p in obj.Properties())
                dict[p.Name] = Storage.EventInstanceData.Unwrap(p.Value);
            return dict;
        }

        private static double SafeNum(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;

        private const string BootstrapJs = @"
var pev = (function(h) {
  function parse(s) { return s && s !== 'null' ? JSON.parse(s) : null; }
  return {
    log: function(m) { h.log(String(m)); },
    clock: function() { return parse(h.getClock()); },
    chart: {
      info: function() { return parse(h.getChartInfo()); },
      floorToSeconds: function(f) { return h.floorToSeconds(f | 0); },
      beatsToSeconds: function(b, f) { return h.beatsToSeconds(Number(b) || 0, f | 0); },
      secondsToBeats: function(s, f) { return h.secondsToBeats(Number(s) || 0, f | 0); },
      resolveTargetFloor: function(src, rel, off) { return h.resolveTargetFloor(src | 0, String(rel || 'ThisTile'), off | 0); },
      getTile: function(f) { return parse(h.getTile(f | 0)); }
    },
    camera: {
      setDelta: function(dx, dy, rot, zoom) { h.setCameraDelta(Number(dx) || 0, Number(dy) || 0, Number(rot) || 0, zoom == null ? 1 : Number(zoom)); },
      clearDelta: function() { h.clearCameraDelta(); }
    },
    native: {
      trigger: function(type, floor, props) { return h.triggerNative(String(type), floor | 0, JSON.stringify(props || {})); },
      emitCompile: function(floor, type, props) { h.emitCompile(floor | 0, String(type), JSON.stringify(props || {})); }
    },
    overlay: {
      setBox: function(key, opts) { h.setOverlayBox(String(key), JSON.stringify(opts || {})); },
      clearBox: function(key) { h.clearOverlayBox(String(key)); }
    },
    decoration: {
      setShader: function(uid, bundlePath, shaderName, uniforms) { h.setDecorationShader(String(uid), String(bundlePath), String(shaderName), JSON.stringify(uniforms || {})); },
      clearShader: function(uid) { h.clearDecorationShader(String(uid)); },
      projectViewport: function(uid) { return parse(h.projectDecorationViewport(String(uid))); }
    },
    audio: {
      spectrum: function(bins) { return parse(h.getAudioSpectrum(bins | 0)); }
    },
    controls: {
      set: function(key, val, priority) { h.setControl(String(key), JSON.stringify(val), priority | 0); },
      get: function(key) { return parse(h.getControl(String(key))); },
      clear: function() { h.clearControls(); }
    }
  };
})(__pevHost);
delete this.__pevHost;
function __pevInvoke(name) {
  var fn = this[name];
  if (typeof fn !== 'function') return;
  var args = [];
  for (var i = 1; i < arguments.length; i++) {
    var raw = arguments[i];
    args.push(raw && raw !== 'null' ? JSON.parse(raw) : null);
  }
  return fn.apply(null, args);
}
";
    }
}
