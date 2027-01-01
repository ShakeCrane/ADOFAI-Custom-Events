using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using ADOFAI.Editor;
using DG.Tweening;
using HarmonyLib;
using PEV.Model;
using PEV.Registry;
using UnityEngine;

namespace PEV.Editor
{
    /// <summary>Updates only package-owned controls when a different chart is opened.</summary>
    internal static class ChartEventPalette
    {
        private const int PageSize = 11;
        private static readonly List<CategoryTab> AddedCategories = new List<CategoryTab>();

        internal static IEnumerable<(EventManifest Manifest, int Slot)> PlanSlots(
            IEnumerable<int> occupied, IEnumerable<EventManifest> requests)
        {
            var used = new HashSet<int>(occupied);
            int last = used.Count == 0 ? 0 : used.Max();
            var ordered = EventRegistry.InPackageOrder(requests.Where(m => !m.IsPlaceholder));
            foreach (var m in ordered.OrderByDescending(x => x.PreferredSlot.HasValue))
            {
                int slot = m.PreferredSlot ?? (last == int.MaxValue ? 1 : last + 1);
                while (!used.Add(slot)) slot = slot == int.MaxValue ? 1 : slot + 1;
                last = Math.Max(last, slot);
                yield return (m, slot);
            }
        }

        private static List<CategoryTab> Categories(scnEditor editor) =>
            AccessTools.Field(typeof(scnEditor), "categoryTabs")?.GetValue(editor) as List<CategoryTab>;

        internal static void Clear(scnEditor editor)
        {
            if (editor == null || EventRegistry.All.Count == 0) { AddedCategories.Clear(); return; }
            var inspector = editor.levelEventsPanel;
            if (inspector != null && inspector.panelsList != null)
            {
                if (EventRegistry.TryGetByType(inspector.selectedEventType, out _) ||
                    PEV.Storage.LevelStorage.TryGetData(inspector.selectedEvent, out _))
                {
                    editor.DeselectAnyUIGameObject();
                    inspector.selectedEvent = null;
                    inspector.selectedEventType = LevelEventType.None;
                }
                foreach (var panel in inspector.panelsList.ToArray())
                {
                    if (panel == null) continue;
                    if (EventRegistry.TryGetByType(panel.levelEventType, out _))
                    {
                        inspector.panelsList.Remove(panel);
                        if (panel.tabContainer != null) HideAndDestroy(panel.tabContainer.gameObject);
                        HideAndDestroy(panel.gameObject);
                    }
                    else if (PEV.Storage.DecorationCarrier.IsCarrierType(panel.levelEventType))
                    {
                        foreach (string name in DecorationParams.InjectedNamesFor(panel.levelEventType).ToArray())
                        {
                            if (!panel.properties.TryGetValue(name, out var property) ||
                                property != null && !DecorationParams.Owns(name, property.info)) continue;
                            panel.properties.Remove(name);
                            panel.propertySelectables.RemoveAll(item => item.propertyRef == property);
                            if (property != null) HideAndDestroy(property.gameObject);
                        }
                    }
                }
                if (inspector.tabs != null)
                    foreach (var tab in inspector.tabs.GetComponentsInChildren<InspectorTab>(true))
                        if (EventRegistry.TryGetByType(tab.levelEventType, out _)) HideAndDestroy(tab.gameObject);
            }
            var categories = Categories(editor);
            if (editor.eventButtons != null)
            {
                foreach (var list in editor.eventButtons.Values)
                    for (int i = list.Count - 1; i >= 0; --i)
                        if (Ours(list[i]))
                        {
                            var button = list[i];
                            list.RemoveAt(i);
                            HideAndDestroy(button.gameObject);
                        }
                foreach (var tab in AddedCategories)
                {
                    if (tab == null || editor.eventButtons.TryGetValue(tab.levelEventCategory, out var list) && list.Count > 0) continue;
                    categories?.Remove(tab);
                    HideAndDestroy(tab.gameObject);
                }
                RefreshPage(editor);
            }
            AddedCategories.Clear();
        }

        private static bool Ours(LevelEventButton button) => button != null &&
            EventRegistry.TryGetInfo(button.type, out var info) && ReferenceEquals(info, button.info);

