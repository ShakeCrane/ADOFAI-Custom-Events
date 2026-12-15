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

        private const int MaxItemsPerScope = 64;

        private static readonly Dictionary<(string Scope, string Key), Item> Items =
            new Dictionary<(string, string), Item>();

        internal static void Set(string scope, int order, string key, JObject props)
        {
            var id = (scope, key);
            if (!Items.ContainsKey(id) && Items.Keys.Count(k => k.Scope == scope) >= MaxItemsPerScope)
                throw new InvalidOperationException("HUD item limit reached for this event instance");

            string caption = ReadString(props, "text", "");
            if (key.Length > 128 || caption.Length > 4096) throw new ArgumentException("HUD key or text is too long");
            string hex = ReadString(props, "color", "ffffff");
            if (!ColorUtility.TryParseHtmlString("#" + hex.TrimStart('#'), out var tint))
                throw new ArgumentException("HUD color must be RGB or RGBA hex");
            Items[id] = new Item { Text = caption, Order = order,
                Layout = new Rect(Part(props, "x", 0f), Part(props, "y", 0f),
                    Part(props, "width", .25f), Part(props, "height", .05f)),
                Button = ReadBool(props, "button", false),
                FontSize = Mathf.Clamp(ReadInt(props, "fontSize", 18), 1, 256), Color = tint };
        }

        private static string ReadString(JObject props, string name, string fallback)
        {
            var token = props[name];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type != JTokenType.String) throw new ArgumentException("HUD " + name + " must be a string");
            return token.Value<string>() ?? fallback;
        }

        private static bool ReadBool(JObject props, string name, bool fallback)
        {
            var token = props[name];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type != JTokenType.Boolean) throw new ArgumentException("HUD " + name + " must be a boolean");
            return token.Value<bool>();
        }

        private static int ReadInt(JObject props, string name, int fallback)
        {
            var token = props[name];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type != JTokenType.Integer) throw new ArgumentException("HUD " + name + " must be an integer");
            long value = token.Value<long>();
            return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, value));
        }

        private static float Part(JObject props, string name, float fallback)
        {
            var token = props[name];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ArgumentException("HUD " + name + " must be a number");
            double value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 1)
                throw new ArgumentException("HUD position and dimensions must be between 0 and 1");
            return (float)value;
        }

        internal static void Remove(string scope, string key) => Items.Remove((scope, key));
        internal static void RemoveScope(string scope)
        {
            foreach (var key in Items.Keys.Where(key => key.Scope == scope).ToArray()) Items.Remove(key);
        }
        internal static void ClearAll() => Items.Clear();

        internal static void Draw()
        {
            if (Items.Count == 0 || !RuntimeHost.GameApiActive) return;
            foreach (var item in Items.OrderBy(x => x.Value.Order)
                .ThenBy(x => x.Key.Scope, StringComparer.Ordinal)
                .ThenBy(x => x.Key.Key, StringComparer.Ordinal))
            {
                var v = item.Value;
                var rect = new Rect(v.Layout.x * Screen.width, v.Layout.y * Screen.height,
                    v.Layout.width * Screen.width, v.Layout.height * Screen.height);
                var style = new GUIStyle(v.Button ? GUI.skin.button : GUI.skin.label) { fontSize = v.FontSize };
                style.normal.textColor = v.Color;
                style.hover.textColor = v.Color;
                style.active.textColor = v.Color;
                style.focused.textColor = v.Color;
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
