# 本地只读自动化接口

当前源码提供协议 v1 的三个显式方法：`context.get`、`search.query` 和
`softwareImports.recent`。Application 层的协议、流编解码、查询处理器及
CLI 源码已实现；Desktop 已在源码接入实际
`CurrentHostInteropReadUseFactory`。`softwareImports.recent` 复用同一
Host 会话的 `IRecentSoftwareImportService`，不新增数据库或写入能力。
协议、流编解码、查询处理器和 CLI 测试按层覆盖内存、同进程 owned 管道、真实 CLI child 与旧 CLI 兼容输入；支持的公开方法为 `context.get`、`search.query` 和 `softwareImports.recent`。这些结果只证明各自受控层，不证明真实主 Host 的完整数据库授权链、Console Ctrl+C、用户资料库、生产空间或完整失败矩阵。

## 当前 Host 与授权

外接默认关闭。用户必须在当前已运行的主 Host 中明确启用，明确撤销或复制连接信息。Composition 以 lazy factory 绑定所选 `JsonRootClaimCoordinator`、actual managed lease 和 same-Host `AppDataPaths`；`CurrentHostInteropReadUseFactory` 构造不需要 `IDbContextFactory`，不做构造 IO。主 Host 或迁移 target Host 的 `IHost.StartAsync` 成功后，App 才调用 `MarkHostReady`。无 managed context 的 legacy/unassigned 路径保持 Unavailable，不创建 managed 身份、不另开数据库寻找目标、不推断前台窗口。

Enable 在创建 grant 前先 `AcquireAsync` actual `IInteropReadHostUse`、`EnsureActive`、读取其 binding，并关闭该校验 use；只有 `CloseConfirmed` 才能继续创建 grant。close failure/unknown 保留同一实际对象，不能以 session 数为零冒 drain。`CreatedManagedLease.Context` / `Reference` 仍是快照，读取成功或引用一致不证明 owner 活跃；App session 接口和 binding DTO 本身也不是 capability。

每请求先验证 token、instance/session/space 和 expiry，再 Acquire fresh use，并比较完整 `InteropReadHostBinding`：SpaceId、`WriterSessionReference`、data-root identity、descriptor SHA、DB physical identity 和内部 DB path。session 在 same-Host `IUnifiedSearchService` 执行期间始终持有该 use；实际 use 关闭且 `CloseConfirmed` 后才 `EndSession`。未知关闭由 App handler pending / access retained 保存同一对象重试。此 binding 留在内部，不导出 DB path，也不以 metadata hash 或 stub 替代 live owner/use。查询仍复用同 Host DI 的 SearchService，没有第二 DB 或 SQL 实现；以上是当前源码顺序，尚无这条真实链的运行证明。

`IInteropReadSessionProvider.AcquireAsync` 验证凭据和目标，并返回该同一 Host 的 `IInteropReadSession`。会话的 `SearchService` 必须来自该 Host 的 DI；上下文 DTO、SpaceId、路径、端点名称和管道 ACL 都不是业务授权。`EnsureActive()` 在调用前后核实际有效性；撤销、过期、Host 关闭均须取消 `Lifetime` 并等待实际在途请求关闭，再释放真实 use。提供者取得 use 后若返回失败，仍由提供者持有并关闭该实际资源。

`InteropQueryHandler` 串行执行，关闭先封住入口，再取消并加入在途操作。调用返回后也核关闭状态，不能仅依赖异步取消回调已经传播到 linked token。若 session 关闭失败，保留该对象、首败与 cleanup 异常，阻止下一次获取；`DisposeAsync` 重试同一对象，未知关闭不能宣称 drain。协议保留首败 `error.code`，并以 `cleanupUnknown: true` 表明收尾不确定，不将取消或 cleanup 替换为成功。

取消回调传播窗口是与源码及 `CancelAsync` API 一致的静态机制解释；旧轮
首败没有捕获精确线程事件时序，该时序仍为 `Unknown`。当前撤销中途读取
回归要求返回稳定的 `interop.revoked`；普通关闭仍由 `interop.closing`
表达。

