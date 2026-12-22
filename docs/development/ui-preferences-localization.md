# 界面偏好、语言与外观

桌面端把界面偏好保存在数据根目录下的 `ui-preferences.json`。文件由应用严格读写。
未保存 EPUB 阅读设置时继续写旧 schema `1`：

```json
{
  "schemaVersion": 1,
  "language": "system",
  "appearance": "system",
  "updatedAt": "2026-10-25T20:15:00.0000000Z"
}
```

- `language`：`system`、`zh-Hans`、`en-US`
- `appearance`：`system`、`light`、`dark`
- `updatedAt`：UTC 时间，写入时保留七位小数秒

用户显式“记住当前阅读设置”后写 schema `2`；顶层新增一个有界的
`readingSettings` 对象，语言、外观和更新时间仍是同一文档字段：

```json
{
  "schemaVersion": 2,
  "language": "system",
  "appearance": "system",
  "updatedAt": "2026-12-06T10:00:00.0000000Z",
  "readingSettings": {
    "fontSize": 18,
    "colorScheme": "application-default"
  }
}
```

- `fontSize`：`14` 到 `28`，步长 `2`
- `colorScheme`：`application-default`、`white`、`paper`、`dark`

`1` 版本必须按原四字段严格读取；`2` 版本必须同时包含且只包含该阅读设置对象。
修改语言/外观时从运行时最新文档复制 `readingSettings`，修改阅读设置时复制最新语言/
外观；同一 `UiPreferencesRuntime` gate 串行化两类保存。坏值、未知嵌套字段、重复字段
或不支持版本仍整体拒绝且不覆盖原文件。

文件缺失时使用 System/System 的内存默认值，不自动创建文件。读取上限为 64 KiB；文件无效、超大或不可读取时不覆盖原文件，并在设置页说明已回退到系统默认值。当前版本不会自动替换无效文件，需要后续显式修复流程。保存使用同目录临时文件和替换操作；保存失败时本次运行仍应用所选外观，但语言未应用，并明确提示下次启动恢复先前设置。设置页重复激活不会清除本次运行的会话外观。

语言选择只在下次启动生效。启动时在加载 XAML 和 MRT 资源前设置 `PrimaryLanguageOverride`；`system` 在唯一语言策略中按系统语言解析为 `zh-Hans` 或 `en-US`。Windows App SDK 对非打包应用的这个覆盖只作用于当前进程，不跨会话持久化；偏好文件才是持久来源。外观通过窗口根元素的 `RequestedTheme` 即时应用；同一根表面使用 `ApplicationPageBackgroundThemeBrush` 提供与当前元素主题一致的基础背景，使导航 Acrylic、内容层和半透明卡片在该表面上组合。高对比度模式下由系统主题接管。

`UiPreferencesStartup.Load()` 继续使用 legacy 本地数据根。显式 `Load(AppDataPaths)` 从 managed primary 的空间完整路径读取偏好，并提供可替换的语言应用委托用于纯测试。`ManagedSpaceLaunchPaths.FromReadyContext` 只按 `managed-v1` 契约把已解析的 `SpaceContext.DataRoot.CanonicalPath` 映射到数据库、日志和工作路径，本身不访问文件系统。`ManagedSpaceLaunchResolver.ResolveAsync` 在 AppInstance 路由前只做 ready 解析与 SpaceId 复核；确认 primary 后，`ManagedSpaceLaunchSession.AcquireResolvedPrimaryAsync` 才获取 `OpenExistingSpace` lease、再次复核 acquired context 并返回持有该 lease 的会话。secondary 不调用 Acquire，且该路径不启动 Host、日志、数据库或 worker。`App` 持有该 session；`AppShutdownCoordinator` 先关闭前台 UI 写入口，随后执行元数据刷新，再通过现有 `IMediaOperationCoordinator` 拒绝并排空后台/前台在途操作，最后停止 Host。只有全部阶段明确成功才报告可释放 lease，任一超时或异常均保留 lease 到进程退出兜底。元数据编辑的普通防抖保存失败仍显示既有错误，但显式 shutdown flush 会把失败或版本冲突转换为 typed `MetadataFlushFailedException`，由 registry 聚合后阻止“已完全停止”。managed 设置边界只接受当前空间固定的 `inbox`、`library`、`work` 物理角色；同物理目录的 alias 返回 canonical 路径，外根或 identity 无法验证时拒绝。Load 为 null 或全空时返回空结果且不创建目录或配置。SQLite `ReadWrite` 只描述连接模式，不代表缺失数据库已由 Initializer 创建或迁移并经过实测。

