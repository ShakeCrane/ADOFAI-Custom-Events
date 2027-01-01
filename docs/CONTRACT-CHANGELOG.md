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
