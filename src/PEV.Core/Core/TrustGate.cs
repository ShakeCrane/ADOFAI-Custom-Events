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
    /// Atomic load/save with explicit error feedback, mixed approve/deny reload tracking,
    /// unsaved-changes protection in editor, and live play-mode pause/reload.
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
            public bool UsedByChart;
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
        internal string LastError { get; private set; }
        internal bool HasRevokedActiveWarning { get; private set; }

        internal void Load(string path)
        {
            _storePath = path;
            _permanent.Clear();
            _sessionDenied.Clear();
            _pending.Clear();
            _loadFailed = false;
            LastError = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                var root = JObject.Parse(File.ReadAllText(path));
                var staged = new Dictionary<string, TrustedRecord>(StringComparer.OrdinalIgnoreCase);
                if (root["trusted"] is JObject obj)
                {
                    foreach (var prop in obj.Properties())
                    {
                        if (!(prop.Value is JObject rec)) continue;
                        string sha = prop.Name?.Trim();
                        if (string.IsNullOrEmpty(sha)) continue;
                        staged[sha] = new TrustedRecord
                        {
                            Sha256 = sha,
                            PackageId = rec.Value<string>("packageId") ?? "",
                            EventName = rec.Value<string>("eventName") ?? "",
                            FileName = rec.Value<string>("fileName") ?? "",
                            TrustedAtUtc = rec.Value<string>("trustedAtUtc") ?? ""
                        };
                    }
                }
                foreach (var kv in staged) _permanent[kv.Key] = kv.Value;
            }
            catch (Exception e)
            {
                _loadFailed = true;
                LastError = "信任记录读取失败（原文件已保留，未覆盖）：" + e.Message;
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

        internal void QueueIfNeeded(EventManifest manifest, bool usedByChart = true)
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
                UsedByChart = usedByChart,
                Assemblies = new List<string>(manifest.RuntimeAssemblies)
            });
            TrustPromptOverlay.EnsureVisible();
        }

        internal bool ApprovePermanently(PendingRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Sha256)) return false;
            bool hadPrev = _permanent.TryGetValue(req.Sha256, out var prevRec);
            _permanent[req.Sha256] = new TrustedRecord
            {
                Sha256 = req.Sha256,
                PackageId = req.PackageId ?? "",
                EventName = req.EventName ?? "",
                FileName = req.FileName ?? "",
                TrustedAtUtc = DateTime.UtcNow.ToString("O")
            };

            if (!Save())
            {
                // Roll back in-memory trust if persistence failed so UI never claims false permanence!
                if (hadPrev) _permanent[req.Sha256] = prevRec;
                else _permanent.Remove(req.Sha256);
                Plugin.Log($"trust persistence failed for '{req.EventName}'; rolled back in-memory approval");
                return false;
            }

            _sessionDenied.Remove(req.Sha256);
            _pending.RemoveAll(p => string.Equals(p.Sha256, req.Sha256, StringComparison.OrdinalIgnoreCase));
            Plugin.Log($"trusted native event '{req.EventName}' ({req.FileName}) sha256={req.Sha256}");
            return true;
        }

        internal void DenyForSession(PendingRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Sha256)) return;
            _sessionDenied.Add(req.Sha256);
            _pending.RemoveAll(p => string.Equals(p.Sha256, req.Sha256, StringComparison.OrdinalIgnoreCase));
            Plugin.Log($"kept native event '{req.EventName}' ({req.FileName}) in read-only placeholder mode");
        }

        internal bool Revoke(string sha256)
        {
            if (string.IsNullOrEmpty(sha256)) return false;
            if (!_permanent.TryGetValue(sha256, out var prev)) return false;
            _permanent.Remove(sha256);
            if (!Save())
            {
                _permanent[sha256] = prev;
                return false;
            }
            if (ChartPackages.Active.Any(p => string.Equals(p.Primary?.AssemblySha256, sha256, StringComparison.OrdinalIgnoreCase)))
                HasRevokedActiveWarning = true;
            return true;
        }

        internal bool Save()
        {
            if (_loadFailed)
            {
                LastError = "信任记录因加载错误处于只读保护态，未写入磁盘。";
                return false;
            }
            if (string.IsNullOrEmpty(_storePath)) return true;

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
                LastError = null;
                return true;
            }
            catch (Exception e)
            {
                LastError = "信任记录保存失败：" + e.Message;
                Plugin.Log("trust store save failed: " + e.Message);
                return false;
            }
            finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch { } }
        }
    }

    /// <summary>Non-destructive IMGUI dialog for first-time SHA-256 confirmation.</summary>
    internal sealed class TrustPromptOverlay : MonoBehaviour
    {
        private static TrustPromptOverlay _instance;
        private Rect _windowRect = new Rect(0, 0, 580, 330);
        private bool _positioned;
        private bool _pausedPlayMode;
        private bool _approvedAnyInBatch;

        internal static void EnsureVisible()
        {
            if (_instance != null) return;
            var go = new GameObject("PEV.TrustPromptOverlay");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<TrustPromptOverlay>();
        }

        internal static void ResetBatchState()
        {
            if (_instance != null) _instance._approvedAnyInBatch = false;
        }

        private void Update()
        {
            var gate = Plugin.Trust;
            bool hasPending = gate != null && gate.HasPending;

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

            bool hasUnsaved = Editor.EditorHostImpl.HasUnsavedChanges(ADOBase.editor);

            GUILayout.Space(6);
            GUILayout.Label($"检测到包含原生 C# 模块的新事件包（剩余 {gate.Pending.Count} 项）：");
            string usageTag = req.UsedByChart ? "当前谱面已使用" : "仅在目录中发现，当前谱面未使用";
            GUILayout.Label($"事件名称：{req.EventName}（{usageTag}）");
            GUILayout.Label($"文件名称：{req.FileName}  ({req.PackageId})");
            GUILayout.Label("SHA-256 指纹（覆盖 runtime/*.dll 全部字节）：");
            GUILayout.TextField(req.Sha256);
            if (req.Assemblies.Count > 0)
                GUILayout.Label("包含模块：" + string.Join(", ", req.Assemblies));

            GUILayout.Space(4);
            GUILayout.Label("提示：受信任的原生模块拥有与游戏进程同等的完整权限。同意后永久记住指纹；拒绝则保持只读占位。");
            if (hasUnsaved)
                GUILayout.Label("⚠ 当前编辑器存在未保存修改：重载会先保存当前谱面，不会丢弃未保存内容。");
            if (!string.IsNullOrEmpty(gate.LastError))
                GUILayout.Label("错误：" + gate.LastError);

            GUILayout.FlexibleSpace();

            GUILayout.BeginHorizontal();
            string approveLabel = hasUnsaved ? "保存并信任加载" : "信任并加载（不再询问）";
            if (GUILayout.Button(approveLabel, GUILayout.Height(30)))
            {
                if (gate.ApprovePermanently(req))
                {
                    _approvedAnyInBatch = true;
                    CompleteIfQueueEmpty(gate);
                }
            }
            GUILayout.Space(12);
            if (GUILayout.Button("拒绝（仅只读占位）", GUILayout.Height(30)))
            {
                gate.DenyForSession(req);
                CompleteIfQueueEmpty(gate);
            }
            GUILayout.EndHorizontal();

            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }

        private void CompleteIfQueueEmpty(TrustGate gate)
        {
            if (gate.HasPending) return;
            if (_approvedAnyInBatch)
            {
                _approvedAnyInBatch = false;
                _pausedPlayMode = false;
                ChartPackages.ReloadCurrentChartAfterTrustChange();
            }
        }
    }
}
