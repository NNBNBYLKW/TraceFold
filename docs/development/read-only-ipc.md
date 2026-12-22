# 外部只读连接

该切片只允许当前正在运行的托管空间 Host 通过本机命名管道提供
`context.get`、`search.query`、`softwareImports.recent` 和
`processingJobs.get`。它不是新的
Host、数据库或前台目标选择入口；legacy 空间没有 managed context，明确
显示为不可用。

## 用户入口

在“设置 → 外部只读连接”中，用户必须显式选择：

- 启用只读连接：创建当前进程内的短期 grant，默认最长 15 分钟。
- 立即撤销：取消 grant 和活动请求，并等待已取得的使用真正关闭。
- 复制连接信息：只有该显式动作会把本机 endpoint、instance/session/space 标识和 43 字符 token 放入剪贴板。

普通状态、自动诊断、日志和截图字段不显示 token。token 只存在于当前进程内存和用户主动复制的连接信息中，不写入磁盘、argv、路径或响应回显。

消费该连接信息的 CLI 源码位于 `apps/media-desktop/tools/TraceFold.Cli/`。
`Program` 安装 Ctrl+C 取消处理并调用 `CliApplication.RunAsync`；后者接受
一个不含 token 的 `--request` JSON 参数，使用
`InteropToken.ReadFromStandardInputAsync` 的 43-byte 有界 stdin 语义读取
token，再经 current-user-only 异步命名管道发送请求。token 不进入 argv、
环境变量、路径、文件或日志；stdout 最多输出一个协议 JSON。

`ReadOnlyConnectionInfo.ps1` 对用户显式粘贴的连接信息执行精确 schema、
重复/未知字段、endpoint/instance、双重能力顺序、token 格式和到期时间
校验。它只返回进程内对象，`ToString()` 固定隐去 token。当前 P4 证据中的
合成连接解析实际 12/12 通过（正例、脱敏及 10 个负例）；PS7 与 Windows PowerShell 5.1
均完成语法解析。已有隔离真实桌面用户经显式启用/复制和掩码 helper 完成一次
`context.get`：响应 SpaceId 与同一隔离 host 一致、`error=null`、CLI 退出 `0`。
该回执只覆盖这一正向路径；真实 Console Ctrl+C 仍为单独未执行项。

“复制连接信息”产生的是授权/连接描述 JSON，不是可直接传给 CLI 的 `--request`。调用方必须另建含 `requestId` 和受支持 `method` 的请求，沿用其中的 instance/session/space 标识，并且只把 token 送入 CLI 的有界 stdin；不要把整份连接信息粘贴为 argv 请求。

日常关键词查询入口为包内
`Launch-ReadOnlyKeywordSearch.cmd`，它调用
`Invoke-ReadOnlySearch.ps1`。普通交互会先校验内容清单、解析器、冻结 CLI
及运行依赖，再显示一次隐藏连接粘贴；之后用户可在同一终端反复输入任意
关键词，输入 `:q` 结束。每次查询使用新的非敏感 `requestId`，token 只进入
CLI 子进程 stdin，不进入 argv、请求 JSON、环境变量、路径、结果文件或日志。
工具不读取剪贴板、不自动发现 Host，也不把结果保存到文件。

终端摘要按“正式文件库、待入库、作者、系列、标签”显示命中数、名称和稳定
ID。只有五组完整成功且总数为零时才显示“结果：无命中”；Partial 即使当前
零条也显示“仍有未完成分组”，Truncated/单独 `HasMore` 显示“仍有更多结果
或截断内容”。部分或截断结果不得显示成完整成功，也不得把“当前返回 N 条”
当作完整总数。`interop.revoked` 等稳定错误继续显式展示。普通
标准输入被重定向或以 EOF 结束时会稳定退出，不进入空关键词循环。

`-VerifyOnly` 与 `-PrepareOnly` 只核包布局，不读取连接或联系 Host。
`-SelfTest` 是唯一允许指定另一 CLI 目录的模式；它把真实 Release CLI 作为
外部子进程连接到 owned 合成 current-user pipe，覆盖命中、空结果、中文特殊
字符、部分失败、部分失败且零条、单独 hasMore 且零条、截断、撤销、8 个不同
requestId 以及 token 不进入 argv/输出。

## 协议

实现位置：

- `apps/media-desktop/src/TraceFold.Media.Application/Interop/InteropContracts.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Interop/InteropWireCodec.cs`
- `apps/media-desktop/src/TraceFold.Media.Application/Interop/InteropQueryHandler.cs`
- `apps/media-desktop/src/TraceFold.Media.Desktop/Interop/`

已固定的边界：

