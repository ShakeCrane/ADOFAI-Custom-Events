using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PEV.Loading;

namespace PEV.Editor
{
    // The host flattens every path with GetFileName. Keep archive names explicit instead:
    // a subdirectory is significant even if no other file currently shares its basename.
    internal sealed class ExportArchive
    {
        private readonly Dictionary<string, string> _sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex WorldName = new Regex(@"\A(main|sub[1-9][0-9]*)\.adofai\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private long _bytes;
        internal readonly string Root;
        internal readonly string Stage;
        internal bool HasSubdirectories => _folders.Count != 0;
        internal List<string> StagedFiles => _sources.Keys.Select(name => Path.Combine(Stage, name)).ToList();

        internal ExportArchive(string directory, string stage)
        {
            Root = Path.GetFullPath(directory);
            if (stage == null) return; // The missing-files check has no filesystem side effects.
            Stage = Path.GetFullPath(stage);
            Directory.CreateDirectory(Stage);
            PackageFiles.CheckDirectory(Stage);
            if (Directory.EnumerateFileSystemEntries(Stage).Any())
                throw new InvalidDataException("Export requires an empty temporary directory.");
        }

        private bool Reserve(string name, string source, long size)
        {
            if (_sources.TryGetValue(name, out var existing))
            {
                if (source != null && string.Equals(existing, source, StringComparison.Ordinal)) return false;
                throw new InvalidDataException("Conflicting archive entry: " + name);
            }
            if (_folders.Contains(name)) throw new InvalidDataException("File overlaps a directory: " + name);
            for (int i = name.IndexOf('/'); i >= 0; i = name.IndexOf('/', i + 1))
            {
                string folder = name.Substring(0, i);
                if (_sources.ContainsKey(folder)) throw new InvalidDataException("File overlaps a directory: " + folder);
                _folders.Add(folder);
            }
            // ZipUtils.Unzip rejects larger archives on the receiving machine.
            if (_sources.Count >= 10000 || size > 2000L * 1024 * 1024 - _bytes)
                throw new InvalidDataException("ADOFAI archive limit exceeded: " + name);
            _bytes += size;
            _sources.Add(name, source);
            return true;
        }

        internal void AddChart(string name, string text)
        {
            if (!WorldName.IsMatch(name)) throw new InvalidDataException("Invalid world name: " + name);
            Reserve(name, null, Encoding.UTF8.GetByteCount(text));
            if (Stage != null) File.WriteAllText(Path.Combine(Stage, name), text, new UTF8Encoding(false));
        }

        internal void AddFile(string relative, bool required = true) => Copy(relative, required, package: false);

        private void Copy(string relative, bool required, bool package)
        {
            if (!EventLoader.IsPackageRelativePath(relative))
                throw new InvalidDataException("Unsafe chart asset: " + relative);
            string name = relative.Replace('\\', '/');
            // Loading discovers worlds and packages by their names in the root directory.
            // A provider or object asset must not introduce an unchecked source there.
            if (WorldName.IsMatch(name) || (!package && !name.Contains("/") && name.EndsWith(".event", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Reserved archive name: " + name);
            string source = ChartPackages.ResolveChartAsset(name, Root);
            if (source == null)
            {
                if (!required && !File.Exists(Path.Combine(Root, name))) return;
                throw new InvalidDataException("Missing or unsafe chart asset: " + name);
            }
            long size = new FileInfo(source).Length;
            if (!Reserve(name, source, size) || Stage == null) return;
            string target = Path.Combine(Stage, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(source, target);
            if (new FileInfo(target).Length != size)
                throw new InvalidDataException("Asset changed during export: " + name);
        }

        internal void AddPackage(PackageSnapshot package) => Copy(Relative(package.SourcePath), true, package: true);
        internal void AddAbsolute(string path) => AddFile(Relative(path));

        private string Relative(string path)
        {
            string prefix = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Asset outside chart directory: " + path);
            return full.Substring(prefix.Length);
        }

        internal void WriteZip(string destination)
        {
            string target = Path.GetFullPath(destination);
            if (_sources.Values.Contains(target, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("The output would overwrite a chart asset: " + target);
            string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create, Encoding.UTF8))
                    foreach (string name in _sources.Keys)
                        zip.CreateEntryFromFile(Path.Combine(Stage, name), name);

                // Verify the extracted bytes and names before replacing any existing delivery.
                using (var zip = ZipFile.OpenRead(temporary))
                using (var sha = SHA256.Create())
                {
                    if (zip.Entries.Count != _sources.Count) throw new InvalidDataException("Incomplete archive");
                    foreach (string name in _sources.Keys)
                    {
                        var entry = zip.GetEntry(name) ?? throw new InvalidDataException("Missing archive entry: " + name);
                        using (var packed = entry.Open())
                        using (var original = File.OpenRead(Path.Combine(Stage, name)))
                            if (entry.Length != original.Length || !sha.ComputeHash(original).SequenceEqual(sha.ComputeHash(packed)))
                                throw new InvalidDataException("Archive verification failed: " + name);
                    }
                }
                if (File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
