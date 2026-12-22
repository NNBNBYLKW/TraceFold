# 软件包登记与导入

软件包是一条稳定的 media asset：`PackageId = AssetId`。它与 `ImportOperationId`、真实 staging operation ID、server-minted publication ID 分别表示不同对象。`MediaKind.Software`、`LibraryAssetEntryKind.SoftwarePackage` 和 `LibraryStorageRoot.Software` 已有 Application 类型；旧枚举 ordinal 保留，旧调用默认 `LibraryStorageRoot.Library = 0`。内部文件与目录只作为软件包 inventory，不是顶层媒体，不进入普通扫描、替换、转码、播放或单文件 missing 删除流程。

当前已有 Application 的完整 intent/五端口契约、编排及纯内存测试，三类定向实际 26/26 通过、17 方法，受测输入 post 无漂移。Infrastructure 已有 SQL store/ledger、EF rows、migration/model snapshot、DI、publisher 和 staging ownership/guard 源码；publisher 使用 A 的 move 后校验、校验后 DB callback 双阶段窗口。另有一笔全新隔离 managed Space 的合成 ZIP 已通过实际 import service 完成 staging、物理 publish、SQLite commit、关闭后重开和完整 payload/manifest 核对；相同的隔离生产服务链另完成一笔 Directory 来源导入（5 文件、4 目录、125 字节，含空目录），production cleanup service 以同一 ImportId 显式 Keep 一次，关闭重开保持同一 PackageId、9 项 manifest、`Declined/AlreadyDeclined` 和原目录不变。这些运行不启动软件，也不打开真实 picker、产品窗口或真实用户空间。对应 Infrastructure.Tests 定义仍未运行，App 内存测试与隔离真实接缝均不表示安装、真实启动或完整桌面验收已经可用。

## 当前 Application API

源码在 `apps/media-desktop/src/TraceFold.Media.Application/Software/Import/`，namespace 为 `TraceFold.Media.Application.Software.Import`。

`ISoftwarePackageImportService.ImportAsync(SoftwarePackageImportRequest, ct)` 接收独立 import ID、完整 `SoftwarePackagePreview`、display name 和显式有序 `SoftwareLaunchEntry`。空入口列表就是没有 launcher，不找首个 EXE，不自动执行。每项入口引用 inventory 中确切原始 relative file，working directory 必须是确切 inventory 目录或空字符串（包根）；arguments 是有序字符串列表，不是 shell 命令。Desktop 编辑器按 LF、CRLF 或单独 CR 分行并允许混排；空行保留为空参数，普通空格/制表符不自动 Trim。当前只登记配置，不启动程序。

`SoftwareImportIntent.Create` 是纯值操作：复制入口列表/arguments、沿现有 payload planner 保留完整目标树及必要父目录，固定 raw ordinal 与原路径。碰撞键只用于验证，不重写原路径。完整 source provenance、原始 inventory、target payload、display/入口次序/参数及 limits 进入指纹；候选 PackageId 不进业务指纹。构造 intent 不取得根权限、不开文件或 DB。原 source path 是 provenance，不是恢复或删除授权。

生产 `SoftwarePackageImportService` 必须注入同一当前 Host 的 store、真实 managed lease、stager 和 publisher。构造只保存依赖及验证纯 limits，不读 `lease.Context/Reference` 冒活跃证明。每次 Import 或 `GetImportAsync` 在任何业务 DB 调用前先 `publisher.AcquireAsync(lease, actualChildrenOnly, ct)`，将同一 resources-only Children 交 A 的真实 use 后再返回 session，跨 DB、stage/copy、publish 和关闭持有。不是等 stage callback 才附 children；无 stage 的 Get 路径也走该早绑定。`GetImportAsync` 使用同一 store，不切换到全局 current space，也不开第二 DB。

