# Studio 2.1.0 本地验收证据

> **历史文档（2027-01-01 审计后）**：本文是旧版本的评估/证据，不代表当前 3.0.0 状态或承诺。当前唯一开发者契约是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)。


记录来自同一台 Windows 主机。命令输出去掉行尾空格与空白尾行。实机日志按下列范围摘录。

## 分发文件 SHA-256

```text
23148B8A719D6B30B046578567A2E4B7F1B3BBD9FAF0ECB30FE6B05B9ACF14E6  studio\dist\PEV.Studio.zip
3A2709FF63971E2CC56636B44C02359EE543CCCDE87E3ADCCE08A2D53E01431E  PEV.Studio/AI-EVENT-SPEC.md
CF89BED484731370D958AC9D641DBB13D5F621D141F53C9D259B7EC0B80D4807  PEV.Studio/Info.json
6F1E622C82A380075843BB084A7EC3B1F1D12A4A02526D75E78B0924A860AA75  PEV.Studio/LICENSE
740EBA8FC8AACFD279F0A6D062488D9506E8C14964F168919E188758A300C84B  PEV.Studio/PEV.Studio.dll
05644302A1F01E931ACBD821CD944B64FD73A57AA47544AC00F852CFFB5DF423  PEV.Studio/README.md
779BF2B03BF14D23D101001A0BC0E74E2EDF082957162E45FD2BE8F8B46887A1  PEV.Studio/SHOWCASE.md
63DCF35629E1AB02817A2EF3A41069045BAC6E99B1FA89E4FEBFEF84590C22CD  PEV.Studio/studio/server/bridge.mjs
6710414B012778DB409F881AA4E7ABA91E25B551ED944C1255D7AB9E3FBD8B37  PEV.Studio/studio/server/mcp.mjs
2F87B36462D4B2ADA122CABE45CCA1FE3B1E92982C86AAE25E09AC16C2C8D579  PEV.Studio/studio/server/pack.py
386C970923F312BA87BBFF443B85F3CFA14C81032A86E6A114474DD396FE1472  PEV.Studio/template-events/BlackHole.event
923B32BB669B8F84C4B510539335654D4F7A85C53E31180AF5EB1570E0FC2425  PEV.Studio/template-events/CameraWarp.event
0D29E28D3CFB1C592F3B587D82C5253BB22020CE7197C01F9568B7CC019C45E4  PEV.Studio/template-events/ColorGrading.event
3BF4D4A0C5D3E31EFA98BA2FB31D0D007C8178AB09AB78BDBA07D1F3DE502D98  PEV.Studio/template-events/NoiseField.event
29C69EA883A77C093171C8A5DDD500023E26D4FAEA38AFDA25FD9BD85D2C6D6A  PEV.Studio/template-events/Pulse.event
61F9B527BD996B2E23FD9A0F11D89C938F99B1213DF5FDDA0BE67C3184D88386  PEV.Studio/template-events/ScreenShake.event
72371D5CFCFB322ACF2EA4A850288894750262EEA9C40F992121761BDF1EE299  PEV.Studio/template-events/Video.event
24341ED0901F8D87E1D45E1E469BAFD9499AA235FD4E5181D653D2E25C6C9D94  PEV.Studio/tools/pack_event.py
```

## 修复前，自动化并行，探针输出

```text
START studio
PASS editor initialized
PASS Studio active
PASS F8 window catalog
PASS open
PASS build
已刷新 studio.audit。请选中一块地板，再点击插入。
floors=11
已在地板 1 添加 studio.audit，可撤销。
PASS insert
dirty check 刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。
PASS dirty refused
PASS undo
PASS redo
PASS play
PASS hybrid build
PASS 已放入测试包，尚未加载。请按 F8 收起工坊，在 PEV.Core 中自行决定是否信任原生 DLL。
pending insert studio.hybrid 尚未加载或未获信任。请检查 PEV.Core 提示。
DONE
```

