using System;
using System.Text;
using ADOFAI;
using PEV.Model;

namespace PEV.Storage
{
    /// <summary>
    /// PEV 3 object carrier. Canonical payload lives in the trailing space-separated
    /// "pev3:&lt;base64url&gt;" token of the native tag field on every decoration-family event
    /// (AddDecoration/AddParticle/AddText/AddObject). The legacy pev2 pair
    /// (decorationImage "pev/&lt;id&gt;" + maskingTarget "pev2:&lt;json&gt;") is read-only
    /// compatible and is removed from the live row once a valid v3 carrier exists.
    /// </summary>
    public static class DecorationCarrier
    {
        [Obsolete("Legacy v2 marker; use the trailing tag token.")]
        public const string MarkerPrefix = "pev/";
        public const string DefaultTag = "";
        public const string PayloadPrefix = "pev3:";
        public const string LegacyPayloadPrefix = "pev2:";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static bool IsCarrierType(LevelEventType type) =>
            type == LevelEventType.AddDecoration || type == LevelEventType.AddParticle ||
            type == LevelEventType.AddText || type == LevelEventType.AddObject;

        public static bool IsCarrierTypeName(string eventTypeName)
        {
            if (string.IsNullOrEmpty(eventTypeName)) return false;
            return Enum.TryParse<LevelEventType>(eventTypeName, false, out var type) && IsCarrierType(type);
        }

        /// <summary>Decodes a raw JSON field tuple (for export/dependency scans before LevelData exists).</summary>
        public static EventInstanceData ReadFields(string eventTypeName, string tag, string image, string masking, out string error)
        {
            error = null;
            if (!IsCarrierTypeName(eventTypeName)) return null;
            if (TrySplitTag(tag, out _, out var data, out error)) return data;
            if (!string.Equals(eventTypeName, "AddDecoration", StringComparison.Ordinal)) return null;
            return ReadLegacy(image, masking, out error);
        }

        [Obsolete("Legacy v2 marker; new rows keep decorationImage empty unless it is a real image.")]
        public static string MarkerFor(EventManifest manifest) =>
            manifest == null ? MarkerPrefix + "unknown" : MarkerPrefix + manifest.Id;

