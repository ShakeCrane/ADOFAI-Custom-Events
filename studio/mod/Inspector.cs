using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PEV.Studio
{
    internal sealed class Inspector
    {
        // Key is the name used by references, independent of partially typed text.
        sealed class Item
        {
            public readonly JObject Original;
            public JObject Data;
            public string Key;
            public Item(JObject data, bool added = false)
            {
                Original = added ? null : data;
                Data = (JObject)data.DeepClone();
                Key = Text(data["name"]);
            }
        }

        enum Page { Value, Rules, Json }
        enum Confirm { None, Delete, Reset }
        static readonly string[] Types = { "Float", "Int", "Rating", "Bool", "String", "LongString", "File", "Color",
            "Vector2", "FloatPair", "Tile", "Choice", "Enum:Ease", "Note" };
        static readonly string[] TypeNames = { "小数", "整数", "评分", "开关", "短文本", "长文本", "文件", "颜色",
            "二维向量", "数值对", "地板", "选项", "枚举", "说明" };
        static readonly string[] Rules = { "showIf", "hideIf" };
        static readonly string[] Tiles = { "Start", "ThisTile", "End" };
        static readonly string[] Locales = { "zh-CN", "en", "zh-TW", "ja", "ko" };
        static readonly string[] Languages = { "简中", "英文", "繁中", "日文", "韩文" };
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        readonly List<Item> items = new List<Item>();
        readonly JArray operations = new JArray();
        JObject source;
        Item current;
        Page page;
        Confirm confirm;
        int locale;
        string id, search = "", picker, json, error;
        bool dirty;
        internal bool Dirty => dirty;
        Vector2 listScroll, formScroll;
        float contentHeight;

        static string Text(JToken v) => v is JValue scalar ? Convert.ToString(scalar.Value, Invariant) ?? "" : "";
        static string Name(JObject p) => Text(p["name"]);
        static string TypeOf(JObject p) => Text(p["type"]).Trim();
        static bool Numeric(string t) => t == "Float" || t == "Int" || t == "Rating";
        static int Order(JObject p) => int.TryParse(Text(p["order"]), NumberStyles.Integer, Invariant, out int n) ? n : int.MaxValue;
        static string OptionKey(JToken v) => v is JObject o ? Text(o["value"]).Trim() : Text(v);
        bool Decoration => string.Equals(Text(source["kind"]), "decoration", StringComparison.OrdinalIgnoreCase);

        void Load(JObject evt)
        {
            source = evt;
            id = Text(evt["id"]);
            items.Clear();
            operations.Clear();
            if (evt["params"] is JArray list)
                foreach (var p in list.OfType<JObject>().OrderBy(Order)) items.Add(new Item(p));
            search = "";
            listScroll = Vector2.zero;
            reveal = false;
            Select(items.FirstOrDefault());
            dirty = false;
        }

        void Select(Item item, Page tab = Page.Value)
        {
            current = item;
            page = tab;
            picker = error = null;
            confirm = Confirm.None;
            json = tab == Page.Json ? item.Data.ToString(Formatting.Indented) : null;
            formScroll = Vector2.zero;
            contentHeight = 0;
        }

        void Edited()
        {
            dirty = true;
            error = null;
            confirm = Confirm.None;
        }

        void Move(int delta)
        {
            int i = items.IndexOf(current);
            items.RemoveAt(i);
            items.Insert(i + delta, current);
            for (int k = 0; k < items.Count; k++) items[k].Data["order"] = k;
            Edited();
        }

        void Add(bool copy)
        {
            if (!FinishEdit()) return;
            string root = copy ? current.Key + "Copy" : "param";
            string name = root;
            for (int i = 2; items.Any(p => p.Key == name); i++) name = root + i;
            var data = copy ? (JObject)current.Data.DeepClone() : new JObject { ["type"] = "Float", ["default"] = 0 };
            data["name"] = name;
            data.Remove("order");
            var item = new Item(data, true);
            items.Add(item);
            search = "";
            Select(item);
            reveal = true;
            Edited();
        }

        // Replay renames in editing order before replacements: commands.ts also
        // migrates graph nodes. A single event.params patch would bypass that.
        void Retarget(string before, string after)
        {
            if (current.Original != null)
                operations.Add(after == null
                    ? new JObject { ["op"] = "removeParameter", ["id"] = id, ["name"] = before }
                    : Parameter(before, new JObject { ["name"] = after }, false));
            foreach (var item in items)
                foreach (var key in Rules) {
                    if (!(item.Data[key] is JArray pairs) || pairs.Count == 0 || pairs.Count % 2 != 0) continue;
                    for (int i = pairs.Count - 2; i >= 0; i -= 2) {
                        if (Text(pairs[i]) != before) continue;
                        if (after != null) pairs[i] = after;
                        else { pairs.RemoveAt(i + 1); pairs.RemoveAt(i); }
                    }
                    if (pairs.Count == 0) item.Data.Remove(key);
                }
        }

        void Delete()
        {
            int index = items.IndexOf(current);
            items.RemoveAt(index);
            Retarget(current.Key, null);
            search = "";
            Select(items.Count == 0 ? null : items[Math.Min(index, items.Count - 1)]);
            reveal = true;
            Edited();
        }

        JObject Parameter(string name, JObject fields, bool replace) => new JObject {
            ["op"] = "parameter", ["id"] = id, ["name"] = name, ["fields"] = fields.DeepClone(), ["replace"] = replace
        };

        JArray Changes()
        {
            var changes = (JArray)operations.DeepClone();
            foreach (var item in items)
                if (!JToken.DeepEquals(item.Data, item.Original)) changes.Add(Parameter(item.Key, item.Data, true));
            return changes;
        }

        static JObject Parse(string raw)
        {
            using var reader = new JsonTextReader(new StringReader(raw)) { DateParseHandling = DateParseHandling.None };
            var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new JsonException("只允许一个参数对象。");
            return result;
        }

        // Keep the field text (including '-', '1.' and incomplete exponents) until
        // leaving the form. Untouched numbers retain their original JSON precision.
        static JToken Number(JToken value, bool integer, string label)
        {
            string s = Text(value);
            if (integer) {
                if (!int.TryParse(s, NumberStyles.Integer, Invariant, out int n))
                    throw new FormatException(label + "需要 32 位整数。");
                return new JValue(n);
            }
            if (!double.TryParse(s, NumberStyles.Float, Invariant, out double f) || double.IsNaN(f) || Math.Abs(f) > float.MaxValue)
                throw new FormatException(label + "需要有限数值，小数请使用点号。");
            return value.Type == JTokenType.String ? new JValue(f) : value;
        }

        static void Numbers(JObject p)
        {
            string type = TypeOf(p);
            if (p["order"] is JToken order && order.Type != JTokenType.Null) p["order"] = Number(order, true, "排序值");
            if (Numeric(type)) {
                foreach (string key in new[] { "default", "min", "max" })
                    if (p[key] is JToken n && n.Type != JTokenType.Null)
                        p[key] = Number(n, type == "Int", key == "default" ? "默认值" : key == "min" ? "最小值" : "最大值");
            } else if ((type == "Vector2" || type == "FloatPair" || type == "Tile") && p["default"] is JArray pair && pair.Count == 2) {
                pair[0] = Number(pair[0], type == "Tile", "第一项");
                if (type != "Tile") pair[1] = Number(pair[1], false, "第二项");
            }
        }

        bool FinishEdit()
        {
            if (current == null) return true;
            try {
                var p = page == Page.Json ? Parse(json) : (JObject)current.Data.DeepClone();
                if (p["name"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace(Name(p)))
                    throw new FormatException("请填写参数名。");
                var name = Name(p).Trim();
                if (items.Any(k => k != current && k.Key.Trim() == name)) throw new FormatException("参数名已存在，请换一个名称。");
                if (p["type"]?.Type != JTokenType.String || TypeOf(p) == "") throw new FormatException("请指定参数类型。");
                Numbers(p);
                if (Name(p) != current.Key) p["name"] = name;
                current.Data = p;
                if (current.Key != Name(p)) {
                    Retarget(current.Key, Name(p));
                    current.Key = Name(p);
                }
                if (page == Page.Json) json = p.ToString(Formatting.Indented);
                // Grouped packages reuse order values. OrderBy is stable for ties.
                var sorted = items.OrderBy(k => Order(k.Data)).ToList();
                items.Clear();
                items.AddRange(sorted);
                error = null;
                return true;
            } catch (JsonException ex) { error = JsonError(ex); }
            catch (FormatException ex) { error = ex.Message; }
            return false;
        }

        static string JsonError(JsonException ex) => ex is JsonReaderException e
            ? $"JSON 第 {e.LineNumber} 行，第 {e.LinePosition} 列有误。请检查括号、引号和重复字段。"
            : ex.Message;

        static readonly Regex ChoiceId = new Regex(@"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z");
        static readonly Regex Hex = new Regex(@"\A#?[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?\z");
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "eventType", "floor", "active", "visible", "locked", "selectTarget"
        };
        static readonly string[] NativeKeys = { "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale",
            "lockScale", "tile", "color", "opacity", "depth", "parallax", "parallaxOffset", "tag", "hitbox", "hitboxEventTag",
            "failHitboxType", "failHitboxScale", "failHitboxOffset", "failHitboxRotation" };

        string Check(JObject p)
        {
            string name = Name(p).Trim(), type = TypeOf(p);
            if (p["name"]?.Type != JTokenType.String || name == "") return "请填写参数名。";
            if (p["type"]?.Type != JTokenType.String || type == "") return "请指定参数类型。";
            if (Reserved.Contains(name) || name.StartsWith("__pev", StringComparison.OrdinalIgnoreCase) || name.Any(char.IsControl) ||
                Decoration && (name.ToLowerInvariant() == "maskingtarget" || name.ToLowerInvariant() == "decorationimage"))
                return "名称含控制字符或由游戏保留，请改名。";
            if (name == "tag" && type != "String") return "tag 必须使用 String。";
            if (!Decoration && name == "angleOffset" && type != "Float") return "angleOffset 必须使用 Float。";
            if (type == "Enum:") return "请填写枚举类型，例如 Ease。";
            var value = p["default"];
            if (Numeric(type)) {
                double? Scalar(JToken t) => t?.Type == JTokenType.Integer || t?.Type == JTokenType.Float ? (double?)t : null;
                double? min = Scalar(p["min"]), max = Scalar(p["max"]), n = Scalar(value);
                if (min > max) return "最小值不能大于最大值。";
                if (n < min || n > max) return "默认值超出范围，请调整默认值或上下限。";
            }
            if (type == "Choice") {
                if (!(p["options"] is JArray options) || options.Count == 0 || options.Count > 64) return "需要 1 至 64 个选项。";
                var keys = new HashSet<string>();
                foreach (var option in options) {
                    string key = OptionKey(option);
                    if (key == "value__" || !ChoiceId.IsMatch(key)) return "选项键需以字母或下划线开头，仅限英文、数字和下划线，最多 64 位，不能为 value__。";
                    if (!keys.Add(key)) return "选项键重复：" + key;
                }
                if (value?.Type != JTokenType.String || !keys.Contains(Text(value))) return "请指定默认选项。";
            }
            if (value == null || value.Type == JTokenType.Null) return null;
            if (type == "Color" && (value.Type != JTokenType.String || !Hex.IsMatch(Text(value)))) return "颜色须为 6 或 8 位十六进制数。";
            if ((type == "String" || type == "LongString" || type == "File") && value.Type != JTokenType.String) return "默认值需要字符串。";
            if (type == "Bool" && value.Type != JTokenType.Boolean) return "请将开关设为 true 或 false。";
            if (type == "Vector2" || type == "FloatPair" || type == "Tile") {
                if (!(value is JArray pair) || pair.Count != 2) return "默认值需要两项。";
                if (type == "Tile" && !Tiles.Contains(Text(pair[1]), StringComparer.OrdinalIgnoreCase)) return "请选择地板参照点。";
            }
            return null;
        }

        Item Find(string name) => items.FirstOrDefault(i => i.Key == name);

        string CheckRules(JObject p)
        {
            foreach (var rule in Rules) {
                if (p[rule] == null) continue;
                if (!(p[rule] is JArray pairs) || pairs.Count % 2 != 0) return rule + " 需要成对的参数名和比较值。";
                for (int i = 0; i < pairs.Count; i += 2) {
                    string key = Text(pairs[i]), expected = Text(pairs[i + 1]);
                    var target = Find(key);
                    if (target == null && !(Decoration && NativeKeys.Contains(key))) return "找不到条件参数：" + key;
                    if (!(pairs[i + 1] is JValue v) || v.Value == null) return "请填写比较值。";
                    if (target == null) continue;
                    var type = TypeOf(target.Data);
                    if (type == "Bool" && !bool.TryParse(expected, out _)) return key + " 只能与 true 或 false 比较。";
                    if (type == "Choice" && target.Data["options"] is JArray options &&
                        !options.Any(o => string.Equals(OptionKey(o), expected, StringComparison.OrdinalIgnoreCase)))
                        return key + " 中没有选项「" + expected + "」。";
                }
            }
            return null;
        }

        void Save(Action<JArray> save)
        {
            if (!FinishEdit()) return;
            foreach (var item in items) {
                var problem = Check(item.Data);
                bool rules = problem == null;
                if (rules) problem = CheckRules(item.Data);
                if (problem == null) continue;
                search = "";
                Select(item, rules ? Page.Rules : Page.Value);
                reveal = true;
                error = item.Key + "  /  " + problem;
                return;
            }
            var changes = Changes();
            if (changes.Count == 0) { dirty = false; return; }
            // StudioWindow replaces the inspector on success. Keep the draft if
            // the asynchronous save fails so it can be corrected and retried.
            save(changes);
        }

        static readonly Color Ink = new Color32(17, 38, 33, 255), Lime = new Color32(217, 240, 106, 255),
            Paper = new Color32(242, 244, 228, 255), Muted = new Color32(164, 192, 179, 255),
            Peach = new Color32(255, 167, 120, 255), Raised = new Color32(43, 78, 68, 255),
            Hover = new Color32(57, 98, 83, 255), Selected = new Color32(48, 81, 55, 255);
        GUISkin skin;
        GUIStyle normal, quiet, strong, warning, button, primary, disabled, input, area;
        float y, width;
        bool reveal;

        void Styles()
        {
            if (skin == GUI.skin) return;
            skin = GUI.skin;
            GUIStyle Label(Color color, int size, bool bold = false) {
                var s = new GUIStyle(skin.label) {
                    richText = false, padding = new RectOffset(), wordWrap = false, clipping = TextClipping.Clip,
                    alignment = TextAnchor.MiddleLeft, fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal
                };
                s.normal.textColor = s.hover.textColor = color;
                return s;
            }
            normal = Label(Paper, 14);
            quiet = Label(Muted, 13);
            strong = Label(Lime, 14, true);
            warning = Label(Peach, 13);
            warning.wordWrap = true;
            button = Label(Paper, 14);
            disabled = Label(Muted, 14);
            primary = Label(Ink, 14, true);
            button.alignment = primary.alignment = disabled.alignment = TextAnchor.MiddleCenter;
            input = new GUIStyle(skin.textField) { richText = false, alignment = TextAnchor.MiddleLeft };
            area = new GUIStyle(skin.textArea) { richText = false, wordWrap = true, alignment = TextAnchor.UpperLeft };
        }

        static void Fill(Rect rect, Color color)
        {
            if (Event.current.type == EventType.Repaint)
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, 0);
        }

        static Rect Take(ref Rect row, float w, float gap = 6)
        {
            var result = new Rect(row.x, row.y, w, row.height);
            row.xMin += w + gap;
            return result;
        }

        Rect Line(float height = 32)
        {
            var row = new Rect(0, y, width, height);
            y += height + 6;
            return row;
        }

        bool Button(Rect rect, string title, bool active = false, bool enabled = true)
        {
            bool hot = GUI.enabled && enabled && rect.Contains(Event.current.mousePosition);
            Fill(rect, !enabled ? Ink : active ? Lime : hot ? Hover : Raised);
            if (GUI.Button(rect, GUIContent.none, GUIStyle.none) && enabled) {
                GUI.FocusControl(null);
                return true;
            }
            GUI.Label(rect, title, enabled ? (active ? primary : button) : disabled);
            return false;
        }

        bool Edit(Rect rect, string before, out string value, bool multi = false)
        {
            value = multi ? GUI.TextArea(rect, before, area) : GUI.TextField(rect, before, input);
            if (before == value) return false;
            Edited();
            return true;
        }

        void Field(Rect row, string label, JObject p, string key, bool optional = true, float caption = 68, bool multi = false)
        {
            if (label.Length != 0) GUI.Label(Take(ref row, caption), label, quiet);
            if (!Edit(row, Text(p[key]), out string value, multi)) return;
            if (optional && value == "") p.Remove(key);
            else p[key] = value;
        }

        public void Draw(JObject evt, Action<JArray> save)
        {
            // Reserve just one GUILayout slot. Populating or filtering a list on
            // mouse-up cannot change the enclosing window's layout group count.
            Rect bounds = GUILayoutUtility.GetRect(0, 0, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (evt == null) return;
            if (Event.current.type == EventType.Layout) bounds = new Rect(0, 0, 800, 500);
            if (bounds.width < 1 || bounds.height < 1) return;
            Styles();
            if (!ReferenceEquals(source, evt)) Load(evt);
            GUI.BeginGroup(bounds);
            try {
                float w = bounds.width, h = bounds.height;
                float left = Mathf.Clamp(w * .28f, 194, 286);
                ListPane(new Rect(0, 0, left, h - 58));
                Fill(new Rect(left + 9, 0, 1, h - 58), Raised);
                Detail(new Rect(left + 20, 0, w - left - 20, h - 58));
                Fill(new Rect(0, h - 50, w, 1), Raised);
                Footer(new Rect(0, h - 42, w, 38), save);
            } finally { GUI.EndGroup(); }
        }

        void Footer(Rect row, Action<JArray> save)
        {
            if (confirm != Confirm.None) {
                bool remove = confirm == Confirm.Delete;
                GUI.Label(Take(ref row, row.width - 210), remove ? "删除此参数及引用它的条件？行为图需另行检查。" : "放弃此事件所有未保存的参数修改？", warning);
                if (Button(Take(ref row, 86), "取消")) confirm = Confirm.None;
                if (Button(row, remove ? "确认删除" : "放弃修改", true)) {
                    if (remove) Delete(); else Load(source);
                }
                return;
            }
            GUI.Label(Take(ref row, row.width - 242), error ?? (dirty ? "有未保存的修改，切换事件前请保存。" : "参数与工程一致"),
                error != null ? warning : dirty ? strong : quiet);
            if (Button(Take(ref row, 98), "还原", false, dirty)) confirm = Confirm.Reset;
            if (Button(row, "保存参数", true, dirty && save != null)) Save(save);
        }

        static string Caption(JObject p)
        {
            var label = p["label"];
            if (label is JObject map) label = map["zh-CN"] ?? map["en"] ?? map.Properties().FirstOrDefault()?.Value;
            return string.IsNullOrEmpty(Text(label)) ? Name(p) : Text(label);
        }

        bool Matches(Item item)
        {
            if (search.Length == 0) return true;
            var p = item.Data;
            return (Name(p) + " " + Caption(p) + " " + TypeOf(p) + " " + Text(p["group"]))
                .IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void ListPane(Rect bounds)
        {
            var header = new Rect(0, 0, bounds.width, 32);
            GUI.Label(Take(ref header, header.width - 86), "参数   /   " + items.Count, strong);
            if (Button(header, "+  新增", true)) Add(false);
            var filter = new Rect(0, 40, bounds.width, 30);
            GUI.Label(Take(ref filter, 32), "查找", quiet);
            var query = GUI.TextField(Take(ref filter, filter.width - 36), search, input);
            if (Button(filter, "×")) query = "";
            if (query != search) { search = query; listScroll = Vector2.zero; }
            var list = new Rect(0, 78, bounds.width, bounds.height - 120);
            int count = search == "" ? items.Count : items.Count(Matches);
            const float step = 51;
            if (reveal && current != null) {
                float top = items.IndexOf(current) * step;
                listScroll.y = Mathf.Clamp(listScroll.y, top + step - list.height, top);
                reveal = false;
            }
            float w = list.width - 20;
            listScroll = GUI.BeginScrollView(list, listScroll, new Rect(0, 0, w, count * step));
            Item next = null;
            int i = 0;
            foreach (var item in items) {
                if (!Matches(item)) continue;
                var rect = new Rect(0, i++ * step, w, step - 3);
                bool selected = item == current;
                if (selected || rect.Contains(Event.current.mousePosition)) Fill(rect, selected ? Selected : Raised);
                if (selected) Fill(new Rect(0, rect.y, 3, rect.height), Lime);
                if (GUI.Button(rect, GUIContent.none, GUIStyle.none)) next = item;
                var p = item.Data;
                GUI.Label(new Rect(10, rect.y + 3, w - 16, 21), Caption(p), selected ? strong : normal);
                string type = TypeOf(p);
                string hint = type + (Caption(p) == Name(p) ? "" : "   /   " + Name(p));
                if (p["hidden"]?.Type == JTokenType.Boolean && (bool)p["hidden"]) hint = "隐藏   " + hint;
                GUI.Label(new Rect(10, rect.y + 24, w - 16, 20), hint, quiet);
            }
            if (count == 0) GUI.Label(new Rect(4, 4, w, 26), items.Count == 0 ? "还没有参数" : "没有匹配的参数", quiet);
            GUI.EndScrollView();
            if (next != null && next != current && FinishEdit()) { Select(next); GUI.FocusControl(null); }
            var moves = new Rect(0, bounds.yMax - 32, bounds.width, 32);
            int index = items.IndexOf(current);
            bool canMove = index >= 0 && search == "";
            if (Button(Take(ref moves, (moves.width - 6) / 2), "上移", false, canMove && index > 0)) Shift(-1);
            if (Button(moves, "下移", false, canMove && index + 1 < items.Count)) Shift(1);
        }

        void Shift(int delta)
        {
            if (!FinishEdit()) return;
            int index = items.IndexOf(current) + delta;
            if (index < 0 || index >= items.Count) return;
            Move(delta);
            if (page == Page.Json) json = current.Data.ToString(Formatting.Indented);
            reveal = true;
        }

        void Detail(Rect bounds)
        {
            if (current == null) {
                var empty = new Rect(bounds.x + 24, bounds.height / 2 - 52, bounds.width - 48, 26);
                GUI.Label(empty, "从第一个参数开始", strong);
                empty.y += 27;
                GUI.Label(empty, "设置关卡编辑器中可以调节的数值、选项或素材。", quiet);
                if (Button(new Rect(empty.x, empty.y + 36, 136, 34), "+  添加参数", true)) Add(false);
                return;
            }
            var bar = new Rect(bounds.x, 0, bounds.width, 32);
            float tab = Mathf.Min(108, (bar.width - 158) / 3);
            Tab(Take(ref bar, tab), "基本属性", Page.Value);
            Tab(Take(ref bar, tab), "显示条件", Page.Rules);
            Tab(Take(ref bar, tab), "高级 JSON", Page.Json);
            bar.xMin = bar.xMax - 136;
            if (Button(Take(ref bar, 65), "复制")) Add(true);
            if (Button(bar, "删除")) confirm = Confirm.Delete;

            var viewport = new Rect(bounds.x, 44, bounds.width, bounds.height - 44);
            width = viewport.width - 22;
            formScroll = GUI.BeginScrollView(viewport, formScroll, new Rect(0, 0, width, Mathf.Max(viewport.height, contentHeight)));
            y = 0;
            try {
                if (page == Page.Value) Form(current.Data);
                else if (page == Page.Rules) Conditions(current.Data);
                else {
                    var tools = Line(30);
                    GUI.Label(Take(ref tools, width - 184), "当前参数   /   仅保存时写入工程", quiet);
                    if (Button(Take(ref tools, 86), "格式化")) {
                        try { json = Parse(json).ToString(Formatting.Indented); error = null; }
                        catch (JsonException ex) { error = JsonError(ex); }
                    }
                    if (Button(tools, "撤销输入")) Select(current, Page.Json);
                    float height = area.CalcHeight(new GUIContent(json), width) + 22;
                    if (Edit(Line(Mathf.Max(viewport.height - y - 6, height)), json, out string next, true)) json = next;
                }
                contentHeight = y;
            } finally { GUI.EndScrollView(); }
        }

        void Tab(Rect rect, string label, Page next)
        {
            if (Button(rect, label, page == next) && page != next && (FinishEdit() || next == Page.Json)) Select(current, next);
        }

        void Form(JObject p)
        {
            var identity = Line();
            Field(Take(ref identity, width * .56f), "参数名", p, "name", false);
            string type = TypeOf(p);
            int index = Array.IndexOf(Types, type);
            if (type.StartsWith("Enum:", StringComparison.Ordinal)) index = Array.IndexOf(Types, "Enum:Ease");
            string title = index < 0 ? type : TypeNames[index] + "   /   " + type;
            if (Button(identity, picker == "type" ? "收起类型" : title + "   ▾", picker == "type"))
                picker = picker == "type" ? null : "type";
            if (picker == "type") {
                for (int i = 0; i < Types.Length; i += 3) {
                    var row = Line(30);
                    for (int j = i; j < Math.Min(i + 3, Types.Length); j++) {
                        if (!Button(Take(ref row, (width - 12) / 3), TypeNames[j] + "  " + Types[j], index == j)) continue;
                        if (j != index) { SetType(p, Types[j]); Edited(); }
                        picker = null;
                        return;
                    }
                }
            }
            var languages = Line(27);
            GUI.Label(Take(ref languages, 68), "语言", quiet);
            float cell = (languages.width + 6) / Languages.Length - 6;
            for (int i = 0; i < Languages.Length; i++)
                if (Button(Take(ref languages, cell), Languages[i], locale == i)) locale = i;
            Translation(Line(), "显示名称", p, "label");
            y += 5;
            Value(p, type);
            y += 5;
            var group = Line();
            Field(Take(ref group, width * .55f), "分组", p, "group");
            Field(group, "排序值", p, "order", true, 56);
            var more = Line();
            Field(Take(ref more, width * .55f), "单位", p, "unit");
            bool hidden = p["hidden"]?.Type == JTokenType.Boolean && (bool)p["hidden"];
            if (Button(more, hidden ? "已隐藏   /   点击显示" : "可见   /   点击隐藏", hidden)) {
                p["hidden"] = !hidden;
                Edited();
            }
        }

        void Translation(Rect row, string label, JObject p, string key, bool multi = false)
        {
            if (label != "") GUI.Label(Take(ref row, 68), label, quiet);
            var map = p[key] as JObject;
            string lang = Locales[locale];
            string value = map != null ? Text(map[lang]) : lang == "en" ? Text(p[key]) : "";
            if (!Edit(row, value, out string next, multi)) return;
            if (map == null) {
                map = new JObject();
                if (p[key]?.Type == JTokenType.String) map["en"] = Text(p[key]);
                p[key] = map;
            }
            if (next == "") map.Remove(lang); else map[lang] = next;
            if (!map.HasValues) p.Remove(key);
        }

        static void SetType(JObject p, string type)
        {
            string previous = TypeOf(p);
            p["type"] = type;
            if (Numeric(previous) && Numeric(type)) return;
            bool IsText(string t) => t == "String" || t == "File" || t == "LongString";
            if (IsText(previous) && IsText(type)) return;
            foreach (string key in new[] { "default", "min", "max", "options", "fileKind", "fileType", "text", "note" }) p.Remove(key);
            switch (type) {
                case "Bool": p["default"] = false; break;
                case "Float": case "Int": case "Rating": p["default"] = 0; break;
                case "Color": p["default"] = "FFFFFF"; break;
                case "Vector2": case "FloatPair": p["default"] = new JArray(0, 0); break;
                case "Tile": p["default"] = new JArray(0, "ThisTile"); break;
                case "Choice": p["options"] = new JArray("A", "B"); p["default"] = "A"; break;
                case "Enum:Ease": p["default"] = "Linear"; break;
                case "Note": p["text"] = new JObject { ["zh-CN"] = "说明" }; break;
                default: p["default"] = ""; break;
            }
        }

        void Value(JObject p, string type)
        {
            if (Numeric(type)) {
                Field(Line(), "默认值", p, "default");
                var range = Line();
                Field(Take(ref range, width * .5f), "最小值", p, "min");
                Field(range, "最大值", p, "max");
                if (Read(p["min"], out var min) && Read(p["max"], out var max) && min < max && Read(p["default"], out var n)) {
                    var slide = Line(22);
                    GUI.Label(Take(ref slide, 68), "调节", quiet);
                    float from = Mathf.Clamp(n, min, max);
                    float to = GUI.HorizontalSlider(slide, from, min, max);
                    if (to != from) { p["default"] = type == "Int" ? Math.Round(to) : Math.Round(to, 4); Edited(); }
                }
            } else if (type == "Bool") {
                var row = Line();
                GUI.Label(Take(ref row, 68), "默认值", quiet);
                bool on = p["default"]?.Type == JTokenType.Boolean && (bool)p["default"];
                if (Button(Take(ref row, (row.width - 6) / 2), "开   true", on)) { p["default"] = true; Edited(); }
                if (Button(row, "关   false", !on)) { p["default"] = false; Edited(); }
            } else if (type == "Vector2" || type == "FloatPair" || type == "Tile") Pair(p, type);
            else if (type == "Color") ColorValue(p);
            else if (type == "Choice") Choices(p);
            else if (type == "Note") Translation(Line(92), "说明文字", p, p["text"] == null && p["note"] != null ? "note" : "text", true);
            else if (type.StartsWith("Enum:", StringComparison.Ordinal)) {
                var row = Line();
                GUI.Label(Take(ref row, 68), "枚举类型", quiet);
                if (Edit(row, type.Substring(5), out string name)) p["type"] = "Enum:" + name;
                Field(Line(), "默认值", p, "default");
            } else if (type == "String" || type == "LongString" || type == "File") {
                bool multi = type == "LongString";
                Field(Line(multi ? 86 : 32), "默认值", p, "default", false, 68, multi);
                string key = p["fileKind"] == null && p["fileType"] != null ? "fileType" : "fileKind";
                Field(Line(), "文件类别", p, key);
                if (type == "File" || p[key] != null) GUI.Label(Line(20), "文件路径相对于谱面目录。文件类别示例：Image、Video。", quiet);
            } else GUI.Label(Line(28), "自定义类型，请在高级 JSON 中编辑默认值。", quiet);
        }

        static bool Read(JToken value, out float number) => float.TryParse(Text(value), NumberStyles.Float, Invariant, out number)
            && !float.IsInfinity(number) && !float.IsNaN(number);

        void Pair(JObject p, string type)
        {
            bool tile = type == "Tile";
            var pair = p["default"] as JArray;
            if (pair == null || pair.Count != 2) pair = tile ? new JArray(0, "ThisTile") : new JArray(0, 0);
            var row = Line();
            GUI.Label(Take(ref row, 68), tile ? "偏移量" : "默认值", quiet);
            if (!tile) GUI.Label(Take(ref row, 18), type == "Vector2" ? "X" : "A", normal);
            if (Edit(Take(ref row, row.width * (tile ? .32f : .45f)), Text(pair[0]), out string first)) {
                pair[0] = first;
                p["default"] = pair;
            }
            if (tile) {
                float cell = (row.width - 12) / 3;
                for (int i = 0; i < 3; i++) {
                    string title = i == 0 ? "起点" : i == 1 ? "本格" : "终点";
                    if (!Button(Take(ref row, cell), title, Tiles[i].Equals(Text(pair[1]), StringComparison.OrdinalIgnoreCase))) continue;
                    pair[1] = Tiles[i];
                    p["default"] = pair;
                    Edited();
                }
            } else {
                GUI.Label(Take(ref row, 18), type == "Vector2" ? "Y" : "B", normal);
                if (Edit(row, Text(pair[1]), out string second)) { pair[1] = second; p["default"] = pair; }
            }
        }

        void ColorValue(JObject p)
        {
            var row = Line();
            Field(Take(ref row, width - 92), "默认颜色", p, "default");
            string hex = Text(p["default"]).TrimStart('#');
            if (!Hex.IsMatch(hex) || !ColorUtility.TryParseHtmlString("#" + hex, out Color color)) {
                GUI.Label(row, "RRGGBB", quiet);
                return;
            }
            Fill(row, color);
            var channels = Line(24);
            float size = (width - 18) / 4;
            for (int i = 0; i < 4; i++) {
                var channel = Take(ref channels, size);
                GUI.Label(Take(ref channel, 16), "RGBA"[i].ToString(), quiet);
                float value = GUI.HorizontalSlider(channel, color[i], 0f, 1f);
                if (value == color[i]) continue;
                color[i] = value;
                p["default"] = hex.Length == 8 || i == 3 ? ColorUtility.ToHtmlStringRGBA(color) : ColorUtility.ToHtmlStringRGB(color);
                Edited();
            }
        }

        void Choices(JObject p)
        {
            var options = p["options"] as JArray ?? new JArray();
            var header = Line(28);
            GUI.Label(Take(ref header, width - 104), "默认       选项键   /   " + Languages[locale] + "名称                         " + options.Count + " / 64", quiet);
            if (Button(header, "+  选项", false, options.Count < 64)) {
                int index = options.Count + 1;
                while (options.Any(o => OptionKey(o) == "Option" + index)) index++;
                options.Add("Option" + index);
                if (options.Count == 1) { p["options"] = options; p["default"] = OptionKey(options[0]); }
                Edited();
            }
            for (int i = 0; i < options.Count; i++) {
                var row = Line(30);
                string key = OptionKey(options[i]);
                bool selected = Text(p["default"]) == key;
                if (Button(Take(ref row, 48), selected ? "默认" : "选用", selected)) { p["default"] = key; Edited(); }
                var data = options[i] as JObject;
                if (Edit(Take(ref row, (width - 184) * .48f), key, out string next)) {
                    if (data != null) data["value"] = next;
                    else options[i] = next;
                    if (selected) p["default"] = next;
                }
                var label = Take(ref row, row.width - 114);
                if (data != null) Translation(label, "", data, "label");
                else if (Edit(label, "", out string caption)) options[i] = new JObject {
                    ["value"] = OptionKey(options[i]), ["label"] = new JObject { [Locales[locale]] = caption }
                };
                bool up = Button(Take(ref row, 32), "↑", false, i != 0);
                bool down = Button(Take(ref row, 32), "↓", false, i + 1 < options.Count);
                if (up || down) {
                    var option = options[i];
                    options.RemoveAt(i);
                    options.Insert(up ? i - 1 : i + 1, option);
                    Edited();
                    return;
                }
                if (Button(row, "×", false, options.Count > 1)) {
                    options.RemoveAt(i);
                    if (selected) p["default"] = OptionKey(options[0]);
                    Edited();
                    return;
                }
            }
        }

        void Conditions(JObject p)
        {
            GUI.Label(Line(23), Caption(p) + "    /    " + Name(p), strong);
            foreach (var rule in Rules) {
                bool show = rule == "showIf";
                var head = Line();
                var pairs = p[rule] as JArray;
                string description = show ? (Decoration ? "全部满足时显示" : "任一满足时显示") : "任一满足时隐藏";
                GUI.Label(Take(ref head, width - 100), description + "    /    " + rule, normal);
                if (p[rule] != null && (pairs == null || pairs.Count % 2 != 0)) {
                    if (Button(head, "修复 JSON") && FinishEdit()) Select(current, Page.Json);
                    GUI.Label(Line(24), "条件须成对填写参数名和比较值。", warning);
                    continue;
                }
                var first = items.FirstOrDefault(item => item != current && TypeOf(item.Data) != "Note");
                if (Button(head, "+  条件", false, first != null || Decoration)) {
                    if (pairs == null) p[rule] = pairs = new JArray();
                    string name = first?.Key ?? "opacity";
                    pairs.Add(name);
                    pairs.Add(Comparison(name));
                    picker = rule + (pairs.Count - 2);
                    Edited();
                }
                if (pairs == null || pairs.Count == 0) {
                    GUI.Label(Line(26), first == null && !Decoration ? "请先添加一个可供比较的参数。" : "未设置条件", quiet);
                } else {
                    for (int i = 0; i < pairs.Count; i += 2) {
                        if (!Condition(rule + i, pairs, i)) continue;
                        pairs.RemoveAt(i + 1);
                        pairs.RemoveAt(i);
                        if (pairs.Count == 0) p.Remove(rule);
                        picker = null;
                        Edited();
                        break;
                    }
                }
                y += 10;
            }
        }

        JToken Comparison(string name)
        {
            var value = Find(name)?.Data["default"];
            if (value is JValue scalar && scalar.Value != null) return scalar.DeepClone();
            return new JValue("");
        }

        bool Condition(string key, JArray pairs, int i)
        {
            string name = Text(pairs[i]);
            var target = Find(name)?.Data;
            var type = target == null ? "" : TypeOf(target);
            var row = Line();
            if (Button(Take(ref row, width * .41f), name + "   ▾", picker == key)) picker = picker == key ? null : key;
            GUI.Label(Take(ref row, 32), "等于", quiet);
            var field = Take(ref row, row.width - 42);
            string value = Text(pairs[i + 1]);
            if (type == "Bool") {
                bool flag = bool.TryParse(value, out bool b) && b;
                if (Button(Take(ref field, (field.width - 6) / 2), "开", flag)) { pairs[i + 1] = true; Edited(); }
                if (Button(field, "关", !flag)) { pairs[i + 1] = false; Edited(); }
            } else if (type == "Choice") {
                if (Button(field, value + "   ▾", picker == key + "v")) picker = picker == key + "v" ? null : key + "v";
            } else if (Edit(field, value, out string next)) pairs[i + 1] = next;
            if (Button(row, "×")) return true;
            if (picker == key) {
                var names = items.Where(item => item != current && TypeOf(item.Data) != "Note").Select(item => item.Key);
                if (Decoration) names = names.Concat(NativeKeys).Distinct();
                string selected = Pick(names, name);
                if (selected != null && selected != name) {
                    pairs[i] = selected;
                    pairs[i + 1] = Comparison(selected);
                    Edited();
                }
            } else if (picker == key + "v" && target?["options"] is JArray options) {
                string selected = Pick(options.Select(OptionKey), value);
                if (selected != null) { pairs[i + 1] = selected; Edited(); }
            }
            return false;
        }

        string Pick(IEnumerable<string> options, string selected)
        {
            int i = 0;
            Rect row = default;
            foreach (string option in options) {
                if (i++ % 3 == 0) row = Line(28);
                if (!Button(Take(ref row, (width - 12) / 3), option, option == selected)) continue;
                picker = null;
                return option;
            }
            return null;
        }
    }
}