## 修复前，自动化并行，Core 日志前 12 行以内

```text
08:44:46.009  PEV.Core 2.1.0 ready
08:44:59.382  published 2 event types to the editor
08:45:01.812  runtime re-armed for editor playback
08:45:02.308  [studio.audit] ERROR: script faulted in onUpdate; isolated
System.TimeoutException: script execution exceeded 25ms budget
  at PEV.Runtime.ScriptSandbox+BudgetedTimeoutConstraint.Check () [0x00028] in <67a48ea30fb4403f93959bb02f0d5e9e>:0
  at Jint.Engine.CheckAmortizedConstraints () [0x00014] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interop.ObjectWrapper.GetOwnProperty (Jint.Native.JsValue property, Jint.Runtime.Interop.MemberResolutionRequirement requirement, System.Boolean throwOnError) [0x0023c] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interop.ObjectWrapper.Get (Jint.Native.JsValue property, Jint.Native.JsValue receiver) [0x00162] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interpreter.Expressions.JintMemberExpression.ReadAfterOwnMissUncached (Jint.Native.Object.ObjectInstance baseObject, Jint.Native.JsString property, System.Boolean ownMissConfirmed) [0x00081] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interpreter.Expressions.JintMemberExpression.ReadAfterOwnMiss (Jint.Native.Object.ObjectInstance baseObject, Jint.Native.JsString property, System.Boolean ownMissConfirmed) [0x00018] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interpreter.Expressions.JintMemberExpression.ReadFromNonPlainReceiver (Jint.Native.Object.ObjectInstance baseObject, Jint.Native.JsString property) [0x0011f] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
```

## 修复前，单独重测，探针输出

```text
START studio
PASS editor initialized
PASS Studio active
PASS F8 window catalog
PASS open
PASS build
已刷新 studio.audit。请选中一块地板，再点击插入。
floors=11
已在地板 1 添加 studio.audit，可撤销。
PASS insert
dirty check 刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。
PASS dirty refused
PASS undo
PASS redo
PASS play
PASS hybrid build
PASS 已放入测试包，尚未加载。请按 F8 收起工坊，在 PEV.Core 中自行决定是否信任原生 DLL。
pending insert studio.hybrid 尚未加载或未获信任。请检查 PEV.Core 提示。
DONE
```

## 修复前，单独重测，Core 日志前 12 行以内

```text
08:45:30.794  PEV.Core 2.1.0 ready
08:45:44.014  published 2 event types to the editor
08:45:46.306  runtime re-armed for editor playback
08:45:46.570  [studio.audit] ERROR: script faulted in onUpdate; isolated
System.TimeoutException: script execution exceeded 25ms budget
  at PEV.Runtime.ScriptSandbox+BudgetedTimeoutConstraint.Check () [0x00028] in <67a48ea30fb4403f93959bb02f0d5e9e>:0
  at Jint.Engine.CheckAmortizedConstraints () [0x00014] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interop.MethodInfoFunction.TryCall (Jint.Runtime.Interop.MethodDescriptor method, Jint.Native.JsValue[] arguments, System.Object thisObj, Jint.Runtime.Interop.ITypeConverter converter, Jint.Native.JsValue& callResult) [0x002ac] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interop.MethodInfoFunction.Call (Jint.Native.JsValue thisObject, Jint.Native.JsValue[] jsArguments) [0x0007c] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interpreter.Expressions.JintCallExpression.EvaluateInternal (Jint.Runtime.Interpreter.EvaluationContext context) [0x003e8] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interpreter.Expressions.JintExpression.GetValue (Jint.Runtime.Interpreter.EvaluationContext context) [0x00000] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
  at Jint.Runtime.Interpreter.Statements.JintExpressionStatement.ExecuteInternal (Jint.Runtime.Interpreter.EvaluationContext context) [0x0002a] in <a9a5a5ff027b46ff85c40ba0ee7f1201>:0
```

