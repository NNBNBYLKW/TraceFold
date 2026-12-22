# 软件包预览、受管导入与 Desktop 入口

当前软件预览接缝只回答一个窄问题：给定一个本机 ZIP 或目录，完整、确定地列出其文件和目录事实。
预览本身不复制、解压、启动或执行软件，也不把任意 `.exe`、`.dll`、`.dat` 或图片当作可信内容。
当前已实现并完成预览清单的定向回归，也有纯内存目标树规划器、受管
`TemporaryWork` 暂存、managed import/publish/persistence 和 Desktop 导入对话框源码。
一笔全新隔离 managed Space 的合成 ZIP 已实际完成 staging、物理 publish、SQLite 登记、
关闭后重开与完整 payload/manifest 核对。另有独立 fresh Run 的 Directory 来源完成同一
生产 import/store/publish 链：5 个文件、4 个目录（含空目录）、125 字节导入后，生产 cleanup
service 对同一 ImportId 显式 Keep 一次；关闭重开仍有同一 PackageId、9 项 manifest、
`Declined/AlreadyDeclined`，且源目录内容与空目录不变。真实 picker、桌面导入窗口、产品
Host、真实用户空间和软件启动仍未运行；不能把这些后台接缝结果混为 S1 真实桌面全流程完成。

## 入口与实现

- Application 契约：`apps/media-desktop/src/TraceFold.Media.Application/Software/SoftwarePreviewContracts.cs`
- Infrastructure 实现：`apps/media-desktop/src/TraceFold.Media.Infrastructure/Software/SoftwarePackageInspector.cs`
- ZIP 有界预检适配：`apps/media-desktop/src/TraceFold.Media.Infrastructure/Software/SoftwareZipPreflightAdapter.cs`
- 暂存公共契约：`apps/media-desktop/src/TraceFold.Media.Application/Software/SoftwareStagingContracts.cs`
- 受管暂存实现：`apps/media-desktop/src/TraceFold.Media.Infrastructure/Software/SoftwarePackageStager.cs`
- 活暂存句柄：`apps/media-desktop/src/TraceFold.Media.Infrastructure/Software/SoftwareStagedPackage.cs`
- Launch Plan 契约：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchContracts.cs`
- Launch Plan 纯规划器：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchPlanner.cs`
- Launch Ledger 契约与状态机：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchLedgerContracts.cs`
- Launch Ledger blocker projection：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchLedgerBlockers.cs`
- Launch admission 契约：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchAdmissionContracts.cs`
- Launch admission coordinator：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchAdmissionCoordinator.cs`
- Launch producer 契约与编排：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchProducerContracts.cs`、
  `SoftwareLaunchProducer.cs`
- Launch owned-resource chain：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/SoftwareLaunchOwnedResourceChain.cs`
- Genuine launch-use resources contract：`apps/media-desktop/src/TraceFold.Media.Application/Spaces/SoftwareLaunchUseContracts.cs`
- Windows argv/main producer adapter：`apps/media-desktop/src/TraceFold.Media.Infrastructure/Software/WindowsSoftwareLaunchCommandLine.cs`、
  `WindowsSoftwareLaunchProcessFactory.cs`
- Launch Plan 边界说明：`apps/media-desktop/src/TraceFold.Media.Application/Software/Launch/README.md`
- Library lifecycle ledger guard：`apps/media-desktop/src/TraceFold.Media.Application/LibraryLifecycle/LibraryLifecycleService.cs`
- Desktop 导入交互：`apps/media-desktop/src/TraceFold.Media.Desktop/Pages/SoftwareImportViewModel.cs`
- Desktop 导入对话框：`apps/media-desktop/src/TraceFold.Media.Desktop/Dialogs/SoftwareImportDialog.xaml`
- Desktop 对话框接缝：`apps/media-desktop/src/TraceFold.Media.Desktop/Dialogs/SoftwareImportDialogService.cs`

公开调用接口是
`ISoftwarePackageInspector.InspectAsync(SoftwarePreviewRequest, CancellationToken)`。
当前公开构造是 `new SoftwarePackageInspector()`；它打开只读异步顺序流并直接在流上
计算逐文件 SHA-256。ZIP 成员在同次读取中另算并核对中央目录 CRC32；目录源没有
归档 CRC 契约，因此不执行这段 CRC 循环。测试程序集另有 `internal` 的
`SoftwarePackageInspector(Func<string, Stream> openRead)` 注入接缝，仅用于有界读取、
取消和并发变化测试，不是公开消费者 API。构造函数和 limits 的构造/`Validate()` 不访问
文件系统。Inspector、stager、publisher 和 import service 只在
`AddMediaManagedSpaceInfrastructure` 收到同一真实 managed lease 时注册；legacy/default
Host 不注册这四项，不创建 fake lease 或默认 Software 路径。

## 请求

`SoftwarePreviewRequest` 包含：

- `FullPath`：要观察的完整路径。`Inspector` 要求该路径是 fully qualified；
  它只是观察位置，不是空间授权、写入许可或复制能力。
- `SourceKind`：`ZipArchive` 或 `Directory`，两者不能互换。
- `Limits`：默认有界预算，可在构造后通过 `init` 设置。

每次调用只返回一个完整 preview，或抛出一个稳定错误；不会返回部分文件列表。零成员的
ZIP 或空目录本身是一个合法的完整观察，不等于缺少目录条目或缺少零字节文件。

## 清单结果

`SoftwarePackagePreview` 包含：

- 源类型和完整路径；ZIP 还包含归档文件长度和整包 SHA-256；
- 所有文件的规范化 `/` 相对路径、实际长度和内容 SHA-256；
- 所有实际目录，包括空目录；
- ZIP 文件成员的压缩长度、CRC32 和 DOS 时间戳，以及目录条目的 DOS 时间戳；
- 目录文件成员的 UTC 修改时间；
- `FileCount`、`DirectoryCount` 和合计文件字节；
- `TotalCompressedBytes`（ZIP）；
- 与 ZIP 中央目录顺序和目录枚举顺序无关的 `InventorySha256`。

`Entries` 按 ordinal 路径排序且只读。ZIP 中除尾随 `/` 外的目录路径在结果中不带尾随斜杠。
ZIP 源和目录源不能混用：ZIP 的 `SourceLength`/`SourceSha256` 不适用于目录；目录的
文件 SHA 来自逐文件读取。

`InventorySha256` 是清单身份，不是归档文件 SHA、磁盘目录哈希、签名或安全扫描结论。
当前编码为版本前缀 `tracefold-software-preview-inventory-v1`、源类型、按路径排序的
路径/条目类型/长度/SHA-256，并以 SHA-256 计算。它不是 Space 授权，也不保证非合作写入者
在检查之后停止修改源。

## 路径与包规则

- ZIP 和目录条目必须使用 `/`，拒绝绝对路径、空段、`.`、`..`、反斜杠和盘符。
- 拒绝大小写不敏感或仅差 Unicode 规范化形式的重复路径；碰撞 key 使用 NFC，但返回和
  后续目标树保留实际 Ordinal 拼写。
- ZIP 条目拒绝 ADS/冒号、控制字符、Windows 非法字符、尾随点或空格及保留设备名。
- 成员名、规范化相对路径、深度或压缩预算超限使用 `package_limit`；合法范围内的
  Windows 非法名称/路径形状才使用 `member_path_invalid`。
- ZIP 条目拒绝 Unix symbolic-link 属性及 reparse 属性。
- 目录扫描拒绝源根和任一后代 reparse point；不会跟随链接或 junction。
- ZIP 只在内存中读取中央目录和成员流来计算清单，不把成员解压到磁盘，不提取文件。
- 目录仅以只读方式枚举和哈希，不创建、移动、删除或修复源内容。
- ZIP 成员和目录中普通文件的哈希读取都受单文件与总字节预算约束；元数据扫描之后增长
  的源不能靠路径式“读取到 EOF”越过预算，实际读取量超限应得到 `package_limit`。

可执行文件的扩展名不改变处理路径：所有内容都按不执行的数据字节读取。

## 默认预算

| 限制 | 默认值 | 有效范围 |
| --- | ---: | --- |
| 总条目 | 65,534 | 1–65,534 |
| 目录条目 | 16,384 | 0–65,534 |
| ZIP 文件字节 | 2 GiB | 22–4,294,967,295 |
| ZIP 中央目录字节 | 32 MiB | 46–64 MiB |
| 单成员名称 UTF-8 字节 | 4,096 | 1–65,535 |
| 单相对路径 UTF-8 字节 | 32,767 | 1–32,767 |
| 路径深度 | 64 | 1–128 |
| 单文件字节 | 1 GiB | ≥ 0 |
| 总文件字节 | 4 GiB | ≥ 单文件预算 |
| 压缩比 | 1,000 | ≥ 1 |

`SoftwarePreviewLimits.Validate()` 在构造时不执行 I/O，但显式调用时拒绝以上范围之外的值。

## 错误与取消

错误使用 `SoftwarePreviewException.Code` 中的稳定值：

