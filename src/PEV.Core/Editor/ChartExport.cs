using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PEV.Core;
using PEV.Loading;
using PEV.Storage;

namespace PEV.Editor
{
    /// <summary>Add chart-declared packages and event file inputs to the game's normal export.</summary>
    [HarmonyPatch]
    internal static class ChartExport
    {
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles",
            new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(DLCManager[]).MakeByRefType() });
        private static void Prefix(out bool __state) { __state = ChartPackages.Exporting; ChartPackages.Exporting = true; }
        private static void Postfix(ref List<string> __result)
        {
            if (__result == null) return;
            try
            {
                string directory = scnGame.instance == null ? null : Path.GetDirectoryName(scnGame.instance.levelPath);
                if (string.IsNullOrEmpty(directory)) return;
                var known = new HashSet<string>(__result, StringComparer.OrdinalIgnoreCase);
                ILookup<string, PEV.Model.EventManifest> definitions = null;
                foreach (string level in __result.Where(path => path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    if (!File.Exists(level)) continue;
                    var root = JObject.Parse(File.ReadAllText(level)).ToObject<Dictionary<string, object>>();
                    var state = ChartDependencies.Read(root);
                    foreach (var entry in state.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.File)) continue;
                        string path = ChartPackages.ResolveChartAsset(entry.File, directory);
                        if (path != null && known.Add(path)) __result.Add(path);
                    }
                    foreach (var data in ChartDependencies.UsedEvents(root))
                    {
                        if (definitions == null)
                            definitions = EventLoader.ScanChartDirectory(directory).Loaded
                                .ToLookup(manifest => manifest.Id, StringComparer.Ordinal);
                        string package = state.Entries.FirstOrDefault(item => item.PackageId == data.Id)?.File;
                        var candidates = definitions[data.Id].Where(manifest => string.IsNullOrEmpty(package) ||
                            string.Equals(Path.GetFileName(manifest.SourcePath), package, StringComparison.OrdinalIgnoreCase));
                        var matches = candidates.Take(2).ToList();
                        if (matches.Count != 1) continue;
                        // Legacy and subsidiary charts may have carriers but no pevEvents filename yet.
                        string source = matches[0].SourcePath;
                        if (known.Add(source)) __result.Add(source);
                        foreach (var param in matches[0].Params)
                        {
                            if (param.Type != "File") continue;
                            string value = data.Raw.TryGetValue(param.Name, out var stored)
                                ? stored.Type == JTokenType.String ? stored.Value<string>() : null
                                : param.Default as string;
                            if (string.IsNullOrWhiteSpace(value) || !EventLoader.IsPackageRelativePath(value)) continue;

                            // The game's ZIP writer stores basenames. A path with a directory
                            // component needs to be shipped in a directory-preserving archive.
                            if (value.IndexOfAny(new[] { '/', '\\' }) >= 0) continue;
                            string path = ChartPackages.ResolveChartAsset(value, directory);
                            if (path != null && known.Add(path)) __result.Add(path);
                        }
                    }
                }
                // A carrier marker is a virtual path, not a missing image asset. There can be
                // one per installed decoration package, so every carrier path is dropped
                // rather than only the original single marker. Path.GetRelativePath is .NET
                // Core only, so the prefix is stripped by hand.
                string baseRoot = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) +
                              Path.DirectorySeparatorChar;
                __result.RemoveAll(path =>
                {
                    string full;
                    try { full = Path.GetFullPath(path); } catch { return false; }
                    if (!full.StartsWith(baseRoot, StringComparison.OrdinalIgnoreCase)) return false;
                    if (File.Exists(full)) return false;
                    string relative = full.Substring(baseRoot.Length).Replace('\\', '/');
                    return DecorationCarrier.IsOurs(relative);
                });
            }
            catch (Exception e) { Plugin.Log("chart event export discovery failed: " + e.Message); }
        }
        private static Exception Finalizer(Exception __exception, bool __state)
        { ChartPackages.Exporting = __state; return __exception; }
    }

    [HarmonyPatch(typeof(scnEditor), "UpdateImageLoadResult")]
    internal static class ChartCarrierImageNotice
    {
        private static bool Prefix(scnEditor __instance, string name)
        {
            if (!DecorationCarrier.IsOurs(name) || __instance?.levelData?.decorations == null) return true;
            bool seen = false;
            foreach (var row in __instance.levelData.decorations)
            {
                if (!string.Equals(row.GetString("decorationImage"), name, StringComparison.OrdinalIgnoreCase)) continue;
                seen = true;
                if (!DecorationCarrier.TryUnpack(row.GetString("maskingTarget"), out _)) return true;
            }
            return !seen;
        }
    }
}