## 预热修复后首次重测，探针输出

```text
START studio
PASS editor initialized
PASS Studio active
PASS F8 window catalog
PASS open
PASS build
已刷新 studio.audit。请选中一块地板，再点击插入。
floors=11
已在地板 1 添加 studio.audit，可撤销。
PASS insert
dirty check 刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。
PASS dirty refused
PASS undo
PASS redo
PASS play
visible overlays=3
PASS hybrid build
PASS 已放入测试包，尚未加载。请按 F8 收起工坊，在 PEV.Core 中自行决定是否信任原生 DLL。
pending insert studio.hybrid 尚未加载或未获信任。请检查 PEV.Core 提示。
DONE
```

## 预热修复后首次重测，Core 日志前 12 行以内

```text
08:46:33.114  PEV.Core 2.1.0 ready
08:46:46.467  published 2 event types to the editor
08:46:48.772  runtime re-armed for editor playback
08:46:50.555  published 2 event types to the editor
08:47:01.133  published 2 event types to the editor
```

## 最终 ZIP，探针输出

```text
START studio
PASS editor initialized
PASS Studio active
project=中文工程
PASS F8 window catalog
PASS open
PASS confirm isolation
PASS build
已刷新 studio.audit。请选中一块地板，再点击插入。
floors=11
已在地板 1 添加 studio.audit，可撤销。
PASS insert
dirty check 刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。
PASS dirty refused
PASS undo
PASS redo
PASS play
visible overlays=3
project=spectrum
PASS F8 window catalog
PASS open
PASS confirm isolation
PASS build
已刷新 studio.spectrum。请选中一块地板，再点击插入。
floors=11
已在地板 1 添加 studio.spectrum，可撤销。
PASS insert
dirty check 刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。
PASS dirty refused
PASS undo
PASS redo
PASS play
visible overlays=5
project=shake
PASS F8 window catalog
PASS open
PASS confirm isolation
PASS build
已刷新 studio.shake。请选中一块地板，再点击插入。
floors=11
已在地板 1 添加 studio.shake，可撤销。
PASS insert
dirty check 刷新会重开谱面并清空撤销历史。请先关闭对话框、手动保存后再试。
PASS dirty refused
PASS undo
PASS redo
PASS play
visible overlays=0
PASS hybrid build
PASS 已放入测试包，尚未加载。请按 F8 收起工坊，在 PEV.Core 中自行决定是否信任原生 DLL。
pending insert studio.showcase 尚未加载或未获信任。请检查 PEV.Core 提示。
DONE
```

## 最终 ZIP，Core 日志前 12 行以内

```text
08:47:41.845  PEV.Core 2.1.0 ready
08:47:55.310  published 2 event types to the editor
08:47:57.636  runtime re-armed for editor playback
08:48:06.017  published 2 event types to the editor
08:48:08.127  runtime re-armed for editor playback
08:48:16.489  published 2 event types to the editor
08:48:18.593  runtime re-armed for editor playback
08:48:20.386  published 2 event types to the editor
08:48:30.971  published 2 event types to the editor
```

## 最终 Unity 日志摘录

```text
[PEV2] PEV.Core 2.1.0 ready
[PEV.Studio] Version '2.1.0'. Loading.
[PEV.Studio] Active.
[PEV.Studio] Loading time 0.03 s.
Startup: Version r150, (2de2e57, 2026/11/03 4:41 AM)
Discord was not initialized: Discord.ResultException: InternalError
[PEV2] published 2 event types to the editor
[PEV2] runtime re-armed for editor playback
[PEV2] published 2 event types to the editor
[PEV2] runtime re-armed for editor playback
[PEV2] published 2 event types to the editor
[PEV2] runtime re-armed for editor playback
[PEV2] published 2 event types to the editor
[PEV2] published 2 event types to the editor
Input System module state changed to: ShutdownInProgress.
Input System module state changed to: Shutdown.
```