| Code | 含义 |
| --- | --- |
| `software.preview.invalid_request` | 请求、枚举或路径形状无效 |
| `software.preview.source_missing` | 源不存在 |
| `software.preview.source_unavailable` | 源当前不可访问 |
| `software.preview.source_changed` | 检查期间源长度、时间、归档身份或目录清单变化 |
| `software.preview.package_invalid` | ZIP 结构/中央目录不一致或损坏 |
| `software.preview.package_unsupported` | 不支持的包或文件系统能力 |
| `software.preview.package_limit` | 包、条目、名称、深度、总字节或压缩比超预算 |
| `software.preview.member_path_invalid` | 成员路径、链接/reparse、ADS 或 Windows 名称无效 |
| `software.preview.member_ambiguous` | 大小写冲突或路径层级冲突 |
| `software.preview.entry_corrupt` | 成员内容、长度、CRC 或流读取不一致 |
| `software.preview.unknown` | 未归类的访问/运行时错误 |

预先取消以及检查期间取消应传播 `OperationCanceledException`，不转换成成功结果。
异常发生前已枚举的部分清单不会作为 preview 返回。

## 明确边界

- 受管导入已完成一笔全新隔离 managed Space 的实际物理导入、publish 和 DB registration；
  安装、卸载、启动、沙箱执行和真实用户空间导入仍没有证据。
- 当前有“导入软件包”对话框和 Library 入口源码，可在 preview 中配置零个或多个 launch
  entry；入口只是持久配置，不运行程序。
- legacy 或没有真实 managed service 的 Host 明确显示 Unavailable；共享 import service
  归 Host lifetime 所有，普通 dialog close 不 Dispose 它。
- ZIP 检查不等于解压或病毒/签名扫描；目录检查不等于文件保护或访问控制。
- 源路径和结果只描述本机观察，不构成对用户目录或其他空间的授权。

## Staging 目标清单

当前纯合同位于
`apps/media-desktop/src/TraceFold.Media.Application/Software/SoftwareStagingTargetContracts.cs`。
`SoftwareTargetPayloadPlanner.Create(SoftwarePackagePreview, SoftwarePreviewLimits)` 只做
内存投影，不创建目录、不取得 lease 或路径授权。

目标 payload 遵循以下完整树语义：

- 保留源中每个普通文件的完整相对路径、实际长度和 SHA-256；
- 保留源中的显式目录，包括空目录；
- 为文件和目录加入全部必需但不存在的祖先目录；
- 按 ordinal 路径排序，大小写不敏感去重；
- 两个派生目录若只差大小写却使用不同 ordinal 拼写（包括跨文件的 `A`/`a`，以及显式
  `Assets` 与文件父目录 `assets`），以 `member_ambiguous` 拒绝，不静默改名或合并；
- 条目和目录预算在每次插入前检查；目录预算耗尽时先返回 `package_limit`，不会继续处理
  后续大小写冲突并改成 `member_ambiguous`；
- 只保留这些成员；任何额外成员、缺失成员、文件/目录类型变化或文件内容事实变化都不构成
  完整匹配；
- 对隐式父目录也应用条目、目录、路径、成员名和深度预算；
- ZIP 的压缩长度、CRC 与 DOS 时间不进入 target payload；目录时间也不参与完整匹配。

ZIP preview 的显式空目录与 folder preview 的实体目录不同。当前混合样本的 ZIP 是
`5 entries / 4 files / 1 explicit directory`；投影后会加入 `assets` 和
`nested`/`nested/deeper`，得到 `8 entries / 4 files / 4 directories`。相同内容的 folder
preview 已经是 `8/4/4`。`SoftwareSourceIdentity.InventorySha256` 保留原始 ZIP/folder
preview 身份，而 `SoftwareTargetPayload.PayloadSha256` 是 source-neutral 的版本化目标树
摘要；两者不能互相比拟。

`SoftwareTargetPayload.MatchesCompleteDirectory(SoftwarePackagePreview)` 要求目标是
Directory preview，并逐项比较路径、类型、长度和 SHA；额外或缺失的显式/隐式目录与文件均
返回 `false`。源身份和 target payload 摘要只描述清单，不是 lease、路径所有权、写入许可
或复制完成证明。

## 受管暂存

公开入口是
`ISoftwarePackageStager.StageManagedAsync(IRootClaimLease, SoftwarePackagePreview, SoftwarePreviewLimits, CancellationToken)`。
具体实现是 `new SoftwarePackageStager()`，可选注入 inspector/probe 仅用于受控组件测试；
managed Host 的 Infrastructure DI 会注册该接口，legacy/default Host 不注册。调用者传入的必须是同一 live managed lease，并且该 lease 同时实现
`IManagedSpaceOperations`；路径、`SpaceContext` 或 preview 本身都不是写授权。

另有一个带 pre-copy callback 的 overload：
`StageManagedAsync(..., Func<SoftwareStagingAssociation, CancellationToken, ValueTask> beforeCopyAsync, CancellationToken)`。
callback 只在 operation 与空 `payload` 的真实身份建立后、创建任何软件子目录或复制文件前
调用。`SoftwareStagingAssociation` 包含 operation ID/root、payload identity/path，以及
已重观察的 source/target payload；它是本次运行的观察快照，不是 lease、写入 grant 或
持久化成功证明，callback 返回也不自行证明数据库 durable。callback 抛错或取消时不进入
目录创建/文件复制，按普通 staging 失败路径精确清理已创建的空 payload；源内容不改，外层
operation leaf 依既有规则保留。不带 callback 的 overload 行为保持不变。

暂存遵守以下顺序和边界：

1. 重新观察源并逐项比较 source identity，再从 fresh preview 建立目标 payload。
2. 在 mint 前按物理身份检查 directory 源树与 `<DataRoot>/work` 是否相同或存在祖先/后代
   重叠；源包含真实 work parent 或候选暂存树时以 `source_overlap` 拒绝，不先创建 work
   leaf。ZIP 的可复制源范围是其文件本体，不因其父目录同时包含 `work` 而扩大成整个父树；
   父链仍持有并在复制期间做 reparse/身份保护。
3. 仅在该 live lease 上调用 `CreateOwnedWorkRootAsync(TemporaryWork)`。返回 operation 必须
   有非空 ID、正确 purpose、已验证祖先，并且 exact leaf 是
   `<DataRoot>/work/.tracefold-work-{operationId:N}` 的直接子目录。
4. operation 根必须为空；目标只有受跟踪的 `payload` 子目录。目录源按目标清单逐文件
   `CreateNew` 复制；ZIP 使用同一有界预检，逐成员解压并核对长度、SHA-256 和 CRC32。
   文件和目录的相对路径保留实际 Ordinal 拼写，只把平台分隔符规范为 `/`。NFD 与 NFC
   仅作为大小写不敏感碰撞 key 的规范化形式；若两个实际成员只差 Unicode 规范化或大小写，
   必须明确拒绝，不静默选择、改名或把依赖文件名改写成另一种 Unicode 形式。
5. 复制前后重观察源，复制后完整枚举并比较目标树；不采样额外、缺失、类型、长度或 SHA
   差异。源文件只读，不在源内创建、移动、删除或修复内容。
6. 成功返回 `ISoftwareStagedPackage`。operation、root guard 和 payload guard 在返回后继续
   存活；`OperationRoot` 与 `PayloadIdentity` 在句柄有效期内做现场身份核对。调用者必须
   显式 `DisposeAsync()`/`Dispose()` 结束句柄。关闭时再次核对完整目标，只删除该句柄实际
   创建并验证过的文件/目录，保留外层 operation leaf，不递归清扫父目录。

`SoftwareStagingException` 提供 `Code`、`Phase`、operation/root/payload 路径、
`KnownOwnedPaths`、`CleanupFailures`、`ChildrenCleaned`、`OperationReleased` 和
`RetainedOperation`。遇到非预期外部成员、身份变化或 release 结果未知时，不得凭路径重试
或按名称删除；应保留原句柄和现场。稳定错误码为：

若 owned payload 清理只删除了一部分文件/目录，`RetainedOperation` 必须仍是原
`ISoftwareStagedPackage`，而不是只持有下层 operation 的新对象。调用者可在关闭具体外部
占用后对同一句柄重试：已确认由该句柄删除的项允许缺失，剩余项仍按原物理身份、内容和
reparse 边界核对；未知或新增成员继续 fail closed，不能退化为按名称递归删除。

复制流关闭先于身份 guard 与 operation 释放。若 body 已失败、随后流/archive 关闭也失败，
原 body 异常仍是 `InnerException`；关闭错误通过 body 的
`Data["software.staging.close_failures"]` 和外层 `CleanupFailures` 同时保留。普通首次关闭
成功才记为 ack；一旦关闭失败，只有同一 pending-close 对象通过独立 `isClosed` 验证才能解除
Unknown。没有验证器的 ZIP entry/archive 或失败的身份 handle 保持 Unknown，相关 operation
不得提前释放。ZIP closer 按 entry/output、archive、input 的依赖次序推进；子流仍 Unknown
时不提前关闭其 archive/input 父链，也不继续 owned 删除。

