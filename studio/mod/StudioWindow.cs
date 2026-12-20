using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ADOFAI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static UnityEngine.GUILayout;

namespace PEV.Studio
{
    internal sealed class StudioWindow : MonoBehaviour
    {
        internal string Directory;
        internal bool Visible;
        Worker worker;
        Task<JObject> pending;
        Action<JObject> receive;
        Palette ui;
        Inspector inspector;
        Graph graph;
        JObject graphDraft;
        bool propertiesEdited;
        bool Uncommitted => !create && (tab == 0 && inspector.Dirty || tab == 1 && graph.Dirty ||
            (tab == 2 || tab == 3) && draft != original || tab == 5 && propertiesEdited);
        JObject snapshot, catalog, selected;
        JArray names = new JArray();
        string root, id, output, installed, fingerprint, error, message = "准备就绪";
        string title = "我的事件", packageId = "studio.example", importPath = "", addId = "studio.extra";
        string file = "", draft = "", original = "", asset = "", target = "";
        int tab, preset;
        bool create = true;
        enum Confirmation { None, RemoveEvent, ConvertGraph }
        Confirmation confirm;
        bool Confirm(Confirmation action)
        {
            bool accepted = confirm == action;
            confirm = accepted ? Confirmation.None : action;
            return accepted;
        }
        Vector2 left, scroll, log;
        readonly string[] templates = { "pulse", "shake", "spectrum", "blank", "showcase" };
        readonly string[] labels = { "脉冲光晕", "镜头震动", "音频频谱", "空白事件", "全功能示范" };
        readonly string[] tabs = { "参数面板", "行为图", "源码与素材", "事件清单", "构建与试放", "基本属性" };
        string eventId, cn, en, category, version, slot;
        bool firstFloor, decoration;
        JObject Project => (JObject)snapshot?["project"];
        JObject Manifest => (JObject)Project?["manifest"];
        JObject CurrentGraph => (JObject)Project?["graphs"]?[id];
        string Name => (string)snapshot?["name"];
        string Revision => (string)snapshot?["revision"];
        JArray Events => Manifest["events"] is JArray events && events.Count > 0 ? events : new JArray(Manifest);

        void Update()
        {
            if (!Plugin.Editing) { Visible = false; return; }
            if (Input.GetKeyDown(KeyCode.F8)) Visible = !Visible;
            if (!Visible) { confirm = Confirmation.None; return; }
            if (pending != null && pending.IsCompleted) {
                var task = pending;
                pending = null;
                try { receive(task.GetAwaiter().GetResult()); }
                catch (Exception e) { Fail(e); }
            }
            if (worker == null && error == null) Refresh();
        }
        void OnDestroy() { worker?.Dispose(); ui?.Dispose(); }
        void Fail(Exception e) { error = e.GetBaseException().Message; message = "操作失败"; log = Vector2.zero; }
        void Ask(string op, object args, Action<JObject> callback)
        {
            if (pending != null) return;
            try {
                if (worker != null && worker.Exited) { worker.Dispose(); worker = null; }
                worker ??= new Worker(Directory);
                var request = args == null ? new JObject() : JObject.FromObject(args);
                request["op"] = op;
                if (request["name"] == null) request["name"] = Name;
                request["revision"] = Revision;
                pending = worker.Send(request);
                receive = callback;
                error = null;
            } catch (Exception e) { Fail(e); }
        }
        void Refresh() => Ask("list", null, data => {
            names = (JArray)data["names"];
            catalog = (JObject)data["catalog"];
            root = (string)data["root"];
            message = "工程列表已刷新";
        });
        void Open(string name) => Ask("open", new { name }, Accept);
        void Accept(JObject data)
        {
            if (Name != (string)data["name"]) { tab = 0; id = null; file = ""; }
            snapshot = data;
            output = fingerprint = installed = null;
            create = false;
            if (!names.Values<string>().Contains(Name)) names.Add(Name);
            SelectEvent(Events.OfType<JObject>().FirstOrDefault(e => (string)e["id"] == id) ?? (JObject)Events.First);
            message = "已载入   /   " + Name + "     " + (string)data["author"];
        }
        void SelectEvent(JObject evt)
        {
            selected = evt;
            id = (string)evt["id"];
            inspector = new Inspector();
            graph = new Graph();
            SetTab(tab);
        }
        void SetTab(int index)
        {
            tab = index;
            graphDraft = null;
            propertiesEdited = false;
            scroll = Vector2.zero;
            confirm = Confirmation.None;
            if (index == 5) {
                eventId = id;
                var names = selected["name"] as JObject;
                cn = names?["zh-CN"]?.ToString() ?? "";
                en = names?["en"]?.ToString() ?? (names == null ? selected["name"]?.ToString() : null) ?? "";
                category = selected["category"]?.ToString() ?? "Visual";
                slot = selected["preferredSlot"]?.ToString() ?? "";
                version = Manifest["version"]?.ToString() ?? "";
                firstFloor = selected["allowFirstFloor"]?.ToString() != "False";
                decoration = selected["kind"]?.ToString() == "decoration";
            }
            if (index == 3) original = draft = Manifest.ToString(Formatting.Indented);
            if (index == 2) {
                var sources = (JObject)Project["sources"];
                LoadSource(sources[file] != null ? file : sources.Properties().FirstOrDefault()?.Name ?? "");
            }
        }
        void LoadSource(string path)
        {
            file = path;
            original = draft = (string)Project["sources"][file] ?? "";
            scroll = Vector2.zero;
        }
        void Apply(JArray changes) => Ask("apply", new { changes }, Accept);
        void Change(object change) => Apply(new JArray(JObject.FromObject(change)));
        bool ActionButton(string label) => Button(label, ui.Primary);
        void Hint(string value) => Label(value, ui.Muted);
        void Heading(string value) => Label(value, ui.Kicker);
        string Field(string label, string value)
        {
            BeginHorizontal(); Label(label, Width(115));
            var next = TextField(value, ExpandWidth(true)); EndHorizontal();
            return next;
        }

