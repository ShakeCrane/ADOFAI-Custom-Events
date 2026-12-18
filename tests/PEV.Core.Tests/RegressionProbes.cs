using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Bridge;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Loading;
using PEV.Model;
using PEV.Output;
using PEV.Registry;
using PEV.Runtime;
using PEV.Storage;
using UnityEngine;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void Check(string label, Func<string> counterexample)
        {
            InitReflection(); ResetCoreState();
            try
            {
                string reason = counterexample();
                if (reason == null) { ++_passed; Console.WriteLine("OK       " + label); }
                else { ++_failed; Console.WriteLine("FAIL     " + label + ": " + reason); }
            }
            catch (Exception ex) { ++_failed; Console.WriteLine("ERROR    " + label + ": " + ex); }
            finally { ResetCoreState(); }
        }
        private static LevelData Row(EventManifest m, string paramJson, string uid = "u", string version = null)
        {
            var l = CreateMinimalLevelData();
            var j = new JObject { ["id"] = m.Id, ["pkg"] = m.PackageId, ["uid"] = uid, ["v"] = version ?? m.Version, ["p"] = JObject.Parse(paramJson) };
            l.levelEvents.Add(CreateCommentEvent(1, "@PEV2 " + j.ToString(Newtonsoft.Json.Formatting.None)));
            return l;
        }
        private static EventManifest SampleId(string id)
        {
            string folder = id == "pev.pulse" ? "Pulse.event" : "ScreenShake.event";
            string path = Path.Combine("src", "Events", folder, "manifest.json");
            var defs = EventManifest.ParsePackage(File.ReadAllText(path), path, out string err);
            if (defs == null || defs[0].Id != id) throw new Exception(err ?? "Missing sample");
            var m = defs[0];
            RegisterEventOffline(m);
            var info = GCS.levelEventsInfo[((int)EventRegistry.GetVirtualType(m.Id)).ToString()];
            foreach (var p in m.Params)
            {
                var pi = MakeProp(p.Name, (PropertyType)Enum.Parse(typeof(PropertyType), p.Type), p.Default);
                pi.value_default = ParamCoercion.Coerce(pi, p.Default);
                info.propertiesInfo[p.Name] = pi;
            }
            return m;
        }
        private static LevelEvent CopyLikeEditor(LevelEvent src, out bool intercepted)
        {
            var prefix = typeof(LevelStorage.LevelEventCopyShallowPatch).GetMethod("Prefix", BindingFlags.NonPublic|BindingFlags.Static);
            object[] args = {src, null};
            intercepted = !(bool)prefix.Invoke(null, args);
            var copy = intercepted ? (LevelEvent)args[1] : src.CopyShallow();
            if (!intercepted) LevelStorage.PropagateCopy(src, copy);
            copy.floor = 1;
            PEV.Editor.EditorIntegration.CopyEventPatch.Postfix(src, 1, copy);
            return copy;
        }
        private static string TestMissing(string id, bool save)
        {
            var m = SampleId(id);
            var l = Row(m, "{}");
            Assert(LevelStorage.Restore(l).Restored == 1, "setup");
            var ev = l.levelEvents[0];
            var clip = CopyLikeEditor(ev, out _);
            EventRegistry.ClearChart(); LevelStorage.Clear();
            if (save)
            {
                var rows = new List<Dictionary<string, object>> { ev.Encode() };
                var root = new Dictionary<string, object> { ["actions"] = rows };
                try { EncodePatch.Prefix(l); EncodePatch.Postfix(l, ref root); }
                catch (InvalidOperationException) { return null; }
                return rows[0]["eventType"].ToString() == "EditorComment" ? null : "unbaked eventType=" + rows[0]["eventType"];
            }
            try
            {
                var paste = CopyLikeEditor(clip, out bool guarded);
                return guarded && paste.eventType == LevelEventType.EditorComment && paste.GetString("comment").Contains(id) ? null : "no portable carrier";
            }
            catch (KeyNotFoundException) { return "type=" + (int)ev.eventType + "; CopyShallow threw KeyNotFoundException"; }
        }
        private static string RawRound(string key, string json)
        {
            var m = SampleId("pev.screen-shake");
            var l = Row(m, "{" + key + ":" + json + "}");
            var s = LevelStorage.Restore(l);
            var rows = new List<Dictionary<string, object>> { EncodeStubRow(l) };
            LevelStorage.Bake(l, rows);
            var p = JObject.Parse(rows[0]["comment"].ToString().Substring(6))["p"][key];
            return JToken.DeepEquals(JToken.Parse(json),p) ? null : $"restored={s.Restored}; {key}: {json} -> {p?.ToString(Newtonsoft.Json.Formatting.None)}";
        }
        private static EventManifest Upgrade()
        {
            var m = RegisterAuditManifest();
            m.AssemblySha256 = new string('B', 64);
            var field = typeof(ChartPackages).GetField("ActivePackages", BindingFlags.Static|BindingFlags.NonPublic);
            ((List<ChartPackages.LoadedPackage>)field.GetValue(null)).Add(new ChartPackages.LoadedPackage {
                PackageId = AuditPkg, Primary = m, NativeModule = new FaultGuardedModule(AuditPkg, new RenameSpeedToVelocityMigrator())
            });
            return m;
        }
        private static string Mixed(bool badFirst)
        {
            var m = Upgrade();
            RegisterEventOffline(PlaceholderEvent.Build());
            var l = Row(m, badFirst ? "{speed:'fast'}" : "{speed:99}", "1", "1.0.0");
            l.levelEvents.Add(Row(m, badFirst ? "{speed:99}" : "{speed:'fast'}", "2", "1.0.0").levelEvents[0]);
            var st = new ChartDependencies.State();
            st.Entries.Add(new ChartDependencies.Entry { PackageId = AuditPkg, Version = "1.0.0", Sha256 = new string('A',64), File = "audit.event" });
            ChartDependencies.Set(l, st);
            var s = LevelStorage.Restore(l);
            Assert(s.Restored == 0 && s.Placeholders == 2, "partial migration committed");
            var rows = l.levelEvents.Select(e => new Dictionary<string, object> { ["eventType"] = ((int)e.eventType).ToString(), ["floor"] = 1 }).ToList();
            LevelStorage.Bake(l, rows);
            var root = new Dictionary<string, object>();
            ChartDependencies.Write(l, root);
            LevelStorage.Clear();
            var next = CreateMinimalLevelData();
            foreach (var row in rows) next.levelEvents.Add(CreateCommentEvent(1, (string)row["comment"]));
            var deps = ChartDependencies.Read(root);
            ChartDependencies.Set(next, deps);
            var r = LevelStorage.Restore(next);
            var dependency = deps.Entries.Single();
            Assert(dependency.Version == "1.0.0" && dependency.Sha256 == new string('A',64), "lock changed");
            Assert(rows.All(row => JObject.Parse(((string)row["comment"]).Substring(6))["p"]["speed"] != null), "source lost");
            return r.Restored == 0 && r.Placeholders == 2 ? null : "partial migration after reopening";
        }
        private static string CopyOld()
        {
            var old = new EventManifest {Id=AuditId, PackageId=AuditPkg, Version="1.0.0", SourcePath="audit.event", Tier=RuntimeTier.Native};
            old.Params.Add(new ParamSpec {Name="speed", Type="Int", Default=1});
            RegisterEventOffline(old);
            GCS.levelEventsInfo[((int)EventRegistry.GetVirtualType(old.Id)).ToString()].propertiesInfo["speed"] = MakeProp("speed",PropertyType.Int,1);
            var l = Row(old,"{speed:99}");
            Assert(LevelStorage.Restore(l).Restored == 1,"setup");
            var clip = CopyLikeEditor(l.levelEvents[0], out _);
            EventRegistry.ClearChart(); LevelStorage.Clear();
            Upgrade();
            var target = CreateMinimalLevelData();
            var paste = CopyLikeEditor(clip, out _);
            target.levelEvents.Add(paste);
            LevelStorage.EnsureUniqueIdentities(target);
            var snap = LevelStorage.CollectSnapshots(target, AuditPkg).SingleOrDefault();
            if (snap == null)
            {
                var raw = paste.GetString("comment");
                return raw != null && raw.Contains("speed") && raw.Contains("99") ? null : "missing portable copy";
            }
            if (snap.GetInt("velocity",-1)==99 && snap.Version == "2.0.0") return null;
            return $"version={snap.Version}, speed={snap.GetInt("speed",-1)}, velocity={snap.GetInt("velocity",-1)}; restore from chart would give velocity=99";
        }
        private static string CopyLiveEdit()
        {
            var m = RegisterAuditManifest();
            var l = Row(m,"{velocity:11}");
            Assert(LevelStorage.Restore(l).Restored == 1,"setup");
            l.levelEvents[0]["velocity"] = 77;
            var clip = CopyLikeEditor(l.levelEvents[0],out _);
            Assert(Convert.ToInt32(clip["velocity"])==77,"clipboard not copied");
            EventRegistry.ClearChart(); LevelStorage.Clear();
            var paste = CopyLikeEditor(clip,out _);
            var p = JObject.Parse(paste.GetString("comment").Substring(6));
            return (int)p["p"]["velocity"] == 77 ? null : "live clipboard=77, missing-provider payload="+p["p"]["velocity"];
        }
        private static string Inactive(bool other)
        {
            var m = RegisterAuditManifest(); var l = Row(m,"{velocity:11}");
            LevelStorage.Restore(l);
            var ev = l.levelEvents[0];
            Assert(LevelStorage.TryCreateMutation(ev,out var e,out _),"setup");
            if (!other) l.levelEvents.RemoveAll(x=>x.floor==1);
            else LevelStorage.EnsureUniqueIdentities(CreateMinimalLevelData());
            bool b = e.TrySet("velocity",22,out _);
            return b==other ? null : $"in chart={l.levelEvents.Contains(ev)}, IsAlive={e.IsAlive}, TrySet={b}";
        }
        private static LevelData Deco()
        {
            var m = RegisterAuditManifest(); m.Kind=EventKind.Decoration;
            var info=(LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
            var type=LevelEventType.AddDecoration; string key=DecorationParams.PanelKey(m,"velocity");
            info.type=type; info.name="AddDecoration"; info.isDecoration=true;
            info.propertiesInfo=new Dictionary<string, ADOFAI.PropertyInfo>{
                ["decorationImage"]=MakeProp("decorationImage",PropertyType.String,""),
                ["maskingTarget"]=MakeProp("maskingTarget",PropertyType.String,""),
                [key]=MakeProp(key,PropertyType.Int,5)
            };
            GCS.levelEventTypeString[type]=info.name; GCS.levelEventsInfo[info.name]=info;
            var ev = new LevelEvent(1,type);
            ev["decorationImage"]=m.DecorationMarker;
            ev["maskingTarget"]="pev2:"+Row(m,"{velocity:11}").levelEvents[0].GetString("comment").Substring(6);
            var l=CreateMinimalLevelData(); ((List<LevelEvent>)l.decorations).Add(ev); // skip Unity UI notification
            Assert(LevelStorage.Restore(l).Restored==1 && ev.IsDecoration,"setup deco");
            return l;
        }
        private static string DecoPaste()
        {
            var l=Deco(); var ev=l.decorations[0]; var clip=ev.Copy(); LevelStorage.PropagateCopy(ev,clip);
            LevelStorage.Clear(); EventRegistry.ClearChart();
            var m = RegisterAuditManifest("other.pkg"); m.Kind=EventKind.Decoration;
            var target=CreateMinimalLevelData();
            var p = clip.Copy(); LevelStorage.PropagateCopy(clip,p); ((List<LevelEvent>)target.decorations).Add(p);
            LevelStorage.EnsureUniqueIdentities(target);
            int count=LevelStorage.CollectSnapshots(target,"other.pkg").Count;
            if (!LevelStorage.TryCreateMutation(p,out var edit,out var manifest)) return null;
            bool wrote=edit.TrySet("velocity",66,out _);
            LevelStorage.SyncDecorations(target);
            Assert(DecorationCarrier.TryUnpack(p.GetString("maskingTarget"),out var data),"not packed");
            return !wrote ? null : $"snapshots={count}, selected manifest={manifest.PackageId}, saved pkg={data.PackageId}, velocity={data.Raw["velocity"]}";
        }
        private sealed class CaptureRun : IEventRuntime
        {
            internal readonly List<string> calls=new List<string>();
            public void OnTrigger(IParamSnapshot x,TriggerContext c) => calls.Add(x.Uid.Value);
            public void Dispose(){}
            public void OnCompileChart(IChartCompiler c,IReadOnlyList<IParamSnapshot> i){}
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> i){}
            public void OnFrameUpdate(FrameContext c){}
            public void OnLateUpdate(FrameContext c){}
            public void OnPauseChanged(bool p){}
            public void OnRewind(RewindContext c){}
        }
        private static string Ordered(bool split)
        {
            var a=RegisterAuditManifest("pkg.a","ev.a"); var b=RegisterAuditManifest("pkg.b","ev.b");
            var l=Row(a,"{}","A1");
            l.levelEvents.Add(Row(split?b:a,"{}","B1").levelEvents[0]);
            l.levelEvents.Add(Row(a,"{}","A2").levelEvents[0]);
            Assert(LevelStorage.Restore(l).Restored==3,"order setup");
            var snapshots = LevelStorage.CollectSnapshots(l);
            var schedule = new TriggerSchedule(snapshots);
            var rt = new CaptureRun();
            foreach (var m in split ? new[] { a, b } : new[] { a })
                schedule.Add(rt, snapshots.Where(s => s.PackageId == m.PackageId));
            schedule.Reset(null);
            var frame = new FrameContext(1, 1, 1, 0, 0, 1, 120, 1, false);
            schedule.Dispatch(frame);
            schedule.Dispatch(frame); // frame repeats must not double fire
            return string.Join(",",rt.calls)=="A1,B1,A2" ? null : "chart=A1,B1,A2; dispatched="+string.Join(",",rt.calls);
        }
        private static string OwnerCollision()
        {
            string child=FaultGuardedModule.NextScopedOwner("pkg.a","rt");
            if(!EventManifest.IsValidPackageId(child)) return null;
            var arb=GameControlArbitratorHost.Instance;
            using(var h=arb.SetOverride(child,"test.application.value",23,1)) // second package uses its own valid id
            {
                Assert(arb.TryGetEffective("test.application.value",out _),"setup");
                ResourceScopeRegistry.CleanupOwner(child);
                return arb.TryGetEffective("test.application.value",out _) ? null : $"valid package id = other runtime owner = {child}; registration removed";
            }
        }
        private sealed class ExportFailure : IPevEventModule,IExportAssetProvider
        {
            public void Initialize(IPackageContext p,ICoreServices c){}
            public IEventRuntime CreateRuntime(IRuntimeSession s)=>null;
            public IEditorPreviewSession CreateEditorPreview(IEditorHost h)=>null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost h)=>null;
            public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances) => throw new IOException("offline provider test");
            public void Dispose(){}
        }
        private static string NativeDecoOnly(string path)
        {
            Assert(EventRegistry.All.Count==0,"requires empty registry");
            var type=LevelEventType.AddDecoration;
            var info=(LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
            info.name=type.ToString(); info.type=type; info.isDecoration=true;
            info.propertiesInfo=new Dictionary<string, ADOFAI.PropertyInfo>{
                ["decorationImage"]=MakeProp("decorationImage",PropertyType.String,""),
                ["maskingTarget"]=MakeProp("maskingTarget",PropertyType.String,"")
            };
            GCS.levelEventTypeString[type]=info.name; GCS.levelEventsInfo[info.name]=info;
            var ev=new LevelEvent(1,type);
            ev["decorationImage"]=path; ev["maskingTarget"]="";
            var level=CreateMinimalLevelData(); ((List<LevelEvent>)level.decorations).Add(ev);
            var summary=LevelStorage.Restore(level);
            return summary.Problems.Count==0 && summary.Placeholders==0 && summary.Restored==0 ? null : string.Join(";",summary.Problems);
        }
        private static void RunRegressionProbes()
        {
            Check("C01 Pulse portable copy", () => TestMissing("pev.pulse", false));
            Check("C02 Pulse save guard", () => TestMissing("pev.pulse", true));
            Check("P01 ScreenShake portable copy", () => TestMissing("pev.screen-shake", false));
            Check("P02 ScreenShake save guard", () => TestMissing("pev.screen-shake", true));
            Check("C03 known tile", () => RawRound("target", "[7,'ThisTile']"));
            Check("P03 unknown tile origin", () => RawRound("target", "[7,'MissingRef']"));
            Check("P04 explicit null", () => RawRound("strength", "null"));
            Check("P05 large finite float", () => RawRound("strength", "3.401e38"));
            Check("C04 mixed versions valid first", () => Mixed(false));
            Check("P06 mixed versions invalid first", () => Mixed(true));
            Check("P07 clipboard across trusted upgrade", CopyOld);
            Check("P08 live host edit then copy with missing provider", CopyLiveEdit);
            Check("P09 overwrite removal", () => Inactive(false));
            Check("P10 index a different level", () => Inactive(true));
            Check("P11 mutation exact Int", () => {
                var m = RegisterAuditManifest(); var l = Row(m,"{velocity:11}"); LevelStorage.Restore(l);
                Assert(LevelStorage.TryCreateMutation(l.levelEvents[0],out var e,out _),"setup");
                return e.TrySet("velocity",1.5,out _) ? "accepted 1.5 as "+e.GetInt("velocity") : null;
            });
            Check("P12 distinct decoration keys", () => {
                var a = new EventManifest { Id = "com.test.deco.1mtfj24", Kind=EventKind.Decoration };
                var b = new EventManifest { Id = "com.test.deco.guy8qf", Kind=EventKind.Decoration };
                string key = DecorationParams.PanelKey(a,"amount");
                return key==DecorationParams.PanelKey(b,"amount") ? a.Id+" and "+b.Id+" -> "+key : null;
            });
            Check("P13 native dependency vs script", () => {
                var m = SampleId("pev.screen-shake"); var l = Row(m,"{}");
                var st = new ChartDependencies.State();
                st.Entries.Add(new ChartDependencies.Entry { PackageId=m.PackageId, Version=m.Version, Sha256=new string('A',64), File="A.event" });
                ChartDependencies.Set(l,st);
                var r = LevelStorage.Restore(l);
                var root = new Dictionary<string,object>(); ChartDependencies.Write(l,root);
                var saved = ChartDependencies.Read(root).Entries.Single();
                return r.Placeholders!=1 || saved.Sha256!=st.Entries[0].Sha256 ? $"restored={r.Restored}, saved sha='{saved.Sha256}'" : null;
            });
            Check("P14 decoration cross-provider mutation", DecoPaste);
            Check("P15 injected dropped decoration", () => {
                var l = Deco();
                var root = new Dictionary<string,object> { ["decorations"]=new List<Dictionary<string,object>>(), ["actions"]=new List<Dictionary<string,object>>() };
                try { EncodePatch.Prefix(l); EncodePatch.Postfix(l,ref root); }
                catch(InvalidOperationException) {return null;}
                return "1 live, 0 encoded; no guard";
            });
            Check("P16 validly parsed action param eventType", () => {
                string json = "{schema:2,version:'2.0.0',id:'com.test.names',kind:'action',runtime:{tier:'script',script:'main.js'},params:[{name:'eventType',type:'String',default:'foo'}]}";
                var ms=EventManifest.ParsePackage(json,"names.event",out _);
                if(ms==null) return null;
                var m=ms[0]; RegisterEventOffline(m);
                var info=GCS.levelEventsInfo[((int)EventRegistry.GetVirtualType(m.Id)).ToString()];
                info.propertiesInfo["eventType"].encode=true; // ADOFAI.PropertyInfo default if encode was omitted
                var l=Row(m,"{eventType:'Twirl'}"); LevelStorage.Restore(l);
                var rows=new List<Dictionary<string,object>>{l.levelEvents[0].Encode()};
                string before=(string)rows[0]["eventType"];
                try { LevelStorage.Bake(l,rows); }
                catch(InvalidOperationException) { return "host row eventType="+before+"; save aborted"; }
                return (string)rows[0]["eventType"]=="EditorComment"?null:"wrong saved type="+rows[0]["eventType"];
            });
            Check("P17 unsupported chart schema", () => {
                var m=RegisterAuditManifest(); var l=Row(m,"{velocity:11}");
                var st=ChartDependencies.Read(new Dictionary<string,object>{["pev"]=new Dictionary<string,object>{["schema"]=123}});
                Assert(st.Error!=null && st.OpaqueRoot!=null,"setup schema"); ChartDependencies.Set(l,st);
                var r=LevelStorage.Restore(l);
                bool w=LevelStorage.TryCreateMutation(l.levelEvents[0],out var mut,out _) && mut.TrySet("velocity",33,out _);
                return w ? $"{st.Error}, restored={r.Restored}, editable=True" : null;
            });
            Check("C05 single runtime order",()=>Ordered(false));
            Check("P18 global chart order",()=>Ordered(true));
            Check("P19 package and scoped owner separation",OwnerCollision);
            Check("P20 action tag persistence", () => {
                var m=RegisterAuditManifest(); var l=Row(m,"{}"); LevelStorage.Restore(l);
                l.levelEvents[0]["tag"]="user-tag"; // same write as EditorHostImpl.SetTag, no UI
                Assert(LevelStorage.CollectSnapshots(l).Single().Tag=="user-tag","tag setup");
                var rows=new List<Dictionary<string,object>>{l.levelEvents[0].Encode()}; LevelStorage.Bake(l,rows);
                var next=CreateMinimalLevelData(); next.levelEvents.Add(CreateCommentEvent(1,(string)rows[0]["comment"]));
                LevelStorage.Clear(); LevelStorage.Restore(next);
                return LevelStorage.CollectSnapshots(next).Single().Tag=="user-tag" ? null : "tag was visible before encode, absent on reload";
            });
            Check("P21 malformed payload suffix", () => {
                var m=RegisterAuditManifest(); var l=Row(m,"{velocity:11}");
                l.levelEvents[0]["comment"]=l.levelEvents[0].GetString("comment")+" trailing";
                var r=LevelStorage.Restore(l);
                var rows=new List<Dictionary<string,object>>{EncodeStubRow(l)}; LevelStorage.Bake(l,rows);
                return r.Restored==0 && rows[0]["comment"].ToString().EndsWith(" trailing") ? null : "invalid suffix accepted or lost";
            });
            Check("P22 export failure distinguishable from empty", () => {
                using(var g=new FaultGuardedModule(AuditPkg,new ExportFailure())) {
                    var reqs=g.CollectExportAssets(Array.Empty<IParamSnapshot>());
                    return reqs == null && !g.Faulted ? null : "failed export was accepted or disabled unrelated hooks";
                }
            });
            Check("P23 decoration submitted as tile action", () => {
                var type=LevelEventType.AddObject;
                var info=(LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
                info.name=type.ToString(); info.type=type; info.isDecoration=true;
                info.propertiesInfo=new Dictionary<string,ADOFAI.PropertyInfo>();
                GCS.levelEventsInfo[info.name]=info; GCS.levelEventTypeString[type]=info.name;
                var list=new List<LevelEvent>();
                var comp=new ChartCompilerHost(3,new HashSet<int>(),list);
                bool ok=comp.EmitNativeEvent(1,info.name,null,out _);
                return ok || list.Count!=0 ? "isDecoration=true, compiler returned true" : null;
            });
            Check("C06 plain chart: art/logo.png",()=>NativeDecoOnly("art/logo.png"));
            Check("P24 plain chart: pev/logo.png",()=>NativeDecoOnly("pev/logo.png"));
            Check("P25 effective control matches actual arbitration",()=>{
                var h=GameControlArbitratorHost.Instance;
                string key=PEV.Contracts.Arbitration.ControlKeys.InputLocked;
                using(h.SetOverride("owner.low",key,true,1))
                using(h.SetOverride("owner.high",key,"bad",2)) {
                    bool actual=GameControlArbitratorHost.IsInputLocked();
                    bool found=h.TryGetEffective(key,out var seen);
                    return found && actual && Equals(seen,actual)? null : $"reported={seen}, applied={actual}";
                }
            });
        }
    }
}
