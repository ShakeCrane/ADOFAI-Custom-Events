#if PEV_DIAGNOSTICS
using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using PEV.Contracts.Storage;
using PEV.Editor;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Diagnostics
{
    internal static class EditorProbes
    {
        // V2Harness calls this on the main thread before opening its first chart.
        internal static void Run(Action<string, bool, string> record)
        {
            const string name = "V2-EDITOR-REGISTRATION";
            try { ProbeRegistration(); }
            catch (Exception e) { record(name, false, e.ToString()); return; }
            record(name, true, "collision, publication, Choice labels, draft validation and unload");
        }

        private static void Assert(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void ProbeRegistration()
        {
            Assert(EventRegistry.All.Count == 0, "must run before opening a chart");
            const string json = "{schema:2,version:'1',id:'test.slots',runtime:{script:'main.js'}," +
                "preferredSlot:2,allowFirstFloor:false,params:[{name:'count',type:'Int',default:1,order:9}," +
                "{name:'mode',type:'Choice',options:['One','Two'],default:'One',order:1}]}";
            var action = EventManifest.ParsePackage(json, "slots.event", out var error)?.Single();
            Assert(action != null, error);
            var left = new EventManifest { PackageId = "a", Id = "com.test.deco.1mtfj24", Kind = EventKind.Decoration, Version = "1", PreferredSlot = 2 };
            var right = new EventManifest { PackageId = "b", Id = "com.test.deco.guy8qf", Kind = EventKind.Decoration, Version = "1", PreferredSlot = 2 };
            var savedInfos = GCS.levelEventsInfo;
            var savedNames = GCS.levelEventTypeString;
            var savedIcons = GCS.levelEventIcons;
            try
            {
                var original = savedInfos[savedNames[LevelEventType.AddDecoration]].propertiesInfo["decorationImage"];
                var native = new LevelEventInfo { name = "AddDecoration", type = LevelEventType.AddDecoration,
                    propertiesInfo = new Dictionary<string, ADOFAI.PropertyInfo>() };
                GCS.levelEventsInfo = new Dictionary<string, LevelEventInfo> { [native.name] = native };
                GCS.levelEventTypeString = new Dictionary<LevelEventType, string> { [native.type] = native.name };
                GCS.levelEventIcons = null;
                var hash = EventRegistry.GetVirtualType(left.Id);
                Assert(hash == EventRegistry.GetVirtualType(right.Id), "fixture no longer collides");
                GCS.levelEventTypeString[hash] = "foreign";
                var occupied = "__pev_" + ((int)hash + 1) + "_amount";
                native.propertiesInfo[occupied] = original;
                left.Params.Add(new ParamSpec { Name = "amount", Type = "Float", Default = 1f });
                right.Params.Add(new ParamSpec { Name = "amount", Type = "Int", Default = 3 });
                EventRegistry.RegisterAll(new[] { action, right, left });
                EventRegistry.PublishToGame();
                var a = EventRegistry.GetVirtualType(left.Id);
                var b = EventRegistry.GetVirtualType(right.Id);
                var ka = DecorationParams.PanelKey(left, "amount");
                var kb = DecorationParams.PanelKey(right, "amount");
                Assert(a != hash && b != hash && a != b && ka != kb && ka != occupied, "host or peer collision");
                Assert(native.propertiesInfo[ka].type == PropertyType.Float && native.propertiesInfo[kb].type == PropertyType.Int,
                    "decoration control metadata aliased");
                EventRegistry.PublishToGame();
                Assert(native.propertiesInfo.Count == 3, "duplicate publication");
                var type = EventRegistry.GetVirtualType(action.Id);
                var info = GCS.levelEventsInfo[GCS.levelEventTypeString[type]];
                Assert(info.allowFirstFloor == false && info.propertiesInfo.Keys.First() == "mode" && info.propertiesInfo["mode"].enumType?.IsEnum == true,
                    "action metadata did not match requested placement/order/Choice");
                var mode = info.propertiesInfo["mode"];
                foreach (var option in action.OrderedParams.First().OptionLabels)
                    Assert(RDString.GetEnumValue(mode.enumTypeString, option.Key) == option.Key, "missing bare Choice caption: " + option.Key);
                var draft = new LevelEvent(1, type);
                var before = draft.GetData().ToArray();
                foreach (var invalid in new Dictionary<string, object>[] {
                    new Dictionary<string, object> { ["count"] = 3, ["missing"] = 1 },
                    new Dictionary<string, object> { ["count"] = 1.5 },
                    new Dictionary<string, object> { ["mode"] = "Unknown" } })
                {
                    bool rejected = false;
                    try { EditorHostImpl.PrepareRow(draft, action, invalid); }
                    catch (ArgumentException) { rejected = true; }
                    Assert(rejected && draft.GetData().SequenceEqual(before) && !LevelStorage.TryGetData(draft, out _), "invalid draft had side effects");
                }
                var data = EditorHostImpl.PrepareRow(draft, action, new Dictionary<string, object> { ["count"] = 7 });
                Assert((int)draft["count"] == 7 && draft["mode"].ToString() == "One" && !data.Raw.ContainsKey("mode"), "default persisted or bad initial value");
                native.propertiesInfo[kb] = original;
                GCS.levelEventTypeString[b] = "replacement";
                EventRegistry.ClearChart();
                Assert(GCS.levelEventsInfo.Count == 1 && GCS.levelEventTypeString[hash] == "foreign" &&
                    GCS.levelEventTypeString[b] == "replacement" && !GCS.levelEventTypeString.ContainsKey(a) &&
                    !native.propertiesInfo.ContainsKey(ka) && native.propertiesInfo[kb] == original &&
                    native.propertiesInfo[occupied] == original, "unload removed host data or left package metadata");
            }
            finally
            {
                EventRegistry.ClearChart();
                GCS.levelEventsInfo = savedInfos;
                GCS.levelEventTypeString = savedNames;
                GCS.levelEventIcons = savedIcons;
            }
        }
    }
}
#endif