        void OnGUI()
        {
            if (!Plugin.Active) return;
            ui ??= new Palette();
            float scale = Mathf.Min(Screen.width / 1080f, Screen.height / 680f, Mathf.Max(1f, Screen.height / 960f));
            var matrix = GUI.matrix;
            var skin = GUI.skin;
            var enabled = GUI.enabled;
            var depth = GUI.depth;
            try {
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
                GUI.depth = -300;
                GUI.skin = ui.Skin;
                float w = Screen.width / scale, h = Screen.height / scale;
                BeginArea(new Rect(0, 0, w, h), ui.Panel);
                BeginHorizontal();
                Label("PEV  /  Studio", ui.Title, Width(220));
                Heading("事件工坊     +     " + (create ? "新建工程" : id));
                FlexibleSpace();
                Hint("ADOFAI   /   编辑模式   ");
                if (Button("收起    F8", Width(104))) Visible = false;
                EndHorizontal();
                Space(9);
                GUI.enabled = pending == null && !Uncommitted;
                BeginHorizontal(ExpandHeight(true));
                Sidebar();
                GUI.enabled = pending == null;
                BeginVertical(ui.Card, ExpandWidth(true), ExpandHeight(true));
                if (create) Welcome(); else Editor();
                EndVertical();
                EndHorizontal();
                GUI.enabled = enabled;
                if (error != null) {
                    BeginHorizontal();
                    log = BeginScrollView(log, Height(68)); Label(error, ui.Alert); EndScrollView();
                    if (Button("关闭", Width(70))) error = null;
                    EndHorizontal();
                }
                BeginHorizontal();
                if (Uncommitted && pending == null) {
                    Heading("未保存   /   保存或放弃修改后可切换");
                    if (Button("放弃本页修改")) { SelectEvent(selected); GUIUtility.ExitGUI(); }
                } else Heading(pending != null ? "处理中 …" : message);
                FlexibleSpace();
                if (snapshot != null) Hint("REV   " + Revision.Substring(0, 10) + "     /     诊断  " + ((JArray)snapshot["diagnostics"]).Count);
                EndHorizontal();
                EndArea();
            } finally { GUI.enabled = enabled; GUI.skin = skin; GUI.matrix = matrix; GUI.depth = depth; }
        }

