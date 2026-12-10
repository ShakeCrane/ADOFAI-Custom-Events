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
        [HarmonyPatch(typeof(scnGame), nameof(scnGame.ApplyEventsToFloors),
            typeof(List<scrFloor>), typeof(LevelData), typeof(scrLevelMaker), typeof(List<LevelEvent>))]
        private static class PrepareChartPatch
        {
            private static void Prefix(List<scrFloor> floors, LevelData levelData, ref List<LevelEvent> events)
            {
                if (floors == null || floors.Count == 0 || levelData == null || events == null) return;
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
                                var output = JArray.Parse(result);
                                if (output.Count > 1024) throw new ArgumentException("prepareChart returned too many rows");
                                var prepared = new List<LevelEvent>(output.Count);
                                foreach (var item in output)
                                {
                                    if (!(item is JObject spec)) throw new ArgumentException("prepared row must be an object");
                                    var type = NativeType(RequireString(spec, "type"), prepare: true);
                                    int floor = Index(spec, "floor", row.floor);
                                    if (floor < 0 || floor >= floors.Count) throw new ArgumentException("prepared floor is unavailable");
                                    prepared.Add(DecodeNative(type, ReadObject(spec, "values"), floor, prepare: true));
                                }
                                if (additions == null) additions = new List<LevelEvent>();
                                additions.AddRange(prepared);
                            }
                        }
                        catch (Exception e) { PEV.Core.Plugin.Log(scope + ": " + e.Message); }
                    }
                }
            }
        }

    }
}
