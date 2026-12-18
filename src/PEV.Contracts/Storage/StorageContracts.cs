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

    /// <summary>Immutable read-only snapshot of one event or decoration instance's parameters and carrier metadata.</summary>
    public interface IParamSnapshot
    {
        EventUid Uid { get; }
        string EventId { get; }
        string PackageId { get; }
        string Version { get; }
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

    /// <summary>Mutable view of one live instance inside an editor session. Rejects stale or invalid writes.</summary>
    public interface IParamMutation : IParamSnapshot
    {
        bool IsAlive { get; }

        /// <summary>Updates a parameter value on the live instance and refreshes its carrier payload. Throws if stale or invalid.</summary>
        void Set(string name, object value);

        /// <summary>Attempts to update a parameter value without throwing on validation failure.</summary>
        bool TrySet(string name, object value, out string error);
    }

    /// <summary>Optional interface implemented by native modules that support explicit parameter schema migration across versions.</summary>
    public interface IPackageMigrator
    {
        bool CanMigrate(string eventId, string fromVersion, string toVersion);
        bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error);
    }

    /// <summary>Describes an external chart-local asset explicitly requested for chart export by an event package.</summary>
    public readonly struct ExportAssetRequest
    {
        public string RelativePath { get; }
        public bool Required { get; }

        public ExportAssetRequest(string relativePath, bool required = true)
        {
            RelativePath = relativePath ?? string.Empty;
            Required = required;
        }
    }

    /// <summary>Optional interface implemented by native modules to declare external chart assets required during export.</summary>
    public interface IExportAssetProvider
    {
        /// <summary>An empty list confirms no sidecars. Null or an exception aborts this export.</summary>
        IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances);
    }
}
