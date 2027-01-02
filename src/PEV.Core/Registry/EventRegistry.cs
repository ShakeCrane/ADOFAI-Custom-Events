using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ADOFAI;
using PEV.Model;
using PEV.Util;
using UnityEngine;
using PropertyInfo = ADOFAI.PropertyInfo;

namespace PEV.Registry
{
    /// <summary>
    /// Turns manifests into game event metadata and keeps the id -> definition map.
    /// Stage 0 established the constraints encoded here:
    ///   - custom types are addressed by numeric string names (no ParseEnum patch needed)
    ///   - every registered type MUST get an icon or the palette build throws
    /// </summary>
    public static class EventRegistry
    {
        private static readonly Dictionary<string, EventManifest> ById =
            new Dictionary<string, EventManifest>(StringComparer.Ordinal);

        private static readonly Dictionary<string, LevelEventType> TypeById =
            new Dictionary<string, LevelEventType>(StringComparer.Ordinal);

        private static readonly Dictionary<LevelEventType, EventManifest> ByType =
            new Dictionary<LevelEventType, EventManifest>();

        private static readonly Dictionary<LevelEventType, LevelEventInfo> InfoByType =
            new Dictionary<LevelEventType, LevelEventInfo>();
        private const int MinVirtual = 0x40000000;
        private const int MaxVirtual = 0x7ffffffe;
        private static readonly List<Action> Withdraw = new List<Action>();
        // Pending Choice identities reserved by public RegisterAll until publish emits
        // (or the chart/session is cleared). Filtered against Types at check time.
        private static readonly HashSet<string> PendingChoiceReservations = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<LevelEventType, Sprite> OwnedIcons = new Dictionary<LevelEventType, Sprite>();

        public static IReadOnlyCollection<EventManifest> All => ById.Values;

        public static bool TryGetById(string id, out EventManifest manifest) =>
            ById.TryGetValue(id ?? "", out manifest);

        public static bool TryGetByType(LevelEventType type, out EventManifest manifest) =>
            ByType.TryGetValue(type, out manifest);

        public static bool TryGetInfo(LevelEventType type, out LevelEventInfo info) =>
            InfoByType.TryGetValue(type, out info);

        public static LevelEventType GetVirtualType(string eventId)
        {
            if (!string.IsNullOrEmpty(eventId) && TypeById.TryGetValue(eventId, out var assigned))
                return assigned;
            int hash = StableId.FromEventId(eventId ?? "");
            // The offline fallback and the live allocator must agree with the storage guard.
            return (LevelEventType)(hash < MinVirtual ? MinVirtual + hash % (MaxVirtual - MinVirtual + 1) : hash);
        }

        private static void Install<TKey, TValue>(Dictionary<TKey, TValue> table, TKey key, TValue value) where TValue : class
        {
            table.Add(key, value);
            Withdraw.Add(() =>
            {
                if (table.TryGetValue(key, out var current) && ReferenceEquals(value, current)) table.Remove(key);
            });
        }

        internal static void ClearChart()
        {
            DecorationParams.ClearChart();
            for (int i = Withdraw.Count - 1; i >= 0; --i) Withdraw[i]();
            Withdraw.Clear();
            foreach (var sprite in OwnedIcons.Values)
            {
                if (sprite == null) continue;
                var texture = sprite.texture;
                UnityEngine.Object.Destroy(sprite);
                if (texture != null) UnityEngine.Object.Destroy(texture);
            }
            OwnedIcons.Clear(); ById.Clear(); TypeById.Clear(); ByType.Clear(); InfoByType.Clear();
            PendingChoiceReservations.Clear();
            PEV.Core.HostRuntimeGateway.Runtime.EnumLabelsClearChart();
        }

        /// <summary>
        /// Adds manifests to the registry and, if the game is already running,
        /// into the dictionaries the editor reads.
        /// </summary>
        public static void RegisterAll(IEnumerable<EventManifest> manifests, Action<string> warn = null)
        {
            var batch = manifests.ToList();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in batch)
            {
                if (m == null || string.IsNullOrEmpty(m.Id) || !ids.Add(m.Id) ||
                    ById.TryGetValue(m.Id, out var existing) && !ReferenceEquals(existing, m))
                    throw new ArgumentException("duplicate or missing event id: " + m?.Id);
                foreach (var spec in m.Params)
                    if (EventManifest.IsReservedParam(m.Kind, spec.Name))
                        throw new ArgumentException($"{m.Id}: reserved parameter '{spec.Name}'");
            }
            // Public registration/publish entry points must not bypass the per-package
            // process budget that ChartPackages applies before catalog activation.
            var plannedChoices = new HashSet<string>(PendingChoiceReservations, StringComparer.Ordinal);
            foreach (var m in batch)
                if (!ChoiceEnumFactory.TryReservePackage(new[] { m }, plannedChoices, out string choiceProblem))
                    throw new InvalidOperationException($"{m.Id}: {choiceProblem}");
            PendingChoiceReservations.UnionWith(plannedChoices);
            foreach (var m in batch) ById[m.Id] = m;
        }

