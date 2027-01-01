using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PEV.Contracts.Lifecycle;

[assembly: InternalsVisibleTo("PEV.Core")]
[assembly: InternalsVisibleTo("PEV.Host.ADOFAI")]

namespace PEV.Contracts.Objects
{
    /// <summary>An external file, relative to the owning chart. SHA-256 covers its bytes.</summary>
    public sealed class ObjectAsset
    {
        public string Path { get; }
        public bool Required { get; }
        public string Sha256 { get; }

        public ObjectAsset(string path, bool required, string sha256)
        {
            Path = path;
            Required = required;
            Sha256 = sha256;
        }
    }

    /// <summary>One immutable record. The module alone interprets Payload. A copy needs a new UID.</summary>
    public sealed class ChartObject
    {
        public string Uid { get; }
        public int Version { get; }
        public string Payload { get; }
        public IReadOnlyList<ObjectAsset> Assets { get; }

        public ChartObject(string uid, int version, string payload, IReadOnlyList<ObjectAsset> assets)
        {
            Uid = uid;
            Version = version;
            Payload = payload;
            Assets = Array.AsReadOnly((assets ?? throw new ArgumentNullException(nameof(assets))).ToArray());
        }
    }

    /// <summary>One type in one open document. Main thread only. Replaced on undo, redo and chart change.</summary>
    public interface IObjectSession
    {
        string TypeKey { get; }
        string ChartDirectory { get; }
        string ResourceOwnerId { get; }
        ICoreServices Services { get; }
        bool CanEdit { get; }
        long Revision { get; }
        IReadOnlyList<ChartObject> Records { get; }

        /// <summary>Atomically replace only this type's records. Use the revision observed when editing began.</summary>
        bool TryCommit(long expectedRevision, IReadOnlyList<ChartObject> records, out string error);
    }

    /// <summary>Process registrations for separately installed UMM modules. No module is loaded from chart data.</summary>
    public static class ObjectModules
    {
        internal static Func<string, Func<IObjectSession, IDisposable>, IDisposable> RegisterWithHost;

        /// <summary>
        /// Register "UMM-mod-id/local-type" from the installed mod's assembly, after PEV.Core loads.
        /// Return a per-document disposable from open. Keep and dispose the registration when disabling the mod.
        /// Duplicate registrations suspend the type until the conflict is resolved.
        /// </summary>
        public static IDisposable Register(string typeKey, Func<IObjectSession, IDisposable> open)
        {
            if (open == null) throw new ArgumentNullException(nameof(open));
            var register = RegisterWithHost ?? throw new InvalidOperationException("PEV.Core is not active");
            return register(typeKey, open);
        }
    }
}
