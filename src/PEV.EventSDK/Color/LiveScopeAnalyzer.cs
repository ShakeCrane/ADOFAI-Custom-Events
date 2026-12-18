using System;
using UnityEngine;

namespace PEV.EventSDK.Color
{
    /// <summary>
    /// Display-referred live Histogram, RGB Parade, and Luma Waveform analyzer living in PEV.EventSDK.
    /// Throttled to 4 Hz on a small downscaled RenderTexture to keep editor frame cost negligible.
    /// </summary>
    public sealed class LiveScopeAnalyzer : IDisposable
    {
        private const int Bins = 256;
        private const int Height = 96;
        private const float RefreshInterval = 0.25f;

        public Texture2D HistogramTexture { get; private set; }
        public Texture2D ParadeTexture { get; private set; }
        public Texture2D WaveformTexture { get; private set; }
        public bool Ready { get; private set; }

        private readonly Color32[] _histPx = new Color32[Bins * Height];
        private readonly Color32[] _paradePx = new Color32[Bins * Height];
        private readonly Color32[] _wavePx = new Color32[Bins * Height];
        private readonly int[] _r = new int[Bins], _g = new int[Bins], _b = new int[Bins], _l = new int[Bins];
        private readonly int[] _wave = new int[Bins * Height];
        private Texture2D _readback;
        private float _lastTime = -10f;

        public LiveScopeAnalyzer()
        {
            HistogramTexture = MakeTex("PEV.SDK.Histogram");
            ParadeTexture = MakeTex("PEV.SDK.Parade");
            WaveformTexture = MakeTex("PEV.SDK.Waveform");
        }

        private static Texture2D MakeTex(string name)
        {
            var tex = new Texture2D(Bins, Height, TextureFormat.RGBA32, false)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            ClearPixels(tex, new Color32[Bins * Height]);
            return tex;
        }

        private static void ClearPixels(Texture2D tex, Color32[] buf)
        {
            var bg = new Color32(10, 11, 15, 255);
            for (int i = 0; i < buf.Length; i++) buf[i] = bg;
            tex.SetPixels32(buf);
            tex.Apply(false, false);
        }

        public void RefreshFrom(RenderTexture smallSource)
        {
            if (smallSource == null || !smallSource.IsCreated()) { Ready = false; return; }
            if (Time.realtimeSinceStartup - _lastTime < RefreshInterval) return;
            _lastTime = Time.realtimeSinceStartup;

            int w = smallSource.width, h = smallSource.height;
            if (_readback == null || _readback.width != w || _readback.height != h)
            {
                if (_readback != null) UnityEngine.Object.Destroy(_readback);
                _readback = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            }

            var prev = RenderTexture.active;
            try
            {
                RenderTexture.active = smallSource;
                _readback.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                _readback.Apply(false);
            }
            finally { RenderTexture.active = prev; }

            Analyse(_readback.GetPixels32(), w, h);
            Ready = true;
        }

        private void Analyse(Color32[] pixels, int w, int h)
        {
            Array.Clear(_r, 0, Bins);
            Array.Clear(_g, 0, Bins);
            Array.Clear(_b, 0, Bins);
            Array.Clear(_l, 0, Bins);
            Array.Clear(_wave, 0, _wave.Length);

            int maxHist = 1, maxWave = 1;
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    var c = pixels[row + x];
                    int r = ++_r[c.r];
                    int g = ++_g[c.g];
                    int b = ++_b[c.b];
                    int luma = Mathf.Clamp((int)(0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b), 0, 255);
                    int l = ++_l[luma];
                    if (r > maxHist) maxHist = r;
                    if (g > maxHist) maxHist = g;
                    if (b > maxHist) maxHist = b;
                    if (l > maxHist) maxHist = l;

                    int wx = (x * Bins) / Math.Max(1, w);
                    int wy = (luma * Height) / 256;
                    int wc = ++_wave[wy * Bins + wx];
                    if (wc > maxWave) maxWave = wc;
                }
            }