        void Sidebar()
        {
            BeginVertical(ui.Card, Width(216), ExpandHeight(true));
            if (ActionButton("＋   新建  /  导入")) { create = true; GUIUtility.ExitGUI(); }
            Space(10);
            BeginHorizontal(); Heading("01    工程"); FlexibleSpace();
            if (Button("刷新")) Refresh(); EndHorizontal();
            left = BeginScrollView(left);
            foreach (string name in names.Values<string>())
                if (Button((name == Name ? "•   " : "") + name)) Open(name);
            if (snapshot != null && !create) {
                Space(18); Heading("02    事件");
                foreach (JObject evt in Events) {
                    var key = (string)evt["id"];
                    if (Button(key, key == id ? ui.Primary : GUI.skin.button) && key != id) { SelectEvent(evt); GUIUtility.ExitGUI(); }
                }
                addId = TextField(addId);
                if (Button("添加空白事件")) Change(new { op = "addEvent", id = addId, template = "blank" });
                Space(12);
                if (Events.Count > 1 && Button(confirm == Confirmation.RemoveEvent ? "确认删除当前事件" : "删除事件")) {
                    if (Confirm(Confirmation.RemoveEvent)) Change(new { op = "removeEvent", id });
                }
            }
            EndScrollView();
            if (snapshot != null) {
                if (Button("重新载入   /   同步 MCP")) Open(Name);
                BeginHorizontal();
                var enabled = GUI.enabled;
                GUI.enabled = enabled && (bool)snapshot["undo"];
                if (Button("撤销")) Ask("undo", null, Accept);
                GUI.enabled = enabled && (bool)snapshot["redo"];
                if (Button("重做")) Ask("redo", null, Accept);
                GUI.enabled = enabled;
                EndHorizontal();
            }
            EndVertical();
        }

        void Welcome()
        {
            Space(14); Heading("01   /   CREATE     +     PEV  2");
            Label("从一个事件开始", ui.Title);
            Space(14);
            title = Field("工程名", title);
            packageId = Field("包 ID", packageId);
            Space(12);
            BeginHorizontal();
            for (int i = 0; i < labels.Length; i++)
                if (Button(labels[i], preset == i ? ui.Primary : GUI.skin.button, Height(56))) preset = i;
            EndHorizontal();
            Hint(new[] { "覆盖层、颜色与周期变化", "衰减曲线与相机偏移", "从游戏音频读取频谱", "从一张空白行为图开始", "参数、生命周期与原生接口   /   需要 .NET SDK 构建和 Core 信任" }[preset]);
            if (ActionButton("新建工程    →")) Ask("create", new { name = title, packageId, template = templates[preset] }, Accept);
            Space(26); Heading("02   /   IMPORT");
            importPath = Field(".event 绝对路径", importPath);
            if (Button("使用上方工程名导入副本")) Ask("import", new { name = title, path = importPath.Trim('"') }, Accept);
            FlexibleSpace(); Hint(root ?? "通过 Node.js 连接本地工程库");
        }

        void Editor()
        {
            var active = GUI.enabled;
            GUI.enabled = active && !Uncommitted;
            BeginHorizontal();
            for (int i = 0; i < tabs.Length; i++) {
                if (Button(tabs[i], tab == i ? ui.Primary : GUI.skin.button) && tab != i) { SetTab(i); GUIUtility.ExitGUI(); }
            }
            EndHorizontal(); Space(8);
            GUI.enabled = active;
            switch (tab) {
                case 0: inspector.Draw(selected, Apply); break;
                case 1:
                    if (CurrentGraph == null) { Hint("手写脚本或原生事件   /   请在源码页编辑，导入包不会反编译成图。"); break; }
                    graph.Draw(graphDraft ??= (JObject)CurrentGraph.DeepClone(), selected, catalog, value => Change(new { op = "graph", id, graph = value }));
                    break;
                case 2: Sources(); break;
                case 3: Code(true); break;
                case 4: BuildPanel(); break;
                case 5: Properties(); break;
            }
        }
        void Properties()
        {
            bool changed = GUI.changed;
            GUI.changed = false;
            Heading("PACKAGE     /     " + (Manifest["packageId"] ?? Manifest["id"]));
            version = Field("版本", version);
            Space(12); Heading("EVENT");
            eventId = Field("事件 ID", eventId);
            cn = Field("简体中文", cn);
            en = Field("English", en);
            category = Field("分类", category);
            slot = Field("首选槽位", slot);
            firstFloor = Toggle(firstFloor, "  允许首块地板");
            decoration = Toggle(decoration, "  装饰事件");
            propertiesEdited |= GUI.changed;
            GUI.changed |= changed;
            FlexibleSpace();
            if (!ActionButton("保存基本属性")) return;
            int? preferredSlot = null;
            if (slot.Trim() != "") {
                if (!int.TryParse(slot, out int n) || n < 1) { error = "首选槽位请填写正整数或留空"; return; }
                preferredSlot = n;
            }
            var name = selected["name"]?.DeepClone() as JObject ?? new JObject();
            foreach (var lang in new[] { "zh-CN", "en" }) {
                var text = (lang == "zh-CN" ? cn : en).Trim();
                if (text.Length == 0) name.Remove(lang); else name[lang] = text;
            }
            if (!name.HasValues || string.IsNullOrWhiteSpace(eventId)) { error = "请填写事件 ID 和至少一种语言的名称"; return; }
            var fields = new { id = eventId.Trim(), name, category, preferredSlot, allowFirstFloor = firstFloor,
                kind = decoration ? "decoration" : "action" };
            Apply(new JArray(JObject.FromObject(new { op = "package", fields = new { version } }),
                JObject.FromObject(new { op = "event", id, fields })));
        }