owned recovery 在 genuine target/source receiver 激活前没有普通 Host 数据根。该启动选择阶段只使用进程内默认偏好，不打开或创建 sandbox 下的 `ui-preferences.json`；其 session-only 保存明确返回未持久化。目标或源 Host 成功激活后，Host 自己的显式数据路径恢复使用正常文件偏好实现。生产 recovery、普通 managed 和 legacy 启动不采用这段 in-memory 分支。

字符串资源位于 `Strings/en-US/Resources.resw` 与 `Strings/zh-Hans/Resources.resw`。当前源码已覆盖主窗口、Shell、待入库、正式文件库、词表管理、设置页及其现有对话框的静态人类可读属性；页面和对话框代码中的动态操作结果、状态、验证提示及无障碍名称均通过 `IUiStringProvider` 按稳定 key 投影。待入库卡片状态按 `InboxItemState` 投影，processing 进度文字按 `ProcessingJobStatus`、可空 `ProcessingSummaryDto.StepKey` 和原进度百分比投影；后端的 `StatusText`/`StepText` 以及用户 `DisplayName`、实际文件名和原始 `Message` 保持原值，不参与自身状态的本地化替换。未知状态、未知步骤或不完整事实使用明确的本地化 fallback，不展示枚举名、step key 或中文显示文字充当翻译。诊断条目的标题、结论、影响、指导、事实标签和动作标签仍在桌面呈现层按稳定 item/error/fact/action 标识投影，原始快照和复制摘要 writer 不变。

程序化查询由 `MrtUiStringProvider.Get` 先读取当前语言资源。MRT 不可用或单项缺失时通过 `UiStringFallback` 读取内置英文。未知键仍抛出异常。`LookupRaw` 单独报告原始查询状态，不使用回退。单曲追加到音频队列时，新增反馈保留曲目名，重复反馈说明音轨已在队列中。两项均有中英资源。

`MrtUiStringProviderTests` 逐一核对 `UiTextKey` 的中英资源、英文回退和格式参数数量。文件库仅由 XAML 使用的标签按实际 `x:Uid` 属性查找，避免让同名标量与属性子树冲突。两语 resw 的键集、非空值、唯一性和占位符也须一致。

受管 XAML、静态 AutomationId 与动态名称的现行范围见 `stage5cc-uia-current-coverage.json` 的 `managedXamlFiles`、`currentStaticIdCount`、`uncontractedStaticIds` 和 `dynamicNameContracts`。历史共享清单 `stage5cc-uia-contract.json` 保留 387 个已登记条目。新增控件仍逐个核对文件、ID、控件类型和唯一性；动态名称逐项声明精确 x:Bind、来源代码及双语资源 key，不以通配符放行。33 个 `scenarioText` 均有 zh-Hans/en-US 且状态为 `Ready`，既有稳定 AutomationId 和 main-chain key 未改名。用户文件名、显示名、自建词条、原生控件名称和 provider 生成文本仍按各自来源处理。

待入库扫描结果不只显示后端自由文本：`ScanOutcome` 决定完成、未配置、配置无效或失败的本地化文案，完成分支再使用 `ObservedFiles`、`CreatedItems`、`UpdatedItems` 三个计数字段。处理命令优先按稳定 `ProcessingCommandResult.Code` 投影，只有缺码时才回退到 `ProcessingCommandOutcome`；恢复副本的 `restore.reconfirmation_required.processing` 有独立双语重新确认提示。实现不解析或改写后端 `Message`，其中可能包含的用户姓名、CJK 文件名和路径保留原值，结构化诊断仍由原结果和诊断来源持有。`CommonCancel` 这个 XAML UID 及其 `CommonCancel.Content` 子树保持不变；代码侧通用取消文本使用独立 `CommonCancelLabel` 逻辑键，避免同一路径既作资源叶又作子树。

