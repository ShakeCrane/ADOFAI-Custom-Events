using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using ADOFAI;
using UnityModManagerNet;

namespace PEV.Studio
{
    // Both entry points are explicit editor actions on the Unity thread.
    internal static class Playtest
    {
        const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static;

        // Resolve members only on the running UMM host. Never load another copy of Core.
        static Type Core(string name)
        {
            var mod = UnityModManager.FindMod("PEV.Core");
            if (mod?.Active != true || mod.Assembly == null)
                throw new InvalidOperationException("请启用 PEV.Core 2.1.0 并重新打开谱面。");
            return mod.Assembly.GetType("PEV." + name) ?? throw Missing(name);
        }

        static InvalidOperationException Missing(string name) =>
            new InvalidOperationException("PEV.Core 与工坊版本不兼容，缺少：" + name);

        static object Read(object target, string name)
        {
            var type = target as Type ?? target.GetType();
            var instance = target is Type ? null : target;
            var field = type.GetField(name, Members);
            if (field != null) return field.GetValue(instance);
            var property = type.GetProperty(name, Members) ?? throw Missing(type.Name + "." + name);
            return property.GetValue(instance);
        }

        static object Call(object target, string name, params object[] args)
        {
            var type = target as Type ?? target.GetType();
            var method = type.GetMethod(name, Members) ?? throw Missing(type.Name + "." + name);
            try { return method.Invoke(target is Type ? null : target, args); }
            catch (TargetInvocationException e) {
                throw new InvalidOperationException("PEV.Core 调用失败：" + e.GetBaseException().Message, e);
            }
        }

        static bool SamePath(string a, string b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        static scnEditor CurrentEditor(string eventId)
        {
            if (string.IsNullOrWhiteSpace(eventId)) throw new ArgumentException("请先选择事件 ID。");
            if (!(bool)Read(Core("Core.ResourceScopeRegistry"), "IsMainThread"))
                throw new InvalidOperationException("请在游戏主线程中操作。");
            var editor = ADOBase.editor;
            var game = scnGame.instance;
            if (editor == null || game == null || !ReferenceEquals(editor.customLevel, game) ||
                !editor.initialized || editor.isLoading || editor.changingState != 0 ||
                ADOBase.controller == null || editor.playMode)
                throw new InvalidOperationException("请先打开谱面并停止播放，等待编辑器就绪。");

            var level = editor.levelData;
            if (level == null || !(bool)Call(Core("Loading.ChartPackages"), "CanSave", level) ||
                !ReferenceEquals(Read(Core("Storage.LevelStorage"), "Current"), level))
                throw new InvalidOperationException("PEV.Core 尚未就绪，请重新打开当前谱面。");
            var state = Call(Core("Storage.ChartDependencies"), "Get", level);
            if (Read(state, "Error") != null || Read(state, "WriteBlockReason") != null)
                throw new InvalidOperationException("谱面依赖异常或只读，请先查看 PEV.Core 报告。");
            return editor;
        }

        static object Registered(string eventId)
        {
            object[] args = { eventId, null };
            if (!(bool)Call(Core("Registry.EventRegistry"), "TryGetById", args) ||
                (bool)Read(args[1], "IsPlaceholder")) return null;
            return args[1];
        }

        static bool Trusted(object package) => Read(package, "Tier").ToString() == "Script" ||
            (bool)Call(Read(Core("Core.Plugin"), "Trust"), "IsTrusted", Read(package, "AssemblySha256"));

        static string SavedChart(scnEditor editor)
        {
            var charts = Core("Loading.ChartPackages");
            string path = editor.customLevel.levelPath;
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !File.Exists(path) ||
                !path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase) ||
                !SamePath(path, (string)Read(Read(charts, "_current"), "Path")) ||
                !SamePath(Path.GetDirectoryName(path), (string)Read(charts, "CurrentChartDirectory")))
                throw new InvalidOperationException("请先保存或打开本地 .adofai 测试谱。");
            // OpenLevel(string) skips the game's unsaved-changes prompt and resets undo.
            if (Call(charts, "Dirty", editor) is not false || (bool)Read(editor, "stallFileDialog"))
                throw new InvalidOperationException("刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。");
            Call(Core("Loading.PackageFiles"), "RejectLink", path);
            return Path.GetFullPath(path);
        }

        static IList CheckReport(object report)
        {
            var errors = (IList)Read(report, "Errors");
            if (errors.Count != 0) throw new InvalidDataException("事件包校验失败：" + errors[0]);
            return (IList)Read(report, "Packages");
        }

        static object CheckPackage(string path, string eventId)
        {
            var loader = Core("Loading.EventLoader");
            var report = Activator.CreateInstance(Core("Loading.LoadReport"));
            Call(loader, "AddFromPath", path, report);
            var package = CheckReport(report).Cast<object>().Single();
            if (!((IList)Read(package, "Events")).Cast<object>().Any(m => (string)Read(m, "Id") == eventId))
                throw new InvalidDataException($"此构建不含事件 {eventId}，请重新构建。");
            if (Call(loader, "MissingCapability", package, true) is string feature)
                throw new InvalidDataException("当前 PEV.Core 缺少必要能力：" + feature);
            return package;
        }

