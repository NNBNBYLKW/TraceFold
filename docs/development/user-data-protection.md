# 用户数据保护入口

本页描述源码中的普通用户备份、独立检查与恢复应用接缝。Settings 页面源码已经接入这些入口，但这不代表真实用户数据、managed-space UI 或正式发布已经验收。

## UI 可用契约

`IUserDataProtectionService` 是 Application 中备份/恢复编排的公共高层入口。Settings 通过 Desktop `IDataProtectionBackend` 调用；其中独立检查直接转发给同一 `IUserDataBackupService`，不构造该高层 service，其余高层操作按需通过 Desktop 的 lazy service 解析。

- `SearchOriginalCandidatesAsync`：分页浏览是否包含原件。
- `CreateBackupAsync`：创建当前空间备份。
- `InspectBackupAsync`：把已选择的现有 backup manifest 直接转发给注入的同一 `IUserDataBackupService.InspectAsync`；不建立恢复 review、stage 或 target。
- `PrepareRestoreToNewSpaceAsync`：在可信 workspace-owned staging 中执行 Inspect、Stage 和 Prepare，返回包含真实 preview、warning 与源/阶段/目标身份的 review。
- `ApplyReviewedRestoreToNewSpaceAsync`：仅应用已审 review，不重新 Stage。
- `CancelRestoreToNewSpaceAsync`：单次结束 review 对应的 private operation，并只清理其 owned `contents` 子内容。

UI 请求不得携带以下可信来源值：

- 当前数据库路径；
- 当前 data root；
- 当前 SpaceId / space state；
- 产品版本；
- restore staging parent 或 owned operation id。

源数据值由 `IUserDataProtectionContextAccessor` 从当前运行空间提供。managed 空间可用 `UserDataProtectionSourceContext.ForManagedSpace` 从已验证 `SpaceContext` 构造；legacy 模式必须把当前完整 `AppDataPaths` 传给 `ForLegacy(AppDataPaths, ...)`，保留调用方显式数据库路径，不从 root 重新拼接旧库位置。Context accessor 本身不创建目录、不取得写入能力，也不为 restore staging 授权。

在“数据与空间”中选择备份父目录、恢复清单或恢复父目录时，取消选择不会改写输入。切走再返回后，旧选择和迟到的错误不再生效。选择失败可重新选择，成功后清除该次错误。只有当前选择实际改变清单或恢复目标时，才会使已有复核失效。选择备份输出目录不改变恢复目标。

## 备份

`UserDataProtectionBackupRequest` 只接受：

- 用户选择的目标父目录与直接子目录名；
- `MetadataOnly` 或 `SelectedOriginals` intent；
- 选择原件时明确的 library asset IDs。

默认 intent 为 metadata-only。metadata-only 不接受 asset IDs；SelectedOriginals 必须至少选择一个 asset。服务通过 `IUserDataBackupOriginalCandidateStore` 将稳定 asset ID 唯一映射到既有 `UserDataBackupOriginalSelection`，再复用 `IUserDataBackupService`。

真实备份先通过 `IUserDataProtectionBackupOperationFactory` 从当前 live writer session 取得 `BackupDestination` operation。managed/legacy factory 只调用同一 session 的 `CreateOwnedBackupRootAsync(用户选择的现存父目录, token)`；该父目录只是 admission input，不被接管为 owned root。factory 在创建前以 `Win32RootIdentityResolver` 解析该现存父目录并拒绝其路径链上的 reparse point，再以真实 volume serial + `FILE_ID_128`、canonical parent 和 operation root 的完整 ancestry 证明直接子关系；盘符与卷 GUID 只是同一物理目录的别名，不按文本互斥。Application service 收到 operation 后复核同一 admitted parent、physical parent identity、canonical outer root 和 direct-child ancestry。SQLite backup engine 以返回的 outer root 为 destination parent，在其中创建 `.partial` 并把用户指定的 `BackupDirectoryName` 发布为 final 子叶。