Infrastructure 只在 `AddMediaManagedSpaceInfrastructure` 收到实现 `IManagedSpaceOperations` 的真实 lease 时注册 inspector、stager、publisher 和 import service；import service 闭包持有该同一 lease，publisher 从同一 provider 取得当前 Host 的 `JsonRootClaimCoordinator`。legacy、无 managed lease 或未配置路径不注册这些能力，由 Desktop 呈现 Unavailable；不创建 fake lease、默认 Software root 或后台 picker/scan/import IO。

DI 将 `ISoftwarePackageImportService` 注册为 Host-lifetime singleton，不是 dialog-owned 实例。UI 取消或关闭 dialog 时只取消并等待当前调用实际返回，不应调用该共享 service 的 `DisposeAsync`。Host 关闭必须先处理并确认该 service 的 retained resources，再释放外层 managed lease；这是资源顺序要求，尚未由真实 Host drain 运行证明。Unknown 或 Committed-plus-cleanupUnknown 必须继续引用同一 service、同一 ImportId 与 Host recovery state，不能换新 service、重 mint ImportId 或先删 target 后重导。

## 持久顺序与失败

1. 同 ImportId 先 `GetImportAsync`。DB 异常不能伪装 not-found。Committed 返回原包；不同业务指纹是冲突。已有 stage/target 的未完成记录需要恢复核实，不能盲目重导。
2. `PrepareImportAsync` 在任何 stage 前 durable 保存完整 intent。只写 draft，不创建 base asset/package/entries。并发或失确认后的同 ImportId/同业务意图返回原实际 PackageId，不采用竞争者的新候选 ID。
3. 必须调用现 stager 的 **带 association + opaque actual owned chain 的 `beforeCopyAsync` overload**。真实 operation 与空 payload 的身份建立后，callback 先把独立传递的 same actual staged 对象交入本次资源链，再 `session.AttachStaging`，随后调 `RecordStagingAssociationAsync`。只有 Confirmed durable ack 才正常返回、继续创建 inventory 子目录和复制。actual chain 不进入 DTO 或 DB，原 source/target observations 不是授权。`StagingAssociated` 不是内容已复制或已验证；并非所有 IO 都在 callback 后，空 payload 此时已经创建。旧 overload 保留兼容，但不是 catalog 导入入口。
4. A mint fresh publication container 后、任何 move 前，publisher callback 调 `RecordPublicationTargetAsync`。它登记 server PublicationId、已观察的 container identity、预期从 staging 搬入的 payload identity、Software-root-relative 路径和 payload SHA/version。目标 payload 尚不存在时不得写成已观察身份。DB 在此事务唯一预留 `(Software, normalized payload relative path)`，包括尚未提交的 import ledgers；只靠已入库 asset 唯一索引不够。
5. 确认 target ack 后才允许真实非替换 move。必须由 A 校验实际 target/source/parent 后，再调用 `CommitPublishedAsync`；observed target payload identity 必须来自 move 后实际观察。真实 layout 是 `.tracefold-software-publication-{PublicationId:N}/payload`，不另造 `software/packages/{PackageId}`。
6. `CommitPublishedAsync` 在一个 DB transaction 中写 stable base asset、软件包记录、完整有序 entries、显式有序 launch configs 和 Committed receipt。调用必须 CAS 同一 stage/target/manifest；metadata receipt 不授予 move 或 delete 权。

每个 durable ack 的 `CommitKnowledge` 描述该次写入的确认程度；只有 `SoftwareImportReceipt.State == Committed` 且 package/target/manifest 绑定一致才表示最终包登记已确认。响应丢失或未知 commit 不代表回滚；先查同 ImportId，不另 mint 包、不删 source 或未知 target。`SoftwareImportException` 保原 primary、阶段、最后已观察 receipt、cleanup failures 和同一 retained resource。只沿 typed receipt 的 primary 识别取消，不从 token flag 或 cleanup 中的取消推翻真正主失败。

