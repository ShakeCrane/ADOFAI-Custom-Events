using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Loading;
using PEV.Model;
using UnityEngine;

namespace PEV.Core
{
    /// <summary>
    /// SHA-256 trust gate for native (.dll) .event packages.
    /// Players and authors follow the exact same rule: first sight of an unknown native SHA-256
    /// prompts once with the event name and fingerprint; approval records the SHA-256 permanently.
    /// </summary>
    internal sealed class TrustGate
    {
        internal sealed class TrustedRecord
        {
            public string Sha256;
            public string PackageId;
            public string EventName;
            public string FileName;
            public string TrustedAtUtc;
        }

        internal sealed class PendingRequest
        {
            public string Sha256;
            public string PackageId;
            public string EventName;
            public string FileName;
            public string SourcePath;
            public List<string> Assemblies = new List<string>();
        }

        private readonly Dictionary<string, TrustedRecord> _permanent =
            new Dictionary<string, TrustedRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _sessionDenied =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<PendingRequest> _pending = new List<PendingRequest>();

        private string _storePath;
        private bool _loadFailed;

        internal IReadOnlyCollection<TrustedRecord> TrustedRecords => _permanent.Values;
        internal IReadOnlyList<PendingRequest> Pending => _pending;
        internal bool HasPending => _pending.Count > 0;

        internal void Load(string path)
        {
            _storePath = path;
            _permanent.Clear();
            _sessionDenied.Clear();
            _pending.Clear();
            _loadFailed = false;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                var root = JObject.Parse(File.ReadAllText(path));
                if (root["trusted"] is JObject obj)
                {
                    foreach (var prop in obj.Properties())
                    {
                        if (!(prop.Value is JObject rec)) continue;
                        string sha = prop.Name?.Trim();
                        if (string.IsNullOrEmpty(sha)) continue;
                        _permanent[sha] = new TrustedRecord
                        {
                            Sha256 = sha,
                            PackageId = rec.Value<string>("packageId") ?? "",
                            EventName = rec.Value<string>("eventName") ?? "",
                            FileName = rec.Value<string>("fileName") ?? "",
                            TrustedAtUtc = rec.Value<string>("trustedAtUtc") ?? ""
                        };
                    }
                }
            }
            catch (Exception e)
            {
                _loadFailed = true;
                Plugin.Log("trust store load failed; existing file preserved: " + e.Message);
            }
        }

        internal bool IsTrusted(string sha256)
        {
            if (string.IsNullOrEmpty(sha256)) return false;
            return _permanent.ContainsKey(sha256);
        }

        internal bool IsDeniedForSession(string sha256) =>
            !string.IsNullOrEmpty(sha256) && _sessionDenied.Contains(sha256);

        internal void ClearPending() => _pending.Clear();

        internal void QueueIfNeeded(EventManifest manifest)
        {
            if (manifest == null || manifest.Tier == RuntimeTier.Script) return;
            if (string.IsNullOrEmpty(manifest.AssemblySha256)) return;
            if (IsTrusted(manifest.AssemblySha256) || IsDeniedForSession(manifest.AssemblySha256)) return;
            if (_pending.Any(p => string.Equals(p.Sha256, manifest.AssemblySha256, StringComparison.OrdinalIgnoreCase))) return;

            _pending.Add(new PendingRequest
            {
                Sha256 = manifest.AssemblySha256,
                PackageId = manifest.PackageId,
                EventName = manifest.DisplayName,
                FileName = Path.GetFileName(manifest.SourcePath ?? ""),
                SourcePath = manifest.SourcePath,
                Assemblies = new List<string>(manifest.RuntimeAssemblies)
            });
            TrustPromptOverlay.EnsureVisible();
        }