| Code | 含义 |
| --- | --- |
| `software.staging.invalid_request` | 请求形状无效 |
| `software.staging.lease_required` | 调用 lease 不提供 managed operations |
| `software.staging.context_mismatch` | work parent/operation/root 身份或形状不符 |
| `software.staging.source_overlap` | 源与 managed work parent 或 operation 物理重叠 |
| `software.staging.destination_busy` | operation 根有非受跟踪内容 |
| `software.staging.source_changed` | 源在观察、复制或完成前发生变化 |
| `software.staging.copy_failed` | 复制、解压、长度、CRC/SHA 或底层 I/O 失败 |
| `software.staging.target_mismatch` | 完整目标树不匹配 |
| `software.staging.cleanup_failed` | 关闭时验证或精确 owned 清理失败 |

暂存自身只产生受管工作区内的临时 payload。后续 managed import 编排把同一 staged handle
交给 publisher、在 move 后校验并调用持久化 commit；Desktop 对话框只消费这些真实接口。
不执行程序，也不把 `LibraryIncoming`、Backup destination 或 Restore staging 当软件包发布入口。

同一 Infrastructure 程序集内的后续 publication consumer 可使用
`internal RunWithOperationAsync` 在暂存 handle 的关闭 gate 内借用同一个 live
`IManagedSpaceOperation`。callback 与 handle cleanup 互斥，回调结束才释放 gate；operation
ID/root DTO 仍不是可跨对象重建的 grant，当前也没有 payload move、正式登记或 final-path
发布能力。

`SoftwareStagedPackage` 显式实现 `ISoftwarePublicationCloseAcknowledgement`：只有 children、
root guard 与 operation 都已确认收口后才返回 `true`。首次关闭失败或 Unknown 时保持 `false`，
后续 publication use 必须对同一 staged 对象显式重试 cleanup，再重试 publication close；
不能以第二次 `Dispose` 的空返回或已设 disposed 标志代替 Ack。

## Desktop 导入对话框

Library 页面的“导入软件包”入口只在当前 Host 注册了真实
`ISoftwarePackageImportService` 和 `ISoftwarePackageInspector` 时打开对话框；legacy 或
未配置的 Host 显示明确 Unavailable，不创建默认路径或 fake lease。

对话框从发起它的同一 Host 组合根取得既有 `DesktopSpaceIdentityPresentation`，在选源前
和整个预览/确认期间固定显示该 Host 绑定的空间名及完整 `SpaceId`。空间名最多两行并从
悬停提示和 UIA 暴露完整值；完整 ID 可换行和选择复制，并通过 UIA 暴露。身份区位于
预览滚动内容之外，窄窗中的正文和底部操作仍可到达。不能改用窗口标题、进程、cwd、
默认空间、目录设置或选中文件路径重新推断身份。空间短 ID 只作提示，尾 8 位相同仍须
以完整 ID 区分。

更换来源时，界面先核对选中的 ZIP 或文件夹，原草稿仍在。取消选择会保留原来的显示名、文件树和启动入口（包括候选筛选、参数及工作目录）。如果新来源核对失败，状态区给出错误，下面仍显示原来的来源。此时不能直接提交，请重新选源，或点“继续使用原草稿”回到原包。

原名称已编辑或已添加启动入口时，成功核对另一来源后，先比对状态区的新路径和下方原路径，再选“继续使用原草稿”或“改用新来源”。后者会替换显示名、文件树和候选清单，清空旧启动入口。两种选择都不会登记、执行软件或清理来源。请在提交前再次核对固定显示的导入目标空间及完整 ID。

对话框先让用户选择一个 ZIP 或完整文件夹。Preview 冻结在当前交互中，显示来源类型、路径、
文件和目录数量、文件字节及按路径排序的完整 inventory。Display name 可编辑。启动入口默认
为零个。每行可查找当前 preview 内存文件清单的候选；查找以完整 raw relative path 为文本，
按 ordinal 不区分大小写做字面子串匹配，输入不作 Trim 或通配展开，空输入恢复当前范围。候选
默认只聚焦普通 `.exe` 文件（与 `SoftwareLaunchPlanner` 使用同一扩展比较，`.EXE` 可命中，
目录和 `.exe.bak` 不可），也可显式切换为全部文件以保留原有清单兼容登记。列表不自动选择
首个匹配；用户必须显式选用当前可见候选后，才把它写成该行的 raw relative file。查找、清空、
切换范围或临时候选高亮不改变真实选择、参数/工作目录草稿或 `ImportOperationId`；已选文件被
当前筛选或范围隐藏时仍保持原值，不自动清空、不暗换同名文件。非 `.exe` 文件仍可显式登记，
但界面明确说明当前软件启动器不能启动它，且不宣称已验证可运行；`.exe` 也只确认扩展名受当前
启动规划识别，不验证实际可运行性。工作目录为空或必须是 preview 中的确切目录，arguments 按
每行一个字符串组成有序数组；不会自动选择或执行任何入口。

对话框根元素不使用固定 `560` 像素下限，并由当前 `XamlRoot` 计算有限的最大宽高。长
operation ID 留在可压缩的文本列，最多两行并省略显示；取消和导入按钮位于滚动内容外的独立
footer，不能被长文本推出可达区域。

确认时生成并冻结本次 `ImportOperationId`、preview、display name 和有序入口配置。输入或
source 的 generation 在 preview、query 和提交边界复查；A→B→A 不能发布迟到快照。
重试与 Unknown 查询复用同一 Import ID。`CommitKnowledge.Unknown`、恢复中 ledger 或
`Committed + cleanupUnknown` 都不 mint 新 ID、不重新导入、不删除 source/target；用户只能
查询同一操作并保留同一 Host service/retained owner。共享 import service 不归 dialog 所有，
对话框关闭只取消并等待本次任务结束，不调用其 `DisposeAsync`；Host 关闭时才由 root provider
释放该 service。

取消后的异步关闭只允许一个已请求的 `Hide`。`ShowEditorAsync` 在开始时捕获当前 UI 队列；
取消回调及已排队的关闭回调都会在对象访问前检查对话框 `Closed` 状态和 Host
`ApplicationStopping` token，Host 已停止后不再调用已销毁的 `ContentDialog.Hide()`。正常取消
仍可结束对话框；若一次 `Hide` 被 `Closing` 事件 veto，下一次真实关闭可以重新请求，不会永久
锁死或自动循环重递。

只有 `State == Committed`、package 非空、PackageId 与 base AssetId 一致并且 published
binding 存在的 receipt 才按已登记处理；`Committed` 搭配清理未确认时仍刷新 Library，但保留
cleanup warning 和原 owner 引用，不显示“已清源”或“可启动”。成功的 Library refresh 只复用
当前 query 并刷新一次；refresh 自身失败不抹掉已确认登记或 cleanup warning。Source 清理在此实现中
没有执行入口，默认保留。

## 验证与边界

自动测试按层覆盖：

- Application contract tests：目录/ZIP inspector、软件导入 intent 与 service 调用次序、失确认与取消、内存 store/stager/publisher/lease 以及 Library projection。
- Infrastructure inspector 与 stager tests：目录/ZIP 清单、规范化相对路径、NFC/NFD 与大小写碰撞、节点树和 staged publication 的安全与预算。
- Software Launch Plan、ledger 与 admission tests：配置/导入指纹、`Starting -> CreatedSuspended -> Running` 严格顺序、`Unknown`/`Exited`/`NotStarted` 的 typed evidence、transition receipt 恢复校验、blocker 与 admission 门。
- Desktop view-model 与对话框测试：真实 raw 路径查找与大小写、默认无选中、显式选择与筛选保留、草稿和 ImportId 隔离、旧 preview 迟到拒绝、可访问入口和原启动门禁。
- 隔离 managed Space 的合成导入测试：staging、physical publish、SQLite commit、关闭后重开、软件资产与 manifest、零或既定 launch entry 以及 payload 文件核对。

这些层使用 fake 或隔离合成样例，不构成真实 Windows picker、真实产品窗口、软件执行、生产用户数据库或发布验收。`VerifyOnly` / `PrepareOnly` 可创建独立启动器工具进程，但不启动业务窗口；实际运行仍须按[测试与验证](testing.md)与[工作区布局](workspace-layout.md)准备独立输入和全新结果叶。

### Source-cleanup decision UI source

成功导入后的 source-cleanup 选择只从当前成功 receipt callback 进入：`SoftwareImportDialogResult` 必须为 Committed、非 CleanupPending、没有 Failure 或 RetainedResource；随后用 `Receipt.ImportOperationId` 读取 cleanup observation，并逐项核对 ImportOperationId、PackageId、intent ImportOperationId/ProposedPackageId/fingerprint 与 published binding。只有 Confirmed、Directory、Eligible 且当前状态为 Kept 的完整匹配才构造 `SoftwareSourceCleanupTarget`。NotCommitted、ZIP、unconfirmed、missing/incomplete receipt、AlreadyDeclined、其他 Ineligible、Unknown 或错绑结果均 NotPresented；缺少 cleanup port 时返回 Unavailable。当前成功 callback 不需要新的 Application/Infrastructure C# API，也不提供从任意 Library card 按 asset 反查 import 的入口。Library 的成功回调把 availability 探测纳入独立 cleanup fault 域；该探测异常不会把已 Committed 的 import 改写为 importFailed。

