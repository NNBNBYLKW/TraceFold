# 测试与验证

本页记录当前验证入口。命令从仓库根执行，按任务范围选取；实际运行需要使用 [环境与临时目录约定](../ENV_CONVENTIONS.md) 中的外层包装。运行期间保持受测源码不变。

下表中的 `scripts/*stage5cc*`、publisher 和 smoke 入口针对 `v4.0.0-stage5cc` 标签的历史包；本源码树桌面核心候选的验证还须结合各主题文档中的定向测试、隔离样本和证据边界，不能用旧 Stage 5C-C smoke 代替本源码树候选验收。

## 选择验证层

| 层次 | 入口 | 结论范围 |
|---|---|---|
| .NET 回归 | `apps/media-desktop/TraceFold.MediaDesktop.slnx` | 对应项目的实际测试及 TRX |
| PowerShell 工具链 | `scripts/test-stage5cc-ui-acceptance-toolkit.ps1` | 受控支持程序、SDK、driver 或场景替身下的调用链 |
| 工具包结构 | `scripts/smoke-stage5cc-ui-acceptance-toolkit.ps1` | 交付成员、固定工具、边界及 entry 自校验；默认不启动产品 |
| 产品身份 | `scripts/smoke-media-desktop-package.ps1 -IdentityOnly` | 只读身份检查，不是完整产品 smoke |
| 真实产品与 UI | `scripts/run-stage5cc-ui-acceptance.ps1` | 实际执行的产品、driver、桌面及场景；须单独限定操作范围 |

