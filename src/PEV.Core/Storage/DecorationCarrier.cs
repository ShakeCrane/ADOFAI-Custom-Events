using System;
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
            string body = maskingTarget.Substring(PayloadPrefix.Length).Trim();
            data = EventInstanceData.ParseBody(body, out _);
            return data != null;
        }

        public static bool IsOurs(string decorationImage) =>
            !string.IsNullOrEmpty(decorationImage) &&
            decorationImage.StartsWith(MarkerPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