令牌由显式 `InteropToken.Create()` 生成：32 随机字节、无 padding 的规范 Base64URL，固定 43 字符。令牌只在内存和认证帧中使用，最长授权时间 15 分钟；新启用、撤销或进程重启不能恢复旧 grant。CLI 仅从有界标准输入接收令牌，允许末尾 LF/CRLF 后 EOF；不使用 argv、环境变量、路径、日志或落盘文件。常规诊断和截图不得展示令牌；响应不回显凭据。`InteropRequest.ToString()` 固定隐藏内容，不能据此允许记录请求对象的属性或原始 JSON。

## 线协议与预算

端点必须由用户明确选择，格式为 `tracefold-read-v1-{instanceId:N}`，仅本机。server/client 使用 `System.IO.Pipes` 的 `Asynchronous | CurrentUserOnly`；Windows 下不同提升级别可能无法互通，这个 OS 检查仍不替代 token 和 Host 业务授权。每个连接仅一问一答，使用 byte stream；编码器不拥有、不创建或关闭传入的流。

每帧为四字节 **unsigned big-endian** UTF-8 JSON 长度，随后为恰好该长度的 JSON 字节。先拒绝零长度或超预算 header，再分配 body；不整流读入。请求最多 16 KiB、响应最多 256 KiB、JSON depth 8、每对象最多 32 属性、每数组最多 500 项、总节点最多 12000。重复属性、未知属性、无效类型及缺失必要请求字段拒绝。响应序列化也在固定容量内存中执行，溢出返回 `interop.response_too_large`，不输出截断 JSON。

连接时限 3 秒；单次 frame、stdin 和处理请求时限均为 10 秒，传输 Host 还须施加整个请求总时限。Application 处理器最多一个在途请求，其余返回 `interop.busy`；server 需限制连接数量和等待者，不能先无界接入再依赖处理器串行门。超时请求仍须真实完成/关闭后才归还所持资源。

JSON 使用 camelCase。必要请求字段是 `version`（整数 1）、`requestId`、
`method`、`instanceId`、`sessionId`、`spaceId`、`token`；四个 ID 均为
非空 GUID。`context.get` 不接受非空的 `query`/`limit`；旧 v1 客户端
显式发送这两个字段为 `null` 时仍兼容。`search.query` 的 `query` 可为空，
最长 256 UTF-16 code units；`limit` 可省略，默认每组 20、范围 1–100。
`softwareImports.recent` 不接受 `query`，`limit` 可省略、范围 1–20。

响应为 `version`、`requestId`，以及恰好一个非空 `context`、`search`、
`softwareImports` 或 `error`。当 `softwareImports` 不为本次成功响应时，
该属性不写出，旧 `context.get`、`search.query` 和错误响应保持原形状。
失败解析无法取得 request ID 时可返回空 GUID；不打印异常堆栈、原始请求或
底层异常消息。CLI stdout 只允许一个协议 JSON 对象；它先核请求方法与对应
payload、request/instance/session/space 对应关系，并禁止向输出回显输入
令牌，再输出 `InteropWireCodec.EncodeResponse` 的 JSON 字节。诊断不得
污染 stdout。

稳定错误包括 `interop.invalid_request`、`unsupported_version`、`unsupported_method`、`frame_too_large`、`unavailable`、`unauthorized`、`wrong_instance`、`wrong_space`、`expired`、`revoked`、`closing`、`busy`、`cancelled`、`timed_out`、`query_failed`、`response_too_large`、`close_unknown`，各后缀均带 `interop.` 前缀。不包含 SQL、Shell、任意文件、写入、打开、播放或导出租约的方法。

## 返回值与搜索语义

`context.get` 返回 protocol/application version、instance/session ID、明确 managed SpaceId、到期时间，以及 `context.get` / `search.query` 两个只读能力名；不返回 root、DB 路径、物理身份、lease 或 token。

`search.query` 只调用该会话同 Host 的 `IUnifiedSearchService.SubmitAsync(text, ct)`。导航身份为 `(Group, Id)`；Library/Inbox 的真实 metadata version 保留，taxonomy 没有 mutation version，保持 `null`。返回类型、可用性、Inbox 状态、taxonomy 类型、引用数和 entry kind 是观察值，不是打开或修改权限。

