using System.Collections.Generic;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Editor;

namespace PEV.Loading
{
    // SaveState may run before the edit, and EnableEvent writes the field directly.
    // Wait for the transaction to finish before creating or disposing any sessions.
    [HarmonyPatch]
    internal static class EditorPackageRefresh
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(scnEditor), "SaveState", new[] { typeof(bool), typeof(bool) });
            yield return AccessTools.Method(typeof(scnEditor), "EnableEvent", new[] { typeof(LevelEvent), typeof(bool) });
            yield return AccessTools.Method(typeof(EditorPreviewHost), nameof(EditorPreviewHost.MarkDirty));
        }

        private static void Postfix() => ChartPackages.MarkEditorDirty();

        [HarmonyPatch(typeof(scnEditor), "LateUpdate")]
        private static class AfterEdit
        {
            private static void Postfix(scnEditor __instance) => ChartPackages.FlushEditorChanges(__instance);
        }
    }
}
