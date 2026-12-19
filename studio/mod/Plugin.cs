using System;
using System.Collections.Generic;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace PEV.Studio
{
    public static class Plugin
    {
        static StudioWindow window;
        internal static bool Editing => ADOBase.editor != null && !ADOBase.editor.playMode;
        internal static bool Active => window != null && window.enabled && window.Visible && Editing;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            var harmony = new Harmony(entry.Info.Id);
            try {
                harmony.PatchAll(typeof(Plugin).Assembly);
                var host = new GameObject("PEV Studio");
                UnityEngine.Object.DontDestroyOnLoad(host);
                window = host.AddComponent<StudioWindow>();
                window.Directory = System.IO.Path.GetFullPath(entry.Path);
                entry.OnToggle = (_, enabled) => { window.enabled = enabled; return true; };
                entry.OnGUI = _ => {
                    GUILayout.Label("PEV Studio     /     进入关卡编辑器后按 F8 打开或收起事件工坊");
                    if (Editing && GUILayout.Button("打开工坊 · 关闭模组管理器后显示")) window.Visible = true;
                };
                return true;
            } catch (Exception e) {
                harmony.UnpatchAll(entry.Info.Id);
                entry.Logger.Error(e.ToString());
                return false;
            }
        }

        [HarmonyPatch]
        static class ModalInput
        {
            static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (var method in new[] { "HandleKeyboardActions", "HandleMouseActions" }) {
                    var target = AccessTools.Method(typeof(scnEditor), method);
                    if (target != null) yield return target;
                }
            }
            static bool Prefix() => !Active;
        }
    }
}
