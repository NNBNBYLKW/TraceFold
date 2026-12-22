# Windows software launch process owner

`WindowsSoftwareLaunchCommandLine` is a pure Windows argv formatter. It preserves raw
Unicode, quotes empty/whitespace/quote arguments, escapes backslashes before quotes, and
doubles trailing backslashes before the closing quote. Production launch does not invoke
a shell, infer an `.exe`, use `RunAs`, inherit handles, or search `PATH`.

`WindowsSoftwareLaunchProcessFactory` calls `CreateProcessW` with an explicit
`lpApplicationName`, explicit working directory, immutable command line, and
`CREATE_SUSPENDED`. A private unnamed Job is created and, where supported, has a completion
port associated before any process is assigned. The Job does not use
`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` and does not set breakaway permission. The exact
suspended process is assigned before its one resume attempt.

The managed infrastructure registration path wires the managed catalog, private
managed Host-use factory, Windows process factory, producer, and narrow launch
service only when the supplied lease is an `IManagedSpaceOperations` instance.
The default and legacy paths do not register a launcher. Dependency-injection
resolution and all of these constructors are inert; no Host, database, file,
process, Job, UI or Native operation occurs until a start request enters the
producer.

`SoftwareLaunchService` retains a strong owner per `LaunchId`. `CloseAsync`
seals new starts, joins/cleans the retained owners, and reports any owners that
remain active or unknown; it never kills or restarts a running process.
`DisposeAsync` uses the same close path. An empty owner set proves only that
these software-launch owners were released, not that all writers stopped.
After a real owned run is registered, `StartAsync` starts one service-owned
observation task that is independent of the request token and caller-held
result. Its state is available by `LaunchId`; completed Unknown or faulted
observations require an explicit bounded retry rather than polling, restarting
or killing the process. The first primary failure and subsequent cleanup
failures remain attached to that `LaunchId`'s observation history even if a
later explicit retry reaches a released terminal owner.
`CloseAsync.Failures` contains only failures unresolved by that close attempt.
Resolved historical failures remain queryable through the observation history
and do not by themselves keep a successfully released owner active.
A retained child must expose an explicit close acknowledgement; a plain
`IAsyncDisposable` returning successfully is not treated as proof that the
child or its parent Host is closed.
`ISoftwareLaunchRun.ProcessMetadataBinding` exposes the run's immutable actual
process metadata separately from durable ledger history, which may legitimately
remain `null` until a later transition establishes the binding.

Completion-port messages are notifications, not a complete event log. Exit observation
therefore requires the retained root process handle to signal and the retained Job to
report `ActiveProcesses == 0`. Root exit alone is not whole-tree exit. Cancellation,
closing a handle, a Host stop, PID reuse, a Job name, or a missing completion message is
not exit evidence.

Every owned kernel handle records the actual `ReleaseHandle` result. A false
`CloseHandle` result retains the first Win32 error and the same handle owner; setting the
`SafeHandle` closed state or observing a later no-op Dispose does not turn that failure
into a successful close acknowledgement. Factory-local handles left after a failed or
partial create follow the same rule and remain with the returned retained owner.

Only an exact-owned suspended root that has never received a resume attempt may be
terminated as a startup failure, followed by an actual root/Job wait. Ambiguous creation,
assignment or resume remains Unknown and retains the process/Job owner. Running processes
are never automatically killed by this component.

Official references checked for the implementation boundary:

- <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw>
- <https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_associate_completion_port>
- <https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-createjobobjectw>
- <https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-assignprocesstojobobject>
- <https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-queryinformationjobobject>
- <https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-resumethread>
- <https://learn.microsoft.com/en-us/windows/win32/procthread/nested-jobs>
