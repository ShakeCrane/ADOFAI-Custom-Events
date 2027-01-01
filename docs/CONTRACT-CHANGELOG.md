# Contract Changelog

本文件只追加；每条记录说明开发者语言/Contract 的增补、澄清与撤回事件。不要删除历史条目。

## 2027-01-01 — Contract 1 定稿

- 发布 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)：定义 PEV 翻译器模型、开发者语言 v1 冻结面、只增不减规则、兼容等级、版本策略和最低验收门禁。
- 撤回 2026-12-31 的 `v3.0.0` GitHub Release 和 `v3.0.0` / `lts-3.0.0` / `events-v3.0.0` / `studio-v3.0.0` 标签；`3.0.0` 留作下一次真正满足本契约的正式发布号。
- 保留 `v3.0.0-rc.1` 作为历史预发布。
- 撤回 [FINAL-LTS-VERDICT.md](./FINAL-LTS-VERDICT.md) 的“无条件 GO”；将 [THIRD-PARTY-AUDIT-2027-01-01.md](./THIRD-PARTY-AUDIT-2027-01-01.md) 收入仓库。旧 `LTS-SPEC.md` 降为实现快照，不再作为对外承诺的最高文本。
- 尚未做任何开发者语言增补；本次只是初始 Contract 1 基线和状态纠正。

## 2027-01-01 — 修复候选中的契约澄清／追加

- Manifest 追加可选字段 `legacyContentSha256V1`（64-hex 数组）：允许旧 2.0/2.1/撤回 3.0 的内容指纹锁继续选中当前官方包；未删改任何既有字段或语义。
- 澄清数据版本规则：改变参数/存储语义必须升 `version` 并提供迁移；纯实现/打包修复可以保持数据版本，但必须用 legacy 指纹声明旧锁兼容。
- 修复候选（未发布）：Studio 默认禁用不安全 `node:vm` 模拟、Windows LF 门禁、许可 notices、NoiseField 最终遮罩裁剪/per-mask cutoff/per-target-tag、四类原生参数面板泛化、v2→v3 首次保存迁移前 `.pev3-migration.bak` 备份。`3.0.0` 仍未发布。
- Host 公开 API 3.0.0 基线生成并接入发布门禁（717 entries）；Core/Host/全部事件显式确定性编译，强制全量重建两次后 Core ZIP 与 7 包逐字节一致。
- JS `pev.*` 3.0.0 冻结基线（21 signatures / 9 callbacks，`tools/abi/PEV.Script-3.0.0.json`）纳入 Studio parity 测试，只允许追加；无既有签名/回调被删改。
- `tools/check_script_api.py` 接入 `build_release.py`：发版构建现在同时检查 Contracts 497、Host 717、JS 21+9 基线。

## 2027-01-02 — 候选 u/v 引入、w 继承的契约澄清／追加（仍未发布）

- Manifest 规范补记两个可选旧锁字段：`legacyContentSha256V1`（旧内容指纹）与 `legacyAssemblySha256V1`（仅 v2.0.0 旧锁的 runtime DLL 集合指纹白名单）。二者只用于旧锁迁移选择，不放松新原生包的 TrustGate，也不覆盖脚本/素材；不改变事件数据版本。AI 规范 manifest 章节与两份 changelog 已同步。
- 运行时参数类型边界澄清：manifest 仅接受文档列出的 14 类与 `Enum:<Name>`（旧 `Text` 作为 `LongString` 别名兼容）；运行时在解析时拒绝 `MinMaxGradient` 等内部 `PropertyType` 名。`LongString` 在宿主 `PropertyInfo` 字典映射为 `"Text"`；`File` 的 `fileKind` 仍为可选，缺省 `fileType=Audio`。不删除/改名既有公开类型。
- 原生透传语义澄清：只有声明类型与所选家族真实 `PropertyInfo.type` 严格兼容时才复用裸字段；`String`/`LongString` 可写原生 `Color`（旧 hex 语义）；显式 `Enum:<Name>` 必须匹配宿主 `enumType`；`Choice` 不复用原生枚举；不兼容声明改写到带命名空间的专属键，不再驱动/覆盖原生字段。`AddParticle.color`（`MinMaxGradient`）不得接收字符串。
- 追加运行时只读导出能力 `scope.export-only`：仅 `ExportScope.Capabilities` 声明、经 `ScopedServices` 向原生模块 `Initialize`/`CollectExportAssets` 可见；普通运行时 `CoreServices` 不声明，manifest 的 `capabilities` 不得列出。用于第三方/官方模块在导出上下文跳过 bundle/GPU 初始化。
- 版本映射澄清：Translator Contract 1 是契约文本编号；`ICoreServices.ContractVersion == 2` 是 Contracts ABI v2；Contracts AssemblyVersion `2.0.0.0`/FileVersion `3.0.0.0`、Host `3.0.0.0`、Core Assembly/FileVersion 修正为 `3.0.0.0`；manifest schema 2、事件数据版本 2.0.0、存储 `pev3` 是独立轴。
- 当前候选门禁数字：Core 无头 **116/116**、Contracts v2 **497** / v3 **621**、Host **762**（含头部摘要）、JS **21+9**、Python **17**、mask **8**、Studio 带游戏 **71/71**（无游戏 69 pass/2 skip）。`tools/build_release.py` 现单入口产出 Core ZIP + Studio ZIP + 7 事件 + `SHA256SUMS.txt`，模板/Studio 内嵌/单根/notices 交叉校验；`--replace` 只允许项目 `dist/release-*` 并采用备份-交换-回滚。`scope.export-only` 三个官方模块修复使实机 all-roundtrip 三条 shader WARN 消失；旧证据日志保留于 Git 历史。
- 支持环境与公开状态更新：当前实测为 ADOFAI r152（`Assembly-CSharp` 3e8c565, 2026-12-20），历史 r150 基线不再作为候选实测版本；`GitHub Latest lts-2.1.0` 与 `v3.0.0-rc.1` 的旧资产风险仍公开存在，3.0.0 未满足 §6，不发布、不称 LTS。
