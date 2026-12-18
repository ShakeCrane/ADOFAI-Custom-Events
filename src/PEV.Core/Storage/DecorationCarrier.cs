using System;
using ADOFAI;
using PEV.Model;

namespace PEV.Storage
{
    /// <summary>
    /// Marks a native AddDecoration row as a PEV v2.0 custom decoration carrier.
    /// decorationImage carries the deterministic non-existent marker "pev/<eventId>",
    /// maskingTarget carries "pev2:<compact-json>", and tag defaults to empty string.
    /// </summary>
    public static class DecorationCarrier
    {
        public const string MarkerPrefix = "pev/";
        public const string DefaultTag = "";
        public const string PayloadPrefix = "pev2:";

        public static string MarkerFor(EventManifest manifest) =>
            manifest == null ? MarkerPrefix + "unknown" : manifest.DecorationMarker;

        public static string Pack(EventInstanceData data) =>
            PayloadPrefix + (data?.ToPayload() ?? "{}");

        public static bool TryUnpack(string maskingTarget, out EventInstanceData data)
        {
            data = null;
            if (string.IsNullOrEmpty(maskingTarget)) return false;
            if (!maskingTarget.StartsWith(PayloadPrefix, StringComparison.Ordinal)) return false;
            string body = maskingTarget.Substring(PayloadPrefix.Length);
            data = EventInstanceData.ParseBody(body, out _);
            return data != null;
        }

        // A path alone is only a candidate: ordinary charts can use e.g. pev/logo.png.
        public static bool IsOurs(string decorationImage) =>
            !string.IsNullOrEmpty(decorationImage) &&
            decorationImage.StartsWith(MarkerPrefix, StringComparison.Ordinal);

        public static bool IsOurs(LevelEvent row) => row != null && row.eventType == LevelEventType.AddDecoration &&
            IsOurs(row.GetString("decorationImage"), row.GetString("maskingTarget"));

        public static bool IsOurs(string image, string maskingTarget) =>
            Read(image, maskingTarget, out _) is EventInstanceData data && !data.IsPlaceholder;

        // null = vanilla; a damaged pair remains attached read-only, without repairing either field.
        internal static EventInstanceData Read(string image, string maskingTarget, out string error)
        {
            error = null;
            if (!IsOurs(image) || maskingTarget == null || !maskingTarget.StartsWith(PayloadPrefix, StringComparison.Ordinal))
                return null;
            string body = maskingTarget.Substring(PayloadPrefix.Length);
            var data = EventInstanceData.ParseBody(body, out error);
            if (data == null)
                data = new EventInstanceData { OriginalBody = body, UnparsedPayload = maskingTarget, IsPlaceholder = true };
            else if (image != MarkerPrefix + data.Id)
            {
                error = $"decoration marker '{image}' does not match '{data.Id}'";
                data.IsPlaceholder = true;
            }
            data.DecorationImage = image;
            return data;
        }
    }
}
