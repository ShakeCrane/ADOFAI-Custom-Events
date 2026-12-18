using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Core;
using PEV.Loading;
using PEV.Storage;

namespace PEV.Editor
{
    // The vanilla collector and local export both save over the source before validating.
    // Use the same read-only snapshot for missing-file checks, local ZIPs and Workshop staging.
    [HarmonyPatch]
    internal static class ChartExport
    {
        private static MethodBase TargetMethod() => AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles",
            new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(DLCManager[]).MakeByRefType() });

        private static bool Prefix(scnEditor __instance, string __0, ref bool __1, ref DLCManager[] __2, ref List<string> __result)
        {
            try
            {
                if (!NeedsExport(__instance.levelData, ADOBase.levelPath)) return true;
                var archive = Collect(__instance, __0, out bool uploadable, out var dlc);
                __result = archive.StagedFiles;
                __2 = dlc;
                // PublishToSteam copies files again by basename. Never send a flattened tree.
                __1 = uploadable && !archive.HasSubdirectories;
                if (archive.HasSubdirectories) Report(__instance, "Workshop cannot preserve subdirectories. Use local export.");
            }
            catch (Exception e)
            {
                __1 = false;
                __2 = Array.Empty<DLCManager>();
                __result = new List<string>();
                Report(__instance, e.Message);
            }
            return false;
        }

        // Only the in-memory main chart is authoritative. On a plain chart even a
        // neighbouring .event file must not replace the host's save, ZIP or upload path.
        internal static bool NeedsExport(LevelData level, string path)
        {
            if (ExportManifest.HasExtension(level)) return true;
            if (string.IsNullOrEmpty(path)) return false;
            path = Path.GetFullPath(path);
            foreach (string world in scnGame.GetWorldPaths(path, excludeMain: true))
                if (ExportManifest.HasExtension(ReadWorld(world))) return true;
            return false;
        }

        private static string ReadWorld(string world)
        {
            string source = ChartPackages.ResolveChartAsset(Path.GetFileName(world), Path.GetDirectoryName(world));
            if (source == null) throw new InvalidDataException("Missing or unsafe world: " + world);
            return File.ReadAllText(source);
        }

        private static void Report(scnEditor editor, string error)
        {
            Plugin.Log("Export failed: " + error);
            editor.ShowNotification(RDString.Get("editor.notification.exportFailed") + ": " + error, null, 6f);
        }

        private static string Snapshot(LevelData level)
        {
            // Encoding synchronizes carriers and identities. Work only on a detached
            // history snapshot. LevelData.Copy omits this serialized setting.
            var copy = level.Copy();
            copy.disableV15Features = level.disableV15Features;
            return copy.Encode();
        }

        private static ExportArchive Collect(scnEditor editor, string stage, out bool uploadable, out DLCManager[] required)
        {
            string path = Path.GetFullPath(ADOBase.levelPath);
            if (!ChartPackages.CanSave(editor.levelData) ||
                !string.Equals(ChartPackages.CurrentChartDirectory, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Changed chart directory or session. Save or reopen the chart before export.");
            var archive = new ExportArchive(Path.GetDirectoryName(path), stage);
            var plan = new ExportManifest(archive, Plugin.Log);
            var dlc = new HashSet<DLCManager>();
            bool canUpload = true;
            bool previous = ChartPackages.Exporting;
            ChartPackages.Exporting = true;
            try
            {
                void Add(string name, string text)
                {
                    plan.AddChart(name, text);
                    // Preserve the host's DLC and mod requirements without opening a new session.
                    var root = GDMiniJSON.Json.Deserialize(text) as Dictionary<string, object>;
                    if (root == null) throw new InvalidDataException("Unreadable chart: " + name);
                    var level = new LevelData();
                    level.Decode(root, out var status);
                    if (status == LoadResult.ModRequired) canUpload = false;
                    else if (status != LoadResult.Successful) throw new InvalidDataException(name + ": " + status);
                    level.RefreshRequiredDLC();
                    dlc.UnionWith(level.requiredDLC);
                }

                Add("main.adofai", Snapshot(editor.levelData));
                int number = 0;
                foreach (string world in scnGame.GetWorldPaths(path, excludeMain: true))
                    Add("sub" + (++number) + ".adofai", ReadWorld(world));
                uploadable = canUpload;
                required = dlc.ToArray();
                return archive;
            }
            finally { ChartPackages.Exporting = previous; }
        }

        [HarmonyPatch(typeof(scnEditor), "GetMissingFiles")]
        internal static class Preflight
        {
            private static bool Prefix(scnEditor __instance, ref List<string> __result)
            {
                try
                {
                    if (!NeedsExport(__instance.levelData, ADOBase.levelPath)) return true;
                    Collect(__instance, null, out _, out _);
                    __result = new List<string>();
                }
                catch (Exception e)
                {
                    Plugin.Log("Export preflight failed: " + e.Message);
                    __result = new List<string> { e.Message };
                }
                return false;
            }
        }

        [HarmonyPatch(typeof(scnEditor), "ExportLevel")]
        internal static class Local
        {
            private static bool Prefix(scnEditor __instance, bool __0)
            {
                if (__0) return true; // Keep the host's asynchronous Steam workflow.
                string stage = null;
                try
                {
                    if (!NeedsExport(__instance.levelData, ADOBase.levelPath)) return true;
                    // UnityFileDialog is an optional game assembly, not part of the PEV ABI.
                    var save = AccessTools.Method("UnityFileDialog.FileBrowser:SaveFile");
                    string target = (string)save.Invoke(null, new object[] {
                        Persistence.GetLastUsedFolder(), "level.adozip", RDString.Get("editor.dialog.adofaizipDescription"),
                        new[] { "adozip" }, RDString.Get("editor.dialog.exportLevel") });
                    if (string.IsNullOrEmpty(target)) return false;
                    if (!target.EndsWith(".adozip", StringComparison.OrdinalIgnoreCase)) target += ".adozip";
                    stage = Path.Combine(Path.GetTempPath(), "PEV-" + Guid.NewGuid().ToString("N"));
                    Collect(__instance, stage, out _, out _).WriteZip(target);
                    __instance.ShowNotification(RDString.Get("editor.notification.levelExported"));
                }
                catch (Exception e) { Report(__instance, e.Message); }
                finally
                {
                    if (stage != null && Directory.Exists(stage))
                    {
                        try { Directory.Delete(stage, true); }
                        catch (Exception e) { Plugin.Log("Export temporary directory cleanup: " + e.Message); }
                    }
                }
                return false;
            }
        }
    }
}
