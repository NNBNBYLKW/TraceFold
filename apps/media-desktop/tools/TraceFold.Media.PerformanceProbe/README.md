# TraceFold core library performance probe

独立 B0/B1 core runner 源码，目标是冻结产品的库元数据查询、详情关系读取和真实文件可用性观察。测量绑定经验证冻结输出中的 Domain/Application/Infrastructure 程序集；运行使用独立 caller 以 HintPath 引用该冻结产物，产品 ProjectReference 为 0。后续测量应绑定相应经验证冻结产物；不得借 B0/B1 重建 D2 或当前产品图。运行不启动产品 Host/GUI、不枚举空间 catalog、不使用用户数据库，不改产品行为或优化代码。完整 B0 的 UI startup/滚动/缩略图、漫画、软件大目录、多 space 并发等仍待后续实现和测量。

`library-pages` 是后续 D6 正确性开发入口的源码，不等同于上面的冻结 B0/B1 测量规则。它只比较显式 synthetic DB 上分页与完整 `SearchAsync` 的稳定序列，不构成 B0 基线、性能阈值或正式桌面 UI 验收。通过 ProjectReference 纳入当前 Domain/Application/Infrastructure 的构建不采用为冻结绑定，也不从该类产物制包；D6 的正确性证据应来自独立测试项目与受控验证。

## 实际调用链

- metadata-only：公开 `EfLibraryQueryStore.SearchAsync`。
- library query/details：公开 `LibraryQueryService` → `EfLibraryQueryStore`（details 内部真实 `EfMetadataStore`）→ `EfDirectorySettingsStore.LoadAsync` → `LocalLibraryAvailabilityProbe.ProbeAsync`。
- availability-only：同一真实 `LocalLibraryAvailabilityProbe`，对每个已写入 `.bin` 文件做系统调用。
- setup：`MediaDesktopDbContext.Database.MigrateAsync` 应用当前真实 migrations；`EfDirectorySettingsStore.SaveAsync/LoadAsync` 写入并核对本 synthetic dataset 的目录。`ProbeContextFactory` 仅实现公开 EF factory，不是 fake query/store。

内部 DbSet/row 类型没有扩展、反射调用或复制成公开产品 API。只有新 DB 的 seed 使用参数化 SQL、单事务和复用 commands；所有受测查询都调用上述公开业务 API，不使用 raw SQL 返回假测量结果。Guid/DateTimeOffset 使用 Microsoft.Data.Sqlite 的 typed parameters，避免手写 Guid 格式与 EF 比较不一致。迁移后和 seed 后保留 FK 检查，不禁用 FK/唯一约束、忽略 pending model checks 或用 EnsureCreated 代替 migrations。

`run`/`layout` 仍使用完整 `LibraryQuery`，store 使用 `ToArrayAsync`，service 再逐项 availability 并过滤 ConfirmedMissing；这些基线不把全库查询称为“首20条”。另有一个独立的 `library-pages` 正确性消费者：它用 `ILibraryPagedQueryStore` 在 SQLite 过滤/既有排序后执行有界批次，再由 `LibraryPagedQueryService` 做同一 availability 后过滤并补页。该模式只证明稳定数据上的跨页等价，不把 offset/page token 说成数据库快照，也不代表桌面 UI 已接入分页。Measured factory 为显式 synthetic DB 的 ReadOnly、Pooling=false、ForeignKeys=true；setup 的 ReadWriteCreate factory 只指向新 nonce dataset。无默认配置/用户路径 fallback。

## CLI 与副作用

```text
TraceFold.Media.PerformanceProbe run --workspace <absolute TraceFold root> --run-id <id> --scales 1000,10000 --iterations 5
TraceFold.Media.PerformanceProbe layout --workspace <absolute TraceFold root> --run-id <id> --scales 1000,10000 --iterations 5
TraceFold.Media.PerformanceProbe library-pages --database <absolute-existing-db> --library-root <absolute-existing-dir> --result <absolute-new-json> --page-size <1..200>
TraceFold.Media.PerformanceProbe --help
```

`run`/`layout` 的四个选项显式提供；run-id 为 1–32 个字母/数字/连字符。scales 仅接受不重复的 1000、10000，可选一个用于有界诊断；两规模均完成才输出 `bothRequiredScalesObserved=true`。iterations 在本版固定且必须为 **5**。`run` 做库查询/详情/availability core case；`layout` 用同一冻结 P4 `LocalLibraryAvailabilityProbe.ProbeAsync` 比较根直子与16 bucket 的同文件、同内容布局。`library-pages` 对显式指定且已存在的 synthetic DB/文件库根以 ReadOnly 打开，比较完整 `SearchAsync` 与分页遍历的稳定 ID/显示名序列，并检查查询变化返回 stale cursor；它不接受默认路径，也不写入源 DB。CLI 解析、构造器与 `--help` 不创建 DB、dataset 或 Host；明确 `run`、`layout` 或 `library-pages` 才会产生对应副作用：

