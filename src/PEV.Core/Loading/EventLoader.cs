using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PEV.Model;

namespace PEV.Loading
{
    /// <summary>
    /// Immutable snapshot of one physical .event file/directory discovered during scanning.
    /// Keeps each physical package isolated (preventing accidental cross-file merging) and pins
    /// the exact verified runtime DLL bytes so TrustGate and Assembly.Load operate on identical bytes.
    /// </summary>
    public sealed class PackageSnapshot
    {
        public string PackageId;
        public string Version;
        public string SourcePath;
        public string AssemblySha256;
        public RuntimeTier Tier;
        public readonly List<EventManifest> Events = new List<EventManifest>();
        internal readonly Dictionary<string, byte[]> VerifiedRuntimeBytes =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class LoadReport
    {
        public readonly List<PackageSnapshot> Packages = new List<PackageSnapshot>();
        public readonly List<EventManifest> Loaded = new List<EventManifest>();
        public readonly List<string> Errors = new List<string>();
        public string Summary() => $"packages={Packages.Count}, loaded={Loaded.Count}, errors={Errors.Count}";
    }

    /// <summary>
    /// Discovers strictly self-contained v2.0 .event packages in the current chart directory.
    /// Captures immutable runtime DLL bytes once and computes a deterministic combined SHA-256 over them.
    /// </summary>
    public static class EventLoader
    {
        public const string ManifestName = "manifest.json";
        internal const int MaxManifestBytes = 2 * 1024 * 1024;
        internal const int MaxScriptBytes = 4 * 1024 * 1024;
        internal const int MaxIconBytes = 8 * 1024 * 1024;
        internal const int MaxAssemblyBytes = 64 * 1024 * 1024;
        internal const int MaxAssetBytes = 64 * 1024 * 1024;

