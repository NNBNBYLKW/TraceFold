# 受管空间迁移源码接缝

本页说明当前开发源码中的受管空间迁移入口、所有权边界和验证状态。它不代替实际 Win32 身份、命名空间、SQLite、Host 或界面验收。

## 用户入口

受管空间启动后，在“设置 → 数据与空间 → 迁移当前空间”中填写“目标父文件夹”和“目标文件夹名称”，再单击“复核并迁移”。该命令先生成可审阅事实，再单独请求确认。确认不是对源目录的删除授权，迁移完成也不会自动删除或回滚源目录。拒绝迁移只表示不转移所有权，不等于授权重开源空间；只有 receipt 同时确认 known Old、全部 IO 收口、源 Host 已关闭和维护已释放，并且用户在后续 App-root 提示中再次明确选择“重新打开源主机”后，controller 才重新获取源 context 的 writer lease 并启动新的 immutable source Host。

“复核并迁移”按钮只由 `RelocateCommand` 的 `CanExecuteChanged` 控制可用状态，不再另绑一份 `CanRelocate` 的 `IsEnabled`。命令只在当前空间为 managed、父路径为绝对路径、目标名非空、没有迁移在途且页面操作仍有效时允许执行；取消首次维护提示后，同一页面重新满足这些条件即可再次请求。

应用使用显式 dispatcher shutdown；关闭源窗口不会结束 App-root 消息循环，最终 `Application.Exit()` 仍只在正常收口后执行。第一次审阅只有 Primary 确认和 Secondary 拒绝迁移两个显式结果；按 Esc、关闭审阅窗口等 `ContentDialogResult.None` 映射为 Unknown。第二次源空间重开提示绑定当前 review 的 migration/SpaceId/source root 与 receipt，只以 Primary 明确确认重开，其他结果均不触发 source Host 重开。

在调用迁移 service、封停写入或开始 registry 升级之前，App-root controller 另有独立维护开始提示，明确告知维护期间源 Host 写入会停止、registry 可能升级到版本 3，以及旧版本程序在此期间无法打开空间。只有用户确认该提示后才调用 service；页面打开本身不构成升级或维护同意。

维护提示之前，App-root 先对当前 retained source lease 做一次只读 registry 预检，并区分已有 relocation、登记表中存在额外 writer、以及单一 writer 已不再对应当前 source lease。预检只持有一次短读锁，不 seal 源写入、不创建 journal/target，也不写 registry；预检读取失败或取消保留原始 cause，以 `ValidateRequest` 的 typed failure 返回，释放本次 launch admission，使同一页面之后可以重新请求。额外 writer 不必属于当前 SpaceId，因此提示说明“还有其他 TraceFold 窗口持有写入权，可能是最先打开的窗口”，不声称另一个窗口正在浏览同一个空间。

用户确认开始维护后，service 在 seal host admission 前再执行同一只读预检。真正的 maintenance `BeginAsync` 仍会在自己的 registry 事务中重新验证 active relocation、唯一 writer 和 exact source reference；预检结果不能替代该最终检查。若竞争在第二次预检之后才出现，最终 Begin 仍按自己的阶段失败，不创建 target 或开始文件复制，也不以旧 UI 提示推断可原地重试。此时提示要求正常关闭相关窗口并重新打开空间；只有 receipt 已证明 maintenance/journal 收口时才释放原 launch admission。

“开始受管空间维护”是 App-root 上的 `ContentDialog`：Primary 为“开始维护”，Close 按钮为“取消”，默认操作是 Close。单击弹窗内的“取消”会返回 `ContentDialogResult.None`，页面仅得到“未开始维护。”，不创建迁移 service、不获取新的 source/replace writer，也不产生 seal、registry、target 或 ownership 效果；同一 managed 页面可在该结果后再次发起迁移。正式 review 中拒绝迁移仍使用独立的 declined 结果，两者不能合并。窗口标题栏的 X 属于另一条 OS 窗口关闭路径；当前没有把它绑定为已验收取消结果，本次人验只单击弹窗内的“取消”，不把标题栏 X 记为通过。

页面离开只会分离当前 ViewModel 的显示结果，不取消 App 根的维护操作。旧 Host 关闭后，审阅使用 App 根 dispatcher 创建的独立窗口，不依赖旧页面、旧 Host 的 `WindowContext` 或窗口生命周期。

## 中断恢复入口

`Program` 在普通 managed resolve/acquire 和 legacy admission 之前，使用 selected coordinator 做一次只读 recovery discovery；catalog/factory 尚未注册时返回空，不启用恢复入口。发现当前 SID canonical namespace 中登记的 summary 时，应用使用独立 recovery instance key 启动只有恢复选择/审阅窗口的 App 根，不先创建普通 legacy/default Host。此时 `DesktopManagedSpaceMigrationRecoveryRoot` 在普通 Host 之外持有同一 selected `JsonRootClaimCoordinator`、独立 maintenance lifetime、App 根恢复审阅器和恢复后端 provider；summary 不含 recovery epoch、held resource 或 writer capability，列表可选项不是 admitted facts，更不是重新取得普通 source lease 的授权。

