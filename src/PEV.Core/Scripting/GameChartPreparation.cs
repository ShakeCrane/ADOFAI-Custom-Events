using System;
using System.Collections.Generic;
using ADOFAI;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Scripting
{
    internal static partial class GameApi
    {
        internal const int MaxPreparedRows = 1024;
        internal const int MaxPreparedRowsPerChart = 8192;
        internal const int MaxRepeats = 1024;

        private static void ValidatePreparedRow(LevelEvent row)
        {
            switch (row.eventType)
            {
                case LevelEventType.SetSpeed:
                    string field = (SpeedType)row["speedType"] == SpeedType.Bpm ? "beatsPerMinute" : "bpmMultiplier";
                    float speed = row.GetFloat(field);
                    if (float.IsNaN(speed) || float.IsInfinity(speed) || speed < 1e-3f || speed > 1e6f)
                        throw new ArgumentException(field + " must be between 0.001 and 1000000");
                    break;
                case LevelEventType.RepeatEvents:
                    bool beats = (RepeatType)row["repeatType"] == RepeatType.Beat;
                    int count = row.GetInt(beats ? "repetitions" : "floorCount");
                    if (count < 0 || count > MaxRepeats)
                        throw new ArgumentException("invalid repeat count");
                    if (beats)
                    {
                        float interval = row.GetFloat("interval");
                        if (float.IsNaN(interval) || float.IsInfinity(interval) || interval < 1e-3f || interval > 1e6f)
                            throw new ArgumentException("invalid repeat interval");
                    }
                    else if (row.GetInt("gapLength") < 1 || (long)count * row.GetInt("gapLength") + row.floor > int.MaxValue)
                        throw new ArgumentException("invalid repeat gap");
                    break;
                case LevelEventType.Multitap:
                    if (row.GetInt("taps") < 1 || row.GetInt("taps") > 1000)
                        throw new ArgumentException("taps must be between 1 and 1000");
                    break;
            }
        }

        internal static void AppendPreparedRows(JArray output, int defaultFloor, int floorCount,
            HashSet<int> conditions, List<LevelEvent> additions)
        {
            if (output.Count > MaxPreparedRows || additions.Count + output.Count > MaxPreparedRowsPerChart)
                throw new ArgumentException("prepareChart returned too many rows");
            var prepared = new List<LevelEvent>(output.Count);
            var localConditions = new HashSet<int>();
            foreach (var item in output)
            {
                if (!(item is JObject spec)) throw new ArgumentException("prepared row must be an object");
                var type = NativeType(RequireString(spec, "type"), prepare: true);
                int floor = Index(spec, "floor", defaultFloor);
                if (floor < 0 || floor >= floorCount) throw new ArgumentException("prepared floor is unavailable");
                // The native compiler inserts one dictionary entry per conditional floor.
                if (type == LevelEventType.SetConditionalEvents && (conditions.Contains(floor) || !localConditions.Add(floor)))
                    throw new ArgumentException("duplicate SetConditionalEvents on floor " + floor);
                var generated = DecodeNative(type, ReadObject(spec, "values"), floor, prepare: true);
                ValidatePreparedRow(generated);
                prepared.Add(generated);
            }
            conditions.UnionWith(localConditions);
            additions.AddRange(prepared);
        }

        [HarmonyPatch(typeof(scnGame), nameof(scnGame.ApplyEventsToFloors),
            typeof(List<scrFloor>), typeof(LevelData), typeof(scrLevelMaker), typeof(List<LevelEvent>))]
        private static class PrepareChartPatch
        {
            private static void Prefix(List<scrFloor> floors, LevelData levelData, ref List<LevelEvent> events)
            {
                if (floors == null || floors.Count == 0 || levelData == null || events == null ||
                    LevelStorage.AttachedCount == 0) return;
                var conditions = new HashSet<int>();
                foreach (var ev in events)
                    if (ev != null && ev.active && ev.eventType == LevelEventType.SetConditionalEvents)
                        conditions.Add(ev.floor);
                List<LevelEvent> additions = null;
                Prepare(events);
                Prepare(levelData.decorations);
                if (additions == null || additions.Count == 0) return;

                // The native compiler sees an overlay. Saving the chart still sees its original rows.
                var combined = new List<LevelEvent>(events.Count + additions.Count);
                combined.AddRange(events);
                combined.AddRange(additions);
                events = combined;

                void Prepare(IEnumerable<LevelEvent> rows)
                {
                    if (rows == null) return;
                    foreach (var row in rows)
                    {
                        if (row == null || !row.active || !LevelStorage.TryGetData(row, out var data) ||
                            data.IsPlaceholder || !EventRegistry.TryGetById(data.Id, out var manifest) ||
                            !manifest.PreparesChart) continue;

                        string scope = manifest.Id + "#" + data.Uid + "/prepareChart";
                        try
                        {
                            string js = EventScriptCache.Get(manifest);
                            if (js == null) continue;
                            using (var host = ScriptHost.Create(js, scope, out string error, manifest, prepare: true))
                            {
                                if (host == null) throw new InvalidOperationException(error);
                                var context = new EventContext { FloorSeq = row.floor, Bpm = levelData.bpm,
                                    Settings = PEV.Core.Plugin.EventSettings.Snapshot(manifest) };
                                string result = host.PrepareChart(context, EventInstance.ReadLiveParams(row, data), levelData, floors);
                                if (result == null || result == "null") continue;
                                if (additions == null) additions = new List<LevelEvent>();
                                AppendPreparedRows(JsonBoundary.ParseArray(result), row.floor, floors.Count, conditions, additions);
                            }
                        }
                        catch (Exception e) { PEV.Core.Plugin.Log(scope + ": " + e.Message); }
                    }
                }
            }
        }

    }
}