## 实机探针关键代码，基于 tests/PEV.GameProbe 的临时副本

```text
{
            while (GCS.levelEventsInfo == null) yield return null;
            yield return new WaitForSecondsRealtime(3f);
            SceneManager.LoadScene("scnEditor");
            yield return Ready();
            editor = ADOBase.editor;
            Require(editor != null && editor.initialized && !editor.isLoading, "editor initialized");
            var mod=UnityModManager.FindMod("PEV.Studio");
            Require(mod.Active,"Studio active");
            var w=AccessTools.Field(mod.Assembly.GetType("PEV.Studio.Plugin"),"window").GetValue(null);
            object Get(string key)=>AccessTools.Field(w.GetType(),key).GetValue(w);
            void Set(string key,object value)=>AccessTools.Field(w.GetType(),key).SetValue(w,value);
            void Invoke(string key,params object[] args)=>AccessTools.Method(w.GetType(),key).Invoke(w,args);
            var play=mod.Assembly.GetType("PEV.Studio.Playtest");
            var install=AccessTools.Method(play,"Install",new[]{typeof(string),typeof(string),typeof(string)});
            var insert=AccessTools.Method(play,"Insert",new[]{typeof(string),typeof(string)});
            foreach(var project in new[]{"中文工程","spectrum","shake"}) {
            Write("project="+project);
            string chart=Location("终测",project,"level.adofai");
            Directory.CreateDirectory(Path.GetDirectoryName(chart));
            File.WriteAllText(chart,new LevelData().Encode());
            editor.OpenLevel(chart);
            yield return Ready();
            Set("Visible",true);
            yield return new WaitForSecondsRealtime(2);
            Require(Get("catalog")!=null,"F8 window catalog "+Get("error"));
            Invoke("Open",project);
            yield return new WaitForSecondsRealtime(1);
            Require(Get("snapshot")!=null,"open "+Get("error"));
            var confirm=AccessTools.Method(w.GetType(),"Confirm");
            var kind=confirm.GetParameters()[0].ParameterType;
            bool Hit(string name)=>(bool)confirm.Invoke(w,new[]{Enum.Parse(kind,name)});
            Require(!Hit("RemoveEvent") && !Hit("ConvertGraph") && Hit("ConvertGraph") && !Hit("ConvertGraph"),"confirm isolation");
            Invoke("SetTab",1);
            yield return new WaitForSecondsRealtime(1);
            Invoke("SetTab",4);
            Invoke("Build",false);
            yield return new WaitForSecondsRealtime(2);
            Require(Get("output")!=null,"build "+Get("error"));
            Set("Visible",false);
            Write((string)install.Invoke(null,new[]{Get("output"),Get("id"),Get("fingerprint")}));
            yield return Ready();
            Write("floors="+editor.floors.Count);
            editor.SelectFloor(editor.floors[1],false);
            int count=editor.events.Count;
            Write((string)insert.Invoke(null,new[]{Get("id"),Get("fingerprint")}));
            Require(editor.events.Count>count,"insert");
            bool denied=false;
            try { install.Invoke(null,new[]{Get("output"),Get("id"),Get("fingerprint")}); }
            catch(TargetInvocationException e){ Write("dirty check "+e.GetBaseException().Message); denied=e.GetBaseException().Message.Contains("手动保存"); }
            Require(denied,"dirty refused");
            yield return Ready();
            editor.Undo();
            yield return Ready();
            Require(editor.events.Count==count,"undo");
            editor.Redo();
            yield return Ready();
            Require(editor.events.Count>count,"redo");
            editor.Play();
            yield return new WaitForSecondsRealtime(1.2f);
            Require(editor.playMode,"play"); Write("visible overlays="+FindObjectsOfType<RectTransform>().Count(o=>o.name.StartsWith("Overlay_g")));
            editor.SwitchToEditMode();
            yield return Ready();
            AccessTools.Field(typeof(scnEditor),"_unsavedChanges").SetValue(editor,false);
            }
            var chart2=Location("终测","shake","level.adofai");
            editor.OpenLevel(chart2);
            yield return Ready();
            Set("Visible",true);
            Invoke("Open","showcase");
            yield return new WaitForSecondsRealtime(2);
            Invoke("SetTab",4);
            Invoke("Build",true);
            yield return new WaitForSecondsRealtime(8);
            Require(Get("output")!=null && Get("output").ToString().Contains("showcase"),"hybrid build "+Get("error"));
            Set("Visible",false);
            string status=(string)install.Invoke(null,new[]{Get("output"),Get("id"),Get("fingerprint")});
            Require(status.Contains("信任"),status);
            yield return Ready();
            editor.SelectFloor(editor.floors[1],false); try {insert.Invoke(null,new[]{Get("id"),Get("fingerprint")});}
            catch(TargetInvocationException e){Write("pending insert "+e.GetBaseException().Message);yield break;}
            throw new Exception("untrusted accepted");
        }
```

