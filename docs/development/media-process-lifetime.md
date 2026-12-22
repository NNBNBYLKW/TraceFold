# 媒体子进程生命周期

生产媒体入口为 [FfmpegMediaTool](../../apps/media-desktop/src/TraceFold.Media.Infrastructure/MediaTools/FfmpegMediaTool.cs)。FFmpeg 执行、可用性版本读取和 FFprobe 捕获共用启动接缝：Windows 上先通过 [OwnedProcessJob](../../apps/media-desktop/src/TraceFold.Media.Infrastructure/Processes/OwnedProcessJob.cs) 创建带 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 的匿名 Job，再启动本次持有的 `Process`，成功后立即 Assign，之后才注册取消、读取双流和通知进度。Job 创建或 Assign 失败不会继续无 Job 执行；仅尝试终止并观察本次已成功启动的确切进程及其 owned tree。非 Windows 保持无 Windows Job 的原入口行为。

Job helper 复用 [诊断执行器](../../apps/media-desktop/src/TraceFold.Media.Infrastructure/Diagnostics/ProcessingToolDiagnosticProbe.cs) 原有 Native 实现；类型初始化和消费者构造不执行 Native 操作。诊断的 ID、文本、选择和原有超时/清理逻辑保持不变。整个主应用、用户打开的软件和未知残留进程均不属于这些 Job，不按进程名发现或终止目标。

生产入口在取消、超时、Assign 或流/进度回调失败时尝试结束 owned tree，并以同一个持有的 `Process` 等待根进程退出；该等待不使用调用者的取消或执行超时。随后关闭 Job，再有界排空双流，清理异常保留在原异常的 `Data` 中。启动失败仍映射既有 `processing.tool_unavailable`；FFprobe 和可用性检查保留各自原错误码。捕获超时/取消的异常映射以原失败作为 inner exception。根退出观察结果记录为 `processing.owned_process.exit_observed`；观察失败时是 `false`，不得把 Job 关闭或异常返回写成已停止。该字段是根进程观察事实，不是整个进程树写入停止的证明。

## 范围与未验证项

`Process.Start` 到 `AssignProcessToJobObject` 之间仍有小窗口；这里没有 suspended-launch 协议。关闭 Job 到成员真实退出也存在时序，且不能由根进程退出推断所有后代都已退出。父进程崩溃、这一窗口中产生的子进程以及完整媒体写入停止行为仍须单独验证。Windows Job 的创建、关联、继承和关闭语义参考[微软官方文档](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)；这些语义不是本项目的实测证据。

相关测试定义包括：

- [FfmpegOwnedProcessTests](../../apps/media-desktop/tests/TraceFold.Media.Infrastructure.Tests/MediaTools/FfmpegOwnedProcessTests.cs)：预取消不尝试启动；实际 FFmpeg 的进度回调失败保留原异常，返回前观察根退出，并检查隔离输出可被独占打开。后者标有 `Requires=WindowsNativeFfmpeg`，沿用现有集成测试的显式已安装工具位置，不自动下载。
- [OwnedProcessJobTests](../../apps/media-desktop/tests/TraceFold.Media.Infrastructure.Tests/Processes/OwnedProcessJobTests.cs)：Windows 隔离子进程先以 stdin 阻塞、明确 ready，再关闭其 Job 并实际等待同一个 held Process 退出。标有 `Requires=WindowsNativeJob`，不是 parent-crash 测试。Trait 仅供筛选，不是自动运行授权。
- 既有 FFmpeg 集成和诊断测试继续覆盖正常输出、双流、取消、超时及稳定错误码；结果须按各自受测输入和运行记录分层，不能直接套用。

后续 owned parent-crash 验证需要另授 Windows Native/child/parent termination 运行范围。使用全新隔离目录与确定输入，保存 parent 和 child 的 held 身份、ready/Assigned 时点、首败及原始结果；只终止该夹具 parent，分别观察 child 退出、输出句柄释放与写入是否继续，再清理确切 owned 对象。不得复用用户资料、扩展 Support 隐藏模式或将 Job Dispose 单独作为通过条件。Start→Assign 竞态和 Assign 故障注入另设明确场景，不能用正常关闭用例代替。
