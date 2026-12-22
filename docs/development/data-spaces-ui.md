# 数据与空间界面（源码构建）

当前源码的“数据与空间”页提供当前空间位置、只读空间目录、空白空间创建、打开请求、单条离线资料根核对、其他关闭 managed 空间的显示名称更改与中断恢复、备份和恢复到新空间。自动化测试分层覆盖这些 ViewModel、服务、临时 Windows/SQLite 边界及加载/离页失效逻辑；真实 WinUI 选择器、视觉呈现、键盘/读屏与完整人工流程须在受控环境单独验证。

## 入口与加载边界

源码构建的桌面端在设置页新增“数据与空间”标签。启动 admission 会在偏好/Host/DB 目标写之前按严格语义读取、并在确切缺失时初始化协调 control plane，但启动不枚举 catalog，也不调用 `IManagedSpaceCatalog.ReadCatalogAsync`。只打开“文件夹与扫描”“系统诊断”时不枚举空间目录；只有用户第一次选择“数据与空间”或明确刷新时才调用 `IManagedSpaceCatalog.ReadCatalogAsync`。

生产启动在创建 Host、日志、数据库或偏好写入前取得实际 writer admission。legacy 只调用真实 `BeginLegacyStartupAsync(requestedDataRoot, token)`：该入口对精确缺失的协调命名空间/目标链作受保护的首次启动初始化，对已存在 namespace 作严格读取，并返回同一 `ILegacyStartupSession` 与该 session 的 canonical `StartupPaths`；Program 不得用 `Directory.Exists` 自行探测或逐层拼根，也不得另造 bootstrap。`AppDataPaths` 只从返回的 `StartupPaths` 派生，随后才加载偏好并创建 App/Host。App 用同一 `AppDataPaths` 与 session 精确绑定，不把请求的盘符路径和 native volume-GUID anchor 做词法前缀比较。managed 则对已解析目标取得同一进程内的 live `IRootClaimLease`。Program 把实际 coordinator、ledger 或同一 legacy session 交给 App，App 再交给 composition；managed lease 同时作为 `IRootClaimLease` 和其真实 `IManagedSpaceOperations` 实例注册。backend 使用指向这个已创建 coordinator 的 `Lazy<JsonRootClaimCoordinator>`，构造阶段不枚举 catalog、不创建全局空间、不 bootstrap、不打开数据库。

两个同 namespace 进程同时启动时，短控制锁的 Win32 共享/锁冲突（错误
32/33）会在取得 namespace 身份 guard 之后作有界重试；锁被其他操作者持续
占用、取消、缺失文件、访问失败以及 descriptor/database/lease 错误仍如实
失败，不回退为空 catalog、成功或自动 bootstrap。

“数据与空间”标签进入/离开只管理这条只读核对路径的页面代次和取消令牌；离开标签或 `SettingsPage.Unloaded` 会取消进行中的 picker/backend，并使晚到结果无效。已有建空间、打开空间和 catalog 刷新业务不变。

## 当前空间

页面只读展示当前完整 `AppDataPaths` 的根目录、数据库、日志和工作目录。managed 窗口另外显示已验证 `SpaceContext` 的显示名称和 `SpaceId`；legacy 窗口明确显示未分配身份，不从路径推导虚假 SpaceId。

主窗口标题和所有页面的 Shell 顶部常驻小行直接使用该 Host 已准入的 `DesktopSpaceIdentity`。同名 managed 空间显示 `SpaceId` 末 8 位提示，便于识别，但不把这 8 位宣称为全局唯一；完整 `SpaceId` 保留在悬停提示与无障碍名称中。OS 标题把短标放在可截断显示名之前，常驻区保留显示名及单独可见的短标。legacy 明确显示“旧版工作区 / 未分配”。切换到目标 Host 后由该 Host 的目标 lease 重新生成同一展示，不读取当前目录、进程名或 catalog 第一行来猜测身份。长显示名在名称列省略，不挤占全局搜索输入。

