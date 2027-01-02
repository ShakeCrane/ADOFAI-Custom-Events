using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;

namespace PEV.Model
{
    public enum RuntimeTier
    {
        Script = 0,
        Native = 1,
        Hybrid = 2
    }

    public sealed class GlobalSettingSpec
    {
        public string Name;
        public bool Default;
        public readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Label(string locale) => LocalizationHelper.Resolve(Labels, locale, Name);
    }

    public sealed class OptionSpec
    {
        public string Key;
        public readonly Dictionary<string, string> Value = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string ResolveLabel(string locale) => LocalizationHelper.Resolve(Value, locale, Key);
    }

    public sealed class GroupSpec
    {
        public string Name;
        public string Icon;
        public bool IsDefault;
        public readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class ParamSpec
    {
        public string Name;
        public string Type;
        internal string ResolvedType;
        internal string HostEnumQualifiedName;
        internal string EffectiveType => ResolvedType ?? Type;
        public object Default;
        public double? Min;
        public double? Max;
        public string Unit;
        public List<string> Options;
        public string NoteKey;
        public string CustomLabel;
        public string FileKind;
        public string Group;
        public int? Order;
        public bool Hidden;
        public List<string> ShowIf;
        public List<string> HideIf;
        public readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<OptionSpec> OptionLabels = new List<OptionSpec>();

        public string ResolveLabel()
        {
            string lang = null;
            try { lang = RDString.language.ToString(); } catch { }
            return LocalizationHelper.Resolve(Labels, lang, CustomLabel);
        }

        public Dictionary<string, object> ToPropertyDict()
        {
            // Public API callers can construct ParamSpec directly. Revalidate/normalize at
            // this boundary too so the real PropertyInfo never receives malformed metadata.
            if (!EventManifest.EnsureHostReady(this, out string metadataError))
                throw new ArgumentException(metadataError ?? "invalid parameter metadata", Name);
            // Direct ParamSpec callers (including fallback Enum declarations whose original
            // type disappeared) still need a host-resolvable generated Choice enum type.
            PEV.Registry.ChoiceEnumFactory.Prepare(new EventManifest { Id = "param" }, this);
            // ADOFAI's PropertyInfo constructor spells the multi-line type "Text" and maps
            // it to PropertyType.LongString; passing the enum name "LongString" leaves it
            // NotAssigned. Keep the public manifest name, translate at the host boundary.
            string hostType = string.Equals(EffectiveType, "LongString", StringComparison.OrdinalIgnoreCase)
                ? "Text" : EffectiveType;
            if (!string.IsNullOrEmpty(HostEnumQualifiedName)) hostType = HostEnumQualifiedName;
            var d = new Dictionary<string, object>
            {
                { "name", Name },
                { "type", hostType }
            };
            if (Default != null) d["default"] = Default;
            if (Min.HasValue) d["min"] = HostBound(EffectiveType, Min.Value);
            if (Max.HasValue) d["max"] = HostBound(EffectiveType, Max.Value);
            if (!string.IsNullOrEmpty(Unit)) d["unit"] = Unit;
            if (!string.IsNullOrEmpty(NoteKey)) d["noteKey"] = NoteKey;
            // The real PropertyInfo constructor indexes dict["fileType"] unconditionally for
            // File (Audio is its own fallback for unknown values), even though fileKind is
            // documented as optional. Always supply the key.
            if (string.Equals(EffectiveType, "File", StringComparison.OrdinalIgnoreCase))
                d["fileType"] = string.IsNullOrEmpty(FileKind) ? "Audio" : FileKind;
            else if (!string.IsNullOrEmpty(FileKind)) d["fileType"] = FileKind;
            string label = ResolveLabel();
            if (!string.IsNullOrEmpty(label)) d["customLabel"] = label;
            if (!string.IsNullOrEmpty(Group)) d["group"] = Group;
            if (Order.HasValue) d["order"] = Order.Value;
            if (Hidden) d["invisible"] = true;
            if (ShowIf != null && ShowIf.Count > 0) d["showIf"] = ShowIf.Cast<object>().ToList();
            if (HideIf != null && HideIf.Count > 0) d["hideIf"] = HideIf.Cast<object>().ToList();
            return d;
        }

        private static object HostBound(string type, double value)
        {
            // Real PropertyInfo converts Int/Rating/Tile bounds via Convert.ToInt32 and
            // Float/FloatPair bounds via Convert.ToSingle.
            if (type == "Int" || type == "Rating" || type == "Tile") return (int)value;
            return (float)value;
        }
    }

    /// <summary>
    /// Pure v2.0 event definition loaded from manifest.json (schema 2).
    /// Contains zero feature-specific fields: packages own their own semantics.
    /// </summary>
    public sealed class EventManifest
    {
        public const int SupportedSchema = 2;

        // Runtime truth for manifest parameter types. Studio warns on unknown names, but the
        // game runtime must not hand arbitrary ADOFAI.PropertyType names (for example
        // MinMaxGradient or Vector2Range) to PropertyInfo or native passthrough. "Text" is
        // accepted as the legacy alias of the documented LongString type.
        private static readonly HashSet<string> SupportedParamTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Float", "Int", "Rating", "Bool", "String", "LongString", "Text", "Color",
            "Choice", "Tile", "Vector2", "FloatPair", "File", "Note"
        };

        public int Schema = SupportedSchema;
        public string PackageId;
        public string Id;
        public string Version;
        /// <summary>Old contentSha256V1 values explicitly accepted as previous releases of this package for lock migration.</summary>
        public readonly List<string> LegacyContentSha256V1 = new List<string>();
        /// <summary>Pre-content-hash native release fingerprints (v2.0.0 locks only carry AssemblySha256).</summary>
        public readonly List<string> LegacyAssemblySha256V1 = new List<string>();
        public EventKind Kind;
        public string Category;
        // One-based within a category, including native buttons. Null means append.
        public int? PreferredSlot;
        public bool AllowFirstFloor = true;
        public string Icon;
        public RuntimeTier Tier;
        public string ScriptEntry;
        public string AssemblyPath;
        public string EntryType;
        public string AssemblySha256;
        public readonly List<string> RuntimeAssemblies = new List<string>();
        internal Dictionary<string, byte[]> VerifiedRuntimeBytes;
        public string SourcePath;
        public bool IsPlaceholder;

