using PEV.Bridge;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Editor;
using PEV.Output;

namespace PEV.Core
{
    /// <summary>Composition root binding all seven orthogonal surfaces into ICoreServices.</summary>
    internal sealed class CoreServices : ICoreServices
    {
        internal static readonly CoreServices Instance = new CoreServices();

        public string CoreVersion => "2.0.0";
        public int ContractVersion => 2;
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