## 空间目录

- 名称只是显示标签，可以重复；稳定 `SpaceId` 不显示给用户，只用于行身份和无障碍 ID。
- 仅 `SpaceCatalogEntryState.Ready` 可打开。`Missing` 表示观测缺失，不表示从未初始化；健康和不可用条目在同一目录中分别保留。
- 当前 managed Host 可对另一个无 writer、无迁移且已关闭的 Ready managed 空间发起更名。当前空间、legacy Host、未知/不可用目标不能发起新更名；存在持久化 rename intent 的目标即使 catalog 显示不可用，也会保留精确 SpaceId、操作 ID、发起空间和恢复状态。
- 每行另有“核对离线资料根”：用户选择一个本机现有目录，仅将该目录与这一行的 whole managed-space 登记做只读比较。它不是整个 Library 资料根，不打开数据库，不取得 writer lease，不切换空间，也不重新登记。
- namespace 为 `NotInitialized`、`Missing` 或 `Unknown` 时只有在用户明确选择 bootstrap 并再次勾选确认后才允许创建；`Incomplete`、`Corrupt`、`Unsupported` 或 `Changed` 时禁用创建，不在 UI 内自动修复。

## 托管空间更名与恢复

更名只改变目标空间的显示名称，不改变 `SpaceId`、物理根、数据库、Library/Inbox/原件内容、当前 Host 或 writer 身份。发起行必须仍是同一 catalog 代次中的非当前、Ready、无 pending rename 项；当前窗口保持运行，目标空间必须已关闭。

预览在共同 registry 短锁内完成以下检查，再把完整事实交给默认取消的确认对话框：

- 当前 Host 已有同一 `SpaceId` 的 active managed writer；目标没有任何 managed writer、active relocation 或可独占打开的数据库。数据库 `FileShare.None` 失败按目标活跃拒绝。
- 登记的 canonical path、`RootIdentity` 和 descriptor SHA-256 与目标 `space.json` 连续两次稳定观察一致；`space.initialization` 已是 ready，且其 SpaceId、根身份和 descriptor SHA-256 一致。
- 新 descriptor 只是用同一 `SpaceId` 和唯一新显示名称重新编码；相同名称不写任何 intent。
- 对话框显示当前与目标完整 `SpaceId`、真实根、旧/新 SHA-256 和 operation ID。catalog、当前 Host 或目标在任一 await 后变化时，旧预览不提交。

确认后的持久化顺序固定为：rename intent → `space.json` → `space.initialization` → registry ownership 的目标行。intent 先写入同目录唯一 `.space-rename-intent-*.pending` 临时文件，完整写入并 flush 后在同一目录以不覆盖方式发布到最终文件名；孤立临时文件不构成恢复授权，已有未知最终文件绝不被替换。registry 只更新目标 ownership 的 descriptor SHA-256，保留所有其他 ownership、writer/claim、v2 或 v3 relocation/retired 字段；active relocation 时拒绝。

恢复 intent 绑定 operation ID、发起/目标 SpaceId、canonical path、根身份、旧/新 descriptor SHA-256、旧/新 journal SHA-256 和最终 intent 原始 SHA-256。新 journal 必须能从 intent 保存的旧 ready journal 与唯一新 descriptor SHA-256 推导，初始化 claim/epoch 或根身份不能被恢复改写。恢复确认不能换用同 operation ID 的另一名称、摘要、根或目标。

每次恢复预览还会绑定当时共同 registry 的 generation 和原始 SHA-256。提交时在同一 registry session/lock 内、发布任何目标文件前复核这两个值；不匹配就返回 `space.rename.recovery_preview_stale` 且零写。若中断期间其他空间合法更新了 registry，用户重新预览即可取得最新 generation/原始摘要后继续，不需要整体回退或覆盖这些无关更新；已消费或陈旧的恢复请求本身不能重放。

