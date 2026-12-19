# 全功能示范 · 节奏条

在 Studio 的「新建工程」中选择 **全功能示范**（模板名 `showcase`）。这是一个带 **一个动作事件** 的 PEV 2.1、schema 2 混合包。Studio 是独立 UMM 模组；本模板的产物是由 PEV.Core 加载的 `.event`。事件 ID 初始等于包 ID，每次放置的 UID 由宿主分配。

1. 在已保存的测试谱面里按 F8 创建工程，使用唯一的包 ID。在「源码」中编辑 `script/main.js` 和 `native/Showcase.cs`，在「参数」或「清单」中编辑字段。没有行为图。
2. 选择「编译 C# 并打包」。新建工程只有源码，没有预置 DLL，构建前的 `file.missing /runtime/assembly` 是预期警告。打包产物带有两份源码和 `runtime/Showcase.<ID 摘要>.dll`；入口是 `Showcase.Module`。改过 C# 要重新编译。
3. 按 [Studio 试放流程](README.md#创作与试放)备份、安装并重开测试谱，在 Core 核对原生指纹。将「节奏条 · 全功能示例」插入所选砖，收起工坊播放。默认在屏幕下方显示九条青绿色波浪，持续四拍。把「驱动方式」改成「音乐频谱」即可观察音频响应。

## 参数面板

`VisualFx` 分类，允许首砖，`preferredSlot: 1` 是首选位置，实际槽位由宿主分配。四个分组按顺序排列，默认打开「节奏」。包名、事件名、组名、参数、选项、说明和包设置均带 `zh-CN` / `en`；参数名和枚举键保持稳定。示例 C# 按钮和诊断文字用英文。

| 分组 | 参数（类型） | 行为和条件 |
| --- | --- | --- |
| 节奏 | `hint`（Note）、`mode`（Choice） | 双语说明用 `text`；模式键为 `Wave` / `Spectrum`。 |
| 节奏 | `cycles`、`gain`（Float） | `hideIf` 在频谱模式隐藏周期数；`showIf` 仅在频谱模式显示增益。 |
| 节奏 | `duration`（Float）、`reference`（Tile） | 0.25–32 拍，按参考砖的局部 BPM 换算一次；`[偏移, ThisTile / Start / End]` 决定参考砖，不改变放置位置。 |
| 节奏 | `angleOffset`（Float）、`tag`（String） | 宿主按角度调度，180° 为一拍，负值提前；原生标签默认空。 |
| 节奏条 | `count`（Int）、`strength`（Rating）、`color`（Color） | 1–12 条，亮度 0–5，RGB 或 RGBA 十六进制；透明度还乘以淡入淡出包络。 |
| 节奏条 | `center`（Vector2）、`size`（FloatPair）、`preview`（Bool） | 屏幕归一化中心、总宽和最大高度；关闭预览只影响编辑状态。 |
| 可选效果 | `camera`、`flash`（Choice）、`ease`（Enum:Ease） | 镜头和闪光默认 `Off`；开启闪光才显示缓动，默认 `OutQuad`。 |
| 可选效果 | `targetUid`、`bundle`、`shaderName`（String）、`shader`（Bool） | UID 非空时尝试跟随已有装饰。启用着色器才显示资源束路径和着色器名。 |
| 注释与导出 | `caption`（String）、`memo`（LongString） | HUD 标题；多行谱师笔记只保存，不执行、不广播。 |
| 注释与导出 | `video`（File，Video）、`sidecar`（String） | 均为谱面相对路径，默认空。前者由 Core 自动随谱导出，后者是原生提供器声明的可选文件。均不播放。 |

## 脚本生命周期和接口

编译、播放和编辑器分别运行独立脚本。默认只画节奏条。时间都按歌曲秒数计算，触发时刻为零也有效。

| 回调 | 实际调用与限制 |
| --- | --- |
| `onCompile` | 仅 `flash=Compile` 调用 `pev.native.emitCompile`，在时间轴插入半拍、4% 起始不透明度的前景 Flash，传递角度偏移。原版事件受白名单、地砖及批次限制，拒绝时停止提交并用 `pev.log` 报告。不会写回谱面。 |
| `onStart`、`onTrigger` | 清空上次状态；用 `chart.resolveTargetFloor/getTile/beatsToSeconds` 换算拍长，必要时回退到 `chart.info` 的基础 BPM。重放只恢复尚未结束的效果。仅新触发且 `flash=Live` 时调用 `native.trigger`，不重复应用角度偏移。 |
| `onUpdate`、`onLateUpdate` | 淘汰已过期项；用 `overlay.setBox/clearBox` 复用最多 48 个矩形（最近四次触发，每次最多 12 条）。频谱模式每帧共享一次 `audio.spectrum(64)`；没有音频时只剩基线。 |
| `onLateUpdate`：镜头 | `Add` 汇总摆角并限制到 ±1°，用 `camera.setDelta/clearDelta` 叠加。`Override` 用 `controls.set/get/clear` 请求 `camera.zoom=1.015`、优先级 0；以仲裁结果为准，最后一个请求结束后清除本脚本覆写。 |
| `onLateUpdate`：装饰 | `decoration.projectViewport` 失败时回到设定中心。`setShader/clearShader` 仅为最后一个配置完整的活动请求附加着色器，传入 `_Intensity=0.25`。需有效装饰 UID、自己加入包内的兼容 Unity AssetBundle 和其中的 shader；示例不含二进制素材，不创建装饰。 |
| `onPause`、`onRewind`、`onDispose` | 暂停冻结画面，倒带、重开和销毁释放矩形、镜头、覆写及着色器。原版 Flash 交给游戏管理。 |
| `onEditorPreview` | 取首个启用预览的实例，非选中项过滤。使用 `clock`、`chart.floorToSeconds/secondsToBeats`、角度偏移或编辑器帧间隔循环展示；无播放时用波浪代替频谱。只绘制节奏条。 |

## 构建与授权

通过 MCP 创建时，选用 `template: "showcase"`。为 MCP 进程设置 `ADOFAI_GAME_DIR`，安装 .NET SDK 与 net48 引用程序集，再用当前工程的 `revision` 调用 `build`，显式传入 `buildNative: true`。默认打包不会重新编译 C#。

只编译可信源码。构建成功并不授予 DLL 运行权限。首次加载或程序集指纹变化后，在游戏中由你核对并授权；如果旧程序集仍在内存中，请重启游戏。模板需要 `storage.v2`、`runtime.hybrid`、`runtime.stable-floor-order`。下表中的可选接口取决于宿主支持，开启设置不会补齐缺失的接口。

## 原生扩展与开关

包设置是 Core 的本机 Bool 设置，不是事件参数。四项默认关闭，由 C# 通过 `package.Settings.GetBool` 读取。播放选项在新会话生效，编辑器工具在重建编辑器会话后生效。脚本不读取这些设置。

| 开关 / 接口 | 实现与边界 |
| --- | --- |
| `telemetry` | 订阅 Hit，读取连击、BPM 和有效缩放覆写。若有 `judgment.interceptor`，只读最近一次判定时间差。新触发时用 `CreateHudText` 显示一次快照，1.5 歌曲秒后清除；不修改判定、不锁输入。 |
| `duck` | 新触发时用 `IAudioHost.RequestSongDuck` 请求 90% 音量，0.25 歌曲秒后释放；重叠触发只延长请求，不叠乘。暂停保留进度，重放不补发。 |
| `frameProbe` | 若有 `camera.pass-stages`，注册主相机 `AfterPost` 通道。`Graphics.Blit` 原样传递图像，分辨率变化时写日志；有一次额外的图像拷贝。 |
| `editorTools` | `IEditorPreviewSession` 检查单选实例的着色器配置。`IInspectorWidget` 在 `editor.ugui-slot` 显示色条，IMGUI 按钮将条数从 1 到 12 循环递增；有 `editor.structural-ops` 时可复制并选中副本。只有点击才写入，写前检查句柄，使用 `BeginTransaction` 参与撤销/重做。 |
| `IPevEventModule`、`IEventRuntime` | 编译期只检查资源，Flash 统一由脚本发出。播放期按会话的 `ResourceOwnerId` 注册服务；开始、触发、更新、晚更新、暂停、倒带和销毁各自管理状态，释放订阅和句柄。 |
| `IPackageMigrator` | `migration.v2` 示例只接受同包同名事件从假设的 `0.9.0` 升到 `1.0.0`，将 `bars` 改为 `count`。已有 `count` 优先，保留未知字段。改事件 ID 或版本时同步修改迁移范围。 |
| `IExportAssetProvider` | `export.asset-provider` 在独立导出上下文收集 `sidecar`，忽略空值、去重，`required: false` 允许文件缺失。路径仍由宿主检查。也处理禁用实例，不依赖播放会话。 |
