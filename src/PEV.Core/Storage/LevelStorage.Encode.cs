using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ADOFAI;
using HarmonyLib;

namespace PEV.Storage
{
    public static partial class LevelStorage
    {
        // Exact identity disambiguates even adjacent instances with the same floor and type.
        // No extra property is injected into the game's output.
        private static readonly ConditionalWeakTable<Dictionary<string, object>, LevelEvent> EncodedBy =
            new ConditionalWeakTable<Dictionary<string, object>, LevelEvent>();

        [HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.Encode))]
        private static class TrackEncodedRow
        {
            private static void Postfix(LevelEvent __instance, Dictionary<string, object> __result)
            {
                if (__result != null && TryGetData(__instance, out _)) EncodedBy.Add(__result, __instance);
            }
        }

        internal static void WriteCarrier(LevelEvent ev, EventInstanceData data)
        {
            if (ev == null || data == null) return;
            // Live rows keep only the human tag and native fields. The token is materialized
            // by TagEncodePatch only for LevelEvent.Encode, so Inspector/list/native tags stay clean.
            string rawTag = ev.GetString("tag") ?? string.Empty;
            string userTag = DecorationCarrier.StripTagPayload(rawTag);
            if (!string.Equals(rawTag, userTag, StringComparison.Ordinal)) ev["tag"] = userTag;

            string image = ev.GetString("decorationImage") ?? string.Empty;
            string mask = ev.GetString("maskingTarget") ?? string.Empty;
            if (ev.eventType == LevelEventType.AddDecoration)
            {
                // Only remove the exact legacy virtual marker. A real user image path is sacred.
                if (image == DecorationCarrier.MarkerPrefix + (data.Id ?? string.Empty) &&
                    string.Equals(data.DecorationImage, image, StringComparison.Ordinal))
                    ev["decorationImage"] = string.Empty;
                var legacy = DecorationCarrier.ReadLegacy(image, mask, out _);
                if (legacy != null && legacy.UnparsedPayload == null && image == DecorationCarrier.MarkerPrefix + (legacy.Id ?? string.Empty))
                {
                    ev["maskingTarget"] = string.Empty;
                }
            }
            data.DecorationImage = null;
        }

        private sealed class EncodedTagState
        {
            internal string LiveTag;
            internal bool LiveDisabled;
            internal bool HadDisabled;
            internal bool Changed;
        }

        /// <summary>
        /// Puts the pev3 token into the encoded decoration rows only (never into live rows).
        /// Called from the LevelData.EncodeToDictionary postfix, after the game encoded fields.
        /// </summary>
        internal static void MaterializeEncodedDecorationTags(LevelData level, Dictionary<string, object> result)
        {
            if (level?.decorations == null || result == null) return;
            if (!result.TryGetValue("decorations", out var raw) || !(raw is System.Collections.IList rows)) return;
            int rowIndex = 0;
            for (int i = 0; i < level.decorations.Count && rowIndex < rows.Count; i++)
            {
                var ev = level.decorations[i];
                if (ev == null) continue;
                bool active = true;
                try { if (ev.info != null) active = ev.info.isActive; } catch { active = true; }
                if (!active) continue;
                if (!(rows[rowIndex] is Dictionary<string, object> row)) { rowIndex++; continue; }
                if (EncodedBy.TryGetValue(row, out var mapped) && !ReferenceEquals(mapped, ev))
                {
                    rowIndex++;
                    continue;
                }
                if (ev.IsDecoration && TryGetData(ev, out var data) && DecorationCarrier.IsCarrierType(ev.eventType))
                    row["tag"] = DecorationCarrier.SerializedTag(ev, data);
                rowIndex++;
            }
        }

        /// <summary>Materializes the pev3 token in the encoded tag only; live rows and Inspector stay clean.</summary>
        [HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.Encode))]
        private static class TagEncodePatch
        {
            private static void Prefix(LevelEvent __instance, out EncodedTagState __state)
            {
                __state = null;
                if (__instance == null || !__instance.IsDecoration ||
                    !TryGetData(__instance, out var data)) return;
                __state = new EncodedTagState { LiveTag = __instance.GetString("tag") ?? string.Empty };
                if (__instance.disabled != null && __instance.disabled.TryGetValue("tag", out bool liveDisabled))
                { __state.HadDisabled = true; __state.LiveDisabled = liveDisabled; }
                string serialized = DecorationCarrier.SerializedTag(__instance, data);
                if (serialized == __state.LiveTag) return;
                __instance["tag"] = serialized;
                if (__instance.disabled != null) __instance.disabled["tag"] = false;
                __state.Changed = true;
            }

            private static void Postfix(LevelEvent __instance, EncodedTagState __state)
            {
                if (__state == null || !__state.Changed || __instance == null) return;
                __instance["tag"] = __state.LiveTag;
                RestoreDisabled(__instance, __state);
            }

            private static void Finalizer(LevelEvent __instance, EncodedTagState __state)
            {
                if (__state == null || !__state.Changed || __instance == null) return;
                try { __instance["tag"] = __state.LiveTag; } catch { }
                try { RestoreDisabled(__instance, __state); } catch { }
            }

            private static void RestoreDisabled(LevelEvent ev, EncodedTagState state)
            {
                if (ev.disabled == null) return;
                if (state.HadDisabled) ev.disabled["tag"] = state.LiveDisabled;
                else ev.disabled.Remove("tag");
            }
        }

        private static bool TryBoundDecoration(LevelEvent ev, out EventInstanceData data)
        {
            if (TryGetData(ev, out data)) return true;
            if (ev != null && ManagedRows.TryGetValue(ev, out _))
                throw new InvalidOperationException($"Unbound decoration at floor {ev.floor}");
            return false;
        }

        public static void SyncDecorations(LevelData level)
        {
            EnsureUniqueIdentities(level);
            if (level?.decorations == null) return;
            foreach (var ev in level.decorations)
            {
                if (!TryBoundDecoration(ev, out var data)) continue;
                if (!ev.IsDecoration || !DecorationCarrier.IsCarrierType(ev.eventType))
                    throw new InvalidOperationException($"Decoration carrier type changed for '{data.Uid}'");
                if (!data.IsPlaceholder)
                {
                    if (!TryProvider(ev, data, out var manifest))
                        throw new InvalidOperationException($"Invalid decoration provider for '{data.Uid}'");
                    ReadBackParams(ev, manifest, data);
                }
                WriteCarrier(ev, data);
            }
        }

        private static bool MatchesRow(LevelEvent ev, Dictionary<string, object> row)
        {
            if (row == null || !row.TryGetValue("eventType", out var type) ||
                (type?.ToString() != ev.eventType.ToString() && type?.ToString() != ((int)ev.eventType).ToString()) ||
                (EncodedBy.TryGetValue(row, out var origin) && !ReferenceEquals(origin, ev))) return false;
            return row.TryGetValue("floor", out var floor) ? floor is int f && f == ev.floor : ev.floor == -1;
        }

        private static bool Flag(Dictionary<string, object> row, string key, bool expected, bool fallback) =>
            row.TryGetValue(key, out var value) ? value is bool b && b == expected : fallback == expected;

        private static bool MatchesDecoration(LevelEvent ev, Dictionary<string, object> row, EventInstanceData data)
        {
            if (!ev.IsDecoration || !DecorationCarrier.IsCarrierType(ev.eventType) || !MatchesRow(ev, row)) return false;
            string expectedTag = DecorationCarrier.SerializedTag(ev, data);
            if (!row.TryGetValue("tag", out var encoded) || !(encoded is string actualTag) || actualTag != expectedTag) return false;
            string liveMask = ev.GetString("maskingTarget") ?? "";
            bool hasRowMask = row.TryGetValue("maskingTarget", out var encodedMask);
            if (hasRowMask ? !(encodedMask is string rowMask) || rowMask != liveMask : liveMask.Length != 0) return false;
            string liveImage = ev.GetString("decorationImage") ?? "";
            bool hasRowImage = row.TryGetValue("decorationImage", out var encodedImage);
            if (hasRowImage ? !(encodedImage is string rowImage) || rowImage != liveImage : liveImage.Length != 0) return false;
            return
                Flag(row, "active", ev.active, true) && Flag(row, "visible", ev.visible, true) && Flag(row, "locked", ev.locked, false);
        }

        public static void ValidateDecorations(LevelData level, Dictionary<string, object> root)
        {
            if (level?.decorations == null || !level.decorations.Any(e => TryBoundDecoration(e, out _))) return;
            if (root == null || !root.TryGetValue("decorations", out var raw) || !(raw is List<Dictionary<string, object>> rows))
                throw new InvalidOperationException("Missing or unsupported decorations output");
            int i = 0;
            foreach (var ev in level.decorations)
            {
                if (ev == null) continue;
                if (TryBoundDecoration(ev, out var data))
                {
                    if (i >= rows.Count || !MatchesDecoration(ev, rows[i], data))
                        throw new InvalidOperationException($"Missing or changed decoration '{data.Uid}' at index {i}");
                }
                else if (ev.info?.isActive != true) continue;
                ++i;
            }
            if (i != rows.Count) throw new InvalidOperationException("Unexpected encoded decoration count");
        }

        private static bool NumericAction(Dictionary<string, object> row) => row != null &&
            row.TryGetValue("eventType", out var type) && int.TryParse(type?.ToString(), out var id) && IsVirtualTypeRange(id);

        private static Dictionary<string, object> BakeAction(LevelEvent ev, EventInstanceData data)
        {
            if (!data.IsPlaceholder)
            {
                if (!TryProvider(ev, data, out var manifest))
                    throw new InvalidOperationException($"Invalid action provider for '{data.Uid}'");
                ReadBackParams(ev, manifest, data);
            }
            var comment = new Dictionary<string, object>
            {
                ["eventType"] = "EditorComment",
                ["comment"] = data.ToComment()
            };
            if (ev.floor != -1) comment["floor"] = ev.floor;
            if (!ev.active) comment["active"] = false;
            if (!ev.visible) comment["visible"] = false;
            if (ev.locked) comment["locked"] = true;
            return comment;
        }

        public static BakeSummary Bake(LevelData level, List<Dictionary<string, object>> encodedActions)
        {
            var summary = new BakeSummary();
            EnsureUniqueIdentities(level);
            bool managed = level?.levelEvents?.Any(e => e != null && (TryGetData(e, out _) || IsVirtual(e))) == true;
            if (!managed && encodedActions?.Any(NumericAction) != true) return summary;
            if (encodedActions == null) throw new InvalidOperationException("Missing actions output");
            var changes = new Dictionary<int, Dictionary<string, object>>();
            int i = 0;
            // Mirror the host's stable floor order. Missing rows cannot shift the association
            // to another instance on the same floor. Do not rewrite the output until all pass.
            foreach (var ev in level.levelEvents.Where(e => e != null).OrderBy(e => e.floor))
            {
                if (TryGetData(ev, out var data))
                {
                    if (i >= encodedActions.Count || !MatchesRow(ev, encodedActions[i]))
                        throw new InvalidOperationException($"Missing or changed action '{data.Uid}' at index {i}");
                    changes.Add(i, BakeAction(ev, data));
                }
                else if (IsVirtual(ev)) throw new InvalidOperationException($"Unbound virtual action at floor {ev.floor}");
                else if (ev.info?.isActive != true) continue;
                else if (i < encodedActions.Count && NumericAction(encodedActions[i]))
                    throw new InvalidOperationException($"Unmatched virtual action at index {i}");
                ++i;
            }
            if (i != encodedActions.Count) throw new InvalidOperationException("Unexpected encoded action count");
            foreach (var change in changes) encodedActions[change.Key] = change.Value;
            summary.Written = summary.RemovedStale = changes.Count;
            return summary;
        }
    }
}