允许的中断状态只有单向前进的组合：三方全旧、descriptor 新而 journal/registry 旧、descriptor/journal 新而 registry 旧、三方全新。`Prepared` 全旧状态必须经原发起空间的显式恢复确认后才推进；`Completed` 只允许在三方全新时清理 intent，三方回退或只前进一部分时显示冲突且不重放。所有 publish 成功后还会重新读取三方终态，identity、generation、target ownership/摘要任一不符都不报告成功。

部分重命名状态在 catalog 中保持目标项的准确 `SpaceId` 和 pending rename；原发起空间获得“恢复重命名”，其他当前 Host 显示需要回到哪个发起 SpaceId。其他空间在同 namespace 中仍可取得新 writer，恢复 registry 时保留其间新增的非目标 writer；任何尝试取得正在重命名目标的 writer 都以 `space.rename.recovery_required` 拒绝。中断状态不会被自动重试、按名称猜测或由另一个 Host 接管。

## 离线资料根核对

当前登记角色是 whole managed-space 根：登记身份为 registry 中的 `canonicalPath + RootIdentity + descriptorSha256`，权威描述符是目标根直下的 `space.json`。

核对只接受一个已登记 `SpaceId` 和一个显式选择目录：

- 盘符路径和 volume-GUID 路径指向同一物理目录时，以 `FILE_ID_INFO` 身份为同一根，不按路径字符串比较。
- 只有两次稳定观察到同一登记物理身份，并且两次读取的 `space.json` SpaceId 与登记一致、原始字节摘要与登记 SHA-256 一致，才显示“匹配”。
- 判定顺序固定为：两次稳定观察到当前所选目录与登记根物理身份不同，就先显示“不匹配”（Mismatch），此时不再读取该候选的 `space.json`；已证明是另一个物理根时，空目录、缺描述符或不可读描述符都不会改写成 Unknown。
- 原登记根物理身份相同后，才读取并重复核对 `space.json`。身份稳定但描述符不可读、暂时被独占锁住、IO/权限失败、缺失、无效/不支持或两次读取之间变化，以及 catalog generation/raw/registration 在读后变化，都显示“无法核验”（Unknown）；不把读取失败或临时不可用伪装成内容不匹配。
- 完成状态只在原“数据与空间”页面、同一 catalog 代次、同一行和同一页面代次仍有效时发布。刷新 catalog、切换核对行、离开标签或卸载页面会丢弃旧结果。
- 结果只显示稳定状态、所选目录和原因码；不自动打开、恢复、重新关联、创建默认空间或写 registry/候选目录。同步文件系统读取在后台线程执行，完成后回到原 UI 上下文复核 currentness。

## 创建一个空白空间

选择父文件夹时取消会保留原输入。挑选期间修改了父目录，或切到其他页面，迟到的选择和错误都不会替换当前输入或提示。选择失败可直接重试。

“创建空白空间”只接受显示名称、现有父文件夹、新文件夹名和显式 namespace intent；不要求用户输入 SpaceId。实际 SpaceId 只能来自 `IManagedSpaceCreationService` 返回的 initializer lease/context。

namespace 为 `NotInitialized`、`Missing` 或 `Unknown` 时，页面默认选择“新建命名空间”，但仍要求用户勾选明确确认后才允许创建；`NotInitialized` 保留独立本地化状态，不伪装成 `Unknown`。创建失败显示稳定错误码、阶段、注册/初始化状态、数据库写入器关闭状态、租约释放状态、可能形成的实际身份和已知自有路径数；不自动清理未知对象。

登记正常时只能选择“使用现有命名空间”。选项与当前状态不匹配时，创建区域会提示应选的操作。刷新登记、切换命名空间操作、离开此页或提交创建都会清除初始化确认。未能读取登记时保留已填的名称和路径，刷新成功后才能创建。读取失败与成功读到 `Unknown` 状态分开处理。

## 打开空间

只能打开当前活动页面上最新目录中的就绪行。刷新后，即使空间 ID 和显示名都不变，也要使用新行。打开请求的回执同时显示名称和空间 ID，便于区分同名空间。离开页面后返回，之前提交的打开请求不会把结果写到新页面。

