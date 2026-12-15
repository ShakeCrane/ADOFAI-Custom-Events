using System;

namespace PEV.Storage
{
    /// <summary>
    /// Marks a native AddDecoration row as a PEV event carrier, and carries its payload.
    ///
    /// The row has to stay a genuine AddDecoration: vanilla decodes decorations by looking
    /// the eventType up in its own table, and an unknown type leaves `info` null, which
    /// throws on the very next line of LevelData.Decode. Keeping the type also buys the
    /// behaviour we want — scrDecorationManager indexes the row and builds a scrVisualDecoration
    /// for it, so MoveDecorations can find it by tag and the editor gizmo can drag it, with
    /// no code of ours in that path.
    ///
    /// Two fields carry the identity:
    ///   decorationImage = "pev/field"   the marker. Points at a file that does not exist,
    ///                                  so vanilla loads null, draws nothing, does not throw.
    ///   maskingTarget   = the payload    the only AddDecoration property that is both
    ///                                  hidden (control: Hidden) and encoded. Nothing reads
    ///                                  it while masking is off, and LevelEvent round-trips it.
    /// </summary>
    public static class DecorationCarrier
    {
        /// <summary>Marker image path. Not a real file, by design.</summary>
        public const string ImageMarker = "pev/field";

        /// <summary>
        /// Every carrier marker starts with this. The suffix identifies which package owns the
        /// row, because more than one decoration-backed package can be installed at once.
        /// </summary>
        public const string MarkerPrefix = "pev/";

        /// <summary>
        /// The marker a package's rows carry.
        ///
        /// Each decoration-backed package needs its own, since the properties panel decides
        /// which rows to show by comparing the selected decoration's marker against a literal.
        /// With one shared marker every package's parameters appear on every package's rows.
        /// The default is the original marker, so charts and packages written before the
        /// suffix existed keep working unchanged.
        /// </summary>
        public static string MarkerFor(PEV.Model.EventManifest manifest)
        {
            if (manifest == null) return ImageMarker;
            if (!string.IsNullOrEmpty(manifest.DecorationMarker)) return manifest.DecorationMarker;
            return ImageMarker;
        }

        /// <summary>Default for packages without an explicit tag declaration: empty, like native decorations.</summary>
        public const string DefaultTag = "";

        /// <summary>Prefix that tells our payload apart from a real masking target.</summary>
        public const string PayloadPrefix = "pev1:";

        /// <summary>
        /// The payload is the event's whole instance body, so a chart reopened anywhere keeps
        /// every parameter. Compact JSON: this string is written once per field, and charts
        /// can hold dozens.
        /// </summary>
        public static string Pack(EventInstanceData data)
        {
            return PayloadPrefix + (data?.ToPayload() ?? "{}");
        }

        public static bool TryUnpack(string maskedTarget, out EventInstanceData data)
        {
            data = null;
            if (string.IsNullOrEmpty(maskedTarget)) return false;
            if (!maskedTarget.StartsWith(PayloadPrefix, StringComparison.Ordinal)) return false;

            string body = maskedTarget.Substring(PayloadPrefix.Length).Trim();
            data = EventInstanceData.ParseBody(body, out _);
            return data != null;
        }

        public static bool IsOurs(string decorationImage)
        {
            // Any carrier marker counts, not one fixed string: several packages can be
            // installed, each with its own suffix, and restore has to recognise them all.
            return !string.IsNullOrEmpty(decorationImage) &&
                   decorationImage.StartsWith(MarkerPrefix, StringComparison.OrdinalIgnoreCase);
        }
    }
}
