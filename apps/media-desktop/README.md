# TraceFold Media Desktop

> 本页描述本源码树桌面源码与桌面核心 Beta 的开发状态。桌面核心 Beta v4.1.0-beta.1 的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准；GitHub Release 中标签 `v4.0.0-stage5cc` 的下载包及说明仅适用于历史预发布。

TraceFold 的原生 Windows 桌面媒体整理客户端，提供待入库扫描、照片与视频预览、同名 MP4/M4A 前置处理、正式入库、资料编辑、搜索筛选和词表管理。

当前漫画源码在正式文件库详情中保留基础信息、阅读和进度入口，并在同一应用 Host 内打开独立、可调整大小和最大化的页序编辑窗口。一个资料空间同时只保留一个漫画编辑器；窗口、写所有权和关闭顺序的真实验收仍待对应产品运行。

当前音乐源码为每个 Host 的主窗口增加一条手动系统媒体控件桥，使用 session-issued ticket 和既有应用队列处理播放、暂停、前后曲及有界 seek；启动恢复不会自动播放。真实系统媒体面板、后台/锁屏、键盘按钮、音频输出和关闭顺序仍待产品运行验收。

当前开发源码把 `.pdf`、`.epub` 识别为单一 `EBook` 类别并接入扫描、正式入库、
筛选、搜索和电子书标签。活动正式库 PDF 另有 Windows 原生物理页阅读源码入口，
PDF 物理页与可读 EPUB spine 章的最新成功位置保存在当前空间 SQLite 中，关闭应用后
可用同一内容身份恢复；同 Host 内存缓存继续保留，持久写失败时不会让旧成功记录覆盖
本次较新的可读位置。活动正式库 EPUB 另提供受控的有界纯文字章节阅读入口，不执行
脚本或样式，也不提供 Readium 富布局或精确段落持久恢复。Desktop 生产构建、真实窗口
和阅读视觉仍需对应验证。

普通用户使用 [产品下载与快速开始](../../README.md) 和 [使用指南](../../docs/getting-started.md)。开发者从 [开发文档](../../docs/development/README.md) 进入；[源码起步](../../docs/development/getting-started.md) 提供恢复依赖、构建与调试启动命令。

## 项目配置

| 项目 | 当前值 |
| --- | --- |
| 开发平台 | Windows 11 24H2（build 26100）或更新版本，x64 |
| SDK | 根 global.json 指定 .NET SDK 10.0.300，rollForward=latestPatch |
| UI 与目标框架 | WinUI / Windows App SDK；net10.0-windows10.0.26100.0 |
| 平台 / 运行标识 | x64 / win-x64 |
| 解决方案 | TraceFold.MediaDesktop.slnx |
| 桌面启动项目 | src/TraceFold.Media.Desktop/TraceFold.Media.Desktop.csproj |
| 程序文件名 | TraceFold.Media.exe |
| 依赖管理 | Directory.Packages.props；Directory.Build.props 指定项目内 .packages |

新克隆不包含 .packages 缓存、bin/obj、FFmpeg 或验收 driver 二进制，需要按对应开发或验证步骤准备。发布产品包包含 .NET、Windows App SDK 运行组件与 FFmpeg / FFprobe，普通使用通常无需另装；验证范围见 [版本状态](../../README.md#版本状态)。

## 组件与工具

- src/：Domain、Application、Infrastructure 与 Desktop。
- tests/：对应组件、架构及支持工具的测试。
- tools/TraceFold.Media.UiAcceptance.Support/：验收支持 CLI。
- [FFmpeg 固定清单](tools/ffmpeg/win-x64/manifest.json) 与 [第三方声明](tools/ffmpeg/win-x64/THIRD-PARTY-NOTICES.txt)。
- [winapp CLI 固定清单](tools/winapp/win-x64/manifest.json) 与 [来源说明](tools/winapp/win-x64/SOURCE-NOTICE.txt)。

开发构建使用 TraceFoldFfmpegSourceRoot 属性提供含 bin/ffmpeg.exe、bin/ffprobe.exe 的工具分发根目录；未提供工具时，前置处理会显示工具缺失诊断。发布脚本按清单核验工具大小与 SHA-256。组件声明不等于 TraceFold 项目的许可证。

## 开发参考

- [源码起步](../../docs/development/getting-started.md)
- [测试与证据](../../docs/development/testing.md)
- [Stage 5C-C 历史本地发布记录](../../docs/development/releasing.md)
- [工作区布局](../../docs/development/workspace-layout.md)
- [Stage 5C-C 视觉/UIA 指南](../../docs/media-desktop-stage5cc-visual-uia-test-guide.md)
- [Stage 5C-C 验收记录](../../docs/media-desktop-stage5cc-visual-uia-acceptance.md)
- [正式文件库失效记录（当前源码/候选构建）](../../docs/media-library-missing-records.md)

本源码树主题文档（边界以各页为准）：

- [统一搜索](../../docs/development/search.md) · [保存的文件库视图](../../docs/development/saved-views.md)
- [漫画库与 CBZ 阅读器](../../docs/development/comic-reader.md) · [电子书正式库](../../docs/development/ebook-library.md) · [音乐库与播放接缝](../../docs/development/audio-library.md)
- [软件库开发说明](../../docs/development/software-library.md) · [软件包导入规则](../../docs/development/software-packages.md)
- [数据与空间界面](../../docs/development/data-spaces-ui.md) · [存储使用](../../docs/development/storage-usage.md) · [受管空间迁移](../../docs/development/managed-space-migration.md) · [用户数据保护入口](../../docs/development/user-data-protection.md)
- [文件库生命周期](../../docs/development/library-lifecycle.md) · [本地只读自动化接口](../../docs/development/automation-api.md)
