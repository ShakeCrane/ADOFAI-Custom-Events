using System;
using System.Collections.Generic;

namespace PEV.Contracts.Storage
{
    /// <summary>Stable globally-unique identity bound to one chart event or decoration instance.</summary>
    public readonly struct EventUid : IEquatable<EventUid>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public EventUid(string value)
        {
            Value = value ?? string.Empty;
        }

        public bool Equals(EventUid other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is EventUid other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(EventUid left, EventUid right) => left.Equals(right);
        public static bool operator !=(EventUid left, EventUid right) => !left.Equals(right);
        public static implicit operator string(EventUid uid) => uid.Value ?? string.Empty;
    }

    /// <summary>Kind of host carrier an event entry uses inside ADOFAI.</summary>
    public enum EventKind
    {
        Action = 0,
        Decoration = 1
    }

    /// <summary>Read-only snapshot of one event or decoration instance's parameters and carrier metadata.</summary>
    public interface IParamSnapshot
    {
        EventUid Uid { get; }
        string EventId { get; }
        EventKind Kind { get; }
        int? Floor { get; }
        bool Enabled { get; }
        string Tag { get; }
        IReadOnlyDictionary<string, object> Raw { get; }

        bool Has(string name);
        T Get<T>(string name, T fallback = default);
        string GetString(string name, string fallback = "");
        double GetDouble(string name, double fallback = 0.0);
        float GetFloat(string name, float fallback = 0f);
        int GetInt(string name, int fallback = 0);
        bool GetBool(string name, bool fallback = false);
    }

    /// <summary>Mutable view of one selected instance inside an editor session.</summary>
    public interface IParamMutation : IParamSnapshot
    {
        /// <summary>Updates a parameter value on the live instance and refreshes its carrier payload.</summary>
        void Set(string name, object value);
    }
}