        // A successful save need not update the dependency table of the open LevelData.
        // Check the actual file OpenLevel will consume; never change a chart's pins.
        static void CheckLock(string path, object package)
        {
            var root = GDMiniJSON.Json.Deserialize(File.ReadAllText(path)) as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException("无法读取已保存的谱面。");
            var state = Call(Core("Storage.ChartDependencies"), "Read", root);
            if (Read(state, "Error") != null) throw new InvalidDataException("谱面依赖声明无效，请检查谱面。");
            var entry = Call(state, "Find", Read(package, "PackageId"));
            if (!(bool)Call(Core("Loading.PackageSelection"), "Matches", package, entry))
                throw new InvalidOperationException("此谱面已锁定其他版本。请换用独立测试谱，或移除旧包的测试事件并保存后重试。");
        }

        // Only this session's own unmodified copies may be replaced. A filename, even
        // one starting with PEV.Studio, is never evidence that we own a user's file.
        static readonly Dictionary<string, (string Chart, string Source, string Hash)> Copies =
            new Dictionary<string, (string, string, string)>(StringComparer.OrdinalIgnoreCase);

        static string Digest(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        static string Content(object package) => (string)Read(package, "ContentSha256V1");

        static string Destination(string chart, string source, object package, out bool reuse)
        {
            string dir = Path.GetDirectoryName(chart);
            var report = Call(Core("Loading.EventLoader"), "ScanChartDirectory", dir);
            string target = null;
            reuse = false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var markers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in (IList)Read(package, "Events")) {
                ids.Add((string)Read(item, "Id"));
                if ((bool)Read(item, "DecorationBacked") && !markers.Add((string)Read(item, "DecorationMarker")))
                    throw new InvalidDataException("包内装饰标识重复。");
            }
            foreach (var other in CheckReport(report)) {
                string file = (string)Read(other, "SourcePath");
                if ((string)Read(other, "PackageId") == (string)Read(package, "PackageId")) {
                    if (target != null) throw new InvalidDataException("谱面目录中存在多个同 ID 的包。");
                    target = file;
                    reuse = Content(other) == Content(package);
                    if (!reuse && (!Copies.TryGetValue(file, out var copy) || !SamePath(chart, copy.Chart) ||
                        !SamePath(source, copy.Source) || SamePath(source, file) || Digest(file) != copy.Hash))
                        throw new InvalidOperationException($"同 ID 的包已存在，未覆盖 {Path.GetFileName(file)}。请使用独立测试目录。");
                    continue;
                }
                foreach (var item in (IList)Read(other, "Events"))
                    if (ids.Contains((string)Read(item, "Id")) || (bool)Read(item, "DecorationBacked") &&
                        markers.Contains((string)Read(item, "DecorationMarker")))
                        throw new InvalidDataException("事件 ID 或装饰标识与已有包冲突：" + Path.GetFileName(file));
            }
            return target;
        }

        internal static string Install(string packagePath, string eventId) => InstallBuild(packagePath, eventId, null);

        // The build window can additionally pin both actions to the exact output it displayed.
        internal static string Install(string packagePath, string eventId, string fingerprint) =>
            InstallBuild(packagePath, eventId, fingerprint ?? throw new InvalidOperationException("请先重新构建事件包。"));