        internal static IOrderedEnumerable<EventManifest> InPackageOrder(IEnumerable<EventManifest> events) =>
            events.OrderBy(m => m.PackageId, StringComparer.Ordinal).ThenBy(m => m.Id, StringComparer.Ordinal);

        public static void PublishToGame(Action<string> log = null)
        {
            if (GCS.levelEventsInfo == null || GCS.levelEventTypeString == null)
            {
                log?.Invoke("game metadata tables not ready; publish skipped");
                return;
            }
            if (ById.Count == 0) return;

            // Reserve both directions: another mod may have supplied only a name, an info or an icon.
            var used = new HashSet<LevelEventType>(ByType.Keys);
            used.UnionWith((LevelEventType[])Enum.GetValues(typeof(LevelEventType)));
            used.UnionWith(GCS.levelEventTypeString.Keys);
            if (GCS.levelEventIcons != null) used.UnionWith(GCS.levelEventIcons.Keys);
            foreach (var name in GCS.levelEventsInfo.Keys.Concat(GCS.levelEventTypeString.Values))
                if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) used.Add((LevelEventType)n);
            foreach (var host in GCS.levelEventsInfo.Values)
                if (host != null) used.Add(host.type);

            // Build the complete set before publishing any entry. A malformed control cannot turn
            // into a string control or leave half of a package installed.
            var staged = new List<(EventManifest Manifest, LevelEventInfo Info)>();
            foreach (var m in InPackageOrder(ById.Values))
            {
                if (TypeById.TryGetValue(m.Id, out var assigned))
                {
                    var prev = InfoByType[assigned];
                    if (GCS.levelEventsInfo.TryGetValue(prev.name, out var current) && !ReferenceEquals(current, prev) ||
                        GCS.levelEventTypeString.TryGetValue(assigned, out var name) && !ReferenceEquals(name, prev.name))
                        throw new InvalidOperationException($"published type for '{m.Id}' has been replaced");
                    staged.Add((m, prev));
                    continue;
                }
                var type = AllocateCollisionFreeType(m.Id, used, log);
                staged.Add((m, BuildInfo(m, type)));
            }
            foreach (var entry in staged)
            {
                var info = entry.Info;
                var type = info.type;
                if (!GCS.levelEventsInfo.ContainsKey(info.name)) Install(GCS.levelEventsInfo, info.name, info);
                if (!GCS.levelEventTypeString.ContainsKey(type)) Install(GCS.levelEventTypeString, type, info.name);
                TypeById[entry.Manifest.Id] = type;
                ByType[type] = entry.Manifest;
                InfoByType[type] = info;
            }
            // Restore reads these keys before the editor (or any palette) necessarily exists.
            if (ById.Values.Any(m => m.DecorationBacked)) DecorationParams.Publish(log);
            EnsureAllIcons(log);
            foreach (var m in ById.Values)
                foreach (var spec in m.Params) PEV.Core.HostRuntimeGateway.Runtime.EnumLabelsRegister(spec, log);
            log?.Invoke($"published {ByType.Count} event types to the editor");
        }

        private static LevelEventType AllocateCollisionFreeType(string eventId, HashSet<LevelEventType> used, Action<string> log)
        {
            int candidate = (int)GetVirtualType(eventId);
            for (int probe = 0; probe <= used.Count; ++probe)
            {
                if (used.Add((LevelEventType)candidate))
                {
                    if (probe != 0) log?.Invoke($"resolved virtual type collision for '{eventId}' at {candidate}");
                    return (LevelEventType)candidate;
                }
                candidate = candidate == MaxVirtual ? MinVirtual : candidate + 1;
            }
            throw new InvalidOperationException($"virtual type table full for '{eventId}'");
        }

        private static LevelEventInfo BuildInfo(EventManifest m, LevelEventType type)
        {
            // Grouped panels are what make a 25-parameter event navigable: the inspector
            // renders one tab per groupName, exactly as native events do. Only switch it on
            // when the manifest actually declares groups, since the flag also changes the
            // panel layout.
            // Panel grouping is only relevant for events that declare their own properties.
            // A decoration-backed type has none here — they live on AddDecoration's panel — so
            // switching grouping on would create an empty tab set behind a palette button.
            bool grouped = !m.DecorationBacked && m.Params.Any(p => !string.IsNullOrEmpty(p.Group));

            var info = new LevelEventInfo
            {
                name = ((int)type).ToString(),
                type = type,
                categories = new List<LevelEventCategory> { ParseCategory(m.Category) },
                propertiesInfo = new Dictionary<string, PropertyInfo>(),
                executionTime = LevelEventExecutionTime.OnBar,
                allowFirstFloor = m.AllowFirstFloor,
                isDecoration = false,
                useGroups = grouped,
                groups = BuildGroups(m),
                stretchViewport = false,
                taroDLC = false,
                pro = false
            };

            foreach (var spec in m.OrderedParams)
            {
                ChoiceEnumFactory.Prepare(m, spec);
                if (m.DecorationBacked) continue;
                var dict = spec.ToPropertyDict();
                if (grouped && string.IsNullOrEmpty(spec.Group)) dict["group"] = info.groups[0].name;
                info.propertiesInfo.Add(spec.Name, new PropertyInfo(dict, info));
            }
            return info;
        }

        /// <summary>
        /// Sidebar sub-tabs, in first-declaration order. isDefault marks the tab the panel
        /// opens on, so the geometry group is picked deliberately rather than by luck.
        /// </summary>
        private static List<LevelEventInfo.Group> BuildGroups(EventManifest m)
        {
            var groups = new List<LevelEventInfo.Group>();
            var declared = new Dictionary<string, GroupSpec>(StringComparer.Ordinal);
            if (m.Groups != null)
            {
                foreach (var g in m.Groups)
                    if (!string.IsNullOrEmpty(g.Name) && !declared.ContainsKey(g.Name))
                        declared[g.Name] = g;
            }

            var names = new List<string>();
            if (m.Groups != null)
            {
                foreach (var g in m.Groups)
                    if (!string.IsNullOrEmpty(g.Name) && !names.Contains(g.Name))
                        names.Add(g.Name);
            }
            foreach (var p in m.Params)
            {
                if (string.IsNullOrEmpty(p.Group) || names.Contains(p.Group)) continue;
                names.Add(p.Group);
            }

            // InspectorPanel opens the first tab regardless of isDefault.
            string first = names.FirstOrDefault(n => declared.TryGetValue(n, out var spec) && spec.IsDefault);
            if (first != null) { names.Remove(first); names.Insert(0, first); }
            foreach (string name in names)
            {
                declared.TryGetValue(name, out var spec);
                groups.Add(new LevelEventInfo.Group { name = name, icon = spec?.Icon ?? "Misc", isDefault = groups.Count == 0 });
            }
            return groups;
        }

        private static LevelEventCategory ParseCategory(string name)
        {
            if (Enum.TryParse(name, true, out LevelEventCategory parsed) &&
                Enum.IsDefined(typeof(LevelEventCategory), parsed) && parsed != LevelEventCategory.Favorites)
                return parsed;
            return LevelEventCategory.VisualFx;
        }

        /// <summary>
        /// Stage 0 finding: GCS.levelEventIcons[type] is indexed unconditionally, so a
        /// missing key aborts LoadEditorProperties and leaves the editor half-built.
        ///
        /// Ordering matters: the icon table does not exist yet at SetupLevelEventsInfo
        /// time, so EnsureIcon is a no-op there. Call this again from a patch that runs
        /// inside scnEditor.Start, after the sprites are loaded.
        /// </summary>
        public static void EnsureAllIcons(Action<string> log = null)
        {
            var icons = GCS.levelEventIcons;
            if (icons == null || !icons.Values.Any(s => !ReferenceEquals(s, null))) return;
            foreach (var kv in ByType)
            {
                if (icons.ContainsKey(kv.Key)) continue;
                if (!OwnedIcons.TryGetValue(kv.Key, out var sprite) || sprite == null)
                {
                    sprite = TryLoadIcon(kv.Value);
                    if (sprite == null)
                    {
                        if (!string.IsNullOrEmpty(kv.Value.Icon)) log?.Invoke($"{kv.Value.Id}: cannot decode icon; using neutral icon");
                        sprite = NeutralIcon();
                    }
                    OwnedIcons[kv.Key] = sprite;
                }
                Install(icons, kv.Key, sprite);
            }
        }

        private static Sprite NeutralIcon()
        {
            const int size = 32;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    int d = Math.Abs(2 * x - size + 1) + Math.Abs(2 * y - size + 1);
                    if (d <= 6 || d >= 20 && d <= 28) pixels[y * size + x] = new Color32(255, 255, 255, 255);
                }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static Sprite TryLoadIcon(EventManifest m)
        {
            if (string.IsNullOrEmpty(m.Icon)) return null;
            Texture2D tex = null;
            try
            {
                byte[] bytes = PEV.Loading.EventLoader.ReadResource(m, m.Icon,
                    PEV.Loading.EventLoader.MaxIconBytes);
                if (bytes == null || bytes.Length == 0) return null;
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!DecodeImage(tex, bytes)) { UnityEngine.Object.Destroy(tex); return null; }
                return Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            }
            catch
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
                return null;
            }
        }

        /// <summary>
        /// Texture2D.LoadImage lives in UnityEngine.ImageConversionModule, which targets
        /// netstandard2.1 and cannot be referenced from a net48 assembly. Call it via
        /// reflection instead of dragging in that dependency.
        /// </summary>
        private static bool DecodeImage(Texture2D tex, byte[] bytes)
        {
            try
            {
                var t = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                var method = t?.GetMethod("LoadImage",
                    new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) });
                if (method == null) return false;
                object result = method.Invoke(null, new object[] { tex, bytes, false });
                return result is bool ok && ok;
            }
            catch
            {
                return false;
            }
        }

    }
}