operation capability 贯穿数据库 copy、校验、原件/偏好复制、manifest 和 partial→final 发布。结束后只释放 writer use，不删除 fresh outer、成功备份或失败 partial/receipt；成功结果的实际 `BackupDirectory` 位于该 outer 下。取消保持原 `OperationCanceledException` 实例与 token，并通过 `UserDataProtectionBackupCancellation.TryGetFailure(exception, out failure)` 提供已取得的 operation、outer 和 cleanup 事实。

操作层失败通过 `UserDataProtectionBackupException` 返回。`Failure` 保留 primary exception、phase、operation id/outer、reservation/promotion 三值事实、已知 owned paths、实际 SQLite write failure（backup id、staging/final、是否已创建 staging、是否已发布）、成功后 release 失败的 creation result，以及独立 cleanup failure 和 `SpacesFailureFacts`。缺少 live session 时以 `backup.operation_session_unavailable` fail closed；没有路径 DTO、null fallback 或第二条 coordinator 授权路径。

Desktop `DataProtectionBackend` 从当前 DI 注入同一 `IUserDataProtectionBackupOperationFactory` 并传给 `UserDataProtectionService`；UI 不 mint operation 或直接调用备份 engine。`UserDataProtectionBackupException` 的稳定 `Failure.Code` 会进入备份状态消息，不被通用 `backup.failed` 文案覆盖。

Settings 的“取消备份”只取消本窗口当前一次 `CreateBackupAsync`。ViewModel 的本地 token 与实际 `IMediaOperationLease.CancellationToken` 链接后贯穿 metadata flush 和后端备份；flush 返回但 Host lease 已取消时，不会继续打开新的备份。已发布并返回的备份始终显示为已创建，即使取消请求随后到达；创建后才发生 release/cleanup 失败时同时显示真实备份位置与 cleanup phase/code。发布前取消会说明未发布完整备份且不完整 staging 可能保留；没有完整结果时要求先检查目标位置再重试。该命令不调用 restore cancellation，也不删除既有用户备份或目标路径。

Desktop 组合还会把同一 Host 的 `SoftwareLaunchAdmissionCoordinator` 作为 `ISoftwareLaunchAdmissionGate` 注入 `DataProtectionBackend`，后者构造 `UserDataProtectionService` 时必须继续传递这个实例。创建备份会在读取原件候选、解析备份父目录或取得 backup operation 之前，以 maintenance lease 关闭新的软件启动准入，并要求 durable launch ledger 的完整非终态观察为空；lease 保持到备份发布或失败清理结束。账本存在非终态启动时返回 `backup.software_launch_active`，维护门已占用、账本不可读或门异常时返回 `backup.software_launch_unknown`，不会降级为无门写入。`backup.software_launch_guard_unavailable` 表示生产组合漏接了这道门，属于必须修复的装配错误，不是可忽略的兼容分支。

## 原件候选

`UserDataBackupOriginalCandidateRequest` 支持：

- 可选文件名/显示名搜索；
- `LibraryMediaFilter.All/Image/Video`；
- `Offset` 与 `PageSize`；默认 50，最大 200。

`EfUserDataBackupOriginalCandidateStore` 只查询已登记 `media_assets`，不扫描 library 文件系统，也不读取未选择原件。候选 DTO 只暴露稳定 ID、文件名、显示名、媒体类型、登记大小和 metadata version。

只有用户明确提交的 asset IDs 才解析为原件选择。缺失 ID 会在备份引擎启动前以 `backup.original_candidate_missing` 拒绝。实际复制时继续由现有 collector 按大小与 SHA-256 核对；missing、changed、partial 状态如实写入既有 manifest，不用候选登记替代真实文件验证。

Settings 的选择状态在当前 Host 内按稳定 `AssetId` 保存，不随候选搜索或分页重建。用户可依次搜索不同文件名并勾选，再在同一“本次备份已选原件”列表中核对、逐项移除或一次清空；同名显示名不会合并不同资产。修改搜索文字会撤掉旧候选行并提示重新搜索，不会让旧列表显示一个实际未进入备份的勾选；加载失败也保留既有选择。候选行的迟到回调、换查询或离页后回调会回写真实选择状态，达到 `MaximumSelectedAssets` 时拒绝新增并显示实际限制。备份请求仍只提交这些稳定 ID，文件长度、SHA-256、支持类型、生命周期和上限继续由后端重核。

