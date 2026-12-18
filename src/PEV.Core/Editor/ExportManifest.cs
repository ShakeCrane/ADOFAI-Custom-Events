using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ADOFAI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Model;
using PEV.Objects;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Editor
{
    // Read the encoded document, not the current editor's registry or live instance list.
    // Providers run on a detached package context, including for disabled and sub-world rows.
    internal sealed class ExportManifest
    {
        private readonly ExportArchive _archive;
        private readonly Action<string> _log;
        private readonly HashSet<PackageSnapshot> _included = new HashSet<PackageSnapshot>();
        private LoadReport _catalog;

        internal ExportManifest(ExportArchive archive, Action<string> log)
        {
            _archive = archive;
            _log = log;
        }

        internal static bool HasExtension(LevelData level)
        {
            var state = ChartDependencies.Get(level);
            if (state.Error != null || state.WriteBlockReason != null || state.OpaqueRoot != null || state.InvalidRoot != null ||
                state.Entries.Count != 0 || state.ExtraRootFields.Count != 0) return true;
            bool Marked(LevelEvent row) => row != null && (LevelStorage.TryGetData(row, out _) ||
                LevelStorage.IsVirtualTypeRange((int)row.eventType) ||
                row.eventType == LevelEventType.EditorComment && EventInstanceData.IsPevComment(row.GetString("comment")) ||
                row.eventType == LevelEventType.AddDecoration &&
                    DecorationCarrier.Read(row.GetString("decorationImage"), row.GetString("maskingTarget"), out _) != null);
            return level?.levelEvents?.Any(Marked) == true || level?.decorations?.Any(Marked) == true;
        }

        internal static bool HasExtension(string text)
        {
            var root = ReadRoot(text);
            return root.ContainsKey(ChartDependencies.RootKey) ||
                Rows(root["actions"]).Any(row => (string)row["eventType"] == "EditorComment" &&
                    EventInstanceData.IsPevComment((string)row["comment"])) ||
                Rows(root["decorations"]).Any(row => (string)row["eventType"] == "AddDecoration" &&
                    DecorationCarrier.Read((string)row["decorationImage"], (string)row["maskingTarget"], out _) != null);
        }

        private static JObject ReadRoot(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("Trailing chart data");
            return root;
        }

        internal void AddChart(string name, string text)
        {
            try
            {
                var root = ReadRoot(text);
                _archive.AddChart(name, text);
                var fields = new Dictionary<string, object>();
                if (root.TryGetValue(ChartDependencies.RootKey, out var pev)) fields[ChartDependencies.RootKey] = pev;
                var state = ChartDependencies.Read(fields);
                if (state.Error != null) throw new InvalidDataException(state.Error);
                foreach (string file in ObjectRecords.ExportFiles(state, _archive.Root, message => _log?.Invoke(name + ": " + message)))
                    _archive.AddAbsolute(file);
                if (_archive.Stage != null) ObjectRecords.ExportFiles(state, _archive.Stage, null);
                Collect(root, state, name == "main.adofai");
            }
            catch (Exception ex)
            {
                throw new InvalidDataException(name + ": " + ex.Message, ex);
            }
        }

        private void Collect(JObject root, ChartDependencies.State state, bool main)
        {
            void Asset(JToken value)
            {
                if (value?.Type == JTokenType.String && !string.IsNullOrEmpty((string)value))
                    _archive.AddFile((string)value);
            }
            var settings = root["settings"];
            foreach (string key in new[] { "previewImage", "previewIcon", "artistPermission", "bgImage", "songFilename", "bgVideo" })
                Asset(settings?[key]);

            var instances = new Dictionary<PackageSnapshot, List<IParamSnapshot>>();
            var uids = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<(JObject Row, EventKind Kind, EventInstanceData Data)>();

            void AddEvent(JObject row, EventKind kind, EventInstanceData data, string error)
            {
                if (data == null) return;
                if (data.IsPlaceholder || data.NonObjectPayload != null || error != null)
                    throw new InvalidDataException(error ?? "Invalid event payload: " + data.Id);
                if (!string.IsNullOrEmpty(data.Uid) && !uids.Add(data.Uid))
                    throw new InvalidDataException("Duplicate event UID: " + data.Uid);
                rows.Add((row, kind, data));
            }

            foreach (var row in Rows(root["actions"]))
            {
                switch ((string)row["eventType"])
                {
                    case "EditorComment":
                        var data = EventInstanceData.ParseComment((string)row["comment"], out string error);
                        AddEvent(row, EventKind.Action, data, error);
                        break;
                    case "CustomBackground": Asset(row["bgImage"]); break;
                    case "ColorTrack": case "RecolorTrack": Asset(row["trackTexture"]); break;
                    case "MoveDecorations": Asset(row["decorationImage"]); break;
                }
            }
            foreach (var row in Rows(root["decorations"]))
            {
                string type = (string)row["eventType"];
                if (type == "AddDecoration")
                {
                    var data = DecorationCarrier.Read((string)row["decorationImage"], (string)row["maskingTarget"], out var error);
                    if (data != null)
                    {
                        AddEvent(row, EventKind.Decoration, data, error);
                        continue;
                    }
                }
                if (type == "AddDecoration" || type == "AddParticle") Asset(row["decorationImage"]);
            }
            if (rows.Count == 0 && state.Entries.Count == 0) return;
            // Resolve the complete set before binding any row. An explicit claim elsewhere
            // in this chart can disambiguate (or invalidate) an otherwise legacy row.
            var selected = Resolve(state, rows.Select(r => r.Data).ToArray());
            foreach (var (row, kind, data) in rows)
            {
                var package = selected.SingleOrDefault(p => (data.PackageId == null || data.PackageId == p.PackageId) &&
                    p.Events.Any(e => e.Id == data.Id && e.Kind == kind));
                if (package == null || package.Version != data.Version)
                    throw new InvalidDataException($"Missing, ambiguous or incompatible event: {data.PackageId}/{data.Id} v{data.Version}");
                if (main && EventRegistry.TryGetById(data.Id, out var live) &&
                    EventLoader.SnapshotOf(live) is PackageSnapshot pinned &&
                    (pinned.ContentSha256V1 != package.ContentSha256V1 || !ChartPackages.SamePath(pinned.SourcePath, package.SourcePath)))
                    throw new InvalidDataException("Package changed since opening chart: " + package.PackageId);
                Include(package);
                var manifest = package.Events.Single(e => e.Id == data.Id);
                data.Materialize(manifest.Params);
                foreach (var param in manifest.Params)
                {
                    if (param.Type != "File" && string.IsNullOrEmpty(param.FileKind)) continue;
                    if (!data.Effective.TryGetValue(param.Name, out object value) || value == null) continue;
                    if (!(value is string path)) throw new InvalidDataException($"Invalid file parameter: {data.Id}.{param.Name}");
                    if (path.Length != 0) _archive.AddFile(path);
                }
                if (package.Tier == RuntimeTier.Script) continue;
                if (!instances.TryGetValue(package, out var group)) instances[package] = group = new List<IParamSnapshot>();
                group.Add(new ExportSnapshot(row, data, manifest));
            }
            foreach (var problem in NativeModuleLoader.ValidateBatch(instances.Keys))
                throw new InvalidDataException(problem.Key.PackageId + ": " + problem.Value);
            foreach (var pair in instances) CollectNative(pair.Key, pair.Value.AsReadOnly());
        }

        private List<PackageSnapshot> Resolve(ChartDependencies.State state, IReadOnlyList<EventInstanceData> rows)
        {
            _catalog ??= EventLoader.ScanChartDirectory(_archive.Root);
            var issues = new List<string>();
            var chosen = PackageSelection.Resolve(_catalog.Packages, state, rows, issues);
            foreach (var dep in state.Entries)
            {
                var match = chosen.SingleOrDefault(p => p.PackageId == dep.PackageId);
                if (match == null)
                    throw new InvalidDataException($"Missing, ambiguous or incompatible package: {dep.PackageId} v{dep.Version}");
                Include(match);
            }
            if (state.Entries.Count > 0) chosen.RemoveAll(p => state.Find(p.PackageId) == null);
            return chosen;
        }

        private void Include(PackageSnapshot package)
        {
            if (!_included.Add(package)) return;
            string feature = EventLoader.MissingCapability(package, editor: true);
            if (feature != null) throw new InvalidDataException(package.PackageId + ": missing capability " + feature);
            if (package.Tier != RuntimeTier.Script && !Plugin.Trust.IsTrusted(package.AssemblySha256))
                throw new InvalidDataException("Untrusted native package: " + package.PackageId);
            _archive.AddPackage(package);
            if (_archive.Stage == null) return;
            string staged = Path.Combine(_archive.Stage, Path.GetFileName(package.SourcePath));
            if (PackageFiles.Capture(staged, new ScanBudget()).ContentHash() != package.ContentSha256V1)
                throw new InvalidDataException("Package changed during export: " + package.PackageId);
        }

        private void CollectNative(PackageSnapshot package, IReadOnlyList<IParamSnapshot> rows)
        {
            var manifest = package.Events[0];
            using var scope = new ExportScope(manifest, _archive.Root);
            using var module = NativeModuleLoader.CreateModule(manifest, scope, scope) ??
                throw new InvalidDataException("Cannot open export provider: " + package.PackageId);
            if (!(module is IExportAssetProvider provider)) return;
            var assets = provider.CollectExportAssets(rows) ??
                throw new InvalidDataException("Unknown asset list for package: " + package.PackageId);
            foreach (var asset in assets) _archive.AddFile(asset.RelativePath, asset.Required);
        }

        private static IEnumerable<JObject> Rows(JToken rows)
        {
            if (rows == null) yield break;
            if (!(rows is JArray list)) throw new InvalidDataException("Invalid chart event array");
            foreach (var row in list) yield return row as JObject ?? throw new InvalidDataException("Invalid chart row");
        }

        // Do not create a live LevelEvent just to obtain metadata from a world file.
        private sealed class ExportSnapshot : IParamSnapshot
        {
            private readonly ParamSnapshotImpl _values;
            internal ExportSnapshot(JObject row, EventInstanceData data, EventManifest manifest)
            {
                _values = new ParamSnapshotImpl(null, data, manifest);
                Kind = manifest.Kind;
                int? floor = (int?)row["floor"];
                Floor = Kind == EventKind.Decoration && floor < 0 ? null : floor;
                Enabled = (bool?)row["active"] ?? true;
                Tag = (string)row["tag"] ?? string.Empty;
            }

            public EventUid Uid => _values.Uid;
            public string EventId => _values.EventId;
            public string PackageId => _values.PackageId;
            public string Version => _values.Version;
            public EventKind Kind { get; }
            public int? Floor { get; }
            public bool Enabled { get; }
            public string Tag { get; }
            public IReadOnlyDictionary<string, object> Raw => _values.Raw;
            public bool Has(string name) => _values.Has(name);
            public T Get<T>(string name, T fallback = default) => _values.Get(name, fallback);
            public string GetString(string name, string fallback = "") => _values.GetString(name, fallback);
            public double GetDouble(string name, double fallback = 0) => _values.GetDouble(name, fallback);
            public float GetFloat(string name, float fallback = 0) => _values.GetFloat(name, fallback);
            public int GetInt(string name, int fallback = 0) => _values.GetInt(name, fallback);
            public bool GetBool(string name, bool fallback = false) => _values.GetBool(name, fallback);
        }
    }
}