替身结果、真实 CLI 接缝结果与真实产品/UI 结果分开记录。已发布产品的验证范围和限制见 [发布验收摘要](https://github.com/NNBNBYLKW/TraceFold/releases/download/v4.0.0-stage5cc/ACCEPTANCE-SUMMARY.zh-CN.md)，不代表当前源码已重新验证。

## Owned Legacy 手工包准备入口

受测包位于含 `.git` 的工作区内时，可先以无 UI 的 prepare-only 模式准备隔离的 owned Legacy 根：

~~~text
TraceFold.Media.exe --prepare-owned-legacy --run-id <safe-run-id> --phase <safe-phase>
~~~

`run-id` 与 `phase` 使用 1–64 个 ASCII 字母、数字或连字符。任何包含 prepare 前缀却不满足上述精确形态的请求都必须失败关闭，不能回退到普通 Legacy。

调用方为每次 phase 在自身内存生成 32 字节随机 token，并以 `TRACEFOLD_DESKTOP_OWNED_VALIDATION_TOKEN` 传给 prepare 进程；该值必须是无 padding Base64URL 的 43 字符，并在任何 workspace 查找或目录创建前完成 decode/re-encode 校验。该值不得进入 argv、标准输出、标准错误或持久文件。准备完成后，调用方从 sandbox 内的结果 JSON 读取公开 encoded marker，再把同一 token 仅经子进程环境传给后续正常产品启动。

首次运行只创建 workspace `.cache/tmp` 下的新 sandbox，并在正常 `BeginLegacyStartupAsync` 返回后完成 drain、释放 session/scope guard，再验证 namespace、legacy 与 temp 的实体身份。恢复同一 run 时只验证 binding 中的 scope、sandbox/namespace/legacy 物理身份与 SID，不重新初始化；新 phase 使用新 token 重新编码同一公开 marker。

仅 `phase=initial` 表示新建。该 phase 只要 sandbox 或 binding 任一路径已存在就拒绝。其他 phase 一律表示恢复，必须已有完整 sandbox 和 binding；任一缺失即失败关闭，不创建新 scope、root 或 sandbox，也不把缺失 root 当 fresh 重试。

成功时 prepare 进程的标准输出只给出 `OWNED-LEGACY-PROVISION-RESULT=<absolute-result-path>`；marker 仅写入该 CreateNew 结果 JSON。失败时标准错误只给出稳定错误码、异常类型和 HRESULT，不回显输入或 secret。

### Owned Legacy 存储初始化验证

在同一个 run 已由 `initial` prepare 创建完整 owned binding 后，可以用新的非 `initial` phase 验证真实生产迁移、设置存储和空 Inbox 查询：

~~~text
TraceFold.Media.exe --validate-owned-legacy-storage --run-id <existing-safe-run-id> --phase <new-safe-phase>
~~~

该入口只接受上述 5 参数精确形态；任何 storage 前缀但不满足该形态的请求失败关闭。它明确拒绝 `run-id=11` 和 `phase=initial`，并要求 legacy 根下的 `media-desktop.db`、`-wal`、`-shm` 初始全部不存在。token 仍只从 `TRACEFOLD_DESKTOP_OWNED_VALIDATION_TOKEN` 读取，并遵守与 prepare 相同的 43 字符 canonical Base64URL 校验和秘密边界。validator 在写自有日志行或完整结果 JSON 前还会对实际待写载荷做 Ordinal 精确检查；命中时整条载荷不写盘并失败关闭。

验证使用同一 owned scope、真实 `BeginLegacyStartupAsync`、生产 `IStartupCoordinator`/`DatabaseInitializer`、真实设置 store 和真实 Inbox 查询消费者。首轮空设置应为 `SetupRequired`（或已有明确 `Ready`）；空表通过真实消费者查询。对 `SetupRequired`，随后在 sandbox 内创建三个全新合成目录，经真实 settings `SaveAsync` 保存，再次初始化必须达到 `Ready`，并再次验证 settings 与空 Inbox。不得使用 `EnsureCreated`、mock、关闭 pending-model 校验或用户/profile 数据库替代该流程。

该模式只 Build service provider，不调用 `Host.StartAsync`，不启动 workers、audio、IPC 或窗口。完成后先释放 provider/WAL，再完成 owned session drain、释放 session 与 scope；任何 primary 或 cleanup 错误都保留为失败，不把 cleanup Unknown 报成 Ready。

成功或已形成验证结果时，标准输出给出 `OWNED-LEGACY-STORAGE-VALIDATION-RESULT=<absolute-result-path>`。固定输出位于 owned sandbox：

- `phases/<phase>/provision-result.json`：existing binding 校验结果
- `phases/<phase>/storage-validation.log`：本次验证及其生产 consumer 日志
- `phases/<phase>/storage-validation-result.json`：CreateNew 最终结论、DB 保留状态和分层 cleanup 结果

该入口不删除验证数据库，也不构成 UI、产品启动、SQL CLI、发布或用户数据验收。

### Owned Legacy Comic 正向读取验证

在同一个 run 已由 `initial` prepare 创建完整 owned binding 后，可用另一个非 `initial` phase 验证真实 Inbox 扫描、入库、Comic 读取及安全释放：

~~~text
TraceFold.Media.exe --validate-owned-legacy-comic-read --run-id <existing-safe-run-id> --phase <new-safe-phase>
~~~

该入口仍是精确 5 参数形态，不接受任意输入路径、DB、library 或 root。`run-id` 与 `phase` 使用 1–64 个 ASCII 字母、数字或连字符，明确拒绝 `run-id=11` 和 `phase=initial`；任何额外或混合 owned marker 失败关闭。token 只从 `TRACEFOLD_DESKTOP_OWNED_VALIDATION_TOKEN` 读取，保持既有 canonical Base64URL 校验，不进入 argv、路径、标准输出、标准错误、日志或结果 JSON。

验证使用新的 owned sandbox、真实 Legacy startup/session 和 production settings。该路径与默认 storage validator 共用同一个私有 core/Ready 回调：只建立一轮 session、一轮 Host，在首次 `Ready` 后直接调用正向业务，不先写出空库 storage 成功再重开 context。三个角色目录只从本次 session 建立；Inbox、Library、Work 的盘符路径和 canonical 路径分别由同一物理 `RootIdentity` 证明。settings 保存并重新加载后必须保留 Library 的 DOS 字面，而读取绑定来自 canonical grant；两者字面不同但物理同一，才允许继续。不得把 settings 或 grant 预先改写成同一字符串来规避该验证。

入口构建真实 Host，但不调用 `Host.StartAsync`：`StartupCoordinator.InitializeAsync` 会打开 runtime gate，然而四个 HostedService worker 未启动；scan、正常 inline ingest cleanup 与 reader 均直接走其生产服务。验证使用固定的只读三页 CBZ 样本且不接受调用方指定路径，并核对固定长度、SHA-256 与页序 `1,2,10`。样本仅进入本 phase 的 Inbox；真实 manual scan 后等待至少 2.2 秒并执行真实 stability scan，再以唯一 Inbox card 调用真实 `IIngestService.IngestAsync`。只有 `Completed` 且带 operation/asset ID 才继续。

读取经 production `IComicReadingServiceFactory`、`LoadAsync` 和 `OpenAsync`，要求 active source 为 3 页、自然顺序为 `1,2,10`。实际打开自然首项 `page1.png`，完整读取 encoded stream 到 EOF，并核对 11586 bytes、SHA-256 `1EB0F69340E4A47139A4DDFC96CF46F41E71C74238D32B676025EC3FEDFCC446`、PNG 格式及 540×810。空 DB、空 manifest、只创建 factory 或未真实读取页面均不算到达。

成功或形成最终结果时，标准输出给出 `OWNED-LEGACY-COMIC-READ-RESULT=<absolute-result-path>`。固定输出位于 owned sandbox：

- `phases/<phase>/provision-result.json`
- `phases/<phase>/comic-read.log`
- `phases/<phase>/comic-read-result.json`

结果使用独立 schema `tracefold-owned-legacy-comic-read-result`、`schemaVersion=2`，并分别报告 scan/ingest/reader 事实、DOS/canonical 根身份、fixture/operation/asset/source-version/page ID、实际页字节 hash、`HostStarted=false`/`WorkerStarted=false`/`HostDisposed` 与 reader/provider/session/page 释放状态和分层 cleanup。页面、read session 与异步 reader factory/provider 必须真实 await 完成释放后，才从真实 Host DI 取得 `ISoftwareLaunchAdmissionGate` 并调用 `SealForShutdownAsync(CancellationToken.None)`。`release.shutdownAdmissionAttempted`、`shutdownAdmissionState`、`shutdownLedgerState`、`shutdownAdmissionErrorCode`、`shutdownBlockerCount`、`hostReleaseAllowed` 与固定 `provesWindowClose=false` 记录该观察；正向完成要求 attempted、Ready、Clear、0 blockers、null error 和 host release allowed。`SealForShutdownAsync` 的 Ready 仅在 ledger 观察完整且无 blocker 时产生；本入口不另造 ObservationComplete 开关。非 Ready、admission 异常或既有 cleanup 失败都不得被当成空 ledger 或 trusted drain：此时不 dispose Host、不调用 `CompleteDrainAsync`，保留 `HostDisposed=false`、稳定错误及异常类型/HR，同时仍尽力处理已 owned 根、日志和 session，避免洗绿未知释放。Build-only Host 不调用 `StopAsync`，成功门控后才 await `DisposeAsync`。该入口不删除新 owned root、DB 或日志，不启动窗口，不构成 UI、SQL CLI、发布或用户数据验收。旧 schema v1 consumer 不验证 admission；该入口仍须按当次范围单独编译和运行，且非 WindowClose 观察不能当作 UI 窗口关闭通过证据。

### Owned Legacy Host 生命周期验证

同一 owned run 已由 `initial` prepare 创建绑定后，可用独立 opt-in 入口验证真实 Host、四个 background worker、Comic 读取、退出准入、Host 停止/Dispose 与 legacy drain 的顺序：

~~~text
TraceFold.Media.exe --validate-owned-legacy-host-lifecycle --run-id <existing-safe-run-id> --phase <new-safe-phase>
~~~

该入口仍只接受精确 5 参数形态，拒绝 `run-id=11` 和 `phase=initial`，token 仅从 `TRACEFOLD_DESKTOP_OWNED_VALIDATION_TOKEN` 读取。它复用既有 owned authentication、sandbox、physical-root 校验和同 RunId 的非 `initial` prepare；不接受用户 profile、任意现有根、路径或数据库。

入口使用真实 production media Host。`Host.StartAsync` 前先要求 DI 中恰有 `CandidateStabilityWorker`、`AutomaticInboxScanWorker`、`ProcessingQueueWorker` 与 `IngestCleanupWorker` 四个实例；启动后记录各 `BackgroundService.ExecuteTask`，并由真实 startup 到达 `Ready` 后才视为 runtime gate 已打开。随后复用与 Comic 入口相同的固定只读三页 CBZ 样本，执行真实扫描、入库、三页 manifest、`page1.png` EOF、reader/session/factory 释放及真实 software admission；不加入音视频、FFmpeg 或人工处理队列压力。

Comic 与 admission 全部安全后，才复用生产 `DesktopHostStopper` 执行 Stop 与 Dispose，并要求四个 worker task 进入无 fault 的终态。只有 stopper 联合完成、worker 终态、CBZ/admission/cleanup 谓词全部满足时，才调用 `CompleteDrainAsync`。Start/Stop 返回、超时或尚未进入终态都不能替代实际成功；任一 Unknown/fault 保留 owned root、日志、数据库、session/lease 与首败，不自动 kill、清理、重试或补 drain。

新入口不把 Legacy session 强制登记为 `ICurrentLibraryRootRoleBinder` 常量；它保留正常 Desktop 基础设施的 `TryAddSingleton<ICurrentLibraryRootRoleBinder>` borrowed adapter 注册，以便 Host 生命周期与生产桌面使用同一 binder 所有权路径。旧 storage/Comic 两段仍保留原有显式 binder 注册及 NoHostStart 行为。该 opt-in 入口不改变参数、结果路径、schema 或成功谓词；实际结果以当次隔离运行为准。

固定输出位于本 phase 的 owned sandbox：

- `phases/<phase>/provision-result.json`
- `phases/<phase>/host-lifecycle.log`
- `phases/<phase>/host-lifecycle-result.json`

结果 schema 为 `tracefold-owned-legacy-host-lifecycle-result`、`schemaVersion=1`，明确记录 `hostLifecycle.hostStarted`、四个 worker 的 task 状态、Stop/Dispose、legacy drain、Comic/admission 事实和固定 `provesWindowClose=false`。本入口不启动窗口，不应读取或接触用户当前运行目录；headless Host 生命周期不能证明 WinUI Dispatcher/XAML、页面释放或正常关窗。实际运行须另建 binary-bound scope。

Prepare 模式的固定输出位于 owned sandbox：

- `owned-legacy-binding.json`：首次运行 `CreateNew`
- `phases/<phase>/provision-result.json`：每 phase `CreateNew`
- `phases/<phase>/launch.stdout.log` 与 `launch.stderr.log`：由手工包调用方 `CreateNew` 并并发捕获

手工包的启动包装应同时读取并排空产品的标准输出与标准错误，分别写入上述固定日志；不能只依赖终端窗口或 `Start-Transcript`。`.cmd` 启动层的 CRLF/编码规范化只是兼容处理，不是启动故障的根因或诊断替代。

Prepare 入口不创建 Host、窗口、数据库、产品用户 profile 或 production user coordinator，也不复制 DB/inbox。sandbox 必须位于当前工作区 `.cache/tmp` 下；解压到无 `.git` 的任意目录会失败关闭，不提供 portable 保证。真实执行仍须单独限定 SDK、产品启动和 UI 范围。

## .NET 回归

SDK 由根 [global.json](../../global.json) 固定；源码准备和依赖恢复见 [开发起步](getting-started.md)。`TraceFold.MediaDesktop.slnx` 包含 4 个生产项目、6 个测试项目和 `UiAcceptance.Support` 辅助工具项目，不包含独立的 `TraceFold.Cli`、`TraceFold.Media.PerformanceProbe`、`TraceFold.Media.ReaderProbe` 及 `TraceFold.Cli.Tests`、`TraceFold.Media.ReaderProbe.Tests`；这些独立工具和两测试项目需单独还原、构建与运行。

已有完整恢复和 Release 构建时，在 [环境与临时目录约定](../ENV_CONVENTIONS.md) 的外层 `try` 内执行；该外层同时设置本工作区 `TEMP/TMP/DOTNET_CLI_HOME`、`DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` 和 `DOTNET_GENERATE_ASPNET_CERTIFICATE=false` 并恢复原值。

正式文件库失效记录功能的源码/候选 UI 检查步骤见 [专用验收指南](../media-library-missing-records-test-guide.md)；该指南不改变已公开 `v4.0.0-stage5cc` 包的验证范围。

~~~powershell
$trxRoot = Join-Path $repoRoot ('artifacts/reports/dotnet/' + [guid]::NewGuid().ToString('N'))
dotnet test apps/media-desktop/TraceFold.MediaDesktop.slnx -c Release --no-build --no-restore --disable-build-servers --logger trx --results-directory $trxRoot
$testExit = $LASTEXITCODE
if ($testExit -ne 0) { throw "dotnet test exited $testExit" }
~~~

每次使用新的 TRX 叶。未构建或未恢复时，先按开发起步完成对应步骤；不以添加报告为由更换 SDK 或测试框架。

新的构建或验包包装不得直接照抄已冻结包装的汇总代码。原观察记录是 PowerShell
`OrderedDictionary` 时，应按原文件逐一读取具名数值（例如每个项目的
`warnings`/`errors`）并用显式循环求和；不要依赖可能把键名当作参数的
`Measure-Object warnings -Sum`。没有观察到计数的项目保持 Unknown，不填 0。
在启动任何构建前，先用四条同形合成记录验证汇总，至少包含全零、非零和缺失值，
证明非零不会被漏掉、缺失不会被伪报为零；该合成检查不创建产品或运行证据。已有
失败包装和构建日志保持原样，更正另写新文件。

## PowerShell 工具链自测

runner 只有 `-Suite` 参数，默认 `All`，不接收 `-OutputDirectory`。允许值为：

~~~text
All Contracts Driver Processes Evidence Runner Workflows
IntakeScenario WorkflowScenario Aggregate HostCondition Metadata
OfflineEntry Packaging Launcher Visual
~~~

例如，在 [环境规范](../ENV_CONVENTIONS.md) 的外层 `try` 内执行一个 suite，控制台输出和退出码由调用方保存：

~~~powershell
$reportRoot = Join-Path $repoRoot ('artifacts/reports/toolkit-tests/' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($reportRoot)
& $nativePs7 -NoProfile -File (Join-Path $repoRoot 'scripts/test-stage5cc-ui-acceptance-toolkit.ps1') -Suite OfflineEntry 2>&1 |
    Tee-Object -FilePath (Join-Path $reportRoot 'console.log')
$suiteExit = $LASTEXITCODE
$suiteExit | Set-Content -LiteralPath (Join-Path $reportRoot 'exit-code.txt')
if ($suiteExit -ne 0) { throw "OfflineEntry exited $suiteExit" }
~~~

同一受影响 suite 还需在原生 Windows PowerShell 5.1 下运行。另开一次相同的外层环境包装，获得新的 owned 临时叶，再在其 `try` 内使用新的报告叶：

~~~powershell
$nativePs51 = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
$reportRoot51 = Join-Path $repoRoot ('artifacts/reports/toolkit-tests/' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($reportRoot51)
& $nativePs51 -NoProfile -File (Join-Path $repoRoot 'scripts/test-stage5cc-ui-acceptance-toolkit.ps1') -Suite OfflineEntry 2>&1 |
    Tee-Object -FilePath (Join-Path $reportRoot51 'console.log')
$ps51Exit = $LASTEXITCODE
$ps51Exit | Set-Content -LiteralPath (Join-Path $reportRoot51 'exit-code.txt')
if ($ps51Exit -ne 0) { throw "PowerShell 5.1 suite exited $ps51Exit" }
~~~

两宿主分别使用新的持久报告叶和 owned 临时叶，按顺序运行；PowerShell 工具链与 dotnet 也串行。上述命令是调用示例，不会由文档自动执行。

`Packaging` 使用 `.cache/downloads/winappcli-x64.zip` 作为本地固定输入；按 [driver manifest](../../apps/media-desktop/tools/winapp/win-x64/manifest.json) 准备并核对，测试不会为缺失输入自动下载。该 suite 用受控 SDK/产品替身执行真实 publisher 与独立 smoke；它的 TRX 替身输出不等于 .NET 实测结果。`Visual` 自测也不等于真实视觉矩阵。

## 源码 UI entry 与工具包模式

入口参数、场景及矩阵能力以 [entry 源码](../../scripts/run-stage5cc-ui-acceptance.ps1) 和注册表为准。两种模式必须二选一：

| 模式 | 选择参数 | 省略 `-OutputDirectory` 时的输出 |
|---|---|---|
| 源码 | `-WinAppCliArchivePath` | `artifacts/evidence/stage5cc-uia-gate/run-<GUID>` |
| 便携工具包 | `-ToolkitDirectory` | 该工具包 `toolkit.json` 的 `resultsRoot` 下新运行叶 |

场景运行的两种模式都要求 `-ProductDirectory`。源码模式需要 SDK、本地已验 driver ZIP，并会准备支持程序；便携模式验证随包成员，不回到源码编译或自动下载。

`-OutputDirectory` 是这个 entry 的参数，显式目标必须是不存在的新叶。运行输出包含 `summary.json` 及实际到达场景的报告；未到达的检查不补成通过。

entry 的 `-ValidateOnly` 只校验工具包，须选择 `-ToolkitDirectory`；在启动产品、driver 或支持程序前退出。当前参数块把 `ProductDirectory` 标为 `Mandatory`，所以这个早退出模式也必须提供该参数，不能只传 `ToolkitDirectory`。独立 toolkit smoke 在内部传入两目录并使用此开关，smoke 本身没有名为 `-ValidateOnly` 的参数。

真实 UI 场景及 `-ThemeMatrix Both` 涉及产品/driver/交互桌面，矩阵还涉及主题操作；运行前确认目标产品、隔离数据目录和桌面操作范围。操作说明见 [Stage 5C-C 指南](../media-desktop-stage5cc-visual-uia-test-guide.md)，其中验收结果以对应实际记录为准。

## 运行记录

在新证据叶保存真实外层 argv、cwd、输入来源、目标/包装/工具退出码，以及运行前后的受影响源码 raw SHA。Git blob 与磁盘 CRLF/LF 分开绑定；source binding 不匹配时不可把旧结果声称为当前输入的全量验证。

先核“真实外层调用 → 场景 → 消费者 → 报告”，再补必要自测。保留首败和各运行原件；未知写 `Unknown`，未执行写 `NotRun`。打包、工具链回归和真实产品验收分别记录。

[返回开发导航](README.md) · [发布流程](releasing.md)
