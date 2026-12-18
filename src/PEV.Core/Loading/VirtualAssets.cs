using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using PEV.Contracts.Packages;
using PEV.Core;
using PEV.Model;
using UnityEngine;

namespace PEV.Loading
{
    /// <summary>Read-only bounded virtual filesystem backed by one self-contained .event package.</summary>
    internal sealed class PackageVirtualAssets : IVirtualAssets, IDisposable
    {
        private PackageFiles _files;
        private readonly Dictionary<string, AssetBundle> _bundles =
            new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _textures =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        internal PackageVirtualAssets(EventManifest manifest)
        {
            _files = EventLoader.SnapshotOf(manifest)?.Files;
            if (_files == null && (File.Exists(manifest.SourcePath) || Directory.Exists(manifest.SourcePath)))
                _files = PackageFiles.Capture(manifest.SourcePath, new ScanBudget());
        }

        public bool Exists(string packageRelativePath) => !_disposed && _files?.Get(packageRelativePath) != null;

        public byte[] ReadAllBytes(string packageRelativePath) =>
            _disposed ? null : (byte[])_files?.Get(packageRelativePath)?.Clone();

        public string ReadAllText(string packageRelativePath)
        {
            byte[] bytes = ReadAllBytes(packageRelativePath);
            if (bytes == null) return null;
            return new UTF8Encoding(false, false).GetString(bytes).TrimStart('\uFEFF');
        }

        public Stream OpenRead(string packageRelativePath)
        {
            byte[] bytes = ReadAllBytes(packageRelativePath);
            return bytes == null ? null : new MemoryStream(bytes, writable: false);
        }

        public AssetBundle LoadAssetBundle(string packageRelativePath)
        {
            if (_disposed || string.IsNullOrWhiteSpace(packageRelativePath)) return null;
            string key = packageRelativePath.Replace('\\', '/');
            if (_bundles.TryGetValue(key, out var cached) && cached != null) return cached;

            byte[] bytes = ReadAllBytes(key);
            if (bytes == null || bytes.Length == 0) return null;

            AssetBundle bundle = AssetBundle.LoadFromMemory(bytes);
            if (bundle != null) _bundles[key] = bundle;
            return bundle;
        }

        public Texture2D LoadTexture(string packageRelativePath, TextureLoadOptions options = default)
        {
            if (_disposed || string.IsNullOrWhiteSpace(packageRelativePath)) return null;
            string norm = packageRelativePath.Replace('\\', '/');
            string key = $"{norm}|{(int)options.WrapMode}|{(int)options.FilterMode}|{options.Linear}|{options.FlipY}|{options.Readable}";
            if (_textures.TryGetValue(key, out var cached) && cached != null) return cached;

            byte[] bytes = ReadAllBytes(norm);
            if (bytes == null || bytes.Length == 0) return null;

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false, linear: options.Linear);
            if (!DecodeImage(tex, bytes, markNonReadable: !options.FlipY && !options.Readable))
            {
                UnityEngine.Object.Destroy(tex);
                return null;
            }
            if (options.FlipY)
            {
                int w = tex.width, h = tex.height;
                var src = tex.GetPixels32();
                var dst = new Color32[src.Length];
                for (int y = 0; y < h; y++)
                    Array.Copy(src, (h - 1 - y) * w, dst, y * w, w);
                tex.SetPixels32(dst);
                tex.Apply(updateMipmaps: false, makeNoLongerReadable: !options.Readable);
            }
            tex.wrapMode = options.WrapMode;
            tex.filterMode = options.FilterMode;
            _textures[key] = tex;
            return tex;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _files = null;
            foreach (var tex in _textures.Values)
                try { if (tex != null) UnityEngine.Object.Destroy(tex); }
                catch (Exception e) { Plugin.Log("texture release failed: " + e.Message); }
            _textures.Clear();

            foreach (var bundle in _bundles.Values)
                try { if (bundle != null) bundle.Unload(unloadAllLoadedObjects: true); }
                catch (Exception e) { Plugin.Log("bundle release failed: " + e.Message); }
            _bundles.Clear();
        }