        static string InstallBuild(string packagePath, string eventId, string fingerprint)
        {
            var editor = CurrentEditor(eventId);
            string chart = SavedChart(editor);
            if (string.IsNullOrWhiteSpace(packagePath) || !Path.IsPathRooted(packagePath) ||
                !packagePath.EndsWith(".event", StringComparison.OrdinalIgnoreCase) || !File.Exists(packagePath))
                throw new FileNotFoundException("请选择已构建的 .event 文件。");
            string source = Path.GetFullPath(packagePath);
            string dir = Path.GetDirectoryName(chart);
            var files = Core("Loading.PackageFiles");
            Call(files, "CheckDirectory", dir);
            Call(files, "CheckDirectory", Path.GetDirectoryName(source));
            Call(files, "RejectLink", source);

            // Validate exactly the bytes to publish. Never extract anything or expose
            // an incomplete .event to the game's top-level directory scan.
            string temp = Path.Combine(dir, ".pev-studio-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool staged = false;
            try {
                using (var input = File.OpenRead(source)) {
                    if (input.Length > 128L * 1024 * 1024) throw new InvalidDataException("事件包超过 128 MiB。");
                    using var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    staged = true;
                    input.CopyTo(output);
                }
                var package = CheckPackage(temp, eventId);
                if (fingerprint != null && Content(package) != fingerprint)
                    throw new InvalidOperationException("构建文件已被替换，请同步工程并重新构建。");
                if (!Trusted(package) && (bool)Call(Read(Core("Core.Plugin"), "Trust"), "IsDeniedForSession", Read(package, "AssemblySha256")))
                    throw new InvalidOperationException("此原生包在本次游戏中已被拒绝，未安装。");
                CheckLock(chart, package);
                string target = Destination(chart, source, package, out bool reuse);
                if (reuse) return Reload(editor, chart, eventId, package);

                string backup = target == null ? null : temp + ".bak";
                string hash = Digest(temp);
                if (target == null) {
                    target = Path.Combine(dir, "PEV.Studio-" + Guid.NewGuid().ToString("N") + ".event");
                    File.Move(temp, target);
                } else File.Replace(temp, target, backup);
                staged = false;
                string status;
                try {
                    status = Reload(editor, chart, eventId, package);
                } catch (Exception e) {
                    if (Digest(target) != hash) throw new IOException("测试文件已被外部修改，未回退。请检查：" + target);
                    if (backup == null) File.Delete(target);
                    else File.Replace(backup, target, null);
                    throw new InvalidOperationException(e.Message + " 已回退测试文件，请手动重开谱面。", e);
                }
                Copies[target] = (chart, source, hash);
                if (backup != null) File.Delete(backup);
                return status;
            } finally {
                if (staged) File.Delete(temp);
            }
        }

        static string Reload(scnEditor editor, string chart, string eventId, object package)
        {
            var oldLevel = editor.levelData;
            editor.OpenLevel(chart);
            // On this host the LoadLevel/Activate step precedes the coroutine's first
            // yield for a supplied path. Game errors may be swallowed by OpenLevelCo.
            if (!ReferenceEquals(ADOBase.editor, editor) || ReferenceEquals(editor.levelData, oldLevel) ||
                !SamePath(editor.customLevel.levelPath, chart) ||
                !(bool)Call(Core("Loading.ChartPackages"), "IsCurrent", editor.levelData))
                throw new InvalidOperationException("未能重开测试谱，请检查游戏的加载提示。");

            var manifest = Registered(eventId);
            if (manifest != null && Trusted(manifest) &&
                Call(Core("Loading.EventLoader"), "SnapshotOf", manifest) is object snapshot &&
                Content(snapshot) == Content(package))
                return $"已刷新 {eventId}。请选中一块地板，再点击插入。";
            if (!Trusted(package)) {
                var trust = Read(Core("Core.Plugin"), "Trust");
                var hash = Read(package, "AssemblySha256");
                if (((IEnumerable)Read(trust, "Pending")).Cast<object>().Any(p => Equals(Read(p, "Sha256"), hash)))
                    return "已放入测试包，尚未加载。请按 F8 收起工坊，在 PEV.Core 中自行决定是否信任原生 DLL。";
                if ((bool)Call(trust, "IsDeniedForSession", hash))
                    return "此原生包在本次游戏中已被拒绝，无法插入。";
            }
            throw new InvalidOperationException("PEV.Core 未注册此构建，请检查依赖与加载报告。更换已加载的同名 DLL 需重启游戏。");
        }

        internal static string Insert(string eventId) => InsertBuild(eventId, null);

        internal static string Insert(string eventId, string fingerprint) =>
            InsertBuild(eventId, fingerprint ?? throw new InvalidOperationException("请先重新构建事件包。"));

        static string InsertBuild(string eventId, string fingerprint)
        {
            var editor = CurrentEditor(eventId);
            if (editor.selectedFloors?.Count != 1 || editor.selectedFloors[0] == null)
                throw new InvalidOperationException("请只选中一块地板，再添加事件。");
            var selected = editor.selectedFloors[0];
            int floor = selected.seqID;
            var manifest = Registered(eventId);
            if (manifest == null || !Trusted(manifest))
                throw new InvalidOperationException($"{eventId} 尚未加载或未获信任。请检查 PEV.Core 提示。");
            var snapshot = Call(Core("Loading.EventLoader"), "SnapshotOf", manifest);
            if (snapshot == null || fingerprint != null && Content(snapshot) != fingerprint)
                throw new InvalidOperationException("当前谱面加载的版本与构建不符，请先安装对应版本。");

            var host = Core("Editor.EditorHostImpl");
            if (!(bool)Call(host, "CanPlace", editor, manifest, floor) || !ReferenceEquals(editor.floors[floor], selected))
                throw new InvalidOperationException("此事件不能放在当前地板，请选择其他地板。");
            // The host owns defaults, decoration carriers, UID allocation, preview and undo.
            if (Call(Read(host, "Instance"), "CreateInstance", eventId, floor, null) == null)
                throw new InvalidOperationException("PEV.Core 未能添加事件，请检查事件参数和日志。");
            return $"已在地板 {floor} 添加 {eventId}，可撤销。";
        }
    }
}
