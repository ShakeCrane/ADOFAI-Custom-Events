using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PEV.Scripting
{
    internal static class GameHud
    {
        private sealed class Item
        {
            internal string Text;
            internal Rect Layout;
            internal int Order;
            internal int FontSize;
            internal bool Button;
            internal Color Color;
        }

        private static readonly Dictionary<(string Scope, string Key), Item> Items =
            new Dictionary<(string, string), Item>();

        internal static void Set(string scope, int order, string key, JObject props)
        {
            string caption = props.Value<string>("text") ?? "";
            if (key.Length > 128 || caption.Length > 4096) throw new ArgumentException("HUD key or text is too long");
            string hex = props.Value<string>("color") ?? "ffffff";
            if (!ColorUtility.TryParseHtmlString("#" + hex.TrimStart('#'), out var tint))
                throw new ArgumentException("HUD color must be RGB or RGBA hex");
            Items[(scope, key)] = new Item { Text = caption, Order = order,
                Layout = new Rect(Part(props, "x", 0f), Part(props, "y", 0f),
                    Part(props, "width", .25f), Part(props, "height", .05f)),
                Button = props.Value<bool?>("button") ?? false,
                FontSize = Mathf.Clamp(props.Value<int?>("fontSize") ?? 18, 1, 256), Color = tint };
        }

        private static float Part(JObject props, string name, float fallback)
        {
            float value = props.Value<float?>(name) ?? fallback;
            if (float.IsNaN(value) || float.IsInfinity(value) || value < 0 || value > 1)
                throw new ArgumentException("HUD position and dimensions must be between 0 and 1");
            return value;
        }

        internal static void Remove(string scope, string key) => Items.Remove((scope, key));
        internal static void RemoveScope(string scope)
        {
            foreach (var key in Items.Keys.Where(key => key.Scope == scope).ToArray()) Items.Remove(key);
        }

        internal static void Draw()
        {
            if (Items.Count == 0 || !RuntimeHost.GameApiActive) return;
            foreach (var item in Items.OrderBy(x => x.Value.Order))
            {
                var v = item.Value;
                var rect = new Rect(v.Layout.x * Screen.width, v.Layout.y * Screen.height,
                    v.Layout.width * Screen.width, v.Layout.height * Screen.height);
                var style = new GUIStyle(v.Button ? GUI.skin.button : GUI.skin.label) { fontSize = v.FontSize };
                style.normal.textColor = v.Color;
                if (v.Button)
                {
                    if (GUI.Button(rect, v.Text, style))
                        GameSignals.Publish("hud", new { key = item.Key.Key }, item.Key.Scope);
                }
                else GUI.Label(rect, v.Text, style);
            }
        }
    }
}
