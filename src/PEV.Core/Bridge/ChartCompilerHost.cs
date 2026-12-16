using System;
using System.Collections.Generic;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Game;
using PEV.Core;
using PEV.Runtime;
using PEV.Storage;

namespace PEV.Bridge
{
    /// <summary>
    /// Surface 5 & 7: Compile-time native event emitter invoked before scnGame.ApplyEventsToFloors.
    /// Enforces row quotas, validates native parameters, prevents duplicate SetConditionalEvents,
    /// and never mutates the saved chart file.
    /// </summary>
    internal sealed class ChartCompilerHost : IChartCompiler
    {
        internal const int MaxRowsPerChart = 8192;

        private readonly int _floorCount;
        private readonly HashSet<int> _conditionalFloors;
        private readonly List<LevelEvent> _additions;

        internal ChartCompilerHost(int floorCount, HashSet<int> conditionalFloors, List<LevelEvent> additions)
        {
            _floorCount = floorCount;
            _conditionalFloors = conditionalFloors;
            _additions = additions;
        }

        public bool EmitNativeEvent(int floor, string eventTypeName, IReadOnlyDictionary<string, object> properties, out string error)
        {
            error = null;
            if (_additions.Count >= MaxRowsPerChart)
            {
                error = "chart compiler row quota exceeded";
                return false;
            }
            if (floor < 0 || floor >= _floorCount)
            {
                error = $"floor {floor} out of range (0..{_floorCount - 1})";
                return false;
            }
            if (string.IsNullOrWhiteSpace(eventTypeName) || !Enum.TryParse(eventTypeName, false, out LevelEventType type))
            {
                error = $"unknown native event type '{eventTypeName}'";
                return false;
            }
            if (type == LevelEventType.None || type == LevelEventType.AddDecoration || type == LevelEventType.AddText)
            {
                error = $"event type '{eventTypeName}' cannot be emitted as a tile action";
                return false;
            }
            if (type == LevelEventType.SetConditionalEvents && !_conditionalFloors.Add(floor))
            {
                error = $"duplicate SetConditionalEvents on floor {floor}";
                return false;
            }

            try
            {
                var ev = new LevelEvent(floor, type);
                var info = ev.info;
                if (properties != null && info?.propertiesInfo != null)
                {
                    foreach (var kv in properties)
                    {
                        if (!info.propertiesInfo.TryGetValue(kv.Key, out var pi)) continue;
                        ev[kv.Key] = ParamCoercion.Coerce(pi, kv.Value);
                        if (ev.disabled != null) ev.disabled[kv.Key] = false;
                    }
                }
                ValidateRow(ev);
                _additions.Add(ev);
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        private static void ValidateRow(LevelEvent row)
        {
            switch (row.eventType)
            {
                case LevelEventType.SetSpeed:
                    string field = (SpeedType)row["speedType"] == SpeedType.Bpm ? "beatsPerMinute" : "bpmMultiplier";
                    float speed = row.GetFloat(field);
                    if (float.IsNaN(speed) || float.IsInfinity(speed) || speed < 1e-3f || speed > 1e6f)
                        throw new ArgumentException(field + " must be in [0.001, 1000000]");
                    break;
                case LevelEventType.RepeatEvents:
                    bool beats = (RepeatType)row["repeatType"] == RepeatType.Beat;
                    int count = row.GetInt(beats ? "repetitions" : "floorCount");
                    if (count < 0 || count > 1024) throw new ArgumentException("invalid repeat count");
                    break;
                case LevelEventType.Multitap:
                    if (row.GetInt("taps") < 1 || row.GetInt("taps") > 1000)
                        throw new ArgumentException("taps must be in [1, 1000]");
                    break;
            }
        }

        [HarmonyPatch(typeof(scnGame), nameof(scnGame.ApplyEventsToFloors),
            typeof(List<scrFloor>), typeof(LevelData), typeof(scrLevelMaker), typeof(List<LevelEvent>))]
        private static class ApplyEventsPatch
        {
            private static void Prefix(List<scrFloor> floors, LevelData levelData, ref List<LevelEvent> events)
            {
                if (floors == null || floors.Count == 0 || levelData == null || events == null) return;
                if (LevelStorage.AttachedCount == 0) return;

                var conditionalFloors = new HashSet<int>();
                foreach (var ev in events)
                    if (ev != null && ev.active && ev.eventType == LevelEventType.SetConditionalEvents)
                        conditionalFloors.Add(ev.floor);

                var additions = new List<LevelEvent>();
                var compiler = new ChartCompilerHost(floors.Count, conditionalFloors, additions);
                try { RuntimeHost.CompileChart(compiler, levelData); }
                catch (Exception e) { Plugin.Log("chart compile phase failed: " + e); }

                if (additions.Count == 0) return;
                var combined = new List<LevelEvent>(events.Count + additions.Count);
                combined.AddRange(events);
                combined.AddRange(additions);
                events = combined;
            }
        }
    }
}
