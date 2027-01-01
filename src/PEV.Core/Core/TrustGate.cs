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
            internal readonly List<string> Origins = new List<string>();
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
            HasRevokedActiveWarning = false;
            LastError = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                var root = JObject.Parse(File.ReadAllText(path), new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                });
                if ((root["schema"] != null && (root["schema"].Type != JTokenType.Integer || (int)root["schema"] != 2)) ||
                    !(root["trusted"] is JObject obj)) throw new FormatException("invalid trust store");
                var staged = new Dictionary<string, TrustedRecord>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in obj.Properties())
                {
                    string sha = prop.Name;
                    if (!(prop.Value is JObject rec) || !IsDigest(sha) || staged.ContainsKey(sha))
                        throw new FormatException("invalid or duplicate SHA-256");
                    staged[sha] = new TrustedRecord
                    {
                        Sha256 = sha,
                        PackageId = rec.Value<string>("packageId") ?? "",
                        EventName = rec.Value<string>("eventName") ?? "",
                        FileName = rec.Value<string>("fileName") ?? "",
                        TrustedAtUtc = rec.Value<string>("trustedAtUtc") ?? ""
                    };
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

        private static bool IsDigest(string sha) => sha?.Length == 64 && sha.All(Uri.IsHexDigit);
        internal bool IsTrusted(string sha256) => IsDigest(sha256) && _permanent.ContainsKey(sha256);

        internal bool IsDeniedForSession(string sha256) =>
            !string.IsNullOrEmpty(sha256) && _sessionDenied.Contains(sha256);

        internal void ClearPending() => _pending.Clear();

        internal void QueueIfNeeded(EventManifest manifest, bool usedByChart = true)
        {
            if (manifest == null || manifest.Tier == RuntimeTier.Script || !IsDigest(manifest.AssemblySha256) ||
                IsTrusted(manifest.AssemblySha256) || IsDeniedForSession(manifest.AssemblySha256)) return;
            var req = _pending.Find(p => string.Equals(p.Sha256, manifest.AssemblySha256, StringComparison.OrdinalIgnoreCase));
            string file = Path.GetFileName(manifest.SourcePath ?? "");
            if (req == null)
            {
                req = new PendingRequest
                {
                    Sha256 = manifest.AssemblySha256, PackageId = manifest.PackageId, EventName = manifest.DisplayName,
                    FileName = file, SourcePath = manifest.SourcePath, Assemblies = new List<string>(manifest.RuntimeAssemblies)
                };
                _pending.Add(req);
            }
            req.UsedByChart |= usedByChart;
            string origin = $"{manifest.PackageId} ({file})  {manifest.AssemblyPath} → {manifest.EntryType}";
            if (!req.Origins.Contains(origin)) req.Origins.Add(origin);
        }

        internal bool ApprovePermanently(PendingRequest req)
        {
            if (req == null || !IsDigest(req.Sha256) || !_pending.Contains(req))
            {
                LastError = "该授权请求已过期。";
                return false;
            }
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
            if (req == null || !_pending.Contains(req)) return;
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
            if (string.IsNullOrEmpty(_storePath))
            {
                LastError = "信任记录路径不可用。";
                return false;
            }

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
        private Rect _windowRect = new Rect(0, 0, 600, 420);
        private Vector2 _scroll;
        private bool _positioned, _approvedAnyInBatch;
        private scrController _pausedController;
        private ADOFAI.LevelData _pausedLevel;

        internal static void EnsureVisible()
        {
            if (_instance == null)
            {
                var go = new GameObject("PEV.TrustPromptOverlay");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TrustPromptOverlay>();
            }
            _instance.enabled = true;
        }

        internal static void ResetBatchState()
        {
            if (_instance == null) return;
            _instance._approvedAnyInBatch = false;
            _instance._scroll = Vector2.zero;
            _instance.enabled = false;
            _instance.ReleasePause();
        }

        private void ReleasePause()
        {
            var ctrl = _pausedController;
            var level = _pausedLevel;
            _pausedController = null;
            _pausedLevel = null;
            if (ctrl == null || !ReferenceEquals(ctrl, ADOBase.controller) || !ChartPackages.IsCurrent(level) ||
                !ReferenceEquals(scnGame.instance?.levelData, level) || ADOBase.editor != null || !ctrl.paused) return;
            try { ctrl.TogglePauseGame(); } catch { }
        }

        private void Update()
        {
            if (!Plugin.Trust.HasPending) { ResetBatchState(); return; }
            var ctrl = ADOBase.controller;
            if (ADOBase.editor != null || ctrl == null || !ctrl.gameworld || ctrl.paused) return;
            var level = scnGame.instance?.levelData;
            if (!ChartPackages.IsCurrent(level)) return;
            try
            {
                ctrl.TogglePauseGame();
                if (ctrl.paused) { _pausedController = ctrl; _pausedLevel = level; }
            }
            catch { }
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

            bool hasUnsaved = HostRuntimeGateway.Runtime.EditorHasUnsavedChanges(ADOBase.editor);

            GUILayout.Space(6);
            GUILayout.Label($"原生 DLL 授权（剩余 {gate.Pending.Count} 组） · " +
                (req.UsedByChart ? "当前谱面已引用" : "仅在目录中发现"));
            GUILayout.Label("批准后，任何包均可用这组 DLL 的任意入口，以游戏进程的完整权限运行。");
            GUILayout.Label("SHA-256 只标识 runtime 下的 DLL 集合，不验证作者、脚本及素材。");
            GUILayout.TextField(req.Sha256);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(140));
            GUILayout.Label("共用此指纹的包与入口：");
            foreach (var origin in req.Origins) GUILayout.Label(origin);
            GUILayout.Label("包含模块：" + string.Join(", ", req.Assemblies));
            GUILayout.EndScrollView();
            if (hasUnsaved)
                GUILayout.Label("信任后会先保存再重载；若保存失败，将保留当前编辑，授权仍然生效。");
            if (!string.IsNullOrEmpty(gate.LastError))
                GUILayout.Label("错误：" + gate.LastError);

            GUILayout.FlexibleSpace();

            GUILayout.BeginHorizontal();
            string approveLabel = hasUnsaved ? "永久信任并尝试保存重载" : "永久信任并加载";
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
            _scroll = Vector2.zero;
            if (gate.HasPending) return;
            bool reload = _approvedAnyInBatch;
            ResetBatchState();
            if (reload) ChartPackages.ReloadCurrentChartAfterTrustChange();
        }
    }
}