对话框展示历史 source provenance、managed publication 资料和当前 decision；`Kept` 只表示本次关闭未持久化决定，不是“从未询问过”的证据。默认关闭不调用 service；`KeepSourceCommand` 只提交一次同 binding/current-state CAS，成功后当前 observation 变为 Declined，AlreadyDeclined 不再提示。`WasKeepSubmitted`、`WasDeclined`、`WasCancelled` 和 `WasClosed` 同时约束 CanExecute 与 command handler，因此直接 `Execute`/`ExecuteAsync` 不能绕过 UI 状态追加 CAS。CAS 失败只对同一 ImportId 读回；读到精确 Declined 才把 attempt 收口为 Declined，瞬时 Kept、错绑或读失败保持 Unknown，以稳定 `KeepAttempts`/`FailureHolders` 保留 typed primary、cleanup failure 和 retained resource。`RunSessionAsync` 在正常返回、取消和 Show 异常的统一 finally 中把本次 session 标记为 closed；`CanClose` 不因 pending Keep 或 readback 而被禁用，因此关闭可立即返回 Pending，而不等待或取消已发出的 CAS。

未提交的 close/cancel 只改变 UI，零 decision write、零 cleanup/Host dispose；explicit Keep 已发出后的 close 不保证取消底层 CAS 或逆转回执，返回 Pending 并由长期 consumer 保留同一 ImportId/binding 的 late Declined/Unknown。所有路径都不回滚或改写已成功 import，不重新导入，不提供 Recycle/Delete 按钮、SourceFullPath 删除能力、filesystem 探测或永久删除 fallback。

这些 source/fake 测试只证明内存 cleanup decision、fake ports 和静态 show seam；未构造真实 Dialog/产品 Window、SQL/EF、filesystem、Recycle、Host/Root 或软件 Native，也不能作为场景、完整 S1 或发布验收。
## Launch Plan（只读规划）

Launch Plan 的公开读取接口是
`ISoftwareLaunchCatalogReader.ReadAsync(packageId, mediaAssetId, CancellationToken)`；它返回当前
已登记软件包的只读 catalog snapshot 或 `null`，不获取文件系统/Root 权限。纯规划入口是
`SoftwareLaunchPlanner.Create(snapshot, request, limits?)`。请求必须显式提供 `PackageId`、
`MediaAssetId`、已观察的 metadata/lifecycle 版本和 launch ordinal；不存在“默认第一个入口”。

规划器要求 `PackageId` 与 `MediaAssetId` 是同一个稳定 AssetId，payload 路径中的 publication
GUID 必须等于 snapshot `PublicationId`，snapshot 为 Active 且 metadata/lifecycle 版本匹配。
规划器还会按完整 manifest 顺序重算 payload SHA，snapshot 中的 payload SHA 必须与其一致。
空 launch 配置得到 `NoLaunchConfig`，不存在的 ordinal 得到 `LaunchOrdinalOutOfRange`；启动项必须
精确引用完整 manifest 中的普通 `.exe` 文件，缺失、目录或非 `.exe` 分别得到 typed
`EntryNotFound`、`EntryNotExecutable` 或 `Unsupported`。

完整 manifest 保持 ordinal 排序和原始相对路径拼写；NFC 只用于碰撞拒绝，不替换展示路径。
文件的所有隐含父目录必须显式存在，file 不能充当大小写不敏感的目录节点。空 working directory
映射到 payload root；其他 working directory 必须精确引用 manifest 目录。arguments 在 catalog
和 plan 中各做独立复制并按 order/字符预算校验。manifest 与 launch/arguments 集合进入 DTO 时
只物化 hard upper limit + 1 个元素；超过上限得到 `BudgetExceeded`，不会无界枚举调用方
enumerable。规划器传入的更低 limit 仍会在物化后的业务校验阶段生效。manifest 中的 `null`
元素得到 `InvalidManifest`，不会暴露空引用异常。

`SoftwareLaunchPlan` 只含 Software-root-relative payload、executable、working-directory 路径，
PackageId/AssetId、metadata/lifecycle 版本、import/publication 身份、intent/payload 哈希、所选
executable 的直接 length/SHA 和完整 manifest。它不包含 live root、访问权或启动授权；不检查
磁盘上的当前文件身份，也不启动进程。`SoftwareLaunchPlan` 测试仅使用纯 DTO、BCL 字符串/路径、哈希和有限 enumerable，覆盖配置/清单验证、预算与规划结果契约；它不证明真实 launch/use、持久运行态、Root 授权或软件执行。

`ISoftwareLaunchChoiceReader` 是启动项列表的只读展示投影：接收显式 AssetId、
expected metadata/lifecycle 版本，按同一 asset 身份读取一次 catalog，再对每个 ordinal 调用现有
`SoftwareLaunchPlanner.Create` 完成 identity/active/版本/manifest/path/连续 ordinal/可执行文件/
working directory/预算等同一套严格验证，不排序或重编号。无启动项时仍先执行 Planner 的全部
前置验证，只在得到 `NoLaunchConfig` 时返回空列表；其他 typed failure 原样传播。
`SafeLabel` 只取已验证 relative file 的 basename，移除 control/format/surrogate/unassigned 及
行/段分隔符，最多保留 `160` 个 Rune，空结果回退为 `Entry N`。它只用于显示，不参与身份、选择或
启动参数；不同条目可有相同 basename，选择始终使用存储 ordinal。资料栏和启动记录对用户
统一显示 1-based 序号：存储/协议的 `0` 显示为“启动项 1”，`1` 显示为“启动项 2”。

资料栏的已登记启动入口列表提供独立的“核对所选启动入口”按钮
（`LibrarySoftwareLaunchReviewSelectedButton`）。只有活动软件包保持稳定单选、当前资料栏
快照已绑定同一 `AssetId/PackageId/MediaAssetId`、`MetadataVersion` 与 `LifecycleVersion`，
且用户明确选中一行并再次点击该按钮时，才经真实 `ISoftwareLaunchChoiceReader` 重新读取并
按唯一原始 `Ordinal` 核对；随后以原三身份、ordinal 和现有 `SafeLabel` 调用
`ShowEntryReviewAsync`，状态区只显示 1-based 编号与 `SafeLabel`。核对不会自动启动；对话框
只列这一枚精确可选项且初始仍不选中，仍需用户显式选择并触发原启动门禁。刷新、换行、换包、
关闭页面以及迟到或失配结果都会撤销旧行选择，且不会回退到默认或其它入口。原“启动软件”
仍独立打开完整选项列表并保持默认不选，不复用资料栏的核对状态。

两条启动入口打开的同一确认面都带有 `SoftwareLaunchIdentity` 只读身份卡，数据在打开时由
当前 Host 的 `DesktopSpaceIdentityPresentation` 和本次所选正式库行冻结为
`SoftwareLaunchPresentationSnapshot`：显示当前空间名与完整 `SpaceId`；旧版工作区/未分配
如实显示对应文字，不伪造 Guid。卡内同时分别显示软件包的用户显示名和实际登记文件名，避免
同显示名软件包混淆；两者只来自正式库公开行字段，不使用绝对路径、参数或私有配置。`SoftwareLaunchSelectedEntry`
初始为本地化“尚未选择启动入口”，只有用户在当前列表中显式选择有效项后才显示原 1-based
编号与 `SafeLabel`；刷新会清空选项和该选择并重新读取。目标/包标识、资料版本或生命周期版本
与冻结快照不一致，或当前 Host 没有空间身份时，在打开对话框或加载选项前拒绝，不保留可启动
的旧选择。此快照只用于人机核对，不能替代 `SoftwareLaunchTarget`、`Ordinal` 或启动服务的
权限校验，也不改变启动、授权、选项读取或清理权限。身份卡固定在正文滚动区之外、按钮位于
底部独立 footer，长标识可换行选择；中英文 UIA 名称与控件 ID 同步，首次焦点和默认不选行为
保持不变。