| 路径 | 用途与行为 |
| --- | --- |
| `.cache/performance-probe/.performance-probe-owner` | 工具 owner marker；已有目录缺失/不匹配则拒绝接管 |
| `.cache/performance-probe/<run-id>-<随机nonce>/.owner.json` | 本次新叶 owner/nonce，拒绝复用/覆盖 |
| 同叶 `scale-1000/`、`scale-10000/` | 每规模独立 synthetic.db、library/inbox/work、schema.sql、dataset-manifest.json |
| `artifacts/reports/plan-foundation-20261025/b0-core-baseline-runs/<同一leaf>/` | 全新持久 report 及 owner marker，成功/失败均保留 |

`library-pages` 只接受显式绝对 DB、文件库根和新结果路径；`run`/`layout` 的 dataset 计算路径须在显式根内并拒绝 reparse/目录逃逸，没有默认 DB。明确 run 在创建输出前还核 TEMP/TMP 指向已存在的 workspace `.cache/tmp` 新任务叶；可选 TMPDIR/SQLITE_TMPDIR 如已设置也须符合该边界，不自行改环境或创建外部 temp。没有自动清理、覆盖、重用旧 dataset、子进程、网络、模型/重图库下载、系统优先级修改或全局配置写入。失败不会重试。总 run 上限 30 分钟；每个业务 operation 2 分钟取消限额，SQL connection 默认 timeout 30 秒。取消是合作式，不使用强杀；实际超时如发生保留失败，不当释放证明。

## 两规模数据与正确性 oracle

每条记录都有独立真实小 `.bin` 文件，内容明确写 `synthetic availability placeholder`，按 scale/index 不同、SHA-256 唯一。数据库 media kind 为现有 Image 枚举，**文件不是合法图片/解码样本**，不用于导入准入、缩略图、图片解码或 UI 照片性能。每项路径合法唯一，分布在 16 个 owned bucket；全部文件应 Available。原件实际字节/摘要进入 dataset manifest 和详情期望。

index `i=1..N`：主作者 `i%10`，偶数另加作者10；主标签 `i%8`，3的倍数另加标签8；series=`i%4`，7的倍数无 series；5的倍数 DisplayName=null，余下4的倍数为 `合成中文-######`，其余为 `Synthetic item ######`。元数据版本1，创建时间为固定 UTC epoch+i秒，ID 由 scale/kind/index 确定。共11作者、4系列、9标签，保留作者/标签 ordinal。

| Case | N=1000 预期条数 | N=10000 预期条数 |
| --- | ---: | ---: |
| metadata-default | 1000 | 10000 |
| availability-all | 1000 | 10000 |
| library-default + availability | 1000 | 10000 |
| search-cjk（`合成中文`） | 200 | 2000 |
| search-filename（`synthetic-000001.bin`） | 1 | 1 |
| authors-tags-and（作者2+10、标签2+8 均须有） | 8 | 83 |
| series（系列2，排除无系列） | 214 | 2143 |
| sort-created-asc | 1000 | 10000 |
| sort-display-asc（含中英与 null fallback） | 1000 | 10000 |
| sort-filename-desc | 1000 | 10000 |
| details-first/middle/last，各一 case | 各1，index1/500/1000 | 各1，index1/5000/10000 |

共 **13 cases/scale**。先准备所有选定规模，再对所有 case 做一次 untimed correctness preflight，验证完整排序 ID 序列、每张 card 的路径/名称/时间/版本/Available 状态；详情另核原件 size/SHA、metadata owner、author/tag 顺序与 series identity/kind。任何 Unknown、缺失过滤成空、错误计数/ID/关系都直接失败。预期数先由独立序号规则计算，并与表中的固定 counts 交叉约束；不从实际查询返回值反推 oracle。

之后每 case **一个 warmup（再次验证）+五次串行 repeat**，每次取回结果后再做 untimed 正确性检查。已知会 warm EF/SQLite/OS cache，不测冷启动。展示名排序 fixture 只含 ASCII/CJK，期望 `OrdinalIgnoreCase` 与本样本的 SQLite NOCASE 顺序对应，不扩为任意 Unicode 排序结论。

准备时间与测量分开：文件写入、迁移、seed、settings、整个准备阶段分别报告；不把生成 10k 文件/DB 的时间混入查询。新 DB setup connection 对 1k 使用12 MiB、对 10k 使用32 MiB主 DB page budget；这是为当前迁移后的 schema 提供足够实际空间，不是性能阈值。每规模 payload 上限4 MiB；实际 dataset/report 加本次独立 candidate 目录的文件逻辑字节，在各准备阶段及测量前后核 **≤100 MiB**，超限即失败保留。准备前还要求64 MiB预算余量，测量前要求8 MiB证据余量，均为体积保护。candidate 必须位于显式 workspace 内；已有 .NET SDK/NuGet 缓存不纳入，但复制进 candidate 的依赖纳入。目录自身分配簇与逻辑字节不同，实际值须看运行报告；源码交付不宣称体积已经通过。

## 输出与指标解释