Store 的资源约束是保留同一 DbContext/transaction 关闭链：transaction close 未知时不能继续关闭 parent context，并须以带同一 holder 的 `SoftwareImportException.RetainedResource` 交回 owner；只有 transaction 与 context 都真实关闭完成后才可报告 `ISoftwarePublicationCloseAcknowledgement.SoftwarePublicationCloseConfirmed`。当前源码已有按 transaction → context 逐段 await 的 holder，真实 DB 的故障/重试关闭效果仍待验证，不能从该接口或 Dispose 返回值单独推定。cleanup 状态与 `CommitKnowledge` 分列：已返回 commit 的写入仍可保持 `Confirmed`，但不能因此宣称资源已关闭。

`ISoftwareLaunchCatalogReader.ReadAsync(packageId, mediaAssetId, ct)` 的当前源码只读注入 store。它要求两者相等，在同一 read transaction 中读取 Software-root asset、Committed/Confirmed import ledger、package、完整 raw-ordinal manifest 与有序 launch rows；inactive asset 仍以 `IsActive=false` 返回，交 planner 报 `Inactive`。快照保留原 relative path、entry kind/length/SHA、launch ordinal、arguments array 和 working directory，列表/参数由 Application snapshot 深复制。已检测的身份或 manifest 不一致返回 typed `InvalidManifest`；DB close 未知走同一 `SoftwareImportStoreResources` 保留/CloseAck 链。manifest/launch 的 SQL 行数读取为上限加一；arguments JSON 先投影长度、拒绝超限，再取字符串和解析。这些是具体字段及行数预算，不代表全部 SQL/内存已获通用有界证明。该 reader 不解析 root、不访问 payload、不启动 EXE，也不注册生产启动按钮；source-only 不表示真实 DB/Host 链已通过。

启动记录展示使用独立的 `ISoftwareLaunchHistoryReader` 及其可选的
`ISoftwareLaunchHistoryPagedReader` 扩展。同一生产 `EfSoftwareLaunchLedgerStore`
按当前 `PackageId/MediaAssetId` 精确投影历史行，仅返回 `LaunchId`、launch ordinal、
最后状态、修订和 UTC 时间。生产 store 另支持可选
`ISoftwareLaunchHistoryOrdinalPagedReader`：只有该能力存在时，资料栏才允许按当前包
一个存储 ordinal 在分页前过滤；整包仍是默认，同名 basename 不参与身份。它还实现
可选 `ISoftwareLaunchHistoryStatusPagedReader`，为整包或指定入口按确切持久状态
在游标、排序和 `LIMIT` 之前过滤；资料栏状态筛选默认“全部状态”，与入口范围取交集，
旧 reader 不冒充支持。`Unknown` 与 `NotStarted` 是不同历史状态，`Running` 不表示
当前存活，整个筛选只读账本，不查询进程或启动软件。结果按实际
UTC instant 与新到旧排序，真实存储 `launch_id` TEXT 作为稳定次键；游标保留该原始
TEXT，不能仅依赖规范化大写 GUID。资料栏每页显示 20 条，顶部刷新重置第一页，底部可
按需加载更早记录。切换范围立即清掉旧范围行；同一范围加载失败才保留原行/游标重试。
使用上一页末项的实际 UTC instant 与 `LaunchId`，lookahead 仍为 `LIMIT 请求数+1`；
同一时刻不同 offset、相同 tick 的 `LaunchId` 次序和跨页去重有真实 SQLite 判别。
不展示参数、路径、PID 或 Job 引用，也不把持久 `Running` 状态解释为当前进程仍存活。
两包显示名相同不会混入彼此记录。加载失败保留已有行和游标供重试；刷新、换包或页面
代次变化使迟到结果失效；读取失败不阻断 catalog/详情。

stage 关联写入一旦尝试且结果 Unknown，App 不自动关闭整个 stage/session 链；保实际 receipt 与同一对象等待核实。当前 catalog 使用的第三个 actual-chain callback overload 在 callback 未成功返回时，直接将 same actual stage、原 primary、operation ID 和 known paths 交回 owner 保留，不先进入 `CloseAfterFailure`，也不自动关闭或释放该 operation。旧无 callback / association-only overload 保持原 standalone 清理行为；callback 已确认返回后的其它复制失败也仍按相应既有清理规则处理，不能混作这个未确认关联窗口。保留引用不另授路径权限，实际清理、释放与未知结果仍分别记录。

