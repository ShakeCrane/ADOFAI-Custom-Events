using System;
using System.IO;
using UnityEngine;

namespace PEV.Contracts.Packages
{
    /// <summary>Texture decoding options for package-embedded image assets.</summary>
    public struct TextureLoadOptions
    {
        public TextureWrapMode WrapMode;
        public FilterMode FilterMode;
        public bool Linear;
        public bool FlipY;
        public bool Readable;
    }

    /// <summary>Read-only virtual filesystem for assets embedded inside one self-contained .event package.</summary>
    public interface IVirtualAssets
    {
        bool Exists(string packageRelativePath);
        byte[] ReadAllBytes(string packageRelativePath);
        string ReadAllText(string packageRelativePath);
        Stream OpenRead(string packageRelativePath);
        AssetBundle LoadAssetBundle(string packageRelativePath);
        Texture2D LoadTexture(string packageRelativePath, TextureLoadOptions options = default);
    }

    /// <summary>v2 manifests and the built-in settings panel declare booleans. String and float
    /// accessors read optional pre-existing values; they do not imply editable controls.</summary>
    public interface IModSettings
    {
        bool GetBool(string name, bool fallback = false);
        string GetString(string name, string fallback = "");
        float GetFloat(string name, float fallback = 0f);
        int Revision { get; }
    }

    /// <summary>Scoped logger owned by the host micro-core.</summary>
    public interface IPackageLogger
    {
        void Info(string message);
        void Warn(string message);
        void Error(string message, Exception exception = null);
    }

    /// <summary>Identity, paths, virtual assets, and settings for one self-contained .event package.</summary>
    public interface IPackageContext
    {
        string PackageId { get; }
        string Version { get; }
        string PackageFileName { get; }
        string PackageFullPath { get; }
        string AssemblySha256 { get; }
        string ChartDirectory { get; }
        string CacheDirectory { get; }
        IVirtualAssets Assets { get; }
        IModSettings Settings { get; }
        IPackageLogger Log { get; }

        /// <summary>Resolves a safe chart-relative asset path next to level.adofai.</summary>
        string ResolveChartFile(string relativePath);
    }
}
