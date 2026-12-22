# 创建全新空白 managed 空间

业务入口为 [IManagedSpaceCreationService](../../apps/media-desktop/src/TraceFold.Media.Application/Spaces/ManagedSpaceCreationServiceContracts.cs) 和 [ManagedSpaceCreationService](../../apps/media-desktop/src/TraceFold.Media.Infrastructure/Persistence/ManagedSpaceCreationService.cs)。这是给用户界面调用的服务；本切片没有修改现有 DI、增加 CLI 或启动 Host/worker。界面组合层传入既有 `IManagedSpaceCreator`，再绑定 `IManagedSpaceCreationService`。服务构造只保存依赖；默认 identity probe 仅构造现有 `Win32RootIdentityResolver`，不读取用户 catalog、调用生产 factory 或执行 Native。

请求只有 `DisplayName`、绝对 `ParentDirectory`、单个目录名 `DirectoryName` 和明确的 `NamespaceIntent`：

- `ExistingNamespace` 只调用现有 creator 的 `CreateManagedAsync`。namespace 缺失、损坏或未知不会自动转为 bootstrap。
- `BootstrapNewNamespace` 明确调用 `BootstrapAndCreateManagedAsync`。调用者须依据现有 namespace 契约独立选择首次初始化意图；Missing 本身不是“从未初始化”的证明。
- `Unknown` 被拒绝。界面不需要也不能提供目标 SpaceId；内部 descriptor 的 ID 只是模板，结果 `SpaceId` 始终来自 creator 返回的 initializer lease 的 `Context`。

## 初始化与关闭顺序

creator 是目录、descriptor、登记及 initializer lease 的唯一来源。返回 lease 后，服务用现有 identity probe 核对父目录、真实 root、七个固定角色的 canonical 路径和物理祖先关系，保留身份句柄。它还核对 descriptor 原字节/hash，并复用 `SpaceCreationIntent` 的读取契约要求明确的 incomplete 状态；Missing/Unknown/已 ready 都不作为新库初始化许可。`ManagedSpaceDirectorySettingsBoundary` 校验并返回固定 `inbox/library/work` 文件夹。

root 只允许 creator 的固定目录、`space.json` 和 `space.initialization`；所有角色目录须为空。已有 `database/space.db` 或未知内容会被拒绝并保留。服务以 `FileMode.CreateNew` 明确创建本次新 DB 文件，关闭创建句柄后复用现有 reparse guard 检查数据库路径，再以 `Pooling=false;Mode=ReadWrite` 打开它，复用当前 `MediaDesktopDbContext` 的迁移，不调用 `EnsureCreated` 或引入另一套 schema。正常 managed 运行的 `ReadWrite` 规则保持不变；目录身份与 cooperative lease 不构成对任意外部非协作写入者的 OS 沙箱。

迁移后只写一条当前模型的初始设置：固定角色路径、自动扫描关闭、页面周期核对关闭，两种间隔均为现有默认值。context、SQLite connection 和本次创建文件句柄按反序显式释放；关闭失败或关闭状态无法确认时不调用 Complete。确认本次创建产生的 writers 关闭后，才调用同一个 creator 的 `CompleteInitializationAsync`，读回 ready 状态，再释放 identity guards 和 initializer lease。只有这一整条链成功才返回 `ManagedSpaceCreationResult.Ready=true`。

EF 迁移与 SQLite 连接模式语义分别参考[微软迁移文档](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)和[连接字符串文档](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/connection-strings)。这里仅对 creator 刚创建并持有初始化 lease 的全新根应用既有迁移，不迁移或替换旧库，也不切换当前 live 空间。

## 失败事实与界面消费

失败抛 `ManagedSpaceCreationServiceException`。界面使用稳定 `Code`（`space.creation.failed` 或 `space.creation.cancelled`）与 `Facts`，不要直接显示原异常消息。取消分类接受直接的 `OperationCanceledException`，或沿 creator 的 typed receipt 及其 aggregate 首个主因识别取消；不根据调用 token 已取消泛化其他失败，也不扫描后续 cleanup 中的 OCE。`PrimaryFailure` 保留完整原异常/receipt，其登记、路径与内部主因/cleanup 结构不被展开替换；服务自己的后续释放错误仍单列于 `CleanupFailures`。Task 对外是携带事实的失败任务，界面据 Code 识别取消，不能要求 `PrimaryFailure` 顶层一定是 OCE。

`Facts` 包含失败阶段、实际返回的 Context、登记状态、journal 初始化状态、本次创建 writers 是否已关闭、lease 是否已释放及确切 `KnownOwnedPaths`。creator 的类型化失败回执中的登记 committed/未 committed/unknown 与已知路径被保留；未收到类型化回执时不推断“未提交”。Complete 可能已写 ready 后才报告错误，或 ready 后 lease 释放失败，此时记录实际初始化状态，但本次 `Ready` 仍为 false。关闭或释放失败时相应 nullable 事实为 unknown；未返回 lease 时 release 也未确认。额外 ready 观察错误独立保存在 `InitializationObservationFailure`。

不自动删除目录、DB、未知内容、journal 或登记。失败现场保留供显式后续诊断，已知 owned 路径清单不构成自动清理授权，也不承诺列出 creator 内部全部临时元数据路径。构造服务和本业务创建都不执行生产 catalog factory，不扫描或操作用户旧 root、原件或旧数据库。

## 验证范围

[测试定义](../../apps/media-desktop/tests/TraceFold.Media.Infrastructure.Tests/Persistence/ManagedSpaceCreationServiceTests.cs) 覆盖创建、迁移后设置写入、故障注入、取消与释放。`OwnedFilesystemSqliteWithFakeCreator` 族使用真实迁移/设置与显式假 creator、lease、身份快照，不能作为 OS 归属证明；`OwnedFilesystemSqliteAndWindowsNative` 族使用真实 coordinator/resolver，覆盖创建后的普通打开及 existing-intent 缺失 namespace 拒绝。

外层运行从仓库根开始；定义从受测程序集向上定位带 `.git` 及实际源码目录的 workspace，不依赖 testhost 的当前目录，也不回退用户 profile/TEMP。测试只写入本次新建的隔离 fixture 叶并保留成功/首败现场，不访问生产 LocalAppData catalog 或用户 DB，不自动 cleanup。fixture-only command interceptor 仅用于 SQL 迁移/设置失败及取消测试，不是用户配置项。界面接线、实际 Native/SQLite 运行、取消与释放故障仍需独立受控验证，源码和假件结果不能替代实际 Ready/open 验收。