`softwareImports.recent` 按当前空间的最近发起顺序最多返回 20 条稳定投影。
每行公开导入操作 ID、可用时的 package/可导航 asset ID、创建/提交时间、
四态 `CommittedConfirmed` / `NonTerminal` / `Blocked` / `Unconfirmed`、
稳定错误与问题码，以及当前已登记软件显示名。显示名和错误码有独立长度
上限及截断标记；集合用 `HasMore` 和 `ProjectionTruncated` 区分服务本身
还有更多与本次外部 limit 造成的裁剪。不导出源路径、intent、文件系统
枚举、SQL、原始异常、软件启动或任何写操作。

五组 Library、Inbox、Authors、Series、Tags 保留原 `Status`、`ErrorCode`、nullable `HasMore`。Failed/NotRequested 不能映射成功空组或 `HasMore=false`。外部 `limit` 仅裁剪已有服务返回的每组结果，独立报告 `ProjectionTruncated`；即使原 `HasMore=false`，投影仍可能截断。显示名最多 512 code units，保 Unicode surrogate 边界，`DisplayNameTruncated` 明示字段裁剪。QueryText、ActualFilename 和底层路径不作为额外字段导出。

现有统一搜索没有 per-call limit；此限制不改变 Host 的全局配置，也不保证底层 SQL/扫描/内存有界。跨组查询不是原子快照。重新索引、UI 导航或其它产品能力不由这份协议推定。

## 源码与验证边界

- `apps/media-desktop/src/TraceFold.Media.Application/Interop/`：契约、token、frame codec、查询处理器。
- `apps/media-desktop/tests/TraceFold.Media.Application.Tests/Interop/InteropWireCodecTests.cs`：BCL JSON、字节/字符串、MemoryStream、CTS；包含旧 nullable request 与严格旧响应形状回归，无真实 stdin/管道/文件/Host。
- `apps/media-desktop/tests/TraceFold.Media.Application.Tests/Interop/InteropQueryHandlerTests.cs`：内存 session/search/import 替身、TaskCompletionSource、取消及关闭重试；覆盖四态、空结果、limit/截断和撤销中途取消。替身不证明 OS 或 managed lease 授权。
- `apps/media-desktop/tools/TraceFold.Cli/`：参数、stdin、客户端及响应安全投影源码；CLI 通过命名管道执行 `context.get`、`search.query` 与 `softwareImports.recent`，并只输出安全摘要。
- `Invoke-ReadOnlySearch.ps1` / `Launch-ReadOnlyKeywordSearch.cmd`：普通用户的单次隐藏连接粘贴与同终端任意关键词循环；每次查询使用新 `requestId`，只打印分组摘要和稳定错误，不落结果文件。只有完整成功且零条时才打印“无命中”；Partial/Truncated/单独 `HasMore` 显示当前返回条数及不完整原因。包模式先验证 manifest/CLI/依赖再读连接；只有 `-SelfTest` 可改用合成测试 CLI。
- `apps/media-desktop/tests/TraceFold.Cli.Tests/`：内存与同进程 owned endpoint 管道覆盖三方法 payload 对应、凭据不回显、无命中和错误边界；不证明真实 Host/provider、数据库或 GUI。
- `apps/media-desktop/src/TraceFold.Media.Application/Spaces/InteropReadHostUseContracts.cs` 与 `apps/media-desktop/src/TraceFold.Media.Infrastructure/Interop/CurrentHostInteropReadUseFactory.cs`：host-use 契约及 selected coordinator/managed lease 适配源码。
- Desktop `Interop/ReadOnlyIpcAccessService.cs` / `ReadOnlyIpcContracts.cs`：覆盖 HostNotReady、禁用关闭、绑定变化、请求关闭未知重试、跨空间拒绝、服务同一实例和读取中撤销；独立命名管道测试使用真实 current-user pipe，但不替代真实 managed owner、数据库 pin、Host drain 或用户授权链。

应用层、CLI、合成端点、桌面与真实 Host 结果相互分层，不合并为端到端通过。真实 Console 取消、真实用户库、生产空间、完整并发/关闭/撤销/drain 故障矩阵以及成功提供真实只读连接的完整链路仍需受控验证。

编解码依据 [System.Text.Json 非映射成员处理](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/missing-members) 与 [JsonDocumentOptions.MaxDepth](https://learn.microsoft.com/en-us/dotnet/api/system.text.json.jsondocumentoptions.maxdepth)；管道选项依据 [PipeOptions](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.pipeoptions)。这些平台规则不代替真实链验证。
