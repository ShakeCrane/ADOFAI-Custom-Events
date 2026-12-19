using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PEV.Studio
{
    internal sealed class Graph
    {
        const float CardWidth = 196, Header = 36, Row = 30, Bar = 40, Footer = 26;
        const string Number = "number", Colour = "color", Effect = "effect";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly Color Canvas = new Color32(14, 34, 31, 255);
        static readonly Color Panel = new Color32(26, 56, 49, 255);
        static readonly Color Raised = new Color32(37, 73, 63, 255);
        static readonly Color Border = new Color32(62, 96, 84, 255);
        static readonly Color Ink = new Color32(241, 248, 241, 255);
        static readonly Color Muted = new Color32(166, 195, 181, 255);
        static readonly Color Lime = new Color32(217, 240, 106, 255);
        static readonly Color Mint = new Color32(114, 218, 194, 255);
        static readonly Color Peach = new Color32(255, 176, 119, 255);
        static readonly Color Error = new Color32(255, 139, 121, 255);

        static readonly Dictionary<string, string> Labels = new Dictionary<string, string> {
            ["value"] = "值", ["bin"] = "频段", ["gain"] = "增益", ["a"] = "A", ["b"] = "B",
            ["scale"] = "倍率", ["offset"] = "偏移", ["min"] = "下限", ["max"] = "上限",
            ["time"] = "时间", ["cycles"] = "周期数", ["phase"] = "相位", ["progress"] = "进度",
            ["attack"] = "淡入", ["release"] = "淡出", ["x"] = "X", ["y"] = "Y",
            ["rotation"] = "旋转", ["zoom"] = "缩放", ["width"] = "宽度", ["height"] = "高度",
            ["alpha"] = "不透明度", ["color"] = "颜色", ["name"] = "参数"
        };

        sealed class Card
        {
            public JObject Json;
            public string Id, Type, Title, Output;
            public Rect Bounds;
            public bool Unknown;
            public readonly List<Input> Inputs = new List<Input>();
            public JObject Values => Json["inputs"] as JObject;
        }

        sealed class Input
        {
            public string Key, Label, Kind;
            public JToken Default;
        }

        sealed class Choice
        {
            public string Key, Title, Group;
        }

        enum Popup { None, Add, Parameter, Literal }
        enum Gesture { None, Pan, Move, Wire }

        readonly List<Card> cards = new List<Card>();
        readonly Dictionary<string, Card> byId = new Dictionary<string, Card>();
        readonly List<Choice> palette = new List<Choice>();
        readonly List<Choice> parameters = new List<Choice>();
        JObject document, definition, library;
        JArray nodes;
        Card selected, wiring;
        Input socket, editing;
        Popup popup;
        Gesture gesture;
        Vector2 offset, anchor, origin, insertion;
        float zoom = 1, scroll;
        bool fit, dirty, focusField;
        internal bool Dirty => dirty;
        string draft = "", message = "";
        GUIStyle text;
        int control;

        static string Str(JToken value) => value?.Type == JTokenType.String ? (string)value : "";
        static bool Numeric(JToken value) => value?.Type == JTokenType.Float || value?.Type == JTokenType.Integer;
        static string Source(JToken value) => Str((value as JObject)?["node"]);
        static string Kind(string type) => type == "Color" ? Colour :
            type == "Float" || type == "Int" || type == "Rating" ? Number : "";
        static string TypeName(string kind) => kind == Number ? "数值" : "颜色";
        static Color Tint(string kind) => kind == Number ? Mint : kind == Colour ? Peach : Error;
        static float Coordinate(JToken value, float fallback)
        {
            if (!Numeric(value)) return fallback;
            var x = (float)value;
            return float.IsInfinity(x) || float.IsNaN(x) ? fallback : x;
        }

        void ReadParameters()
        {
            parameters.Clear();
            if (!(definition?["params"] is JArray list)) return;
            foreach (var entry in list)
            {
                if (!(entry is JObject p)) continue;
                var name = Str(p["name"]);
                var kind = Kind(Str(p["type"]));
                if (name == "" || kind == "") continue;
                var label = Str(p["label"]);
                if (p["label"] is JObject localized) label = Str(localized["zh-CN"] ?? localized["en"]);
                parameters.Add(new Choice { Key = name, Title = label == "" ? name : label, Group = kind });
            }
        }

        Choice Parameter(Card card)
        {
            var name = Str(card.Values?["name"]);
            foreach (var p in parameters) if (p.Key == name) return p;
            return null;
        }

        void Index(JObject json)
        {
            string id = Str(json["id"]), type = Str(json["type"]);
            var spec = library?[type] as JObject;
            var defaults = spec?["inputs"] as JObject;
            var card = new Card { Json = json, Id = id, Type = type, Title = Str(spec?["label"]) };
            card.Unknown = defaults == null || card.Values == null || string.IsNullOrWhiteSpace(id) || byId.ContainsKey(id);
            if (card.Unknown) card.Title = "无效节点 · " + type;
            else
            {
                if (card.Title == "") card.Title = type;
                card.Output = type == "param" ? Parameter(card)?.Group : Str(spec["output"]);
                foreach (var input in defaults.Properties())
                {
                    var key = input.Name;
                    card.Inputs.Add(new Input {
                        Key = key, Label = Labels.TryGetValue(key, out var label) ? label : key,
                        Kind = Numeric(input.Value) ? Number : Colour, Default = input.Value
                    });
                }
            }
            card.Bounds = new Rect(Coordinate(json["x"], 0), Coordinate(json["y"], cards.Count * 110),
                CardWidth, Header + (card.Inputs.Count == 0 ? 0 : 10 + Row * card.Inputs.Count));
            if (id != "" && !byId.ContainsKey(id)) byId.Add(id, card);
            cards.Add(card);
        }

        void Bind(JObject graph, JObject evt, JObject catalog)
        {
            var list = graph["nodes"] as JArray;
            if (document == graph && library == catalog && definition == evt && nodes == list) return;
            bool reset = document != graph || nodes != list;
            if (library != catalog)
            {
                palette.Clear();
                library = catalog;
                if (library != null) foreach (var prop in library.Properties())
                {
                    if (!(prop.Value is JObject spec) || !(spec["inputs"] is JObject)) continue;
                    palette.Add(new Choice { Key = prop.Name, Title = Str(spec["label"]), Group = Str(spec["category"]) });
                }
            }
            document = graph;
            definition = evt;
            nodes = list;
            ReadParameters();
            cards.Clear();
            byId.Clear();
            if (nodes != null) foreach (var token in nodes) if (token is JObject obj) Index(obj);
            if (gesture != Gesture.None && GUIUtility.hotControl == control) GUIUtility.hotControl = 0;
            selected = wiring = null;
            popup = Popup.None;
            gesture = Gesture.None;
            if (reset) { dirty = false; fit = true; message = ""; }
        }

        bool Reaches(Card from, Card target)
        {
            var stack = new Stack<Card>();
            var seen = new HashSet<Card>();
            stack.Push(from);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (current == target) return true;
                if (!seen.Add(current)) continue;
                foreach (var input in current.Inputs)
                    if (byId.TryGetValue(Source(current.Values[input.Key]), out var parent)) stack.Push(parent);
            }
            return false;
        }

        void Connect(Card source, Card target, Input input)
        {
            if (source.Output != input.Kind) message = "类型不匹配，输入需要" + TypeName(input.Kind);
            else if (Reaches(source, target)) message = "不能连接：这会形成循环。";
            else
            {
                target.Values[input.Key] = new JObject { ["node"] = source.Id };
                dirty = true;
                message = "";
            }
            wiring = null;
        }

        void Disconnect(Card card, Input input)
        {
            if (!(card.Values[input.Key] is JObject)) return;
            card.Values.Remove(input.Key); // Missing inputs read the catalog default.
            dirty = true;
            wiring = null;
            message = "已断开，恢复默认值";
        }

        void Delete()
        {
            if (selected == null) return;
            selected.Json.Remove();
            cards.Remove(selected);
            var id = selected.Id;
            if (byId.TryGetValue(id, out var entry) && entry == selected)
            {
                byId.Remove(id);
                foreach (var card in cards)
                    foreach (var input in card.Inputs)
                        if (Source(card.Values[input.Key]) == id) card.Values.Remove(input.Key);
            }
            selected = wiring = null;
            dirty = true;
            message = "节点已删除";
        }

        void Add(string type)
        {
            var id = type;
            for (int i = 2; byId.ContainsKey(id); i++) id = type + i;
            var values = (JObject)library[type]["inputs"].DeepClone();
            if (type == "param" && parameters.Count > 0) values["name"] = parameters[0].Key;
            var json = new JObject { ["id"] = id, ["type"] = type, ["inputs"] = values };
            if (nodes == null) document["nodes"] = nodes = new JArray();
            nodes.Add(json);
            Index(json);
            selected = cards[cards.Count - 1];
            Move(selected, FreePosition(selected.Bounds.size));
        }

        Vector2 FreePosition(Vector2 size)
        {
            const float gap = 18;
            var start = insertion - size * .5f;
            var best = start;
            float distance = float.PositiveInfinity;
            void Try(Vector2 pos)
            {
                float d = (pos - start).sqrMagnitude;
                if (d >= distance) return;
                var bounds = new Rect(pos - Vector2.one * (gap / 2), size + Vector2.one * gap);
                foreach (var other in cards)
                    if (other != selected && other.Bounds.Overlaps(bounds)) return;
                best = pos;
                distance = d;
            }

            Try(start);
            if (distance == 0) return best;
            foreach (var card in cards)
            {
                if (card == selected) continue;
                var r = card.Bounds;
                Try(new Vector2(r.x, r.yMax + gap));
                Try(new Vector2(r.x, r.yMin - size.y - gap));
                Try(new Vector2(r.xMax + gap, r.y));
                Try(new Vector2(r.xMin - size.x - gap, r.y));
            }
            return best;
        }

        void Move(Card card, Vector2 pos)
        {
            pos = new Vector2(Mathf.Round(pos.x), Mathf.Round(pos.y));
            card.Bounds.position = pos;
            card.Json["x"] = pos.x;
            card.Json["y"] = pos.y;
            dirty = true;
        }

        Vector2 ScreenPoint(Vector2 world) => world * zoom + offset;
        Vector2 WorldPoint(Vector2 local) => (local - offset) / zoom;
        Rect ScreenRect(Rect world) => new Rect(ScreenPoint(world.position), world.size * zoom);
        Vector2 Outlet(Card c) => ScreenPoint(new Vector2(c.Bounds.xMax, c.Bounds.y + Header / 2));
        Vector2 Inlet(Card c, int row) => ScreenPoint(new Vector2(c.Bounds.x, c.Bounds.y + Header + 5 + (row + .5f) * Row));

        void Fit(Rect area)
        {
            fit = false;
            if (cards.Count == 0) { offset = area.center; zoom = 1; return; }
            var min = cards[0].Bounds.min;
            var max = cards[0].Bounds.max;
            foreach (var c in cards)
            {
                min = Vector2.Min(min, c.Bounds.min);
                max = Vector2.Max(max, c.Bounds.max);
            }
            var size = max - min;
            zoom = Mathf.Clamp(Mathf.Min((area.width - 48) / size.x, (area.height - 40) / size.y), .15f, 1f);
            offset = area.center - (min + max) * (.5f * zoom);
        }

        void Zoom(float next, Vector2 pivot)
        {
            var fixedPoint = WorldPoint(pivot);
            zoom = Mathf.Clamp(next, .15f, 2);
            offset = pivot - fixedPoint * zoom;
        }

        static void Fill(Rect rect, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
        }

        void Label(Rect rect, string value, Color color, int size = 13, TextAnchor align = TextAnchor.MiddleLeft)
        {
            if (Event.current.type != EventType.Repaint || rect.width < 3) return;
            GUI.color = color;
            text.fontSize = size;
            text.alignment = align;
            GUI.Label(rect, value, text);
        }

        bool Button(Rect rect, string caption, bool primary = false, bool active = true)
        {
            var e = Event.current;
            var over = active && GUI.enabled && rect.Contains(e.mousePosition);
            Fill(rect, primary && active ? Lime : over ? Border : Raised);
            Label(rect, caption, !active ? Muted : primary ? Canvas : Ink, 13, TextAnchor.MiddleCenter);
            if (!over || e.type != EventType.MouseDown || e.button != 0 || GUIUtility.hotControl != 0) return false;
            e.Use();
            return true;
        }

        static void Curve(Vector2 a, Vector2 b, Color color, float thickness)
        {
            var bend = Vector2.right * Mathf.Clamp(Mathf.Abs(b.x - a.x) * .5f, 28, 150);
            var prev = a;
            var matrix = GUI.matrix;
            try
            {
                for (int i = 1; i <= 16; i++)
                {
                    float t = i / 16f, s = 1 - t;
                    var p = a * (s * s * s) + (a + bend) * (3 * t * s * s)
                        + (b - bend) * (3 * s * t * t) + b * (t * t * t);
                    var delta = p - prev;
                    GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, prev);
                    Fill(new Rect(prev.x, prev.y - thickness * .5f, delta.magnitude + .8f, thickness), color);
                    GUI.matrix = matrix;
                    prev = p;
                }
            }
            finally { GUI.matrix = matrix; }
        }

        static Rect Centered(Vector2 p, float size) => new Rect(p.x - size / 2, p.y - size / 2, size, size);
        float Radius => Mathf.Clamp(11 * zoom, 5, 13);
        bool Hit(Vector2 p) => (p - Event.current.mousePosition).sqrMagnitude <= Radius * Radius;

        void Port(Vector2 p, string kind, bool filled, bool pending)
        {
            var r = Mathf.Clamp(12 * zoom, 6, 16);
            var color = pending || Hit(p) ? Lime : Tint(kind);
            Fill(Centered(p, r + 2), Canvas);
            Fill(Centered(p, r), color);
            if (!filled) Fill(Centered(p, r - 4), Canvas);
        }

        static bool Hex(string value, out Color color)
        {
            color = Color.white;
            if (value.StartsWith("#", StringComparison.Ordinal)) value = value.Substring(1);
            if (value.Length != 6 && value.Length != 8) return false;
            if (!uint.TryParse(value, NumberStyles.AllowHexSpecifier, Invariant, out var n)) return false;
            if (value.Length == 8) n >>= 8;
            color = new Color32((byte)(n >> 16), (byte)(n >> 8), (byte)n, 255);
            return true;
        }

        static string Literal(JToken value) => Numeric(value) ? ((double)value).ToString("R", Invariant) : Str(value);

        void DrawCard(Card card, Rect area)
        {
            var r = ScreenRect(card.Bounds);
            if (!r.Overlaps(area)) return;
            bool focused = card == selected;
            bool param = card.Type == "param";
            int font = Mathf.Clamp(Mathf.RoundToInt(14 * zoom), 9, 19);
            float padding = Mathf.Max(5, zoom * 10), h = Header * zoom;
            Fill(new Rect(r.x + 2, r.y + 3, r.width, r.height), new Color(0, 0, 0, .23f));
            Fill(r, focused ? Lime : card.Unknown ? Error : Border);
            Fill(new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2), Panel);
            var head = new Rect(r.x + 1, r.y + 1, r.width - 2, h - 2);
            Fill(head, focused ? Lime : card.Unknown ? new Color32(112, 54, 48, 255) : Raised);
            Fill(new Rect(r.x + 1, r.y + 1, 3, h - 2), card.Output == Effect ? Lime : Tint(card.Output));
            var title = new Rect(r.x + padding, r.y, r.width - 2 * padding, h);
            Label(title, card.Title, focused ? Canvas : Ink, font + 1);
            if (zoom >= .78f && card.Title.Length <= 5 && !card.Unknown)
                Label(new Rect(title.x + title.width * .52f, r.y, title.width * .48f, h), card.Id,
                    focused ? Panel : Muted, font - 2, TextAnchor.MiddleRight);
            if (card.Unknown) return;
            if (card.Output != Effect) Port(Outlet(card), card.Output, true, wiring == card && socket == null);
            for (int i = 0; i < card.Inputs.Count; i++)
            {
                var input = card.Inputs[i];
                var value = card.Values[input.Key] ?? input.Default;
                var p = Inlet(card, i);
                var line = new Rect(r.x + padding, p.y - 12 * zoom, r.width - 2 * padding, 24 * zoom);
                if (!param)
                {
                    Port(p, input.Kind, value is JObject, wiring == card && socket == input);
                    Label(line, input.Label, Muted, font);
                    line.xMin += r.width * .32f;
                }
                Fill(line, line.Contains(Event.current.mousePosition) ? Border : Canvas);
                line.xMin += 4 * zoom;
                line.xMax -= 4 * zoom;
                if (param)
                {
                    var current = Parameter(card);
                    Label(line, current?.Title ?? "选择参数…", current == null ? Error : Tint(card.Output), font);
                }
                else if (value is JObject)
                {
                    var id = Source(value);
                    bool valid = byId.TryGetValue(id, out var source) && source.Output == input.Kind;
                    Label(new Rect(line.x, line.y, line.width - font, line.height),
                        valid ? id : "引用失效", valid ? Tint(input.Kind) : Error, font);
                    Label(line, "×", Muted, font, TextAnchor.MiddleRight);
                }
                else
                {
                    if (input.Kind == Colour && Hex(Str(value), out var swatch))
                    {
                        Fill(new Rect(line.x, p.y - 7 * zoom, 14 * zoom, 14 * zoom), swatch);
                        line.xMin += 17 * zoom;
                    }
                    Label(line, Literal(value), Ink, font, TextAnchor.MiddleRight);
                }
            }
        }

        void Paint(Rect area)
        {
            if (Event.current.type != EventType.Repaint) return;
            Fill(area, Canvas);
            float step = 32 * zoom;
            while (step < 18) step *= 2;
            var grid = new Color(1, 1, 1, .042f);
            for (float x = offset.x % step; x < area.width; x += step) Fill(new Rect(x, 0, 1, area.height), grid);
            for (float y = offset.y % step; y < area.height; y += step) Fill(new Rect(0, y, area.width, 1), grid);
            if (cards.Count == 0)
            {
                Label(new Rect(0, area.center.y - 36, area.width, 32), "从一个节点开始", Ink, 19, TextAnchor.MiddleCenter);
                Label(new Rect(0, area.center.y, area.width, 32), "点击「添加节点」或右击画布", Muted, 13, TextAnchor.MiddleCenter);
            }
            foreach (var card in cards)
            {
                for (int i = 0; i < card.Inputs.Count; i++)
                {
                    var input = card.Inputs[i];
                    if (!byId.TryGetValue(Source(card.Values[input.Key]), out var src) || src.Unknown) continue;
                    var a = Outlet(src);
                    var b = Inlet(card, i);
                    if (Mathf.Max(a.y, b.y) < 0 || Mathf.Min(a.y, b.y) > area.height ||
                        Mathf.Max(a.x, b.x) < -150 || Mathf.Min(a.x, b.x) > area.width + 150) continue;
                    bool bright = card == selected || src == selected;
                    var tint = src.Output == input.Kind ? Tint(input.Kind) : Error;
                    tint.a = bright ? 1f : .68f;
                    Curve(a, b, tint, bright ? 2.6f : 1.6f);
                }
            }
            foreach (var card in cards) if (card != selected) DrawCard(card, area);
            if (selected != null) DrawCard(selected, area);
            if (wiring != null)
            {
                var mouse = Event.current.mousePosition;
                if (socket == null) Curve(Outlet(wiring), mouse, Lime, 2);
                else Curve(mouse, Inlet(wiring, wiring.Inputs.IndexOf(socket)), Lime, 2);
            }
        }

        bool Find(Vector2 mouse, out Card card, out Input input, out bool port)
        {
            input = null;
            port = false;
            for (int n = cards.Count; n >= 0; n--)
            {
                card = n == cards.Count ? selected : cards[n];
                if (card == null || (n != cards.Count && card == selected)) continue;
                if (!card.Unknown && card.Output != Effect && Hit(Outlet(card))) { port = true; return true; }
                var rect = ScreenRect(card.Bounds);
                for (int i = 0; i < card.Inputs.Count; i++)
                {
                    var p = Inlet(card, i);
                    port = card.Type != "param" && Hit(p);
                    if (port || (rect.Contains(mouse) && Mathf.Abs(mouse.y - p.y) < Row * zoom / 2))
                    {
                        input = card.Inputs[i];
                        return true;
                    }
                }
                if (rect.Contains(mouse)) return true;
            }
            card = null;
            return false;
        }

        void TapPort(Card card, Input input)
        {
            if (input == null && string.IsNullOrEmpty(card.Output)) { message = "请先选择事件参数"; return; }
            if (wiring != null && (socket == null) != (input == null))
            {
                if (socket == null) Connect(wiring, card, input);
                else Connect(card, wiring, socket);
            }
            else if (card == wiring && input == socket) wiring = null;
            else { wiring = card; socket = input; }
        }

        void Open(Popup mode, Vector2 point)
        {
            popup = mode;
            insertion = point;
            scroll = 0;
            wiring = null;
            focusField = mode == Popup.Literal;
            message = "";
        }

        void Begin(Gesture mode, Vector2 mouse)
        {
            gesture = mode;
            anchor = mouse;
            origin = mode == Gesture.Move ? selected.Bounds.position : offset;
            GUIUtility.hotControl = control;
        }

        void Pointer(Rect area)
        {
            var e = Event.current;
            var mouse = e.mousePosition;
            if (gesture != Gesture.None && GUIUtility.hotControl != control) gesture = Gesture.None;
            if (gesture != Gesture.None)
            {
                var delta = mouse - anchor;
                if (e.type == EventType.MouseDrag)
                {
                    if (gesture == Gesture.Pan) offset = origin + delta;
                    if (gesture == Gesture.Move) Move(selected, origin + delta / zoom);
                    e.Use();
                }
                else if (e.type == EventType.MouseUp || e.type == EventType.Ignore)
                {
                    if (gesture == Gesture.Wire && delta.sqrMagnitude > 16 && e.type == EventType.MouseUp)
                    {
                        if (area.Contains(mouse) && Find(mouse, out var end, out var pin, out var hit) && hit) TapPort(end, pin);
                        wiring = null;
                    }
                    gesture = Gesture.None;
                    GUIUtility.hotControl = 0;
                    if (e.type == EventType.MouseUp) e.Use();
                }
                return;
            }
            if (!area.Contains(mouse) || GUIUtility.hotControl != 0) return;
            if (e.type == EventType.ScrollWheel)
            {
                if (e.control || e.command) Zoom(zoom * Mathf.Pow(1.06f, -e.delta.y), mouse);
                else offset -= (e.shift ? new Vector2(e.delta.y, 0) : e.delta) * 14;
                e.Use();
                return;
            }
            if (e.type != EventType.MouseDown) return;
            message = "";
            GUIUtility.keyboardControl = control;
            Find(mouse, out var card, out var input, out var port);
            if (e.button == 2) Begin(Gesture.Pan, mouse);
            else if (e.button == 1)
            {
                if (wiring != null) wiring = null;
                else if (input != null) Disconnect(card, input);
                else if (card == null) Open(Popup.Add, WorldPoint(mouse));
            }
            else if (e.button == 0)
            {
                selected = card;
                if (port)
                {
                    TapPort(card, input);
                    if (wiring != null) Begin(Gesture.Wire, mouse);
                }
                else if (card == null) Begin(Gesture.Pan, mouse);
                else if (input == null) { wiring = null; Begin(Gesture.Move, mouse); }
                else if (card.Type == "param") Open(Popup.Parameter, mouse);
                else if (wiring != null && socket == null) TapPort(card, input);
                else if (card.Values[input.Key] is JObject) Disconnect(card, input);
                else
                {
                    editing = input;
                    draft = Literal(card.Values[input.Key] ?? input.Default);
                    Open(Popup.Literal, mouse);
                }
            }
            e.Use();
        }

        void Close()
        {
            popup = Popup.None;
            focusField = false;
            GUIUtility.keyboardControl = control;
        }

        void Choose(Choice choice, Rect area)
        {
            message = "";
            if (popup == Popup.Add)
            {
                if (choice.Key == "param" && parameters.Count == 0)
                {
                    message = "请先在事件中添加数值或颜色参数";
                    return;
                }
                Add(choice.Key);
                var rect = ScreenRect(selected.Bounds);
                float x = Mathf.Max(12, area.width - rect.width - 12);
                float y = Mathf.Max(12, area.height - rect.height - 12);
                offset += new Vector2(Mathf.Clamp(rect.x, 12, x), Mathf.Clamp(rect.y, 12, y)) - rect.position;
            }
            else
            {
                foreach (var card in cards)
                    foreach (var input in card.Inputs)
                        if (input.Kind != choice.Group && Source(card.Values[input.Key]) == selected.Id)
                        {
                            message = "请先断开类型不匹配的连线";
                            return;
                        }
                selected.Values["name"] = choice.Key;
                selected.Output = choice.Group;
                dirty = true;
            }
            Close();
        }

        void Choices(Rect view, Rect area)
        {
            bool adding = popup == Popup.Add;
            var items = adding ? palette : parameters;
            int columns = adding ? Mathf.Clamp((int)((view.width - 60) / 122), 1, 3) : 1;
            float left = adding ? 54 : 0, width = (view.width - left - 8) / columns;
            const int step = 36;
            int rows = 0, column = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0 && items[i].Group != items[i - 1].Group) column = 0;
                if (column == 0) rows++;
                column = (column + 1) % columns;
            }
            float height = rows * step;
            var e = Event.current;
            if (GUI.enabled && e.type == EventType.ScrollWheel && view.Contains(e.mousePosition))
            {
                scroll += e.delta.y * 14;
                e.Use();
            }
            scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, height - view.height));
            bool inside = view.Contains(e.mousePosition);
            GUI.BeginGroup(view);
            try
            {
                if (items.Count == 0)
                    Label(new Rect(0, 0, view.width, 36), adding ? "暂无可用节点" : "请先在事件中添加数值或颜色参数", Muted);
                float y = -scroll;
                column = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    bool group = i == 0 || item.Group != items[i - 1].Group;
                    if (i > 0 && (group || column == 0)) { column = 0; y += step; }
                    if (group && adding) Label(new Rect(0, y, left, 31), item.Group, Lime);
                    var row = new Rect(left + column * width, y, width - 5, 31);
                    string caption = adding ? item.Title : TypeName(item.Group) + "    /    " + item.Title +
                        (item.Key == item.Title ? "" : "   ·   " + item.Key);
                    if (Button(row, caption, !adding && item.Key == Str(selected.Values["name"]),
                        inside || e.type != EventType.MouseDown))
                    {
                        Choose(item, area);
                        return;
                    }
                    column = (column + 1) % columns;
                }
                if (height > view.height)
                {
                    float k = view.height / height;
                    Fill(new Rect(view.width - 4, scroll * k, 3, view.height * k), Muted);
                }
            }
            finally { GUI.EndGroup(); }
        }

        void LiteralEditor(Rect box)
        {
            const string field = "PEV.Graph.Value";
            var e = Event.current;
            bool enter = GUI.enabled && e.type == EventType.KeyDown && GUI.GetNameOfFocusedControl() == field &&
                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            if (enter) e.Use();
            GUI.color = Color.white;
            GUI.SetNextControlName(field);
            draft = GUI.TextField(new Rect(box.x + 16, box.y + 47, box.width - 32, 32), draft, 64);
            if (focusField && e.type == EventType.Repaint)
            {
                GUI.FocusControl(field);
                focusField = false;
            }
            var value = draft.Trim();
            bool numeric = editing.Kind == Number;
            double n = 0;
            Color preview = Color.white;
            bool valid = numeric ? double.TryParse(value, NumberStyles.Float, Invariant, out n) &&
                !double.IsInfinity(n) && !double.IsNaN(n) : Hex(value, out preview);
            var hint = new Rect(box.x + 16, box.y + 89, box.width - 124, 31);
            if (!numeric && valid)
            {
                Fill(new Rect(hint.x, hint.y + 7, 17, 17), preview);
                hint.xMin += 24;
            }
            Label(hint, numeric ? (valid ? "回车确认" : "请输入有限数值") : "RRGGBB 或 RRGGBBAA", valid ? Muted : Error);
            if ((Button(new Rect(box.xMax - 100, hint.y, 84, 31), "应用", true, valid) || enter) && valid)
            {
                selected.Values[editing.Key] = numeric ? new JValue(n) : new JValue(value);
                dirty = true;
                Close();
            }
        }

        void Dialog(Rect area)
        {
            bool literal = popup == Popup.Literal;
            var size = new Vector2(Mathf.Min(area.width - 16, literal ? 352 : 480),
                literal ? 136 : Mathf.Min(area.height - 16, popup == Popup.Add ? 384 : Mathf.Max(116, 64 + parameters.Count * 36)));
            var box = new Rect(area.center - size / 2, size);
            var e = Event.current;
            if (GUI.enabled && e.type == EventType.MouseDown && area.Contains(e.mousePosition) && !box.Contains(e.mousePosition))
            {
                Close();
                e.Use();
                return;
            }
            Fill(area, new Color(0, .04f, .03f, .66f));
            Fill(box, Border);
            Fill(new Rect(box.x + 1, box.y + 1, box.width - 2, box.height - 2), Panel);
            string title = literal ? selected.Title + "    /    " + editing.Label : popup == Popup.Add ? "添加节点" : "选择事件参数";
            Label(new Rect(box.x + 16, box.y, box.width - 80, 46), title, Ink, 16);
            if (Button(new Rect(box.xMax - 64, box.y + 10, 50, 26), "取消")) Close();
            else if (literal) LiteralEditor(box);
            else Choices(new Rect(box.x + 16, box.y + 48, box.width - 27, box.height - 60), area);
            if (area.Contains(e.mousePosition) && (e.isMouse || e.type == EventType.ScrollWheel)) e.Use();
        }

        void Keys()
        {
            var e = Event.current;
            if (!GUI.enabled || e.type != EventType.KeyDown) return;
            if (e.keyCode == KeyCode.Escape && (popup != Popup.None || gesture != Gesture.None || wiring != null))
            {
                if (GUIUtility.hotControl == control) GUIUtility.hotControl = 0;
                gesture = Gesture.None;
                wiring = null;
                Close();
                e.Use();
            }
            else if (GUIUtility.keyboardControl == control && popup == Popup.None && gesture == Gesture.None &&
                selected != null && (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace))
            {
                Delete();
                e.Use();
            }
        }

        bool Toolbar(Rect area, bool canSave)
        {
            float w = area.width;
            bool active = popup == Popup.None;
            bool narrow = w < 500;
            float addWidth = narrow ? 60 : 100, saveWidth = narrow ? 64 : 112;
            if (Button(new Rect(0, 2, addWidth, 31), narrow ? "＋ 添加" : "＋  添加节点", false, active))
            {
                GUIUtility.keyboardControl = control;
                Open(Popup.Add, WorldPoint(area.center));
            }
            if (Button(new Rect(addWidth + 5, 2, 53, 31), "删除", false, active && selected != null)) Delete();
            float x = addWidth + 74;
            if (w >= 390)
            {
                if (Button(new Rect(x, 2, 29, 31), "−", false, active)) Zoom(zoom / 1.2f, area.center);
                if (Button(new Rect(x + 31, 2, 55, 31), Mathf.RoundToInt(zoom * 100) + "%", false, active)) Zoom(1, area.center);
                if (Button(new Rect(x + 88, 2, 29, 31), "+", false, active)) Zoom(zoom * 1.2f, area.center);
                x += 122;
            }
            if (Button(new Rect(x, 2, 54, 31), "全图", false, active)) Fit(area);
            if (w >= 630)
                Label(new Rect(x + 65, 2, w - saveWidth - x - 80, 31), cards.Count + " 个节点" + (dirty ? "    ·    未保存" : ""),
                    dirty ? Lime : Muted, 13, TextAnchor.MiddleRight);
            return Button(new Rect(w - saveWidth, 2, saveWidth, 31), narrow ? "保存" : "保存行为图", true, active && canSave);
        }

        void Status(Rect row)
        {
            string hint = message;
            if (wiring != null) hint = "选择" + TypeName(socket?.Kind ?? wiring.Output) + (socket == null ? "输入端" : "输出端") + "    ·    Esc 取消连线";
            if (hint == "") hint = row.width < 620 ? "拖动端口连线    ·    右键断线    ·    Ctrl + 滚轮缩放" :
                "拖动端口连线    ·    右键断线    ·    拖空白平移    ·    滚轮滚动    ·    Ctrl + 滚轮缩放";
            if (row.width > 500)
            {
                Label(new Rect(row.xMax - 104, row.y, 50, row.height), "▪ 数值", Mint);
                Label(new Rect(row.xMax - 48, row.y, 48, row.height), "▪ 颜色", Peach);
                row.width -= 110;
            }
            Label(row, hint, message == "" && wiring == null ? Muted : Lime);
        }

        public void Draw(JObject graph, JObject evt, JObject catalog, Action<JObject> save)
        {
            var frame = GUILayoutUtility.GetRect(0, 0, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            control = GUIUtility.GetControlID(FocusType.Keyboard);
            if (graph == null) return;
            Bind(graph, evt, catalog);
            // GetRect only reserves space in Layout. Keep the same control order for text input.
            if (Event.current.type == EventType.Layout) frame = new Rect(0, 0, 800, 500);
            if (frame.width < 1 || frame.height <= Bar + Footer) return;
            var area = new Rect(0, 0, frame.width, frame.height - Bar - Footer);
            if (fit && Event.current.type != EventType.Layout) Fit(area);
            if (text == null) text = new GUIStyle(GUI.skin.label) {
                normal = { textColor = Color.white }, hover = { textColor = Color.white },
                padding = new RectOffset(), wordWrap = false, richText = false, clipping = TextClipping.Clip
            };
            var color = GUI.color;
            var content = GUI.contentColor;
            bool submit;
            GUI.BeginGroup(frame);
            try
            {
                GUI.contentColor = Color.white;
                Keys();
                submit = Toolbar(area, save != null);
                GUI.BeginGroup(new Rect(0, Bar, area.width, area.height));
                try
                {
                    if (GUI.enabled && popup == Popup.None) Pointer(area);
                    Paint(area);
                    if (popup != Popup.None) Dialog(area);
                }
                finally { GUI.EndGroup(); }
                Status(new Rect(0, frame.height - Footer, frame.width, Footer));
            }
            finally
            {
                GUI.EndGroup();
                GUI.contentColor = content;
                GUI.color = color;
            }
            if (submit)
            {
                wiring = null;
                save(graph);
            }
        }
    }
}