        private static void RefreshPage(scnEditor editor)
        {
            if (!editor.eventButtons.TryGetValue(editor.currentCategory, out var list)) return;
            if (list.Count == 0)
            {
                var first = Categories(editor)?.FirstOrDefault(tab => tab != null &&
                    editor.eventButtons.TryGetValue(tab.levelEventCategory, out var buttons) && buttons.Count > 0);
                if (first != null) editor.SetCategory(first.levelEventCategory);
                return;
            }
            if (!list.Any(b => b.page == editor.currentPage)) editor.currentPage = list.Min(b => b.page);
            editor.ShowEventsPage(editor.currentPage);
        }

        // The host initializes categories by iterating all metadata. Keep our definitions in the
        // inspector but let vanilla finish allocating its own buttons before placing ours.
        [HarmonyPatch(typeof(scnEditor), nameof(scnEditor.LoadEditorProperties))]
        private static class InitialPalette
        {
            private static void Prefix(out Dictionary<LevelEventInfo, List<LevelEventCategory>> __state)
            {
                __state = null;
                foreach (var m in EventRegistry.All)
                {
                    if (!EventRegistry.TryGetInfo(EventRegistry.GetVirtualType(m.Id), out var info)) continue;
                    if (__state == null) __state = new Dictionary<LevelEventInfo, List<LevelEventCategory>>();
                    __state.Add(info, info.categories);
                    info.categories = new List<LevelEventCategory>();
                }
            }

            private static void Finalizer(scnEditor __instance, Exception __exception,
                Dictionary<LevelEventInfo, List<LevelEventCategory>> __state)
            {
                if (__state == null) return;
                foreach (var entry in __state) entry.Key.categories = entry.Value;
                if (__exception == null) Publish(__instance, false);
            }
        }

        // The host's page arrows normally cycle categories. Reach extra/sparse pages first;
        // skip empty gaps without fabricating placeholder buttons or hotkeys.
        [HarmonyPatch(typeof(scnEditor), "CycleEventsPage")]
        private static class ExtraPages
        {
            private static bool Prefix(scnEditor __instance, bool forward, bool moveAllTheWay)
            {
                if (moveAllTheWay || EventRegistry.All.Count == 0 ||
                    !__instance.eventButtons.TryGetValue(__instance.currentCategory, out var list) || !list.Any(Ours)) return true;
                int page = __instance.currentPage;
                int next = forward ? list.Where(b => b.page > page).Select(b => b.page).DefaultIfEmpty(page).Min()
                                   : list.Where(b => b.page < page).Select(b => b.page).DefaultIfEmpty(page).Max();
                if (next == page) return true;
                __instance.currentPage = next;
                __instance.ShowEventsPage(next);
                return false;
            }
        }

        [HarmonyPatch(typeof(scnEditor), nameof(scnEditor.SetCategory))]
        private static class FirstOccupiedPage
        {
            private static void Postfix(scnEditor __instance)
            {
                if (EventRegistry.All.Count == 0 || !__instance.eventButtons.TryGetValue(__instance.currentCategory, out var list) ||
                    !list.Any(Ours) || list.Any(b => b.page == __instance.currentPage)) return;
                RefreshPage(__instance);
            }
        }

        internal static void Publish(scnEditor editor) => Publish(editor, true);