创建动作旁的“请求备份”预览使用同一 Host-bound `DesktopSpaceIdentityPresentation` 显示空间名和完整 SpaceId；legacy 显示“旧版工作区 / 未分配”，不生成伪 GUID。预览按当前模式的同一待提交集显示去重原件数：metadata-only 为 0，即使内部选择仍保留；切回 selected-originals 后恢复该计数。该数字只表示请求内容，不表示文件已复制或备份已完成；文件锁定、缺失、取消、部分写入和成功都以实际创建回执、manifest 与后续检查为准。预览本身不调用备份、不写数据库或目录。

## 独立检查

Settings 页面提供独立的“检查备份”动作。用户只需选择或输入现有 `manifest.json`，无需选择恢复目标、新空间名、creation mode 或恢复确认。Desktop `IDataProtectionBackend.InspectBackupAsync` 直接转发给已注入的同一个 `IUserDataBackupService.InspectAsync`，不会为仅检查而求值 `Lazy<JsonRootClaimCoordinator>` 或 `Lazy<IUserDataProtectionService>`，也不会建立 restore review、staging、target、registration 或恢复 consent。Application 公共 `IUserDataProtectionService.InspectBackupAsync` 同样只是对该 backup service 的转发。

检查结果的原件成员区提供“全部记录成员 / 仅已省略”范围。范围只重新投影当前已核
manifest 快照中的 `Originals`/`OriginalIssues`，切换时从第一页开始，20 项/页，并在
当前范围显示准确总数。仅已省略视图直接列出 `OriginalIssues` 的 root key、相对路径
和正式问题码，不展示原始 details；相同 basename 的不同 root/path 保持为不同行。
没有省略项时只说明该清单没有记录省略项，不推断“原件全部备齐”；元数据包、旧 schema、
未检查、检查失败/取消或选择新 manifest 也不会显示过时的完成声明。该视图不重新探测
磁盘、不修改 manifest、备份或恢复请求。

一次备份创建返回 `UserDataBackupCreationResult` 后，备份状态旁显示“检查此备份”。按钮只绑定该回执中的精确 `ManifestPath`，创建动作本身不会自动检查、不会打开恢复流程，也不会覆盖用户此前在“备份清单”输入中选择的另一路径。用户显式点击后才把该精确 manifest 交给上述同一只读 inspector；换选、离页或迟到结果继续按 inspection revision/current-path 门丢弃。失败、取消或部分写尚未发布时没有该按钮；异常或取消若携带实际 `CreatedBackup`，可检查该已发布清单，但原状态中的 cleanup/release、partial 或取消事实继续保留，不表示整次操作成功。

Inspector 读取 manifest 及其旁置 SHA-256，并以 `SqliteOpenMode.ReadOnly` 和 `Pooling=false` 打开包内数据库，校验数据库文件大小/SHA-256、catalog、SQLite integrity、foreign keys，以及可用的 UI preferences、durable members 和 manifest 声明的原件。检查不请求业务写入，但不能据此承诺任意 live journal mode 都不产生物理 sidecar 或锁记账副作用；既有备份创建产物仍遵循既有 `DELETE` 与完成后无 sidecar 的约束，该约束不扩大到所选包的任意 journal mode。

结果必须按实际检查项目显示已验证、检查失败或存储检查不可用的数量与标签，不产生全局 OK。metadata-only 与 partial persistent metadata 明确标为未包含原件，且 metadata-only 不产生 `originals` 检查项。只有 manifest 申报 `OriginalsIncluded=true` 且声明原件成员数为 0 时，才显示单独的“无原件可检查”状态；此时仍保留 partial/0 的包完整度与原件声明，不能写成校验器失败、包已完整通过或全部原件已核验，也不计入 verified。selected-originals 的 partial 与声明 complete 分开。

