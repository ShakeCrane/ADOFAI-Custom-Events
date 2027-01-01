using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ADOFAI;
using HarmonyLib;
using PEV.Core;
using PEV.Editor;

namespace PEV.Loading
{
    // The editor catches encoding and I/O exceptions. A normal return (even a clean
    // document with an existing destination) is not a receipt for this SaveLevel call.
    [HarmonyPatch(typeof(scnEditor), nameof(scnEditor.SaveLevel))]
    internal static class ChartSave
    {
        private sealed class Attempt
        {
            internal LevelData Level;
            internal string Target;
            internal bool Written;
        }

        [ThreadStatic] private static Attempt _attempt;

        private static void Prefix(scnEditor __instance, out Attempt __state)
        {
            __state = _attempt;
            var level = __instance.levelData;
            _attempt = ChartPackages.CanSave(level)
                ? new Attempt { Level = level, Target = ADOBase.levelPath } : null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var writer = AccessTools.Method(typeof(RDFile), nameof(RDFile.WriteAllText),
                new[] { typeof(string), typeof(string), typeof(Encoding) });
            var wrapper = AccessTools.Method(typeof(ChartSave), nameof(Write));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(writer)) instruction.operand = wrapper;
                yield return instruction;
            }
        }

        private static void Write(string path, string text, Encoding encoding)
        {
            var attempt = _attempt;
            bool current = attempt != null && ChartPackages.SamePath(attempt.Target, path);
            if (current && File.Exists(path))
            {
                // The v2 decoration carrier is erased from the live document during its first
                // v3 save. Keep the untouched pre-migration chart next to it so a user can
                // always reopen the old binding; never overwrite an existing backup.
                string before = RDFile.ReadAllText(path, encoding);
                if (before.IndexOf("pev2:", StringComparison.Ordinal) >= 0)
                {
                    string backup = path + ".pev3-migration.bak";
                    if (!File.Exists(backup))
                    {
                        string temp = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.Copy(path, temp, false);
                            if (new FileInfo(temp).Length != new FileInfo(path).Length)
                                throw new IOException("backup size mismatch");
                            File.Move(temp, backup);
                            Plugin.Log("Saved pre-migration chart backup: " + backup);
                        }
                        catch (Exception e)
                        {
                            throw new IOException("PEV migration backup failed; chart was not written: " + e.Message, e);
                        }
                        finally
                        {
                            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                        }
                    }
                }
            }
            if (current && ChartPackages.SamePath(EditorNewLevelPatch.PreparedPath, path))
            {
                // Keep the host's normal path, notification and dirty-state handling.
                if (RDFile.ReadAllText(path, encoding) != text) WriteAtomic(path, text, encoding);
            }
            else if (current && HostRuntimeGateway.Runtime.ExportManifestHasExtension(attempt.Level))
                WriteAtomic(path, text, encoding);
            else RDFile.WriteAllText(path, text, encoding);
            if (current) attempt.Written = true;
        }

        // Use the same host encoding and volume. A failed replacement must never fall
        // back to truncating the old chart (locks, full disk, unsupported filesystem).
        internal static void WriteAtomic(string path, string text, Encoding encoding = null)
        {
            string target = Path.GetFullPath(path);
            string temp = Path.Combine(Path.GetDirectoryName(target), ".pev-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                RDFile.WriteAllText(temp, text, encoding);
                using (var stream = File.Open(temp, FileMode.Open, FileAccess.Write, FileShare.None)) stream.Flush(true);
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            finally
            {
                try { File.Delete(temp); } catch (Exception e) { Plugin.Log("Temporary chart cleanup: " + e.Message); }
            }
        }

        private static void Finalizer(scnEditor __instance, Attempt __state, Exception __exception)
        {
            var attempt = _attempt;
            _attempt = __state;
            if (__exception != null || attempt?.Written != true || !ReferenceEquals(__instance.levelData, attempt.Level) ||
                !ChartPackages.SamePath(ADOBase.levelPath, attempt.Target) || ChartPackages.Dirty(__instance) != false) return;
            ChartPackages.ConfirmSave(attempt.Level, attempt.Target);
        }

        // SaveLevelAs is a coroutine. The local save callback owns the path changes,
        // not the earlier dialog creation, which can also be cancelled.
        [HarmonyPatch]
        private static class SaveAs
        {
            private sealed class Before
            {
                internal LevelData Level;
                internal scnGame Game;
                internal string Path, Folder, Opened;
                internal long Revision;
            }

            private static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(scnEditor))
                .Single(m => m.Name.StartsWith("<SaveLevelAsCo>g__Save|", StringComparison.Ordinal) &&
                    m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));

            private static void Prefix(scnEditor __instance, out Before __state)
            {
                var level = __instance.levelData;
                var game = __instance.customLevel;
                __state = ChartPackages.CanSave(level) && game != null ? new Before
                {
                    Level = level, Game = game, Path = game.levelPath, Revision = ChartPackages.SaveRevision,
                    Folder = Persistence.GetLastUsedFolder(), Opened = Persistence.GetLastOpenedLevel()
                } : null;
            }

            private static void Finalizer(scnEditor __instance, Before __state)
            {
                if (__state == null || !ChartPackages.IsCurrent(__state.Level) ||
                    !ReferenceEquals(__instance.customLevel, __state.Game) ||
                    !ReferenceEquals(__instance.levelData, __state.Level) || ChartPackages.SaveRevision != __state.Revision ||
                    __state.Game.levelPath == __state.Path) return;
                __state.Game.levelPath = __state.Path;
                try { AccessTools.Method(typeof(scnEditor), "RefreshFilenameText").Invoke(__instance, null); } catch { }
                try { Persistence.UpdateLastOpenedLevel(__state.Opened ?? ""); } catch { }
                // UpdateLastUsedFolder takes a file name, not the directory returned by the getter.
                try { Persistence.UpdateLastUsedFolder(Path.Combine(__state.Folder ?? "", "level.adofai")); } catch { }
                Plugin.Log("Save As did not complete; restored the previous document path.");
            }
        }
    }
}
