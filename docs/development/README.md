# 开发文档

在仓库根目录进行开发。桌面端的环境、依赖和启动步骤见 [源码起步](getting-started.md)；实际分支和 HEAD 以 Git 为准。

本页目录描述本源码树当前源码与桌面核心 Beta 的开发状态。桌面核心 Beta v4.1.0-beta.1 的下载和可用性以 [GitHub Releases 列表](https://github.com/NNBNBYLKW/TraceFold/releases) 为准。GitHub Release 中标签 `v4.0.0-stage5cc` 的下载包属于历史预发布；[本地发布与交付检查](releasing.md) 中的 Stage 5C-C 旧脚本只用于该历史标签，不能代表桌面核心 Beta 的发布或验收。

| 需要做的事 | 文档 |
| --- | --- |
| 准备桌面开发环境、构建与启动 | [源码起步](getting-started.md) |
| 查源码、缓存、交付物与证据位置 | [工作区布局](workspace-layout.md) |
| 查自动扫描与页面周期核对的契约 | [刷新与页面核对](refresh-scheduling.md) |
| 查当前空间统一搜索与结果导航接缝 | [统一搜索源码接缝](search.md) |
| 查当前 Host 的外部只读命名管道、显式授权与生命周期接缝 | [外部只读连接](read-only-ipc.md) |
| 查本地只读自动化协议、CLI 与受控查询接缝 | [本地只读自动化接口](automation-api.md) |
| 查当前空间处理与恢复活动的只读界面接缝 | [当前活动源码接缝](current-activity.md) |
| 查界面偏好、语言与外观契约 | [界面偏好、语言与外观](ui-preferences-localization.md) |
| 查“数据与空间”源码切片与加载边界 | [数据与空间界面](data-spaces-ui.md) |
| 查创建空白 managed 空间与失败事实 | [创建空白 managed 空间](managed-space-creation.md) |
| 查受管空间迁移、App 根维护生命周期与 preview drain | [受管空间迁移源码接缝](managed-space-migration.md) |
| 查 FFmpeg 子进程 Job、取消与释放边界 | [媒体子进程生命周期](media-process-lifetime.md) |
| 查当前空间角色路径、逻辑用量与卷容量只读映射 | [当前空间存储使用](storage-usage.md) |
| 查普通用户备份、恢复与原件选择接缝 | [用户数据保护入口](user-data-protection.md) |
| 查软件包目录/ZIP 预览、导入登记、启动入口和软件库边界 | [软件库开发说明](software-library.md) / [软件包导入规则](software-packages.md) |
| 查漫画筛选与 CBZ 阅读器源码边界 | [漫画库与 CBZ 阅读器](comic-reader.md) |
| 查音乐筛选、ffprobe 元数据与持久边界 | [音乐库与播放接缝](audio-library.md) |
| 查 PDF/EPUB 的电子书入库分类与正式库 PDF 阅读边界 | [电子书正式库](ebook-library.md) |
| 查保存文件库筛选的持久化与 UI 应用接缝 | [保存的文件库视图](saved-views.md) |
| 查文件库归档/移除/恢复、失效记录重新关联与操作回执边界 | [文件库生命周期](library-lifecycle.md) |
| 查品牌图标的源码接线范围 | [品牌资产接线](brand-integration.md) |
| 选择回归范围、运行测试、保存证据 | [测试与证据](testing.md) |
| 查看已发布 Stage 5C-C 的历史本地产包与文档增强步骤（不是本源码树候选发布） | [历史发布与交付检查](releasing.md) |
| 查看桌面项目配置和组件 | [桌面组件说明](../../apps/media-desktop/README.md) |
| 开发 API / Web | [对应开发入口](../DEVELOPMENT_ENTRYPOINTS.md) 与 [环境约定](../ENV_CONVENTIONS.md) |

普通用户使用 [产品指南](../getting-started.md)，不需要执行开发命令。

新克隆只包含版本控制中的源码与文档。本机 artifacts、dist、.cache、.worktrees 及项目 .packages 可能不存在；按当前任务生成或准备，不将它们缺失视为源码损坏。