        private static void Publish(scnEditor editor, bool favorites)
        {
            if (editor == null || editor.levelEventsPanel?.panelsList == null || editor.eventButtons == null || EventRegistry.All.Count == 0) return;
            EventRegistry.EnsureAllIcons();
            DecorationParams.Publish();
            var inspector = editor.levelEventsPanel;
            foreach (var family in DecorationParams.InjectedFamilies)
            {
                if (!DecorationParams.TryGetInfo(family, out var familyInfo)) continue;
                var panel = inspector.panelsList.FirstOrDefault(p => p != null && p.levelEventType == family);
                if (panel == null) continue;
                foreach (string name in DecorationParams.InjectedNamesFor(family))
                {
                    if (!familyInfo.propertiesInfo.TryGetValue(name, out var spec)) continue;
                    if (panel.properties.TryGetValue(name, out var property) && property != null)
                    {
                        if (ReferenceEquals(property.info, spec)) continue;
                        // The metadata table was replaced: the inspector cached a Property bound
                        // to the old PropertyInfo, so retire it before rendering the new one.
                        panel.properties.Remove(name);
                        panel.propertySelectables.RemoveAll(item => item.propertyRef == property);
                        HideAndDestroy(property.gameObject);
                    }
                    panel.RenderControl(name, spec);
                }
            }

            var categories = Categories(editor);
            var requests = new List<(LevelEventCategory Category, EventManifest Manifest)>();
            foreach (var m in EventRegistry.InPackageOrder(EventRegistry.All))
            {
                var type = EventRegistry.GetVirtualType(m.Id);
                if (!EventRegistry.TryGetInfo(type, out var info)) continue;
                if (!inspector.panelsList.Any(p => p != null && p.levelEventType == type)) AddInspectorPanel(inspector, type, info);
                if (!m.IsPlaceholder)
                    foreach (var category in info.categories) requests.Add((category, m));
            }
            foreach (var group in requests.GroupBy(x => x.Category))
            {
                var category = group.Key;
                if (!editor.eventButtons.TryGetValue(category, out var list)) continue;
                if (categories != null && !categories.Any(tab => tab != null && tab.levelEventCategory == category))
                {
                    var obj = UnityEngine.Object.Instantiate(editor.prefab_eventCategoryTab, editor.levelEventsBarCategories);
                    var rect = obj.GetComponent<RectTransform>();
                    var position = rect.anchoredPosition; position.y = 55f; rect.anchoredPosition = position;
                    var tab = obj.GetComponent<CategoryTab>(); tab.Init(category);
                    categories.Add(tab); AddedCategories.Add(tab);
                }
                var pending = group.Select(x => x.Manifest).Where(m => !list.Any(b => b.type == EventRegistry.GetVirtualType(m.Id)));
                foreach (var entry in PlanSlots(list.Select(b => b.page * PageSize + b.keyCode), pending))
                {
                    int index = entry.Slot - 1;
                    var obj = UnityEngine.Object.Instantiate(editor.prefab_levelEventButton, editor.levelEventsBarButtons);
                    obj.SetActive(false);
                    var rect = obj.GetComponent<RectTransform>();
                    var position = rect.anchoredPosition; position.x = rect.sizeDelta.x * (index % PageSize); rect.anchoredPosition = position;
                    var button = obj.GetComponent<LevelEventButton>();
                    button.Init(EventRegistry.GetVirtualType(entry.Manifest.Id), index / PageSize, index % PageSize + 1);
                    list.Add(button);
                }
            }
            if (favorites) editor.SetupFavoritesCategory(true);
            RefreshPage(editor);
        }

        private static void AddInspectorPanel(InspectorPanel inspector, LevelEventType type, LevelEventInfo info)
        {
            var panelObject = UnityEngine.Object.Instantiate(ADOBase.gc.prefab_propertiesPanel);
            panelObject.transform.SetParent(inspector.panels, false); panelObject.name = ((int)type).ToString();
            var panel = panelObject.GetComponent<PropertiesPanel>(); panel.levelEventType = type;
            inspector.panelsList.Add(panel); panelObject.SetActive(false);
            var tabObject = UnityEngine.Object.Instantiate(ADOBase.gc.prefab_tab);
            tabObject.transform.SetParent(inspector.tabs, false);
            var tab = tabObject.GetComponent<InspectorTab>(); tab.Init(type, inspector);
            var tabRect = tab.GetComponent<RectTransform>(); var position = tabRect.anchoredPosition;
            position.y = -68f * (inspector.panelsList.Count - 1); tabRect.anchoredPosition = position;
            tab.SetSelected(false); panel.Init(inspector, info);
            if (!info.useGroups) return;
            inspector.subTabButtonTemplate.gameObject.SetActive(false);
            var container = UnityEngine.Object.Instantiate(inspector.subTabGroupTemplate, inspector.subTabButtons);
            container.gameObject.name = info.name; panel.tabContainer = container;
            foreach (var group in info.groups)
            {
                var button = UnityEngine.Object.Instantiate(inspector.subTabButtonTemplate, container);
                button.gameObject.name = group.name;
                button.SetIcon(Resources.Load<Sprite>("LevelEditor/GroupIcons/" + group.icon));
                button.gameObject.SetActive(true); button.groupName = group.name;
                string name = group.name; button.onClick.AddListener(() => panel.SelectTab(name));
                panel.tabButtons.Add(group.name, button);
            }
        }
        private static void HideAndDestroy(GameObject go)
        {
            if (go == null) return;
            // SetSelected starts unscaled tweens, even when deselecting. A same-frame chart
            // change must retire our targets before Unity destroys them, without completing callbacks.
            foreach (var tab in go.GetComponentsInChildren<InspectorTab>(true))
            {
                DOTween.Kill(tab.transform);
                if (tab.icon != null) DOTween.Kill(tab.icon);
            }
            foreach (var tab in go.GetComponentsInChildren<CategoryTab>(true))
            {
                if (tab.background != null) DOTween.Kill(tab.background);
                if (tab.icon != null) DOTween.Kill(tab.icon);
            }
            go.SetActive(false);
            UnityEngine.Object.Destroy(go);
        }
    }

