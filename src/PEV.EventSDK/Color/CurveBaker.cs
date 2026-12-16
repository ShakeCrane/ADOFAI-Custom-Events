using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace PEV.EventSDK.Color
{
    /// <summary>Parses "x0,y0;x1,y1;..." control point strings and bakes smooth monotone splines into 256-texel LUTs.</summary>
    public static class CurveBaker
    {
        public struct ControlPoint
        {
            public float X;
            public float Y;
            public ControlPoint(float x, float y) { X = x; Y = y; }
        }

        public static List<ControlPoint> ParsePoints(string spec, bool defaultIdentity = true)
        {
            var pts = new List<ControlPoint>();
            if (!string.IsNullOrWhiteSpace(spec))
            {
                foreach (string pair in spec.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(pair)) continue;
                    var parts = pair.Split(',');
                    if (parts.Length < 2) continue;
                    if (float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                        !float.IsNaN(x) && !float.IsInfinity(x) && !float.IsNaN(y) && !float.IsInfinity(y))
                    {
                        pts.Add(new ControlPoint(Mathf.Clamp01(x), Mathf.Clamp01(y)));
                    }
                }
            }
            if (pts.Count == 0 && defaultIdentity)
            {
                pts.Add(new ControlPoint(0f, 0f));
                pts.Add(new ControlPoint(1f, 1f));
            }
            return Normalize(pts);
        }

        public static string FormatPoints(IEnumerable<ControlPoint> points)
        {
            var norm = Normalize(points?.ToList() ?? new List<ControlPoint>());
            return string.Join(";", norm.Select(p =>
                p.X.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                p.Y.ToString("0.###", CultureInfo.InvariantCulture)));
        }

        public static List<ControlPoint> Normalize(List<ControlPoint> raw)
        {
            if (raw == null || raw.Count == 0)
                return new List<ControlPoint> { new ControlPoint(0f, 0f), new ControlPoint(1f, 1f) };

            raw.Sort((a, b) => a.X.CompareTo(b.X));
            var dedup = new List<ControlPoint>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                if (dedup.Count > 0 && Mathf.Abs(dedup[dedup.Count - 1].X - raw[i].X) < 1e-4f)
                    dedup[dedup.Count - 1] = raw[i];
                else
                    dedup.Add(raw[i]);
            }
            return dedup;
        }

        public static bool IsIdentity(List<ControlPoint> pts)
        {
            if (pts == null || pts.Count == 0) return true;
            for (int i = 0; i < pts.Count; i++)
                if (Mathf.Abs(pts[i].X - pts[i].Y) > 1e-3f) return false;
            return true;
        }

        /// <summary>Evaluates Fritsch-Carlson monotone cubic Hermite interpolation on normalized points.</summary>
        public static float[] Sample256(List<ControlPoint> pts)
        {
            var result = new float[256];
            var p = Normalize(pts);
            int n = p.Count;
            if (n == 1)
            {
                for (int i = 0; i < 256; i++) result[i] = p[0].Y;
                return result;
            }

            var dx = new float[n - 1];
            var dy = new float[n - 1];
            var m = new float[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                dx[i] = Mathf.Max(1e-5f, p[i + 1].X - p[i].X);
                dy[i] = p[i + 1].Y - p[i].Y;
                m[i] = dy[i] / dx[i];
            }

            var t = new float[n];
            t[0] = m[0];
            t[n - 1] = m[n - 2];
            for (int i = 1; i < n - 1; i++)
            {
                if (m[i - 1] * m[i] <= 0f) t[i] = 0f;
                else t[i] = 0.5f * (m[i - 1] + m[i]);
            }

            for (int i = 0; i < n - 1; i++)
            {
                if (Mathf.Abs(m[i]) < 1e-5f) { t[i] = 0f; t[i + 1] = 0f; continue; }
                float a = t[i] / m[i];
                float b = t[i + 1] / m[i];
                float s = a * a + b * b;
                if (s > 9f)
                {
                    float tau = 3f / Mathf.Sqrt(s);
                    t[i] = tau * a * m[i];
                    t[i + 1] = tau * b * m[i];
                }
            }

            int seg = 0;
            for (int i = 0; i < 256; i++)
            {
                float x = i / 255f;
                if (x <= p[0].X) { result[i] = p[0].Y; continue; }
                if (x >= p[n - 1].X) { result[i] = p[n - 1].Y; continue; }
                while (seg < n - 2 && x > p[seg + 1].X) seg++;
                float h = dx[seg];
                float u = Mathf.Clamp01((x - p[seg].X) / h);
                float u2 = u * u, u3 = u2 * u;
                float val = (2 * u3 - 3 * u2 + 1) * p[seg].Y +
                            (u3 - 2 * u2 + u) * h * t[seg] +
                            (-2 * u3 + 3 * u2) * p[seg + 1].Y +
                            (u3 - u2) * h * t[seg + 1];
                result[i] = Mathf.Clamp01(val);
            }
            return result;
        }

        public static void BakeRgbaCurveTexture(
            Texture2D target,
            string masterSpec,
            string redSpec,
            string greenSpec,
            string blueSpec)
        {
            if (target == null) return;
            var m = Sample256(ParsePoints(masterSpec));
            var r = Sample256(ParsePoints(redSpec));
            var g = Sample256(ParsePoints(greenSpec));
            var b = Sample256(ParsePoints(blueSpec));
            var pixels = new UnityEngine.Color[256];
            for (int i = 0; i < 256; i++)
                pixels[i] = new UnityEngine.Color(r[i], g[i], b[i], m[i]);
            target.SetPixels(pixels);
            target.Apply(false, false);
        }
    }
}