正式资料栏选中一个已登记软件包后，会通过独立的只读
`ISoftwareLaunchHistoryPagedReader.ReadPageAsync(..., SoftwareLaunchHistoryCursor? after, ct)`
以 `after = null` 读取第一页最近记录；同一生产 store 也保留
`ISoftwareLaunchHistoryReader.ReadRecentAsync(packageId, mediaAssetId, maximumRecords, ct)`
作为未提供分页能力时的兼容回退。生产 store 另实现独立
`ISoftwareLaunchHistoryOrdinalPagedReader.ReadOrdinalPageAsync(...)`；资料栏仅在调用者
提供该能力时按所选入口筛选历史。资料栏仍可选择当前快照中的一个入口用于只读核对；
older provider 不声称支持入口历史筛选，也不会把未筛结果当作已筛。入口范围使用存储 0-based
ordinal、同一 package/media asset 身份和 1-based 显示序号；两个 basename 相同的入口
不会按名称合并。ordinal 条件在 SQL 排序、lookahead 和 `LIMIT` 之前执行。
生产 store 另实现可选的 `ISoftwareLaunchHistoryStatusPagedReader`：
`ReadStatusPageAsync(...)` 与 `ReadOrdinalStatusPageAsync(...)` 在分页前按持久账本的
确切历史状态过滤。资料栏默认“全部状态”，也可显式选择一个现有真实状态
（`Starting`、`CreatedSuspended`、`Running`、`Unknown`、`Exited`、`NotStarted`）后
应用；状态范围与整包或所选启动入口取交集。只改变下拉选择不会启动读取；只有显式
应用才使用该状态。切换入口或回整包保留已应用状态，清除状态保留当前入口；刷新按
当前组合重新取得第一页，换包、离开资料栏或清空目录才把入口与状态两维同时复位。
状态在 SQL 的 `WHERE` 中先于游标、排序、lookahead 和 `LIMIT`，不会先把不匹配行截断
再在内存里筛选；不支持的旧 reader 不显示状态筛选，也不把未过滤结果当“已筛好”。
`Unknown` 是单独的历史状态，不等于 `NotStarted`；`Running` 也只表示最后持久状态，
不查询进程、不判断当前存活，更不会启动软件或改写历史。
查询要求 `PackageId == MediaAssetId == 当前选中 AssetId`，只从当前 Host 的
`software_launch_operations` 投影 `LaunchId`、launch ordinal、最后持久状态、修订和
UTC 时间；返回按 `UpdatedAtUtc` 倒序、再按真实存储 `launch_id` TEXT 的 BINARY 倒序的
稳定顺序。资料栏每页显示 20 条，可通过“加载更早的启动记录”继续；游标携带上一页末项
的实际 UTC instant、逻辑 `LaunchId` 和真实存储 TEXT 键，因此同一时刻的大小写变体与
完全相同 tick 的并列项不会被规范化 GUID 静默跳过或重复。顶部“刷新启动记录”重新取得
第一页并重置游标；同一范围加载下一页失败保留原行和原游标，可再次加载。切换整包与入口
范围会立即清空旧范围行、`HasMore` 和已加载态，新页成功、阻塞或失败都不会把旧范围行
显示在新范围名下；失败范围可从空态重试。参数、工作目录、payload/executable 路径、
进程 ID 和 Job 引用不进入投影。
真实 SQLite 以合法枚举值的小写持久文本匹配状态；未定义的枚举输入在查询前拒绝。
状态、原始大小写 TEXT 次键和同 tick 游标在真实账本上的判别包括：目标状态只出现在未过滤
首屏之外、同一状态超过 20 条、入口与状态交集、跨包同名隔离以及损坏时间行报错而非
被当作正常记录显示；后续游标页也会到达并拒绝无法解析时间的 NULL 排序行，不会静默
把它们当成末页。无筛选命中与读取失败分别呈现；同一范围显式刷新或加载失败后
保留可重试状态，状态错误不能被标成空结果。
`Running` 等状态是历史最后记录，不是当前进程存活判断。查询在 SQLite 内以实际 UTC
ticks 与真实 `launch_id` TEXT 稳定排序，再用时刻/原始 TEXT 游标和
`LIMIT 请求数+1` 做 lookahead；
启动记录超过 2,048 条时仍直接取得请求页，不先物化大候选集。选择、页面寿命、刷新或
查询代次变化后不发布迟到结果；空记录、读取失败和宿主未提供 reader 分别显示，且任何
历史读取失败都不阻断软件清单和普通详情。

同一软件资料栏还提供显式的“查看导入记录”。入口只取得已加载 catalog snapshot 的
`ImportOperationId`，再通过当前 Host 的
`IRecentSoftwareImportLookupService.ReadByOperationIdAsync` 做一次精确点查；不枚举
最近 20 条、不按登记名或来源目录猜测。只有返回行的 operation ID、package ID、
当前 active Software asset ID、`Committed/Confirmed` 结果和完整无坏值状态全部与
snapshot 一致时才显示来源类型、提交确认状态、操作 ID、已有源清理决定以及创建的
UTC 时间。ZIP 的未决清理显示为“不适用”，目录的 `Kept` 明确表示没有记录主动保留
决定而不是用户操作；`Declined` 才表示持久记录了保留决定。记录不包含 intent JSON、
源/工作路径、参数、错误文本或文件系统探测，也不提供清理、重试或启动能力。
换包、换空间、离页或 catalog 代次变化后旧读取不发布；读取取消只结束本次读取并
恢复可重试状态，不清掉新请求的 loading/结果。

受支持的桌面 Host 在共用 infrastructure core 中把该纯读 catalog 注册为
`ISoftwareLaunchCatalogReader` singleton。Legacy 与 managed Host 都可读取已提交登记的
只读投影；ChoiceReader、启动执行、软件包导入和 managed Root 能力仍只在受支持的 managed
分支注册。Legacy 因此能查看已登记清单，但没有新增启动或导入权限。ChoiceReader 的结果不是
启动授权或真实 UI 验收。

软件包的 committed manifest、隐含父目录和已登记 launch entry 在同一个持久数据库事务中发布；D1 的仅元数据备份及新空间恢复会随数据库保留这些行。隔离回归在恢复后的新 managed Space 用生产 `EfSoftwareLaunchCatalogReader` 重读相同 PackageId/AssetId、Directory/ZIP 清单和启动入口，不执行软件，也不构成真实 GUI 恢复验收。

`SoftwareLaunchChoiceReaderTests` 覆盖 App Reader、现有 Planner 与内存 fake catalog/typed validation；它不证明实际 DI、EF、Root、文件系统、Host、SQL、Native 或 UI。

### Launch ledger

Launch ledger 的模型位于同一 Application `Software/Launch` 域：intent 使用独立 `LaunchId`，
同时绑定稳定 PackageId/AssetId、显式 launch ordinal、metadata/lifecycle 版本、完整
config fingerprint、原始 import fingerprint、payload/executable 相对路径与文件身份。
config fingerprint 是包含 ID/版本、ordinal、payload/executable、ordered arguments 和
working directory 的版本化完整配置摘要；import fingerprint 只保留原导入历史，不能单独代表
一次 launch config。`LaunchId` 不由 ImportId、PublicationId 或 PackageId 推导，也不替代这些身份。

`ISoftwareLaunchLedgerStore` 是未来受信启动编排器的薄持久化接口。合同要求 `RecordStartingAsync`
在 OS 创建进程前 durable 返回；同一 `LaunchId` 加完全相同 intent 幂等，不同 intent 是 typed
conflict；相同 transition ID 也须按相同 transition payload 幂等。当前 Application 测试只验证纯
DTO/value 与状态机输入，不包含 concrete store；这些持久化、事务和 Unknown 查询收敛要求仍须由
真实 persistence 实现与 SQL 测试验证。

`SoftwareLaunchLedgerStateMachine` 要求 `Starting -> CreatedSuspended -> Running`，允许
`Starting|CreatedSuspended|Running -> Unknown`、
`Starting|CreatedSuspended|Running|Unknown -> Exited` 和 `Starting -> NotStarted`；不存在绕过
CreatedSuspended 的 Starting→Running。Starting、CreatedSuspended、Running、Unknown 均为
nonterminal；Exited 必须携带受信 controlled process-tree exit evidence，Root PID 退出、Host
close 或 handle Dispose 不能构造该证据；NotStarted 只在已有明确 no-process-created 证据时使用。
两种 terminal evidence 都必须携带且匹配当前 LaunchId 与 ConfigFingerprint；跨 launch 或跨
binding 的 evidence 在 transition 与 persisted record 校验中均拒绝。PID、creation time 和 job
reference 只是历史 metadata，不是 handle、liveness、reuse 或 authority。revision、timestamp、
transition ID、LaunchId 与终态均有纯策略守卫。

`ValidateTransitionReceipt` 以原始 transition 为基准校验恢复或返回的 durable receipt：
ExpectedRevision 加一后的 revision、完整 intent、目标状态、记录时间、LaunchId、transition ID
以及 CreatedSuspended/Running/Unknown/Exited/NotStarted 各自的 typed metadata/evidence 必须
一致。producer 对 append 抛错先按同一 transition/LaunchId 查询；只有查询或同 transition 幂等
重试得到完整匹配的 durable receipt 才能继续对应状态转换，否则保留 commit Unknown，不得用旧
revision 另写 Unknown 或把错误回执当成功。

`SoftwareLaunchLedgerBlockerProjector` 将完整读取到的 Starting/Running/Unknown 行投影为完成
blocker；不完整、不可读或无效 observation 投影为 Unknown，同样阻止正常 completion。按 Asset
过滤时必须同时提供相等且非空的 PackageId/MediaAssetId。该 projector 不是 process/root/lease
或 Host-close grant。它可用于 normal close、startup recovery 和 Library lifecycle 的窄读取接缝；
本切片没有注册 store、launcher、global lifecycle enum 或 UI 操作。

`ISoftwareLaunchAdmissionGate` 在进程内将新的 launch attempt 与维护/关闭 seal 串行化，并用
同一 ledger reader 复核非 terminal rows。`BeginAttempt` 返回的 startup admission lease 由未来
受信 launch 路径持有到 durable Starting 和 actual startup/observer registration；durable
Running/Unknown 且有独立 process/session owner 后由其接管，lease 可以释放。lease release 不是
process exit acknowledgement，也不释放未来 root/process owner。maintenance 只 join startup，不等待
长期运行软件退出；随后以 ledger nonterminal rows 阻止 operation，并仅在完整空 observation 后
返回 maintenance lease。