- `invocation.json`：真实 argv/cwd、TEMP/TMP、OS/.NET、架构、PID、原有优先级、processor count、GC 模式、Stopwatch 来源与范围。
- `input-files-before/after.json`：实际运行候选目录内全部程序集与依赖文件的字节绑定；不从冻结 caller 反推当前产品源码。不运行 Git，Git 身份为 Unknown_NotInvoked。前后漂移使结果失效。
- `binary-inputs.json`：实际载入的工具、三个产品程序集、EF/SQLite managed 程序集位置、字节、SHA、版本；SQLite native 版本另由 setup 连接记录。程序集身份不能替代受控运行的完整构建输入/输出绑定。
- `preparation-<scale>.json`、dataset 的 `schema.sql`：当前 applied migrations、实际 schema/索引/FK、SQLite/journal 模式、生成时间/字节/文件数；未改 schema/索引来追求性能。
- `case-plan.json`：每 case 固定期望数、完整有序 IDs 的 SHA 与首/中/末 selected IDs；`correctness.jsonl` 留实际 preflight/warmup 检查。
- `samples.jsonl`：原始 elapsed ticks/ms、returned count、whole-host allocated/heap/GC/working/private/CPU 边界快照；已写样本与失败样本保留。失败/取消不补造余下结果。
- `results.json`、`summary.md`：实际完成 case 的 median/p95；n=5 nearest-rank p95 就是最大样本，**small n，不是稳定尾延迟估计**。无 thresholds，不据此说产品快慢/已优化。失败另有 `first-failure.json` 和 `failure-summary.md`。

`GC.GetTotalAllocatedBytes(false)` 是全进程各托管线程的近似累计分配计数，**不含 native allocation**，适用于 availability 的 Task.Run 跨线程，但不是单次 SQL/每行专属分配。GC/工作集/private bytes 包括 fixture oracle、EF cache 与 runner 自身；只在边界采样，不是峰值。计时包含取消 wrapper/真实 operation，验证与报告序列化在计时之后；memory snapshot/结果 wrapper 的少量开销可能进入分配差值。无强制 GC、缓存清空、CPU亲和性或优先级调节。

## 冻结 runner 命令示例（本地、不分发）

以下为历史本地测量示例，**不是 fresh clone 可直接运行的脚本**：隔离 caller 项目、冻结产品 app 与旧观察叶位于维护者本地 `artifacts/`，不随仓库分发，也不应放入公开产品包。若需复现当前测量，须先在仓库内准备独立的隔离 caller 和已核验冻结产物，再将下列 `<repo-relative-path>` 占位符替换为实际相对路径；本工具不得用于重建或替换当前产品图。使用既有 SDK、NuGet 和执行器，不安装新框架/BenchmarkDotNet。每步记录真实 argv/cwd/退出码与新证据叶，失败保留首件，引用变化须新候选。从仓库根执行：

```powershell
$root = (Get-Location).Path
$project = Join-Path $root '<repo-relative-path>/ISOLATED-CALLER.csproj'
$frozenApp = Join-Path $root '<repo-relative-path>/app'
$buildProperties = @(
    "-p:TraceFoldRoot=$root"
    "-p:FrozenP4AppRoot=$frozenApp"
    '-p:ImportDirectoryBuildProps=false'
    '-p:ImportDirectoryBuildTargets=false'
)
$taskTemp = Join-Path $root '.cache/tmp/b0-RUN-ID'
[IO.Directory]::CreateDirectory($taskTemp) | Out-Null
$previousTemp = $env:TEMP; $previousTmp = $env:TMP
try {
    $env:TEMP = $taskTemp; $env:TMP = $taskTemp
    # Phase 1: restore only using existing local packages; stop if restore fails.
    dotnet restore $project --source (Join-Path $root 'apps/media-desktop/.packages') --packages (Join-Path $root 'apps/media-desktop/.packages') --ignore-failed-sources -p:NuGetAudit=false @buildProperties
    # Phase 2: only after successful restore, fresh candidate output.
    dotnet build $project --no-restore -c Release -r win-x64 -o (Join-Path $root '.cache/performance-probe/B0-NEW-CANDIDATE') @buildProperties
    # Phase 3: separately scheduled explicit execution. Do not run during phase 1/2 or product GUI/tests.
    & (Join-Path $root '.cache/performance-probe/B0-NEW-CANDIDATE/TraceFold.Media.PerformanceProbe.exe') run --workspace $root --run-id 'NEW-RUN-ID' --scales '1000,10000' --iterations 5
} finally { $env:TEMP = $previousTemp; $env:TMP = $previousTmp }
```

将三个 phase 分开排槽、逐步核实际 terminal；上例不意味着允许一次整块自动运行。离线缺包/编译失败交维护者修复，不升级 SDK、不扩大产品内部 API。单纯 build 不是 baseline 运行；此工具是显式 console observation runner，运行 JSON 不等同于测试套件通过，若另安排现有测试执行器则照原约定保存 TRX。单次观察只代表该次 warm core-only 数据，不是完整 B0、性能阈值或产品 SLA。

参考：[Microsoft.Data.Sqlite type mapping](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/types)、[EF Core migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)、[GC allocation scope](https://learn.microsoft.com/en-us/dotnet/api/system.gc.gettotalallocatedbytes)。公开产品 API 与 schema 以当前源码和后续 runner 的实际 source/binary binding 为准。
