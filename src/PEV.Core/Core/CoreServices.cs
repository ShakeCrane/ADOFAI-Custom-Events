using System;
using System.Collections.Generic;
using PEV.Bridge;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Editor;
using PEV.Output;
using UnityEngine;

namespace PEV.Core
{
    /// <summary>Composition root binding all seven orthogonal surfaces and capability negotiation into ICoreServices.</summary>
    internal sealed class CoreServices : ICoreServices
    {
        internal static readonly CoreServices Instance = new CoreServices();

        private static readonly HashSet<string> SupportedCapabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "storage.v2",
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

        public string CoreVersion => "2.0.0";
        public int ContractVersion => 2;
        public string HostGameVersion
        {
            get
            {
                try { return Application.version ?? "unknown"; }
                catch { return "unknown"; }
            }
        }

        public IReadOnlyCollection<string> Capabilities => SupportedCapabilities;
        public bool HasCapability(string capabilityName) =>
            !string.IsNullOrEmpty(capabilityName) && SupportedCapabilities.Contains(capabilityName);

        public bool TryGetExtension<T>(out T extension) where T : class
        {
            extension = null;
            return false;
        }

        public IGameBridge Game => GameBridgeImpl.Instance;
        public IDecorationVisualHost DecorationVisuals => DecorationVisualHostImpl.Instance;
        public ICameraPassHost CameraPasses => CameraPassHost.Instance;
        public ICameraArbitrator CameraArbitrator => CameraArbitratorHost.Instance;
        public IAudioHost Audio => AudioHostImpl.Instance;
        public IOverlayHost Overlays => OverlayHostImpl.Instance;
        public IControlArbitrator Controls => GameControlArbitratorHost.Instance;
        public IEditorHost Editor => EditorHostImpl.Instance;
    }
}