UIA 合同中，稳定 AutomationId、导航键、错误码、控件类型、模式和作用域不随语言变化。`UiAutomationContractTests` 和 StartupLayout 场景可显式选择 `zh-Hans` 或 `en-US`；合同中的 static Name 使用双语投影，英文缺少投影时明确失败，不会静默回退。完整 English UIA 运行、窗口级语言切换、真实主题和真实用户数据仍未验证，不能由资源覆盖或纯测试推断通过。

实现入口：

- 严格 DTO/codec：`TraceFold.Media.Application/Preferences/`
- 文件存储与运行时：`TraceFold.Media.Desktop/Preferences/`
- 启动语言策略、字符串 provider 与 MRT adapter：`TraceFold.Media.Desktop/Localization/`
- 待入库状态与 processing step 投影：`TraceFold.Media.Desktop/Localization/InboxStateTextPresenter.cs`
- 历史 UIA 注册项与现行静态/动态覆盖：`apps/media-desktop/tools/ui-acceptance-contract/`
- 外观策略：`TraceFold.Media.Desktop/Appearance/UiThemePolicy.cs`

W1 managed 启动源码链路已接通到 `Program`：PackageProbe 参数优先且行为不变；无参数保持 `TraceFold.MediaDesktop` legacy instance key 且不访问 space registry；`--managed-space-id <canonical GUID>` 的纯解析结果生成 `TraceFold.MediaDesktop.Space.<guid:N>` key。缺值、未知参数、重复/冲突 SpaceId、相对或非 canonical 值及 unassigned default SpaceId 均被拒绝，不生成全零 managed key，也不静默回退 legacy。managed 路径先经唯一 Backend 工厂的稳定 namespace `LocalApplicationData/TraceFold.SpaceRegistry` 只读解析 registered physical identity/descriptor/ready，再执行 AppInstance routing；secondary 仅 redirect，primary 获取 `OpenExistingSpace` cooperative lease、读取该空间偏好并使用 `AddMediaManagedSpaceInfrastructure(paths, lease)` 构建 Host。该 Host 在 `StartAsync` 前显式加载 guarded `IDirectorySettingsStore`；managed 连接使用 SQLite `ReadWrite`，不会因连接字符串而自动创建缺失库。前台偏好保存、设置目录及其启动重初始化、扫描计划、文件库排序、缺失记录移除、命名预设保存/删除、批量编辑与撤销、词表创建/改名/删除/撤销/合并，以及手动扫描、恢复重试和批量元数据应用均在 Desktop UI 命令边界共享 `IUiWriteGate`；该门只控制新 UI 写，并将 lease 计入现有 `IMediaOperationCoordinator`，不新增第二计数器。Ingest、Processing 与冲突解决已由同一后端 operation gate 完整覆盖，不重复包装。四个 managed settings 稳定码在设置页有独立中英文投影，未知码保持本地化通用失败提示且不直显原始 `Message`。设置页在 Load、目录 Save 和刷新计划读取路径捕获守卫抛出的 typed `ManagedDirectorySettingsException`，经既有 presentation 投影后终止当前成功路径。目录 Save 会调用启动重新初始化；只有最终 `StartupState.Ready` 才显示完全成功。目录已持久化但最终为 SetupRequired/Failed 时显示独立双语 partial-success，明确目录已保存、初始化尚未就绪，不把目录保存改写成失败。owned validation observer 对同一 Ready 状态独立 fail-closed。启动/resolve/admission/preferences、Host shutdown 与 legacy/managed release 都记录目标根无关的 `DesktopLifecycleOutcome`；它保留稳定 phase/code、异常类型/HR 和 primary/cleanup 分类，由 Program 在窗口循环返回后以 stderr、调试通道和必要交互提示呈现，并决定非零进程退出码。目标日志仍可在 Host 存活期间记录 `DesktopLaunchFailed ErrorCode={ErrorCode}`，但 release 阶段不依赖 Host dispose 时已关闭的 Serilog，也不会为诊断提前创建目标日志、数据库或事件源。session 由 `App` 持有，只有全部关闭阶段明确成功才在关闭流程释放；失败时保留到进程退出兜底。该链路仍未编译或运行，不能作为可用 W1 或真实用户库入口发布。
