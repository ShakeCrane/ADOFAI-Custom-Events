using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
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
        public string ContentSha256V1 { get; internal set; }
        internal PackageFiles Files;
        internal Dictionary<string, NativeImage> Images;
        internal string[] RequiredCapabilities = Array.Empty<string>();
        public RuntimeTier Tier;
        public readonly List<EventManifest> Events = new List<EventManifest>();
        internal readonly Dictionary<string, byte[]> VerifiedRuntimeBytes =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class LoadReport
    {
        internal readonly ScanBudget Budget = new ScanBudget();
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

        private static readonly ConditionalWeakTable<EventManifest, PackageSnapshot> Snapshots =
            new ConditionalWeakTable<EventManifest, PackageSnapshot>();

        internal static PackageSnapshot SnapshotOf(EventManifest manifest) =>
            manifest != null && Snapshots.TryGetValue(manifest, out var snapshot) ? snapshot : null;

        public static LoadReport ScanChartDirectory(string root)
        {
            var report = new LoadReport();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return report;
            try
            {
                PackageFiles.CheckDirectory(root);
                var paths = new List<string>();
                int count = 0;
                foreach (var path in Directory.EnumerateFileSystemEntries(root))
                {
                    if (++count > 32768) throw new InvalidDataException("chart directory entry limit exceeded");
                    if (!path.EndsWith(".event", StringComparison.OrdinalIgnoreCase) ||
                        (File.GetAttributes(path) & FileAttributes.Directory) != 0) continue;
                    if (paths.Count == ScanBudget.MaxPackages) throw new InvalidDataException("chart package count limit exceeded");
                    paths.Add(path);
                }
                foreach (var path in paths.OrderBy(p => p, StringComparer.Ordinal))
                {
                    AddFromPath(path, report);
                    if (report.Budget.Exhausted) break;
                }
            }
            catch (Exception e)
            {
                report.Errors.Add($"scan '{root}' failed: {e.Message}");
                report.Packages.Clear();
                report.Loaded.Clear();
            }
            return report;
        }

        internal static void AddFromPath(string path, LoadReport report)
        {
            if (report.Budget.Exhausted) return;
            try
            {
                report.Budget.Package();
                var files = PackageFiles.Capture(path, report.Budget);
                byte[] manifestBytes = files.Get(ManifestName, MaxManifestBytes);
                if (manifestBytes == null) throw new InvalidDataException(ManifestName + " missing or exceeds 2 MiB");
                string text = new UTF8Encoding(false, true).GetString(manifestBytes).TrimStart('\uFEFF');
                var root = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                report.Budget.Events(Math.Max(1, (root["events"] as JArray)?.Count ?? 1));
                var definitions = EventManifest.ParsePackage(text, path, out string error);
                if (definitions == null || definitions.Count == 0) throw new InvalidDataException(error);

                var first = definitions[0];
                var snapshot = new PackageSnapshot
                {
                    PackageId = first.PackageId,
                    Version = first.Version,
                    SourcePath = path,
                    Tier = first.Tier,
                    Files = files,
                    ContentSha256V1 = files.ContentHash(),
                    RequiredCapabilities = ParseCapabilities(root["capabilities"])
                };
                var dllEntries = files.Names.Where(p => p.StartsWith("runtime/", StringComparison.OrdinalIgnoreCase) &&
                    p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                if (first.Tier != RuntimeTier.Script)
                {
                    if (!IsPackageRelativePath(first.AssemblyPath) ||
                        !dllEntries.Contains(first.AssemblyPath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException("declared runtime.assembly missing from package: " + first.AssemblyPath);
                    if (dllEntries.Count > 64 || dllEntries.GroupBy(n => Path.GetFileNameWithoutExtension(n),
                        StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
                        throw new InvalidDataException("too many runtime DLLs or duplicate DLL name");
                    snapshot.AssemblySha256 = CaptureAndHashRuntimeAssemblies(files, dllEntries, snapshot.VerifiedRuntimeBytes);
                }

                foreach (var def in definitions)
                {
                    if (def.Tier != RuntimeTier.Native && (!IsPackageRelativePath(def.ScriptEntry) ||
                        files.Get(def.ScriptEntry, MaxScriptBytes) == null))
                        throw new InvalidDataException("script entry missing or exceeds 4 MiB: " + def.ScriptEntry);
                    if (!string.IsNullOrEmpty(def.Icon) && (!IsPackageRelativePath(def.Icon) || files.Get(def.Icon, MaxIconBytes) == null))
                        throw new InvalidDataException("declared icon missing or exceeds 8 MiB: " + def.Icon);

                    def.AssemblySha256 = snapshot.AssemblySha256;
                    def.RuntimeAssemblies.Clear();
                    def.RuntimeAssemblies.AddRange(dllEntries);
                    def.VerifiedRuntimeBytes = snapshot.VerifiedRuntimeBytes;
                    snapshot.Events.Add(def);
                    Snapshots.Add(def, snapshot);
                }
                report.Packages.Add(snapshot);
                report.Loaded.AddRange(definitions);
            }
            catch (Exception e)
            {
                report.Errors.Add($"{Path.GetFileName(path)}: {e.Message}");
                if (report.Budget.Exhausted)
                {
                    report.Packages.Clear();
                    report.Loaded.Clear();
                }
            }
        }

        private static string[] ParseCapabilities(JToken value)
        {
            if (value == null) return Array.Empty<string>();
            if (!(value is JObject obj)) throw new InvalidDataException("capabilities must be an object");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var required = new List<string>();
            foreach (var field in obj.Properties())
            {
                if ((field.Name != "required" && field.Name != "optional") || !(field.Value is JArray list))
                    throw new InvalidDataException("expected capabilities.required/optional arrays");
                foreach (var token in list)
                {
                    var name = token.Type == JTokenType.String ? (string)token : null;
                    if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name != name.Trim() ||
                        !seen.Add(name) || seen.Count > 128) throw new InvalidDataException("invalid or duplicate capability");
                    if (string.Equals(name, "scope.export-only", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("capability 'scope.export-only' is runtime-only and cannot be declared in manifests");
                    if (field.Name == "required") required.Add(name);
                }
            }
            return required.ToArray();
        }

        // This check is for the manifest's minimum host features. Trust is enforced separately
        // before any native entry point; the script facade does not expose native interfaces.
        internal static string MissingCapability(PackageSnapshot package, bool editor)
        {
            foreach (string feature in package.RequiredCapabilities)
            {
                if (!Core.CoreServices.Instance.HasCapability(feature)) return feature;
                if (!editor && (feature.StartsWith("editor.", StringComparison.OrdinalIgnoreCase) ||
                    feature.StartsWith("export.", StringComparison.OrdinalIgnoreCase))) return feature;
                if (package.Tier == RuntimeTier.Script && !feature.StartsWith("storage.", StringComparison.OrdinalIgnoreCase) &&
                    !feature.Equals("runtime.stable-floor-order", StringComparison.OrdinalIgnoreCase)) return feature;
            }
            return null;
        }

        private static string CaptureAndHashRuntimeAssemblies(
            PackageFiles files,
            List<string> sortedDllEntries,
            Dictionary<string, byte[]> capturedBytes)
        {
            using (var sha = SHA256.Create())
            {
                foreach (string rel in sortedDllEntries)
                {
                    byte[] nameBytes = Encoding.UTF8.GetBytes(rel.ToLowerInvariant() + "\0");
                    sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
                    byte[] content = files.Get(rel, MaxAssemblyBytes);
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

        private static readonly char[] InvalidChars = { ':', '*', '?', '"', '<', '>', '|' };

        public static bool IsPackageRelativePath(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.Length > 1024 || relative.IndexOfAny(InvalidChars) >= 0 ||
                relative.Any(c => c < 32)) return false;
            string[] parts = relative.Replace('\\', '/').Split('/');
            if (parts.Length > 64) return false;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 255 || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal)) return false;
                string name = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
                if (name == "CON" || name == "AUX" || name == "PRN" || name == "NUL" ||
                    (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) ||
                    name.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(name[3]))) return false;
            }
            return true;
        }

        internal static string ResolveFile(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(root) || !IsPackageRelativePath(relative)) return null;
            try
            {
                string path = Path.GetFullPath(root);
                PackageFiles.CheckDirectory(path);
                foreach (string part in relative.Replace('\\', '/').Split('/'))
                {
                    path = Path.Combine(path, part);
                    PackageFiles.RejectLink(path);
                }
                return File.Exists(path) ? path : null;
            }
            catch { return null; }
        }

        public static bool HasResource(string packagePath, string relative) =>
            ReadResource(packagePath, relative) != null;

        public static byte[] ReadResource(string packagePath, string relative) =>
            ReadResource(packagePath, relative, MaxAssetBytes);

        internal static byte[] ReadResource(EventManifest manifest, string relative, int maxBytes)
        {
            var snapshot = SnapshotOf(manifest);
            if (snapshot == null) return ReadResource(manifest?.SourcePath, relative, maxBytes);
            return (byte[])snapshot.Files.Get(relative, maxBytes)?.Clone();
        }

        public static byte[] ReadResource(string packagePath, string relative, int maxBytes)
        {
            if (string.IsNullOrEmpty(packagePath) || !IsPackageRelativePath(relative) || maxBytes < 0) return null;
            try { return PackageFiles.Capture(packagePath, new ScanBudget()).Get(relative, maxBytes); }
            catch { return null; }
        }
    }
}