        public bool DecorationBacked => Kind == EventKind.Decoration;
        /// <summary>Native ADOFAI object family for a decoration-backed event. Default: AddDecoration.</summary>
        public ADOFAI.LevelEventType NativeDecorationType = ADOFAI.LevelEventType.AddDecoration;
        public string DecorationDefaultColor;
        public readonly Dictionary<string, string> DecorationListNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> HiddenDecorationProperties = new HashSet<string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Dictionary<string, string>> LocaleNotes = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        public readonly List<ParamSpec> Params = new List<ParamSpec>();
        public readonly List<GroupSpec> Groups = new List<GroupSpec>();
        public readonly List<GlobalSettingSpec> GlobalSettings = new List<GlobalSettingSpec>();

        /// <summary>Deterministic carrier marker on AddDecoration rows; never user-visible.</summary>
        public string DecorationMarker => "pev/" + Id;

        public string DisplayName => LocaleName(CurrentLocale());
        public string DecorationListName => DecorationListNames.Count > 0
            ? LocalizationHelper.Resolve(DecorationListNames, CurrentLocale(), DisplayName)
            : DisplayName;

        public string LocaleName(string locale) => LocalizationHelper.Resolve(Names, locale, Id);

        private static string CurrentLocale()
        {
            try { return RDString.language.ToString(); } catch { return "English"; }
        }

        private static readonly HashSet<string> ReservedParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "eventType", "floor", "active", "visible", "locked", "selectTarget", "__pevUid"
        };

        public static bool IsReservedDecorationParam(string name) =>
            ReservedParams.Contains(name) || string.Equals(name, "maskingTarget", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "decorationImage", StringComparison.OrdinalIgnoreCase);

        // Applied to declarations only. The storage bridge must still accept our generated panel names.
        internal static bool IsReservedParam(EventKind kind, string name) =>
            string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
            name.StartsWith("__pev", StringComparison.OrdinalIgnoreCase) ||
            (kind == EventKind.Decoration ? IsReservedDecorationParam(name) : ReservedParams.Contains(name));

        internal IEnumerable<ParamSpec> OrderedParams => Params.OrderBy(p => p.Order ?? int.MaxValue);

