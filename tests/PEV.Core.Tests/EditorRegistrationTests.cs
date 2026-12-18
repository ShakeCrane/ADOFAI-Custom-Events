using System;
using System.Linq;
using PEV.Contracts.Storage;
using PEV.Editor;
using PEV.Loading;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void Test_EditorRegistrationAndPlacement()
        {
            const string json = "{schema:2,version:'1',id:'test.slots',runtime:{script:'main.js'}," +
                "preferredSlot:2,allowFirstFloor:false,params:[{name:'count',type:'Int',default:1,order:9}," +
                "{name:'mode',type:'Choice',options:['One','Two'],default:'One',order:1}]}";
            var action = EventManifest.ParsePackage(json, "slots.event", out var error)?.Single();
            Assert(action != null, error);
            foreach (string key in new[] { "floor", "ACTIVE", "visible", "locked", "selectTarget", "__pev_injected" })
                Assert(EventManifest.ParsePackage(json.Replace("'count'", "'" + key + "'"), "slots.event", out _) == null, key);
            Assert(!EditorHostImpl.AllowsFloor(action, -1, 3) && !EditorHostImpl.AllowsFloor(action, 0, 3) &&
                EditorHostImpl.AllowsFloor(action, 2, 3) && !EditorHostImpl.AllowsFloor(action, 3, 3), "placement bounds");
            var left = new EventManifest { PackageId = "a", Id = "com.test.deco.1mtfj24", Kind = EventKind.Decoration, Version = "1", PreferredSlot = 2 };
            var right = new EventManifest { PackageId = "b", Id = "com.test.deco.guy8qf", Kind = EventKind.Decoration, Version = "1", PreferredSlot = 2 };
            var append = new EventManifest { PackageId = "a", Id = "a.auto" };
            var requests = new[] { action, append, right, left };
            var slots = ChartEventPalette.PlanSlots(new[] { 1, 2, 4 }, requests).ToArray();
            Assert(slots.SequenceEqual(ChartEventPalette.PlanSlots(new[] { 4, 1, 2 }, Enumerable.Reverse(requests))) &&
                slots.Select(s => s.Manifest).SequenceEqual(new[] { left, right, action, append }) &&
                slots.Select(s => s.Slot).SequenceEqual(new[] { 3, 5, 6, 7 }), "vanilla priority or unstable collision order");

            Assert(EventRegistry.GetVirtualType(left.Id) == EventRegistry.GetVirtualType(right.Id) &&
                DecorationParams.PanelKey(left, "amount") != DecorationParams.PanelKey(right, "amount"), "offline panel key collision");
            var mode = action.OrderedParams.First();
            Assert(mode.Name == "mode" && mode.OptionLabels[0].ResolveLabel("ChineseSimplified") == "One",
                "bare Choice caption must fall back to the option name");
            var localized = new OptionSpec { Key = "Two", Value = { ["English"] = "Second", ["ChineseSimplified"] = "第二" } };
            Assert(localized.ResolveLabel("Japanese") == "Second" && localized.ResolveLabel("ChineseTraditional") == "第二",
                "partial translations must use the same fallback as parameter labels");

            TestPreviewRows();
        }

        private static void TestPreviewRows()
        {
            var script = new EventManifest { Tier = RuntimeTier.Hybrid, Id = "script", ScriptEntry = "one.js" };
            var package = new ChartPackages.LoadedPackage { PackageId = "mix", Primary = script,
                Events = { script, new EventManifest { Id = "native" } } };
            IParamSnapshot Row(string id, bool enabled, string owner = "mix")
            {
                var ev = CreateCommentEvent(1, "");
                ev.active = enabled;
                return new ParamSnapshotImpl(ev, new EventInstanceData { Id = id, PackageId = owner }, null);
            }

            var native = Row("native", true);
            var on = Row("script", true);
            var off = Row("script", false);
            var rows = new EditorPreviewHost.PreviewRows(package, new[] { native, off, on, Row("script", true, "other") });
            Assert(rows.For(null).SequenceEqual(new[] { native, on }) && rows.For("ONE.js").Single() == on,
                "single-script preview received disabled, native-only or foreign rows");
            var selection = new EditorPreviewHost.PreviewRows(package, new[] { off, native });
            Assert(selection.For("one.js").Count == 0 && selection.For(null).Single() == native,
                "empty script selection fell back to package rows");
        }
    }
}