“打开已创建空间”使用创建结果中的身份。目录刷新后按同一 ID 核对最新名称与就绪状态，空间不再列出或不可用时禁用按钮。再次提交创建会先收起上次的创建回执，失败或取消后不会误打开旧空间。已经成功创建但目录刷新失败时仍可使用刚才的回执，打开时由后端复核。

打开前先取得共享 `IUiWriteGate` lease；gate 已停止接收时不调用 launcher。通过后重新调用 `IManagedSpaceOpener.ResolveRegisteredReadyAsync`，不使用 catalog 快照作为可打开证明。验证通过后启动当前可执行文件并传入精确的 `--managed-space-id <canonical GUID>`，写入 lease 保持到这次打开请求结束。页面只报告“已请求打开”，不把 `Process.Start` 当作新窗口已就绪；实例路由和目标租约由新进程继续完成。

受控验收可用显式 `--owned-validation-marker <signed marker>` 入口，并只在独立测试进程环境提供 `TRACEFOLD_DESKTOP_OWNED_VALIDATION_TOKEN`。这不是生产用户开关：marker 与 token 必须成对，marker 不得和 `--managed-space-id` 混用；签名、当前 SID、真实 sandbox 身份、namespace、scope、mode 与 managed SpaceId 任一不符都在实例路由前 fail closed，不回退生产路径。owned Instance key 为 `TraceFold.MediaDesktop.Owned.<scope>`（legacy）或 `TraceFold.MediaDesktop.Owned.<scope>.Space.<spaceId>`（managed），普通 legacy/managed key 不变。owned 窗口打开另一个已 ready managed 空间时，必须由同一 coordinator/root guard 生成同 scope 的新签名 marker；child 不接收生产 `--managed-space-id`，token 仅经私有进程环境继承。人工测试包的 workspace、全新 scope、双 PowerShell、秘密材料隔离和结果边界按对应验收任务单独约定，不在此公开功能说明内。

空白空间创建同样先取得 `IUiWriteGate` lease；gate 拒绝时不创建目录、不登记空间、不初始化数据库。创建独立空空间和打开不同窗口都不强制保存当前窗口仍在原位的 metadata draft；后续 Backup 快照、关闭及原地迁移/切换仍须按各自合同执行既有 metadata flush。

## 备份

备份使用可信当前 `AppDataPaths` 或已验证 `SpaceContext` 构造源上下文，界面不接收源数据库路径或 SpaceId。默认只备份持久元数据；选择原件时只加载正式库候选，并以候选的稳定 AssetId 显式勾选，不手工填写 ID。

创建按钮旁的“请求备份”预览复用同一 Host-bound `DesktopSpaceIdentityPresentation`，显示空间名和完整 SpaceId；legacy 显示真实未分配身份，不伪造 GUID。预览明确显示当前 `MetadataOnly` / `SelectedOriginals` 意图及将提交的去重 AssetId 数；切回 metadata-only 时即使内部仍保留候选选择，请求原件数也显示为 0。该数字只描述尚未创建的请求，文件锁定、缺失、取消或普通创建结果仍以实际 backup 回执、manifest 和检查结果为准。构建预览不调用备份、不写数据库、不建目录。

创建备份前先取得共享 `IUiWriteGate` lease，并调用现有 `IMetadataEditorRegistry.FlushAllAsync`。gate 拒绝或 metadata flush 失败时不进入备份服务。备份结果展示实际备份目录和 manifest 路径；失败保留稳定错误码，部分写入或未知状态不回填为成功。

## 恢复到新空间

