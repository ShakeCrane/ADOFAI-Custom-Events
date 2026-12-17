using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;
using PEV.Model;

namespace PEV.Storage
{
    /// <summary>Canonical persisted data for one custom event or decoration instance with lossless round-trip preservation.</summary>
    public sealed class EventInstanceData
    {
        public const string CommentPrefix = "@PEV2 ";

        public string Id;
        public string PackageId;
        public string Version;
        public string Uid;
        public Dictionary<string, JToken> Raw = new Dictionary<string, JToken>(StringComparer.Ordinal);
        public Dictionary<string, object> Effective = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>Preserves unknown top-level JSON fields (e.g. future metadata) verbatim on round-trip.</summary>
        public Dictionary<string, JToken> ExtraTopLevel = new Dictionary<string, JToken>(StringComparer.Ordinal);

        /// <summary>When "p" in JSON was not a JObject (e.g. array/primitive), preserves it verbatim.</summary>
        public JToken NonObjectPayload;

        /// <summary>Exact original comment/body preserved verbatim for corrupted or read-only placeholder rows.</summary>
        public string UnparsedPayload;
        public string OriginalBody;
        public bool IsPlaceholder;

        /// <summary>True on freshly cloned copies (clipboard/paste) until EnsureUniqueIdentities validates UID ownership.</summary>
        internal bool IsCopyPendingReUid;

        public void Materialize(IEnumerable<ParamSpec> specs)
        {
            Effective.Clear();
            if (specs != null)
            {
                foreach (var spec in specs)
                {
                    if (Raw.TryGetValue(spec.Name, out var token))
                        Effective[spec.Name] = Unwrap(token);
                    else if (spec.Default != null)
                        Effective[spec.Name] = CloneValue(spec.Default);
                }
            }
            foreach (var kv in Raw)
                if (!Effective.ContainsKey(kv.Key))
                    Effective[kv.Key] = Unwrap(kv.Value);
        }

        public EventInstanceData Clone(string newUid = null)
        {
            string resolvedUid = newUid ?? Uid;
            string clonedOriginalBody = OriginalBody;
            if (!string.IsNullOrEmpty(newUid) &&
                !string.Equals(newUid, Uid, StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(OriginalBody))
            {
                // Preserve every field verbatim (ExtraTopLevel, NonObjectPayload, ISO strings) while
                // updating ONLY the "uid" field so copied placeholders never write duplicate UIDs!
                clonedOriginalBody = PatchUidInRawJson(OriginalBody, resolvedUid);
            }

            var copy = new EventInstanceData
            {
                Id = Id,
                PackageId = PackageId,
                Version = Version,
                Uid = resolvedUid,
                UnparsedPayload = UnparsedPayload,
                OriginalBody = clonedOriginalBody,
                NonObjectPayload = NonObjectPayload?.DeepClone(),
                IsPlaceholder = IsPlaceholder,
                IsCopyPendingReUid = IsCopyPendingReUid
            };
            foreach (var kv in Raw) copy.Raw[kv.Key] = kv.Value?.DeepClone();
            foreach (var kv in Effective) copy.Effective[kv.Key] = CloneValue(kv.Value);
            foreach (var kv in ExtraTopLevel) copy.ExtraTopLevel[kv.Key] = kv.Value?.DeepClone();
            return copy;
        }

        private static string PatchUidInRawJson(string json, string newUid)
        {
            try
            {
                using (var sr = new StringReader(json))
                using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 })
                {
                    if (JToken.ReadFrom(jr) is JObject obj)
                    {
                        obj["uid"] = newUid ?? "";
                        return obj.ToString(Formatting.None);
                    }
                }
            }
            catch { }
            return null;
        }

        public string ToComment()
        {
            if (UnparsedPayload != null) return UnparsedPayload;
            if (IsPlaceholder && OriginalBody != null) return CommentPrefix + OriginalBody;
            return CommentPrefix + ToPayload();
        }