maintenance lease 持有期间，shutdown 调用抛出 typed `SoftwareLaunchAdmissionException`，code 为
`AlreadySealed`；它不设置 permanent seal。Desktop caller 将这一结果转换为 `false`，且不得释放
Host/root 或其他资源。精确 maintenance lease 退出后，该未被接受的 shutdown 允许新的 attempt；
之后同一 coordinator 可重新执行正式 shutdown，并在 Ready 后完成。没有 maintenance 冲突而真正被
接受的 shutdown（包括预先取消路径）才永久封住 admission；Blocked/Unknown 或非 Ready 同样不得
重新开放。Desktop 的 shutdown 入口会在 admission 检查前先永久停止共享 UI 写入并封住音频
transport；因此 maintenance 冲突只延后 Host/root 与后续资源释放，不重新开放已封的 UI/transport。
lease release 不是 process exit acknowledgement，Unknown 不会被提升为 Exited。该 gate
不杀死进程，且只有真实 launch/maintenance callers 绑定同一实例后才形成运行时保护。

Migration maintenance 与 launch admission 按 root 绑定到拥有该 maintenance lease 的同一
coordinator。source-host handoff 只释放 source 的精确 pending coordinator，不会连带释放之后的
target coordinator。Migration admission 仅在成功结果、明确的 preflight/ValidateRequest
not-started，或 typed `ManagedSpaceMigrationServiceException` 同时具有零 cleanup failures 且
MaintenanceReleased/JournalFinalized 已确认时释放；Unknown、取消、SealAdmission 失败或 cleanup
不确定都会保留 lease 与 IsRunning，不允许以 Host/root 释放冒充完成。该规则是 source/static
consumer contract。同一 MigrationRoot 具有 object-interleaving guard：首个 Relocate 仍为
Unknown/active 时，第二次 Relocate 会在 prompt/service 前被原子拒绝。真实 migration Host、
process 和 durability 仍未验证。

`LibraryLifecycleService` 的构造末参可选接收 `ISoftwareLaunchLedgerReader`。普通 media 不读取
ledger；Software asset 在已有 capability/Unsupported 策略通过后，用相同的 asset identity 查询
非 terminal launch，并在 Preview 与 Commit 前分别投影 blocker。reader 缺失、observation
不完整/无效导致 `software_launch_unknown` 时为 Pending；Starting/Running/Unknown（包括旧版本）
为 Blocked 并携带实际 LaunchId；非取消读取异常转换为同一 `software_launch_unknown` typed
failure 且保留原 primary，不能降级为空结果。Clear 只表示该次读取完成，不会形成 reservation：
异步读取后还须复查同一 scope、binding 与 state，未来生产 store 仍须在最终 mutation
transaction/CAS 内重复 ledger guard。已记录的 operation acknowledgement 按键值幂等返回，不新增
ledger transition。

此前 strict CreatedSuspended 变更前的 D12 版 ledger/blocker/admission tests 曾实际
`41/41` cases、`35` methods 通过；它不追溯证明当前 source。当前加入 CreatedSuspended 严格路径
和 transition receipt 恢复校验后，定义为 `38` Fact 加两个 Theory（`10` 行，共 `48` cases /
`40` methods）；该定义已随选定的 ProducerTests + LedgerStateMachineTests App/fake 目标运行
完成，具体覆盖 Starting→CreatedSuspended 严格顺序、Running 不得代替 CreatedSuspended、四类
transition receipt 的 intent/revision/time/typed metadata/evidence 绑定，以及 blocker/admission
既有边界。
测试只使用纯 DTO/value、revision 状态机、evidence 值、observation-only reader fake、有限异步
join 和 blocker projection，不连接 SQLite、Host、窗口、文件系统、Root 或进程；不证明真实启动
控制、normal-close 收口或 persisted idempotency。Library lifecycle 的 ledger guard 另有 `15`
cases / `10` methods
内存定义，尚未运行；此前 Software import projection 的 26-case 结果属于改动前 source，不能沿用作
当前 guard 通过。真实 EF reader、最终事务反查、Host DI 和完整保护仍未由这些纯定义证明。

其他 consumer/storage 层仍分别保持 NoRun：

- `SoftwareLaunchCatalogReaderTests`：`7` cases / `7` methods。
- `SoftwareLaunchLedgerStoreTests`：`7` cases / `7` methods。
- `SoftwareImportStoreResourcesTests`：`5` cases / `5` methods。

这些计数只表示已定义、尚未运行；不能从选定的纯 App/fake 目标运行推导真实 Host、Root、
SQLite/EF transaction、durable store、startup observer、controlled tree exit 或软件 launch 已完成。

### Launch producer

`ISoftwareLaunchProducer.StartAsync` 的顺序是：startup admission、取得实际 managed root 及对应
factory 授予的 genuine private use，并把同一 `ISoftwareLaunchOwnedResources` holder attach 到该
use、当前 catalog/planning、async
路径核验、durable `Starting`、suspended native creation、durable `CreatedSuspended`、一次 resume，
以及最终 `Running`／`Unknown`。业务 catalog/ledger/FS/OS 操作都位于该 use 持有期内。只有
`Starting` 的 `Created` acknowledgement 才允许一次 native `CreateSuspendedAsync`；Existing/Unknown
不重试或创建第二个 process。异步 native 结果以 attached actual `Process.Metadata` A 为可信
owner；`CreatedSuspended` 要求 DTO `created.Metadata` 存在且等于 A，缺失或不一致时不写
CreatedSuspended、不 resume，并以 A 进行 bounded terminate 和 Unknown 历史收口。`NotCreated`
仅在没有 process/metadata 时进入 `NotStarted`；创建后的
ambiguity、resume 或 ledger acknowledgement unknown 保留同一 process/resources owner/host，
返回 Unknown/run。CreatedSuspended 尚未 resume 的不可恢复 ACK/metadata 失败必须使用同一
suspended owner 的 `TerminateNeverResumedAndWaitAsync` 收口；该校验/收口只有 fake 定义，未执行
真实 Win32。既有同 LaunchId/intent Starting 即使 RecordedAt 相同，响应丢失也不能证明本次
Created，必须保持 Existing/Unknown 且 native create 为 0。run 的退出刷新保留原实际 process
metadata；后续 durable receipt 即使 intent/revision/time/evidence 相同，只要 process metadata
被替换为错误的非空 B，就不得接受或释放 resources/parent。实际 owner 的 process identity 与
durable 历史 metadata 分离：历史字段可以合法为 null，同一 Run 从 Starting/Unknown 恢复为带
exact tree evidence 的 Exited 时仍可由绑定的 actual owner 与 child Ack 完成收口，不能因 null 历史字段
永久拒绝。该 null 放行只适用于尚未建立可信历史的路径；一旦 durable history 已记录 A，后续
非空 B、回退 revision 或把 A 改成 null 都不能洗掉退出成功。若 native 返回的
created.Metadata B 与 actual Process.Metadata A 不一致，不得把 B 持久化为可信身份；
bounded terminate/wait 只作用于 A，后续记录从实际 durable history 恢复。
Unknown creation 仍持有 actual process A 时，producer 记录可信 actual A，不从 DTO
`created.Metadata` 推导 durable history。ledger 接口本身仍接受显式 null historical metadata 的
公开 Unknown transition；消费者 fixture 可从完整 Starting intent 通过同一 store 写入该合法
transition，再由同一 Run 的 Find/exit 路径消费。该 fixture 不冒充 Start 自然生成 null 历史，
也不证明真实 store、数据库或 Host 已运行。
resources 未提供 actual owner metadata 时，Run 仍可作为 Unknown 交付，但 Wait/cleanup 前以
`software.launch.run_actual_owner_unknown` 保留同一 resources+Host；不得从 Current 或 ledger
history 反推 owner。local exit 首次观察固定 before-record 与 pending transition；后续
Find/refresh 的 intent、合法状态迁移、revision、timestamp、durable metadata 或 evidence
不匹配时返回 Unknown，本次不得 append/close，只有恢复一致 durable head 后同一 Run 才能继续。
没有 pending transition 的预存 Exited 不得临时造 receipt 洗入。
tree lifetime resolved 与 resources closed 分别确认。
`CreatedSuspended` 仍必须携带 positive PID、positive process creation time 和非空 Job
reference；nullable historical metadata 只适用于合法的 Starting/Unknown/Exited 恢复形态，不降低该状态
身份门。Windows adapter 只负责创建/返回 suspended owner；durable exact CreatedSuspended ACK、
单次 Resume 和后续 Running 由 Producer 编排，Native adapter 不写 ledger。
child 和 retained resource 只有各自 typed close acknowledgement 为 true 才可标记关闭；正常
`DisposeAsync` 返回、重复 no-op 或 `SafeHandle.IsClosed` 不能替代成功 ack，child close unknown
时不得先关闭 Host use。后到 typed retainer 重开 resources cleanup 时，不撤销已经实际确认的
process close 事实；actual owner 的 process-close 状态与 immutable metadata binding 独立保留，
新 child 仍须真实 Ack 后才能重试 parent close。

