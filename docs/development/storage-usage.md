# 当前空间存储使用

“数据与空间”设置页提供当前 Host、当前空间的只读存储映射。用户选择“刷新存储使用”时，桌面端调用
`IStorageUsageService.RefreshAsync(CancellationToken)`；该 API 不接收路径、Space ID 或预算参数，刷新本身不会打开目录、定时轮询、清理、复制文件或绑定角色。当前 eligible 的目录角色行另有显式“打开文件夹”动作；数据库、WAL 和 SHM 文件角色不提供该动作。

实现入口：

- `apps/media-desktop/src/TraceFold.Media.Application/StorageUsage/StorageUsageContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/StorageUsage/StorageUsageService.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/StorageUsageViewModel.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Services/StorageUsageFolderOpener.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/SettingsPage.xaml`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/SettingsPage.xaml.cs`

`IStorageUsageTargetProvider` 从当前 Host 已绑定的上下文取得路径，不调用会绑定角色的 `DirectorySettingsService.LoadAsync`，也不推导 Legacy Software/Cache 默认目录。其业务配置读取不修改记录，但可能查询现有只读设置数据库；SQLite 的正常读取如产生 WAL/SHM 记账变化应据实记录，不能把整个传递层宣称为无数据库访问或无任何文件系统写入。Managed 空间从自身 descriptor 分别取得 Software 与 Cache 路径；Legacy 没有这两类真实契约时，两者分别显示“未配置”。完整角色集合为 Inbox、Library、Work、Logs、Software、Cache、Database、Database WAL 和 Database SHM；不得把 Software 与 Cache 合成一行。

每个角色单独显示目标路径、状态、逻辑字节数、文件数、目录数、跳过的链接数、预算截断标志、卷键和稳定错误码。纯文件系统 probe 读取的是文件/目录元数据，不读取业务内容；这些计数不是物理分配、可回收空间、权限或写入能力。`Missing`、`Unreadable`、`Partial` 和 `Unknown` 不使用成功零值替代；部分值只表示已观察下界。

同一 Host 生命周期内，第二次及后续手动刷新可逐角色显示“较上次刷新”的逻辑字节差。比较按角色维护：只有该角色连续两次为 `Complete`、两次 `TargetKey` 均非空且相同、`VolumeKey` 相同、逻辑字节均存在时才产生有符号差值；相同值显示零。整张快照为 `Partial` 时，其中连续 `Complete` 的角色仍可比较，其他角色或目标变化的角色会先丢弃自身旧基线。整次 `Failed` 清空全部比较基线；首次测量、取消和晚到结果不推进基线，缺失或不可比的行不显示增减。

该差值只表示两次已观察的逐行逻辑占用变化，不是物理分配、可释放空间、清理建议或角色合计。共享/嵌套目标仍分别保留，不因变化值相加；界面和契约都不提供删除动作。

`Complete` 目录以及根已成功开始的 `Partial` 目录可以使用打开动作。点击时通过当前 Host 的同一个 `IStorageUsageTargetProvider` 重新取得实际目标，并要求角色、目录类型、配置状态和完整路径仍与当前行一致。相对路径、网络路径、文件角色、空值、根或任一祖先 reparse point 都会被拒绝。`DisplayPath` 只用于识别当前行，`TargetKey` 不是启动权限。Managed 根若以 volume-GUID 形式提供，就保留该生产路径交给目录专用 Windows API；无法解析或启动时显示本地化 unavailable/failed 状态，不使用显示文本重新推导路径。

目录 resolve 是异步的；返回后会再次读取同一 Host provider 并复核同一角色和路径，再在取得关闭、迁移共用的 UI-operation gate 之前完成最后一次目录根与祖先 metadata 检查。取得既有准入 lease 后只检查取消，并通过 folder-only `Launcher.LaunchFolderAsync` 交给操作系统。Stale row、取消、离开页面、关闭或 lease 拒绝会在交给 Windows 前阻止目录动作；WinRT 已接手该调用后不撤回已发出的请求，页面只按原 completion/drain 规则等待结束。
`IStorageUsageFolderOpener` 的生产实现为 `WindowsStorageUsageFolderOpener`，构造依赖仅为 `IStorageUsageTargetProvider` 与 `IUiWriteGate`；不使用进程启动器、shell 命令或 Explorer 参数。

卷的 `TotalBytes`/`AvailableBytes` 单独显示，绝不相加进角色逻辑用量。共享或嵌套路径分别保留角色行，并通过 overlap facts 展示关系；契约和页面都没有角色合计值。角色行、重叠关系和卷容量来自同一次刷新但不是原子快照，刷新期间和之后的文件系统变化可能使各行处于不同观察时刻。

详情预算默认最多 10,000 个文件、2,000 个目录、深度 32 和 2 秒软检查点。预算或耗时检查点命中、跳过 reparse point 都会把观察标为不完整；它不是硬 IO timeout，也不会遗弃仍在进行的后台工作。取消刷新后，页面保留已有结果和 active/busy 事实，直到底层 probe 真正结束。关闭或离开 DataSpaces 页会取消在途刷新；应用关闭协调器先封闭 Activity 和 Storage Usage 的 admission、取消 Storage Usage 在途工作，并等待其真实 refresh/probe completion signal 后才继续 audio、reader、metadata、media 和 Host drain。Cancel callback 首败会记入既有 shutdown failure，但不会提前释放 Host 或 root lease。

离开 DataSpaces 页或卸载页面会在第一个 await 前同步隐藏旧行的打开动作并启动在途 open cancellation，同时保留上次只读快照的行、卷和重叠。重新进入时，这些快照仍可直接从当前同一行再次尝试打开；每次新点击都会重新核验当前页面、同一 row 实例、当前 Host provider、路径、根和祖先。设置保存的 `IsBusy` 关闭 folder-open 外部门并取消当前 folder intent，但不取消原 refresh/DataProtection，也不禁入 DataSpaces 或重跑 DataSpaces/Recovery activation。

稳定自动化入口为 `StorageUsageSection`、`StorageUsageHeading`、`StorageUsageRefreshButton`、`StorageUsageStatus`、`StorageUsageRows`、`StorageUsageVolumes`、`StorageUsageOverlaps` 和 `StorageUsageIssues`。动态角色、卷、重叠与问题行只使用可访问名称，不生成路径或 GUID AutomationId。中英文资源分别提供静态标签与运行时状态。
动态目录动作也不生成路径或 GUID AutomationId；按钮文本使用 `StorageUsageOpenFolder`，可访问名称使用 `StorageUsageOpenFolderAccessibleNameFormat` 并按角色本地化。

## 当前验证边界

- Application/Desktop/Infrastructure 测试分层覆盖 9 个角色、typed/重复/包含 identity、Unknown/冲突/非法值、预算与取消、Software/Cache 独立行、逻辑用量与卷容量分离、共享/嵌套不合计、partial lower bounds、reparse/budget 标志，以及关闭时等待 active refresh completion。
- Infrastructure 测试使用隔离合成数据覆盖真实 EF/SQLite 查询、owned 普通文件树与 `DriveInfo` 卷信息、main-file 不变检查；它们不启动真实 Host、GUI、current-source UIA 或生产 namespace。
- Reparse point 与访问拒绝行为仍由 fake 覆盖，未验证恶意符号链接或敌意并发。实际 journal mode 与 WAL/SHM sidecar 变化在当前受控结果中可能为 `Unknown`，不得写成所有读取模式均零副作用。
- soft elapsed budget 是操作间检查点，不是中止未完成 IO 的硬 timeout；应用关闭会等待实际 refresh/probe completion 后再释放 Host/root lease。
- 目录打开动作的真实产品窗口、Explorer、volume-GUID 兼容性与目标测试须在受控桌面环境单独验证；生产图编译通过不替代这些运行结果。
