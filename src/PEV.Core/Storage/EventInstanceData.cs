using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;
using PEV.Model;

namespace PEV.Storage
{
    /// <summary>Canonical persisted data for one custom event or decoration instance.</summary>
    public sealed class EventInstanceData
    {
        public const string CommentPrefix = "@PEV2 ";

        public string Id;
        public string Version;
        public string Uid;
        public Dictionary<string, JToken> Raw = new Dictionary<string, JToken>(StringComparer.Ordinal);
        public Dictionary<string, object> Effective = new Dictionary<string, object>(StringComparer.Ordinal);
        public string UnparsedPayload;
        public bool IsPlaceholder;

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
                        Effective[spec.Name] = spec.Default;
                }
            }
            foreach (var kv in Raw)
                if (!Effective.ContainsKey(kv.Key))
                    Effective[kv.Key] = Unwrap(kv.Value);
        }

        public EventInstanceData Clone(string newUid = null)
        {
            var copy = new EventInstanceData
            {
                Id = Id,
                Version = Version,
                Uid = newUid ?? Uid,
                UnparsedPayload = UnparsedPayload,
                IsPlaceholder = IsPlaceholder
            };
            foreach (var kv in Raw) copy.Raw[kv.Key] = kv.Value?.DeepClone();
            foreach (var kv in Effective) copy.Effective[kv.Key] = CloneValue(kv.Value);
            return copy;
        }

        public string ToComment()
        {
            if (UnparsedPayload != null) return UnparsedPayload;
            return CommentPrefix + ToPayload();
        }

        public string ToPayload()
        {
            var obj = new JObject
            {
                ["id"] = Id ?? "",
                ["v"] = Version ?? "2.0.0",
                ["uid"] = Uid ?? ""
            };
            var p = new JObject();
            foreach (var kv in Raw.OrderBy(k => k.Key, StringComparer.Ordinal))
                p[kv.Key] = kv.Value ?? JValue.CreateNull();
            obj["p"] = p;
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
                var obj = JObject.Parse(json);
                string id = obj.Value<string>("id");
                if (string.IsNullOrEmpty(id)) { error = "missing id"; return null; }

                var data = new EventInstanceData
                {
                    Id = id,
                    Version = obj.Value<string>("v") ?? "2.0.0",
                    Uid = obj.Value<string>("uid") ?? ""
                };
                if (obj["p"] is JObject pObj)
                {
                    foreach (var prop in pObj.Properties())
                        data.Raw[prop.Name] = prop.Value.DeepClone();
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

        private static object CloneValue(object value)
        {
            if (value is List<object> list) return list.Select(CloneValue).ToList();
            if (value is JToken tok) return tok.DeepClone();
            return value;
        }
    }

    /// <summary>Read-only contract view of one event/decoration instance.</summary>
    internal class ParamSnapshotImpl : IParamSnapshot
    {
        protected readonly ADOFAI.LevelEvent Event;
        protected readonly EventInstanceData Data;
        protected readonly EventManifest Manifest;

        public EventUid Uid => new EventUid(Data.Uid);
        public string EventId => Data.Id;
        public EventKind Kind => Event != null && Event.IsDecoration ? EventKind.Decoration : EventKind.Action;
        public int? Floor => Event == null || Event.IsDecoration ? (int?)null : Event.floor;
        public bool Enabled => Event == null || Event.active;
        public string Tag
        {
            get
            {
                if (Event == null) return string.Empty;
                try { return Event.GetString("tag") ?? string.Empty; }
                catch { return string.Empty; }
            }
        }
        public IReadOnlyDictionary<string, object> Raw => Data.Effective;

        internal ParamSnapshotImpl(ADOFAI.LevelEvent ev, EventInstanceData data, EventManifest manifest)
        {
            Event = ev;
            Data = data;
            Manifest = manifest;
        }

        public bool Has(string name) => !string.IsNullOrEmpty(name) && Data.Effective.ContainsKey(name);

        public T Get<T>(string name, T fallback = default)
        {
            if (string.IsNullOrEmpty(name) || !Data.Effective.TryGetValue(name, out var val) || val == null)
                return fallback;
            if (val is T typed) return typed;
            try { return (T)Convert.ChangeType(val, typeof(T), CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public string GetString(string name, string fallback = "")
        {
            if (string.IsNullOrEmpty(name) || !Data.Effective.TryGetValue(name, out var val) || val == null)
                return fallback;
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? fallback;
        }

        public double GetDouble(string name, double fallback = 0.0)
        {
            if (string.IsNullOrEmpty(name) || !Data.Effective.TryGetValue(name, out var val) || val == null)
                return fallback;
            try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public float GetFloat(string name, float fallback = 0f) => (float)GetDouble(name, fallback);

        public int GetInt(string name, int fallback = 0)
        {
            if (string.IsNullOrEmpty(name) || !Data.Effective.TryGetValue(name, out var val) || val == null)
                return fallback;
            try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public bool GetBool(string name, bool fallback = false)
        {
            if (string.IsNullOrEmpty(name) || !Data.Effective.TryGetValue(name, out var val) || val == null)
                return fallback;
            if (val is bool b) return b;
            string s = val.ToString();
            if (bool.TryParse(s, out bool parsed)) return parsed;
            if (s.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }
    }

    /// <summary>Mutable contract view used inside editor widgets; writes back to LevelEvent + carrier.</summary>
    internal sealed class ParamMutationImpl : ParamSnapshotImpl, IParamMutation
    {
        internal ParamMutationImpl(ADOFAI.LevelEvent ev, EventInstanceData data, EventManifest manifest)
            : base(ev, data, manifest) { }

        public void Set(string name, object value)
        {
            if (string.IsNullOrEmpty(name) || Event == null) return;
            string panelKey = Event.IsDecoration && Manifest != null
                ? Registry.DecorationParams.PanelKey(Manifest, name)
                : name;

            ADOFAI.PropertyInfo pi = null;
            Event.info?.propertiesInfo?.TryGetValue(panelKey, out pi);
            object coerced = pi != null ? ParamCoercion.Coerce(pi, value) : value;
            Data.Raw[name] = StorageValue.Canonical(pi, coerced);
            Data.Effective[name] = EventInstanceData.Unwrap(Data.Raw[name]);

            if (pi != null)
            {
                try
                {
                    Event[panelKey] = coerced;
                    if (Event.disabled != null) Event.disabled[panelKey] = false;
                }
                catch { }
            }

            if (Event.IsDecoration)
            {
                try
                {
                    Event["maskingTarget"] = DecorationCarrier.Pack(Data);
                    if (Event.disabled != null) Event.disabled["maskingTarget"] = false;
                }
                catch { }
            }

            Editor.EditorPreviewHost.MarkDirty(Uid);
        }
    }
}