        public static LoadReport ScanChartDirectory(string root)
        {
            var report = new LoadReport();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return report;
            try
            {
                foreach (string path in Directory.GetFiles(root, "*.event", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    {
                        report.Errors.Add($"{Path.GetFileName(path)}: symbolic links are not allowed");
                        continue;
                    }
                    AddFromPath(path, report);
                }
            }
            catch (Exception e) { report.Errors.Add($"scan '{root}' failed: {e.Message}"); }
            return report;
        }

        internal static void AddFromPath(string path, LoadReport report)
        {
            try
            {
                var archivePaths = new List<string>();
                if (File.Exists(path))
                {
                    using (var archive = ZipFile.OpenRead(path))
                    {
                        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var entry in archive.Entries)
                        {
                            if (entry.Name.Length == 0) continue;
                            string norm = entry.FullName.Replace('\\', '/');
                            if (!names.Add(norm))
                                throw new InvalidDataException("duplicate archive entry: " + norm);
                            archivePaths.Add(norm);
                        }
                    }
                }
                else if (Directory.Exists(path))
                {
                    string rootNorm = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    foreach (string dir in Directory.GetDirectories(path, "*", SearchOption.AllDirectories))
                    {
                        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("nested symbolic link directory is not allowed: " + dir.Substring(rootNorm.Length));
                    }
                    foreach (string f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    {
                        if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException("nested symbolic link file is not allowed: " + f.Substring(rootNorm.Length));
                        archivePaths.Add(Path.GetFullPath(f).Substring(rootNorm.Length).Replace('\\', '/'));
                    }
                }
                else return;

                byte[] manifestBytes = ReadResource(path, ManifestName, MaxManifestBytes);
                if (manifestBytes == null)
                {
                    report.Errors.Add($"{Path.GetFileName(path)}: {ManifestName} missing or exceeds 2 MiB");
                    return;
                }

                string text = new UTF8Encoding(false, true).GetString(manifestBytes).TrimStart('\uFEFF');
                var definitions = EventManifest.ParsePackage(text, path, out string error);
                if (definitions == null || definitions.Count == 0)
                {
                    report.Errors.Add($"{Path.GetFileName(path)}: {error}");
                    return;
                }

                var dllEntries = archivePaths
                    .Where(p => p.StartsWith("runtime/", StringComparison.OrdinalIgnoreCase) &&
                                p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var snapshot = new PackageSnapshot
                {
                    PackageId = definitions[0].PackageId,
                    Version = definitions[0].Version,
                    SourcePath = path,
                    Tier = definitions[0].Tier
                };

                string combinedSha = null;
                var first = definitions[0];
                if (first.Tier == RuntimeTier.Native || first.Tier == RuntimeTier.Hybrid)
                {
                    if (!dllEntries.Any(p => string.Equals(p, first.AssemblyPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("declared runtime.assembly missing from package: " + first.AssemblyPath);
                    combinedSha = CaptureAndHashRuntimeAssemblies(path, dllEntries, snapshot.VerifiedRuntimeBytes);
                    snapshot.AssemblySha256 = combinedSha;
                }

                foreach (var def in definitions)
                {
                    if ((def.Tier == RuntimeTier.Script || def.Tier == RuntimeTier.Hybrid) &&
                        ReadResource(path, def.ScriptEntry, MaxScriptBytes) == null)
                        throw new InvalidDataException("script entry missing or exceeds 4 MiB: " + def.ScriptEntry);

                    if (!string.IsNullOrEmpty(def.Icon) &&
                        !archivePaths.Any(p => p.Equals(def.Icon.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("declared icon missing from package: " + def.Icon);

                    def.AssemblySha256 = combinedSha;
                    def.RuntimeAssemblies.Clear();
                    def.RuntimeAssemblies.AddRange(dllEntries);
                    def.VerifiedRuntimeBytes = snapshot.VerifiedRuntimeBytes;
                    snapshot.Events.Add(def);
                }

                report.Packages.Add(snapshot);
                report.Loaded.AddRange(definitions);
            }
            catch (Exception e)
            {
                report.Errors.Add($"{Path.GetFileName(path)}: {e.Message}");
            }
        }

        private static string CaptureAndHashRuntimeAssemblies(
            string packagePath,
            List<string> sortedDllEntries,
            Dictionary<string, byte[]> capturedBytes)
        {
            using (var sha = SHA256.Create())
            {
                foreach (string rel in sortedDllEntries)
                {
                    byte[] nameBytes = Encoding.UTF8.GetBytes(rel.ToLowerInvariant() + "\0");
                    sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
                    byte[] content = ReadResource(packagePath, rel, MaxAssemblyBytes);
                    if (content == null)
                        throw new InvalidDataException("runtime assembly unreadable or exceeds 64 MiB: " + rel);
                    capturedBytes[rel] = content;
                    sha.TransformBlock(content, 0, content.Length, null, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var sb = new StringBuilder(sha.Hash.Length * 2);
                foreach (byte b in sha.Hash) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }

        public static bool IsPackageRelativePath(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) return false;
            relative = relative.Replace('\\', '/');
            if (relative.StartsWith("/", StringComparison.Ordinal) || relative.Contains(":")) return false;
            foreach (string seg in relative.Split('/'))
                if (seg == ".." || seg == ".") return false;
            return true;
        }

        public static bool HasResource(string packagePath, string relative)
        {
            if (string.IsNullOrEmpty(packagePath) || !IsPackageRelativePath(relative)) return false;
            relative = relative.Replace('\\', '/');
            try
            {
                if (Directory.Exists(packagePath))
                    return File.Exists(Path.Combine(packagePath, relative));
                if (!File.Exists(packagePath)) return false;
                using (var archive = ZipFile.OpenRead(packagePath))
                    return archive.Entries.Any(e => e.FullName.Replace('\\', '/').Equals(relative, StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        public static byte[] ReadResource(string packagePath, string relative) =>
            ReadResource(packagePath, relative, MaxAssetBytes);

        public static byte[] ReadResource(string packagePath, string relative, int maxBytes)
        {
            if (string.IsNullOrEmpty(packagePath) || !IsPackageRelativePath(relative) || maxBytes < 0) return null;
            relative = relative.Replace('\\', '/');
            if (Directory.Exists(packagePath))
            {
                string p = Path.Combine(packagePath, relative);
                if (!File.Exists(p) || new FileInfo(p).Length > maxBytes) return null;
                using (var s = File.OpenRead(p)) return ReadBounded(s, maxBytes);
            }
            if (!File.Exists(packagePath)) return null;
            using (var archive = ZipFile.OpenRead(packagePath))
            {
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.Replace('\\', '/').Equals(relative, StringComparison.OrdinalIgnoreCase));
                if (entry == null || entry.Length > maxBytes) return null;
                using (var s = entry.Open()) return ReadBounded(s, maxBytes);
            }
        }

        private static byte[] ReadBounded(Stream stream, int maxBytes)
        {
            using (var output = new MemoryStream())
            {
                var buffer = new byte[81920];
                int total = 0, read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (read > maxBytes - total) return null;
                    output.Write(buffer, 0, read);
                    total += read;
                }
                return output.ToArray();
            }
        }
    }
}