publish 已进入后若失败，编排保留同一实际 staged handle 与 session，不能把 source path missing 当作可清理证明。publisher 必须将 `MovedUncertain` 与 `MovedCommitted` 的资源 disposition 处理正确；未知 move/close 不做普通路径 cleanup。已确认 Committed 后的资源关闭失败保留确认回执，不改写为未登记；再次关闭失败也保同一首败回执和真实 commit knowledge。

Children 在 producer 调用前登记实际 await/join 工作，工作返回或抛出时先沿 `SoftwareStagingException` / `SoftwareImportException` 的明确 primary 链收 retained owner，再标记该工作完成。按引用去重，不把 cleanup 数组或 aggregate 当作 primary。关闭先 join 这些实际工作，再 DB/IO child → stage → session；DB/IO 和 stage 必须提供现有 `ISoftwarePublicationCloseAcknowledgement` 的真实关闭 ack。缺 ack 或 ack 为 false 时，即使 retry Dispose 正常返回/no-op，仍保同一 child 与首个 cleanup 失败，不能放 session。已确认关闭的同一资源可幂等重试。A 只附该 Children，不含 App 外层链、session 或 use 自身，避免递归释放；typed retained DB resource 也必须由实际 owner 提供关闭事实，不从接口注释推定。

A 当前 verified payload 的 relative path 以 DataRoot 为基准，含 `software/`；catalog 契约以 SoftwareRoot 为基准。实际 adapter 必须在 live verified window 中以同 use 的 SoftwareRoot 与实际目标 canonical path 转换并核固定 server layout，不能直接抄字段造成 `software/software`，也不能对任意 DTO 文本 trim 后授予访问权限。

## 查询与安全分流

Library card 末尾 `StorageRoot` 为 role 观察。`LibraryQueryService` 以 root 分组：Library 走现目录设置；Software 只从当前 Host 的 `ILibraryStorageRootProvider` 获取 Software role，不拼 Library 根。root/media/entry kind 不一致在 probe 前拒绝为 InvalidPath。缺配置或包-aware probe 时为 Unknown，不把软件包当 missing file。

持久化软件包 inventory 和 payload 相对路径保留 `/`。文件系统可用性探测只在 Win32 调用边界把已核实的托管相对路径转换为当前平台分隔符；不写回登记字符串，也不改变清单中的 Ordinal 路径。

`ILibraryAvailabilityProbe.ProbeStorageRootAsync` 的兼容默认实现只支持旧 Library File/ImageDirectory；Software 必须由真实实现按完整已持久包 inventory 校验，不能只检查目录 Exists。正常搜索复用同 Library query 和稳定 AssetId；软件项仍需正确 root/kind 投影，不另建搜索库。

现 missing-record 搜索排除 Software，旧删除 request 增加默认 Library 的 expected root；非 Library 明确 UnsupportedStorage。DB 实现仍须核实际 row root/kind，不能信 caller 默认值。软件生命周期 snapshot 必须明确 `SoftwarePackageSupported` 并提供相应真实包能力，否则 typed UnsupportedStorage；绑定与历史 receipt 比较包含 root，路径 blocker 只在同 root 或同 AssetId 关联。旧 Library metadata/version/path/CAS 和非 Active 占位语义保留。