`ISoftwareLaunchSuspendedProcess` 只暴露保存的 exact process/Job metadata、单次 `Resume`、
`WaitForTreeExitAsync` 和仅在 resume 前用于 exact never-resumed owned suspended root 的
`TerminateNeverResumedAndWaitAsync`。Tree exit 必须由 held root process 与 Job active-process
查询共同证明；completion-port 通知不是 terminal evidence。`WindowsSoftwareLaunchCommandLine`
提供纯 Windows CRT argv quoting；`WindowsSoftwareLaunchProcessFactory` 的实际 CreateProcessW
adapter 保持 non-shell、non-breakaway、non-inherited handles、CREATE_SUSPENDED，并显式使用
application path、working directory、arguments；没有 RunAs/默认 shell/首个 EXE 推断。
Resume、tree-exit wait、never-resumed terminate 与 dispose 共用异步串行门；resume/terminate
在 OS 操作前先占用互斥状态，避免检查后竞态导致 terminate 后 resume 或 resume 成功后误杀。
该并发性质仅为源码静态定义，没有真实 Native 并发运行证据。

当前 `SoftwareLaunchProducerTests` 为 `36` cases / `36` methods，Windows argv tests 定义为
`5` cases / `5` methods。Producer 测试只使用 fake catalog/startup gate/host/ledger
与 async native process：覆盖 async create 门、pre-cancel、同 intent 的 Starting/四段 transition
commit 恢复、既有 Starting 同时间响应急丢失时的 0-native 保守路径、stale receipt 的 durable
查询、created metadata 绑定、run refresh 不得用替代 process metadata 自证退出、
Existing/Unknown 不重复 create/resume、未 resume 的 terminate/wait、tree exit、typed retained
child、public store 合法 Unknown(null) 后的同 Run 退出恢复、缺失/错误 DTO metadata 均不进入
CreatedSuspended 而保留 actual A、parent 首次失败后的
二次 Find 新 retained owner、missing actual owner 不从 history 反推、bad Find 本次 append 为 0
且恢复一致 head 后同 Run 续接、wrong metadata/null/revision/timestamp/evidence/before 不能洗入、
重复 cleanup Unknown 与 parent-last close 顺序；单方法内组合反例仍只计一个事实/方法。
Windows argv 定义只执行纯字符串 encoding，不创建进程、Job、文件或 Host。

当前 App/fake 测试定义覆盖 Producer、LedgerStateMachine、SoftwareLaunchService 与 SoftwareLaunchRunOwner：构造惰性、显式字段转发、same LaunchId 幂等/冲突、pre-cancel、丢弃 result/task、typed exception、自动单观察、取消独立性、Unknown/fault 显式 retry、E1/E2 历史、close/join、稳定 group drain/去重、typed retainer 同链收养、非 terminal 保留、child-before-parent、Ack=false、缺 Ack 合同不 Dispose、terminal 释放、迟到 E1/Unknown 不覆盖 external release，以及无 auto-kill/restart。Windows argv 测试只执行纯字符串 encoding，不创建进程、Job、文件或 Host。

这些纯内存定义不证明真实 managed lease/Root、Host、SQL/软件数据、Native 进程、UI、完整 S1/场景或发布验收；任意 binding failure 恢复仍为 KnownOpen。

### Launch service and RunOwner

窄 Application facade `SoftwareLaunchService` 只接收显式 `LaunchId`、`AssetId`、expected
metadata/lifecycle 版本和 launch ordinal；请求/结果不暴露 managed root、Host use、可执行文件
推断或调用方选择的 capability。构造无 I/O；同 `LaunchId` 且相同 intent 返回 `Existing` 和
同一 `SoftwareLaunchRunOwner`，冲突 intent 返回 `Blocked` 且不替换已持有 owner。

Start 遇到真实 owned run 时，在返回前按 `LaunchId` 注册且只启动一个 service-owned Wait 观察；
观察使用 `CancellationToken.None`，不依赖 request/page token，不轮询 SQL，不 kill/restart。
`RetryObservationAsync` 仅在上一个 task 完成后显式启动一次新观察；其 caller token 只取消
caller 对该结果的等待。

Service 的 owner registry 在调用方丢弃 result 或 start task 后仍保持强引用。`CloseAsync`
封住新 start、join 当前 owners，并返回
`SoftwareLaunchServiceCloseObservation(AllOwnersReleased, ActiveOwners, Failures)`。
`AllOwnersReleased` 只表示 software-launch owner 的 cleanup 已完成，不表示 writers 已停止。
active/Unknown/失败 owner 保留在 observation 与 service 中；组件不 auto-kill 或 restart。
`DisposeAsync` 走同一 close 路径，未完全释放时以 Unknown 保留同批 typed
`SoftwareLaunchOwnerGroup`。group 暴露同批 `Owners` 与可重复 `DrainAsync`；后续 terminal
receipt 到达后，caller 可直接 drain 同一 group，不替换 owner；重复 owner 引用只保留一次。

`SoftwareLaunchRunOwner` 为一个 run 加可选 retained resource 的强 owner。只有 ledger terminal
且 retained child 经真实 Ack 后，才先释放 child、后释放 run parent；Unknown/nonterminal、child
Ack=false 或 parent cleanup 失败均保留同一 owner 供 exact retry，后续 no-op 不能替代缺失 Ack。
没有 close-acknowledgement 合同的 retained resource 直接失败，不调用其 Dispose，也不进入 parent
close。production resources holder 以真实 `SoftwareLaunchResourcesClosed` 作为 Ack；Host+resources
组合 owner 只有在 resources closed 且 parent host Dispose 完成、并满足 parent 自身 Ack 后才为 true。
retainer-only owner 只有在自身 lifetime/cleanup Ack 已证明时才能经同一 typed group drain；证据不足时
保持 active/Unknown，不假释放。
typed import/staging/launch failure 会遍历 inner/aggregate 链，把新 retained child 按引用去重加入
同一 owner；后续仍按 child Ack→parent 顺序收口。
`ISoftwareLaunchRun.ProcessMetadataBinding` 暴露 run 的可信 actual metadata：Starting 的 null
metadata 可在合法多步中建立为该 exact binding；不同值拒绝。初始 record、run identity/current或
binding 不一致时，owner 不抛丢 run/retainer，而以 `BindingFailure` 强持有；Service 登记同一 owner
并返回 `service.owner_binding_unknown`，Wait/Drain fail closed，直到 binding 合法才进入 cleanup。

Observation 将当前失败与稳定历史分层：普通 fault 的 task 正常结束不冒充成功；只有同一 owner
真实 terminal、child 全部 Ack、parent 实际 release 后才 Reconcile 为 Completed 并清当前失败。
首 primary、cleanup failures 和有序 FailureHistory 保留原异常引用。`CloseAsync` 先 join 观察 task
再 drain owner group；Close.Failures 只含本次仍未解决的 join/wait/cleanup，不含已恢复历史。
连续两次 Wait 故障保留为 primary 历史；只有实际 child/parent cleanup 故障才进入 cleanup
历史。
外部 owner Wait/Dispose 真实释放并 Detach 后，observation 会以 captured same-owner 的
`IsReleased`/latest `Current` Reconcile；无 owner 的 Retry 返回最终 snapshot，旧 owner 不能
覆盖同 LaunchId 新 entry。mixed Aggregate 保留 root 与有序 inner 引用：plain Wait child 为
Primary，精确 cleanup-code child 单独进入 CleanupFailures。
旧 observation catch 或迟到 Unknown success 在同一锁内重读 captured owner 的已释放状态；
外部 release/Detach 后，迟到 E1 或 stale Unknown receipt 均不能把 Completed、latest record
或 history 改回 Faulted/Unknown。

`SoftwareLaunchServiceTests` 与 `SoftwareLaunchRunOwnerTests` 为 App/fake cases，覆盖构造惰性、显式字段转发、same LaunchId 幂等/冲突、pre-cancel、丢弃 result/task、typed exception、自动观察、取消独立性、Unknown/fault 显式 retry、E1/E2 历史、close/join、稳定 group drain/去重、typed retainer 同链收养、非 terminal 保留、child-before-parent、Ack=false、缺 Ack 合同不 Dispose、full terminal binding/多步推进、terminal 释放、迟到 E1/Unknown 不覆盖 external release，以及无 auto-kill/restart。

Desktop `SoftwareLaunchShutdownCoordinatorTests` 覆盖 Ready admission 后先 service Close、再 UI/media teardown 与 HostStop；AlreadySealed/Blocked/Unknown 早退；Close exception、linked-token cancellation、active/Failures 均保留 Host；同一 coordinator 在 false 后可重试。

测试 csproj 设置 `WindowsAppSDKBootstrapAutoInitializeOptions_None=true`，让既有 bootstrap 选择 `None`、不显示自动 UI prompt，但不关闭框架 bootstrap。这些测试承认 WinAppSDK Bootstrap、Undocked Native 与 XAML 工具，却不启动产品 App、Host、Root、SQL、真实 software-launch Native，也不创建产品窗口；不能作为产品 Native/UI、NoUI 全矩阵或 DI resolve 证明。

### Desktop launch-choice UI source