        private static bool DecodeImage(Texture2D tex, byte[] bytes, bool markNonReadable)
        {
            try
            {
                var t = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                var method = t?.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) });
                if (method == null) return false;
                object result = method.Invoke(null, new object[] { tex, bytes, markNonReadable });
                return result is bool ok && ok;
            }
            catch { return false; }
        }
    }

    internal sealed class PackageModSettings : IModSettings
    {
        private readonly EventManifest _manifest;
        internal PackageModSettings(EventManifest manifest) { _manifest = manifest; }

        public int Revision => Plugin.EventSettings?.Revision ?? 0;

        public bool GetBool(string name, bool fallback = false)
        {
            if (_manifest == null || Plugin.EventSettings == null) return fallback;
            foreach (var spec in _manifest.GlobalSettings)
                if (string.Equals(spec.Name, name, StringComparison.Ordinal))
                    return Plugin.EventSettings.Get(_manifest, spec);
            return fallback;
        }

        public string GetString(string name, string fallback = "") =>
            _manifest == null || Plugin.EventSettings == null
                ? fallback
                : Plugin.EventSettings.GetString(_manifest.PackageId, name, fallback);

        public float GetFloat(string name, float fallback = 0f) =>
            _manifest == null || Plugin.EventSettings == null
                ? fallback
                : Plugin.EventSettings.GetFloat(_manifest.PackageId, name, fallback);
    }

    internal sealed class PackageLogger : IPackageLogger
    {
        private readonly string _prefix;
        internal PackageLogger(string packageId) { _prefix = $"[{packageId}] "; }
        public void Info(string message) => Plugin.Log(_prefix + message);
        public void Warn(string message) => Plugin.Log(_prefix + "WARN: " + message);
        public void Error(string message, Exception exception = null) =>
            Plugin.Log(_prefix + "ERROR: " + message + (exception != null ? "\n" + exception : ""));
    }

    /// <summary>
    /// Session-scoped package context. Pins its ChartDirectory at creation time and refuses
    /// asset/path queries after disposal so stale contexts never leak into subsequent charts.
    /// </summary>
    internal sealed class PackageContextImpl : IPackageContext, IDisposable
    {
        private readonly PackageVirtualAssets _assets;
        private readonly string _pinnedChartDirectory;
        private bool _disposed;

        public string PackageId { get; }
        public string Version { get; }
        public string PackageFileName { get; }
        public string PackageFullPath { get; }
        public string AssemblySha256 { get; }
        public string ChartDirectory => _disposed ? null : _pinnedChartDirectory;
        public string CacheDirectory { get; }
        public IVirtualAssets Assets => _assets;
        public IModSettings Settings { get; }
        public IPackageLogger Log { get; }

        internal PackageContextImpl(EventManifest manifest, string chartDirectory = null)
        {
            PackageId = manifest.PackageId;
            Version = manifest.Version;
            PackageFullPath = manifest.SourcePath;
            PackageFileName = string.IsNullOrEmpty(manifest.SourcePath) ? "" : Path.GetFileName(manifest.SourcePath);
            AssemblySha256 = manifest.AssemblySha256 ?? "";
            _pinnedChartDirectory = chartDirectory ?? ChartPackages.CurrentChartDirectory;
            string baseCache = Plugin.Mod != null ? Path.Combine(Plugin.Mod.Path, "package-cache") : Path.GetTempPath();
            CacheDirectory = BuildScopedCachePath(baseCache, PackageId);
            _assets = new PackageVirtualAssets(manifest);
            Settings = new PackageModSettings(manifest);
            Log = new PackageLogger(PackageId);
        }

        public string ResolveChartFile(string relativePath)
        {
            if (_disposed || string.IsNullOrEmpty(_pinnedChartDirectory)) return null;
            return ChartPackages.ResolveChartAsset(relativePath, _pinnedChartDirectory);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _assets.Dispose();
        }

        private static string BuildScopedCachePath(string baseCache, string packageId)
        {
            string baseFull = Path.GetFullPath(baseCache).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string slug = SanitizeSegment(packageId);
            string shortHash = ShortSha8(packageId ?? "");
            string candidate = Path.GetFullPath(Path.Combine(baseFull, $"{slug}_{shortHash}"));
            if (!candidate.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
                candidate = Path.GetFullPath(Path.Combine(baseFull, "pkg_" + shortHash));
            return candidate;
        }

        private static string ShortSha8(string value)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                return BitConverter.ToString(hash, 0, 4).Replace("-", "").ToLowerInvariant();
            }
        }

        private static string SanitizeSegment(string s)
        {
            if (string.IsNullOrEmpty(s)) return "pkg";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '.' || c == '/' || c == '\\' || Array.IndexOf(invalid, c) >= 0) sb.Append('_');
                else sb.Append(c);
            }
            string res = sb.ToString().Trim('_');
            return res.Length == 0 ? "pkg" : (res.Length > 48 ? res.Substring(0, 48) : res);
        }
    }
}
