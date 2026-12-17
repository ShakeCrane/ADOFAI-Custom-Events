using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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
            return (LevelEventType)StableId.FromEventId(eventId ?? "");
        }

        /// <summary>Remove only metadata published by the previously open chart.</summary>
        internal static void ClearChart()
        {
            foreach (var item in ByType)
            {
                string key = ((int)item.Key).ToString();
                if (GCS.levelEventsInfo != null && InfoByType.TryGetValue(item.Key, out var info) &&
                    GCS.levelEventsInfo.TryGetValue(key, out var current) && ReferenceEquals(current, info))
                    GCS.levelEventsInfo.Remove(key);
                if (GCS.levelEventTypeString != null && GCS.levelEventTypeString.TryGetValue(item.Key, out var mapped) && mapped == key)
                    GCS.levelEventTypeString.Remove(item.Key);
                if (GCS.levelEventIcons != null) GCS.levelEventIcons.Remove(item.Key);
            }
            foreach (var sprite in OwnedIcons.Values)
                if (sprite != null) { var texture = sprite.texture; UnityEngine.Object.Destroy(sprite); if (texture != null) UnityEngine.Object.Destroy(texture); }
            OwnedIcons.Clear(); ById.Clear(); TypeById.Clear(); ByType.Clear(); InfoByType.Clear();
            EnumLabels.ClearChart();
        }

        /// <summary>
        /// Adds manifests to the registry and, if the game is already running,
        /// into the dictionaries the editor reads.
        /// </summary>
        public static void RegisterAll(IEnumerable<EventManifest> manifests, Action<string> warn = null)
        {
            foreach (var m in manifests)
            {
                if (ById.TryGetValue(m.Id, out var existing))
                {
                    int cmp = CompareVersions(m.Version, existing.Version);
                    if (cmp == 0)
                    {
                        warn?.Invoke($"duplicate id '{m.Id}' version {m.Version}; keeping {existing.SourcePath}");
                        continue;
                    }
                    if (cmp < 0)
                    {
                        warn?.Invoke($"'{m.Id}' version {m.Version} is older than {existing.Version}; ignored");
                        continue;
                    }
                    warn?.Invoke($"'{m.Id}' upgraded {existing.Version} -> {m.Version}");
                    ById[m.Id] = m;
                    continue;
                }
                ById[m.Id] = m;
            }
        }

        /// <summary>
        /// Publishes every manifest into the game's metadata tables.
        /// Call after ADOStartup.SetupLevelEventsInfo, before InspectorPanel.Init.
        /// </summary>
        public static void PublishToGame(Action<string> log = null)
        {
            if (GCS.levelEventsInfo == null || GCS.levelEventTypeString == null)
            {
                log?.Invoke("game metadata tables not ready; publish skipped");
                return;
            }

            foreach (var m in ById.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                LevelEventType type = AllocateCollisionFreeType(m.Id, log);
                LevelEventInfo info = BuildInfo(m, type, log);
                string key = ((int)type).ToString();

                GCS.levelEventsInfo[key] = info;
                GCS.levelEventTypeString[type] = key;
                EnsureIcon(type, m);

                TypeById[m.Id] = type;
                ByType[type] = m;
                InfoByType[type] = info;
            }

            log?.Invoke($"published {ByType.Count} event types to the editor");
        }

        private static LevelEventType AllocateCollisionFreeType(string eventId, Action<string> log)
        {
            if (TypeById.TryGetValue(eventId, out var existing))
                return existing;

            int candidate = StableId.FromEventId(eventId);
            const int minVirtual = 0x40000000;
            const int maxVirtual = 0x7FFFFFFE;
            for (int probe = 0; probe < 1024; probe++)
            {
                var t = (LevelEventType)candidate;
                bool ownedByOther = ByType.TryGetValue(t, out var owner) && !string.Equals(owner.Id, eventId, StringComparison.Ordinal);
                if (!ownedByOther)
                {
                    if (probe > 0)
                        log?.Invoke($"resolved virtual type id collision for '{eventId}': assigned {candidate} after {probe} probe(s)");
                    return t;
                }
                candidate = candidate >= maxVirtual ? minVirtual : candidate + 1;
            }
            throw new InvalidOperationException($"unable to allocate collision-free virtual type id for '{eventId}'");
        }

        private static LevelEventInfo BuildInfo(EventManifest m, LevelEventType type, Action<string> log)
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
                allowFirstFloor = true,
                isDecoration = false,
                useGroups = grouped,
                groups = BuildGroups(m),
                stretchViewport = false,
                taroDLC = false,
                pro = false
            };

            foreach (var spec in m.Params)
            {
                try
                {
                    ChoiceEnumFactory.Prepare(m, spec);
                    // A decoration-backed manifest keeps its palette entry but does not declare
                    // its own properties: they were injected into AddDecoration instead, and a
                    // second copy here would build a parallel panel nobody can open. Leaving
                    // them out is also what keeps the type from looking like a normal event.
                    if (m.DecorationBacked) continue;

                    // Normal events use the same real-enum dropdown path as decorations.
                    // Their localized options must also be installed in the game's table.
                    try { EnumLabels.Register(spec, log); }
                    catch (Exception e) { log?.Invoke($"enum labels for '{spec.Name}' failed: {e.Message}"); }

                    info.propertiesInfo[spec.Name] = new PropertyInfo(spec.ToPropertyDict(), info);
                }
                catch (Exception)
                {
                    // A bad type literal silently yields no control; record it as a string instead
                    // so the author at least sees the field.
                    var fallback = new Dictionary<string, object>
                    {
                        { "name", spec.Name }, { "type", "String" }
                    };
                    if (spec.Default != null) fallback["default"] = spec.Default.ToString();
                    info.propertiesInfo[spec.Name] = new PropertyInfo(fallback, info);
                }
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

            bool hasExplicitDefault = names.Any(n => declared.TryGetValue(n, out var gs) && gs.IsDefault);
            for (int i = 0; i < names.Count; i++)
            {
                declared.TryGetValue(names[i], out var spec);
                groups.Add(new LevelEventInfo.Group
                {
                    name = names[i],
                    icon = spec?.Icon ?? "",
                    isDefault = hasExplicitDefault ? (spec != null && spec.IsDefault) : (i == 0)
                });
            }
            return groups;
        }

        private static LevelEventCategory ParseCategory(string name)
        {
            if (Enum.TryParse(name, true, out LevelEventCategory parsed) &&
                Enum.IsDefined(typeof(LevelEventCategory), parsed))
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
            if (GCS.levelEventIcons == null) return;
            foreach (var kv in ByType)
                EnsureIcon(kv.Key, kv.Value);
        }

        private static void EnsureIcon(LevelEventType type, EventManifest m)
        {
            if (GCS.levelEventIcons == null) return;
            if (GCS.levelEventIcons.ContainsKey(type)) return;

            Sprite custom = TryLoadIcon(m);
            if (custom != null)
            {
                GCS.levelEventIcons[type] = custom;
                OwnedIcons[type] = custom;
                return;
            }

            // Borrow any built-in sprite so the palette stays constructible.
            foreach (var kv in GCS.levelEventIcons)
            {
                if (kv.Value != null)
                {
                    GCS.levelEventIcons[type] = kv.Value;
                    return;
                }
            }
        }

        private static Sprite TryLoadIcon(EventManifest m)
        {
            if (string.IsNullOrEmpty(m.Icon)) return null;
            Texture2D tex = null;
            try
            {
                byte[] bytes = PEV.Loading.EventLoader.ReadResource(m.SourcePath, m.Icon,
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

        private static int CompareVersions(string a, string b)
        {
            if (Version.TryParse(Normalize(a), out var va) && Version.TryParse(Normalize(b), out var vb))
                return va.CompareTo(vb);
            return string.CompareOrdinal(a, b);
        }

        private static string Normalize(string v)
        {
            if (string.IsNullOrEmpty(v)) return "0.0.0";
            int dots = v.Count(c => c == '.');
            while (dots < 2) { v += ".0"; dots++; }
            return v;
        }
    }
}
