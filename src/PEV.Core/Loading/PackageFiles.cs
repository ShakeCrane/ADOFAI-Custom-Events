using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PEV.Loading
{
    // The scan owns the budget, including attempts which later fail validation. Never choose
    // a provider from an incomplete directory after a limit has interrupted discovery.
    internal sealed class ScanBudget
    {
        internal const int MaxPackages = 128;
        internal const int MaxEntries = 4096;
        internal const int MaxPackageBytes = 128 * 1024 * 1024;
        internal const int MaxScanBytes = 256 * 1024 * 1024;
        private int _packages, _entries, _events;
        private long _bytes, _archives;
        internal bool Exhausted { get; private set; }

        internal void Package() => Check(++_packages > MaxPackages, "package count");
        internal void Entry() => Check(++_entries > 16384, "entry count");
        internal void Events(int count) => Check((_events += count) > 4096, "event count");
        internal void Expand(long bytes) => Check((_bytes += bytes) > MaxScanBytes, "expanded data");
        internal void Archive(long bytes) => Check((_archives += bytes) > MaxScanBytes, "archive data");

        private void Check(bool over, string limit)
        {
            if (!over) return;
            Exhausted = true;
            throw new InvalidDataException("chart scan budget exceeded: " + limit);
        }
    }

    /// <summary>One revision of every package resource, including scripts and icons.</summary>
    internal sealed class PackageFiles
    {
        private readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private readonly ScanBudget _budget;
        private int _entries;
        private long _size;

        private PackageFiles(ScanBudget budget) { _budget = budget; }
        internal IEnumerable<string> Names => _files.Keys;

        internal static PackageFiles Capture(string path, ScanBudget budget)
        {
            string full = Path.GetFullPath(path);
            var files = new PackageFiles(budget);
            if (Directory.Exists(full))
            {
                CheckDirectory(full);
                files.Walk(full, "");
            }
            else
            {
                CheckDirectory(Path.GetDirectoryName(full));
                RejectLink(full);
                using (var file = File.OpenRead(full))
                {
                    budget.Archive(file.Length);
                    CheckArchive(file);
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
                    {
                        foreach (var entry in archive.Entries)
                        {
                            string name = entry.FullName.Replace('\\', '/');
                            bool directory = name.EndsWith("/", StringComparison.Ordinal);
                            files.Count(directory ? name.Substring(0, name.Length - 1) : name);
                            if (!directory) files.Add(name, entry.Length, entry.Open);
                        }
                    }
                }
            }
            return files;
        }

        // ZipArchive.Entries materializes the entire central directory before yielding item 1.
        // Bound it before opening. Multi-volume and ZIP64 archives are outside these budgets.
        internal static void CheckArchive(Stream input)
        {
            if (input.Length > ScanBudget.MaxPackageBytes) throw new InvalidDataException("package archive exceeds 128 MiB");
            int length = (int)Math.Min(22 + ushort.MaxValue, input.Length);
            input.Position = input.Length - length;
            byte[] end = new BinaryReader(input, Encoding.UTF8, leaveOpen: true).ReadBytes(length);
            input.Position = 0;
            for (int i = end.Length - 22; i >= 0; i--)
            {
                if (end[i] != 0x50 || BitConverter.ToUInt32(end, i) != 0x06054b50 ||
                    i + 22 + BitConverter.ToUInt16(end, i + 20) != end.Length) continue;
                int entries = BitConverter.ToUInt16(end, i + 10);
                uint bytes = BitConverter.ToUInt32(end, i + 12);
                long start = BitConverter.ToUInt32(end, i + 16);
                if (BitConverter.ToUInt32(end, i + 4) != 0 || entries > ScanBudget.MaxEntries ||
                    bytes > 2 * 1024 * 1024 || start + bytes != input.Length - end.Length + i)
                    throw new InvalidDataException("unsupported or oversized ZIP directory");
                return;
            }
            throw new InvalidDataException("invalid ZIP directory");
        }

        private void Walk(string dir, string prefix)
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(dir))
            {
                string name = prefix + Path.GetFileName(path);
                Count(name);
                if ((RejectLink(path) & FileAttributes.Directory) != 0) Walk(path, name + "/");
                else Add(name, new FileInfo(path).Length, () => File.OpenRead(path));
            }
        }

        private void Count(string name)
        {
            _budget.Entry();
            if (++_entries > ScanBudget.MaxEntries) throw new InvalidDataException("too many package entries");
            if (!EventLoader.IsPackageRelativePath(name)) throw new InvalidDataException("invalid package path: " + name);
        }

        private void Add(string name, long size, Func<Stream> open)
        {
            if (_files.ContainsKey(name)) throw new InvalidDataException("duplicate archive entry: " + name);
            int limit = name.Equals(EventLoader.ManifestName, StringComparison.OrdinalIgnoreCase)
                ? EventLoader.MaxManifestBytes : EventLoader.MaxAssetBytes;
            if (size < 0 || size > limit || (_size += size) > ScanBudget.MaxPackageBytes)
                throw new InvalidDataException("package expansion limit exceeded: " + name);
            _budget.Expand(size);
            using (var stream = open())
                _files.Add(name, ReadExact(stream, (int)size));
        }

        internal static byte[] ReadExact(Stream stream, int length)
        {
            var bytes = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(bytes, offset, length - offset);
                if (read == 0) throw new EndOfStreamException("short package entry");
                offset += read;
            }
            if (stream.ReadByte() >= 0) throw new InvalidDataException("package entry length changed");
            return bytes;
        }

        internal static void CheckDirectory(string directory)
        {
            for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
                RejectLink(dir.FullName);
        }

        internal static FileAttributes RejectLink(string path)
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("symbolic link is not allowed: " + Path.GetFileName(path));
            return attrs;
        }

        internal byte[] Get(string relative, int limit = EventLoader.MaxAssetBytes)
        {
            if (relative == null || !_files.TryGetValue(relative.Replace('\\', '/'), out var bytes) || bytes.Length > limit)
                return null;
            return bytes;
        }

        // Content v1: ordinal path order; UTF-8 slash paths and uncompressed file bodies,
        // each prefixed with its 32-bit little-endian length. Independent of ZIP timestamps.
        internal string ContentHash()
        {
            using (var sha = SHA256.Create())
            {
                void Append(byte[] bytes)
                {
                    int n = bytes.Length;
                    byte[] size = { (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24) };
                    sha.TransformBlock(size, 0, size.Length, null, 0);
                    sha.TransformBlock(bytes, 0, n, null, 0);
                }
                foreach (string name in _files.Keys.OrderBy(x => x, StringComparer.Ordinal))
                {
                    Append(Encoding.UTF8.GetBytes(name));
                    Append(_files[name]);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }
    }
}
