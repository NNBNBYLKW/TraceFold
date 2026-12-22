# TraceFold 文档

[简体中文](README.md) | [English README](../README.en.md)

## 状态说明

- 桌面核心 Beta `v4.1.0-beta.1` 的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准；本页不预设具体标签或附件名。
- GitHub Release 中标签 `v4.0.0-stage5cc` 的可下载包是历史预发布构建，来自源码身份 `01264b7a086aebfcfa2f546d294def5076113e3e`。Stage 5C-C 能力矩阵、离线快速指南等标注该版本的旧版文档仅适用于该历史标签的公开包。
- [已发布 Stage 5C-C 的本地发布记录](development/releasing.md) 只保留历史打包与文档增强流程；不要用旧 Release 脚本的产物来说明桌面核心 Beta 的发布或验收。

## 普通用户

TraceFold 是 Windows 本地媒体整理工具，提供待入库处理、正式文件库和词表分类。

1. [中文 README](../README.md) / [English README](../README.en.md)：身份说明与下载入口。
2. [使用指南](getting-started.md)：解压启动、三个目录、扫描处理、入库与资料管理。
3. [离线快速指南](offline-quick-start.md) / [Offline quick start](offline-quick-start.en.md)。
4. [Stage 5C-C 能力矩阵](capability-matrix.md) / [Stage 5C-C capability matrix](capability-matrix.en.md)。
5. [常见问题与排障](troubleshooting.md)。
6. [支持与反馈](../SUPPORT.md)。

适用系统及已知限制见 [版本状态](../README.md#版本状态)。

## 开发者

从 [开发文档](development/README.md) 开始：

- [源码起步](development/getting-started.md)：环境、依赖、构建和启动。
- [工作区布局](development/workspace-layout.md)：源码、缓存、交付物与证据的当前位置。
- [测试与证据](development/testing.md)。
- [已发布 Stage 5C-C 的本地发布与交付检查](development/releasing.md)：历史公开包的打包步骤，不是本源码树候选的发布流程。
- [桌面组件说明](../apps/media-desktop/README.md)。
- [正式文件库失效记录（当前源码/候选构建）](media-library-missing-records.md)，不适用于已公开的 `v4.0.0-stage5cc` 旧包。
- [API / Web 开发入口](DEVELOPMENT_ENTRYPOINTS.md)、[环境约定](ENV_CONVENTIONS.md)、[架构规则](ARCHITECTURE_RULES.md)。

## 桌面核心 Beta（当前源码与候选）

以下主题文档描述当前源码与桌面核心 Beta v4.1.0-beta.1 的接缝、边界和验证范围，不代表 GitHub Releases 已提供具体附件的功能承诺：

- [统一搜索](development/search.md) 与 [保存的文件库视图](development/saved-views.md)
- [漫画库与 CBZ 阅读器](development/comic-reader.md)、[电子书正式库](development/ebook-library.md)、[音乐库与播放接缝](development/audio-library.md)
- [软件库开发说明](development/software-library.md) 与 [软件包导入规则](development/software-packages.md)
- [数据与空间界面](development/data-spaces-ui.md)、[存储使用](development/storage-usage.md)、[受管空间迁移](development/managed-space-migration.md)、[用户数据保护入口](development/user-data-protection.md)
- [文件库生命周期](development/library-lifecycle.md)、[当前活动源码接缝](development/current-activity.md)、[外部只读连接](development/read-only-ipc.md)、[本地只读自动化接口](development/automation-api.md)

## 产品验证

- [Stage 5C-C 视觉/UIA 指南](media-desktop-stage5cc-visual-uia-test-guide.md) 与 [验收记录](media-desktop-stage5cc-visual-uia-acceptance.md)：仅适用于历史 `v4.0.0-stage5cc`。
- [正式文件库失效记录验收指南（当前源码/候选构建）](media-library-missing-records-test-guide.md)。
- [历史 Stage 5C-C 发布验收摘要](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/ACCEPTANCE-SUMMARY.zh-CN.md)。

测试报告与构建产物由本地运行生成，不属于新克隆必备文件；对应位置见 [工作区布局](development/workspace-layout.md)。

## 解释与历史参考

这些文档用于理解设计背景与对应日期的决定，不作为当前安装或开发步骤：

- [桌面端设计](superpowers/specs/)、[计划](superpowers/plans/)和[复核记录](superpowers/reviews/)。
- [阶段历史与归档导航](archive/README.md)。
- [技术路线总览](技术路线总览.txt)、[软件最终需求](软件最终需求.txt)。
