using System;
using System.Collections.Generic;
using System.Threading;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Game;
using PEV.Core;
using PEV.Loading;
using PEV.Runtime;
using PEV.Storage;

namespace PEV.Bridge
{
    /// <summary>One chart, one transaction per package, one short-lived emitter per callback.</summary>
    internal sealed class ChartCompilerHost : IChartCompilerBatch
    {
        internal const int MaxRowsPerChart = 8192;
        private readonly int _floorCount, _checkpoint, _thread = Thread.CurrentThread.ManagedThreadId;
        private readonly HashSet<int> _conditionalFloors, _repeatFloors;
        private readonly List<LevelEvent> _additions;
        private readonly ChartCompilerHost _parent;
        private bool _closed;
        public bool Rejected { get; private set; }

        internal ChartCompilerHost(int floorCount, HashSet<int> conditionalFloors, List<LevelEvent> additions,
            HashSet<int> repeatFloors = null, ChartCompilerHost parent = null)
        {
            _floorCount = floorCount;
            _conditionalFloors = conditionalFloors;
            _repeatFloors = repeatFloors;
            _additions = additions;
            _checkpoint = additions.Count;
            _parent = parent;
        }

        internal ChartCompilerHost BeginBatch() => new ChartCompilerHost(_floorCount, _conditionalFloors, _additions, _repeatFloors, this);
        public void Reject() => Rejected = true;
        public void Commit()
        {
            if (Rejected) Dispose();
            else _closed = true;
        }

        public void Dispose()
        {
            if (_closed || Thread.CurrentThread.ManagedThreadId != _thread) return;
            _closed = true;
            for (int i = _checkpoint; i < _additions.Count; i++)
                if (_additions[i].eventType == LevelEventType.SetConditionalEvents)
                    _conditionalFloors.Remove(_additions[i].floor);
            _additions.RemoveRange(_checkpoint, _additions.Count - _checkpoint);
            // A failed callback poisons its package, never the next package on the same chart.
            if (_parent?._parent != null) _parent.Reject();
        }

        public bool EmitNativeEvent(int floor, string eventTypeName, IReadOnlyDictionary<string, object> properties, out string error)
        {
            error = "compiler is closed or outside its callback";
            if (_closed || Thread.CurrentThread.ManagedThreadId != _thread || Rejected) return false;
            if (_additions.Count >= MaxRowsPerChart) error = "chart compiler row quota exceeded";
            // Even an empty tag can match a native RepeatEvents. Never feed an unbounded expansion.
            else if (_repeatFloors?.Contains(floor) == true) error = "cannot append on a RepeatEvents floor";
            else if (TryCreateAction(_floorCount, floor, eventTypeName, properties, out var row, out error))
            {
                if (row.eventType == LevelEventType.SetConditionalEvents && !_conditionalFloors.Add(floor))
                    error = $"duplicate SetConditionalEvents on floor {floor}";
                else
                {
                    _additions.Add(row);
                    return true;
                }
            }
            Reject();
            return false;
        }

        private static bool Fail(string message, out string error) { error = message; return false; }

        // Only effects decoded directly by ApplyEvent with bounded scalar inputs. No second-phase
        // preload, decoration creation, derived floor indices, tile loops or repeat expansion.
        internal static bool TryCreateAction(int floorCount, int floor, string eventTypeName,
            IReadOnlyDictionary<string, object> properties, out LevelEvent row, out string error, bool immediate = false)
        {
            row = null;
            error = null;
            if (floor < 0 || floor >= floorCount) return Fail("native action floor out of range", out error);
            LevelEventType type;
            switch (eventTypeName)
            {
                case "Flash": type = LevelEventType.Flash; break;
                case "Bloom": type = LevelEventType.Bloom; break;
                case "SetConditionalEvents" when !immediate: type = LevelEventType.SetConditionalEvents; break;
                default: return Fail("unsupported native action in this phase: " + eventTypeName, out error);
            }
            try
            {
                var ev = new LevelEvent(floor, type);
                var info = ev.info;
                if (info?.propertiesInfo == null || info.type != type || info.isDecoration || (floor == 0 && !info.allowFirstFloorCheck))
                    return Fail("native action unavailable on this floor", out error);
                if (properties != null)
                {
                    foreach (var kv in properties)
                    {
                        if (kv.Key == null || !info.propertiesInfo.TryGetValue(kv.Key, out var pi) || pi == null ||
                            !Accepts(type, kv.Key, immediate) || kv.Value == null ||
                            !ParamCoercion.TryCoerce(pi, kv.Value, out var value, out _) || !Valid(pi, kv.Key, value))
                            return Fail($"unsupported or invalid '{kv.Key}' on {eventTypeName}", out error);
                        ev[kv.Key] = value;
                        ev.disabled[kv.Key] = false;
                    }
                }
                row = ev;
                return true;
            }
            catch (Exception e)
            {
                return Fail("cannot build native action: " + e.GetType().Name, out error);
            }
        }

