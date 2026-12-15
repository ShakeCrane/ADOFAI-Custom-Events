using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using UnityEngine;

namespace PEV.Scripting
{
    internal static partial class GameApi
    {
        private const int MaxDecorationsPerScope = 256;
        private static readonly System.Reflection.FieldInfo DecorationsWithSameTextureField =
            AccessTools.Field(typeof(scrDecorationManager), "decorationsWithSameTexture");
        private static readonly LevelEventType[] DecorationEvents =
            { LevelEventType.AddDecoration, LevelEventType.AddText, LevelEventType.AddParticle, LevelEventType.AddObject };
        private static readonly Dictionary<(string Scope, string Key), scrDecoration> Spawned =
            new Dictionary<(string, string), scrDecoration>();

        private static bool TryGetSpawnedDecoration(string scope, string key, out int id)
        {
            if (Spawned.TryGetValue((scope, key), out var existing) && existing != null)
            {
                id = existing.GetInstanceID();
                return true;
            }
            id = 0;
            return false;
        }

        private static LevelEventType DecorationType(string name)
        {
            foreach (var type in DecorationEvents) if (type.ToString() == name) return type;
            throw new ArgumentException("unsupported decoration type: " + name);
        }

        private static int SpawnDecoration(string scope, string key, LevelEvent row)
        {
            if (key.Length > 128) throw new ArgumentException("decoration key is too long");
            var id = (scope, key);
            if (Spawned.TryGetValue(id, out var existing) && existing != null) return existing.GetInstanceID();
            int scopeCount = Spawned.Count(entry => entry.Key.Scope == scope && entry.Value != null);
            if (scopeCount >= MaxDecorationsPerScope)
                throw new InvalidOperationException("decoration limit reached for this event instance");
            var manager = scrDecorationManager.instance;
            if (manager == null || manager.allDecorations == null)
                throw new InvalidOperationException("decoration manager is unavailable");

            string image = row.GetString("decorationImage");
            if (!string.IsNullOrEmpty(image) && PEV.Loading.ChartPackages.ResolveChartAsset(image) == null)
                throw new ArgumentException("decoration image must be an existing chart-relative file");

            // Setup registers sprites and tags. If a bad row throws after Instantiate, remove
            // that new object and any entries it managed to register, even if parented to a floor/camera/planet.
            var beforeChildren = new HashSet<Transform>();
            foreach (Transform child in manager.transform) beforeChildren.Add(child);
            var beforeDecorations = new HashSet<scrDecoration>(manager.allDecorations.Where(item => item != null));
            try
            {
                manager.CreateDecoration(row, out _);
                var created = manager.allDecorations.FirstOrDefault(item => item != null && item.sourceLevelEvent == row);
                if (created == null) throw new InvalidOperationException("the game did not create the decoration");
                Spawned[id] = created;
                return created.GetInstanceID();
            }
            catch
            {
                foreach (var dec in manager.allDecorations.ToArray())
                {
                    if (dec == null || beforeDecorations.Contains(dec)) continue;
                    Unregister(dec);
                    if (dec.gameObject != null)
                    {
                        dec.gameObject.SetActive(false);
                        UnityEngine.Object.Destroy(dec.gameObject);
                    }
                }
                foreach (Transform child in manager.transform)
                {
                    if (beforeChildren.Contains(child)) continue;
                    var item = child.GetComponentInChildren<scrDecoration>(true);
                    if (item != null) Unregister(item);
                    child.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(child.gameObject);
                }
                throw;
            }
        }

        private static void RemoveDecoration((string Scope, string Key) key)
        {
            if (!Spawned.TryGetValue(key, out var decoration)) return;
            Spawned.Remove(key);
            if (decoration == null) return;
            Unregister(decoration);
            decoration.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(decoration.gameObject);
        }

        private static void DestroyDecorations(string scope)
        {
            foreach (var key in Spawned.Keys.Where(key => key.Scope == scope).ToArray()) RemoveDecoration(key);
        }

        private static void DestroyAllDecorations()
        {
            foreach (var key in Spawned.Keys.ToArray()) RemoveDecoration(key);
        }

        private static void Unregister(scrDecoration decoration)
        {
            var manager = decoration.manager;
            if (manager == null) return;
            manager.allDecorations?.Remove(decoration);
            if (manager.taggedDecorations != null)
                foreach (var list in manager.taggedDecorations.Values) list?.RemoveAll(item => item == decoration);
            if (manager.hitboxEventTagDecorations != null)
                foreach (var list in manager.hitboxEventTagDecorations.Values) list?.RemoveAll(item => item == decoration);
            if (manager.hitboxCollidersToDecorations != null)
                foreach (var key in manager.hitboxCollidersToDecorations
                    .Where(entry => entry.Value == decoration).Select(entry => entry.Key).ToArray())
                    manager.hitboxCollidersToDecorations.Remove(key);
            if (decoration.parentFloor != null && decoration.parentFloor.targetDecorations != null)
                decoration.parentFloor.targetDecorations.Remove(decoration);
            if (decoration is scrVisualDecoration visual &&
                DecorationsWithSameTextureField?.GetValue(manager) is Dictionary<string, List<scrVisualDecoration>> images)
                foreach (var list in images.Values) list?.RemoveAll(item => item == visual);
        }
    }
}