- endpoint：`tracefold-read-v1-{instance-N}`。
- Windows named pipe：`PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`。
- 同一 Windows 用户但不同 elevation/integrity 仍可能无法连接；该 ACL 结果是 transport 条件，不替代 token/Host grant。
- 每个连接一个 4 字节 big-endian 长度前缀加 UTF-8 JSON；请求上限 16 KiB，响应上限 256 KiB。
- 单 Host 串行接受，单连接串行处理；客户端连接时限 3 秒，请求时限 10 秒。
- `context.get` 只返回协议版本、应用版本、instance/session/space 标识、到期时间和两个基础只读能力，不返回 lease、DB 路径或 root 路径。`softwareImports.recent` 是同一 Host 会话上的显式方法扩展，不改变 `context.get` 的固定两项能力数组。
- `search.query` 只调用当前 Host DI 中同一个 `IUnifiedSearchService`。外部 `limit` 仅作逐组有界投影，保留原始 `HasMore`、失败组和稳定错误码，并显式报告投影截断；不修改 Host 全局限制。
- `softwareImports.recent` 只调用当前 Host DI 中同一个
  `IRecentSoftwareImportService`，最多返回最近 20 条。公开字段仅包括导入
  操作、稳定软件包/可导航资产 ID、时间、四态结果、稳定错误/问题码和当前
  软件显示名；不返回源路径、SQL、原始异常或 token。
- `processingJobs.get` 只接受一个显式、非空 `jobId`，调用当前 Host DI 中同一个
  `IPreprocessingHistoryService.FindByJobIdAsync`。它不能枚举任务；成功结果只
  返回同一精确 JobId、可信状态枚举、可空尝试号和 0–100 的可空进度。内部步骤、
  错误文本、问题文本、媒体名、收件/输出路径、时间明细和原始异常都不外发。
  合法状态不会因同一旧行中的自由文本长度/内容而不可显示；Host 与 CLI 都会复核
  返回 JobId 等于请求 JobId。
- 设置页在“启用只读连接”之前的中英文说明明确列出按已知作业 ID 查询处理结果。
  新方法需要本版本新进程创建的 grant；旧进程的 grant/token 不跨重启复用。
- 无 SQL、Shell、任意文件、写入、打开或播放方法。

## Host 绑定与生命周期

Desktop provider 必须同时持有：

- 当前 Host 的随机 instance ID 和 session ID；
- 真实的 live managed `IRootClaimLease` 对象；
- 对应 space、root identity、descriptor SHA-256 和当前 DB binding；
- 内存中的 grant 到期时间与 token 哈希比较。

DTO、SpaceId、路径、pipe 名或 CurrentUserOnly ACL 本身都不是业务授权。启用后，provider 只从这一 exact Host 返回 `IInteropReadSession`；`SearchService` 必须是同一 Host DI 的实例。

撤销、到期、Host 关闭和迁移 sealing 都会取消 grant/session。关闭方等待 handler 和 provider 的精确 use 释放后才允许释放 Host/lease。任何不确定的 session close 保持同一对象可达并在后续关闭中重试，不以超时伪造 drained。

## 当前限制

- `ReadOnlyIpcProviderTests`：内存 `InteropWireCodec`、fake search/import 与 fake listener，覆盖同一 Host 的 search/import、四态与空结果、跨空间拒绝、读取中撤销、target 拒绝、撤销等待和 expiry/close。
- `ReadOnlyIpcViewModelTests`：显式 enable/copy/revoke，确认 token 只进入复制文本，不进入状态文本。
- `ReadOnlyIpcStructureTests`：Settings 入口、CurrentUserOnly/串行 transport、Composition 单 owner 及双语资源。
- `ReadOnlyIpcNamedPipeTransportTests`：真实 current-user named pipe 的无 Host/DB transport 定义。
- `apps/media-desktop/tests/TraceFold.Cli.Tests/`：参数、有限 stdin、四种响应方法、应用编排、响应安全与 named-pipe client；该层不推定真实 Host/provider、DB、Console 取消或 GUI。

## 运行边界

- 真实 Release CLI 子进程可连接 owned synthetic current-user pipe，覆盖 `context.get`、`search.query`、`softwareImports.recent`、旧请求/响应形状、凭据不回显和失败路径。
- 隔离真实桌面只覆盖有限正向读取回执，不能补齐用户库或完整并发矩阵。真实 Console Ctrl+C、指定 Desktop 命名管道测试、真实用户资料库/生产空间、完整撤销与 drain 故障矩阵以及其它界面路径仍需各自受控验证。
- 旧 CLI 实物可接收当前 codec 生成的旧形状响应，当前 codec 接受旧客户端显式 `query:null,limit:null`；这种兼容不代表真实 Host 授权链或完整端到端链已验收。
