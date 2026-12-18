using System;
using System.Collections.Generic;
using PEV.EventSDK.Color;
using UnityEngine;

namespace PEV.EventSDK.UI
{
    /// <summary>Reusable IMGUI curve editor and color wheel helpers living outside PEV.Core.</summary>
    public static class ImGuiColorControls
    {
        private static Texture2D _white;
        private static Texture2D WhiteTex
        {
            get
            {
                if (_white != null) return _white;
                _white = new Texture2D(1, 1, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave };
                _white.SetPixel(0, 0, UnityEngine.Color.white);
                _white.Apply();
                return _white;
            }
        }

        public static bool DrawCurveBox(
            Rect rect,
            ref string curveSpec,
            ref int dragIndex,
            UnityEngine.Color lineColor)
        {
            var prev = GUI.color;
            GUI.color = new UnityEngine.Color(0.11f, 0.12f, 0.15f, 0.95f);
            GUI.DrawTexture(rect, WhiteTex);

            // Grid + diagonal identity guide
            GUI.color = new UnityEngine.Color(1f, 1f, 1f, 0.12f);
            for (int i = 1; i <= 3; i++)
            {
                float fx = rect.x + rect.width * (i / 4f);
                float fy = rect.y + rect.height * (i / 4f);
                GUI.DrawTexture(new Rect(fx, rect.y, 1f, rect.height), WhiteTex);
                GUI.DrawTexture(new Rect(rect.x, fy, rect.width, 1f), WhiteTex);
            }

            var pts = CurveBaker.ParsePoints(curveSpec);
            var samples = CurveBaker.Sample256(pts);
            GUI.color = lineColor;
            for (int i = 0; i < 64; i++)
            {
                int idx = i * 4;
                float x = rect.x + (idx / 255f) * rect.width;
                float y = rect.yMax - samples[idx] * rect.height;
                GUI.DrawTexture(new Rect(x - 1f, y - 1f, 3f, 3f), WhiteTex);
            }

            // Control points
            for (int i = 0; i < pts.Count; i++)
            {
                float px = rect.x + pts[i].X * rect.width;
                float py = rect.yMax - pts[i].Y * rect.height;
                GUI.color = i == dragIndex ? UnityEngine.Color.yellow : UnityEngine.Color.white;
                GUI.DrawTexture(new Rect(px - 4f, py - 4f, 8f, 8f), WhiteTex);
            }
            GUI.color = prev;

            bool changed = false;
            var ev = Event.current;
            if (ev == null) return false;

            if (ev.type == EventType.MouseDown && rect.Contains(ev.mousePosition))
            {
                int hit = -1;
                float best = 144f;
                for (int i = 0; i < pts.Count; i++)
                {
                    Vector2 p = new Vector2(rect.x + pts[i].X * rect.width, rect.yMax - pts[i].Y * rect.height);
                    float d2 = (ev.mousePosition - p).sqrMagnitude;
                    if (d2 < best) { best = d2; hit = i; }
                }

                if (ev.button == 1 && hit > 0 && hit < pts.Count - 1)
                {
                    pts.RemoveAt(hit);
                    curveSpec = CurveBaker.FormatPoints(pts);
                    dragIndex = -1;
                    ev.Use();
                    return true;
                }
                if (ev.button == 0)
                {
                    if (hit >= 0) dragIndex = hit;
                    else
                    {
                        float nx = Mathf.Clamp01((ev.mousePosition.x - rect.x) / rect.width);
                        float ny = Mathf.Clamp01((rect.yMax - ev.mousePosition.y) / rect.height);
                        pts.Add(new CurveBaker.ControlPoint(nx, ny));
                        pts = CurveBaker.Normalize(pts);
                        curveSpec = CurveBaker.FormatPoints(pts);
                        dragIndex = pts.FindIndex(c => Mathf.Abs(c.X - nx) < 1e-3f);
                        changed = true;
                    }
                    ev.Use();
                }
            }
            else if (ev.type == EventType.MouseDrag && dragIndex >= 0 && dragIndex < pts.Count)
            {
                float nx = Mathf.Clamp01((ev.mousePosition.x - rect.x) / rect.width);
                float ny = Mathf.Clamp01((rect.yMax - ev.mousePosition.y) / rect.height);
                if (dragIndex == 0) nx = 0f;
                else if (dragIndex == pts.Count - 1) nx = 1f;
                pts[dragIndex] = new CurveBaker.ControlPoint(nx, ny);
                curveSpec = CurveBaker.FormatPoints(pts);
                ev.Use();
                changed = true;
            }
            else if (ev.type == EventType.MouseUp && dragIndex >= 0)
            {
                dragIndex = -1;
                ev.Use();
            }

            return changed;
        }

        public static bool DrawWheel(Rect rect, ref Vector2 xy, ref bool dragging, string label)
        {
            var prev = GUI.color;
            GUI.color = new UnityEngine.Color(0.12f, 0.13f, 0.16f, 0.95f);
            GUI.DrawTexture(rect, WhiteTex);

            Vector2 center = rect.center;
            float radius = Mathf.Min(rect.width, rect.height) * 0.42f;
            GUI.color = new UnityEngine.Color(1f, 1f, 1f, 0.2f);
            GUI.DrawTexture(new Rect(rect.x, center.y, rect.width, 1f), WhiteTex);
            GUI.DrawTexture(new Rect(center.x, rect.y, 1f, rect.height), WhiteTex);

            Vector2 dot = center + new Vector2(xy.x * radius, -xy.y * radius);
            GUI.color = dragging ? UnityEngine.Color.yellow : UnityEngine.Color.cyan;
            GUI.DrawTexture(new Rect(dot.x - 4f, dot.y - 4f, 8f, 8f), WhiteTex);
            GUI.color = prev;
            GUI.Label(new Rect(rect.x + 4, rect.y + 2, rect.width - 8, 18), label);

            bool changed = false;
            var ev = Event.current;
            if (ev == null) return false;
            if (ev.type == EventType.MouseDown && rect.Contains(ev.mousePosition))
            {
                if (ev.button == 1)
                {
                    xy = Vector2.zero;
                    dragging = false;
                    ev.Use();
                    return true;
                }
                if (ev.button == 0)
                {
                    dragging = true;
                    xy = ClampUnit(ev.mousePosition, center, radius);
                    ev.Use();
                    return true;
                }
            }
            else if (ev.type == EventType.MouseDrag && dragging)
            {
                xy = ClampUnit(ev.mousePosition, center, radius);
                ev.Use();
                changed = true;
            }
            else if (ev.type == EventType.MouseUp && dragging)
            {
                dragging = false;
                ev.Use();
            }
            return changed;
        }

        private static Vector2 ClampUnit(Vector2 mouse, Vector2 center, float radius)
        {
            if (radius <= 1f) return Vector2.zero;
            var v = new Vector2((mouse.x - center.x) / radius, -(mouse.y - center.y) / radius);
            if (v.sqrMagnitude > 1f) v.Normalize();
            return v;
        }
    }
}