        internal void ApprovePermanently(PendingRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Sha256)) return;
            _sessionDenied.Remove(req.Sha256);
            _permanent[req.Sha256] = new TrustedRecord
            {
                Sha256 = req.Sha256,
                PackageId = req.PackageId ?? "",
                EventName = req.EventName ?? "",
                FileName = req.FileName ?? "",
                TrustedAtUtc = DateTime.UtcNow.ToString("O")
            };
            _pending.RemoveAll(p => string.Equals(p.Sha256, req.Sha256, StringComparison.OrdinalIgnoreCase));
            Save();
            Plugin.Log($"trusted native event '{req.EventName}' ({req.FileName}) sha256={req.Sha256}");
        }

        internal void DenyForSession(PendingRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Sha256)) return;
            _sessionDenied.Add(req.Sha256);
            _pending.RemoveAll(p => string.Equals(p.Sha256, req.Sha256, StringComparison.OrdinalIgnoreCase));
            Plugin.Log($"kept native event '{req.EventName}' ({req.FileName}) in read-only placeholder mode");
        }

        internal void Revoke(string sha256)
        {
            if (string.IsNullOrEmpty(sha256)) return;
            if (_permanent.Remove(sha256)) Save();
        }

        internal void Save()
        {
            if (_loadFailed || string.IsNullOrEmpty(_storePath)) return;
            var trusted = new JObject();
            foreach (var rec in _permanent.Values.OrderBy(r => r.EventName, StringComparer.OrdinalIgnoreCase))
            {
                trusted[rec.Sha256] = new JObject
                {
                    ["packageId"] = rec.PackageId ?? "",
                    ["eventName"] = rec.EventName ?? "",
                    ["fileName"] = rec.FileName ?? "",
                    ["trustedAtUtc"] = rec.TrustedAtUtc ?? ""
                };
            }
            var root = new JObject { ["schema"] = 2, ["trusted"] = trusted };
            string tmp = _storePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, root.ToString(Formatting.Indented));
                if (File.Exists(_storePath)) File.Replace(tmp, _storePath, null);
                else File.Move(tmp, _storePath);
            }
            catch (Exception e) { Plugin.Log("trust store save failed: " + e.Message); }
            finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch { } }
        }
    }

    /// <summary>Minimal non-destructive IMGUI dialog for first-time SHA-256 confirmation.</summary>
    internal sealed class TrustPromptOverlay : MonoBehaviour
    {
        private static TrustPromptOverlay _instance;
        private Rect _windowRect = new Rect(0, 0, 560, 290);
        private bool _positioned;
        private bool _pausedPlayMode;

        internal static void EnsureVisible()
        {
            if (_instance != null) return;
            var go = new GameObject("PEV.TrustPromptOverlay");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<TrustPromptOverlay>();
        }

        private void Update()
        {
            var gate = Plugin.Trust;
            bool hasPending = gate != null && gate.HasPending;

            // Pause live non-editor play mode while waiting for SHA-256 trust confirmation.
            var ctrl = ADOBase.controller;
            bool inLivePlayMode = ADOBase.editor == null && ctrl != null && ctrl.gameworld;
            if (hasPending && inLivePlayMode && !ctrl.paused && !_pausedPlayMode)
            {
                try
                {
                    ctrl.TogglePauseGame();
                    _pausedPlayMode = ctrl.paused;
                }
                catch { }
            }
            else if (!hasPending && _pausedPlayMode)
            {
                _pausedPlayMode = false;
                if (inLivePlayMode && ctrl.paused)
                {
                    try { ctrl.TogglePauseGame(); } catch { }
                }
            }
        }

        private void OnGUI()
        {
            var gate = Plugin.Trust;
            if (gate == null || !gate.HasPending) return;

            if (!_positioned)
            {
                _windowRect.x = Mathf.Max(20f, (Screen.width - _windowRect.width) * 0.5f);
                _windowRect.y = Mathf.Max(20f, (Screen.height - _windowRect.height) * 0.5f);
                _positioned = true;
            }

            GUI.depth = -1000;
            _windowRect = GUI.Window(948271, _windowRect, DrawWindow, "PEV.Core — 原生事件包首次安全确认");
        }

        private void DrawWindow(int id)
        {
            var gate = Plugin.Trust;
            if (gate == null || gate.Pending.Count == 0) return;
            var req = gate.Pending[0];

            GUILayout.Space(6);
            GUILayout.Label($"检测到包含原生代码模块的新事件包（剩余 {gate.Pending.Count} 项）：");
            GUILayout.Space(4);
            GUILayout.Label($"事件名称：{req.EventName}");
            GUILayout.Label($"文件名称：{req.FileName}  ({req.PackageId})");
            GUILayout.Label("SHA-256 指纹：");
            GUILayout.TextField(req.Sha256);
            if (req.Assemblies.Count > 0)
                GUILayout.Label("包含模块：" + string.Join(", ", req.Assemblies));

            GUILayout.Space(8);
            GUILayout.Label("同意后将永久记住该 SHA-256 指纹，以后不再询问；拒绝则保持安全只读占位，不执行任何代码。");
            GUILayout.FlexibleSpace();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("信任并加载（不再询问）", GUILayout.Height(30)))
            {
                gate.ApprovePermanently(req);
                if (!gate.HasPending)
                {
                    _pausedPlayMode = false;
                    ChartPackages.ReloadCurrentChartAfterTrustChange();
                }
            }
            GUILayout.Space(12);
            if (GUILayout.Button("拒绝（仅只读占位）", GUILayout.Height(30)))
            {
                gate.DenyForSession(req);
            }
            GUILayout.EndHorizontal();

            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }
    }
}
