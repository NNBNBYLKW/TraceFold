# 当前活动与处理历史源码接缝

桌面“当前活动”页包含三个独立读取区：上方只读取当前 Host、当前空间中仍可观察到的处理与入库恢复活动；中部仅在用户显式操作时读取当前 Host 的软件包导入结果，每次 20 条并可继续加载更早记录；下方仅在用户显式操作时读取当前 Host 的持久处理历史。入口仍是 Shell 的 `NavActivity`。已确认且仍可导航的软件包导入行可只读跳到当前正式文件库并选中该软件包，不启动软件。当前区只在“刷新”时调用
`ICurrentActivityService.RefreshAsync(CancellationToken)`；软件包导入结果区使用独立的“查看/刷新最近导入”和“加载更早的导入记录”；历史区使用独立的“加载历史”和“加载下一页”。具有非空存储 `InboxItemId` 的历史行可精确打开当前空间的对应待入库项目；已成功且具有有效存储输出的历史行可显式定位该输出文件；最新且仍可重试的失败或中断尝试可显式创建一次新的前置处理尝试。三个区域都没有定时轮询、自动启动查询、自动重试、任务取消、恢复或输出播放命令。页面实现位于：

- `apps/media-desktop/src/TraceFold.Media.Application/Activity/CurrentActivityContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Activity/CurrentActivityService.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Activity/PreprocessingHistoryContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Activity/PreprocessingHistoryService.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Activity/PreprocessingHistoryOutputLocationContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Activity/RecentSoftwareImportContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Infrastructure/Persistence/EfRecentSoftwareImportService.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/ActivityPageViewModel.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/ActivityPageViewModel.RecentSoftwareImports.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Pages/ActivityPage.xaml`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Search/SearchNavigationAdapter.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Services/WindowsPreprocessingHistoryOutputOpener.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Shell/ShellPage.xaml`

`CurrentActivitySnapshot` 把两类事实分开返回：

- `Rows` 是当前卡片查询可发现的待入库项目及其最新任务证据；
- `Summary` 是既有后台摘要存储的较宽范围统计。

两者不是原子快照，行数为零也不表示全部后台工作空闲。`InboxStatus`、`SummaryStatus`、`HasMoreInboxItems` 和 `Issues` 分别表达读取失败、摘要失败、待入库查询截断及具体读取问题；界面不把失败或未知改写成零。

`CurrentActivityKey` 只接受真实 Processing `JobId` 或入库恢复 `OperationId`。没有真实任务身份时 `Key` 为 `null`，页面显示“任务 ID：当前查询未能确认”；这表示当前可见查询不能确认身份或只能观察待处理状态，不表示数据库确认不存在任务。尤其当前 `Ingesting` 卡片投影没有 active `OperationId` 时，页面只显示待处理观察，不把它一律当作正在运行，也不把 `InboxId` 当作任务 ID。当前活动行的 `InboxId` 只用于打开对应待入库详情；处理历史使用自身另一字段。`MetadataVersion` 是待入库元数据版本，不是任务 CAS token。页面不合并 `ProcessingSummaryDto`、`RecoverySummaryDto` 与摘要计数，也不把一行活动解释为命令权限。

`NavActivity` 和行详情经过桌面现有导航/写入保护：Shell 菜单先取得 `IUiWriteGate` lease、flush 已登记元数据，再使用 lease 自带关闭 token 和 currentness 校验提交页面；flush 失败、关闭中或目标待入库项目已消失时保留当前页面，并给出稳定提示。显式刷新只调用只读 Application 服务并传递取消 token，不取得写入 lease。行的“打开待入库详情”操作只把该行的 `InboxId` 交给现有 Inbox 选择逻辑。软件包导入行只把该行的 `ImportOperationId` 与可导航 `AssetId` 交给同一导航适配器的窄入口；写入 lease 内重新核同一 operation→package→active Software asset 链、同一页面版本与导航 token 后，才调用 Library 既有精确选择。历史重试在当前页面生命周期、Ready 和精确行仍当前时取得同 Host 的短 `IUiWriteGate` lease，把 lease 的取消 token 传给既有处理命令；门已关闭时不会调用命令。较新的用户导航会使尚未完成的刷新和行操作失效，迟到结果不能覆盖新页面或恢复旧选择。

应用关闭协调器在停止 Host 前调用 `ActivityPageViewModel.CloseForShutdownAsync`。页面入口先由 `BeginClosing` 永久设置 closing、取消在途当前活动、软件包导入结果读取、软件包导入导航和历史页面操作，再调用历史服务 `TrySealForShutdown` 封住 admission；随后才启动历史关闭任务，并异步等待原始页面、软件包导入结果查询、软件包导入导航及历史查询任务结束，不同步阻塞调用方。关闭后的新刷新和行导航不会进入 Application 或 Inbox/Library 选择逻辑。各服务即使忽略取消 token 并晚返回快照，generation、取消状态和 closing 状态也会阻止它改写页面内容。若取消回调抛错，关闭入口保留该失败并返回给既有 shutdown 协调器记录；协调器继续执行 audio、reader、metadata、media 和 Host drain，不会把取消回调首败当成 Activity 自身清理成功。

## 最近软件包导入结果

`IRecentSoftwareImportPageService.ReadPageAsync` 是软件包导入结果区的显式只读分页入口；既有 `IRecentSoftwareImportService.ReadRecentAsync` 继续为 P4 v1 和旧调用返回首屏 20 行，不经过处理历史的 cursor 或当前活动快照。正式 provider 的完整顺序为：可解析 UTC 时间在前、不可解析时间在后；有效时间按规范 UTC ticks 倒序；相同时刻及全部坏时间按持久 `import_operation_id` 原始 TEXT 的 `BINARY ASC` 决胜。`RecentSoftwareImportPageCursor` 精确携带上一页最后一行的 UTC ticks（坏时间为 `null`）和原始 ID 文本，不把解析后的 `Guid` 重新格式化后冒充历史排序键。每页读取 20+1，下一页存在时才发布 cursor；“还有更早记录”只来自该 lookahead，不是总数或原子快照。查询只投影 operation ID、package ID、状态、确认知识、稳定错误码、创建/完成时间、当前 `media_assets` 名称及仅在精确链成立时的可导航 asset ID，不读取 `IntentJson`、源路径或文件系统。名称缺失时行仍保留；名称出现时只表示当前数据库投影的名称，不是导入时快照。

这里的“有界”只承诺每次返回和物化最多 20+1 个投影行；当前 UTC ticks SQLite UDF 排序仍可能需要检查或排序更宽的候选集，不能据此声称每页只访问 20 行、首屏已加速或不同页是原子快照。

行分类只使用持久字段：`Committed + Confirmed` 显示为已导入并确认；`Blocked` 显示为导入被阻断；其他 `Committed` 或未知/不一致组合显示为未能确认导入结果；其他有效非终态组合显示为尚无确认的导入结果，不推断它仍在运行。持久 `ErrorCode` 原样显示；未知枚举、无效时间等只增加该行的稳定读取观察码，不会把整页读取失败，也不从 UI 异常推断导入失败。数据库读取失败保留已有成功结果并只更新读取状态；“加载更早”失败也保留已加载行和续页位置，可显式重试。顶部“查看/刷新最近导入”会取消并替换旧分页，从最新页重新开始。页面使用独立的 generation、页面 active、当前 Shell 页、Ready 和 closing 守卫；离页、换页、换 Host、关闭或晚返回都不会追加旧页。该功能不提供导入、重试、清理、恢复、删除或启动命令，也不修改 schema。

“在正式文件库中查看此软件包”只出现在读取时 `Committed + Confirmed`、精确 operation→package 关系成立、关联 `media_assets` 为 active `Software` 且位于 `software` 存储根的行。按钮只携带 operation ID 与真实 asset ID，不把 operation ID、候选 package ID 或最近 20 行位置当资产身份。点击后沿 `BeginPageNavigation`、共享 `IUiWriteGate`、元数据 flush，再次以当前 Host/空间数据库核对同一精确链；同一导航 token、页面版本和原行实例在调用 Library 选择前复核。刷新替换行会取消旧导航，旧点击不会在页面已切换后继续改隐藏的 Library 选中项。目标已归档、移除、失联或换行时保留 Activity 历史事实并显示本地化不可用提示，不改写原导入状态、不重试/恢复/清理，也不启动软件。

同一区域还提供“按单个导入操作 ID 查询历史结果”的显式只读入口，用于找回已落在最近 20 条之外的操作。提交时将输入解析为 `Guid`。空输入、无效格式和全零 ID 会收到输入提示。合法 ID 在当前空间没有记录时显示未找到，包括只在另一空间存在的 ID。读取异常或返回的操作 ID 不符时显示查询失败，不推断导入失败，也不提供跳转。provider 使用该实际 `Guid` 参数直接等于 `software_import_operations.import_operation_id` 主键，不再先 `CAST` 成文本并按大小写比较；查询计划回归在真实迁移 SQLite 上要求命中主键 `SEARCH ... import_operation_id=?` 且不得退化为对操作表的 `SCAN`。查询仍只投影与原最近列表相同的公开字段和四态，并在返回后重新核同一 operation→package→active Software asset 链才允许复用既有 Library 精确导航。它保持既有列表的 `CreatedAtUtc` 排序和 20 行契约，不修改 P4 v1，不增加迁移，也不写用户数据库。

编辑操作 ID 会清空单条结果，并取消该次查询和从该结果发起、仍在验证的文件库跳转。即使改回原 ID，旧请求的成功、未找到和错误都不会重新显示。等读取结束后可重新提交。编辑不会取消最近列表的读取，也不会取消从列表行发起的跳转，即使列表与查询指向同一次导入。

桌面行另显示已持久化的来源清理状态。`Kept` 只表示尚未记录清理决定且默认保留来源，不表示用户主动选择；`Declined` 才表示已记录的保留决定。`Completed`/`Failed` 是历史记录，不触发当前文件系统检查；坏值或未知值显示未知。只有匹配的 `software_packages.source_kind` 明确为 ZIP 时才显示“不适用源目录清理”；未提交或缺少 package 行时不推断来源类别。该附加桌面投影不进入 `IssueCodes`，也不出现在 P4 v1 wire 输出。

## 处理历史

`IPreprocessingHistoryService.ReadPageAsync` 与当前活动保持独立，不修改
`CurrentActivityContracts.cs`、`CurrentActivityService.cs` 或处理写入者。Provider
端口只读当前 Host 的 `processing_jobs` 并按真实 JobId 左连接
`processed_outputs`。每行保留真实 JobId、原数据库 JobId TEXT、可空的
`processing_jobs.inbox_item_id` 关联，以及读时从 `inbox_items.actual_filename` 取得的
可空显示标签；标签缺失保持 Unknown，不从 JobId、路径探盘或旧命令推导，标签本身也不
授予导航。独立的非空 `processing_jobs.inbox_item_id` 才是唯一导航身份，按精确 ID 交给
当前 Host、当前空间的 Inbox 选择逻辑。行还保留排队/运行/成功/失败/取消/中断六种持久状态及 Unknown、入队/开始/结束
观察、stored output 相对路径/大小/时间/哈希/时长/媒体标记/valid 标记和稳定 issue；
显示标签不是提交时快照，stored output 也不表示文件仍存在、可读或可打开。
失败或取消的尝试没有 stored output 时仍可显示可用标签；标签缺失保持 Unknown。
若 output 为 null 但行包含 `InvalidOutput` issue，页面显示未知或无效；只有没有该
issue 的 null output 才显示“不存在”。
Provider 不承诺无限期保留、完整任务清单或 stored output 仍可用。

处理历史另有独立的“按处理作业 ID 查询”只读入口，和上方软件包导入的
operation ID 查询不是同一身份空间。用户显式提交后，输入按规范 `Guid` 解析；
空、非法、未找到和读取失败分别显示。精确查询直接以同一规范 GUID 的大写和小写
TEXT 两个参数访问 `processing_jobs.id` 主键，兼容历史标准 D 形小写行；不先
`CAST` 为文本，也不复用列表的可空筛选 `OR`。若两种物理 TEXT 表示同时存在，
查询明确拒绝歧义，绝不取排序第一条；行投影与分页历史相同，返回前再次核验实际
GUID。精确命中显示在查询输入与状态下方、历史加载控件和分页历史列表之前；
刷新历史、切换状态筛选或离页会清除旧命中。它不扫描
客户端已加载列表、不将最近 20 行或输入框位置当作身份，也不自动重试或启动任务；
换页、换空间、离页和迟到结果不会发布旧行。SQLite 计划回归要求实际精确命令在
`processing_jobs` 上使用主键 `SEARCH` 而非 `SCAN`。

精确命中行在有非空 `InboxItemId` 时提供单独的“打开关联待入库条目”动作。键入、
查询和显示结果本身仍是只读操作；只有用户显式单击该动作，才把这一精确命中行实例及
存储的 `InboxItemId` 交给既有 Inbox 导航。动作继续要求当前 Activity 页、Ready、
页面生命周期、最新导航 intent 和同一查询结果仍当前，并复用 UI 写门、元数据 flush
与 Inbox 精确选择；它不复用分页 `HistoryRows` 的当前性判断，也不把分页行存在当作
精确动作授权。精确动作只使用当前唯一查询结果、查询输入修订和自身页面代次。
同一精确命中若在查询时仍是最新 Failed/Interrupted、可重试且无行问题，
另显示“重试前置处理”；该动作只接受当前唯一精确结果实例，并复用下方处理命令、写入门、
JobId+InboxItemId 事务复核和重复点击门。成功提交后原尝试仍保留，结果状态显示原尝试序号
与新 JobId；已活动、已退化或过期时只显示实际结果，不创建伪尝试。同一精确命中在
`Succeeded` 且 stored output 有效时另显示“显示输出文件”；
该动作复用同一输出 locator/窗口/写门链，但只接受当前唯一精确结果实例、当前查询输入
修订和原 Job/Inbox/Output 身份，不因分页行相同或同名文件放行。输入变化、刷新、状态筛选、
换页、离页、关闭或目标缺失都会使旧动作失效；不按同名标签、当前已载入分页或客户端搜索
结果猜目标。

同一精确命中行提供“查看该待入库项的处理历史”。该动作只把已读取的真实
`processing_jobs.inbox_item_id` 交给当前 Host、当前空间的只读历史服务，不读取或使用
`StoredInboxDisplayLabel`、文件名、路径或相近 JobId。首屏返回最多 50 条，若有更早
记录则显示“加载更早记录”，按 Attempt
降序、规范化入队 UTC 时间降序、原 JobId TEXT 稳定次序排序；即使两条记录的尝试序号与
时间相反，也明确按尝试序号优先。标题只用“该待入库项的处理历史”，不把相同
`InboxItemId` 推断成单条重试 lineage，也不合并同名但不同待入库 ID 的记录。每行显示
实际 JobId、Attempt、State、时间和读取问题；零行、读取失败和部分观察分别表达。
输入变化、换精确结果、离页、换 Host 或迟到回包不会发布旧列表；该读取不打开书籍、
不验证物理输出、不重试、不清理，也不修改历史分页快照。
续页 cursor 绑定同一 service 实例、同一精确 InboxItemId、原始数据库 Attempt 整数、
规范化 UTC ticks（可空）及原 JobId TEXT。显示层把非正或无法表示的 Attempt 显示为
Unknown，但不会用该显示回退值生成 cursor；能读取为整数的 `0`/负值仍按原值续页，
大小写变体与非 GUID 诊断文本也按原 BINARY 文本完成一次可再次消费的精确续页。若原
Attempt 不是可读取整数，provider 明确报告续页不可用并保留已返回行，不伪造可继续的
cursor；空/空白 JobId、重复身份或无法判序的混合行仍失败而不是静默跳过。

请求默认 50 行、上限 200。Cursor 绑定同一 service 实例，并把已知入队时间行与
Unknown 入队时间行分开：已知行使用规范 UTC ticks 加原数据库 raw JobId TEXT，Unknown
行只使用 raw 身份；不对原始 offset TEXT 做字典序排序，不把无效时间压成零。`HasMore`
只能来自 `pageSize + 1` 观察，不是总数或原子快照。`LIMIT pageSize + 1` 只限制返回
行数；provider 的 UTC 规范化和排序仍可能扫描数据库，不承诺扫描次数、CPU、内存、
延迟或 SLA。无效身份、时间、状态或元数据保留为显式 Unknown/Partial 行，重复身份或
无效 cursor 明确失败；可表示的 Unknown 入队时间按 raw 身份仍可达。普通分页历史仍拒绝
畸形 raw JobId；精确 Inbox-item 分页只为可诊断的既有行保留原文本作为 opaque cursor，
不因此赋予 JobId、导航或重试权限。并发插入、删除或状态变化可影响后续页，刷新从第一页
重新开始。

历史区可显式选择 `All`、排队、运行、成功、失败、取消、中断或 Unknown 结果状态。
状态条件与 cursor 绑定并进入 provider 的 SQL，在该页 `LIMIT` 之前执行；它不是对当前
已载入行的客户端筛选。切换状态会取消前一页请求并清空旧快照，新状态成功返回后才发布；
之后“加载下一页”继续携带同一状态。用户仍须另行点击行上的精确导航或重试动作，筛选
本身不导航、不执行命令或改变持久历史。

界面按“加载历史”替换第一页、按“加载下一页”追加后续页，并显式显示 loading、
empty、error、Unknown/Partial coverage 和 live end。迟到 generation、关闭中页面或
未完成的旧请求不能发布内容。常规离页的 Unloaded 只撤销当前 generation、取消页面绑定
操作并抑制迟到回包，不设置永久 closing，也不 seal 历史 admission；返回页面后可再次
刷新。只有真实应用关闭/D2 进入永久关闭入口。历史行展示 stored metadata；历史读取服务本身仍只读，
重试由独立命令端口执行；外部文件动作仅限下述
精确关联待入库定位与有效输出定位，不提供任意路径探测、输出播放、清理、任务取消或自动重提命令。“打开关联待入库项目”只在行具有
非空 `InboxItemId` 时显示。动作开始前必须仍处于当前 Activity 页、Host 为 Ready、该精确行
实例仍属于当前已加载历史快照且没有历史加载/翻页占用；随后复用生产
`ISearchNavigationAdapter.OpenInboxItemAsync`，只提交该 ID 走 UI 写门、元数据 flush 和当前
空间 Inbox 的精确选择。历史导航在等待 adapter 时订阅 Shell 的 `StartupState`，订阅后立即
复查 Ready；同 Shell 一旦离开 Ready 就取消本次 linked intent。目标缺失时保留 Activity 页并
显示不可用提示。

Inbox 页在本次 Ready 启动完成且页面生命周期仍为当前时，才把 VM 的已选 ID 和当前卡片实例
投影回现有 grid；只有单选卡片、Inspector 与 Metadata owner 同属该 Inbox ID 时，才同步现有
Author/Series/Tag picker。已一致的 grid 当前实例不会重新绑定。该程序化投影不调用选择写回、
taxonomy 应用、flush 或编辑/保存，也不把视觉高亮解释为 UI Automation 的 Selected 属性。

成功历史行具有有效 stored output 时另提供“在资源管理器中显示输出文件”动作；它只在
`State=Succeeded`、JobId 与非空 InboxItemId 均可识别、`Output.IsValid=true` 且没有
`InvalidOutput` 行问题时显示。动作创建精确的
`PreprocessingHistoryOutputLocationRequest(JobId, InboxItemId, Output)`，复用历史操作占用、
当前 Activity 页与 Ready 门、同一行对象、generation、最新导航 intent 及页面卸载/关闭取消。
Application locator 必须在当前 Host 中重新取得同一 Job/Inbox 对应的有效输出。首次取得时
完成一次包含 SHA-256 的完整文件验证，并保留只读文件及受控目录链句柄；stored path、大小、
时间、哈希或 valid 标记本身都不是打开权限。Desktop 随后在既有短时 `IUiWriteGate` lease
覆盖下，以该 lease 的目录取得同父 `StorageFolder`，并用同一 folder 的相对文件名取得
`StorageFile`，不接受另一目录中的同名文件。WinRT 解析后调用一次轻量
`RevalidateAsync`，复核当前 Host/记录、同句柄身份、长度和时戳而不重读完整 SHA；随后再复核
页面、row、Ready、同一窗口和取消状态，并把已构造的 folder/file 映回该 lease 的目录/目标。

动作开始时先记录当前主窗口的非零 HWND；取得 UI lease 后、进入 WinRT 解析前先重取 HWND
并与点击时快照精确比较，WinRT 与轻量重查后、启动前再比较一次。只有 `ownerWindow` 有效且
仍是同一窗口时才创建 `FolderLauncherOptions`、先调用
`WinRT.Interop.InitializeWithWindow.Initialize(options, ownerWindow)`，再把已证同父
`StorageFile` 加入 `ItemsToSelect`，并调用一次
`Launcher.LaunchFolderAsync(folder, options)`。该调用只打开父文件夹并请求选择输出文件，不
播放文件，不使用 Explorer 命令行兜底；location lease 与该短时 UI lease 均保持到启动调用的
原 await 完成后才释放。返回 `true` 只表示 Windows shell 接受请求，不证明
资源管理器窗口已显示、文件未被并发替换或真实视觉验收通过。locator 未确认、输出变化、
当前 row/页面失权、UI 门拒绝、窗口不可用及启动异常分别投影为本地化
unavailable/stale/rejected/failed；迟到结果不能改写已卸载页面或较新的历史动作。

历史刷新、重新加载、离页或关闭会取消仍在等待的旧行动作；当前活动行或历史行发起的较新、
已获接纳的导航会安装新的共享 intent 并取消此前 intent。历史槽已被占用时，另一个历史动作
当前直接拒绝，不强行替换或安装 intent。替换后的旧行对象、已取消的 generation 和迟到完成都不能再次
触发 Inbox 选择或切页。当前活动行目标缺失或 flush 失败而仍回到 Activity 时会取消页面的
在途操作；历史行发生同类失败时只结束自身 history 操作，可能并行的当前活动读取不被连带
取消。两条路径都不会把页面标成已卸载，只有真实 Unloaded 或关闭才关闭页面 active 门。
Inbox 的既有选择流程会先清空搜索、
状态筛选、旧选中项和批摘要，再重新加载并按 ID 查找，因此目标缺失时即使可见页面仍在
Activity，Inbox 下次打开时的筛选和选择也可能已经改变。若多个元数据编辑器依次保存，
前面成功保存的编辑器仍生效；所有编辑器保存成功后才发现目标缺失，也不会回滚这些已保存
修改。后续保存失败会停止在目标选择之前，不切换页面。详情展示、刷新和翻页本身不会导航。

“重试前置处理”只出现在查询时由当前 Host 数据库确认的最新 Failed/Interrupted、仍可重试且没有后继尝试的行；分页行和按 ID 精确命中使用各自独立的当前性守卫，不能互相冒充。点击捕获该行的 `JobId` 与 `InboxItemId`；真正排队事务重新核对该 Job 属于该 Inbox、仍为对应可重试终态、没有活动任务或后继尝试，并要求计划 capability、当前 Inbox 状态和尝试号仍匹配。事务内唯一活动 Inbox 索引与进程内队列门共同阻止双击或两路并发创建第二条新尝试。新尝试使用新的 JobId 和下一 Attempt；旧历史行、旧输出和旧错误保留。分页结果状态显示实际命令回执并刷新同一历史页；精确命中状态显示原尝试序号与新 JobId（或实际 AlreadyActive/不可重试结果），随后原行立即失去重试按钮。行退化为旧尝试、同名不同 Inbox、已在处理、源文件变化、工具不可用、关闭中或写入门拒绝时分别显示实际结果，不把失败伪装成已排队。
仅当精确命中上的本次重试真实返回 `Queued` 和新 JobId 时，结果区提供单飞只读入口“打开本次重试创建的新作业”；点击后再次按该 JobId 精确读取，并要求同一 InboxItemId 与新尝试序号仍匹配。已恢复为可读行时以只读结果替换精确卡，不触发重试、排队、分页替换或按名称猜测。输入变化、离页、关闭、先发重试迟到结果、AlreadyActive、失败、JobId 缺失或二次读取返回不匹配记录时，不保留“新建作业”动作。

真实 Desktop 关闭入口 `ActivityPageViewModel.CloseForShutdownAsync` 先调用
`BeginClosing`：设置永久 closing、取消在途当前活动与历史页面操作，再调用历史服务的
`TrySealForShutdown` 封住 admission。之后页面启动历史关闭任务，并异步等待
原始页面任务和 `PreprocessingHistoryService.CloseForShutdownAsync`；历史服务在原始查询
任务结束后再次确认 provider admission 已封，并等待其 retain 的查询资源与 store close 完成。
caller cancellation 或 timeout 单独不能证明查询结束，只能得到 unconfirmed observation。
桌面 ViewModel 同时保留旧 `IActivityPageShutdown.BeginClosing()` 并增加
`IActivityPageAsyncShutdown.CloseForShutdownAsync(CancellationToken)`；生产 DI 必须
提供真实历史服务，optional 构造参数只用于旧调用兼容。AppShutdown normal close 与 D2
maintenance 已接入这一异步 observation，实际隔离运行边界见下节。

## 静态契约

稳定的自动化入口为 `NavActivity`、`ActivityPageRoot`、`ActivityPageHeading`、`ActivityRefreshButton`、`ActivityStatus`、`ActivitySummary`、`ActivityCoverage`、`ActivityIssues`、`ActivityRows`、`ActivitySoftwareImportsSection`、`ActivitySoftwareImportsHeading`、`ActivitySoftwareImportsRefreshButton`、`ActivitySoftwareImportsLoadMoreButton`、`ActivitySoftwareImportsStatus`、`ActivitySoftwareImportsCoverage`、`ActivitySoftwareImportsRows`、`ActivityHistorySection`、`ActivityHistoryHeading`、`ActivityHistoryStateFilter`、`ActivityHistoryJobLookupInput`、`ActivityHistoryJobLookupButton`、`ActivityHistoryJobLookupStatus`、`ActivityHistoryJobLookupResult`、`ActivityHistoryJobLookupOpenOutputButton`、`ActivityHistoryJobLookupRetryButton`、`ActivityHistoryLookupNewRetryJobButton`、`ActivityHistoryJobLookupInboxHistoryButton`、`ActivityHistoryInboxItemAttemptsSection`、`ActivityHistoryInboxItemAttempts`、`ActivityHistoryInboxItemAttemptStatus`、`ActivityHistoryRefreshButton`、`ActivityHistoryLoadMoreButton`、`ActivityHistoryStatus`、`ActivityHistoryCoverage`、`ActivityHistoryIssues` 和 `ActivityHistoryRows`。软件包导入的“加载更早记录”按钮只在可分页 provider 已返回有效 cursor 且仍有更早行时可见，不把简单 `HasMore` 或名称排列当作续页身份。当前活动动态行按钮不生成 GUID 或任务 ID AutomationId，只提供包含标题、任务身份、待入库事实和状态的可访问名称；历史行及精确作业结果只在非空 ID 时提供“打开关联待入库项目”，只在成功且输出有效时提供“显示输出文件”，只在最新可重试失败/中断行提供“重试前置处理”，这些动态按钮都用可访问名称包含动作、待入库标签和任务身份，不生成以 GUID 为 AutomationId 的动态入口。精确结果另可按实际待入库 ID 展示已限量的处理历史，但历史行不提供写操作或跨待入库项跳转。软件包导入结果行在精确可导航链成立时显示固定的 `ActivitySoftwareImportOpenLibraryButton` AutomationId，动态可访问名称包含动作、当前名称和 operation 身份；只读分类、错误码和观察码仍保留。中英文 `Resources.resw` 均包含页面静态文本和运行时提示。

精确待入库项历史的续页按钮另使用固定 AutomationId
`ActivityHistoryInboxItemLoadMoreButton`。该按钮只在同一 service、同一精确
InboxItemId 的 provider 返回可再次消费的 cursor 且仍观察到更早行时显示；普通
`HasMore` 提示、显示层 Attempt 回退值或无法读取的原始尝试键不会生成按钮。

## 验证边界

- Application fake 回归覆盖 typed Job/Operation identity、Unknown/conflict、失败与部分失败、nullable progress、预算优先级和无伪造历史；只使用 supplied DTO、Task、CTS 与 cancel，不执行文件系统、SQLite 或 Host。
- Desktop ViewModel/fake 回归覆盖显式刷新、任务身份与 Inbox 身份分离、Summary/Rows 范围、失败/未知/`HasMore` 投影、迟到刷新抑制、精确 Inbox 导航，以及关闭时取消 callback 首败、迟到 snapshot 不覆盖和关闭后不启动新读取或导航。detail budget 只限制后续详情调用，不限制既有 Search/Inbox 查询的完整 SQL materialization 或初始内存。
- 最近软件包导入分页测试覆盖首屏 20、追加、精确 cursor、顶部刷新重置、加载失败保留 cursor 并可重试、离页晚页丢弃、四态、来源清理、精确 lookup 与真实迁移 SQLite：同瞬时不同 offset、跨页边界同刻原始大小写 ID、全坏时间页、第 21/22 行、旧 `ReadRecentAsync` 仍只返回首屏 20、同名资产隔离及数据库字节零写。
- 处理历史 SQLite 测试覆盖 typed processing/recovery 字段与最新卡片身份、`pageSize + 1` 分页、规范 UTC 同刻排序、原 JobId TEXT 的 BINARY tie-break、跨已知/Unknown 页无丢失，以及 output 元数据与物理文件存在性分离。隔离 Host 关闭测试另验证查询连接、store、source lease 与 Host stop/dispose 的顺序和失败保留。
- 软件包导入行的精确导航覆盖同名异 ID、错误 operation/asset、非确认或归档目标、真实 SQLite 只读复核、失败不改写原导入行、离页/关闭 drain、双击只触发一次，以及延迟验证期间新菜单或刷新使旧 Library target 调用数为零。

以上结果均为各自受控层，不累加为产品验收。真实 WinUI 点击、视觉选中、真实用户空间/数据库、managed Root、真实媒体加工和完整前台矩阵仍需分别验证；自动化或 SQLite 结果不能替代 GUI/生产 Host 验收。本地运行记录使用全新结果叶保存并绑定对应输入，不随 clone 提供。