        void Sources()
        {
            var active = GUI.enabled;
            GUI.enabled = active && !Uncommitted;
            BeginHorizontal();
            BeginVertical(Width(203));
            Heading("FILES    /    包内容");
            files = BeginScrollView(files);
            if (CurrentGraph != null && Button("查看已保存的图脚本"))
                Ask("compile", new { id }, d => { file = ""; draft = original = (string)d["code"]; });
            foreach (var item in ((JObject)Project["sources"]).Properties())
                if (Button(item.Name)) LoadSource(item.Name);
            foreach (string path in Project["assets"].Values<string>()) {
                if (Button(path)) target = path;
            }
            EndScrollView();
            if (CurrentGraph != null && Button(confirm == Confirmation.ConvertGraph ? "确认转换并移除图" : "转换为手写脚本")) {
                if (Confirm(Confirmation.ConvertGraph)) Change(new { op = "graph", id, graph = (object)null });
            }
            EndVertical();
            BeginVertical(ExpandWidth(true));
            GUI.enabled = active;
            file = Field("源码相对路径", file);
            Code(false);
            EndVertical(); EndHorizontal();
            GUI.enabled = active && !Uncommitted;
            asset = Field("素材绝对路径", asset);
            target = Field("包内相对路径", target);
            BeginHorizontal();
            if (Button("添加素材")) Ask("asset", new { path = asset.Trim('"'), target }, Accept);
            if (Button("移除指定包内文件")) Change(new { op = "removeFile", path = target });
            GUI.enabled = active;
            EndHorizontal();
        }
        Vector2 files;
        void Code(bool manifest)
        {
            scroll = BeginScrollView(scroll, ExpandHeight(true));
            draft = TextArea(draft, ExpandHeight(true));
            EndScrollView();
            BeginHorizontal();
            Hint(draft == original ? "UTF-8" : "有未保存的编辑   /   切换前请保存");
            FlexibleSpace();
            if (ActionButton(manifest ? "保存清单" : "保存源码")) {
                try {
                    if (manifest) {
                        using var r = new JsonTextReader(new StringReader(draft)) { DateParseHandling = DateParseHandling.None };
                        var value = JObject.Load(r, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                        if (r.Read()) throw new FormatException("清单末尾存在多余内容");
                        Change(new { op = "manifest", manifest = value });
                    } else Change(new { op = "source", path = file, text = draft });
                } catch (Exception e) { Fail(e); }
            }
            EndHorizontal();
        }

        void BuildPanel()
        {
            Heading("01   /   当前修订");
            Label(Name, ui.Title);
            var diagnostics = (JArray)snapshot["diagnostics"];
            scroll = BeginScrollView(scroll, ExpandHeight(true));
            if (diagnostics.Count == 0) Hint("清单和行为图检查通过");
            foreach (var item in diagnostics)
                Label((string)item["path"] + "   /   " + (string)item["message"], ui.Alert);
            EndScrollView();
            Heading("02   /   构建 .event");
            BeginHorizontal();
            if (ActionButton("打包现有文件")) Build(false);
            if (Button("编译 C# 并打包")) Build(true);
            EndHorizontal();
            if (output == null) { Hint("含原生源码的新工程需要先编译 C#。构建只读取已保存的修订。"); return; }
            TextField(output);
            Hint("SHA-256   /   " + fingerprint);
            Space(12); Heading("03   /   当前谱面");
            Label("安装将写入谱面目录并重开已保存的谱面，游戏撤销历史会清空。请先保存。", ui.Alert);
            Hint("加载后，选择目标地板并插入事件，按 F8 收起后原生试放。");
            BeginHorizontal();
            try {
                if (Button("安装到当前谱面")) {
                    installed = Playtest.Install(output, id, fingerprint);
                    error = null;
                }
                if (ActionButton("插入至所选地板")) {
                    installed = Playtest.Insert(id, fingerprint);
                    error = null;
                }
            } catch (Exception e) { Fail(e); }
            EndHorizontal();
            if (installed != null) Label(installed);
        }
        void Build(bool native) => Ask("build", new { native }, result => {
            output = (string)result["output"];
            fingerprint = (string)result["contentSha256V1"];
            installed = null;
            message = "构建成功";
        });
    }
}
