using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PEV.Model;

namespace PEV.Registry
{
    /// <summary>
    /// Native panels require CLR enums. Generate data-only enums from validated package
    /// choices; no package-supplied code runs and JS still has no CLR access.
    /// </summary>
    internal static class ChoiceEnumFactory
    {
        private static ModuleBuilder _module;
        // Unity's Mono cannot unload individual emitted types. Bound process lifetime growth,
        // and share identical dropdowns across fields, packages and charts.
        private const int MaxEnumTypes = 4096;
        private static readonly Dictionary<string, Type> Types = new Dictionary<string, Type>(StringComparer.Ordinal);

        internal static int EmittedTypeCount => Types.Count;

        internal static bool ValidOptions(ParamSpec spec) => ValidOptions(spec, spec?.Options);

        private static bool ValidOptions(ParamSpec spec, IList<string> options) => spec != null && options != null &&
            options.Count > 0 && options.Count <= 64 &&
            options.Distinct(StringComparer.Ordinal).Count() == options.Count &&
            options.All(k => k != null && k != "value__" && Regex.IsMatch(k, @"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z")) &&
            spec.Default is string value && options.Contains(value);

        /// <summary>
        /// Computes the generated-enum identity for a parameter without emitting anything.
        /// Mirrors Prepare exactly so the chart loader can reject a package before publish
        /// instead of exhausting the process budget halfway through metadata construction.
        /// </summary>
        private static bool TryPlan(ParamSpec spec, bool apply, out string identity, out string error)
        {
            identity = null;
            error = null;
            if (spec == null || spec.ResolvedType != null) return true;
            IList<string> options;
            if (spec.Type != "Choice")
            {
                // A previously installed package may reference an enum that no longer
                // exists. Its own declared option labels can supply a generic, data-only
                // replacement without a hard-coded alias for any particular event.
                if (string.IsNullOrEmpty(spec.Type) || !spec.Type.StartsWith("Enum:", StringComparison.Ordinal) ||
                    !spec.Type.Contains(",") || spec.OptionLabels == null || spec.OptionLabels.Count == 0) return true;
                if (EventManifest.ResolveEnumType(spec.Type.Substring(5).Trim()) != null) return true;
                if (apply) spec.Options = spec.OptionLabels.Select(x => x.Key).ToList();
                options = spec.OptionLabels.Select(x => x.Key).ToList();
                if (!ValidOptions(spec, options))
                {
                    error = "invalid fallback Choice options/default";
                    return false;
                }
            }
            else
            {
                options = spec.Options;
                if (!ValidOptions(spec, options))
                {
                    error = "invalid Choice options/default";
                    return false;
                }
            }
            var signature = new StringBuilder(string.Join("\n", options));
            foreach (var option in spec.OptionLabels ?? new List<OptionSpec>())
                foreach (var caption in option.Value.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    signature.Append(':').Append(option.Key).Append(':').Append(caption.Key.Length).Append(':').Append(caption.Key)
                        .Append(':').Append(caption.Value.Length).Append(':').Append(caption.Value);
            byte[] digest;
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(Encoding.UTF8.GetBytes(signature.ToString()));
            identity = BitConverter.ToString(digest).Replace("-", "");
            return true;
        }

        /// <summary>
        /// Process-lifetime emitted types cannot be unloaded on Unity's Mono. Reserve the
        /// remaining budget for one package before it enters the chart catalog. If it does
        /// not fit, only that package is isolated; previously reserved packages and later
        /// charts keep working without restarting the editor.
        /// </summary>
        internal static bool TryReservePackage(IEnumerable<EventManifest> events, HashSet<string> planned, out string error)
        {
            error = null;
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var manifest in events ?? Enumerable.Empty<EventManifest>())
            {
                foreach (var spec in manifest?.Params ?? new List<ParamSpec>())
                {
                    if (!TryPlan(spec, false, out string identity, out string detail))
                    {
                        error = $"{manifest.Id}.{spec?.Name}: {detail}";
                        return false;
                    }
                    if (identity != null && !Types.ContainsKey(identity) && !planned.Contains(identity))
                        needed.Add(identity);
                }
            }
            int pendingCount = planned.Count(id => !Types.ContainsKey(id));
            if (Types.Count + pendingCount + needed.Count > MaxEnumTypes)
            {
                error = "Choice 下拉类型预算已满，已隔离该事件包（其他事件包不受影响）";
                return false;
            }
            planned.UnionWith(needed);
            return true;
        }

        internal static void Prepare(EventManifest manifest, ParamSpec spec)
        {
            if (spec == null || spec.ResolvedType != null) return;
            if (!TryPlan(spec, true, out string identity, out string error))
                throw new ArgumentException($"{manifest.Id}.{spec.Name}: {error}");
            if (identity == null) return;
            if (!Types.TryGetValue(identity, out var type))
            {
                if (Types.Count >= MaxEnumTypes)
                    throw new ChoiceTypeLimitException("Choice dropdown type budget exhausted for this session");
                if (_module == null)
                {
                    var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(
                        new AssemblyName("PEV.DynamicChoices"), AssemblyBuilderAccess.Run);
                    _module = assembly.DefineDynamicModule("PEV.DynamicChoices");
                }
                var builder = _module.DefineEnum("PEV.DynamicChoices.C_" + identity, TypeAttributes.Public, typeof(int));
                var optionNames = spec.Type == "Choice"
                    ? spec.Options
                    : spec.OptionLabels.Select(x => x.Key).ToList();
                for (int i = 0; i < optionNames.Count; i++) builder.DefineLiteral(optionNames[i], i);
                type = builder.CreateType();
                Types.Add(identity, type);
            }
            spec.ResolvedType = "Enum:" + type.AssemblyQualifiedName;
        }
    }

    internal sealed class ChoiceTypeLimitException : InvalidOperationException
    {
        internal ChoiceTypeLimitException(string message) : base(message) { }
    }
}
