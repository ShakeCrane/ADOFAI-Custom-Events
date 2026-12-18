using System;
using System.Collections.Generic;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Storage;

namespace PEV.Runtime
{
    // Index the chart BEFORE splitting it by native module or script entry. Each action crosses
    // its clock and/or tile gates once per playback, even when the two advance on different frames.
    internal sealed class TriggerSchedule
    {
        private sealed class Action
        {
            internal IParamSnapshot Snapshot;
            internal IEventRuntime Target;
            internal int Floor, Order, Receiver, Gates;
            internal double? Time;
        }

        private readonly Dictionary<IParamSnapshot, int> _order = new Dictionary<IParamSnapshot, int>();
        private readonly List<Action> _actions = new List<Action>();
        private readonly List<Action> _clock = new List<Action>(), _floors = new List<Action>(), _ready = new List<Action>();
        private int _clockCursor, _floorCursor, _generation;
        private bool _starting;

        internal TriggerSchedule(IReadOnlyList<IParamSnapshot> chart)
        {
            for (int i = 0; i < chart.Count; i++)
                if (chart[i].Enabled && chart[i].Kind == EventKind.Action && chart[i].Floor.HasValue)
                    _order.Add(chart[i], i);
        }

        internal void Add(IEventRuntime runtime, IEnumerable<IParamSnapshot> instances)
        {
            foreach (var s in instances)
                if (_order.TryGetValue(s, out int order))
                    _actions.Add(new Action { Target = runtime, Snapshot = s, Floor = s.Floor.Value,
                        Order = order, Receiver = _actions.Count });
        }

        internal void Cancel() => ++_generation;

        internal void Reset(IChartQuery chart)
        {
            Cancel();
            _clock.Clear();
            _floors.Clear();
            _clockCursor = _floorCursor = 0;
            _starting = true;
            foreach (var a in _actions)
            {
                a.Time = null;
                a.Gates = 0;
                double angle = a.Snapshot.GetDouble("angleOffset");
                if (chart != null && chart.TryGetTile(a.Floor, out var tile))
                {
                    double t = tile.TimeSeconds;
                    if (angle != 0) t += chart.BeatsToSeconds(angle / 180.0, a.Floor);
                    if (!double.IsNaN(t) && !double.IsInfinity(t))
                    {
                        a.Time = t;
                        a.Gates++;
                        _clock.Add(a);
                    }
                }
                if (!a.Time.HasValue || angle >= 0)
                {
                    a.Gates++;
                    _floors.Add(a);
                }
            }
            _clock.Sort(Compare);
            _floors.Sort((a, b) => a.Floor.CompareTo(b.Floor));
        }

        private static int Compare(Action a, Action b)
        {
            int c = a.Time == null && b.Time == null ? a.Floor.CompareTo(b.Floor) : Nullable.Compare(a.Time, b.Time);
            if (c == 0) c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : a.Receiver.CompareTo(b.Receiver);
        }

        private void Pass(Action action)
        {
            if (--action.Gates == 0) _ready.Add(action);
        }

        internal void Dispatch(FrameContext frame)
        {
            if (frame.IsPaused) return;
            int generation = _generation;
            _ready.Clear();
            while (_clockCursor < _clock.Count && _clock[_clockCursor].Time.Value <= frame.SongPositionSeconds)
                Pass(_clock[_clockCursor++]);
            while (_floorCursor < _floors.Count && _floors[_floorCursor].Floor <= frame.CurrentFloor)
                Pass(_floors[_floorCursor++]);
            if (_ready.Count > 1) _ready.Sort(Compare);
            for (int i = 0; i < _ready.Count; i++)
            {
                var a = _ready[i];
                a.Target.OnTrigger(a.Snapshot, new TriggerContext(a.Floor, frame.SongPositionSeconds, a.Time ?? 0,
                    frame.Beat, frame.EffectiveBpm, frame.EffectivePitch, _starting && a.Floor < frame.CurrentFloor));
                if (_generation != generation) return; // synchronous scene change or rewind in OnTrigger
            }
            _starting = false;
        }
    }
}
