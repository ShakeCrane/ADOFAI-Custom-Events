# PEV Known Issues（截至 2027-01-01）

本页是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md) 的辅助状态说明，不是新契约，也不增加任何接口。完整证据/复现见 [独立第三方审计](./THIRD-PARTY-AUDIT-2027-01-01.md)。

## 2027-01-01 修复候选已落地（尚未发布）

- Studio `simulate_script` 现在默认拒绝执行；MCP 不再把它标为 readOnly；需要人类显式设 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` 才用于自写/已审计脚本。**残余**：启用后仍是进程内 Node vm，不是真正沙箱，后续必须换独立受限进程。
- `.gitattributes` 固定生成文档 LF；干净检出测试 69/69。
- 为全部官方事件/Core/Studio 分发补 LICENSE 与第三方 notices（已本地构建验证）。
- 7 个 manifest 增加 `legacyContentSha256V1`（2.0/2.1/撤回 3.0 旧内容指纹）；ChartDependencies 的锁选择接受白名单旧指纹。V3-09 测试通过。
- NoiseField 增加最终 keep-mask、per-mask alphaCutoff 阈值化、per-target-tag alpha mask；bundle 已由 Unity 重建并核对 10 个 kernel。新增 8 个静态/CPU 合约测试通过。
- 四类原生参数面板按 manifest.NativeDecorationType 泛化；新增 NF01–NF05 五个无头测试（111/111 通过）。
- v2→v3 首次保存前：若原谱包含 `pev2:` 且新文本已清除，Core 在原文件旁写入 `.pev3-migration.bak`，已有备份不覆盖；如果备份失败则中止写入。此路径尚无独立自动测试。
- 本地可复现构建：Core ZIP 改用固定时间戳写入，Studio ZIP 改用 `tools/zip_dir_deterministic.py`；连续两次重建 `PEV.Core-3.0.0.zip` 均为 `BD7CBB0D55…`，`PEV.Studio.zip` 均为 `A8D19A0203…`，7 个事件包也逐字节一致。

## 仍未闭合的发布阻断项

- 当前 HEAD 的隔离实机/截图证据（尤其 NoiseField 新遮罩与四类面板真实编辑器行为）。
- Host 公开 API/JS `pev.*` ABI 基线与版本身份冻结；`Native` 逃生口的公开承诺边界。
- 旧 `pev2:` 自动迁移备份已落代码，仍需真实旧谱实机验证；信任模型（只按 DLL 集合哈希）；全局资源压力。
- 文档中仍有旧 report 横幅/旧结论；发布可复现/CI 尚无固定 GameDir 哈希与托管 CI。
- 真实的新 `3.0.0` Release/标签尚未重建；在以上闭合前只保留 `v3.0.0-rc.1`。

## 已撤销

- 2026-12-31 的 `v3.0.0` 正式 Release。其资产元数据留档于独立审计；不得再指向它作为当前发行。