## npm run build

```text
npm notice run pev-studio@2.1.0 build
npm notice run npm run docs && tsc --noEmit && node build.mjs
npm notice run pev-studio@2.1.0 docs
npm notice run tsx scripts/export-docs.ts
Exported: E:\Project\ADOFAI-Custom-Events\docs\AI-EVENT-SPEC.md
Exported: E:\Project\ADOFAI-Custom-Events\llms.txt
  正在确定要还原的项目…
  所有项目均是最新的，无法还原。
  PEV.Studio -> E:\Project\ADOFAI-Custom-Events\studio\mod\bin\Release\net48\PEV.Studio.dll

已成功生成。
    0 个警告
    0 个错误

已用时间 00:00:00.57
Built dist/PEV.Studio.zip from E:\Project\ADOFAI-Custom-Events\studio\dist\build-VHgUWe\PEV.Studio
```

## npm run check

```text
npm notice run pev-studio@2.1.0 check
npm notice run tsc --noEmit
```

## npm test

```text
npm notice run pev-studio@2.1.0 test
npm notice run tsx --test tests/*.test.ts
✔ game worker: UTF-8, revision conflict, recovery, compiled script, package import (742.9974ms)
✔ editable blueprints have room for every socket and match their PEV scripts (15.244ms)
✔ custom graph resolves forward links, preserves layer order and converts beats at trigger BPM (2.0945ms)
✔ start replay, RepeatEvents, rewind and disposal keep separate overlay lifetimes and one camera (3.1882ms)
✔ invalid drafts report cycles, broken references, bad sockets and semantic type errors (0.8584ms)
✔ imported decorations without params start once and sample audio once per frame (1.5955ms)
✔ only overlay graphs initialize the host bridge on start and retain no warmup box (3.3215ms)
✔ Studio over MCP stdio: discover, transact, simulate and round-trip a package (9351.6769ms)
ℹ Native assembly 323CC104DFA29D558DA2D823A434D0D9D4E012FE8237C21DAD76373365EBCC1A
ℹ Hybrid assembly F44EAC792D76A1CB7BB441F4158C38005D93A2B6E7E844958A935C338E6E55C6
✔ native and content hashes match the shared ABI vector (340.6376ms)
✔ retains raw and generated scripts, shaders, C# and opaque entries without running them (720.8055ms)
✔ failed validation, unsafe paths and file collisions leave the previous export intact (507.5134ms)
✔ native C# is inert unless explicitly requested and the assembly name is safe (368.8911ms)
✔ upload paths follow portable package limits (0.6106ms)
✔ invalid archive entries are rejected before any file can escape or overwrite another (1134.1883ms)
✔ rejects oversized ZIP metadata, corrupt data, and duplicate manifest properties (528.009ms)
✔ refuses a nonempty destination or a linked asset directory on import or export (330.899ms)
✔ explicit hybrid build compiles only C# in a generated net48 project (4147.0375ms)
▶ all seven official packages retain every file byte across workspace save, clone and export
  ✔ BlackHole.event (323.878ms)
  ✔ CameraWarp.event (273.7143ms)
  ✔ ColorGrading.event (407.695ms)
  ✔ NoiseField.event (395.9555ms)
  ✔ Pulse.event (305.7868ms)
  ✔ ScreenShake.event (239.9969ms)
  ✔ Video.event (261.4552ms)
✔ all seven official packages retain every file byte across workspace save, clone and export (2210.4994ms)
✔ showcase is a fresh, editable hybrid with localized controls for every parameter type (5.7406ms)
✔ local net48 build produces a complete .event and preserves editable JS and C# (4813.8313ms)
✔ defaults animate only bars; pause, overlap, replay from time zero and expiration use song time (2.4131ms)
✔ FFT, reference tempo and shared camera, control and shader resources follow active triggers (1.8153ms)
✔ compile and live flash are exclusive, skip disabled rows and do not replay a one-shot (0.9027ms)
✔ editor preview draws one row, responds to edits and never activates game-only effects (0.9941ms)
✔ spec capabilities match frozen CoreServices.SupportedCapabilities exactly (7.9783ms)
✔ spec control keys match frozen ArbitrationContracts.ControlKeys exactly (1.8479ms)
✔ spec native actions match frozen ChartCompilerHost whitelist exactly (2.0174ms)
✔ spec sandbox limits, callbacks and pev.* API match frozen ScriptSandbox.cs (5.1675ms)
✔ spec reserved params and decoration passthrough match frozen EventManifest and DecorationParams (1.5559ms)
✔ spec example index matches template-events/*.event and exported AI docs are up to date (3.1022ms)
✔ all seven shipped archives validate without changing imported data (907.875ms)
✔ schema, fallback package ID and normalized paths for single-event imports without params (0.9662ms)
✔ malformed collections report their own paths and keep checking other entries (0.3479ms)
✔ event IDs are case-sensitive but decoration markers are not; inherited icons are checked once (0.3776ms)
✔ a graph supplies its own script, not the script required by a different event (0.3329ms)
✔ native: C# sources downgrade only a missing assembly, never invalid declarations (1.3797ms)
✔ hybrid: C# sources downgrade only a missing assembly, never invalid declarations (0.6523ms)
✔ carrier names, type overrides and duplicate parameters are scoped to each event (0.4434ms)
✔ Choice keys use ordinal equality, identifier rules, a matching default and at most 64 entries (0.8013ms)
✔ conditions resolve forward references, scalar pairs, choices and native decoration properties (0.5412ms)
✔ parameter defaults are type checked and numeric bounds are inclusive (0.7501ms)
✔ locale maps support partial translations and plain strings; file defaults are chart-relative (0.5228ms)
✔ required capabilities must be supported by the tier; optional names can target future versions (1.6188ms)
✔ package inventory checks safe paths, file conflicts, case folding and JSON pointers (0.6817ms)
✔ script limits count UTF-8 bytes and runtime DLLs have a package-wide limit (21.5705ms)
✔ assets remain immutable across removal, re-add, undo and directory links (103.6181ms)
✔ concurrent writers to one source commit exactly one edit and one history entry (99.3419ms)
✔ a diagnostic preview preserves both history branches; only a committed edit discards redo (199.8668ms)
✔ parameter rename updates graph and condition references only within its event (44.1494ms)
✔ detaching one event persists its script; build materializes the sibling only in the export (308.2724ms)
✔ BlackHole: a fresh workspace rebuilds the imported package with its original fingerprints (373.0343ms)
✔ CameraWarp: a fresh workspace rebuilds the imported package with its original fingerprints (327.2483ms)
✔ ColorGrading: a fresh workspace rebuilds the imported package with its original fingerprints (501.5858ms)
✔ NoiseField: a fresh workspace rebuilds the imported package with its original fingerprints (447.7578ms)
✔ Pulse: a fresh workspace rebuilds the imported package with its original fingerprints (327.625ms)
✔ ScreenShake: a fresh workspace rebuilds the imported package with its original fingerprints (313.3132ms)
✔ Video: a fresh workspace rebuilds the imported package with its original fingerprints (346.0881ms)
✔ project aliases and linked history cannot bypass workspace boundaries (8.8213ms)
✔ interruption before document rename preserves the previous undo stack (39.7112ms)
ℹ tests 66
ℹ suites 0
ℹ pass 66
ℹ fail 0
ℹ cancelled 0
ℹ skipped 0
ℹ todo 0
ℹ duration_ms 10433.4362
```

