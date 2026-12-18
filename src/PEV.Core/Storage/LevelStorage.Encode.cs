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

        private static void WriteCarrier(LevelEvent ev, EventInstanceData data)
        {
            string payload = DecorationCarrier.Pack(data);
            if (ev.GetString("maskingTarget") != payload) ev["maskingTarget"] = payload;
            if (ev.disabled != null) ev.disabled["maskingTarget"] = false;
            if (data.DecorationImage == null) data.DecorationImage = ev.GetString("decorationImage");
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
                if (ev.eventType != LevelEventType.AddDecoration ||
                    (data.DecorationImage != null && ev.GetString("decorationImage") != data.DecorationImage))
                    throw new InvalidOperationException($"Decoration marker changed for '{data.Uid}'");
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
            if (ev.eventType != LevelEventType.AddDecoration || !MatchesRow(ev, row) ||
                !row.TryGetValue("decorationImage", out var image) || !(image is string marker) ||
                marker != data.DecorationImage || marker != ev.GetString("decorationImage") ||
                !row.TryGetValue("maskingTarget", out var masking) || !(masking is string payload) ||
                payload != DecorationCarrier.Pack(data) || payload != ev.GetString("maskingTarget")) return false;
            string tag = ev.GetString("tag") ?? "";
            return (row.TryGetValue("tag", out var encoded) ? encoded as string == tag : tag.Length == 0) &&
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