“恢复复核”在确认区上方展示备份来源空间、完整度、已包含和省略的原件数。展开“清单记录的原件成员”可按根与相对路径逐条核对。出现省略项时默认先显示这些记录。范围和分页仅使用当前复核快照，详见[恢复说明](user-data-protection.md#恢复)。

复核区的“取消本次复核”（`CancelDataProtectionRestoreReview`）仅在已有复核且空闲时可用。取消沿用同一复核对象的释放队列，清除确认并保留输入。关闭页面也会等待正在进行的释放。只有仍对应本次输入且释放成功时才显示取消完成。清理失败仍保留结构化信息，用户需要重新生成复核才能应用。

恢复输入为已有 manifest、目标父目录、新目录名、新空间显示名和显式 namespace intent。准备操作先取得共享 `IUiWriteGate` lease，再由既有 `IUserDataProtectionService` 完成 Inspect→Stage→Prepare，并返回真实 review；lease 保持到 backend await 结束及 review 的新鲜度判断、拒绝或发布全部完成。gate 已停止接收时 backend 不被调用。该操作处理已选备份并写入新 staging，不要求 flush 当前窗口 draft。页面展示备份 ID、源状态、完整度、净化状态、需重新确认数量、原件问题、精确目标和警告。

备份路径、目标、显示名或 namespace intent 任一变化都会废弃旧 review；页面由输入 revision 与完整 request 快照共同校验，不能只依赖 XAML 在 busy 时禁用输入。废弃已发布 review、页面离场和使用相同输入启动下一次 Prepare 时，ViewModel 捕获当时的 exact `UserDataProtectionRestoreReview` 并以该对象调用 `CancelRestoreAsync(review, token)`；同一 ticket 去重，只有 UI 仍引用该对象时才清除 review/确认，因此晚到的 A 取消或 A 的 late Prepare 不会关闭或改写新 B。若 Prepare 在途期间输入发生变化，返回的旧 review 必须 await 其 exact ticket 取消，确认保持关闭且不发生 Apply；非空 cleanup failure 进入现有结构化 failure 展示，不宣告清理成功。该次实际形成的 staging 路径和失败事实仍须显示并保留，不自动删除，也不伪称未发生。页面 `Unloaded` 等待该 exact-ticket 取消队列收口。只有用户勾选确认后，页面才以同一 review 对象和其 `CreateConfirmation(true)` 结果调用 Apply；不会因为确认而重新 Stage。恢复应用同样先取得 `IUiWriteGate`，但不同目标新空间不要求 flush 当前窗口 draft。

取消异常先读取 `UserDataProtectionRestoreCancellation.TryGetFailure`；界面摘要显示 code、phase、backup ID、registration state、space ID、staging、已知自有路径计数，以及实际 `Failure.Applied` 的 SpaceId 和 data root，并明确显示 cleanup failure。界面不展示完整路径清单。ViewModel 另行保留只读的 `LatestRestoreFailure` 结构化快照，其中包含完整 `KnownOwnedPaths` 的值副本及其余 failure 事实，但移除 `Review` capability；快照不提供 cleanup 授权或自动写路径。新的 Prepare 开始时和 Apply 成功后清除旧快照，结构化失败会以新快照替换旧快照。

## 源码构建检查

使用 [源码起步](getting-started.md) 的当前构建配置。D2 定向测试使用真实 Windows 临时合成 whole-space 根、临时私有 registry、真实 `Win32RootIdentityResolver`、重复 descriptor 读取和受控 catalog 变化；另有 Desktop ViewModel fake/延迟/离页回归。不得用 legacy 启动、Global LocalAppData catalog 或用户数据代替测试证据。

## 当前限制

- 真实 WinUI 文件夹选择器、行内视觉呈现、键盘/读屏和页面关闭动画须在受控桌面环境单独验证。
- 真实产品 catalog 与用户所选目录的人工场景须在隔离测试范围内运行；不应读取或改写个人库。
- 生产 registry/create/open 的真实 GUI 操作须使用预置隔离候选和明确的受控范围。
- 原生窗口出现、实例重定向和实际 writer lease 不能由本页文字或进程请求推断为通过。
- 关闭阶段先停止接受 UI/Host/media 操作，再等待真实活动 lease、reader、audio、metadata、Host 与 legacy/managed parent 的实际 join。初次等待预算结束只记录 interrupted 事实；同一 drain observation 随后继续等待真实 lease 归零。未得到 clean drain 时保留 App、window、dispatcher、Host 与 parent lease，不设置受控关闭标志，也不调用 `Application.Exit()`。
- 主窗口首次收到 `AppWindow.Closing` 时先取消系统关闭，执行唯一 `ShutdownAndExitAsync`；只有 clean media drain、Host stop、parent drain/release、实例键注销和日志关闭全部完成后，才设置受控关闭标志并调用 `Application.Exit()`，使 Program 的顺序 outcome 汇总不被 async `Closed` 与消息循环退出竞争。Host stop 在 clean drain 后使用独立于已过期 UI/等待预算的 token，不以取消过期任务代替真实 join。官方契约见 [AppWindow.Closing](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.appwindow.closing) 和 [AppWindowClosingEventArgs.Cancel](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.appwindowclosingeventargs.cancel)。
- `AppShutdownCoordinator.Failures` 保留 reader incomplete/timeout/failure、metadata flush failure、media cancellation callback/wait/blocked、Host stop failure 和 parent release failure 的稳定 `desktop.shutdown.*` code。取消回调首败会保留且仍继续等待真实 active lease；未收口结果使本次 close 返回 false，后续 close 重新观察当前状态，不把一次 false 快照永久当成整个关闭操作终态。
- admission/legacy startup 等 Spaces 边界通过 `SpacesFailureFacts.TryRead` 提供明确的 boundary/primary/cleanup phase 与 stable code；Desktop 保留这些 typed facts、原异常类型/HR，并在 primary 未获明确归属时把 role 标为 `Unknown`。嵌套对象只有在 primary 或 cleanup 自身携带同一显式 facts 合同时才继续读取；Exception、facts 与 edge 身份均按显式引用比较计算，value-equal 的不同异常实例不会合并。Exception/facts visited 防止重复展开和自环，重复的 known wrapper 若经另一 primary/cleanup 边出现则保留一条对应角色的边事实。显式 facts 图最多下降 16 层、访问 32 个 node/edge，到界记录 `desktop.diagnostics.truncated`，不会沿任意 Aggregate 展开；`PrimaryPhase.Unknown` 保持 `spaces.unknown`，不借用 wrapper phase。未携带该合同的普通 `AggregateException` 只保留 opaque 外层，不 Flatten、不读 Message、不按 inner 顺序推断；也不输出 raw message 或路径。Desktop 自有 `w1.*` 契约失败使用 typed `DesktopLaunchContractException`，不依赖文本解析。
- outcome 最多保留 31 条具体失败；若还出现更多事实，第 32 条固定为 `desktop.diagnostics.truncated`、role `Unknown`，明确表示截断，不静默宣称完整。
- 当前 frontend 只把实际 legacy session、managed lease 和其同一 `IManagedSpaceOperations` 注册给 Host；目录设置通过 `ICurrentLibraryRootRoleBinder` 消费同一 legacy session。`DirectorySettingsService` 只在 settings load 成功或 save 完成后请求绑定当前 Library 根；legacy session 在现有全局协调锁内 fresh resolve、归入 used-root union 并保存 private role identity/单调 epoch，调用方路径或 DTO 不构成授权。managed 固定角色继续按 dataRoot/library direct-child identity 校验。备份/D1 消费者何时取得 use 或 ticket、以及完整关闭排空仍由相应 backend/DI owner 接入，不能用本页或静态接线代替。
- 当前 consumer 只消费同一 `BeginLegacyStartupAsync` 返回的 session 和 canonical `StartupPaths`。该入口当前按用户授权的正常首次启动处理精确缺失 control plane/target chain；`Unknown`、损坏、不支持的旧 schema、身份或权限不确定仍严格失败，不自动迁移、不 adopt 既有目标、不回退卷根。新建目录的所有权与首次目标写顺序由 Spaces owner 保证，Desktop 不另造第二套 bootstrap。