        public static bool IsValidPackageId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            if (id == "." || id == ".." || id.Contains("..")) return false;
            foreach (char c in id)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    return false;
            }
            return true;
        }

        public static List<EventManifest> ParsePackage(string json, string sourcePath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json)) { error = "manifest.json is empty"; return null; }

            JObject root;
            try { root = JObject.Parse(json); }
            catch (Exception e) { error = "manifest.json parse error: " + e.Message; return null; }

            int schema = 0;
            JToken schemaToken = root["schema"];
            if (schemaToken != null && schemaToken.Type == JTokenType.Integer)
            {
                try { schema = schemaToken.Value<int>(); } catch { schema = 0; }
            }
            if (schema != SupportedSchema)
            {
                error = $"unsupported manifest schema {schema} (expected {SupportedSchema})";
                return null;
            }

            if (!TryText(root["packageId"], out string packageId) || !TryText(root["id"], out string idFallback) ||
                !TryText(root["version"], out string version))
            { error = "packageId/id/version must be strings"; return null; }
            if (packageId == null) packageId = idFallback;
            if (!IsValidPackageId(packageId)) { error = $"invalid packageId '{packageId}'"; return null; }
            if (string.IsNullOrEmpty(version)) { error = "missing version"; return null; }

            var runtimeObj = root["runtime"] as JObject;
            if (root["runtime"] != null && root["runtime"].Type != JTokenType.Null && runtimeObj == null)
            { error = "runtime must be an object"; return null; }
            if (!TryText(runtimeObj?["tier"], out string tierRaw) ||
                !TryText(runtimeObj?["script"], out string scriptEntry) ||
                !TryText(runtimeObj?["assembly"], out string assemblyPath) ||
                !TryText(runtimeObj?["entryType"], out string entryType))
            { error = "runtime.tier/script/assembly/entryType must be strings"; return null; }
            RuntimeTier tier = ParseTier(tierRaw, out bool validTier);
            if (!validTier) { error = "invalid runtime.tier (expected script, native, or hybrid)"; return null; }

            if ((tier == RuntimeTier.Script || tier == RuntimeTier.Hybrid) && string.IsNullOrEmpty(scriptEntry))
            {
                error = "runtime.script is required for script/hybrid tier";
                return null;
            }
            if ((tier == RuntimeTier.Native || tier == RuntimeTier.Hybrid) &&
                (string.IsNullOrEmpty(assemblyPath) || string.IsNullOrEmpty(entryType)))
            {
                error = "runtime.assembly and runtime.entryType are required for native/hybrid tier";
                return null;
            }

            var settings = ParseSettings(root["settings"] as JArray);
            var eventObjects = new List<JObject>();
            JToken eventsToken = root["events"];
            if (eventsToken != null && eventsToken.Type != JTokenType.Null && !(eventsToken is JArray))
            { error = "events must be an array of objects"; return null; }
            if (eventsToken is JArray arr && arr.Count > 0)
            {
                foreach (var token in arr)
                {
                    if (token is JObject evObj) eventObjects.Add(evObj);
                    else { error = "every entry in events[] must be an object"; return null; }
                }
            }
            else
            {
                eventObjects.Add(root);
            }

            var result = new List<EventManifest>(eventObjects.Count);
            var legacyContentHashes = new List<string>();
            if (root["legacyContentSha256V1"] is JArray legacyHashes)
            {
                foreach (var legacyToken in legacyHashes)
                {
                    string hash = TrimOrNull(legacyToken?.Type == JTokenType.String ? legacyToken.Value<string>() : null);
                    if (hash == null || hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)))
                    { error = "legacyContentSha256V1 must be an array of 64-hex SHA-256 strings"; return null; }
                    legacyContentHashes.Add(hash);
                }
            }
            var legacyAssemblyHashes = new List<string>();
            if (root["legacyAssemblySha256V1"] is JArray legacyAssemblies)
            {
                foreach (var legacyToken in legacyAssemblies)
                {
                    string hash = TrimOrNull(legacyToken?.Type == JTokenType.String ? legacyToken.Value<string>() : null);
                    if (hash == null || hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)))
                    { error = "legacyAssemblySha256V1 must be an array of 64-hex SHA-256 strings"; return null; }
                    legacyAssemblyHashes.Add(hash);
                }
            }
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var evObj in eventObjects)
            {
                var manifest = ParseEventEntry(evObj, root, packageId, version, tier, scriptEntry, assemblyPath, entryType, sourcePath, settings, out error);
                if (manifest == null) return null;
                if (!seenIds.Add(manifest.Id))
                {
                    error = "duplicate event id inside package: " + manifest.Id;
                    return null;
                }
                manifest.LegacyContentSha256V1.AddRange(legacyContentHashes);
                manifest.LegacyAssemblySha256V1.AddRange(legacyAssemblyHashes);
                result.Add(manifest);
            }

            return result;
        }

        private static EventManifest ParseEventEntry(
            JObject evObj,
            JObject root,
            string packageId,
            string version,
            RuntimeTier tier,
            string scriptEntry,
            string assemblyPath,
            string entryType,
            string sourcePath,
            List<GlobalSettingSpec> sharedSettings,
            out string error)
        {
            error = null;
            if (!TryText(evObj["id"], out string id))
            { error = "event id must be a string"; return null; }
            if (string.IsNullOrEmpty(id)) { error = "event entry missing id"; return null; }
            if (id == Registry.PlaceholderEvent.Id || id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '/' || c == '\\' || c == ':'))
            {
                error = "event id contains illegal characters: " + id;
                return null;
            }

            if (!TryText(evObj["kind"], out string kindRaw))
            { error = "event kind must be a string"; return null; }
            kindRaw = kindRaw ?? "action";
            EventKind kind;
            if (string.Equals(kindRaw, "action", StringComparison.OrdinalIgnoreCase)) kind = EventKind.Action;
            else if (string.Equals(kindRaw, "decoration", StringComparison.OrdinalIgnoreCase)) kind = EventKind.Decoration;
            else { error = $"invalid event kind '{kindRaw}' (expected action or decoration)"; return null; }

            var slot = evObj["preferredSlot"];
            if (slot != null && (slot.Type != JTokenType.Integer || !int.TryParse(slot.ToString(), out int number) || number < 1))
            { error = $"{id}: preferredSlot must be a positive integer"; return null; }
            var first = evObj["allowFirstFloor"];
            if (first != null && first.Type != JTokenType.Boolean)
            { error = $"{id}: allowFirstFloor must be a boolean"; return null; }

            if (!TryText(evObj["category"], out string category) ||
                !TryText(evObj["icon"], out string eventIcon) || !TryText(root["icon"], out string rootIcon) ||
                !TryText(evObj["script"], out string eventScript))
            { error = $"{id}: category/icon/script must be strings"; return null; }
            var m = new EventManifest
            {
                Schema = SupportedSchema,
                PackageId = packageId,
                Id = id,
                Version = version,
                Kind = kind,
                Category = category ?? "Visual",
                PreferredSlot = (int?)slot,
                AllowFirstFloor = (bool?)first ?? true,
                Icon = eventIcon ?? rootIcon,
                Tier = tier,
                ScriptEntry = eventScript ?? scriptEntry,
                AssemblyPath = assemblyPath,
                EntryType = entryType,
                SourcePath = sourcePath
            };

            ParseLocaleMap(evObj["name"] ?? root["name"], m.Names);
            if (m.Names.Count == 0) m.Names["English"] = id;

            JToken decorationToken = evObj["decoration"];
            if (decorationToken != null && decorationToken.Type != JTokenType.Null && !(decorationToken is JObject))
            { error = $"{id}: decoration must be an object"; return null; }
            if (evObj["decoration"] is JObject deco)
            {
                var defTagTok = deco["defaultTag"];
                if (defTagTok != null && defTagTok.Type != JTokenType.Null)
                {
                    string defTag = defTagTok.Type == JTokenType.String ? defTagTok.Value<string>() : defTagTok.ToString();
                    if (!string.IsNullOrEmpty(defTag))
                    {
                        error = $"{id}: decoration.defaultTag must be empty string";
                        return null;
                    }
                }
                if (!TryText(deco["defaultColor"], out string defaultColor) ||
                    !TryText(deco["nativeType"], out string nativeType))
                { error = $"{id}: decoration.defaultColor/nativeType must be strings"; return null; }
                m.DecorationDefaultColor = defaultColor;
                if (!string.IsNullOrEmpty(nativeType))
                {
                    ADOFAI.LevelEventType parsed;
                    if (nativeType == "AddDecoration") parsed = ADOFAI.LevelEventType.AddDecoration;
                    else if (nativeType == "AddParticle") parsed = ADOFAI.LevelEventType.AddParticle;
                    else if (nativeType == "AddText") parsed = ADOFAI.LevelEventType.AddText;
                    else if (nativeType == "AddObject") parsed = ADOFAI.LevelEventType.AddObject;
                    else
                    {
                        error = $"{id}: decoration.nativeType must be AddDecoration, AddParticle, AddText or AddObject";
                        return null;
                    }
                    m.NativeDecorationType = parsed;
                }
                ParseLocaleMap(deco["listName"], m.DecorationListNames);
                JToken hideToken = deco["hideNative"];
                if (hideToken != null && hideToken.Type != JTokenType.Null && !(hideToken is JArray))
                { error = $"{id}: decoration.hideNative must be an array of strings"; return null; }
                if (hideToken is JArray hideArr)
                {
                    foreach (var h in hideArr)
                    {
                        if (h == null || h.Type != JTokenType.String)
                        { error = $"{id}: decoration.hideNative entries must be strings"; return null; }
                        string field = TrimOrNull(h.Value<string>());
                        if (!string.IsNullOrEmpty(field)) m.HiddenDecorationProperties.Add(field);
                    }
                }
            }

            JToken groupsToken = evObj["groups"];
            if (groupsToken != null && groupsToken.Type != JTokenType.Null && !(groupsToken is JArray))
            { error = $"{id}: groups must be an array of objects"; return null; }
            if (groupsToken is JArray groupsArr)
            {
                foreach (JToken gToken in groupsArr)
                {
                    if (!(gToken is JObject groupObject))
                    { error = $"{id}: groups entries must be objects"; return null; }
                    if (!TryText(gToken["name"], out string gName))
                    { error = $"{id}: group name must be a string"; return null; }
                    if (string.IsNullOrEmpty(gName)) continue;
                    var gs = new GroupSpec
                    {
                        Name = gName
                    };
                    if (!TryText(gToken["icon"], out string groupIcon))
                    { error = $"{id}: group icon must be a string"; return null; }
                    gs.Icon = groupIcon ?? "Misc";
                    JToken groupDefault = gToken["default"];
                    if (groupDefault != null && groupDefault.Type != JTokenType.Null)
                    {
                        if (groupDefault.Type != JTokenType.Boolean)
                        { error = $"{id}: group default must be a boolean"; return null; }
                        gs.IsDefault = groupDefault.Value<bool>();
                    }
                    ParseLocaleMap(gToken["label"], gs.Labels);
                    m.Groups.Add(gs);
                }
            }

            JToken paramsToken = evObj["params"];
            if (paramsToken != null && paramsToken.Type != JTokenType.Null && !(paramsToken is JArray))
            { error = $"{id}: params must be an array of objects"; return null; }
            if (paramsToken is JArray paramsArr)
            {
                var seenParams = new HashSet<string>(StringComparer.Ordinal);
                foreach (JToken pToken in paramsArr)
                {
                    if (!(pToken is JObject paramObject))
                    { error = $"{id}: params entries must be objects"; return null; }
                    var ps = ParseParam(paramObject, m, out error);
                    if (ps == null) return null;
                    if (!seenParams.Add(ps.Name))
                    {
                        error = $"{id}: duplicate param name '{ps.Name}'";
                        return null;
                    }
                    if (IsReservedParam(kind, ps.Name))
                    {
                        error = $"{id}: param name '{ps.Name}' is reserved by the event carrier";
                        return null;
                    }
                    if (ps.Name == "tag" && ps.Type != "String" ||
                        kind == EventKind.Action && ps.Name == "angleOffset" && ps.Type != "Float")
                    { error = $"{id}: incompatible host type '{ps.Type}' for '{ps.Name}'"; return null; }
                    m.Params.Add(ps);
                }
            }
            if (!ValidateVisibilityConditions(m, out error)) return null;

            if (ReferenceEquals(evObj, root) || evObj == (root["events"] as JArray)?.FirstOrDefault())
                m.GlobalSettings.AddRange(sharedSettings);

            return m;
        }

        /// <summary>
        /// ADOFAI's PropertyInfo.ValueMatch indexes propertiesInfo by the referenced control
        /// name and converts Int/Rating/Float comparison values with Convert.ToInt32/ToSingle.
        /// Validate both at parse time so a malformed rule cannot throw from the Inspector.
        /// Decoration manifests may additionally reference read-only native carrier fields.
        /// </summary>
        private static bool ValidateVisibilityConditions(EventManifest manifest, out string error)
        {
            error = null;
            var byName = new Dictionary<string, ParamSpec>(StringComparer.Ordinal);
            foreach (var spec in manifest.Params) byName[spec.Name] = spec;
            foreach (var spec in manifest.Params)
            {
                foreach (var pair in new[] { ("showIf", spec.ShowIf), ("hideIf", spec.HideIf) })
                {
                    if (pair.Item2 == null) continue;
                    for (int i = 0; i + 1 < pair.Item2.Count; i += 2)
                    {
                        string reference = pair.Item2[i];
                        string expected = pair.Item2[i + 1];
                        if (!byName.TryGetValue(reference, out var target))
                        {
                            if (manifest.DecorationBacked &&
                                Registry.DecorationParams.IsNativeConditionReference(manifest, reference))
                            {
                                string nativeType = Registry.DecorationParams.NativeConditionValueType(reference);
                                if (nativeType != null && !IsSafeConditionValue(nativeType, expected, out string nativeReason))
                                {
                                    error = $"{manifest.Id}: '{spec.Name}' {pair.Item1} value '{expected}' is invalid for native {nativeType} '{reference}': {nativeReason}";
                                    return false;
                                }
                                continue;
                            }
                            error = $"{manifest.Id}: '{spec.Name}' {pair.Item1} references unknown parameter '{reference}'";
                            return false;
                        }
                        if (!IsSafeConditionValue(target.Type, expected, out string reason))
                        {
                            error = $"{manifest.Id}: '{spec.Name}' {pair.Item1} value '{expected}' is invalid for {target.Type} '{reference}': {reason}";
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        private static bool IsSafeConditionValue(string type, string value, out string reason)
        {
            reason = null;
            if (value == null) { reason = "value is null"; return false; }
            if (type == "Int" || type == "Rating")
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return true;
                reason = "expected an Int32 integer string";
                return false;
            }
            if (type == "Float")
            {
                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
                    !float.IsNaN(parsed) && !float.IsInfinity(parsed)) return true;
                reason = "expected a finite Single number string";
                return false;
            }
            if (type == "Bool")
            {
                // The host treats only exact "true" and "Enabled" as true; all other text
                // never throws, but malformed rules should be rejected while authoring.
                if (value == "true" || value == "false" || value == "Enabled") return true;
                reason = "expected true, false or Enabled";
                return false;
            }
            // String, Enum and other host branches never parse the comparison text.
            return true;
        }

        private static ParamSpec ParseParam(JObject obj, EventManifest owner, out string error)
        {
            error = null;
            string name = obj["name"] != null && obj["name"].Type == JTokenType.String
                ? TrimOrNull(obj["name"].Value<string>()) : null;
            string type = obj["type"] != null && obj["type"].Type == JTokenType.String
                ? TrimOrNull(obj["type"].Value<string>()) : null;
            if (string.IsNullOrEmpty(name)) { error = "param missing name"; return null; }
            if (string.IsNullOrEmpty(type)) { error = $"param '{name}' missing type"; return null; }
            if (type.StartsWith("Enum:", StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(type.Substring(5)))
                { error = $"{owner.Id}: param '{name}' has an empty Enum type"; return null; }
            }
            else if (!SupportedParamTypes.Contains(type))
            {
                error = $"{owner.Id}: param '{name}' uses unsupported type '{type}'";
                return null;
            }
            if (string.Equals(type, "Text", StringComparison.Ordinal)) type = "LongString";
            double? min = null, max = null;
            foreach (string boundName in new[] { "min", "max" })
            {
                JToken token = obj[boundName];
                if (token == null || token.Type == JTokenType.Null) continue;
                if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                { error = $"{owner.Id}: '{name}' {boundName} must be a scalar number"; return null; }
                try
                {
                    double value = token.Value<double>();
                    if (boundName == "min") min = value; else max = value;
                }
                catch { error = $"{owner.Id}: '{name}' {boundName} is outside the supported numeric range"; return null; }
            }

            bool hidden = false;
            JToken hiddenToken = obj["hidden"];
            if (hiddenToken != null && hiddenToken.Type != JTokenType.Null)
            {
                if (hiddenToken.Type != JTokenType.Boolean)
                { error = $"{owner.Id}: '{name}' hidden must be true or false"; return null; }
                hidden = hiddenToken.Value<bool>();
            }
            int? order = null;
            JToken orderToken = obj["order"];
            if (orderToken != null && orderToken.Type != JTokenType.Null)
            {
                if (orderToken.Type != JTokenType.Integer)
                { error = $"{owner.Id}: '{name}' order must be an integer"; return null; }
                try { order = orderToken.Value<int>(); }
                catch { error = $"{owner.Id}: '{name}' order is outside Int32 range"; return null; }
            }
            string metadataError = null;
            string ReadOptionalText(string key)
            {
                JToken token = obj[key];
                if (token == null || token.Type == JTokenType.Null) return null;
                if (token.Type != JTokenType.String)
                {
                    metadataError = $"{owner.Id}: '{name}' {key} must be a string";
                    return null;
                }
                return TrimOrNull(token.Value<string>());
            }
            string unit = ReadOptionalText("unit"); if (metadataError != null) { error = metadataError; return null; }
            string fileKind = ReadOptionalText("fileKind"); if (metadataError != null) { error = metadataError; return null; }
            if (fileKind == null)
            {
                fileKind = ReadOptionalText("fileType");
                if (metadataError != null) { error = metadataError; return null; }
            }
            string group = ReadOptionalText("group"); if (metadataError != null) { error = metadataError; return null; }

            var p = new ParamSpec
            {
                Name = name,
                Type = type,
                Default = UnwrapDefault(obj["default"]),
                Min = min,
                Max = max,
                Unit = unit,
                FileKind = fileKind,
                Group = group,
                Hidden = hidden,
                Order = order
            };

            ParseLocaleMap(obj["label"], p.Labels);
            p.CustomLabel = LocalizationHelper.Resolve(p.Labels, "English", name);

            JToken optionsToken = obj["options"];
            if (optionsToken != null && optionsToken.Type != JTokenType.Null && !(optionsToken is JArray))
            { error = $"{owner.Id}: '{name}' options must be an array"; return null; }
            if (optionsToken is JArray opts)
            {
                p.Options = new List<string>(opts.Count);
                foreach (var item in opts)
                {
                    if (item.Type == JTokenType.String)
                    {
                        string val = item.Value<string>();
                        p.Options.Add(val);
                        var opt = new OptionSpec { Key = val };
                        opt.Value["English"] = val;
                        p.OptionLabels.Add(opt);
                    }
                    else if (item is JObject oObj)
                    {
                        if (!TryText(oObj["value"], out string val))
                        { error = $"{owner.Id}: '{name}' option value must be a string"; return null; }
                        if (string.IsNullOrEmpty(val)) continue;
                        p.Options.Add(val);
                        var opt = new OptionSpec { Key = val };
                        ParseLocaleMap(oObj["label"], opt.Value);
                        p.OptionLabels.Add(opt);
                    }
                    else
                    { error = $"{owner.Id}: '{name}' options entries must be strings or objects"; return null; }
                }
            }

            if (!EnsureHostReady(p, out error)) { error = owner.Id + ": " + error; return null; }
            if (string.Equals(type, "Note", StringComparison.OrdinalIgnoreCase))
            {
                string key = $"pev.note.{owner.Id}.{name}";
                p.NoteKey = key;
                var noteLocales = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ParseLocaleMap(obj["text"] ?? obj["note"], noteLocales);
                owner.LocaleNotes[key] = noteLocales;
            }

            foreach (string conditionName in new[] { "showIf", "hideIf" })
            {
                JToken token = obj[conditionName];
                if (token == null || token.Type == JTokenType.Null) continue;
                if (!(token is JArray conditionArray) ||
                    conditionArray.Any(t => t.Type == JTokenType.Object || t.Type == JTokenType.Array || t.Type == JTokenType.Null))
                { error = $"{owner.Id}: '{name}' {conditionName} must be an array of scalar name/value pairs"; return null; }
                var values = conditionArray.Select(ConditionTokenText).ToList();
                if (conditionName == "showIf") p.ShowIf = values; else p.HideIf = values;
            }
            if ((p.ShowIf?.Count ?? 0) % 2 != 0 || (p.HideIf?.Count ?? 0) % 2 != 0)
            { error = $"{owner.Id}: '{name}' visibility conditions require name/value pairs"; return null; }

            return p;
        }

        /// <summary>
        /// Resolves an explicit ADOFAI Enum: type name the same way the real PropertyInfo
        /// constructor does (short Ease / ParticleArcMode aliases, simple names from loaded
        /// assemblies, and qualified names with or without an assembly suffix).
        /// </summary>
        internal static Type ResolveEnumType(string declared)
        {
            if (string.IsNullOrWhiteSpace(declared)) return null;
            string raw = declared.Trim();
            int comma = raw.IndexOf(',');
            string typeName = (comma >= 0 ? raw.Substring(0, comma) : raw).Trim();
            string assemblyName = comma >= 0
                ? raw.Substring(comma + 1).Split(',')[0].Trim() : null;
            if (typeName.Length == 0) return null;
            try
            {
                Type qualified = Type.GetType(raw, false);
                if (qualified != null) return qualified.IsEnum ? qualified : qualified;
            }
            catch { }
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            // Built-in aliases are resolved before any global type scan: a third-party
            // assembly defining a global `enum Ease` must not hijack the game's alias.
            string aliasName = typeName == "Ease" ? "DG.Tweening.Ease"
                : typeName == "ParticleArcMode" ? "UnityEngine.ParticleSystemShapeMultiModeValue" : null;
            if (aliasName != null)
            {
                string aliasAssembly = aliasName == "DG.Tweening.Ease" ? "DOTween" : "UnityEngine.ParticleSystemModule";
                if (string.IsNullOrEmpty(assemblyName) ||
                    string.Equals(assemblyName, aliasAssembly, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Type loaded = Type.GetType(aliasName + ", " + aliasAssembly, false);
                        if (loaded != null) return loaded;
                    }
                    catch { }
                }
                foreach (var assembly in assemblies)
                {
                    if (assembly.IsDynamic) continue;
                    if (!string.IsNullOrEmpty(assemblyName) &&
                        !string.Equals(assembly.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        Type alias = assembly.GetType(aliasName, false);
                        if (alias != null) return alias;
                    }
                    catch { }
                }
                // Built-in aliases never fall through to a global type scan: an extension
                // assembly declaring its own global `Ease` must not hijack them.
                return null;
            }
            foreach (var assembly in assemblies)
            {
                if (assembly.IsDynamic) continue;
                if (!string.IsNullOrEmpty(assemblyName) &&
                    !string.Equals(assembly.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    Type direct = assembly.GetType(typeName, false);
                    if (direct != null) return direct;
                }
                catch { }
            }
            if (!typeName.Contains("."))
            {
                foreach (var assembly in assemblies)
                {
                    if (assembly.IsDynamic) continue;
                    if (!string.IsNullOrEmpty(assemblyName) &&
                        !string.Equals(assembly.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase)) continue;
                    Type[] types;
                    try { types = assembly.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                    catch { continue; }
                    foreach (var t in types)
                        if (t != null && t.Name == typeName) return t;
                }
            }
            return null;
        }

        private static bool NormalizeEnum(string specName, string ownerId, ParamSpec p, out string error)
        {
            error = null;
            string rawEnumName = p.Type.Substring(5);
            string enumName = rawEnumName.Trim();
            Type enumType = ResolveEnumType(enumName);
            if (enumType == null)
            {
                // Compatibility fallback: an old assembly-qualified enum may be regenerated
                // from its own option labels when the original type no longer exists.
                if (enumName.Contains(",") && p.OptionLabels != null && p.OptionLabels.Count > 0 &&
                    Registry.ChoiceEnumFactory.ValidOptions(p))
                    return true;
                error = $"{ownerId}: '{specName}' enum type '{enumName}' could not be resolved";
                return false;
            }
            if (!enumType.IsEnum)
            {
                error = $"{ownerId}: '{specName}' type '{enumName}' is not an enum";
                return false;
            }
            // Real PropertyInfo calls Type.GetType on the Enum: text and special-cases the
            // exact strings "Ease"/"ParticleArcMode" for its native dropdown prefab and
            // localization keys. Preserve declarations the host itself resolves; only
            // rewrite names the host could not resolve (for example a cross-assembly full
            // name without an assembly suffix) to a canonical AQN.
            if (!HostResolvesRawEnum(rawEnumName, enumType))
                p.HostEnumQualifiedName = "Enum:" + enumType.AssemblyQualifiedName;
            if (p.Default == null)
            {
                object zero = Enum.ToObject(enumType, 0);
                if (Enum.IsDefined(enumType, zero))
                {
                    p.Default = Enum.GetName(enumType, zero);
                    return true;
                }
                error = $"{ownerId}: '{specName}' requires a defined default for {enumType.Name}";
                return false;
            }
            if (p.Default is string text)
            {
                // Only an exact defined member name is accepted. Enum.Parse alone would also
                // admit numeric strings, signs, whitespace and comma combinations.
                if (!Enum.GetNames(enumType).Contains(text, StringComparer.Ordinal))
                {
                    error = $"{ownerId}: '{specName}' default '{text}' is not a defined member of {enumType.Name}";
                    return false;
                }
                return true;
            }
            bool integral = p.Default is sbyte || p.Default is byte || p.Default is short || p.Default is ushort ||
                            p.Default is int || p.Default is uint || p.Default is long || p.Default is ulong;
            if (!integral)
            {
                error = $"{ownerId}: '{specName}' enum default must be an exact member name or integral value";
                return false;
            }
            long numeric;
            try { numeric = Convert.ToInt64(p.Default, CultureInfo.InvariantCulture); }
            catch { error = $"{ownerId}: '{specName}' enum default is outside the supported integer range"; return false; }
            foreach (string member in Enum.GetNames(enumType))
            {
                try
                {
                    long value = Convert.ToInt64(Enum.Parse(enumType, member), CultureInfo.InvariantCulture);
                    if (value == numeric) { p.Default = member; return true; }
                }
                catch { }
            }
            error = $"{ownerId}: '{specName}' enum default {numeric} is not defined for {enumType.Name}";
            return false;
        }

        private static bool HostResolvesRawEnum(string raw, Type enumType)
        {
            // The real PropertyInfo compares the raw text (no trim) for its alias branches and
            // passes untrimmed text to Type.GetType, so whitespace/aliases must stay exact.
            string text = raw ?? string.Empty;
            if (text == "Ease" || text == "ParticleArcMode") return true;
            if (text != text.Trim()) return false;
            if (text.Contains(","))
            {
                try { return ReferenceEquals(Type.GetType(text, false), enumType); }
                catch { return false; }
            }
            string assemblyName = enumType.Assembly.GetName().Name;
            if (assemblyName == "Assembly-CSharp")
                return string.Equals(text, enumType.FullName, StringComparison.Ordinal);
            // Type.GetType searches the calling assembly (Assembly-CSharp) and mscorlib/System.Private.CoreLib.
            if (assemblyName == "mscorlib" || assemblyName == "System.Private.CoreLib")
                return string.Equals(text, enumType.FullName, StringComparison.Ordinal);
            return false;
        }

        private static bool ValidateDefaultValue(string specName, string ownerId, ParamSpec p, out string error)
        {
            error = null;
            if (p.Type == "Choice" || p.Type.StartsWith("Enum:", StringComparison.Ordinal)) return true;
            if (p.Default == null)
            {
                // Real PropertyInfo.ValueMatch dereferences value_default for FloatPair; unlike
                // Vector2 the constructor leaves it null when the manifest omits default.
                if (p.Type == "FloatPair")
                { error = $"{ownerId}: '{specName}' FloatPair default must be two finite numbers"; return false; }
                return true;
            }
            switch (p.Type)
            {
                case "Float":
                    if (!TryFiniteSingle(p.Default, out _))
                    { error = $"{ownerId}: '{specName}' default must be a finite number"; return false; }
                    return true;
                case "Rating":
                    if (!TryFiniteSingle(p.Default, out _))
                    { error = $"{ownerId}: '{specName}' Rating default must be a finite number"; return false; }
                    try { Convert.ToInt32(p.Default, CultureInfo.InvariantCulture); }
                    catch { error = $"{ownerId}: '{specName}' Rating default is outside Int32 range"; return false; }
                    return true;
                case "Int":
                    if (!(p.Default is sbyte || p.Default is byte || p.Default is short || p.Default is ushort ||
                          p.Default is int || p.Default is uint || p.Default is long))
                    { error = $"{ownerId}: '{specName}' Int default must be a JSON integer"; return false; }
                    try
                    {
                        long iv = Convert.ToInt64(p.Default, CultureInfo.InvariantCulture);
                        if (iv < int.MinValue || iv > int.MaxValue)
                        { error = $"{ownerId}: '{specName}' Int default is outside Int32 range"; return false; }
                    }
                    catch { error = $"{ownerId}: '{specName}' Int default is outside Int32 range"; return false; }
                    return true;
                case "Bool":
                    if (!(p.Default is bool))
                    { error = $"{ownerId}: '{specName}' Bool default must be true or false"; return false; }
                    return true;
                case "String":
                case "LongString":
                case "Color":
                case "File":
                    if (!(p.Default is string))
                    { error = $"{ownerId}: '{specName}' {p.Type} default must be a string"; return false; }
                    return true;
                case "Vector2":
                case "FloatPair":
                    if (!(p.Default is List<object> pair) || pair.Count != 2 ||
                        !TryFiniteSingle(pair[0], out _) || !TryFiniteSingle(pair[1], out _))
                    { error = $"{ownerId}: '{specName}' {p.Type} default must be two finite numbers"; return false; }
                    return true;
                case "Tile":
                    if (!(p.Default is List<object> tile) || tile.Count != 2 ||
                        !(tile[0] is sbyte || tile[0] is byte || tile[0] is short || tile[0] is ushort ||
                          tile[0] is int || tile[0] is uint || tile[0] is long) ||
                        !(tile[1] is string direction) ||
                        !Enum.GetNames(typeof(TileRelativeTo)).Contains(direction, StringComparer.Ordinal))
                    { error = $"{ownerId}: '{specName}' Tile default must be [int, Start|ThisTile|End]"; return false; }
                    try
                    {
                        long offset = Convert.ToInt64(tile[0], CultureInfo.InvariantCulture);
                        if (offset < int.MinValue || offset > int.MaxValue)
                        { error = $"{ownerId}: '{specName}' Tile default offset is outside Int32 range"; return false; }
                    }
                    catch { error = $"{ownerId}: '{specName}' Tile default offset is outside Int32 range"; return false; }
                    return true;
                case "Note":
                    return true;
                default:
                    error = $"{ownerId}: '{specName}' has unsupported default type";
                    return false;
            }
        }

        internal static bool EnsureHostReady(ParamSpec p, out string error)
        {
            error = null;
            if (p == null) { error = "parameter metadata is missing"; return false; }
            string name = p.Name ?? string.Empty;
            if (string.IsNullOrEmpty(p.Type)) { error = $"'{name}' missing type"; return false; }
            if (string.Equals(p.Type, "Text", StringComparison.Ordinal)) p.Type = "LongString";
            if (p.Type == "Choice")
            {
                if (!Registry.ChoiceEnumFactory.ValidOptions(p))
                { error = $"'{name}' requires unique Choice options and a matching default"; return false; }
                return ValidateBounds(name, p, out error);
            }
            if (p.Type.StartsWith("Enum:", StringComparison.Ordinal))
            {
                if (!NormalizeEnum(name, string.Empty, p, out error)) return false;
            }
            else if (!ValidateDefaultValue(name, string.Empty, p, out error)) return false;
            return ValidateBounds(name, p, out error);
        }

        private static bool ValidateBounds(string specName, ParamSpec p, out string error)
        {
            error = null;
            if (!p.Min.HasValue && !p.Max.HasValue) return true;
            string type = p.EffectiveType ?? p.Type;
            bool integral = type == "Int" || type == "Rating" || type == "Tile";
            bool single = type == "Float" || type == "FloatPair";
            if (!integral && !single)
            {
                error = $"'{specName}' min/max are not supported for type {type}";
                return false;
            }
            foreach (var bound in new[] { p.Min, p.Max })
            {
                if (!bound.HasValue) continue;
                double value = bound.Value;
                if (double.IsNaN(value) || double.IsInfinity(value))
                { error = $"'{specName}' bound must be finite"; return false; }
                if (integral)
                {
                    if (value != Math.Truncate(value) || value < int.MinValue || value > int.MaxValue)
                    { error = $"'{specName}' {type} bounds must be exact Int32 values"; return false; }
                }
                else if (value < -float.MaxValue || value > float.MaxValue)
                { error = $"'{specName}' {type} bounds are outside Single range"; return false; }
            }
            if (p.Min.HasValue && p.Max.HasValue && p.Min.Value > p.Max.Value)
            { error = $"'{specName}' min cannot exceed max"; return false; }
            return true;
        }

        private static bool TryFiniteSingle(object value, out float result)
        {
            result = 0f;
            double number;
            try
            {
                if (value is sbyte || value is byte || value is short || value is ushort || value is int ||
                    value is uint || value is long || value is ulong || value is float || value is double || value is decimal)
                    number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                else return false;
                if (double.IsNaN(number) || double.IsInfinity(number) ||
                    number < -float.MaxValue || number > float.MaxValue) return false;
                result = (float)number;
                return !float.IsNaN(result) && !float.IsInfinity(result);
            }
            catch { return false; }
        }

        private static List<GlobalSettingSpec> ParseSettings(JArray arr)
        {
            var list = new List<GlobalSettingSpec>();
            if (arr == null) return list;
            foreach (var obj in arr.OfType<JObject>())
            {
                if (!TryText(obj["name"], out string name)) continue;
                if (string.IsNullOrEmpty(name)) continue;
                var spec = new GlobalSettingSpec { Name = name };
                JToken defaultToken = obj["default"];
                if (defaultToken != null && defaultToken.Type != JTokenType.Null)
                {
                    if (defaultToken.Type != JTokenType.Boolean) continue;
                    spec.Default = defaultToken.Value<bool>();
                }
                ParseLocaleMap(obj["label"], spec.Labels);
                list.Add(spec);
            }
            return list;
        }

        private static RuntimeTier ParseTier(string raw, out bool ok)
        {
            ok = true;
            if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "script", StringComparison.OrdinalIgnoreCase))
                return RuntimeTier.Script;
            if (string.Equals(raw, "native", StringComparison.OrdinalIgnoreCase))
                return RuntimeTier.Native;
            if (string.Equals(raw, "hybrid", StringComparison.OrdinalIgnoreCase))
                return RuntimeTier.Hybrid;
            ok = false;
            return RuntimeTier.Script;
        }

        private static object UnwrapDefault(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token is JValue v) return v.Value;
            if (token is JArray arr) return arr.Select(UnwrapDefault).ToList();
            return token.ToString();
        }

        private static void ParseLocaleMap(JToken token, Dictionary<string, string> target)
        {
            if (token == null) return;
            if (token.Type == JTokenType.String)
            {
                string s = token.Value<string>();
                if (!string.IsNullOrEmpty(s)) target["English"] = s;
                return;
            }
            if (!(token is JObject obj)) return;
            foreach (var prop in obj.Properties())
            {
                if (prop.Value.Type != JTokenType.String) continue;
                string val = prop.Value.Value<string>();
                if (string.IsNullOrEmpty(val)) continue;
                target[NormalizeLocale(prop.Name)] = val;
            }
        }

        private static string NormalizeLocale(string key)
        {
            if (string.IsNullOrEmpty(key)) return "English";
            switch (key.Trim().ToLowerInvariant())
            {
                case "en":
                case "en-us":
                case "english": return "English";
                case "zh":
                case "zh-cn":
                case "zh-hans":
                case "chinesesimplified": return "ChineseSimplified";
                case "zh-tw":
                case "zh-hant":
                case "chinesetraditional": return "ChineseTraditional";
                case "ja":
                case "japanese": return "Japanese";
                case "ko":
                case "korean": return "Korean";
                default: return key.Trim();
            }
        }

        private static string TrimOrNull(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            return s.Trim();
        }

        private static bool TryText(JToken token, out string value)
        {
            value = null;
            if (token == null || token.Type == JTokenType.Null) return true;
            if (token.Type != JTokenType.String) return false;
            value = TrimOrNull(token.Value<string>());
            return true;
        }

        private static string ConditionTokenText(JToken token)
        {
            if (token.Type == JTokenType.Boolean) return token.Value<bool>() ? "true" : "false";
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                object raw = ((JValue)token).Value;
                return Convert.ToString(raw, CultureInfo.InvariantCulture);
            }
            return token.ToString();
        }
    }

    internal static class LocalizationHelper
    {
        internal static string Resolve(Dictionary<string, string> map, string locale, string fallback)
        {
            if (map == null || map.Count == 0) return fallback;
            if (!string.IsNullOrEmpty(locale) && map.TryGetValue(locale, out var exact) && !string.IsNullOrEmpty(exact))
                return exact;
            if (!string.IsNullOrEmpty(locale) && locale.StartsWith("Chinese", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var alt in new[] { "ChineseSimplified", "ChineseTraditional", "Chinese" })
                    if (map.TryGetValue(alt, out var zh) && !string.IsNullOrEmpty(zh)) return zh;
            }
            if (map.TryGetValue("English", out var en) && !string.IsNullOrEmpty(en)) return en;
            foreach (var kv in map)
                if (!string.IsNullOrEmpty(kv.Value)) return kv.Value;
            return fallback;
        }
    }
}
