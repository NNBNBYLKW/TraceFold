using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// CreateProcessW/CREATE_SUSPENDED adapter with a non-kill, non-breakaway Job.
/// Construction is inert; the private verified-start bridge admits the first
/// OS call only through CreateSuspendedAsync.
/// It never uses a shell, default .exe lookup, RunAs, breakaway, kill-on-close or
/// process-name discovery.
/// </summary>
public sealed class WindowsSoftwareLaunchProcessFactory
    : ISoftwareLaunchNativeProcessFactory
{
    private const uint CreateSuspendedFlag = 0x00000004;
    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 258;
    private const int JobObjectBasicAccountingInformationClass = 1;
    private const int JobObjectAssociateCompletionPortInformationClass = 7;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public async ValueTask<SoftwareLaunchNativeCreateResult> CreateSuspendedAsync(
        SoftwareLaunchNativeStartRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return new(SoftwareLaunchNativeCreationKnowledge.Unsupported,
                null, null, "software.launch.native_windows_required",
                ProcessLifetimeResolved: true);
        }
        return await ManagedSoftwareLaunchHostUseFactory
            .RunVerifiedNativeStartAsync(request,
                static (authorization, token) =>
                    new ValueTask<SoftwareLaunchNativeCreateResult>(
                        CreateSuspendedCore(authorization, token)),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static SoftwareLaunchNativeCreateResult CreateSuspendedCore(
        SoftwareLaunchNativeAuthorization authorization,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        cancellationToken.ThrowIfCancellationRequested();
        SoftwareLaunchVerifiedTarget target = authorization.Target;
        if (!Path.IsPathFullyQualified(target.ExecutablePath)
            || !Path.IsPathFullyQualified(target.WorkingDirectoryPath)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetExtension(target.ExecutablePath), ".exe"))
        {
            return new(SoftwareLaunchNativeCreationKnowledge.Unsupported,
                null, null, "software.launch.native_path_invalid",
                ProcessLifetimeResolved: true);
        }

        OwnedKernelHandle? job = null;
        OwnedKernelHandle? completion = null;
        OwnedKernelHandle? process = null;
        OwnedKernelHandle? thread = null;
        SoftwareLaunchProcessMetadata? metadata = null;
        bool assignedToJob = false;
        uint createdProcessId = 0;
        try
        {
            job = OwnedKernelHandle.From(CreateJobObjectW(IntPtr.Zero, null));
            if (job.IsInvalid)
                return Complete(
                    Unsupported("software.launch.native_job_create_failed"),
                    ref process, ref thread, ref job, ref completion);
            completion = OwnedKernelHandle.From(CreateIoCompletionPort(
                InvalidHandleValue, IntPtr.Zero, UIntPtr.Zero, 0));
            if (completion.IsInvalid)
                return Complete(
                    Unsupported("software.launch.native_port_create_failed"),
                    ref process, ref thread, ref job, ref completion);
            var association = new JobObjectAssociateCompletionPortInformation
            {
                CompletionKey = new IntPtr(
                    authorization.Intent.LaunchId.GetHashCode()),
                CompletionPort = completion.DangerousGetHandle()
            };
            if (!SetInformationJobObject(job,
                    JobObjectAssociateCompletionPortInformationClass,
                    ref association,
                    (uint)Marshal.SizeOf<
                        JobObjectAssociateCompletionPortInformation>()))
                return Complete(
                    Unsupported("software.launch.native_port_associate_failed"),
                    ref process, ref thread, ref job, ref completion);

            string commandLine = WindowsSoftwareLaunchCommandLine.Build(
                target.ExecutablePath, authorization.Arguments);
            var startup = new StartupInfo
            {
                Size = (uint)Marshal.SizeOf<StartupInfo>()
            };
            authorization.EnsureActive(cancellationToken);
            if (!CreateProcessW(target.ExecutablePath,
                    new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero,
                    inheritHandles: false, CreateSuspendedFlag, IntPtr.Zero,
                    target.WorkingDirectoryPath, ref startup,
                    out ProcessInformation native))
            {
                int error = Marshal.GetLastWin32Error();
                return Complete(new(
                    SoftwareLaunchNativeCreationKnowledge.NotCreated,
                    null, null, StableWin32("create", error),
                    ProcessLifetimeResolved: true),
                    ref process, ref thread, ref job, ref completion);
            }

            createdProcessId = native.ProcessId;
            process = OwnedKernelHandle.From(native.Process);
            thread = OwnedKernelHandle.From(native.Thread);
            if (process.IsInvalid || thread.IsInvalid
                || native.ProcessId == 0 || native.ThreadId == 0)
                return Complete(UnknownAfterCreate(authorization.Intent,
                    native.ProcessId, ref process, ref thread, ref job,
                    ref completion, metadata, assignedToJob,
                    "software.launch.native_identity_unknown"),
                    ref process, ref thread, ref job, ref completion);
            if (!GetProcessTimes(process, out FileTime creation, out _,
                    out _, out _))
            {
                int error = Marshal.GetLastWin32Error();
                return Complete(UnknownAfterCreate(authorization.Intent,
                    native.ProcessId, ref process, ref thread, ref job,
                    ref completion, metadata, assignedToJob,
                    StableWin32("process_time", error)),
                    ref process, ref thread, ref job, ref completion);
            }
            long created = FileTimeValue(creation);
            if (created <= 0)
                return Complete(UnknownAfterCreate(authorization.Intent,
                    native.ProcessId, ref process, ref thread, ref job,
                    ref completion, metadata, assignedToJob,
                    "software.launch.native_time_unknown"),
                    ref process, ref thread, ref job, ref completion);
            metadata = new SoftwareLaunchProcessMetadata(
                checked((int)native.ProcessId), created,
                "launch:" + Guid.NewGuid().ToString("N"));

            if (!AssignProcessToJobObject(job, process))
            {
                int error = Marshal.GetLastWin32Error();
                return Complete(UnknownAfterCreate(authorization.Intent,
                    native.ProcessId, ref process, ref thread, ref job,
                    ref completion, metadata, assignedToJob,
                    StableWin32("job_assign", error)),
                    ref process, ref thread, ref job, ref completion);
            }
            assignedToJob = true;

            var owner = new WindowsSuspendedProcess(authorization.Intent, metadata,
                process, thread, job, completion, assignedToJob);
            process = null;
            thread = null;
            job = null;
            completion = null;
            return Complete(new(
                SoftwareLaunchNativeCreationKnowledge.CreatedSuspended,
                metadata, owner), ref process, ref thread, ref job,
                ref completion);
        }
        catch (OverflowException)
        {
            return Complete(UnknownAfterCreate(authorization.Intent,
                createdProcessId, ref process, ref thread, ref job,
                ref completion, metadata, assignedToJob,
                "software.launch.native_pid_overflow"),
                ref process, ref thread, ref job, ref completion);
        }
        catch (Exception error)
        {
            SoftwareLaunchNativeCreateResult retained =
                UnknownAfterCreate(authorization.Intent, createdProcessId,
                    ref process, ref thread, ref job, ref completion, metadata,
                    assignedToJob, error.GetType().FullName
                        ?? "software.launch.native_unknown");
            return Complete(retained, ref process, ref thread, ref job,
                ref completion);
        }
    }

    private static SoftwareLaunchNativeCreateResult Complete(
        SoftwareLaunchNativeCreateResult result,
        ref OwnedKernelHandle? process,
        ref OwnedKernelHandle? thread,
        ref OwnedKernelHandle? job,
        ref OwnedKernelHandle? completion)
    {
        var failures = new List<Exception>();
        DisposeFactoryHandle(thread, failures);
        DisposeFactoryHandle(process, failures);
        DisposeFactoryHandle(job, failures);
        DisposeFactoryHandle(completion, failures);
        if (failures.Count == 0)
            return result;

        OwnedKernelHandle[] unresolved = new OwnedKernelHandle?[]
        {
            thread, process, job, completion
        }.Where(handle => handle is not null
            && !handle.IsInvalid
            && !handle.CloseConfirmed)
            .Cast<OwnedKernelHandle>()
            .ToArray();
        IAsyncDisposable retained = new WindowsFactoryRetainedOwner(
            result.RetainedResource, unresolved, failures);
        return result with
        {
            Knowledge = SoftwareLaunchNativeCreationKnowledge.Unknown,
            ErrorCode = result.ErrorCode
                ?? "software.launch.native_cleanup_unknown",
            RetainedResource = retained
        };
    }

    private static void DisposeFactoryHandle(
        OwnedKernelHandle? handle,
        List<Exception> failures)
    {
        if (handle is null || handle.IsInvalid)
            return;
        try
        {
            handle.Dispose();
        }
        catch (Exception error)
        {
            failures.Add(error);
            return;
        }
        if (!handle.CloseConfirmed)
            failures.Add(new NativeHandleCloseFailure(
                handle.ReleaseError,
                handle.ReleaseException));
    }

    private static SoftwareLaunchNativeCreateResult UnknownAfterCreate(
        SoftwareLaunchLedgerIntent intent,
        uint processId,
        ref OwnedKernelHandle? process,
        ref OwnedKernelHandle? thread,
        ref OwnedKernelHandle? job,
        ref OwnedKernelHandle? completion,
        SoftwareLaunchProcessMetadata? metadata,
        bool assignedToJob,
        string errorCode)
    {
        if (process is null || process.IsInvalid)
            return new(SoftwareLaunchNativeCreationKnowledge.Unknown,
                metadata, null, errorCode);
        if (TerminateAndWaitNeverResumed(process))
        {
            return new(SoftwareLaunchNativeCreationKnowledge.Unknown,
                metadata, null, errorCode, ProcessLifetimeResolved: true);
        }
        int? processIdValue = processId is > 0 and <= int.MaxValue
            ? (int)processId : null;
        SoftwareLaunchProcessMetadata retainedMetadata = metadata
            ?? new(processIdValue, null, null);
        var owner = new WindowsSuspendedProcess(intent, retainedMetadata,
            process, thread, job, completion, assignedToJob);
        process = null;
        thread = null;
        job = null;
        completion = null;
        return new(SoftwareLaunchNativeCreationKnowledge.Unknown,
            retainedMetadata, owner, errorCode);
    }

    private static SoftwareLaunchNativeCreateResult Unsupported(
        string errorCode) => new(
        SoftwareLaunchNativeCreationKnowledge.Unsupported,
        null, null, errorCode, ProcessLifetimeResolved: true);

    private static string StableWin32(string phase, int error) =>
        $"software.launch.native_{phase}_{error}";

    private static long FileTimeValue(FileTime time) =>
        checked((long)(((ulong)time.HighDateTime << 32)
            | time.LowDateTime));

    private static bool TerminateAndWaitNeverResumed(
        OwnedKernelHandle process)
    {
        try
        {
            uint initial = WaitForSingleObject(process, 0);
            if (initial == WaitObject0)
                return true;
            if (initial != WaitTimeout)
                return false;
            if (!TerminateProcess(process, 1))
                return false;
            return WaitForSingleObject(process, 30_000) == WaitObject0;
        }
        catch
        {
            return false;
        }
    }

    private sealed class WindowsSuspendedProcess(
        SoftwareLaunchLedgerIntent intent,
        SoftwareLaunchProcessMetadata metadata,
        OwnedKernelHandle process,
        OwnedKernelHandle? thread,
        OwnedKernelHandle? job,
        OwnedKernelHandle? completion,
        bool assignedToJob)
        : ISoftwareLaunchSuspendedProcess
    {
        private readonly SemaphoreSlim _serial = new(1, 1);
        private bool _resumeAttempted;
        private bool _terminateAttempted;
        private bool _treeExited;
        private bool _released;
        private SoftwareLaunchTreeExitObservation? _exit;
        private readonly List<Exception> _cleanupFailures = [];

        public SoftwareLaunchProcessMetadata Metadata { get; } = metadata;
        public bool SoftwarePublicationCloseConfirmed =>
            Volatile.Read(ref _released);

        public SoftwareLaunchResumeResult Resume()
        {
            _serial.Wait();
            try
            {
                if (!assignedToJob || thread is null
                    || _resumeAttempted || _terminateAttempted
                    || _treeExited || _released)
                    throw new SoftwareLaunchProducerException(
                        "software.launch.native_resume_state",
                        SoftwareLaunchProducerStatus.Unknown);
                _resumeAttempted = true;
                uint previous = ResumeThread(thread);
                if (previous == uint.MaxValue)
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new SoftwareLaunchProducerException(
                        StableWin32("resume", error),
                        SoftwareLaunchProducerStatus.Unknown);
                }
                if (previous <= 1)
                {
                    thread.Dispose();
                    if (!thread.CloseConfirmed)
                        _cleanupFailures.Add(new NativeHandleCloseFailure(
                            thread.ReleaseError, thread.ReleaseException));
                }
                return new(checked((int)previous));
            }
            finally
            {
                _serial.Release();
            }
        }

        public async Task<SoftwareLaunchTreeExitObservation>
            WaitForTreeExitAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SoftwareLaunchTreeExitObservation observed;
                await _serial.WaitAsync(cancellationToken);
                try
                {
                    if (_exit is not null)
                        return _exit;
                }
                finally
                {
                    _serial.Release();
                }
                uint activeProcesses = 0;
                if (assignedToJob)
                {
                    if (job is null)
                    {
                        observed = UnknownExit(
                            "software.launch.native_job_missing");
                        goto Observed;
                    }
                    if (!QueryInformationJobObject(job,
                            JobObjectBasicAccountingInformationClass,
                            out JobObjectBasicAccountingInformation accounting,
                            (uint)Marshal.SizeOf<
                                JobObjectBasicAccountingInformation>(),
                            IntPtr.Zero))
                    {
                        observed = UnknownExit(StableWin32("job_query",
                            Marshal.GetLastWin32Error()));
                        goto Observed;
                    }
                    activeProcesses = accounting.ActiveProcesses;
                }

                uint rootWait = WaitForSingleObject(process, 0);
                if (rootWait == WaitObject0
                    && (!assignedToJob || activeProcesses == 0))
                {
                    if (!GetExitCodeProcess(process, out uint exitCode))
                    {
                        observed = UnknownExit(StableWin32("exit_code",
                            Marshal.GetLastWin32Error()));
                    }
                    else
                    {
                        observed = new(SoftwareLaunchTreeExitKnowledge.Exited,
                            new SoftwareLaunchControlledTreeExitEvidence(
                                Guid.NewGuid(), intent.LaunchId,
                                intent.ConfigFingerprint,
                                unchecked((int)exitCode)));
                    }
                }
                else if (rootWait is not (WaitObject0 or WaitTimeout)
                    || assignedToJob && activeProcesses == 0
                        && rootWait != WaitObject0)
                {
                    observed = UnknownExit(
                        "software.launch.native_tree_state_unknown");
                }
                else
                {
                    await Task.Delay(100, cancellationToken);
                    continue;
                }

            Observed:
                await _serial.WaitAsync(CancellationToken.None);
                try
                {
                    if (_exit is not null)
                        return _exit;
                    _exit = observed;
                    if (observed.Knowledge
                        == SoftwareLaunchTreeExitKnowledge.Exited)
                        _treeExited = true;
                    return observed;
                }
                finally
                {
                    _serial.Release();
                }
            }
        }

        public async Task<SoftwareLaunchTreeExitObservation>
            TerminateNeverResumedAndWaitAsync(
                CancellationToken cancellationToken)
        {
            await _serial.WaitAsync(cancellationToken);
            try
            {
                if (_resumeAttempted || _terminateAttempted
                    || _treeExited || _released)
                    throw new SoftwareLaunchProducerException(
                        "software.launch.native_cleanup_not_permitted",
                        SoftwareLaunchProducerStatus.Unknown);
                _terminateAttempted = true;
            }
            finally
            {
                _serial.Release();
            }
            if (!TerminateProcess(process, 1))
                return UnknownExit(StableWin32("terminate",
                    Marshal.GetLastWin32Error()));
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint wait = WaitForSingleObject(process, 0);
                if (wait == WaitObject0)
                    break;
                if (wait != WaitTimeout)
                    return UnknownExit(
                        "software.launch.native_wait_unknown");
                await Task.Delay(100, cancellationToken);
            }
            if (!GetExitCodeProcess(process, out uint exitCode))
                return UnknownExit(StableWin32("exit_code",
                    Marshal.GetLastWin32Error()));
            var result = new SoftwareLaunchTreeExitObservation(
                SoftwareLaunchTreeExitKnowledge.Exited,
                new SoftwareLaunchControlledTreeExitEvidence(Guid.NewGuid(),
                    intent.LaunchId, intent.ConfigFingerprint,
                    unchecked((int)exitCode)));
            await _serial.WaitAsync(CancellationToken.None);
            try
            {
                if (_exit is not null)
                    return _exit;
                _treeExited = true;
                _exit = result;
                return result;
            }
            finally
            {
                _serial.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _serial.WaitAsync();
            try
            {
                if (_released) return;
                if (!_treeExited)
                    throw new SoftwareLaunchProducerException(
                        "software.launch.native_owner_active",
                        SoftwareLaunchProducerStatus.Unknown);
                var failures = new List<Exception>(_cleanupFailures);
                Dispose(thread, failures);
                Dispose(process, failures);
                Dispose(job, failures);
                Dispose(completion, failures);
                if (failures.Count != 0)
                {
                    foreach (Exception failure in failures)
                        if (!_cleanupFailures.Contains(failure))
                            _cleanupFailures.Add(failure);
                    throw new AggregateException(
                        "software.launch.native_owner_cleanup",
                        failures);
                }
                _released = true;
            }
            finally
            {
                _serial.Release();
            }
        }

        private SoftwareLaunchTreeExitObservation UnknownExit(string code) =>
            new(SoftwareLaunchTreeExitKnowledge.Unknown, null, code);

        private static void Dispose(IDisposable? disposable,
            List<Exception> failures)
        {
            if (disposable is null)
                return;
            if (disposable is OwnedKernelHandle handle)
            {
                DisposeFactoryHandle(handle, failures);
                return;
            }
            try
            {
                disposable.Dispose();
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
    }

    private sealed class WindowsFactoryRetainedOwner(
        IAsyncDisposable? prior,
        IReadOnlyList<OwnedKernelHandle> handles,
        IReadOnlyList<Exception> failures) :
        IAsyncDisposable,
        ISoftwarePublicationCloseAcknowledgement
    {
        private int _disposed;

        public bool SoftwarePublicationCloseConfirmed =>
            Volatile.Read(ref _disposed) != 0;

        public async ValueTask DisposeAsync()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new InvalidOperationException(
                    "software.launch.native.handle_cleanup_unconfirmed",
                    failures.FirstOrDefault());
            var observed = new List<Exception>(failures);
            if (prior is not null)
            {
                try
                {
                    await prior.DisposeAsync();
                    if (prior is not
                            ISoftwarePublicationCloseAcknowledgement
                            {
                                SoftwarePublicationCloseConfirmed: true
                            })
                        observed.Add(new InvalidOperationException(
                            "software.launch.native.prior_close_unconfirmed"));
                }
                catch (Exception error)
                {
                    observed.Add(error);
                }
            }
            foreach (OwnedKernelHandle handle in handles)
                DisposeFactoryHandle(handle, observed);
            if (observed.Count != 0)
                throw new AggregateException(
                    "software.launch.native.handle_cleanup_unknown",
                    observed);
            Volatile.Write(ref _disposed, 1);
        }
    }

    private sealed class NativeHandleCloseFailure(
        int win32Error,
        Exception? innerException) : InvalidOperationException(
        win32Error == 0
            ? "software.launch.native.close_unconfirmed"
            : StableWin32("close", win32Error),
        innerException)
    {
    }

    private sealed class OwnedKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private int _releaseObserved;
        private int _releaseSucceeded;
        private int _releaseError;
        private Exception? _releaseException;

        private OwnedKernelHandle(IntPtr value) : base(ownsHandle: true)
            => SetHandle(value);

        public static OwnedKernelHandle From(IntPtr value) => new(value);

        internal bool CloseConfirmed =>
            Volatile.Read(ref _releaseObserved) != 0
            && Volatile.Read(ref _releaseSucceeded) != 0;
        internal int ReleaseError => Volatile.Read(ref _releaseError);
        internal Exception? ReleaseException =>
            Volatile.Read(ref _releaseException);

        protected override bool ReleaseHandle()
        {
            bool succeeded;
            try
            {
                succeeded = CloseHandle(handle);
                if (!succeeded)
                    Interlocked.Exchange(ref _releaseError,
                        Marshal.GetLastWin32Error());
            }
            catch (Exception error)
            {
                Volatile.Write(ref _releaseException, error);
                succeeded = false;
            }
            finally
            {
                Volatile.Write(ref _releaseObserved, 1);
            }
            if (succeeded)
                Volatile.Write(ref _releaseSucceeded, 1);
            return succeeded;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public uint Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort Reserved2;
        public IntPtr Reserved2Pointer;
        public IntPtr StdInput;
        public IntPtr StdOutput;
        public IntPtr StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectAssociateCompletionPortInformation
    {
        public IntPtr CompletionKey;
        public IntPtr CompletionPort;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicAccountingInformation
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes,
        string? name);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateIoCompletionPort(IntPtr file,
        IntPtr existing, UIntPtr key, uint threads);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        OwnedKernelHandle job, int informationClass,
        ref JobObjectAssociateCompletionPortInformation information,
        uint length);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(
        OwnedKernelHandle job, OwnedKernelHandle process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string applicationName, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags, IntPtr environment, string currentDirectory,
        ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint ResumeThread(OwnedKernelHandle thread);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint WaitForSingleObject(OwnedKernelHandle handle,
        uint milliseconds);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(OwnedKernelHandle process,
        out uint exitCode);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(OwnedKernelHandle process,
        out FileTime creation, out FileTime exit, out FileTime kernel,
        out FileTime user);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(
        OwnedKernelHandle job, int informationClass,
        out JobObjectBasicAccountingInformation information, uint length,
        IntPtr returnLength);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(OwnedKernelHandle process,
        uint exitCode);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