没有已覆盖的存储检查或 `ui_preferences.Passed=false` 时，结果卡显示“存储检查不可用或未完成”。`Passed=true` 只表示偏好文件或清单记录满足存储一致性，可能对应清单记录的 missing/应用默认值，或与清单一致的 Invalid/Unsupported 内容；它不推断偏好内容可用或可加载。其他实际 `Passed=false` 显示“检查失败”。manifest 校验项、数据库检查或部分原件通过仍不保证整个备份可完整恢复。

结果卡默认显示声明的包完整度、原件覆盖，以及偏好存储检查未覆盖或未通过的状态；技术详情默认折叠，可由用户展开查看。

manifest 中的原件成员与原件问题会分别投影到同一有界“清单记录的原件成员”区域，默认按 `RootKey`、规范化相对路径和稳定成员/问题字段排序，每页最多 20 项。已包含成员显示根、相对路径、字节数、SHA-256 和可空 version；未包含成员显示根、相对路径和稳定问题码，不显示 manifest issue 的自由文本 `Details`。因此相同相对路径位于不同根时仍可区分。无成员且无问题时只说明该已检查清单未记录已包含或已省略的原件，不从两个空数组推断元数据、磁盘或 schema 状态；切换 manifest、检查取消、离页或迟到结果不会保留旧成员行或旧页位置。

检查进行状态绑定同一个被等待的 backend task，只在实际 SQLite、catalog、integrity 与 foreign-key 工作结束后清除；它只表示异步任务完成，不表示 SQLite 零副作用。该动作与恢复准备/应用隔离：不会取消仍有效的 restore review，也不会因检查成功而允许跳过恢复目标选择、Prepare、Stage、review、confirmation 或 Apply。

便携位置差异检查要求：把含原件和仅元数据的既有包移动到另一个父目录后，只把新路径的 `manifest.json` 交给 `UserDataBackupFileInspector`，应重新定位数据库、manifest checksum 和原件，返回的 `BackupDirectory` / `DatabasePath` 均位于新位置，检查通过且包树不变。该检查只证明本地目录迁移与重新检查，不证明跨机器同步、网络盘、损坏介质或恢复可用性。

编译与组件检查不等于实际 Windows 流程验收；所选包的 manifest 读取、包内 SQLite 检查、restore 与 GUI 仍须在隔离产品运行中单独确认。

## 打开本次备份文件夹

成功创建返回的 `UserDataBackupCreationResult` 旁提供独立的可键盘操作“打开本次备份文件夹”，与“检查此备份”并列。它只作为用户显式动作出现：创建成功不自动打开；无结果、创建失败、开始新创建或新结果替换都会撤下旧入口并取消旧请求。目标绑定当前 `DataProtectionViewModel` 所托管的同一 `DesktopSpaceIdentity`：managed 空间要求 manifest 为 `assigned` 且完整 `SourceSpaceId` 与该 Host 一致，legacy 只接受 `legacy-unassigned` 且无伪 `SpaceId`。输入框、另行选择/检查的 manifest、恢复预览或输入变化不会改变打开目标，也不会被该动作改写。

打开命令单飞；结果引用、目标代次、活动视图与操作代次跨 await 复核。离开设置页、切到别的设置页、关闭/停用或更换创建结果会使旧请求失效并清除旧状态；切走又返回不会恢复旧回调的发布权，只有用户随后再次明确点击才发起新请求。进行中或失效时按钮不可用；失败、系统拒绝或取消后按钮可再次显式重试。打开状态是独立消息，不把备份的已完成事实改成已打开，也不在失败时宣称成功。该动作不修改数据库、schema、manifest、原件、进度或持久设置。

Desktop 的独立 `ICreatedBackupFolderOpener` / `WindowsCreatedBackupFolderOpener` 只接受该创建结果，不复用或拓宽 `StorageUsageFolderOpener` 的配置角色权限，也不接受任意路径命令。服务捕获创建结果中的 `BackupDirectory`、直属 `manifest.json` 路径、`BackupId`、`ManifestSha256` 与 Host 身份，随后：