    [HarmonyPatch(typeof(ADOFAI.PropertyInfo), "CheckIfShown")]
    internal static class DecorationPropertyVisibility
    {
        private static void Postfix(ADOFAI.PropertyInfo __instance, LevelEvent __0, ref bool __result)
        {
            if (!__result || __0 == null || !PEV.Storage.DecorationCarrier.IsCarrierType(__0.eventType)) return;
            if (__0.isFake && __0.realEvents != null)
            {
                foreach (var real in __0.realEvents)
                    if (Hidden(real, __instance.name)) { __result = false; break; }
            }
            else if (Hidden(__0, __instance.name)) __result = false;
        }

        private static bool Hidden(LevelEvent ev, string key)
        {
            if (!PEV.Storage.LevelStorage.TryGetData(ev, out var data)) return false;
            // v3 keeps its carrier in the trailing pev3: tag token. maskingTarget and
            // decorationImage are player-owned native fields (v2's carrier use is already
            // migrated on save), so only manifest.hideNative may hide them now.
            if (data.IsPlaceholder || !EventRegistry.TryGetById(data.Id, out var manifest)) return false;
            if (manifest.HiddenDecorationProperties.Contains(key)) return true;
            // Parameters that reuse native controls keep the native condition and may further restrict it.
            var param = manifest.Params.FirstOrDefault(p => p.Name == key && DecorationParams.PanelKey(manifest, key) == key);
            return param != null && !DecorationParams.Visible(ev, manifest, param);
        }
    }

    [HarmonyPatch(typeof(scrVisualDecoration), nameof(scrVisualDecoration.decorationName), MethodType.Getter)]
    internal static class DecorationListName
    {
        private static void Postfix(scrVisualDecoration __instance, ref string __result)
        {
            if (PEV.Storage.LevelStorage.TryGetData(__instance.sourceLevelEvent, out var data) &&
                !data.IsPlaceholder && EventRegistry.TryGetById(data.Id, out var manifest) && manifest.DecorationListName != null)
                __result = manifest.DecorationListName;
        }
    }

    [HarmonyPatch(typeof(ListItem_Decoration), nameof(ListItem_Decoration.SetEvent))]
    internal static class DecorationListIcon
    {
        private static void Postfix(ListItem_Decoration __instance, LevelEvent ev)
        {
            if (PEV.Storage.LevelStorage.TryGetData(ev, out var data) && EventRegistry.TryGetById(data.Id, out var manifest) &&
                !data.IsPlaceholder && GCS.levelEventIcons != null && GCS.levelEventIcons.TryGetValue(EventRegistry.GetVirtualType(manifest.Id), out var icon))
                __instance.itemTypeImage.sprite = icon;
        }
    }

    [HarmonyPatch(typeof(scrDecoration), nameof(scrDecoration.Setup))]
    internal static class CarrierTagIndex
    {
        private static void Prefix(scrDecoration __instance, LevelEvent ev)
        {
            if (__instance.tags == null || __instance.manager?.taggedDecorations == null ||
                !(PEV.Storage.LevelStorage.TryGetData(ev, out _) || PEV.Storage.DecorationCarrier.IsOurs(ev))) return;
            // Setup removes old memberships by indexing buckets that the game may have cleared.
            var index = __instance.manager.taggedDecorations;
            __instance.tags.RemoveWhere(tag => !index.ContainsKey(tag));
        }
    }
}
