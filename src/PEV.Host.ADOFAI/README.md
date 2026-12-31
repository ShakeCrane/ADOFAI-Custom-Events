# PEV.Host.ADOFAI 3.0.0

独立的标准 ADOFAI 宿主适配层，目标程序集 `PEV.Host.ADOFAI.dll`，命名空间 `PEV.Host.ADOFAI`。它只包装反编译核实的 r150 原生对象与字段，不包含视频、调色、噪域、项目或玩法策略，也不被 `PEV.Core` 引用。

## 入口

- `AdofaiHost.Default`：无状态静态入口；枚举、读取和控制全部可用，`TryGetByUid` 返回 `false`，因为没有把 core 的 UID 映射带进来。
- `AdofaiHost.For(ICoreServices core)`：缓存于 `ConditionalWeakTable` 的绑定实例；`TryGetByUid` 先调用契约层的 `core.DecorationVisuals.TryGetVisual`，再凭 `GameObject` 进入本层。事件模块应使用这个入口。
- `IAdofaiHost` 由 `Decorations`、`Particles`、`Texts`、`Floors`、`Planets`、`Controller`、`Conductor`、`Camera`、`Misc`、`Tiles` 组成。较冷门或尚未封装的成员通过各 view 的 `Native`（及 `DecorationView.Native`）直接访问，事件作者上限不被锁死。
- core 没有任何业务改动、没有对 Host 的程序集引用；不需要把 Host 注册进 `CoreServices.RegisterExtension<T>`，旧包加载路径不受影响。

## 关键边界（以反编译 r150 为准）

- 装饰 view 写的是**实时场景对象**；不会擅自改谱面行或 undo 快照。要持久化和可撤销，仍通过 core 的 Editor 事务/参数变更面。
- `VisualDecorationView.MaskingTarget` 读写的是原生 `spriteAlphaMask.targetTag`。3.0 起 PEV 载荷在 `tag` 的 `pev3:` 令牌中，`maskingTarget`/`decorationImage` 已归还玩家；NoiseField 的圆形原生 SpriteMask 硬裁剪在隔离实机验证通过。`blendMode` 仍未接通自有 GPU 层，因此 NoiseField 仍只在 manifest 隐藏它。
- `VisualDecorationView.TrySetSpriteUnscaledSize` 是唯一集中使用私有字段的适配点（r150 的 `spriteUnscaledSize` auto-property backing field），供原生选择框/拖拽尺寸计算使用；若未来游戏没有该布局，方法诚实返回 `false`。
- `ParticleDecorationView.MaskingType` 反映 `ParticleSystemRenderer.maskInteraction`；r150 的 `scrParticleDecoration.SetMaskingType` 对 `MaskingType.Mask` 分支为空，粒子本身不能充当原生遮罩。
- `PrefabDecorationView` 中的 `scrPrefabDecoration` 在 r150 就带有空的 `SetDepth`/`SetVisible`/`ApplyColor`/`SetTile`；宿主照实暴露，不伪造可用性。自定义谱面只有官方/Unity Editor 分支会实例化 `prefab:`。
- `IParticleHost.SuppressRenderer` 返回租约。第一次租约记下 `renderer.enabled`，最后一个租约释放时恢复；`RestoreAllRenderers` 强制恢复并使旧租约失效。调用方必须 `Dispose` 所有租约。
- 相机/控制器/时钟 view 是原生 `scrCamera`/`scrController`/`scrConductor` 的门面；与别的 PEV 事件组合相机时，仍应遵守 core 的相机仲裁/Pass。

## 程序集加载顺序

**3.0.0 起 Host 是 PEV.Core 安装包的一部分**：`tools/build_release.py` 构建 Core 后构建 Host，并把
`PEV.Host.ADOFAI.dll`（及 XML）放进 `PEV.Core/`。`PEV.Core.Plugin.Load` 用
`Assembly.LoadFrom(entry.Path\PEV.Host.ADOFAI.dll)` 加载它，先安装 `HostRuntimeGateway`，再用同一个
Harmony id 依次打 Core 与 Host 的补丁。Core 的程序集从不编译引用 Host（避免循环）；Host 编译引用
Core，运行时绑定已经加载的 `PEV.Core`/`PEV.Contracts`。若 Host 缺失、身份不符、安装或打补丁失败，
`Plugin.Load` 失败关闭并撤销已经应用的补丁，不保留半套宿主。

事件模块引用 `PEV.Host.ADOFAI.csproj` 时必须是 `Private=false`，`.event` 的 `runtime/` **只放本模块
DLL**。`NativeModuleLoader` 对包内请求的 `PEV.Host.ADOFAI` 返回 Core 已安装的同一个 Host 程序集
（版本相符才通过），不会加载第二份副本，也不会允许包内隐藏另一份 Host 绕过全局身份。3.0 之前的
未发布 v2.2 草稿包把 Host 装进包内，这种包不兼容本版；已发布的 2.1 包不引用 Host，仍通过 Host
提供的旧服务适配正常工作。

新增原生对象/能力时优先在 Host 增加新的公开视图或扩展接口（只增不改旧签名）；旧事件继续绑定旧
签名，Core/`PEV.Contracts` 原 ABI 不动。极端或尚未封装的能力通过各 view 的 `Native` 直接操作
Unity / ADOFAI 原对象，底座不设上限。游戏更新时只改 Host 的字段映射/私有访问和（若有）新增
适配器；Core 的存储/信任/生命周期协议与已发布 Contracts 保持不变。
