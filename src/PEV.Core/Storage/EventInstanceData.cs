using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PEV.Storage
{
    /// <summary>
    /// The persisted shape of one placed custom event. Everything here is authoritative:
    /// raw holds every key the file contained, including ones the current manifest no
    /// longer declares. That is what makes "only grow" migration work.
    /// </summary>
    public class EventInstanceData
    {
        public const string Prefix = "@PEV1";

        public string Id;
        public string Version = "1.0.0";
        public string Uid;
        public Dictionary<string, JToken> Raw = new Dictionary<string, JToken>(StringComparer.Ordinal);
        private HashSet<string> _declared;
        private JObject _extra;

        internal bool IsDeclared(string name) => _declared == null || _declared.Contains(name);

        /// <summary>
        /// Set when this instance stands in for a payload we could not resolve (missing
        /// package, newer major version, unreadable body). A placeholder is shown on the
        /// track so the author does not think their events vanished, but it is never
        /// executed and never rewritten: ToComment returns the original bytes verbatim.
        /// </summary>
        public bool IsPlaceholder;

        /// <summary>Why this payload could not be resolved. Shown in the editor.</summary>
        public string PlaceholderReason;

        /// <summary>Verbatim comment this placeholder stands for. Written back untouched.</summary>
        public string OriginalComment;

        /// <summary>Values as they should be shown in the editor (defaults filled in).</summary>
        public Dictionary<string, object> Effective { get; private set; } = new Dictionary<string, object>();

        public static bool LooksLikeOurs(string comment)
        {
            return comment != null && comment.StartsWith(Prefix, StringComparison.Ordinal) &&
                (comment.Length == Prefix.Length || char.IsWhiteSpace(comment[Prefix.Length]) || comment[Prefix.Length] == '{');
        }

        /// <summary>
        /// Parses the comment body. Returns null when the payload is unreadable; callers
        /// must then leave the original comment untouched.
        /// </summary>
        public static EventInstanceData Parse(string comment, out string error)
        {
            error = null;
            if (!LooksLikeOurs(comment))
            {
                error = "not a PEV comment";
                return null;
            }
            return ParseBody(comment.Substring(Prefix.Length).Trim(), out error);
        }

        internal static EventInstanceData ParseBody(string body, out string error)
        {
            error = null;
            if (body.Length == 0)
            {
                error = "empty payload";
                return null;
            }

            JObject root;
            try
            {
                root = JsonConvert.DeserializeObject<JObject>(body,
                    new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
            }
            catch (Exception e) { error = "payload is not valid JSON: " + e.Message; return null; }

            try
            {
                if (root?["id"]?.Type != JTokenType.String)
                {
                    error = "payload id must be a string";
                    return null;
                }
                var data = new EventInstanceData
                {
                    Id = root.Value<string>("id"),
                    Version = root.Value<string>("v") ?? "1.0.0",
                    Uid = root.Value<string>("uid")
                };
                if (string.IsNullOrWhiteSpace(data.Id))
                {
                    error = "payload has no id";
                    return null;
                }
                if (root["p"] != null && !(root["p"] is JObject))
                {
                    error = "payload parameters must be an object";
                    return null;
                }
                if (root["p"] is JObject p)
                    foreach (var prop in p.Properties())
                        data.Raw[prop.Name] = prop.Value;

                root.Remove("id");
                root.Remove("v");
                root.Remove("uid");
                root.Remove("p");
                if (root.Count > 0) data._extra = root;
                return data;
            }
            catch (Exception e) { error = "invalid payload fields: " + e.Message; return null; }
        }

        /// <summary>
        /// Fills in defaults for params the instance does not carry, without dropping
        /// anything the instance does carry.
        /// </summary>
        public void Materialize(IEnumerable<Model.ParamSpec> specs)
        {
            Effective = new Dictionary<string, object>(StringComparer.Ordinal);
            _declared = new HashSet<string>(StringComparer.Ordinal);

            foreach (var spec in specs ?? Enumerable.Empty<Model.ParamSpec>())
            {
                _declared.Add(spec.Name);
                if (Raw.TryGetValue(spec.Name, out var token))
                    Effective[spec.Name] = ToPlain(token);
                else
                    Effective[spec.Name] = ClonePlain(spec.Default);
            }

            // Unknown-to-the-manifest keys are preserved verbatim but still readable.
            foreach (var kv in Raw)
                if (!Effective.ContainsKey(kv.Key))
                    Effective[kv.Key] = ToPlain(kv.Value);
        }

        /// <summary>
        /// Serializes back to a comment body. Every key in Raw is written, so an event
        /// authored against a newer manifest keeps its data when opened with an older one.
        /// </summary>
        public string ToComment()
        {
            // A placeholder stands for a payload we could not interpret. Rebuilding it from
            // Raw would silently normalise data we do not understand, so hand back the
            // original bytes untouched.
            if (IsPlaceholder && !string.IsNullOrEmpty(OriginalComment))
                return OriginalComment;

            return Prefix + " " + ToPayload();
        }

        internal string ToPayload()
        {
            var p = new JObject();
            foreach (var kv in Raw)
                p[kv.Key] = kv.Value;

            var root = _extra == null ? new JObject() : (JObject)_extra.DeepClone();
            root["id"] = Id;
            root["v"] = Version;
            if (!string.IsNullOrEmpty(Uid)) root["uid"] = Uid;
            root["p"] = p;

            return root.ToString(Formatting.None);
        }

        /// <summary>
        /// Deep copy with a fresh uid. A copied editor event must NOT share the original's
        /// uid: both would write the same comment on save and one would silently win.
        /// </summary>
        public EventInstanceData Clone(string newUid)
        {
            var copy = new EventInstanceData
            {
                Id = Id,
                Version = Version,
                Uid = newUid,
                _declared = _declared,
                _extra = _extra,
                IsPlaceholder = IsPlaceholder,
                PlaceholderReason = PlaceholderReason,
                OriginalComment = OriginalComment
            };
            foreach (var kv in Raw)
                copy.Raw[kv.Key] = kv.Value?.DeepClone();
            copy.Effective = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in Effective)
                copy.Effective[kv.Key] = ClonePlain(kv.Value);
            return copy;
        }

        /// <summary>Updates a raw value, keeping it in both the raw and effective views.</summary>
        public void Set(string name, object value) => Set(name, value, null);

        public void Set(string name, object value, ADOFAI.PropertyInfo info)
        {
            Raw[name] = value == null ? JValue.CreateNull() : StorageValue.Canonical(info, value);
            Effective[name] = value;
        }

        private static object ClonePlain(object value)
        {
            if (value is List<object> list)
            {
                var copy = new List<object>(list.Count);
                foreach (var item in list) copy.Add(ClonePlain(item));
                return copy;
            }
            if (value is Dictionary<string, object> dict)
            {
                var copy = new Dictionary<string, object>(dict.Count, StringComparer.Ordinal);
                foreach (var kv in dict) copy[kv.Key] = ClonePlain(kv.Value);
                return copy;
            }
            return value;
        }

        public bool TryGet(string name, out object value) => Effective.TryGetValue(name, out value);

        public float GetFloat(string name, float fallback = 0f)
        {
            if (!Effective.TryGetValue(name, out var v) || v == null) return fallback;
            try { return Convert.ToSingle(v); } catch { return fallback; }
        }

        public string GetString(string name) =>
            Effective.TryGetValue(name, out var v) ? v?.ToString() : null;

        private static object ToPlain(JToken t)
        {
            switch (t.Type)
            {
                case JTokenType.Float: return ((JValue)t).Value;
                case JTokenType.Integer: return ((JValue)t).Value;
                case JTokenType.Boolean: return t.Value<bool>();
                case JTokenType.String: return t.ToString();
                case JTokenType.Null: return null;
                default: return t.ToObject<object>();
            }
        }
    }
}