## node build.mjs --tools-only

```text
✔ game worker: UTF-8, revision conflict, recovery, compiled script, package import (398.9216ms)
✔ Studio over MCP stdio: discover, transact, simulate and round-trip a package (7150.8474ms)
ℹ Native assembly 323CC104DFA29D558DA2D823A434D0D9D4E012FE8237C21DAD76373365EBCC1A
ℹ Hybrid assembly F44EAC792D76A1CB7BB441F4158C38005D93A2B6E7E844958A935C338E6E55C6
ℹ tests 2
ℹ suites 0
ℹ pass 2
ℹ fail 0
ℹ cancelled 0
ℹ skipped 0
ℹ todo 0
ℹ duration_ms 7507.915
```

## 独立解压的 MCP 和桥接

```text
✔ game worker: UTF-8, revision conflict, recovery, compiled script, package import (399.5252ms)
✔ Studio over MCP stdio: discover, transact, simulate and round-trip a package (7343.0071ms)
ℹ Native assembly 323CC104DFA29D558DA2D823A434D0D9D4E012FE8237C21DAD76373365EBCC1A
ℹ Hybrid assembly F44EAC792D76A1CB7BB441F4158C38005D93A2B6E7E844958A935C338E6E55C6
ℹ tests 2
ℹ suites 0
ℹ pass 2
ℹ fail 0
ℹ cancelled 0
ℹ skipped 0
ℹ todo 0
ℹ duration_ms 7699.8849
```