软件生命周期的 App 新准入接缝已在 `LibraryLifecycleService` 接入 `ISoftwareLaunchLedgerReader`：原真实 capability/UnsupportedStorage 检查通过后，Preview 和新的 Commit 都以 `(PackageId=AssetId, MediaAssetId=AssetId)` 精确查询非终态，再调用既有 blocker projector。Starting、CreatedSuspended、Running、Unknown 均阻止新变更，旧 metadata/lifecycle 版本的同资产非终态记录也不能被筛掉。缺 reader 或不完整/无效观察为 Pending；明确 blocker 为 Blocked；读异常保留 exact primary 并抛 `software_launch_unknown`，不会冒空集 Ready。没有新增全局 blocker enum，普通媒体不读取软件 ledger、不因这一接口变成 Unknown。

Clear 只是该次观察：App 会再核同 Host scope 引用和当前完整 binding/state，软件 commit 仍要求最终 EF 事务/CAS 内反查同一 ledger，与 Starting 写入保持真实串行边界。当前 DI 源码将同 provider 的 reader 注入该 service；这不证明最后竞态边界或真实 Host 保护已经运行通过。已记录的同请求 acknowledgement 仍可作幂等历史返回，但不触发新 transition、不授予新启动/根权限。DB 读 closeUnknown 的实际 retained owner 及 Host close 收口仍由真实 producer 保持，不能仅在异常里存引用就宣称已关闭。

`LibrarySoftwareLaunchGuardTests` 仅使用内存 store/reader/历史 receipt、取消及模拟最终事务拒绝，覆盖启动 guard 的内存语义；CreatedSuspended 行的 PID/Job 字段是为模型校验提供的固定 metadata，不查询或接管实际进程。它不是 SQLite 串行化或真实进程证据。

## 已登记启动入口的显式核对

- 原有“启动软件”入口保持原有行为：读取当前软件包的完整启动选项，列表初始不选中，只有用户明确选择条目并按原启动按钮才交给既有启动服务。`SoftwareLaunchTarget` 仍只含 `AssetId`、`MetadataVersion`、`LifecycleVersion`，`SoftwareLaunchServiceRequest` 仍只含原 `LaunchId`、三身份与 `LaunchOrdinal`，两者均未增加路径、参数、权限或能力字段。
- 正式库已登记启动项列表的核对是独立、显式的新入口。只有用户明确点选当前目录快照中的一行并再次明确点击核对控件时，才可用该行的当前 `SoftwareLaunchTarget`、精确 `Ordinal` 与 `SafeLabel` 构造 `SoftwareLaunchEntryBinding` 并调用 `ISoftwareLaunchDialogService.ShowEntryReviewAsync`；仅聚焦、选中行、刷新、切包、关闭或取消不得调用启动服务，也不得由客户代码自动打开或自动启动。
- 核对对话框通过既有只读 `ISoftwareLaunchChoiceReader` 对三身份重新读取真实 catalog，并要求结果身份与目标完全一致、存在唯一相同原始 `Ordinal` 且 `SafeLabel` 按 ordinal 字符串精确相等。找不到、重复 ordinal、标签变化、资产/版本变化或迟到旧结果都 fail-closed：清空选项和 `SelectedChoice`、隐藏已验证项、给出 `software.launch.choice_binding_changed`，不按名称、列表位置或首项猜，不回退到默认/其它入口，也不启动服务。
- 核对成功时，`Choices` 只含这一枚保留原 ordinal 和 1 基显示编号的条目，`SelectedChoice` 仍保持空，必须先由用户在该作用域内显式选中它。`VerifiedEntryText`（对话框自动化标识 `SoftwareLaunchVerifiedEntry`）只显示这一枚的编号与现有 `SafeLabel`。刷新会重新读取并撤销旧选择；结果仍匹配时旧 `SoftwareLaunchChoiceItem` 引用不能再次使用，结果失配时清空列表；关闭、取消、换包、重入或迟到结果均取消旧请求并阻止旧选择写回。只有再次满足原 `CanStart`/`StartCommand` 门禁时，才把原 ordinal 与三身份交给原 `ISoftwareLaunchService`。
- 该接口和对话框只携带现有三身份、ordinal 与脱敏 `SafeLabel`，不把 relative file、working directory、arguments、路径或 Host 能力加入 target、choice、binding、对话展示或日志；SafeLabel 沿用现有 catalog 投影。窗口服务仍复用原 reader/service，不修改实际进程执行、授权、存储、清理、关闭或新启动器。专项 Desktop 测试使用内存 reader/service 验证身份、精确 ordinal/SafeLabel、未自动选中、刷新/换包/迟到/失配/关闭撤销和原启动门禁，不启动真实进程；真实窗口只允许核对与取消，不得点击启动，也不得作为导入/清理或持久状态变更验证。