- 只接受规范本地盘符或本机卷 GUID 目录，拒绝相对路径、UNC/网络位置、根目录、非规范点段、缺失文件和路径链上的重解析点；`manifest.json` 必须正好是创建目录直属文件。
- 备份创建结果可能使用规范的卷 GUID 路径，其长度可超过 WinRT `StorageFolder` 的接受范围。打开器始终以原规范目录、目录句柄和 `manifest.json` 句柄为身份基准，仅向 `StorageFolder.GetFolderFromPathAsync` 传入盘符别名：该别名从规范 B 目录句柄通过 `GetFinalPathNameByHandleW` 的 DOS 名称推导，去除 `\\?\` 前缀后重新经 `Win32RootIdentityResolver` 校验为无重解析链、同卷序号/文件标识及同规范目标；错绑别名、无盘符别名或 WinRT 返回同名另一 B 均拒绝且不调用启动器。不设置猜测的长度阈值，也不改开父目录或其他备份。
- 通过 `Win32RootIdentityResolver` 打开并保留目录及完整祖先链的物理身份句柄，同时以只读句柄读取至多 4 MiB 的直属 `manifest.json`，核对实际 SHA-256、`BackupId` 和当前 Host 的来源空间身份。读取只涉及该 manifest，不扫描包内数据库、原件或其它目录，也不执行其中的文件。
- 取得 Windows `StorageFolder` 后、最终发起系统打开前，再核创建目录与 `StorageFolder.Path` 的规范形式、无重解析链、同一物理目录身份，以及同一已钉住 manifest 的路径/内容身份。目录和 manifest 句柄在调用期间拒绝重命名、删除或内容替换；若系统目录对象与实际目录身份不符，拒绝且不调用启动器。
- 仅在共享 `IUiWriteGate` lease 下调用 `Launcher.LaunchFolderAsync`；门户关闭、迁移或拒绝时不启动。系统返回 `true` 只记为 `Requested`（“系统已接受请求”），不表示已经观察到 Explorer 窗口、前台激活或文件管理器成功显示目录；返回 `false`、异常与 gate 拒绝分别报告为 `Failed` 或 `Rejected` 并可重试。调用一旦交给 Windows，界面无法撤回已发出的系统请求，这是实际系统接管边界。

该路径验证按现有本地 NTFS/ReFS 物理身份防线 fail closed；它不把同名目录、父目录、近期检查过的其它包或输入框名称当作回退授权，也不承诺网络位置、跨账户沙箱或恶意并发进程已打开句柄下的绝对原子性。

## 恢复

“检查并生成复核”会列出这份备份的来源、完整度和原件记录数。展开“清单记录的原件成员”可按根和相对路径区分同名文件。存在省略记录时默认勾选“仅已省略”，取消勾选可查看全部。用“上一页原件”和“下一页原件”翻页，每页最多 20 条。已包含项显示长度、SHA-256 和版本，省略项显示问题码。省略的原件不会恢复。没有记录时以清单声明的完整度为准，不能据此推断原件齐全。

这里使用当前恢复复核的清单快照，独立“检查备份”里的页码和结果互不影响。查看或翻页不会重新读取磁盘、生成复核、勾选确认或执行恢复。原件问题以明细呈现，保留其他警告和需重新确认的设置。输入变化、取消或复核失效时清空明细。

准备和应用期间，恢复状态会显示正在进行的步骤。准备完成前离开设置页或修改输入，界面会释放返回的旧复核。只有释放成功才提示已释放，清理失败时保留对应的阶段、错误码和暂存目录。

点击“应用已复核恢复”会立即收起本次复核并撤销可重复使用的确认。写入入口拒绝、提交前取消或服务没有接收请求时，界面负责释放该次复核，释放失败会与提交失败一同显示。服务接收申请后负责完成或结束本次恢复。离开设置页会等待已开始的准备或应用结束，不会向正在执行的应用重复发出取消。已应用的结果仍按原目标展示，离开后不会从旧回执开启新窗口。

在设置中生成恢复复核后，可直接选择“取消本次复核”。无论是否勾选确认，取消都会立即撤销本次确认，保留清单、目标和新空间输入，并等待当前复核的暂存资源释放。等待期间不能应用或重新准备。成功后如需继续，重新选择“检查并生成复核”，再逐项确认。若释放失败，查看恢复状态中的阶段、错误码和暂存目录，核实后再重新准备。取消不会应用恢复，也不能撤销已经应用的恢复。

恢复必须分两步。`UserDataProtectionRestorePreviewRequest` 只包含用户选择的 backup manifest、目标父目录/目录名、新空间显示名和 creation mode。`PrepareRestoreToNewSpaceAsync` 通过 `IUserDataProtectionRestoreOperationFactory` 从当前 live managed-space session 取得 private `RestoreStaging` operation；调用方不能传 parent、name、SpaceId 或既有目录来换取授权。实际 stage 只能位于该 operation root 的 `contents` 子目录，并复用：

1. `IUserDataBackupService.InspectAsync`
2. `IUserDataRestoreStager.StageAsync`
3. `IUserDataRestoreNewSpacePreparer.PrepareAsync`

返回的 `UserDataProtectionRestoreReview` 是 Application 内部构造的能力对象，并在 private state 中保留同一个 live operation ticket。UI 只展示并原样传回，不自行构造、持久化或把 ticket id 当授权。Review 提供：

- 已 sanitize 的真实 `Preview`、`Checks`、durable member 和 managed root；
- `Source`、`Stage`、`Target` 身份及 `ReviewId` / `ReviewFingerprint`；
- partial、原原件 issue、neutralized reconfirmation 与最终 warning；
- `OriginalCompleteness`、`ReconfirmationCount` 和 `OriginalIssueCount`。

用户审阅后，以 `review.CreateConfirmation(confirmRestore: true)` 或等价的 `UserDataProtectionRestoreConfirmation` 显式确认 review、fingerprint 和目标，再调用 `ApplyReviewedRestoreToNewSpaceAsync`。Apply 先单次消费同一 ticket，复用该 review 内已 prepare 的 stage plan，并调用 `IUserDataRestoreNewSpacePreparer.ApplyNewAsync`；不会按 manifest path 重新 Stage，也不会沿用旧确认消费不同 payload。同一 review 的第二次 Apply 以 `restore.operation_ticket_consumed` 拒绝。

Apply 前会复核当前可信 context、原 manifest/source identity、review fingerprint 和目标确认。当前 context、源 manifest 或 fingerprint 改变会拒绝；stage 文件大小/SHA/归属变化由既有 preparer 的 pre-source validation 拒绝。目标改变必须重新执行 Prepare 并审阅新 preview。

只有 `ApplyNewAsync` 返回 applied 后才产生 `UserDataProtectionRestoreResult`，其中 `SpaceId` 是 creator 返回的真实新空间身份，不是 UI 预生成的模板 ID。Result 继续提供 post-apply warning 和实际 applied facts。

成功 applied 结果的旁边提供独立“打开恢复的空间”动作。该动作只消费同一
`DataProtectionViewModel` 在当前 Host 中保存的强类型 `SpaceId`、backup ID 和结果代次，
并由当前 Host 的 `IDataSpacesBackend.RequestOpenAsync` 复用正式 registry ready 解析与
当前可执行文件启动接缝；它不从显示名、输出目录或进程名推断目标，也不模拟 DataSpaces
列表选择或自动开启窗口。请求在共享 UI 写入门内单飞执行。自动化和界面只把
`Requested=true` 显示为“已请求打开”，不声称新窗口已经出现；失败或未知错误保留原
applied 结果和按钮供重试。输入变化、离开设置页、ticket 失效或 Host 改变会使旧按钮
失效，但已应用的精确结果仍保留。恢复所得窗口与原窗口是独立进程/窗口，用户应先关闭
恢复所得窗口，再关闭原窗口，使原启动器 postcheck 不再观察到合法子 writer。

在最终数据库大小与 SHA-256 结算以及新空间 `CompleteInitializationAsync` 之前，D1 会检查目标数据库是否含 `audio_session_state`。若存在，`AudioRestoreTargetRebinder` 以同一 live `IRootClaimLease`、由 preparer 在目标 root 内生成的模板数据库路径，以及备份中已核验的原 source SpaceId 为可信输入；目标 `AudioSpaceBinding` 必须从该 lease 的 managed SpaceId、process epoch、claim id、root identity 和实际 library 路径构造。恢复 DTO、payload 内旧 key 或任意目录字符串都不能替代该 binding。

Audio rekey 在目标数据库同一 SQLite transaction 内先以 SQLite `length(CAST(payload_json AS BLOB))` 门控 bounded payload，再读取现有 `media_assets` 的 asset id、media kind、metadata version、SHA-256 和大小，并调用纯 `AudioRestoreMetadata.Rebind`。成功结果保留队列、当前项、历史位置和播放顺序；目标存在且内容身份一致的 asset 才可继续 resume，缺失映射保持 `RestoreUnmapped`，内容变化保持 `RestoreSourceChanged`，均不会静默采纳旧 key。结果以真实 target binding 编码后条件更新 `audio_session_state` 的 `id=1` 和 `revision + 1`；payload 超限/非文本/无效、来源不符或目标行不可确认时保留原字节并 fail closed，不猜 `InnerException` 或静默改 key。只有 rebind 与最终数据库 identity 完成并形成 applied 候选后，才提交新空间 Ready。该 hook 源码仍需独立的跨-root 实际备份/恢复运行，不能用 same-root source/state 测试或纯 mapper 测试替代。

Apply 成功或离场后，ticket 只递归清理本次 operation 内固定的 `contents` 子内容，不删除 outer operation admission root，也不触碰同一 session 的其他 roots。`CancelRestoreToNewSpaceAsync` 执行同样的 owned-child cleanup。清理失败不伪造成功，并通过 `restore.operation_cleanup_failed` 保留 phase、message 与 exception type。restore service 以单一 gate 串行化 Prepare/Apply/Cancel；新 Prepare 会先结束仍 active 的旧 ticket。host disposal 结束时先结束 ticket/copy/children，App 随后才释放 parent managed lease。

Cancel 按 review 私有 ticket 幂等。若旧 Prepare A 已被新 Prepare B 取代，迟到的 `Cancel(A)` 只能结束/确认 A，不能关闭 B；UI 仅在当前 review 仍是 A 时清除 A 的显示状态。

若 live session 在创建 work root 时失败，`restore.operation_create_failed` 保留实际 stage、reservation/promotion committed 三值事实和该层已知 owned paths，并原样携带 Spaces owner 产出的 `SpacesFailureFacts`（包括原 primary/cleanup exception 对象、typed phase/code 与 Known/Unknown 归属）。新空间 Apply 的 `UserDataRestoreNewSpaceApplyException` 也携带同一 facts 合同；D1 不解析 message、不取 Aggregate 首项、不 flatten 或猜 phase。这些事实只用于诊断和后续人工处置，不构成递归 cleanup 或路径接管授权。取消仍保留原 OCE 实例与 token。

失败通过 `UserDataProtectionRestoreException` 返回。`Failure` 保留阶段、staging directory、registration state、已知 owned paths、可能的 SpaceId、已完成 preview、review 和已形成的 applied identity；不覆盖旧 data root 或数据库。结束 operation ticket 时只尝试清理本次 owned `contents` 子内容；cleanup 失败另记 `CleanupFailure`，不能据此宣称目录已删除。

取消仍保持原 `OperationCanceledException` 实例和 `CancellationToken`，不转换成普通失败。当前已发生的 failure facts 通过 `UserDataProtectionRestoreCancellation.TryGetFailure(exception, out failure)` 读取，包括取消时的 stage path 和 owned-child cleanup 结果。取得 initializer lease 后的取消还保留 committed registration、SpaceId 和 target owned paths；Service 只补充 review 与 staging facts，不覆盖 Preparer 已记录的 target facts。

新空间 creator lease 的释放错误不会覆盖已有 apply 主因。若 body 失败后释放也失败，主 failure 的 code、phase、registration、SpaceId 和 known owned paths 保留，释放错误聚合在其内；若原失败为取消，则同一 OCE 和 token 保持，`CleanupFailure` 追加 release 失败。若 applied identity 已经形成后释放失败，failure 的 `Applied` 保留真实 SpaceId 和 data root，并以 `restore.newspace_cleanup_failed` 报告清理问题。

Restore warning 的 overall partial 状态取自已绑定 manifest 的 `Completeness`。原件的 `OriginalCompleteness` 仅表示原件是否包含及其问题；当 `OriginalsIncluded=false` 时即使它是 `not-included`，manifest 的 `PartialPersistentMetadata` 仍会产生 `restore.partial_data`。

## 当前边界

- Settings 页面源码已接入备份、独立检查和恢复入口；managed-space UI 的完整体验、生产 catalog 和正式发布仍未验收。
- 不操作真实用户 DB、profile、library 或 SpaceRegistry。
- managed DI 仅在传入的同一 live `IRootClaimLease` 也实现 `IManagedSpaceOperations` 时注册真实 restore/backup ticket factories；legacy 只有在 exact live `ILegacyWriterSession` 已注册时通过其 `ILegacySpaceOperations` 创建 ticket。缺少该 session 时分别返回 typed `restore.operation_session_unavailable` / `backup.operation_session_unavailable`，不能以 null、路径或 DTO 旁路。legacy startup 的唯一入口是 `ILegacyWriterAdmission.BeginLegacyStartupAsync`：调用方使用返回 session 的 canonical `StartupPaths`，不在 Host/DB/log/preferences 目标写入前用 `Directory.Exists` 自建路径；existing创建与 strict unknown/corrupt/old-schema 语义仍由该入口负责。本接缝不新增 bootstrap 或第二个 session owner，也未宣称 full W1。
- `DataProtectionViewModel` 的输入失效与 Settings 页面 `OnUnloaded` 已接入 `IDataProtectionBackend.CancelRestoreAsync`；离场会取消并等待已登记的 exact review ticket 清理任务。该等待不是 navigation deferral，也不保证页面消失前所有 in-flight copy/apply 均已 drain。host disposal 继续提供 shutdown fallback，不能替代页面内及时释放。
- 不包含旧空间切换、覆盖、回滚或恢复到原空间。
- 隔离恢复测试覆盖含原件、仅持久元数据和部分原件三类新空间。部分原件包应报告 `partial-with-originals`、`backup.original_missing` 与相应 warning，仍形成真实 SpaceId 并可重开；仅持久元数据包复核为 `complete-persistent-metadata`，应用结果的原件覆盖为 `not-included` 且原件问题为 0。关闭后 writer session 为 0。
- 校验不符的副本在检查阶段以 `backup.inspect_original_identity` 拒绝，不产生 target、registration 或 staging 残留。盘符父目录与 volume-GUID canonical path 作为同一物理对象时由工厂和 Application service 的身份/ancestry 复核接受；字符串差异不得被当作不同对象。
- 签名 owned-validation factory/root guard、Desktop composition 与 `IDataProtectionBackend` 的隔离链要求备份样本位于同一签名 sandbox 内；盘符路径只能作为同一对象别名，不能指向 sandbox 外，否则 Stage 以 `restore.physical_identity_unknown` 拒绝。既有隔离恢复后 writer session 为 0，ownership 精确记录该次创建的空间，并可通过 `ResolveRegisteredReadyAsync` / `AcquireAsync` 重开核对 descriptor、数据库与原件身份。
- 备份与软件启动互斥通过同一 `SoftwareLaunchAdmissionCoordinator` gate：空闲时创建并检查仅元数据包；有真实启动尝试时备份等待，取消不写包；持有 maintenance lease 时返回 `backup.software_launch_unknown` 且不创建包。
- 软件包持久清单与启动入口随仅元数据备份恢复到新 managed Space 后，生产 reader 仍返回原 PackageId/AssetId、清单和启动入口；读取不执行软件，不读取包 payload，也不证明真实 GUI 恢复。
- 真实用户亲手恢复、真实用户数据库、个人备份、业务 GUI 与完整人工 Host 生命周期仍须按受控范围单独验证；隔离合成运行的结果不改写或补齐其他运行的 Unknown。
- 产品交互仍只允许选择现存普通父目录。路径链中的 reparse point、物理上不位于所选父目录的 operation root、canonical root 与回执不一致，以及 service 收到的 parent/root 身份变化都 fail closed；不因盘符别名支持而放宽越界判断。
