# 随 Core 分发的第三方组件

- Jint 4.17.0，BSD-2-Clause；`Jint-LICENSE.txt` 来自其 NuGet 包声明的源码提交 `f0e4cbb55467b6e168c9da6392e402e8b3e65c2f`，上游为 <https://github.com/sebastienros/jint>。
- Acornima 1.7.0，BSD-3-Clause；`Acornima-LICENSE.txt` 来自其 NuGet 包声明的源码提交 `401bd62d8aeb9f7cbe7b6147937a87e0c71747a8`，上游为 <https://github.com/adams85/acornima>。

噪域事件包另行附带项目许可及 Phira-Pro 的许可和资源来源说明。

`docs/host-enums.json` 不是第三方代码/许可证文件，不在此目录的 notices 打包白名单中；它已从当前仓库树删除，不再随 Core/Studio ZIP、bundle 或任何事件包分发。用户需用本机合法 ADOFAI r152 安装运行 `tools/HostEnumCatalog`，把输出写到仓库外的本地目录，再通过 `PEV_HOST_ENUMS_PATH` 或 `--host-enums` 显式提供；没有目录时仅含 `Enum:` 的校验 fail-closed，公共 CI 只使用合成 fixture。历史上该目录曾随公开树/Studio ZIP 分发，相关副本的许可风险与现行本地生成方式见 [HOST-ENUM-CATALOG.md](../HOST-ENUM-CATALOG.md)。