## 待接入与验证边界

Infrastructure 源码已定义 migration/backfill 默认 Library、`(storage_root, normalized_relative_path)` 唯一索引、pending target reservation，以及完整 receipt 幂等/CAS；Application CLR 默认值仍不代替真实迁移。全新隔离 managed Space 的合成导入已实际执行建库迁移、五端口 SQL 写入、物理 publish 和关闭后重开核对。D1 metadata 需保新表及事务状态；optional originals 必须按 Software role 选整包，不能摊成顶层文件或复用单文件 collector。D2 的 DB 只持目标相对路径；SourceFullPath 不可重绑为目标访问或删除权限。Backup/recovery、真实用户空间迁移与 native 启动消费仍无对应运行证明。

来源清理只在完整 publish 校验和成功登记后另行询问。Desktop 已接入成功 receipt callback 和本地化清理对话框；只有当前状态为 `Kept`、`Eligible`、`Confirmed` 的目录来源会显示显式“保留源”动作，ZIP 不提示。关闭对话框而没有提交决定仍保留源，但 `Kept` 不表示用户从未被询问。显式 Keep 只以精确 ImportOperationId、PackageId、intent fingerprint、published binding 和当前状态执行持久 CAS，把清理决定改为 `Declined`/`AlreadyDeclined`，不移动、回收或删除源内容。Keep/Failed/Unknown 的清理结果独立于导入回执，清理失败不能重导包；真实物理清理能力仍未实现，不借 provenance path 获得删除授权。

取消导入或关闭对话框时，等待当前操作结束的晚回调受对话框 `Closed` 状态和 Host `ApplicationStopping` 双重约束；Host/it stop 或对象已关闭后不得再调用 XAML `ContentDialog.Hide()`。该守卫不把正常取消当作失败，也不把一次被 `Closing` veto 的 Hide 变成永久关闭锁。

Application 测试位于 `apps/media-desktop/tests/TraceFold.Media.Application.Tests/Software/Import/`，覆盖 Intent、ImportService 与 LibraryProjection 的内存契约：有限字符串/有序数组/哈希、调用次序、失确认（包括携有 Committed 形状 receipt 但 acknowledgement 为 Unknown 的异常）、取消和同对象关闭重试。未知 DB child 的 disposable 替身例不是 SQLite/DbContext；全部路径与 physical identity 均为纯模型，非 OS 证据。constructor/discovery 不做 IO，测试 body 不创建 fixture、DB、真实 lease 或进程，不启动入口。该层不消费 Infra publisher/EF/真实 root 能力，不能代替 SQL、物理发布或真实 Host 验收。

Infrastructure Persistence 测试定义五端口 SQL/CAS 与四个 Store close-chain Facts：transaction 关闭未知保同一 child 并阻 parent close；context 关闭失败不重新打开已结束的 transaction；已知 committed receipt 与资源关闭 ack 分列；typed CleanupUnknown 保 same DB holder，不降级已确认 commit。实际持久层结果须由受控测试运行确认，不能仅凭内存模型推定。

`SoftwareLaunchCatalogReaderTests` 定义七个 owned-SQLite Facts：committed raw manifest/launch 投影、missing/identity mismatch、inactive snapshot、非 committed ledger 拒绝、错误 root 拒绝、有界 oversized arguments 拒绝，以及所有 catalog query 使用同一 read transaction。这些定义不访问 payload、不验证真实 root，也不启动进程或 GUI，须由受控测试运行确认。