        private static bool Accepts(LevelEventType type, string key, bool immediate)
        {
            if (type == LevelEventType.SetConditionalEvents) return key.EndsWith("Tag", StringComparison.Ordinal);
            if (key == "eventTag" || key == "angleOffset") return !immediate;
            if (key == "duration" || key == "ease") return true;
            return type == LevelEventType.Flash
                ? key == "plane" || key == "startColor" || key == "endColor" || key == "startOpacity" || key == "endOpacity"
                : key == "enabled" || key == "threshold" || key == "intensity" || key == "color";
        }

        private static bool Valid(PropertyInfo p, string key, object value)
        {
            switch (p.type)
            {
                case PropertyType.Float:
                    if (!(value is float f) || !(f >= p.float_min && f <= p.float_max)) return false;
                    if (key == "angleOffset") return Math.Abs(f) <= 360000f;
                    return f >= 0 && f <= (key == "duration" ? 4096f : 100f);
                case PropertyType.Bool: return value is bool;
                case PropertyType.Enum:
                    return value != null && p.enumType != null && Enum.IsDefined(p.enumType, value) &&
                        (p.enumExceptions == null || Array.IndexOf(p.enumExceptions, value) < 0) &&
                        !value.ToString().StartsWith("INTERNAL_", StringComparison.Ordinal);
                case PropertyType.Color:
                    if (!(value is string hex) || (hex.Length != 6 && hex.Length != 8)) return false;
                    foreach (char c in hex) if (!Uri.IsHexDigit(c)) return false;
                    return true;
                case PropertyType.String:
                    return value is string tag && tag.Length <= 256 && tag.Length >= p.string_minLength &&
                        (p.string_maxLength <= 0 || tag.Length <= p.string_maxLength);
                default: return false;
            }
        }

        [HarmonyPatch(typeof(scnGame), nameof(scnGame.ApplyEventsToFloors),
            typeof(List<scrFloor>), typeof(LevelData), typeof(scrLevelMaker), typeof(List<LevelEvent>))]
        private static class ApplyEventsPatch
        {
            private static void Prefix(List<scrFloor> floors, LevelData levelData, ref List<LevelEvent> events)
            {
                if (floors == null || floors.Count == 0 || events == null || ChartPackages.Exporting ||
                    !ChartPackages.IsCurrent(levelData) || Registry.EventRegistry.All.Count == 0) return;
                var conditional = new HashSet<int>();
                var repeats = new HashSet<int>();
                foreach (var ev in events)
                {
                    if (ev == null || !ev.active) continue;
                    if (ev.eventType == LevelEventType.SetConditionalEvents) conditional.Add(ev.floor);
                    if (ev.eventType == LevelEventType.RepeatEvents) repeats.Add(ev.floor);
                }
                var additions = new List<LevelEvent>();
                using var compiler = new ChartCompilerHost(floors.Count, conditional, additions, repeats);
                try
                {
                    RuntimeHost.CompileChart(compiler, levelData);
                    if (!ChartPackages.IsCurrent(levelData) || ChartPackages.Exporting) return;
                    compiler.Commit();
                }
                catch (Exception e) { FaultGuardedModule.Report("PEV", "CompileChart", e); return; }
                if (additions.Count == 0) return;
                var combined = new List<LevelEvent>(events.Count + additions.Count);
                combined.AddRange(events);
                combined.AddRange(additions);
                events = combined;
            }
        }
    }
}