        public string ToPayload()
        {
            if (IsPlaceholder && OriginalBody != null) return OriginalBody;

            var obj = new JObject
            {
                ["id"] = Id ?? "",
                ["v"] = Version ?? "2.0.0",
                ["uid"] = Uid ?? ""
            };
            if (!string.IsNullOrEmpty(PackageId))
                obj["pkg"] = PackageId;

            if (NonObjectPayload != null && Raw.Count == 0)
            {
                obj["p"] = NonObjectPayload.DeepClone();
            }
            else
            {
                var p = new JObject();
                foreach (var kv in Raw.OrderBy(k => k.Key, StringComparer.Ordinal))
                    p[kv.Key] = kv.Value?.DeepClone() ?? JValue.CreateNull();
                obj["p"] = p;
            }

            foreach (var kv in ExtraTopLevel.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!obj.ContainsKey(kv.Key))
                    obj[kv.Key] = kv.Value?.DeepClone() ?? JValue.CreateNull();
            }

            return obj.ToString(Formatting.None);
        }

        public static bool IsPevComment(string comment) =>
            !string.IsNullOrEmpty(comment) && comment.StartsWith(CommentPrefix, StringComparison.Ordinal);

        public static EventInstanceData ParseComment(string comment, out string error)
        {
            error = null;
            if (!IsPevComment(comment)) { error = "not a PEV2 comment"; return null; }
            string body = comment.Substring(CommentPrefix.Length).Trim();
            var parsed = ParseBody(body, out error);
            if (parsed == null)
                return new EventInstanceData { UnparsedPayload = comment, IsPlaceholder = true };
            return parsed;
        }

        public static EventInstanceData ParseBody(string json, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json)) { error = "empty payload"; return null; }
            try
            {
                JObject obj;
                using (var sr = new StringReader(json))
                using (var jr = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None, MaxDepth = 64 })
                {
                    var tok = JToken.ReadFrom(jr);
                    obj = tok as JObject;
                    if (obj == null) { error = "payload root must be a JSON object"; return null; }
                }

                string id = obj.Value<string>("id");
                if (string.IsNullOrEmpty(id)) { error = "missing id"; return null; }

                var data = new EventInstanceData
                {
                    Id = id,
                    PackageId = obj.Value<string>("pkg"),
                    Version = obj.Value<string>("v") ?? "2.0.0",
                    Uid = obj.Value<string>("uid") ?? "",
                    OriginalBody = json
                };

                foreach (var prop in obj.Properties())
                {
                    switch (prop.Name)
                    {
                        case "id":
                        case "pkg":
                        case "v":
                        case "uid":
                            break;
                        case "p":
                            if (prop.Value is JObject pObj)
                            {
                                foreach (var pProp in pObj.Properties())
                                    data.Raw[pProp.Name] = pProp.Value.DeepClone();
                            }
                            else
                            {
                                data.NonObjectPayload = prop.Value.DeepClone();
                            }
                            break;
                        default:
                            data.ExtraTopLevel[prop.Name] = prop.Value.DeepClone();
                            break;
                    }
                }
                return data;
            }
            catch (Exception e)
            {
                error = e.Message;
                return null;
            }
        }

        internal static object Unwrap(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token is JValue v) return v.Value;
            if (token is JArray arr) return arr.Select(Unwrap).ToList();
            return token.ToString(Formatting.None);
        }

        internal static object FreezeValue(object value)
        {
            if (value == null) return null;
            if (value is IList<object> list)
                return new ReadOnlyCollection<object>(list.Select(FreezeValue).ToList());
            if (value is JToken tok) return tok.ToString(Formatting.None);
            return value;
        }

        private static object CloneValue(object value)
        {
            if (value is IList<object> list) return list.Select(CloneValue).ToList();
            if (value is JToken tok) return tok.DeepClone();
            return value;
        }
    }

    /// <summary>Truly immutable read-only snapshot of one event or decoration instance.</summary>
    internal sealed class ParamSnapshotImpl : IParamSnapshot
    {
        private readonly ReadOnlyDictionary<string, object> _frozenRaw;

        public EventUid Uid { get; }
        public string EventId { get; }
        public string PackageId { get; }
        public string Version { get; }
        public EventKind Kind { get; }
        public int? Floor { get; }
        public bool Enabled { get; }
        public string Tag { get; }
        public IReadOnlyDictionary<string, object> Raw => _frozenRaw;

        internal ParamSnapshotImpl(ADOFAI.LevelEvent ev, EventInstanceData data, EventManifest manifest)
        {
            Uid = new EventUid(data?.Uid ?? "");
            EventId = data?.Id ?? manifest?.Id ?? "";
            PackageId = manifest?.PackageId ?? data?.PackageId ?? "";
            Version = data?.Version ?? manifest?.Version ?? "";
            Kind = ev != null && ev.IsDecoration ? EventKind.Decoration : EventKind.Action;
            Floor = ev == null ? (int?)null : (ev.IsDecoration ? (ev.floor >= 0 ? (int?)ev.floor : null) : ev.floor);
            Enabled = ev == null || ev.active;
            string tag = string.Empty;
            if (ev != null)
            {
                try { tag = ev.GetString("tag") ?? string.Empty; }
                catch { tag = string.Empty; }
            }
            Tag = tag;

            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            if (data?.Effective != null)
            {
                foreach (var kv in data.Effective)
                    dict[kv.Key] = EventInstanceData.FreezeValue(kv.Value);
            }
            _frozenRaw = new ReadOnlyDictionary<string, object>(dict);
        }

        public bool Has(string name) => !string.IsNullOrEmpty(name) && _frozenRaw.ContainsKey(name);

        public T Get<T>(string name, T fallback = default) => SnapshotReader.Get(_frozenRaw, name, fallback);
        public string GetString(string name, string fallback = "") => SnapshotReader.GetString(_frozenRaw, name, fallback);
        public double GetDouble(string name, double fallback = 0.0) => SnapshotReader.GetDouble(_frozenRaw, name, fallback);
        public float GetFloat(string name, float fallback = 0f) => (float)GetDouble(name, fallback);
        public int GetInt(string name, int fallback = 0) => SnapshotReader.GetInt(_frozenRaw, name, fallback);
        public bool GetBool(string name, bool fallback = false) => SnapshotReader.GetBool(_frozenRaw, name, fallback);
    }

    /// <summary>Live mutable handle for editor widgets. Separate class from ParamSnapshotImpl; strictly rejects stale/invalid writes.</summary>
    internal sealed class ParamMutationImpl : IParamMutation
    {
        private readonly ADOFAI.LevelEvent _event;
        private readonly EventInstanceData _data;
        private readonly EventManifest _manifest;

        internal ParamMutationImpl(ADOFAI.LevelEvent ev, EventInstanceData data, EventManifest manifest)
        {
            _event = ev;
            _data = data;
            _manifest = manifest;
        }

        public bool IsAlive => LevelStorage.IsEventActive(_event, _data);

        public EventUid Uid => new EventUid(_data.Uid);
        public string EventId => _data.Id;
        public string PackageId => _manifest?.PackageId ?? _data.PackageId ?? "";
        public string Version => _data.Version ?? _manifest?.Version ?? "";
        public EventKind Kind => _event != null && _event.IsDecoration ? EventKind.Decoration : EventKind.Action;
        public int? Floor => _event == null ? (int?)null : (_event.IsDecoration ? (_event.floor >= 0 ? (int?)_event.floor : null) : _event.floor);
        public bool Enabled => _event == null || _event.active;
        public string Tag
        {
            get
            {
                if (_event == null) return string.Empty;
                try { return _event.GetString("tag") ?? string.Empty; }
                catch { return string.Empty; }
            }
        }

        public IReadOnlyDictionary<string, object> Raw
        {
            get
            {
                var copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in _data.Effective)
                    copy[kv.Key] = EventInstanceData.FreezeValue(kv.Value);
                return new ReadOnlyDictionary<string, object>(copy);
            }
        }

        public bool Has(string name) => !string.IsNullOrEmpty(name) && _data.Effective.ContainsKey(name);
        public T Get<T>(string name, T fallback = default) => SnapshotReader.Get(_data.Effective, name, fallback);
        public string GetString(string name, string fallback = "") => SnapshotReader.GetString(_data.Effective, name, fallback);
        public double GetDouble(string name, double fallback = 0.0) => SnapshotReader.GetDouble(_data.Effective, name, fallback);
        public float GetFloat(string name, float fallback = 0f) => (float)GetDouble(name, fallback);
        public int GetInt(string name, int fallback = 0) => SnapshotReader.GetInt(_data.Effective, name, fallback);
        public bool GetBool(string name, bool fallback = false) => SnapshotReader.GetBool(_data.Effective, name, fallback);

        public void Set(string name, object value)
        {
            if (!TrySet(name, value, out string err))
                throw new InvalidOperationException(err ?? "parameter mutation failed");
        }

        public bool TrySet(string name, object value, out string error)
        {
            error = null;
            if (!IsAlive)
            {
                error = "mutation handle is stale or detached";
                return false;
            }
            if (string.IsNullOrEmpty(name))
            {
                error = "parameter name is required";
                return false;
            }
            if (_event.IsDecoration && EventManifest.IsReservedDecorationParam(name))
            {
                error = $"cannot mutate reserved carrier field '{name}'";
                return false;
            }
            if (_manifest != null &&
                !_manifest.Params.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))
            {
                error = $"undeclared parameter '{name}' for event '{_manifest.Id}'";
                return false;
            }

            string panelKey = _event.IsDecoration && _manifest != null
                ? Registry.DecorationParams.PanelKey(_manifest, name)
                : name;

            ADOFAI.PropertyInfo pi = null;
            _event.info?.propertiesInfo?.TryGetValue(panelKey, out pi);
            if (!ParamCoercion.TryCoerce(pi, value, out var coerced, out error))
                return false;

            bool hadPrevHost = false;
            object prevHostVal = null;
            bool hadPrevDisabled = false;
            bool prevDisabledVal = false;
            if (pi != null)
            {
                try
                {
                    var liveDict = _event.GetData();
                    if (liveDict != null && liveDict.TryGetValue(panelKey, out prevHostVal)) hadPrevHost = true;
                    if (_event.disabled != null && _event.disabled.TryGetValue(panelKey, out prevDisabledVal)) hadPrevDisabled = true;
                    _event[panelKey] = coerced;
                    if (_event.disabled != null) _event.disabled[panelKey] = false;
                }
                catch (Exception e)
                {
                    error = "failed writing to host event: " + e.Message;
                    return false;
                }
            }

            bool hadPrevRaw = _data.Raw.TryGetValue(name, out var prevRaw);
            bool hadPrevEff = _data.Effective.TryGetValue(name, out var prevEff);
            string prevOrigBody = _data.OriginalBody;

            _data.Raw[name] = StorageValue.Canonical(pi, coerced);
            _data.Effective[name] = EventInstanceData.Unwrap(_data.Raw[name]);
            _data.OriginalBody = null;

            if (_event.IsDecoration)
            {
                try
                {
                    _event["maskingTarget"] = DecorationCarrier.Pack(_data);
                    if (_event.disabled != null) _event.disabled["maskingTarget"] = false;
                }
                catch (Exception e)
                {
                    // Roll back host & data mutations on carrier write failure (F18).
                    if (hadPrevRaw) _data.Raw[name] = prevRaw; else _data.Raw.Remove(name);
                    if (hadPrevEff) _data.Effective[name] = prevEff; else _data.Effective.Remove(name);
                    _data.OriginalBody = prevOrigBody;
                    if (pi != null)
                    {
                        try
                        {
                            if (hadPrevHost) _event[panelKey] = prevHostVal;
                            if (hadPrevDisabled && _event.disabled != null) _event.disabled[panelKey] = prevDisabledVal;
                        }
                        catch { }
                    }
                    error = "failed updating decoration carrier: " + e.Message;
                    return false;
                }
            }

            Editor.EditorPreviewHost.MarkDirty(Uid);
            return true;
        }
    }

    internal static class SnapshotReader
    {
        internal static T Get<T>(IReadOnlyDictionary<string, object> map, string name, T fallback)
        {
            if (string.IsNullOrEmpty(name) || !map.TryGetValue(name, out var val) || val == null)
                return fallback;
            if (val is T typed) return typed;
            var targetType = typeof(T);
            try
            {
                if (targetType.IsEnum)
                {
                    if (val is string es) return (T)Enum.Parse(targetType, es, ignoreCase: true);
                    return (T)Enum.ToObject(targetType, Convert.ToInt32(val, CultureInfo.InvariantCulture));
                }
                if (targetType == typeof(UnityEngine.Vector2))
                {
                    if (val is IList<object> list && list.Count >= 2)
                    {
                        float x = Convert.ToSingle(list[0], CultureInfo.InvariantCulture);
                        float y = Convert.ToSingle(list[1], CultureInfo.InvariantCulture);
                        return (T)(object)new UnityEngine.Vector2(x, y);
                    }
                }
                if (targetType == typeof(UnityEngine.Color))
                {
                    if (TryParseHexColor(val.ToString(), out var parsedHex))
                        return (T)(object)parsedHex;
                    string hex = val.ToString();
                    if (!string.IsNullOrEmpty(hex) && UnityEngine.ColorUtility.TryParseHtmlString(hex.StartsWith("#") ? hex : "#" + hex, out var col))
                        return (T)(object)col;
                }
                return (T)Convert.ChangeType(val, targetType, CultureInfo.InvariantCulture);
            }
            catch { return fallback; }
        }

        private static bool TryParseHexColor(string s, out UnityEngine.Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            string hex = s.Trim();
            if (hex.StartsWith("#", StringComparison.Ordinal)) hex = hex.Substring(1);
            if (hex.Length == 3 || hex.Length == 4)
            {
                var chars = new char[hex.Length * 2];
                for (int i = 0; i < hex.Length; i++) { chars[i * 2] = hex[i]; chars[i * 2 + 1] = hex[i]; }
                hex = new string(chars);
            }
            if (hex.Length != 6 && hex.Length != 8) return false;
            if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint packed))
                return false;
            if (hex.Length == 6)
            {
                color = new UnityEngine.Color(
                    ((packed >> 16) & 0xFF) / 255f,
                    ((packed >> 8) & 0xFF) / 255f,
                    (packed & 0xFF) / 255f,
                    1f);
            }
            else
            {
                color = new UnityEngine.Color(
                    ((packed >> 24) & 0xFF) / 255f,
                    ((packed >> 16) & 0xFF) / 255f,
                    ((packed >> 8) & 0xFF) / 255f,
                    (packed & 0xFF) / 255f);
            }
            return true;
        }

        internal static string GetString(IReadOnlyDictionary<string, object> map, string name, string fallback)
        {
            if (string.IsNullOrEmpty(name) || !map.TryGetValue(name, out var val) || val == null)
                return fallback;
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? fallback;
        }

        internal static double GetDouble(IReadOnlyDictionary<string, object> map, string name, double fallback)
        {
            if (string.IsNullOrEmpty(name) || !map.TryGetValue(name, out var val) || val == null)
                return fallback;
            try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static int GetInt(IReadOnlyDictionary<string, object> map, string name, int fallback)
        {
            if (string.IsNullOrEmpty(name) || !map.TryGetValue(name, out var val) || val == null)
                return fallback;
            try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        internal static bool GetBool(IReadOnlyDictionary<string, object> map, string name, bool fallback)
        {
            if (string.IsNullOrEmpty(name) || !map.TryGetValue(name, out var val) || val == null)
                return fallback;
            if (val is bool b) return b;
            string s = val.ToString();
            if (bool.TryParse(s, out bool parsed)) return parsed;
            if (s.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }
    }
}
