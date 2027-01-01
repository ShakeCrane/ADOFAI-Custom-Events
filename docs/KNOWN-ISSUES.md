# PEV Known Issues（截至 2027-01-01）

本页是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md) 的辅助状态说明，不是新契约，也不增加任何接口。完整证据/复现见 [独立第三方审计](./THIRD-PARTY-AUDIT-2027-01-01.md)。

## 2027-01-01 修复候选已落地（尚未发布）

- Studio `simulate_script` 现在默认拒绝执行；MCP 不再把它标为 readOnly；需要人类显式设 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` 才用于自写/已审计脚本。**残余**：启用后仍是进程内 Node vm，不是真正沙箱，后续必须换独立受限进程。
- `.gitattributes` 固定生成文档 LF；Studio 测试有 `ADOFAI_GAME_DIR` 时 70/70，无游戏目录时 68 pass / 2 skip（native build 用例需要游戏）。
- 为全部官方事件/Core/Studio 分发补 LICENSE 与第三方 notices（已本地构建验证）。
- 7 个 manifest 增加 `legacyContentSha256V1`（2.0/2.1/撤回 3.0 旧内容指纹）；ChartDependencies 的锁选择在比较旧 AssemblySha **之前**接受白名单旧指纹，因此 native 包旧 DLL 指纹不同也能选中。V3-09 用“错误 AssemblySha + 旧内容指纹”的 native 形状回归通过（111/111）。
- NoiseField 增加最终 keep-mask、per-mask alphaCutoff 阈值化、per-target-tag alpha mask；bundle 已由 Unity 重建并核对 10 个 kernel。新增 8 个静态/CPU 合约测试通过。
- 四类原生参数面板按 manifest.NativeDecorationType 泛化；新增 NF01–NF05 五个无头测试（111/111 通过）。
- v2→v3 首次保存前：原谱一包含 `pev2:` 就在原文件旁写入 `.pev3-migration.bak`（即使新文本仍有混合残留也不漏），已有备份不覆盖；先写临时副本、校验长度、再 Move，失败则中止写谱。此路径尚无独立自动测试。
- 本地可复现构建：Core ZIP/Studio ZIP 固定时间戳；所有 Core/Host/事件 csproj 显式 `<Deterministic>true</Deterministic>`；**强制全量重建两次**后 `PEV.Core-3.0.0.zip` 与 7 个事件包逐字节一致，已同步模板。尚无固定 GameDir 程序集哈希记录。
- Host 公开 API 3.0.0 baseline 已加入：`tools/check_host_abi.py` + `tools/abi/PEV.Host.ADOFAI-3.0.0.txt`（717 entries），并接入 `build_release.py`；当前构建通过 `PEV.Host.ADOFAI public ABI OK`。JS `pev.*` 3.0.0 baseline 已加入：`tools/abi/PEV.Script-3.0.0.json`（21 signatures / 9 callbacks），由 Studio parity 测试强制只增不减；测试 70/70。
- 新增 `.github/workflows/studio-ci.yml`：Windows runner 上 `npm ci` → `npm test` → `check_script_api.py`。GitHub Actions 已实际运行并成功（`c87a521`、`baa37c2`、`d9a35ce` 等；最新 `f1d38a9` 触发）。**Core/Host ABI、Unity/实机与 Core 测试仍未接入托管 CI**（runner 没有 ADOFAI 程序集）。

## 仍未闭合的发布阻断项

- **当前干净重建候选实机证据**：`docs/evidence/2027-01-06-current/`，候选 `D8D25FE8…`（`IncludeSourceRevisionInInformationalVersion=false`+全仓 LF 后；两次全清重建及模板提交后重建哈希一致，模板 7/7 相同）。`test_game.ps1` 9 模式全 PASS；`all-loaded` 当前 7 包/8 事件全注册；`all-roundtrip` 8 事件插入→保存→重开→存活→导出；`native-families` AddText/Particle/Object 的 key 注入真实 `GCS.levelEventsInfo`；两个 mask 场景 DONE，alpha dump 恢复。**仍缺**：真实 Inspector 点击/截图，text/multi-tag/cutoff/glow 像素断言，all-roundtrip 日志三条 shader/bundle WARN 解释与修复。旧 `2027-01-01-current` / `01-02-current` / `01-05-current` 已标历史。
- `test_game.ps1 -Diagnostics` 在当前源码失败：`IncludeDiagnostics=true` 的旧 `Diagnostics/BridgeProbes.cs` 与 `V2Harness.cs` 仍引用已迁走的 `PEV.Bridge`/`PEV.Output` 命名空间（CS0234 ×3）。而且 [V2Harness.cs](../src/PEV.Core/Diagnostics/V2Harness.cs) 的 `V2-BOOT-PURE` 断言还把 `CoreVersion == "2.1.0"` 写死，说明它是 2.1 时代考试台，不只是编译坏了。**当前 7 包实机 suite 需要新写一个小型 3.0 探针，不要修旧套件。**
- `Native` 逃生口的公开承诺边界；`pev.*` 基线目前由 Studio test 与 `tools/check_script_api.py`（`build_release.py` 调用）校验，尚未接入 MCP 的运行时读取。
- 旧 `pev2:` 自动迁移备份已落代码，仍需真实旧谱实机验证；信任模型（只按 DLL 集合哈希）；全局资源压力。
- 文档中仍有少量历史措辞；Core 测试/固定 GameDir 哈希尚未接入托管 CI。
- 真实的新 `3.0.0` Release/标签尚未重建；在以上闭合前只保留 `v3.0.0-rc.1`。**`v3.0.0-rc.1` 是历史预发布、不受支持**：其七包 manifest 版本为 3.0.0，内容/AssemblySha 不在当前兼容白名单，用它保存过的谱面升级后事件会失去绑定；受影响的 7 个事件需删除后重新添加。

## 已撤销

- 2026-12-31 的 `v3.0.0` 正式 Release。其资产元数据留档于独立审计；不得再指向它作为当前发行。