受签名约束的 owned validation 使用专用 recovery bootstrap 入口。它先验证 Managed mode、SpaceId、当前 SID、真实 workspace-cache-sandbox ancestry/identity 与 namespace，只返回已保留 physical guard 的 canonical sandbox root，不执行普通 ready resolve、Acquire、registry 写入或 writer/context 发放。Program 仅从该 verified sandbox root 与 namespace 派生 bootstrap 路径，并以同一 coordinator/guard 做 discovery；存在候选时不取得普通 writer，不存在候选时才通过同一 coordinator 重新读取 ready context，随后走原 primary acquire。owned recovery instance key 绑定 scope、namespace 与 SpaceId，不使用静态通用 recovery key。该开发入口不增加 public CLI、环境变量或生产 namespace 选择能力，正常 production 与普通 managed/legacy 入口保持原语义。

用户只能从启动恢复选择窗或“数据与空间”设置页的已列 summary 选择迁移，并只提交 `MigrationId`、`SelectedMaintenanceEpoch` 与 `RegistryRawSha256`。`CanSelect` 只表示可以请求新的 admission，不表示已经可恢复；恢复 service 必须执行自己的 fresh `Begin`/`Revalidate`，重新核对 checkpoint、证据、所有权与 publication 状态后才生成 review。审阅窗只允许 known Old/New、publication-known 且 target context/binding 齐全时选择目标分支；只有 fresh Old、source context 存在、`SourceHostClosed == true` 且 publication-known 时才允许显式重开源。None、Esc 和关闭审阅窗均为 Unknown，不自动激活任何 Host。

恢复 Host 激活只接受 recovery capability 新 mint 的 exact writer lease。Desktop 以该 lease 构建并初始化新的 immutable Host，待新 Host Ready 后才关闭作为启动器的非 managed Host 并切换当前引用；不取得普通 `AcquireAsync` source lease，不复用旧任务、播放器或窗口对象。成功开始恢复后，关闭启动器窗口或页面只停止 UI 等待，App-root recovery lifetime 和唯一的活动恢复继续到 activation/confirmation 或 typed failure；App 关闭会在恢复仍运行时延后。

取消恢复选择或 fresh recovery 失败不会回退到第二个普通 Host，也不会以默认 legacy/managed production 路径继续启动。

激活失败时，App 根先真实关闭该未激活候选窗口，并调用创建后尚未成为 current 的同一 `AppShutdownCoordinator`，等待 metadata、preview、thumbnail、reader、Audio、media operation 与 Host 的实际 drain；只有 window、drain、Host 和临时 migration root 全部返回成功，recovery/normal maintenance service 才可发送 unactivated-close confirmation。任一 close/drain 抛错、返回未完成或缺少可观察 join 时不发送确认，保留 Host/root fence 与原始 primary/cleanup 失败，应用退出同样延后。若 Host 已启动但尚未取得 shutdown coordinator，Desktop 不调用裸 `DesktopHostStopper.Dispose` 倒推安全，也不清除 pending Host；而是保留未知 IO fence，而不是以额外 `Dispose` 代替 join。已经成功 Ready 的 Host 不因后续确认失败被当作回滚对象关闭。

## 当前所有权链

- `DesktopManagedSpaceMigrationRoot` 持有独立 maintenance lifetime、来源 lease、同一 selected `JsonRootClaimCoordinator` 和 App 根 review UI。
- `DesktopManagedSpaceMigrationRecoveryRoot` 不要求 admitted managed source Host，持有独立的 recovery backend provider、同一 selected coordinator、catalog/controller 与 recovery UI lifetime。
- `DesktopManagedSpaceMigrationHost` 按 seal、真实 drain、handoff、source close、target activation 顺序检查状态；未确认的 quiescence 不进入 handoff。
- `ManagedSpaceLaunchSession` 只在收到同一个来源 lease 对象时 `DetachLease`，detach 后该 session 的释放不再释放 lease。错误引用和重复 detach 会失败。
- 目标 lease 成功进入新的 immutable Host 后才替换当前 Host/window；已经 ready 的目标不会作为未确认回滚关闭。
- 来源 `space.json` 的既有五字段、schema1、writer1 形状不在迁移中改写。未知 registry v3 状态不得自动升级。
- receipt 在 handoff 成功后把来源 lease 标记为已释放；维护操作仍持有实际来源创建对象和文件句柄，直到 finalization 的真实 close 完成。receipt 另列 `SourceHostClosed`。`CloseSourceAsync` 的返回、handoff 已确认或活动计数为零都不能替代该字段；同一次 Host close 重复观察同一任务，不重开或重复释放 owner。关闭不明时保留 App-root maintenance keeper，不退出进程。

