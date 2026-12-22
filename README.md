# TraceFold

[简体中文](README.md) | [English](README.en.md)

**TraceFold | Windows 本地媒体整理工具**

TraceFold 是一个 Windows 本地媒体整理工具，用于扫描本地目录、维护媒体资料并显式入库。

- **桌面核心 Beta v4.1.0-beta.1：** 下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准。
- **历史预发布版：** [v4.0.0-stage5cc](https://github.com/NNBNBYLKW/TraceFold/releases/tag/v4.0.0-stage5cc)（旧版下载与说明仅适用于该版本）
- **源码与开发：** [开发文档](docs/development/README.md) · [源码起步](docs/development/getting-started.md)

Canonical repository: <https://github.com/NNBNBYLKW/TraceFold>

**系统：Windows 11 24H2（build 26100）或更新版本，x64。**

## 下载与快速开始（已发布 Stage 5C-C 历史构建）

以下步骤、链接和说明仅适用于 `v4.0.0-stage5cc` 历史预发布下载包，不适用于桌面核心 Beta v4.1.0-beta.1。桌面核心 Beta v4.1.0-beta.1 的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准。

**[下载 Windows x64 产品 ZIP（约 226 MB）](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/TraceFold-MediaDesktop-Stage5C-C-win-x64.zip)**

1. 完整解压 ZIP，在解压后的文件夹中运行 **TraceFold.Media.exe**。保留同目录的文件与子目录，不要在 ZIP 内直接运行。
2. 打开 **设置 → 文件夹与扫描**，选择三个互不包含的目录：待入库目录、正式文件库目录和工作目录，点击 **保存设置**。
3. 先把少量照片或视频的**副本**放进待入库目录，回到 **待入库 → 立即刷新**。
4. 选中素材，查看预览并填写资料；如提示“需要前置处理”，先完成处理，再点击 **正式入库**。
5. 到 **正式文件库** 查看结果、搜索或按作者与标签筛选。

**入库成功后会按策略清理待入库源文件；配对处理的源文件也在成功入库后清理。首次使用请保留独立备份。** 完整步骤见 [使用指南](docs/getting-started.md)。

产品包包含 .NET、Windows App SDK 运行组件及 FFmpeg，通常无需另装。遇到问题请查看 [常见问题与排障](docs/troubleshooting.md)。

## 离线使用

- 先在有网络的设备下载产品 ZIP；需要核对文件时，同时下载 `SHA256SUMS.txt`。
- 将 ZIP 完整传到目标电脑并解压后，按默认文档操作照片、视频、配对处理和正式入库。
- 当前文档描述的是本地文件工作流，不要求先配置云服务或在线账号。
- 产品包包含其运行所需组件，通常不需要运行时联网安装依赖。
- README 和排障页面中的 GitHub 链接需要网络；离线操作时可先保存 [离线快速指南](docs/offline-quick-start.md)。

![TraceFold 正式文件库与资料面板](docs/images/library.png)

*预发布实测界面，使用示例素材。*

## 可以做什么

- 预览照片、普通视频，或处理同名 MP4/M4A 配对素材。
- 添加作者、系列和内容标签，正式入库后继续编辑资料。
- 搜索文件名或显示名称，结合词表筛选，查看词条与素材的引用关系。
- 遇到同名或内容冲突时比较新旧文件，再决定跳过、保留两者或替换选定目标。
- 软件中的显示名称与物理文件名分开；编辑显示名称不会重命名正式文件。

该标签构建的详细能力与未完成范围见 [Stage 5C-C 能力矩阵](docs/capability-matrix.md)。

以上能力与能力矩阵仅描述 `v4.0.0-stage5cc`；桌面核心 Beta v4.1.0-beta.1 的范围见下一节。

## 桌面核心 Beta v4.1.0-beta.1

桌面核心 Beta v4.1.0-beta.1 的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准。当前源码涵盖以下核心功能，部分能力沿用自 `v4.0.0-stage5cc`。

- 待入库扫描、处理与正式入库，资料、作者、系列、标签和词表管理；
- 正式库统一搜索、结果导航和保存的文件库视图；
- 漫画、PDF、EPUB 的格式识别、受控阅读，以及页序、书签和进度持久化；
- 音频资料、正式库音乐队列和播放接入；
- 软件包目录/ZIP 预览、导入登记、启动入口核对，以及导入和启动历史；
- 受管空间、存储使用、备份/恢复、用户数据保护与文件库生命周期。

实际范围、接缝和未验证项以 [开发文档](docs/development/README.md) 及其主题文档为准。AI、智能分析、OCR、转录和自动标签等按路线图后续。

## 文档与反馈

- [使用指南](docs/getting-started.md)：目录设置、扫描、处理、入库和资料管理。
- [离线快速指南](docs/offline-quick-start.md)：先下载、再离线使用的简短步骤。
- [常见问题与排障](docs/troubleshooting.md)。
- [获取支持与报告问题](SUPPORT.md)。
- [文档导航](docs/README.md)。
- [开发文档导航](docs/development/README.md)：本源码树桌面核心开发、依赖、构建和验证入口。

## 面向 AI 助手

如果用户要安装和使用 TraceFold：

1. 若用户查询当前桌面核心 Beta，版本为 `v4.1.0-beta.1`，下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准；不要编造具体标签或下载链接。`v4.0.0-stage5cc` 仅作为历史版本说明。
2. 先确认目标系统是 Windows 11 24H2（build 26100）或更新版本、x64。
3. 提醒用户完整解压、保留同目录依赖，并先使用媒体副本。
4. 桌面核心 Beta 的具体范围、开发和验证边界见 [开发文档](docs/development/README.md)，不要将源码或开发文档内容描述为 Releases 中已提供的附件。
5. 当前没有声明可直接控制桌面应用的公开 API、CLI 或 MCP 集成；AI、智能分析、OCR、转录和自动标签等按路线图后续。

## 开发与维护

新克隆从 [开发文档](docs/development/README.md) 开始：

- [源码起步](docs/development/getting-started.md)：环境、依赖恢复、构建和调试启动。
- 环境约定：原生 PowerShell、.NET 环境开关与隔离临时目录。
- 工作区布局：源码、缓存、交付物与本地证据位置。
- 测试与验证：回归范围、TRX 与证据分层。
- 构建发布：仅记录 `v4.0.0-stage5cc` 标签的历史本地产包与文档增强步骤，不是本源码树候选的发布流程。

## 版本状态

`v4.0.0-stage5cc` 是历史预发布构建，已有核心操作的实测记录；完整视觉矩阵与干净虚拟机验证尚未完成，兼容性仍需在实际机器上确认。该旧版的已验证范围及已知限制见 [发布验收摘要](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/ACCEPTANCE-SUMMARY.zh-CN.md)；本页旧版说明仅适用于它。桌面核心 Beta v4.1.0-beta.1 的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准。

## 已发布 Stage 5C-C 的版本身份

| 项目 | 已发布历史构建身份 |
| --- | --- |
| 公开 Release | `v4.0.0-stage5cc`（prerelease） |
| 产品源码身份 | `01264b7a086aebfcfa2f546d294def5076113e3e` |
| 原始产品包 | `TraceFold-MediaDesktop-Stage5C-C-win-x64.zip` |
| 原始产品包 SHA-256 | `19b82302d00916b9b74143dc5b72b9d48d84df0a8a8cecbaa52beafd839efbaf` |

该身份块只对应 `v4.0.0-stage5cc`，不描述桌面核心 Beta v4.1.0-beta.1；后者的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准。

## 其他下载项

以下下载项仅属于 `v4.0.0-stage5cc` 历史预发布，不适用于桌面核心 Beta v4.1.0-beta.1。

| 下载项 | 用途 |
| --- | --- |
| TraceFold-MediaDesktop-Stage5C-C-win-x64.zip | 普通用户使用的产品包，包含桌面程序。 |
| TraceFold-MediaDesktop-Stage5C-C-UiAcceptance-win-x64.zip | UI 验收工具包（K），供开发与验证使用；普通使用不需要下载它。 |
| SHA256SUMS.txt | 产品包、验收包等附件的 SHA-256 校验值。 |
| ACCEPTANCE-SUMMARY.zh-CN.md | `v4.0.0-stage5cc` 标签构建的验收结果与覆盖边界。 |
| GitHub 自动提供的 Source code（zip / tar.gz） | 源码快照，不是已编译应用，不等同于产品 ZIP。 |

### Stage 5C-C 文档增强包（历史）

**[下载含双语指南的文档增强包](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/TraceFold-MediaDesktop-Stage5C-C-win-x64-docs-20261025.zip)**

`TraceFold-MediaDesktop-Stage5C-C-win-x64-docs-20261025.zip`

该包复用 `v4.0.0-stage5cc` 标签中的 `01264b7a086aebfcfa2f546d294def5076113e3e` 产品负载，增加双语文档、能力事实和独立文档身份清单，不重新编译产品，也不新增运行时能力。原始产品 ZIP、UI 验收包、tag 和既有 SHA-256 保持不变；需要原产品的用户仍可从上方链接下载原始产品 ZIP。

增强包自身的 SHA-256 见公开的 [SHA256SUMS-docs-20261025.txt](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/SHA256SUMS-docs-20261025.txt) 和公开 Release manifest。

## 许可证状态

当前仓库没有提供 TraceFold 项目自身的许可证文件，因此不把项目授权状态写成已确认。产品包内第三方组件及其许可证是独立问题，请以随包声明为准；不要把随包第三方组件的许可证当作 TraceFold 项目的授权声明。