            var bg = new Color32(10, 11, 15, 255);
            for (int i = 0; i < _histPx.Length; i++) { _histPx[i] = bg; _paradePx[i] = bg; }

            float invHist = 1f / Mathf.Log(1f + maxHist);
            for (int x = 0; x < Bins; x++)
            {
                int hr = Mathf.RoundToInt(Mathf.Log(1f + _r[x]) * invHist * (Height - 1));
                int hg = Mathf.RoundToInt(Mathf.Log(1f + _g[x]) * invHist * (Height - 1));
                int hb = Mathf.RoundToInt(Mathf.Log(1f + _b[x]) * invHist * (Height - 1));
                int hl = Mathf.RoundToInt(Mathf.Log(1f + _l[x]) * invHist * (Height - 1));

                for (int y = 0; y < Height; y++)
                {
                    int idx = y * Bins + x;
                    byte rr = y <= hr ? (byte)220 : (byte)10;
                    byte gg = y <= hg ? (byte)220 : (byte)11;
                    byte bb = y <= hb ? (byte)230 : (byte)15;
                    if (y <= hl) { rr = (byte)Math.Min(255, rr + 45); gg = (byte)Math.Min(255, gg + 45); bb = (byte)Math.Min(255, bb + 45); }
                    _histPx[idx] = new Color32(rr, gg, bb, 255);
                }

                // RGB Parade: three equal bands of `third` pixels, each mapping its local x back to
                // the full [0,255] histogram bin range. x%third gives local offset in [0,third-1],
                // scaling by Bins/third maps it to [0,Bins-1] without the band-edge wrap of *3.
                int third = Bins / 3;
                int srcBin = Mathf.Min((x % third) * Bins / third, Bins - 1);
                if (x < third)
                {
                    int hh = Mathf.RoundToInt(Mathf.Log(1f + _r[srcBin]) * invHist * (Height - 1));
                    for (int y = 0; y <= hh; y++) _paradePx[y * Bins + x] = new Color32(235, 70, 70, 255);
                }
                else if (x < third * 2)
                {
                    int hh = Mathf.RoundToInt(Mathf.Log(1f + _g[srcBin]) * invHist * (Height - 1));
                    for (int y = 0; y <= hh; y++) _paradePx[y * Bins + x] = new Color32(70, 235, 95, 255);
                }
                else
                {
                    int hh = Mathf.RoundToInt(Mathf.Log(1f + _b[srcBin]) * invHist * (Height - 1));
                    for (int y = 0; y <= hh; y++) _paradePx[y * Bins + x] = new Color32(80, 150, 250, 255);
                }
            }

            float invWave = 1f / Mathf.Log(1f + maxWave);
            for (int i = 0; i < _wavePx.Length; i++)
            {
                int c = _wave[i];
                if (c <= 0) { _wavePx[i] = bg; continue; }
                float v = Mathf.Clamp01(Mathf.Log(1f + c) * invWave);
                byte intensity = (byte)Mathf.RoundToInt(35 + v * 220f);
                _wavePx[i] = new Color32((byte)(intensity * 0.65f), intensity, (byte)(intensity * 0.85f), 255);
            }

            HistogramTexture.SetPixels32(_histPx); HistogramTexture.Apply(false, false);
            ParadeTexture.SetPixels32(_paradePx); ParadeTexture.Apply(false, false);
            WaveformTexture.SetPixels32(_wavePx); WaveformTexture.Apply(false, false);
        }

        public void Dispose()
        {
            if (HistogramTexture != null) { UnityEngine.Object.Destroy(HistogramTexture); HistogramTexture = null; }
            if (ParadeTexture != null) { UnityEngine.Object.Destroy(ParadeTexture); ParadeTexture = null; }
            if (WaveformTexture != null) { UnityEngine.Object.Destroy(WaveformTexture); WaveformTexture = null; }
            if (_readback != null) { UnityEngine.Object.Destroy(_readback); _readback = null; }
        }
    }
}
