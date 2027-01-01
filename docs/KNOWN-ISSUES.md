# PEV Known Issues（截至 2027-01-01）

本页是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md) 的辅助状态说明，不是新契约，也不增加任何接口。完整证据/复现见 [独立第三方审计](./THIRD-PARTY-AUDIT-2027-01-01.md)。

## 发布阻断项（3.0.0 之前必须关闭）

- Studio `simulate_script`/`simulate_graph` 的 Node `vm` 逃逸；不要对不可信 `.event` 脚本运行。
- 旧 3.0.0 已撤回；在 §6 门禁通过前只能发 `3.0.0-rc.N`，不得发 `3.0.0`。
- NoiseField 数据版本与 content-hash 兼容、`ApplyNativeMask` 的 mask 外回漏、alpha-mask 多实例 tag/cutoff 问题。
- 四类对象（AddParticle/AddText/AddObject）参数面板/Studio 校验未泛化；在补齐前不要把“四类完整支持”作为已发布承诺。
- 旧 `pev2:` 自动迁移没有自动备份/回滚；需要补。
- Windows 干净检出的 Studio 文档 parity 因 CRLF 失败（68/69）；发布构建不可按字节复现；发行 ZIP 缺许可 notices。
- 旧文档/旧 commit hash/坏链接、旧 NO-GO 报告横幅、旧 bundle hash 需清理或标历史。

## 已撤销

- 2026-12-31 的 `v3.0.0` 正式 Release。其资产元数据留档于独立审计；不得再指向它作为当前发行。
