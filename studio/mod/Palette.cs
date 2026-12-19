using System.Collections.Generic;
using UnityEngine;

namespace PEV.Studio
{
    internal sealed class Palette
    {
        readonly List<Texture2D> textures = new List<Texture2D>();
        readonly Font faceFont;
        public readonly GUISkin Skin;
        public readonly GUIStyle Panel, Card, Title, Kicker, Muted, Primary, Alert;
        static readonly Color Ink = new Color32(17, 38, 33, 255);
        static readonly Color Lime = new Color32(217, 240, 106, 255);
        static readonly Color Paper = new Color32(242, 244, 228, 255);
        Texture2D Fill(Color color)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, color);
            t.Apply();
            textures.Add(t);
            return t;
        }
        GUIStyle Text(int size, Color color) => new GUIStyle(Skin.label) {
            fontSize = size, normal = { textColor = color }, alignment = TextAnchor.MiddleLeft,
            wordWrap = false, clipping = TextClipping.Clip
        };
        public Palette()
        {
            Skin = Object.Instantiate(GUI.skin);
            Skin.hideFlags = HideFlags.HideAndDontSave;
            faceFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans CJK SC", "Arial" }, 14);
            if (faceFont != null) Skin.font = faceFont;
            var main = Fill(Ink);
            var panel = Fill(new Color32(27, 55, 49, 255));
            var face = Fill(new Color32(43, 78, 68, 255));
            var hover = Fill(new Color32(61, 104, 87, 255));
            var lime = Fill(Lime);
            var dark = Fill(new Color32(11, 29, 26, 255));
            Skin.settings.selectionColor = new Color32(97, 126, 61, 255);
            Skin.settings.cursorColor = Lime;
            foreach (var style in new[] { Skin.button, Skin.textArea, Skin.textField, Skin.box, Skin.label, Skin.toggle }) {
                style.fontSize = 14;
                style.normal.textColor = style.hover.textColor = style.active.textColor = style.focused.textColor = Paper;
                if (style == Skin.toggle || style == Skin.label) continue;
                style.border = new RectOffset();
                style.padding = new RectOffset(9,9,6,6);
                style.normal.background = style == Skin.button ? face : dark;
                style.hover.background = style == Skin.button ? hover : dark;
                style.active.background = style.focused.background = panel;
            }
            Panel = new GUIStyle { normal = { background = main }, padding = new RectOffset(20,20,14,14) };
            Card = new GUIStyle { normal = { background = panel }, padding = new RectOffset(12,12,12,12), margin = new RectOffset(4,4,4,4) };
            Primary = new GUIStyle(Skin.button) { normal = { background = lime, textColor = Ink }, fontStyle = FontStyle.Bold };
            Title = Text(24, Paper);
            Kicker = Text(13, Lime);
            Muted = Text(13, new Color32(164,192,179,255));
            Alert = Text(14, new Color32(255,167,120,255));
            Alert.wordWrap = true;
        }
        public void Dispose()
        {
            foreach (var t in textures) Object.Destroy(t);
            if (faceFont != null) Object.Destroy(faceFont);
            Object.Destroy(Skin);
        }
    }
}