Library 页现提供独立的“启动软件”入口和 `SoftwareLaunchDialog` source；只有当前选择的
Active managed software package 才构造冻结
`SoftwareLaunchTarget(AssetId, MetadataVersion, LifecycleVersion)`。Dialog VM 只通过
`ISoftwareLaunchChoiceReader` 查询启动项，列表使用 Choice 的 ordinal 和明确选择的实际
reference；即使只有一个入口也不会默认选中。查询、版本或目标变化会取消旧 generation，
迟到的 query/Start 结果不能改写新选择。

Start 冻结 asset/versions/ordinal tuple；同一 tuple 重试保持同一 `LaunchId`。生成命令是
非可取消包装，VM 自己持有 `CancellationTokenSource` 与 start gate：首调用仍 pending 时，
直接调用 `ICommand.Execute(null)` 或 `IAsyncRelayCommand.ExecuteAsync(null)` 都不会取消
首调用 token，也不会产生第二个 service RPC；首调用完成后的同 tuple 合法重试使用同一
`LaunchId` 并发起新的有效调用。`SoftwareLaunchAttemptObservationList` 区分 Pending、
Started、Existing、NotStarted、Blocked、Unsupported 和 Unknown；后到的业务确认不会覆盖
既有 Started/Existing 或原 Record，caller cancellation 与后续 Unknown 只作为当前诊断，
不抹原业务证据。
`SoftwareLaunchFailureHolderList` 是 DialogResult 与 Library 共享的稳定 live collection：
Show、query 或 cancellation 的迟到 typed failure 可继续 append，并把 retained resource
留在原 holder；该集合不是 ToArray snapshot，也不转移、Dispose 或释放 Host owner。

`SoftwareLaunchDialog.RunSessionAsync` 将 pending query 转给 detached observer，正常返回或
Show/cancellation 失败出口都会先 handoff live FailureHolders 与 StartAttempts；不无界等待
reader，不以日志代替 owner。`WindowsSoftwareLaunchDialogService` 只在调用时从 managed Host
惰性解析 reader/service，并复用现有 Window/XAML，不创建默认 root 或 launcher。Library VM
动态 flatten 各 result 的 holder/attempt collection，长期保留 late-refresh 责任链。

该 UI 接缝已接入 Desktop composition；`LibraryPage`、Dialog XAML/code-behind、`IUiStringProvider` 及 en-US/zh-Hans 资源均有 source 实现。`SoftwareLaunchViewModelTests` 与对话框相关测试使用内存 VM/fakes、静态 throwing-show seam 和内存 `Launch`/failure holder 集合，覆盖无默认选择、精确 ordinal 与 `SafeLabel`、刷新/换包/迟到/失配/关闭撤销、构造惰性、首调用去重、同 tuple 重试、pending/Started/Existing/NotStarted/Blocked/Unsupported/Unknown 观察，以及失败 holder 的 late-refresh 责任链。

这些测试承认 WinAppSDK Bootstrap、Undocked Native 与 XAML 工具，但不构造真实 Dialog、Show/Window、产品 XAML root，不执行 Host service resolve、Root/SQL/filesystem、软件 Native 或产品 UI，也不能作为真实窗口或启动路径验收。

## 桌面导入入口

当前桌面入口是正式文件库页面的“导入软件包”按钮及其 `SoftwareImportDialog`。用户选择
ZIP 或完整目录后，界面使用只读 `SoftwarePackagePreview` 显示名称、文件/目录数量、字节数
、清单 SHA-256 和完整层级文件树。树中每个节点保留 preview 的 raw relative 组件；
目录可展开，隐式父目录只用于呈现对应文件路径，不改变库存条目数量或身份。preview
inspector 会读取清单及校验所需文件字节以计算 SHA/CRC，但不修改包内容；视图消费由
inspector 生成的 preview DTO。对话框常驻显示由发起 Host 注入的空间名与完整 `SpaceId`；
它在打开时、选源前和预览确认时指向同一绑定身份，不读取全局当前窗口或文件路径。
托管 import service 不存在时入口报告
`software.import.unmanaged_space_unavailable`，不会伪造 lease、默认 software 路径或
降级到旧只读 IPC。

活动软件包在正式文件库中显示资料、编辑、搜索、定位以及只读的“已登记软件包内容”入口，
不进入 Image/Video 媒体预览，也不向媒体预览 resolver 请求预览流。清单来自
`ISoftwareLaunchCatalogReader` 的 committed package projection：显示 raw relative path
中的文件和空目录，并以现有 ordinal 加相对 executable path 显示启动项；不显示参数或
绝对路径，不扫描当前磁盘，也不启动文件。首屏按 200 项展示并可继续加载，换项或离页后
旧读取结果不发布。文件与目录总数在清单载入时一并计算，包含显式空目录和清单路径隐含
的父目录；后续“更多”只追加已计算投影中的下一页，不重新遍历全表。只有读取器返回并通过
当前资产、metadata 版本和 package identity 核验的合法空清单才显示“无条目”；不可用、
失败或仍在加载时只显示对应状态，不把未知结果说成空清单。无启动项和 inactive package
都有明确状态。Comic 继续使用独立阅读器，
Audio 继续使用播放器；Image/Video 的正常媒体预览保持不变。

资料栏中的已登记清单提供显式字面查找。查找只使用本次已经取回并绑定到当前包的完整
清单快照，按完整 raw relative path 做 ordinal 不区分大小写的子串匹配；`%`、`_` 等字符
没有通配含义。结果明确显示匹配数、文件/目录总数和当前分批数，仍每批显示 200 项；
清空查找恢复原树、总数和首批分页。重复叶名通过完整相对路径区分。换包、关闭或迟到
读取不会把旧快照结果混入当前资产；查找本身不读磁盘、不执行文件、不写 package 配置。

登记、durable ack、publication move 与恢复语义以
[软件包登记与导入](software-packages.md) 为主；本页只保留预览、暂存和桌面操作边界。

导入默认为零个启动项。用户可显式添加最多 32 个 launch entry；每项只能引用 preview 中的
raw relative file，工作目录必须为空或引用目标 payload 中的显式/隐式目录（保留 raw ordinal
拼写），参数按每个文本行一项保序保存。Desktop 参数编辑器接受 LF、CRLF 以及 WinUI
可能产生的单独 CR，并可混排；空行仍是空参数，普通空格/制表符不自动 Trim。每项最多
2,048 字符、合计最多 8,192 字符、最多 32 项，含 NUL 的输入拒绝：

- 不把首个 `.exe` 推断为入口；每行查找只读当前 preview 的内存文件清单，不会为查找重新
  扫盘、修改包内容或刷新导入意图；
- 候选查找默认聚焦 `.exe`（仅文件扩展名按软件启动规划同一 ordinal 不区分大小写规则比较），
  可切换全部文件。清空查找或切换范围只改变候选视图，保留真实已选文件以及参数/工作目录草稿；
  隐藏的已选文件不会被自动替换，旧候选高亮也不能在未经显式选择时写入该行；
- 非 `.exe` 文件仍可按旧登记兼容契约显式选为 relative file，但界面明确当前启动器不能启动它，
  不把它描述为已验证可运行；所有入口都只登记，不在此流程执行；
- 不解析 shell 命令，也不在本流程执行该程序；
- 编辑 preview、显示名称或 launch entry 会使旧确认失效；相同未编辑清单重试复用同一
  `ImportOperationId`，未知提交只按同一 ID 查询，不新建 ID 或重复导入；
- `Committed` 只有在 receipt、package identity 和 verified publication binding 完整时才
  呈现；已提交但 cleanup 仍待完成时保留 `CleanupPending`、原 failure 和 retained owner；
- 取消或关闭只请求取消并等待当前操作退出；不释放 Host 共享 service，不借超时、计数或
  GUI 关闭结果断言物理资源已收口。未知 retained resource 由现有 Host lifetime 持有，
  不得按路径删除 target/source。

导入流程本身不会执行程序或自动删除 ZIP/folder 源；独立的“启动软件”选择流程已有上述 source 接线，但真实窗口与软件执行仍须单独验证。隔离 managed Space 的导入、物理 publish 与 SQLite 重开测试使用合成样本并走生产组件；真实 picker、产品 Host、真实窗口和软件启动尚未由这些结果证明。

Desktop `SoftwareImportViewModelTests` 使用 fake picker、inspector、import service 与 write gate；localization helper 只读仓库内的 `en-US/Resources.resw` 和 `zh-Hans/Resources.resw` XML。测试不创建真实 Window、picker 或业务数据库，不连接 Root，不执行软件；覆盖预览/默认无 launcher、查找的完整 raw 路径/大小写/字面字符/范围与空态、显式选择与筛选保留、草稿和 ImportId 边界、旧行/旧 preview 隔离、32 行共享索引、显式有序 launch 配置、同/新 ImportId、Unknown 查询、cleanup warning、取消 join 和 unmanaged unavailable。真实窗口操作、导入和程序执行仍须在受控环境中单列验证。

The current contract accepts a zero-member ZIP or empty folder as a complete observation. That case is distinct from a package containing an explicit empty directory or a zero-byte file: both are real entries and remain separately covered. The default relative-path budget is `32767`; the existing `32768` rejection is covered.