## net48 smoke.py

```text
正在确定要还原的项目…
  已还原 C:\Users\Shake\AppData\Local\Temp\tmpymr3hj8l\Smoke.csproj (用时 131 毫秒)。
  Smoke -> C:\Users\Shake\AppData\Local\Temp\tmpymr3hj8l\bin\Debug\net48\Smoke.exe

已成功生成。
    0 个警告
    0 个错误

已用时间 00:00:00.78
pulse  6E49D1D62E330606B7C1FAC64AB87887A917EF6D9DBEE588622F6F6FA07C459B
showcase  298C745FC518C9F43CDD4E0CB56B761C9E673B2C3AA33AE9B194E564DB9D7867
```

## unittest discovery

```text
test_abi_requires_v2_identity_members_and_callback_compatibility (test_v2_suite.V2PurityAndPackagingTests.test_abi_requires_v2_identity_members_and_callback_compatibility) ... ok
test_all_7_sample_events_validate_cleanly (test_v2_suite.V2PurityAndPackagingTests.test_all_7_sample_events_validate_cleanly) ... ok
test_blackhole_manifest_no_groups (test_v2_suite.V2PurityAndPackagingTests.test_blackhole_manifest_no_groups)
BH-8: group fields removed from decoration-backed BlackHole manifest. ... ok
test_blackhole_readme_labels_match_manifest (test_v2_suite.V2PurityAndPackagingTests.test_blackhole_readme_labels_match_manifest)
BH-7: README table must use the manifest labels. ... ok
test_capability_contract_and_duplicate_json_keys (test_v2_suite.V2PurityAndPackagingTests.test_capability_contract_and_duplicate_json_keys) ... ok
test_colorgrading_gamma_clamp_matches_manifest (test_v2_suite.V2PurityAndPackagingTests.test_colorgrading_gamma_clamp_matches_manifest)
CG-4: runtime clamp floor must equal manifest min (both 0.2). ... ok
test_contracts_and_core_contain_zero_business_terms (test_v2_suite.V2PurityAndPackagingTests.test_contracts_and_core_contain_zero_business_terms) ... ok
test_pack_rejects_bad_paths_and_keeps_previous_build (test_v2_suite.V2PurityAndPackagingTests.test_pack_rejects_bad_paths_and_keeps_previous_build) ... ok
test_parade_srcbin_no_band_edge_wrap (test_v2_suite.V2PurityAndPackagingTests.test_parade_srcbin_no_band_edge_wrap)
CG-6: RGB parade srcBin mapping must not produce srcBin >= Bins at band edges. ... ok
test_rejects_duplicate_params_and_reserved_decoration_fields (test_v2_suite.V2PurityAndPackagingTests.test_rejects_duplicate_params_and_reserved_decoration_fields) ... ok
test_rejects_legacy_schema_1 (test_v2_suite.V2PurityAndPackagingTests.test_rejects_legacy_schema_1) ... ok
test_rejects_missing_native_assembly (test_v2_suite.V2PurityAndPackagingTests.test_rejects_missing_native_assembly) ... ok
test_rejects_non_empty_default_tag (test_v2_suite.V2PurityAndPackagingTests.test_rejects_non_empty_default_tag) ... ok
test_shared_v2_and_content_fingerprints (test_v2_suite.V2PurityAndPackagingTests.test_shared_v2_and_content_fingerprints) ... ok
test_widgets_use_hideanddontssave_flags (test_v2_suite.V2PurityAndPackagingTests.test_widgets_use_hideanddontssave_flags)
CG-3: static _white texture and UnitQuad mesh must set HideAndDontSave. ... ok

----------------------------------------------------------------------
Ran 15 tests in 0.463s

OK
OK probe.hash (native) -> C:\Users\Shake\AppData\Local\Temp\tmp58wng7w8\package.event (586 bytes sha256=516AEDE85A4D81B2489C7534825018EC7B9AD0BD928F14A5F6EFD095501A9B36 contentSha256V1=6000ED84399DC3148A9F6F6392A7D61CB0BABDD4C1312BFBE60911600A44F6C3)
OK probe.hash (native) -> C:\Users\Shake\AppData\Local\Temp\tmp58wng7w8\package.event (588 bytes sha256=516AEDE85A4D81B2489C7534825018EC7B9AD0BD928F14A5F6EFD095501A9B36 contentSha256V1=E42D8346232E6AE0E3860DF5F2F8BC706A9768D8A331EFEF8AF5C5FCA8AB2B22)
```

## 独立桥接反例，未加载或执行

```text
{"name":"反例","revision":"90ed778e9d096142d998835128029041c783109d338346bc1b2fdb63e5cd5afe","project":{"format":1,"graphs":{},"assets":[],"sources":{"script/main.js":"function onUpdate(ctx) { pev.nonexistent(); }"},"manifest":{"schema":2,"packageId":"audit.negative","version":"1.0.0","runtime":{"tier":"script","script":"script/main.js"},"events":[{"id":"audit.negative","kind":"action","category":"VisualFx","params":[],"name":{"en":"Blank","zh-CN":"空白事件"},"script":"script/main.js"}]}},"diagnostics":[],"author":"Studio","undo":true,"redo":false}
{"data":{"output":"E:\\pevAuditE537\\negative\\反例\\dist\\反例.event","contentSha256V1":"66C96E8C1A9598BFEBAAE6B953BE42F31CEEFA98A654EBEE4B60C3060C383C27","size":461}}
```
