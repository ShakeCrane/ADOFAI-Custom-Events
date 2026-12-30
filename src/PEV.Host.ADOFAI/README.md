# PEV.Host.ADOFAI 2.2.0

独立的标准 ADOFAI 宿主适配层，目标程序集 `PEV.Host.ADOFAI.dll`，命名空间 `PEV.Host.ADOFAI`。它只包装反编译核实的 r150 原生对象与字段，不包含视频、调色、噪域、项目或玩法策略，也不被 `PEV.Core` 引用。

## 入口

- `AdofaiHost.Default`：无状态静态入口；枚举、读取和控制全部可用，`TryGetByUid` 返回 `false`，因为没有把 core 的 UID 映射带进来。
- `AdofaiHost.For(ICoreServices core)`：缓存于 `ConditionalWeakTable` 的绑定实例；`TryGetByUid` 先调用契约层的 `core.DecorationVisuals.TryGetVisual`，再凭 `GameObject` 进入本层。事件模块应使用这个入口。
- `IAdofaiHost` 由 `Decorations`、`Particles`、`Texts`、`Floors`、`Planets`、`Controller`、`Conductor`、`Camera`、`Misc`、`Tiles` 组成。较冷门或尚未封装的成员通过各 view 的 `Native`（及 `DecorationView.Native`）直接访问，事件作者上限不被锁死。
- core 没有任何业务改动、没有对 Host 的程序集引用；不需要把 Host 注册进 `CoreServices.RegisterExtension<T>`，旧包加载路径不受影响。

## 关键边界（以反编译 r150 为准）

- 装饰 view 写的是**实时场景对象**；不会擅自改谱面行或 undo 快照。要持久化和可撤销，仍通过 core 的 Editor 事务/参数变更面。
- `VisualDecorationView.MaskingTarget` 读写的是原生 `spriteAlphaMask.targetTag`。对现有 PEV 自定义装饰，这个字段目前仍被 core 2.1.0 的 `pev2:` 载体占用（见 `docs/V2.2-HOST-AUDIT.md`）；事件不要在这个载体上直接写它，否则会破坏载荷。
- `VisualDecorationView.TrySetSpriteUnscaledSize` 是唯一集中使用私有字段的适配点（r150 的 `spriteUnscaledSize` auto-property backing field），供原生选择框/拖拽尺寸计算使用；若未来游戏没有该布局，方法诚实返回 `false`。
- `ParticleDecorationView.MaskingType` 反映 `ParticleSystemRenderer.maskInteraction`；r150 的 `scrParticleDecoration.SetMaskingType` 对 `MaskingType.Mask` 分支为空，粒子本身不能充当原生遮罩。
- `PrefabDecorationView` 中的 `scrPrefabDecoration` 在 r150 就带有空的 `SetDepth`/`SetVisible`/`ApplyColor`/`SetTile`；宿主照实暴露，不伪造可用性。自定义谱面只有官方/Unity Editor 分支会实例化 `prefab:`。
- `IParticleHost.SuppressRenderer` 返回租约。第一次租约记下 `renderer.enabled`，最后一个租约释放时恢复；`RestoreAllRenderers` 强制恢复并使旧租约失效。调用方必须 `Dispose` 所有租约。
- 相机/控制器/时钟 view 是原生 `scrCamera`/`scrController`/`scrConductor` 的门面；与别的 PEV 事件组合相机时，仍应遵守 core 的相机仲裁/Pass。

## 程序集加载顺序

`PEV.Host.ADOFAI` 没有修改 `PEV.Core` 的加载器。当前唯一已接线消费方 `NoiseField.event 2.2.0` 把 `PEV.Host.ADOFAI.dll` 与 `NoiseField.Module.dll` 一起放在 `.event` 的 `runtime/` 中；清单的 `runtime.assembly` 仍指向模块 DLL。

`NativeModuleLoader.Bind` 先校验包内全部 DLL 的 SHA-256，再按“主模块最后”的顺序 `Assembly.Load` 整个 `runtime/` scope；因此模块绑定 `PEV.Host.ADOFAI` 时程序集已在域中，且 `PEV.Contracts` 由 core 的统一身份解析。包内所有 DLL 都纳入 `AssemblySha256`，未修改信任的旧包不会因此被静默升级。

新事件包作者若需要本层：在事件模块项目添加对 `PEV.Host.ADOFAI.csproj` 的项目引用（默认复制到输出）并重打包，确保包内 `runtime/PEV.Host.ADOFAI.dll` 存在。多个包携带同名同内容 DLL 可由 `NativeModuleLoader` 复用；同名不同哈希会在批量校验阶段拒绝该批包，这是既有的进程身份保护，不要绕过；统一发布同一版本 Host DLL。