## Preview 与缩略图

详情预览和 Inbox/Library 卡缩略图都在同一个 `IMediaOperationCoordinator` 租约内存活。先停止接受新操作，尝试结束旧 presentation，再等待真实 active lease 归零；`Image.Source=null`、页面 Unload 或控件 Dispose 单独都不构成句柄已 join 的证明。

`MediaPreviewControl` 对裸 media-operation lease 和 Library 的 tracked `IPreviewReadLease` 都登记同一 cancellation subscription。关闭停止接收时，取消会投递一个带 generation 的 UI stop；该 stop 经原有资源关闭顺序释放当前 lease，从而让后续 `MediaDrain` 能观察到归零，而不是只收到取消 token。旧 generation 的迟到 stop 不会关闭新画面，释放失败仍保留原 lease 供显式重试。

`MediaPreviewControl` 和 thumbnail loader 使用受控 `FileStream`/`SetSourceAsync`。旧一代图片失败回调不会再停止新一代预览。清理按步骤继续尝试，首个清理失败会保留，但 lease 释放仍是最后的必达步骤。

## 当前状态与边界

同卷迁移的当前源码路径使用正式 `ManagedSpaceMigrationService`、同一 coordinator 的 inventory/copy、v3 registry 发布、SQLite snapshot/path rebind，并在迁移后按原 `SpaceId` 重新解析与取得 target writer。成功 handoff 后仅为本次 receipt 记录 `SourceLeaseReleased`，实际 source 句柄仍归 maintenance 并在 finalization 关闭；最终状态必须验证 registry、journal `Finalized` 和 `writerSessions=0`。

迁移前要求同一 registry 内恰有一个活动 writer：Desktop controller 在首次维护确认前做只读 writer 预检，service 在 seal 前再预检，maintenance `Begin` 在短 registry 事务中做最终 exact 复核。预检读取失败或取消以 typed failure 收口并释放本次 launch admission；确认后才出现的竞争仍由权威 `BeginMaintenance` 拒绝，不伪造 maintenance release 或 journal。

应用层 `ManagedSpaceMigrationRecoveryService` 使用 shared summary、fresh facts、真实 database verification capability 与 Old/New 分支，并由 `AddMediaApplication` 以同一 singleton 注册；Infra 侧提供专用 `AddMediaManagedSpaceRelocationInfrastructure(selectedCoordinator)` 入口，Desktop migration/recovery root 只注册迁移所需后端，不启动普通 Host/worker。Desktop caller 分层消费 summary 与 fresh facts，页面或选择代次变化时撤销旧动作，迟到结果不能恢复旧确认。

真实跨卷发布、崩溃恢复、完整窗口交互与真实用户空间切换仍需单独受控验证；自动化回归、替身和隔离 SQLite 不替代这些结果。迁移依赖源 Host 已关闭且无 writer 的前提，不能把未确认的关闭或维护态释放当作成功。

## 回归入口

- `DesktopManagedSpaceMigrationHostTests`：顺序、未确认 drain、目标失败关闭及 exact lease detach。
- `ManagedSpaceMigrationViewModelTests`：显式命令、审阅结果、typed failure，以及页面分离后迟到结果抑制。
- `MediaOperationCoordinatorTests`：内存 lease 的停止接收、active 操作等待、幂等释放、取消回调首失败保留及 caller cancellation 不提前结束 drain。
- `AppShutdownCoordinatorTests`：drain observation、超时后继续等待真实 join、取消回调首败和 Host 释放门。
- `DesktopCompositionRootTests`：独立 migration service/prompt 注册点和受控 thumbnail loader。
- `DesktopManagedSpaceMigrationRecoveryControllerTests` / `DesktopManagedSpaceMigrationRecoveryHostTests` / `ManagedSpaceMigrationRecoveryViewModelTests`：只读 discovery、source/target exact lease 单次激活、未确认 Host 关闭、summary 展示与迟到结果抑制。
- `ManagedSpaceMigrationServiceTests`、`DesktopManagedSpaceMigrationControllerTests` 与 `DesktopManagedSpaceMigrationLaunchAdmissionReleaseTests`：预检 Ready 后 seal/Begin、额外 writer 与 source-writer 预检、读取失败保留原始 cause、晚到竞争由权威事务拒绝、首次确认前只读预检与 admission 释放。
- `DesktopCommandLineRoutingTests` / `DesktopManagedSpaceMigrationRecoveryPresentationTests`：启动路由、独立 recovery instance key 与 selector-only/App 根边界。

测试定义或 fake 结果只覆盖其实际调用层，不证明产品窗口、Native 句柄或真实 managed namespace。真实窗口、跨卷、Native 文件句柄、完整 UI 与崩溃恢复仍需单独验证。
