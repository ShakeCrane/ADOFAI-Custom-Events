using System;
using System.Collections.Generic;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Editor;

namespace PEV.Core
{
    /// <summary>Composition root binding all seven orthogonal surfaces and capability negotiation into ICoreServices.</summary>
    internal sealed class CoreServices : ICoreServices
    {
        internal static readonly CoreServices Instance = new CoreServices();

        private static readonly HashSet<string> SupportedCapabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "storage.v2",
            "objects.v1",
            "storage.lossless-placeholder",
            "storage.clipboard-cross-chart",
            "trust.sha256-immutable",
            "control.arbitrator",
            "judgment.interceptor",
            "editor.structural-ops",
            "editor.ugui-slot",
            "export.asset-provider",
            "migration.v2",
            "runtime.hybrid",
            "runtime.stable-floor-order",
            "camera.pass-stages"
        };

        private static readonly IReadOnlyCollection<string> FrozenCapabilities =
            new System.Collections.ObjectModel.ReadOnlyCollection<string>(new List<string>(SupportedCapabilities));

        private static readonly object ExtSync = new object();
        private static readonly Dictionary<Type, (string OwnerId, object Service)> Extensions =
            new Dictionary<Type, (string, object)>();

        public string CoreVersion => "3.0.0";
        public int ContractVersion => 2;
        public string HostGameVersion
        {
            get
            {
                try { return HostRuntimeGateway.Current?.HostGameVersion ?? "unknown"; }
                catch { return "unknown"; }
            }
        }

        public IReadOnlyCollection<string> Capabilities => FrozenCapabilities;
        public bool HasCapability(string capabilityName) =>
            !string.IsNullOrEmpty(capabilityName) && SupportedCapabilities.Contains(capabilityName);

        internal static bool RegisterExtension<T>(string ownerId, T service) where T : class
        {
            if (service == null) return false;
            lock (ExtSync)
            {
                if (Extensions.ContainsKey(typeof(T))) return false;
                Extensions[typeof(T)] = (ownerId ?? "", service);
                return true;
            }
        }

        internal static void ClearExtensionOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            lock (ExtSync)
            {
                var toRemove = new List<Type>();
                foreach (var kv in Extensions)
                    if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.Ordinal))
                        toRemove.Add(kv.Key);
                for (int i = 0; i < toRemove.Count; i++) Extensions.Remove(toRemove[i]);
            }
        }

        internal static void ClearAllExtensions()
        {
            lock (ExtSync) Extensions.Clear();
        }

        public bool TryGetExtension<T>(out T extension) where T : class
        {
            lock (ExtSync)
            {
                if (Extensions.TryGetValue(typeof(T), out var entry) && entry.Service is T typed)
                {
                    extension = typed;
                    return true;
                }
            }
            extension = null;
            return false;
        }

        // The game-facing implementations live in PEV.Host.ADOFAI. Core only forwards to the
        // installed runtime; never reference the moved types directly from this assembly.
        public IGameBridge Game => HostRuntimeGateway.Runtime.Game;
        public IDecorationVisualHost DecorationVisuals => HostRuntimeGateway.Runtime.DecorationVisuals;
        public ICameraPassHost CameraPasses => HostRuntimeGateway.Runtime.CameraPasses;
        public ICameraArbitrator CameraArbitrator => HostRuntimeGateway.Runtime.CameraArbitrator;
        public IAudioHost Audio => HostRuntimeGateway.Runtime.Audio;
        public IOverlayHost Overlays => HostRuntimeGateway.Runtime.Overlays;
        public IControlArbitrator Controls => HostRuntimeGateway.Runtime.Controls;
        public IEditorHost Editor => HostRuntimeGateway.Runtime.Editor;
    }
}
