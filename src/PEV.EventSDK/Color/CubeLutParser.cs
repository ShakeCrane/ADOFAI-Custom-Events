using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace PEV.EventSDK.Color
{
    /// <summary>Standard .cube 1D/3D LUT parser (UTF-8 BOM safe, enforces 64^3 safety bound).</summary>
    public sealed class ParsedCubeLut : IDisposable
    {
        public bool Is3D { get; private set; }
        public int Size { get; private set; }
        public Vector3 DomainMin { get; private set; } = Vector3.zero;
        public Vector3 DomainMax { get; private set; } = Vector3.one;
        public Texture3D VolumeTexture { get; private set; }
        public Texture2D StripTexture { get; private set; }

        public const int Max3DSize = 64;
        public const int Max1DSize = 4096;
        private const int MaxFloats = Max3DSize * Max3DSize * Max3DSize * 3; // 786,432

        public static ParsedCubeLut Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.TrimStart('\uFEFF');

            int size3d = 0, size1d = 0;
            Vector3 domMin = Vector3.zero, domMax = Vector3.one;
            var data = new List<float>(4096);

            using (var sr = new StringReader(text))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    int hash = line.IndexOf('#');
                    if (hash >= 0) line = line.Substring(0, hash);
                    line = line.Trim();
                    if (line.Length == 0) continue;

                    var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;

                    if (parts[0].Equals("TITLE", StringComparison.OrdinalIgnoreCase)) continue;
                    if (parts[0].Equals("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
                    {
                        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out size3d) ||
                            size3d < 2 || size3d > Max3DSize) return null;
                        continue;
                    }
                    if (parts[0].Equals("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
                    {
                        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out size1d) ||
                            size1d < 2 || size1d > Max1DSize) return null;
                        continue;
                    }
                    if (parts[0].Equals("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase) && parts.Length >= 4)
                    {
                        domMin = ParseVec3(parts[1], parts[2], parts[3], Vector3.zero);
                        continue;
                    }
                    if (parts[0].Equals("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase) && parts.Length >= 4)
                    {
                        domMax = ParseVec3(parts[1], parts[2], parts[3], Vector3.one);
                        continue;
                    }

                    if (parts.Length >= 3 &&
                        TryFloat(parts[0], out float r) &&
                        TryFloat(parts[1], out float g) &&
                        TryFloat(parts[2], out float b))
                    {
                        if (data.Count + 3 > MaxFloats) return null;
                        data.Add(r);
                        data.Add(g);
                        data.Add(b);
                    }
                }
            }

            if (size3d >= 2 && data.Count == size3d * size3d * size3d * 3)
            {
                int total = size3d * size3d * size3d;
                var colors = new UnityEngine.Color[total];
                for (int i = 0; i < total; i++)
                    colors[i] = new UnityEngine.Color(data[i * 3], data[i * 3 + 1], data[i * 3 + 2], 1f);
                var tex = new Texture3D(size3d, size3d, size3d, TextureFormat.RGBAHalf, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                tex.SetPixels(colors);
                tex.Apply(false, true);
                return new ParsedCubeLut
                {
                    Is3D = true,
                    Size = size3d,
                    DomainMin = domMin,
                    DomainMax = domMax,
                    VolumeTexture = tex
                };
            }

            if (size1d >= 2 && data.Count == size1d * 3)
            {
                var colors = new UnityEngine.Color[size1d];
                for (int i = 0; i < size1d; i++)
                    colors[i] = new UnityEngine.Color(data[i * 3], data[i * 3 + 1], data[i * 3 + 2], 1f);
                var tex = new Texture2D(size1d, 1, TextureFormat.RGBAHalf, false, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                tex.SetPixels(colors);
                tex.Apply(false, true);
                return new ParsedCubeLut
                {
                    Is3D = false,
                    Size = size1d,
                    DomainMin = domMin,
                    DomainMax = domMax,
                    StripTexture = tex
                };
            }

            return null;
        }

        private static bool TryFloat(string s, out float value)
        {
            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return !float.IsNaN(value) && !float.IsInfinity(value);
            return false;
        }

        private static Vector3 ParseVec3(string a, string b, string c, Vector3 fallback)
        {
            return TryFloat(a, out float x) && TryFloat(b, out float y) && TryFloat(c, out float z)
                ? new Vector3(x, y, z)
                : fallback;
        }

        public void Dispose()
        {
            if (VolumeTexture != null) { UnityEngine.Object.Destroy(VolumeTexture); VolumeTexture = null; }
            if (StripTexture != null) { UnityEngine.Object.Destroy(StripTexture); StripTexture = null; }
        }
    }
}
