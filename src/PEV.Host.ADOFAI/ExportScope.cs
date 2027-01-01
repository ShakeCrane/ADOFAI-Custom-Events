using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Core;
using PEV.Loading;
using PEV.Model;
using UnityEngine;

namespace PEV.Editor
{
    // One read-only view per package per document. A provider can read verified package
    // bytes and resolve chart paths, but cannot query a different chart through the editor,
    // register runtime outputs, or load a second copy of a live Unity bundle.
    internal sealed class ExportScope : IPackageContext, IVirtualAssets, ICoreServices, IDisposable
    {
        private readonly PackageContextImpl _context;
        internal ExportScope(EventManifest manifest, string directory) =>
            _context = new PackageContextImpl(manifest, directory);

        public string PackageId => _context.PackageId;
        public string Version => _context.Version;
        public string PackageFileName => _context.PackageFileName;
        public string PackageFullPath => _context.PackageFullPath;
        public string AssemblySha256 => _context.AssemblySha256;
        public string ChartDirectory => _context.ChartDirectory;
        public string CacheDirectory => null;
        public IModSettings Settings => _context.Settings;
        public IPackageLogger Log => _context.Log;
        public string ResolveChartFile(string relativePath) => _context.ResolveChartFile(relativePath);
        public IVirtualAssets Assets => this;
        public bool Exists(string path) => _context.Assets.Exists(path);
        public byte[] ReadAllBytes(string path) => _context.Assets.ReadAllBytes(path);
        public string ReadAllText(string path) => _context.Assets.ReadAllText(path);
        public Stream OpenRead(string path) => _context.Assets.OpenRead(path);
        public AssetBundle LoadAssetBundle(string path) => null;
        public Texture2D LoadTexture(string path, TextureLoadOptions options = default) => null;
        public void Dispose() => _context.Dispose();

        public string CoreVersion => CoreServices.Instance.CoreVersion;
        public int ContractVersion => CoreServices.Instance.ContractVersion;
        public string HostGameVersion => CoreServices.Instance.HostGameVersion;
        // scope.export-only tells native modules that this is the read-only asset-declaration
        // pass: no live game, no bundle loads and no runtime should be created here.
        public IReadOnlyCollection<string> Capabilities { get; } = Array.AsReadOnly(new[] {
            "storage.v2", "export.asset-provider", "scope.export-only"
        });
        public bool HasCapability(string name) => Capabilities.Contains(name, StringComparer.OrdinalIgnoreCase);
        public bool TryGetExtension<T>(out T extension) where T : class { extension = null; return false; }
        public IGameBridge Game => null;
        public IDecorationVisualHost DecorationVisuals => null;
        public ICameraPassHost CameraPasses => null;
        public ICameraArbitrator CameraArbitrator => null;
        public IAudioHost Audio => null;
        public IOverlayHost Overlays => null;
        public IControlArbitrator Controls => null;
        public IEditorHost Editor => null;
    }
}
