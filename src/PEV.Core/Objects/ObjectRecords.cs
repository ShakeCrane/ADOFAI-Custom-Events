using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Objects;
using PEV.Loading;
using PEV.Storage;

namespace PEV.Objects
{
    // Keep objects in the existing copy-on-undo chart metadata. Unknown partitions stay opaque.
    internal static class ObjectRecords
    {
        internal const string Key = "objects";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private static bool Identifier(string value) => !string.IsNullOrEmpty(value) && value.Length <= 128 &&
            value != "." && value != ".." && value.All(c => c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' ||
                c >= '0' && c <= '9' || c == '.' || c == '-' || c == '_');

        internal static bool ValidType(string key)
        {
            var parts = key?.Split('/');
            return parts?.Length == 2 && parts.All(Identifier);
        }

        private static string Text(JToken value) => value?.Type == JTokenType.String ? (string)value : null;

        private static int Number(JToken token)
        {
            // The game's MiniJSON also returns integral numbers as doubles.
            if (token?.Type != JTokenType.Integer && token?.Type != JTokenType.Float) return 0;
            double value = (double)token;
            return value > 0 && value <= int.MaxValue && value == Math.Truncate(value) ? (int)value : 0;
        }

        private static void Check(ChartObject record, HashSet<string> ids)
        {
            if (record == null || !Identifier(record.Uid) || !ids.Add(record.Uid) ||
                record.Version < 1 || record.Payload == null)
                throw new InvalidDataException("Invalid or duplicate chart object: " + record?.Uid);
            Utf8.GetByteCount(record.Payload); // Reject unpaired surrogates before the host replaces them.
            foreach (var asset in record.Assets)
                if (asset == null || !EventLoader.IsPackageRelativePath(asset.Path) || asset.Path.Contains('\\') ||
                    asset.Sha256?.Length != 64 || !asset.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Invalid chart object asset: " + asset?.Path);
        }

        internal static IEnumerable<(string Type, ChartObject Record)> Read(ChartDependencies.State state)
        {
            if (state.WriteBlockReason != null) throw new InvalidDataException(state.WriteBlockReason);
            if (state.Error != null || state.OpaqueRoot != null || state.InvalidRoot != null)
                throw new InvalidDataException(state.Error ?? "Unknown pev root");
            if (!state.ExtraRootFields.TryGetValue(Key, out var raw)) yield break;
            if (!(raw is JObject section) || section.Count != 2 || Number(section["schema"]) != 1 ||
                !(section["records"] is JArray rows))
                throw new InvalidDataException("Unknown pev.objects format");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (!(row is JObject item) || item.Count != 5 || !ValidType(Text(item["type"])) ||
                    !(item["assets"] is JArray assets))
                    throw new InvalidDataException("Unknown object type, fields or asset list");
                var files = new List<ObjectAsset>();
                foreach (var value in assets)
                {
                    if (!(value is JObject file) || file.Count != 3 || file["required"]?.Type != JTokenType.Boolean)
                        throw new InvalidDataException("Unknown object asset format");
                    files.Add(new ObjectAsset(Text(file["path"]), (bool)file["required"], Text(file["sha256"])));
                }
                var record = new ChartObject(Text(item["uid"]), Number(item["version"]), Text(item["payload"]), files);
                Check(record, ids);
                yield return (Text(item["type"]), record);
            }
        }

        internal static JObject Replace(ChartDependencies.State state, string typeKey, IReadOnlyList<ChartObject> records)
        {
            if (!ValidType(typeKey)) throw new ArgumentException("Invalid type key");
            var other = Read(state).Where(x => x.Type != typeKey).ToArray();
            var ids = new HashSet<string>(other.Select(x => x.Record.Uid), StringComparer.Ordinal);
            var rows = new JArray();
            if (state.ExtraRootFields.TryGetValue(Key, out var raw))
                foreach (var item in raw["records"])
                    if (Text(item["type"]) != typeKey) rows.Add(item.DeepClone());
            foreach (var record in records)
            {
                Check(record, ids);
                rows.Add(new JObject
                {
                    ["type"] = typeKey, ["uid"] = record.Uid, ["version"] = record.Version,
                    ["payload"] = record.Payload,
                    ["assets"] = new JArray(record.Assets.Select(a => new JObject
                    {
                        ["path"] = a.Path, ["required"] = a.Required, ["sha256"] = a.Sha256
                    }))
                });
            }
            return rows.Count == 0 ? null : new JObject { ["schema"] = 1, ["records"] = rows };
        }

        internal static IReadOnlyList<string> ExportFiles(ChartDependencies.State state, string directory, Action<string> log)
        {
            var rows = Read(state).ToArray();
            foreach (var type in rows.Select(row => row.Type).Distinct(StringComparer.Ordinal))
                log?.Invoke("Requires installed object module: " + type);
            return VerifyAssets(rows.Select(row => row.Record), directory);
        }

        // A different file with the same name must not reach the module after Save As.
        internal static IReadOnlyList<string> VerifyAssets(IEnumerable<ChartObject> records, string directory)
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var record in records)
            {
                foreach (var asset in record.Assets)
                {
                    if (string.IsNullOrEmpty(directory)) throw new InvalidDataException("Unknown object asset directory");
                    var path = ChartPackages.ResolveChartAsset(asset.Path, directory);
                    if (path == null)
                    {
                        if (asset.Required || File.Exists(Path.Combine(directory, asset.Path)))
                            throw new InvalidDataException("Missing or unsafe object asset: " + asset.Path);
                        continue;
                    }
                    if (!files.TryGetValue(path, out var hash))
                    {
                        using var sha = SHA256.Create();
                        using var stream = File.OpenRead(path);
                        files[path] = hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    }
                    if (!string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Object asset SHA-256 mismatch: " + asset.Path);
                }
            }
            return files.Keys.ToArray();
        }
    }
}
