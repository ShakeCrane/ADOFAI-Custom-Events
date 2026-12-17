using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Storage;

namespace PEV.Editor
{
    /// <summary>
    /// Adds chart-declared .event packages, explicit File parameters, and IExportAssetProvider assets
    /// to ADOFAI's export file list while filtering out virtual carrier markers.
    /// Never blindly includes arbitrary String parameters or non-.event files.
    /// </summary>
    [HarmonyPatch]
    internal static class ChartExport
    {
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles",
            new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(DLCManager[]).MakeByRefType() });

        private static void Prefix(out bool __state)
        {
            __state = ChartPackages.Exporting;
            ChartPackages.Exporting = true;
        }

        private static void Postfix(ref List<string> __result, ref bool uploadable)
        {
            if (__result == null) return;
            try
            {
                string directory = null;
                try { directory = scnGame.instance != null ? Path.GetDirectoryName(scnGame.instance.levelPath) : null; } catch { }
                if (string.IsNullOrEmpty(directory))
                {
                    try { directory = !string.IsNullOrEmpty(ADOBase.levelPath) ? Path.GetDirectoryName(ADOBase.levelPath) : null; } catch { }
                }
                if (string.IsNullOrEmpty(directory))
                    directory = ChartPackages.CurrentChartDirectory;
                if (string.IsNullOrEmpty(directory))
                {
                    string firstChart = __result.FirstOrDefault(p => p != null && p.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrEmpty(firstChart)) directory = Path.GetDirectoryName(firstChart);
                }
                if (string.IsNullOrEmpty(directory)) return;
                var known = new HashSet<string>(__result, StringComparer.OrdinalIgnoreCase);
                ILookup<string, PEV.Model.EventManifest> definitions = null;

                foreach (string level in __result.Where(path => path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    if (!File.Exists(level)) continue;
                    Dictionary<string, object> root;
                    try
                    {
                        root = JObject.Parse(File.ReadAllText(level)).ToObject<Dictionary<string, object>>();
                    }
                    catch (Exception parseEx)
                    {
                        Plugin.Log($"export skipped unreadable chart '{level}': {parseEx.Message}");
                        uploadable = false;
                        continue;
                    }

                    var state = ChartDependencies.Read(root);
                    foreach (var entry in state.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.File) ||
                            !entry.File.EndsWith(".event", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string path = ChartPackages.ResolveChartAsset(entry.File, directory);
                        if (path != null && known.Add(path)) __result.Add(path);
                    }

                    foreach (var data in ChartDependencies.UsedEvents(root))
                    {
                        if (definitions == null)
                            definitions = EventLoader.ScanChartDirectory(directory).Loaded
                                .ToLookup(manifest => manifest.Id, StringComparer.Ordinal);
                        var allForEvent = definitions[data.Id].ToList();
                        if (allForEvent.Count == 0)
                        {
                            Plugin.Log($"export warning: missing .event package for '{data.Id}'");
                            uploadable = false;
                            continue;
                        }

                        var candidates = allForEvent.Where(manifest =>
                        {
                            string declaredFile = state.Entries.FirstOrDefault(item =>
                                string.Equals(item.PackageId, manifest.PackageId, StringComparison.Ordinal))?.File;
                            return string.IsNullOrEmpty(declaredFile) ||
                                string.Equals(Path.GetFileName(manifest.SourcePath), declaredFile, StringComparison.OrdinalIgnoreCase);
                        }).ToList();

                        if (candidates.Count != 1)
                        {
                            Plugin.Log($"export warning: ambiguous provider ({candidates.Count}) for '{data.Id}'");
                            uploadable = false;
                            continue;
                        }

                        string source = candidates[0].SourcePath;
                        if (known.Add(source)) __result.Add(source);

                        // Only include explicitly typed File parameters (never arbitrary String params!).
                        foreach (var param in candidates[0].Params)
                        {
                            bool isExplicitFile = string.Equals(param.Type, "File", StringComparison.Ordinal) ||
                                !string.IsNullOrEmpty(param.FileKind);
                            if (!isExplicitFile) continue;

                            string value = null;
                            if (data.Raw.TryGetValue(param.Name, out var stored))
                            {
                                if (stored == null || stored.Type == JTokenType.Null)
                                {
                                    value = null;
                                }
                                else if (stored.Type == JTokenType.String)
                                {
                                    value = stored.Value<string>();
                                }
                                else
                                {
                                    Plugin.Log($"export warning: file parameter '{param.Name}' on '{data.Id}' is not a string ({stored.Type})");
                                    uploadable = false;
                                    continue;
                                }
                            }
                            else
                            {
                                value = param.Default as string;
                            }
                            if (!string.IsNullOrWhiteSpace(value))
                                TryIncludeExternalAsset(value, required: true, directory, known, __result, ref uploadable);
                        }
                    }
                }

                // Collect explicitly declared external assets from active IExportAssetProvider modules.
                var liveLevel = ADOBase.editor?.levelData ?? scnGame.instance?.levelData;
                if (liveLevel != null)
                {
                    foreach (var pkg in ChartPackages.Active)
                    {
                        if (!(pkg.NativeModule is IExportAssetProvider provider)) continue;
                        var instances = LevelStorage.CollectSnapshots(liveLevel, pkg.PackageId);
                        if (instances.Count == 0) continue;
                        IReadOnlyList<ExportAssetRequest> reqs = null;
                        try { reqs = provider.CollectExportAssets(instances); }
                        catch (Exception e) { Plugin.Log($"[{pkg.PackageId}] CollectExportAssets failed: {e.Message}"); }
                        if (reqs == null) continue;
                        foreach (var req in reqs)
                            TryIncludeExternalAsset(req.RelativePath, req.Required, directory, known, __result, ref uploadable);
                    }
                }

                // Drop virtual carrier markers (pev/<eventId>) which are not real image files.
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
            catch (Exception e)
            {
                Plugin.Log("chart event export discovery failed: " + e.Message);
                uploadable = false;
            }
        }

        private static void TryIncludeExternalAsset(
            string value,
            bool required,
            string directory,
            HashSet<string> known,
            List<string> result,
            ref bool uploadable)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (!EventLoader.IsPackageRelativePath(value))
            {
                if (required)
                {
                    Plugin.Log($"export warning: asset path '{value}' is not chart-relative");
                    uploadable = false;
                }
                return;
            }
            if (value.IndexOfAny(new[] { '/', '\\' }) >= 0)
            {
                // ADOFAI's built-in ZIP writer flattens basenames; flag clearly instead of silently dropping!
                if (required)
                {
                    Plugin.Log($"export warning: subdirectory asset '{value}' cannot be packed flat by ADOFAI ZIP export");
                    uploadable = false;
                }
                return;
            }
            string path = ChartPackages.ResolveChartAsset(value, directory);
            if (path != null && File.Exists(path))
            {
                if (known.Add(path)) result.Add(path);
            }
            else if (required)
            {
                Plugin.Log($"export warning: required chart asset missing: {value}");
                uploadable = false;
            }
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            ChartPackages.Exporting = __state;
            return __exception;
        }
    }
}