        /// <summary>Encodes compact UTF-8 JSON bytes into unpadded URL-safe Base64.</summary>
        public static string EncodeBase64Url(string json)
        {
            string result = Convert.ToBase64String(Encoding.UTF8.GetBytes(json ?? ""));
            return result.Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        public static bool TryDecodeBase64Url(string text, out string json, out string error)
        {
            json = null;
            error = null;
            if (string.IsNullOrEmpty(text)) { error = "empty pev3 payload"; return false; }
            foreach (char c in text)
                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_'))
                { error = "invalid base64url character"; return false; }
            try
            {
                string padded = text.Replace('-', '+').Replace('_', '/');
                switch (padded.Length % 4)
                {
                    case 0: break;
                    case 2: padded += "=="; break;
                    case 3: padded += "="; break;
                    default: error = "invalid base64url length"; return false;
                }
                byte[] bytes = Convert.FromBase64String(padded);
                json = StrictUtf8.GetString(bytes);
                return true;
            }
            catch (Exception e) { error = "base64url decode failed: " + e.Message; return false; }
        }

        public static string Pack(EventInstanceData data) =>
            PayloadPrefix + EncodeBase64Url(data?.ToPayload() ?? "{}");

        /// <summary>
        /// Splits a trailing pev3 token from a native tag. Returns true only when the last
        /// space-separated token starts with pev3:. A malformed token remains a recognized
        /// read-only payload (its original bytes are kept verbatim by the placeholder).
        /// </summary>
        public static bool TrySplitTag(string rawTag, out string userTag, out EventInstanceData data, out string error)
        {
            userTag = rawTag ?? string.Empty;
            data = null;
            error = null;
            string raw = rawTag ?? string.Empty;
            string trimmed = raw.TrimEnd(' ');
            int sep = trimmed.LastIndexOf(' ');
            string token = sep >= 0 ? trimmed.Substring(sep + 1) : trimmed;
            if (!token.StartsWith(PayloadPrefix, StringComparison.Ordinal)) return false;
            userTag = StripTrailingProtocolTokens(sep >= 0 ? trimmed.Substring(0, sep) : string.Empty);
            if (!TryDecodeBase64Url(token.Substring(PayloadPrefix.Length), out string json, out error) ||
                (data = EventInstanceData.ParseBody(json, out error)) == null)
            {
                data = new EventInstanceData
                {
                    UnparsedPayload = token,
                    RawCarrierToken = token,
                    IsPlaceholder = true
                };
                return true;
            }
            data.RawCarrierToken = token;
            return true;
        }

        public static string StripTagPayload(string rawTag)
        {
            return TrySplitTag(rawTag, out string user, out _, out _) ? user : (rawTag ?? string.Empty);
        }

        private static string StripTrailingProtocolTokens(string text)
        {
            string current = text ?? string.Empty;
            while (true)
            {
                string trimmed = current.TrimEnd(' ');
                int sep = trimmed.LastIndexOf(' ');
                string token = sep >= 0 ? trimmed.Substring(sep + 1) : trimmed;
                if (!token.StartsWith(PayloadPrefix, StringComparison.Ordinal))
                    return current.TrimEnd(' ');
                current = sep >= 0 ? trimmed.Substring(0, sep) : string.Empty;
            }
        }

        public static string ComposeSerializedTag(string userTag, string token)
        {
            string user = (userTag ?? string.Empty).TrimEnd(' ');
            return user.Length == 0 ? token ?? string.Empty : user + " " + token;
        }

        public static string SerializedTag(LevelEvent ev, EventInstanceData data)
        {
            string token = data != null && data.IsPlaceholder && data.RawCarrierToken != null
                ? RetargetPlaceholderToken(data.RawCarrierToken, data.Uid)
                : Pack(data);
            return ComposeSerializedTag(StripTagPayload(ev?.GetString("tag") ?? ""), token);
        }

        private static string RetargetPlaceholderToken(string rawToken, string newUid)
        {
            if (string.IsNullOrEmpty(rawToken) || string.IsNullOrEmpty(newUid) ||
                !rawToken.StartsWith(PayloadPrefix, StringComparison.Ordinal) ||
                !TryDecodeBase64Url(rawToken.Substring(PayloadPrefix.Length), out string json, out _)) return rawToken;
            string patched = EventInstanceData.PatchUidInRawJson(json, newUid);
            return patched == null ? rawToken : PayloadPrefix + EncodeBase64Url(patched);
        }

        public static bool TryRead(LevelEvent ev, out EventInstanceData data, out string error)
        {
            data = null;
            error = null;
            if (ev == null || !IsCarrierType(ev.eventType)) return false;
            if (TrySplitTag(ev.GetString("tag") ?? "", out _, out data, out error)) return true;
            if (ev.eventType != LevelEventType.AddDecoration) return false;
            data = ReadLegacy(ev.GetString("decorationImage"), ev.GetString("maskingTarget"), out error);
            return data != null;
        }

        public static EventInstanceData Read(LevelEvent ev, out string error) =>
            TryRead(ev, out var data, out error) ? data : null;

        public static bool IsOurs(LevelEvent row) => row != null && TryRead(row, out _, out _);

        /// <summary>Legacy v2 carrier decoder. Kept forever for old charts and old tests.</summary>
        public static EventInstanceData ReadLegacy(string decorationImage, string maskingTarget, out string error)
        {
            error = null;
            if (!IsLegacyMarker(decorationImage) || maskingTarget == null ||
                !maskingTarget.StartsWith(LegacyPayloadPrefix, StringComparison.Ordinal)) return null;
            string body = maskingTarget.Substring(LegacyPayloadPrefix.Length);
            var data = EventInstanceData.ParseBody(body, out error);
            if (data == null)
                data = new EventInstanceData { OriginalBody = body, UnparsedPayload = maskingTarget, IsPlaceholder = true };
            else if (decorationImage != MarkerPrefix + data.Id)
            {
                error = $"decoration marker '{decorationImage}' does not match '{data.Id}'";
                data.IsPlaceholder = true;
            }
            data.DecorationImage = decorationImage;
            return data;
        }

        [Obsolete("Legacy v2 helper.")]
        public static EventInstanceData Read(string decorationImage, string maskingTarget, out string error) =>
            ReadLegacy(decorationImage, maskingTarget, out error);

        [Obsolete("Legacy v2 helper.")]
        public static bool IsOurs(string decorationImage) => IsLegacyMarker(decorationImage);

        [Obsolete("Legacy v2 helper.")]
        public static bool IsOurs(string image, string maskingTarget) =>
            ReadLegacy(image, maskingTarget, out _) != null;

        [Obsolete("Legacy v2 helper.")]
        public static bool TryUnpack(string maskingTarget, out EventInstanceData data)
        {
            data = null;
            if (string.IsNullOrEmpty(maskingTarget) ||
                !maskingTarget.StartsWith(LegacyPayloadPrefix, StringComparison.Ordinal)) return false;
            data = EventInstanceData.ParseBody(maskingTarget.Substring(LegacyPayloadPrefix.Length), out _);
            return data != null;
        }

        private static bool IsLegacyMarker(string image) =>
            !string.IsNullOrEmpty(image) && image.StartsWith(MarkerPrefix, StringComparison.Ordinal);
    }
}
